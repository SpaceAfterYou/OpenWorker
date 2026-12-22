using System.Numerics;
using OpenWorker.Batch.Actions;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Modules.Skill.Requests;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using Arch.Core;
using OpenWorker.Channel;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Lua;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Server.Common.Services;
using OpenWorker.Hotspot.Handler;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    /// <summary>
    /// The player starts a skill. It must be the player's own and in its deck, its cooldown over and its cost payable, and the
    /// skill the player plays in a maze must have come to the moment it may be cut; a refusal is the answer 06/09 with the code
    /// the client shows, and nothing starts. The skill starts from the place the client gives when the player could be there,
    /// from the place the server keeps otherwise. A skill that swaps the combat type of the player does it once it has started.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillActiveSkillRequest request)
    {
        var skill = request.Skill;
        var session = ecs.Get<ServerSessionComponent>(context.Player);
        var position = PlaceOfSkill(context.Player, skill.Position);
        var now = clock.Time;

        skillUse.Link(context.Player, skill.Skill, skill.SkillDeckIndex);

        var refusal = skillUse.Check(context.Player, skill.Skill, now);

        // The skill that plays is cut only once it may be, as the client lets the player.
        if (refusal == SkillRefusal.None && ecs.Has<LuaMaze>(context.Player) && !ecs.Get<LuaMaze>(context.Player).MayStartSkill(context.Player))
        {
            refusal = SkillRefusal.CannotAttack;
        }

        if (refusal != SkillRefusal.None)
        {
            LogSkillRefused(skill.Skill, refusal);

            session.Send(new SkillActiveResponse { ErrorCode = unchecked((short)refusal), Divergence = skillUse.DivergenceOf(context.Player, skill.Skill, skill.ParentSkill) });

            return ValueTask.CompletedTask;
        }

        skillUse.Use(context.Player, skill.Skill, now);

        var divergence = skillUse.DivergenceOf(context.Player, skill.Skill, skill.ParentSkill);

        session.Send(new SkillActiveResponse { Divergence = divergence });

        // The other members of the party play the skill from the place the server took for it.
        audience.NearbyToOthers(context.Player, PlayerSkillBroadcast.Started(ecs, context.Player, skill, position, divergence));

        // The options of its gear that work on a skill used work once the client has its answer, before the skill plays.
        skillUse.Started(context.Player, skill.Skill, now);

        if (ecs.Has<LuaMaze>(context.Player))
        {
            ecs.Get<LuaMaze>(context.Player).StartSkill(context.Player, skill.Skill, position, ModeOf(context.Player, skill));
            ecs.Get<LuaMaze>(context.Player).CountHiddenEventDeckSkill(context.Player, skill.Skill, skill.SkillDeckIndex);
        }

        // The client plays the skill and then swaps, so the skill itself played in the type it began in.
        if (skillUse.TryGetSkill(skill.Skill, out var played))
        {
            PlayerCombatType.OnSkillPlayed(ecs, context.Player, played);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The level, divergence and combat type the player plays the skill with.
    /// </summary>
    private SkillMode? ModeOf(Entity player, ActiveSkillValue skill)
    {
        return skillUse.TryGetSkill(skill.Skill, out var row)
            ? new SkillMode(row.Level, skillUse.DivergenceModeOf(player, skill.Skill, skill.ParentSkill), PlayerCombatType.Of(ecs, player))
            : null;
    }

    /// <summary>
    /// Where a skill starts: the place of the request when it is a place and the player could have run there since the last
    /// one, the place the server keeps otherwise (a refused place counts against the error budget, as a refused move does).
    /// </summary>
    private SkillPositionValue PlaceOfSkill(Entity player, SkillPositionValue requested)
    {
        var world = ecs.Get<WorldComponent>(player);
        var rotation = Place.IsValid(world.Position, requested.Angle) ? requested.Angle : world.Rotation;

        if (!Place.IsValid(requested.Position))
        {
            return requested with { Position = world.Position, Angle = rotation };
        }

        if (pace.Check(ecs, player, world.Position, requested.Position, out var charge) != MoveVerdict.Taken)
        {
            if (charge)
            {
                errors.Charge(player, MessageOpcode.From(GroupOpcode.Skill, SkillOpcode.ActiveSkillReq), HandlerErrorReason.Violation);
            }

            return requested with { Position = world.Position, Angle = rotation };
        }

        ecs.Set(player, world with { Position = requested.Position, Rotation = rotation });

        return requested with { Angle = rotation };
    }

    /// <summary>
    /// Skills that move the player report the place along the way, and the next attack starts from there: when the player
    /// could have run there, as for a move and the place of a skill.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillSyncPositionRequest request)
    {
        if (IsFighting(context.Player))
        {
            TakePlace(context.Player, request.Position, request.Yaw, SkillOpcode.SkillSyncPositionReq);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// A skill that jumps the player somewhere. As the original server does, the place is taken wherever the player jumps
    /// within a move's reach (no skill of the tables has a distance of its own that the server could check), and everybody
    /// in the maze is told where the player is (06/46). A place that is out of reach is not taken: the player alone is told
    /// the place the server keeps, and its client goes back to it.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillWarpPositionRequest request)
    {
        if (!IsFighting(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var taken = TakePlace(context.Player, request.Position, null, SkillOpcode.SkillWarpPositionReq);

        var place = ecs.Get<WorldComponent>(context.Player);
        var warp = new SkillWarpPositionBroadcastResponse
        {
            Actor = ecs.Get<ActorComponent>(context.Player),
            PosInfo = new SkillPositionValue
            {
                Position = place.Position,
                Angle = place.Rotation,
                MotionClass = NoMotion
            }
        };

        if (taken)
        {
            audience.Relocate(context.Player, place.Position);
            audience.Nearby(context.Player, in warp);
        }
        else
        {
            ecs.Get<ServerSessionComponent>(context.Player).Send(warp);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// A place a skill reports for the player, taken when it is a place and the player could have run there since the last
    /// one. A refused place counts against the error budget once a second, as a refused move does, and the player stays.
    /// </summary>
    /// <returns>Whether the place was taken.</returns>
    private bool TakePlace(Entity player, Vector3 position, float? yaw, SkillOpcode request)
    {
        var world = ecs.Get<WorldComponent>(player);
        var rotation = yaw is { } turned && Place.IsValid(world.Position, turned) ? turned : world.Rotation;

        if (!Place.IsValid(position))
        {
            return false;
        }

        if (pace.Check(ecs, player, world.Position, position, out var charge) != MoveVerdict.Taken)
        {
            if (charge)
            {
                errors.Charge(player, MessageOpcode.From(GroupOpcode.Skill, request), HandlerErrorReason.Violation);
            }

            return false;
        }

        ecs.Set(player, world with { Position = position, Rotation = rotation });

        return true;
    }

    /// <summary>
    /// The player evades, rolls, dashes or gets up: as the original server, the move must be the player's own, its cooldown over
    /// and its stamina payable, and it is paid; a refusal is the answer 06/07 with the code. A move (a passive skill whose
    /// animation attacks nothing) cuts the skill the player plays, as on the client, which allows it only when the skill gives way
    /// to it no harder than the move does (its skip priority); otherwise it is refused and the skill goes on. A skill that swaps
    /// the combat type of the player does it once it is allowed.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillPassiveRequest request)
    {
        var player = context.Player;
        var skill = request.Skill.Skill;
        var session = ecs.Get<ServerSessionComponent>(player);
        var now = clock.Time;
        var refusal = skillUse.Check(player, skill, now);
        var maze = IsFighting(player) ? ecs.Get<LuaMaze>(player) : null;
        var cuts = maze is not null && skillUse.TryGetSkill(skill, out var move) && move.SkillType == PassiveSkillType && maze.IsMove(player, skill);

        if (refusal == SkillRefusal.None && cuts && maze?.PlayingSkill(player) is { } playing and not 0 &&
            skillUse.TryGetSkill(playing, out var cut) && skillUse.TryGetSkill(skill, out move) && cut.SkipPriorityGroup > move.SkipPriorityGroup)
        {
            refusal = SkillRefusal.CannotAttack;
        }

        if (refusal != SkillRefusal.None)
        {
            LogSkillRefused(skill, refusal);

            session.Send(new SkillPassiveResponse { Error = unchecked((short)refusal) });

            return ValueTask.CompletedTask;
        }

        skillUse.Use(player, skill, now);

        if (skillUse.TryGetSkill(skill, out var passive))
        {
            PlayerCombatType.OnSkillPlayed(ecs, player, passive);
        }

        session.Send(new SkillPassiveResponse());

        if (cuts)
        {
            maze?.Evade(player, skill);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The type of the skill table for the passive skills, the moves among them.
    /// </summary>
    private const byte PassiveSkillType = 1;

    /// <summary>
    /// A passive move (evade, dash) ends where the client says, when the player could have got there, and the player may start
    /// a skill again (the original ends the move here). A fallen player does not move, as with the other places a skill reports.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillPassiveEndRequest request)
    {
        if (!IsFighting(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var place = request.Skill.Position;

        TakePlace(context.Player, place.Position, place.Angle, SkillOpcode.PassiveSkillEndReq);

        // The move is over, and with it the hold it had on the skills of the player.
        ecs.Get<LuaMaze>(context.Player).EndEvade(context.Player, request.Skill.Skill);

        return ValueTask.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skill {Skill} refused with {Code}")]
    private partial void LogSkillRefused(int skill, ushort code);
}
