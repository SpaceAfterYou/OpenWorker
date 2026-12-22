using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using OpenWorker.Batch.Entities;
using Microsoft.Extensions.Options;
using OpenWorker.Batch.Entities.Basic;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Quests;
using OpenWorker.Hotspot.Modules.System.Responses;
using OpenWorker.Hotspot.Modules.Skill.Requests;
using Arch.Core;
using OpenWorker.Channel;
using OpenWorker.Extensions;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Cache.Types;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Persons.Requests;
using OpenWorker.Hotspot.Modules.World.Requests;
using OpenWorker.Lua;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Server.Common;
using OpenWorker.Server.Common.Services;
using OpenWorker.Hotspot.Handler;
using Redis.OM.Searching;
using OpenWorker.Gameplay.Modules.Persistence;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService(
    World ecs,
    BatchManager batches,
    IRedisCollection<DistrictReserveCache> districtReserves,
    WorldManager worldManager,
    IPersonFlush persons,
    IOptions<GateOptions> gate,
    QuestManager questManager,
    PrologueService prologue,
    MazeInstances instances,
    SkillUse skillUse,
    MovementPace pace,
    HandlerExecutor errors,
    SimulationClock clock,
    IPlayerAudience audience,
    SkillInputRelay relay,
    MazeAdmission admission,
    ServerChanges changes,
    InventoryService inventory,
    ILogger<MazeService> logger,
    MazeHelperField? helpers = null,
    WorldMazeSight? sight = null
) :
    IHotspotHandler<MazeCompleteRequest>,
    IHotspotHandler<SkillActiveSkillRequest>,
    IHotspotHandler<SkillPassiveRequest>,
    IHotspotHandler<SkillPassiveEndRequest>,
    IHotspotHandler<SkillSyncPositionRequest>,
    IHotspotHandler<SkillProjectileRequest>,
    IHotspotHandler<SkillChainRequest>,
    IHotspotHandler<SkillKeypressRequest>,
    IHotspotHandler<SkillTargetChangeRequest>,
    IHotspotHandler<SkillSubInputRequest>,
    IHotspotHandler<SkillChargingRequest>,
    IHotspotHandler<SkillPreTargetListRequest>,
    IHotspotHandler<SkillTrapPosUpdateRequest>,
    IHotspotHandler<SkillWarpPositionRequest>,
    IHotspotHandler<WorldWarpRequest>,
    IHotspotHandler<WorldWarpOutRequest>,
    IHotspotHandler<WorldCheckSectorRequest>,
    IHotspotHandler<WorldEscapeRequest>,
    IHotspotHandler<MazeSceneDirectingRequest>,
    IHotspotHandler<MazeCheckEventSpawnBoxRequest>,
    IHotspotHandler<MazeQuestMoveCheckRequest>,
    IHotspotHandler<MazeInteractionClickRequest>,
    IHotspotHandler<MazeExitRequest>,
    IHotspotHandler<MazeEventSpawnBoxRequest>,
    IHotspotHandler<MazeOperationEndRequest>,
    IHotspotHandler<MazeLuaFunctionRequest>,
    IHotspotHandler<MazeSwitchNpcClickRequest>,
    IHotspotHandler<MazeInteractionMotionRequest>,
    IHotspotHandler<MazeMonsterClientSpawnRequest>,
    IHotspotHandler<MazeEnterPartyAnswerRequest>,
    IHotspotHandler<PersonUpdateCutsceneRequest>,
    IHotspotHandler<WorldEnterRequest>
{
    private const ushort WarpFailed = 55014;
    private const ushort SectorWrongMap = 55005;
    private const ushort SectorNotFound = 55006;
    private const ushort InteractionFailed = 54007;

    /// <summary>
    /// The object cannot be used now: its uses are spent, or it is cooling down after the last.
    /// </summary>
    private const ushort InteractionBusy = 54015;

    /// <summary>
    /// The answer to a request that names a box the map of the maze does not have: the code the world gives for the box
    /// of a sector it cannot find.
    /// </summary>
    private const ushort BoxNotFound = SectorNotFound;

    /// <summary>
    /// Keeps whatever motion the character is in.
    /// </summary>
    private const short NoMotion = -1;

    private short Gate { get; } = gate.Value.Id;

    private static SectorBox? FindSector(LuaMaze maze, Vector3 position) => maze.SectorAt(position);

    /// <summary>
    /// The player is in a maze and on its feet: the skill input of a player that is down or that has not loaded is nobody's
    /// business.
    /// </summary>
    private bool IsFighting(Entity player)
    {
        return ecs.Has<LuaMaze>(player) && ecs.Get<LuaMaze>(player).Creatures.Vitals.IsAlive(player);
    }

    /// <summary>
    /// How far outside a box a person may stand and still be in it, for the moves the server has not heard yet.
    /// </summary>
    private const float BoxSlack = 1000f;

    /// <summary>
    /// Whether the person stands at the box the client names. A box named from afar is a claim the client cannot make: it
    /// does nothing and counts against the error budget of the session, as a move that is too fast does.
    /// </summary>
    private bool StandsAt(Entity player, BasicEntity box, MazeOpcode command, string request)
    {
        if (IsAtBox(box, ecs.Get<WorldComponent>(player).Position))
        {
            return true;
        }

        LogFarFromBox(request, box.Id);

        errors.Charge(player, MessageOpcode.From(GroupOpcode.Maze, command), HandlerErrorReason.Violation);

        return false;
    }

    /// <summary>
    /// Whether a place is in a box of the map, on the ground: within the half of its diagonal from its middle, with some slack.
    /// </summary>
    private static bool IsAtBox(BasicEntity box, Vector3 position)
    {
        var a = new Vector2(box.PosTopLeft.X, box.PosTopLeft.Y);
        var b = new Vector2(box.PosBottomRight.X, box.PosBottomRight.Y);
        var middle = (a + b) / 2;

        return Vector2.Distance(middle, new Vector2(position.X, position.Y)) <= Vector2.Distance(a, b) / 2 + BoxSlack;
    }

    private void SendError(Entity player, WorldOpcode command, ushort code)
    {
        ecs.Get<ServerSessionComponent>(player).Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.World, command), code));
    }

    private void SendError(Entity player, MazeOpcode command, ushort code)
    {
        ecs.Get<ServerSessionComponent>(player).Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Maze, command), code));
    }

    /// <summary>
    /// A request about a box the map does not have gets the error answer, and nothing else happens.
    /// </summary>
    private void RefuseUnknownBox(Entity player, MazeOpcode command, string request, int box)
    {
        LogUnknownBox(request, box);

        SendError(player, command, BoxNotFound);
    }

    /// <summary>
    /// A player who has not entered a maze has none, and what they ask of it is ignored.
    /// </summary>
    private bool TryGetMaze(Entity player, string request, [NotNullWhen(true)] out LuaMaze? maze)
    {
        if (ecs.Has<LuaMaze>(player))
        {
            maze = ecs.Get<LuaMaze>(player);

            return true;
        }

        LogNotInMaze(request);

        maze = null;

        return false;
    }

    // What a client sends is no reason to fill the log at a higher level than Debug.
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Request} from a player who is not in a maze, ignored")]
    private partial void LogNotInMaze(string request);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Request} names box {Box}, which the maze does not have, refused")]
    private partial void LogUnknownBox(string request, int box);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Request} names box {Box}, far from where the player stands, ignored")]
    private partial void LogFarFromBox(string request, int box);
}
