using OpenWorker.Gameplay.Modules.HiddenEvents;
using OpenWorker.Gameplay.Modules.UnityPoints;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Batch;
using OpenWorker.Server.Common;
using OpenWorker.Server.Common.Services;
using OpenWorker.Batch.Actions;
using OpenWorker.Hotspot.Cache;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using Arch.Core;
using Lua;
using Lua.Standard;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using OpenWorker.Domain.Components;
using OpenWorker.Extensions;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Cache.Types;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Hotspot.Handler.Attributes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Mapping;
using OpenWorker.Gameplay.Modules.Quests;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Messages.Response.Person;
using OpenWorker.Hotspot.Messages.Response.Person.Enums;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Hotspot.Modules.Persons.Requests;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Persistence;
using OpenWorker.Gameplay.Modules.Drops;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;
using Redis.OM.Searching;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Progress;
using OpenWorker.Gameplay.Modules.Skill;
using OpenWorker.Gameplay.Modules.Helpers;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Maze.Components;
using OpenWorker.Gameplay.Modules.MyRoom;
using OpenWorker.Gameplay.Modules.Tower;
using OpenWorker.Gameplay.Modules.Boosters;

namespace OpenWorker.MazeServer.Services;

public sealed partial class PersonService(
    World world,
    ReadOnlyCollection<MazeInfoRow> mazeInfoCollection,
    ReadOnlyCollection<InteractionObjectRow> interactionCollection,
    ReadOnlyCollection<MazeRuleRow> mazeRules,
    IRedisCollection<SessionCache> sessions,
    SessionLeaseManager leases,
    BatchManager batches,
    IRedisCollection<MazeReserveCache> mazeReserves,
    Reservations reservations,
    IDbContextFactory<PersistenceContext> factory,
    PersonStateStore states,
    PersonRegistry registry,
    TradePasswordService passwords,
    InventoryPersistence inventories,
    KillRewards rewards,
    MazeResults results,
    LeaveManager leaving,
    BuffManager buffManager,
    QuestManager questManager,
    SkillActionProvider skillActions,
    CombatTables combatTables,
    MiscStateLoader miscState,
    BuffMemory buffMemory,
    MazeReporter reports,
    CreatureServices creatureServices,
    MazeScripts mazeScripts,
    ILogger<LuaCreatureManager> creatureLogger,
    ILogger<LuaMaze> mazeLogger,
    ILogger<LuaGameHelper> helperLogger,
    IOptions<GateOptions> gate,
    IOptions<InstanceOptions> server,
    CommunityNetwork community,
    AchievementManager achievements,
    SharePointManager sharePoints,
    PrologueService prologue,
    QuestCatalog questCatalog,
    MazeInstances instances,
    PartyMazeEvents partyEvents,
    PersonSkills skills,
    PlayerGauges gauges,
    HelperGear helperGear,
    MazeEntryLimits entryLimits,
    InfiniteTower tower,
    MyRoomBook roomBook,
    MyRoomService roomService,
    PersistenceWriter writes,
    ILogger<PersonService> logger,
    HiddenEventCatalog? hiddenEvents = null,
    UnityEvents? unityEvents = null,
    BoosterManager? boosters = null,
    WorldMazeParties? worldParties = null
) :
    IHotspotHandler<PersonEnterGameServerRequest>,
    IHotspotHandler<PersonInfoReqRequest>,
    IHotspotHandler<PersonChangeServerRequest>
{
    private short Gate { get; } = gate.Value.Id;

    private readonly RowIndex<short, MazeInfoRow> _mazes = mazeInfoCollection.IndexBy(e => e.Id);
    private readonly RowIndex<int, InteractionObjectRow> _interactions = interactionCollection.IndexBy(e => e.Id);
    private readonly RowIndex<ushort, MazeRuleRow> _rules = mazeRules.IndexBy(e => e.Id);

    public ValueTask OnHandleAsync(ServiceHandleContext context, PersonInfoReqRequest request)
    {
        // The person is always taken from the session, never from the request.
        if (world.Get<ClaimsComponent>(context.Player).Account != 0)
        {
            StaffOptions.ExpectForced(world, context.Player);
            world.Get<ServerSessionComponent>(context.Player)
                .Send(PersonSnapshotMapper.CreateCharacterInfoResponse(world, context.Player));
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, PersonEnterGameServerRequest request)
    {
        var session = world.Get<ServerSessionComponent>(context.Player);

        if (request.Session.Account != request.Account ||
            !await sessions.AnyAsync(e => e.Session == request.Session.Key))
        {
            session.Disconnect();
            return;
        }

        var mazeReserve = await mazeReserves
            .FindByIdAsync(request.Actor.Identifier.ToString(CultureInfo.InvariantCulture));

        // Nobody asked to enter a maze with this person, or the reservation has expired.
        if (mazeReserve is null)
        {
            LogNoReservation(logger, request.Account, request.Actor.Identifier);
            session.Disconnect();
            return;
        }

        // The reservation of another account stays: its owner still has to come.
        if (mazeReserve.Account != request.Account)
        {
            LogForeignReservation(logger, request.Account, request.Actor.Identifier, mazeReserve.Account);
            session.Disconnect();
            return;
        }

        // The reservation of another maze server stays: the person goes there.
        if (!mazeReserve.Admits(server.Value.Identifier))
        {
            LogOtherServer(logger, request.Account, request.Actor.Identifier, mazeReserve.Server);
            session.Disconnect();
            return;
        }

        if (!batches.TryGetAndCache(mazeReserve.Location, out var batch, out var type) || type != BatchType.Maze)
        {
            LogNoMazeBatch(logger, request.Account, request.Actor.Identifier, mazeReserve.Location);
            session.Disconnect();
            return;
        }

        // Everything the entry needs is looked up before the reservation is used up: a client that is turned away
        // for a row the tables do not have must not wait on the loop, and its reservation is not spent on it.
        if (!TryGetMazeInfo(_mazes, mazeReserve.Location, out var mazeInfo))
        {
            LogNoMazeInfo(logger, request.Account, request.Actor.Identifier, mazeReserve.Location);
            session.Disconnect();
            return;
        }

        // The server the person came from lets them go first, and writes what they changed there: a person is
        // in one world at a time, and is read from the database only after that.
        if (!await leases.TakeOverAsync(context.Player, request.Session.Key, request.Session.Account) || !world.IsAlive(context.Player))
        {
            session.Disconnect();
            return;
        }

        // What the person changed when it last left this server still waits for the database: it would be read older here.
        if (writes.Keeps(request.Actor.Identifier))
        {
            LogStillWritten(logger, request.Account, request.Actor.Identifier);
            session.Disconnect();
            return;
        }

        var entry = await factory
            .LoadPersonAtEntryAsync(request.Account, request.Actor.Identifier, context.CancellationToken);

        if (entry is null)
        {
            session.Disconnect();
            return;
        }

        var person = entry.Person;

        // The reservation lets one connection in: of two that came with it together, the one that takes it away enters,
        // so a person is never on a server twice.
        if (!await reservations.TakeAsync<MazeReserveCache>(request.Actor.Identifier))
        {
            LogNoReservation(logger, request.Account, request.Actor.Identifier);
            session.Disconnect();
            return;
        }

        world.Set(context.Player, new ClaimsComponent(request.Session));

        world.SetLogAccount(context.Player, request.Session.Account);


        world.Set(context.Player, new WorldComponent
        {
            Location = mazeReserve.Location,
            Position = new Vector3(mazeReserve.X, mazeReserve.Y, mazeReserve.Z),
            Rotation = mazeReserve.R,
            Jump = mazeReserve.Jump,
            Map = new MapValue
            {
                Location = mazeReserve.Location,
                Server = Gate
            }
        });

        // Every document of the person in one query: the features below take theirs from it until the entry is over.
        using var documents = await states.ReadAtEntryAsync(person.Id, context.CancellationToken);

        await inventories.LoadAsync(context.Player, person, context.CancellationToken);

        registry.PullPerson(context.Player, entry);

        // The slots of gestures the person does not own are written back without them.
        await registry.WriteCleanedGesturesAsync(context.Player, entry);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        // What the login did with the trade password on the server it came from holds here.
        await passwords.EnterAsync(context.Player, context.CancellationToken);

        // The skills are checked in the maze, and a character that starts in the prologue has seen no district to learn them.
        await skills.LoadAsync(context.Player, person.Id, person.Hero, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        prologue.Enter(context.Player, person);

        // How often the person entered the mazes today: this one counts the entry as the person comes in.
        await entryLimits.EnterAsync(context.Player, person.Id, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        // The climb of the tower: a stage of it counts and moves the climb.
        await tower.EnterAsync(context.Player, person.Id, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        // The buffs the person left the last server with come with it into the instance.
        await buffMemory.EnterAsync(context.Player, person.Id, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        // A party, or the channel of an open maze of the world, shares the instance its reservation names; a player alone gets
        // one of their own.
        var instance = mazeReserve.Instance == Guid.Empty ? Guid.NewGuid() : mazeReserve.Instance;
        var channel = WorldMazes.IsWorld(mazeInfo) ? Math.Max((byte)1, mazeReserve.World) : (byte)0;
        var maze = await EnterInstanceAsync(context.Player, instance, mazeReserve.Party, mazeReserve.Members, channel, mazeInfo, batch, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            if (maze is not null)
            {
                await instances.AbandonAsync(maze, context.Player);
            }

            return;
        }

        if (maze is null)
        {
            session.Disconnect();
            return;
        }

        world.Add(context.Player, maze);

        // The others find the player on the channel of the open maze, and a member of its party comes to that one.
        if (maze.IsWorld)
        {
            if (world.Has<WorldMazeChannelComponent>(context.Player))
            {
                world.Set(context.Player, new WorldMazeChannelComponent(maze.World));
            }

            else
            {
                world.Add(context.Player, new WorldMazeChannelComponent(maze.World));
            }
        }

        maze.FollowQuests(questCatalog);

        maze.Creatures.Vitals.Initialize(context.Player);
        gauges.Fill(context.Player);
        results.Start(context.Player, mazeInfo.Id);

        // The entry is counted and the item the maze asks for is taken; a player whose item is gone from the bag is sent away.
        if (!entryLimits.Entered(context.Player, mazeInfo.Id))
        {
            session.Disconnect();
            return;
        }

        // A client that was already playing reads the answer of the play scene; one from the character selection, the record.
        // Until it has taken the place in it, the client goes on sending the place of the map it left.
        MovementPace.PlaceTold(world, context.Player);

        if (request.FirstConnect)
        {
            StaffOptions.ExpectForced(world, context.Player);
        }

        session.Send(PersonSnapshotMapper.CreateEntryResponse(world, context.Player, request.FirstConnect));
        skills.Send(context.Player);
        creatureServices.Stats?.SendAll(context.Player);

        session.Send(PersonProfileServiceBase.CreateCommunityResponse(world.Get<CommunityComponent>(context.Player)));

        await questManager.EnterAsync(context.Player, person.Id, context.CancellationToken, prologue.QuestBehind(person));

        await miscState.EnterMazeAsync(context.Player, person.Id, context.CancellationToken);
        await achievements.EnterAsync(context.Player, person.Id, context.CancellationToken);
        await sharePoints.EnterMazeAsync(context.Player, person.Id, context.CancellationToken);
        await community.EnterAsync(context.Player);
        await roomBook.EnterAsync(context.Player, context.CancellationToken);

        // A room tells who may come in, and the client what stands in it.
        await roomService.ArriveAsync(context.Player, maze, mazeReserve.Room, mazeReserve.Return, mazeReserve.Friend, context.CancellationToken);

        // The client has the maze now: the count of the entries is told last.
        if (world.IsAlive(context.Player))
        {
            entryLimits.TellCount(context.Player, mazeInfo.Id);
            tower.Entered(context.Player, mazeInfo.Id);
        }
    }

    /// <summary>
    /// Joins the instance where it stands, or opens it when the player is the first to come. A maze whose instance is over
    /// by the time the player gets in, or that plays another maze, is opened anew.
    /// </summary>
    private async ValueTask<LuaMaze?> EnterInstanceAsync(Entity player, Guid instance, int party, int members, byte channel, MazeInfoRow mazeInfo, VBatchFile batch, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var maze = await instances.GetOrOpenAsync(instance, () => OpenAsync(player, instance, party, members, channel, mazeInfo, batch, cancellationToken));

            // The player may have left while the maze was opened.
            if (!world.IsAlive(player))
            {
                return maze;
            }

            // The member who was opening it left before it was open: this one opens it.
            if (maze is null)
            {
                continue;
            }

            if (maze.Maze != mazeInfo.Id)
            {
                instance = Guid.NewGuid();
                continue;
            }

            if (maze.Members.Contains(player) || maze.Join(player))
            {
                return maze;
            }
        }

        return null;
    }

    private async ValueTask<LuaMaze?> OpenAsync(Entity player, Guid instance, int party, int members, byte channel, MazeInfoRow mazeInfo, VBatchFile batch, CancellationToken cancellationToken)
    {
        var state = LuaState.Create();
        state.OpenStandardLibraries();

        LuaCompatibility.Apply(state);

        var table = new LuaTable
        {
            ["GetHelper"] = new LuaFunction((ctx, _) =>
            {
                ctx.Return(new LuaGameHelper(helperLogger));
                return ValueTask.FromResult(1);
            })
        };

        state.Environment["Soulworker"] = new LuaValue(table);


        // A few mazes have no script among the files of the client, and are played without one. The script is read and
        // compiled once, off the loop; each maze runs the compiled chunk in its own state.
        try
        {
            if (!await mazeScripts.RunAsync(state, mazeInfo.Script, cancellationToken))
            {
                LogNoScript(logger, mazeScripts.PathOf(mazeInfo.Script));
            }
        }

        // A script that does not load is no fault of the client: the maze runs without it.
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogScriptFailed(logger, e, mazeScripts.PathOf(mazeInfo.Script));
        }

        var (mesh, meshError) = await creatureServices.Meshes.GetAsync(mazeInfo.Batch);

        if (mesh is null)
        {
            LogNoNavigationMesh(logger, mazeInfo.Batch, meshError);
        }

        // Nobody to open the maze for any more: the player left while its script and mesh were read.
        if (!world.IsAlive(player))
        {
            return null;
        }

        var creatures = new LuaCreatureManager(world, batch, combatTables, creatureServices, creatureLogger, mesh);

        // The monsters are as strong as the party the maze was opened for makes them.
        creatures.StartParty(members);

        var maze = new LuaMaze(state, world, player, creatures, buffManager, questManager, batch, _interactions, skillActions, combatTables, mazeInfo, reports, creatureServices.Clock, mazeLogger)
        {
            Instance = instance,
            Party = party,
            World = channel,
            HiddenEvents = hiddenEvents,
            SceneAttacker = mazeInfo.Id > 0 && _rules.TryGet((ushort)mazeInfo.Id, out var rule) ? (int)rule.SceneAttacker : 0,
            UnityEvents = unityEvents,
            WaveChanceOf = boosters is null ? null : e => (int)boosters.GetValue(e, BoosterEffect.IncGroutonRate)
        };

        // In an open maze of the world the quests of the killer's party in the instance count its kills.
        if (maze.IsWorld && worldParties is not null)
        {
            maze.PartyOf = killer => worldParties.InMazeAsync(killer, maze);
        }

        // What happens in the instance is wired once, for every player who is in it then.
        // In an open maze of the world what a kill gives is the killer's alone.
        maze.MonsterKilled += (killer, monster, position) =>
        {
            if (maze.IsWorld)
            {
                rewards.OnKilled(killer, monster, position);
            }

            else
            {
                rewards.OnKilled(killer, PresentOf(maze), maze.Members, monster, position);
            }
        };
        maze.Completed += () => partyEvents.Completed(maze);
        partyEvents.ShareItems();
        maze.MonstersHit += results.OnMonstersHit;
        creatures.Vitals.HealthChanged += partyEvents.HealthChanged;
        creatures.Vitals.HealthChanged += results.OnHealthChanged;

        // A helper sent away, by whatever way, gives back the orb of a friend it wore.
        creatures.Helpers.Released += helper => helperGear.ReleaseOrb(helper.Owner, helper.Helper);

        await state.OnMazeCreatedAsync(maze, cancellationToken);

        return maze;
    }

    /// <summary>
    /// The players of the maze who stand to share what a kill gives: those still on their feet.
    /// </summary>
    private static Entity[] PresentOf(LuaMaze maze)
    {
        return maze.Members.Where(maze.Creatures.Vitals.IsAlive).ToArray();
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, PersonChangeServerRequest request)
    {
        await leaving
            .LeaveAsync(context.Player, request.Destination);
    }

    /// <summary>
    /// The row of the maze table for the location, or nothing when the table has none.
    /// </summary>
    public static bool TryGetMazeInfo(RowIndex<short, MazeInfoRow> table, short location, out MazeInfoRow info)
    {
        return table.TryGet(location, out info);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Account} came to a maze as person {Person} with no reservation, or with one that has expired, and is turned away")]
    private static partial void LogNoReservation(ILogger logger, int account, int person);

    [LoggerMessage(Level = LogLevel.Error, Message = "Account {Account} came to a maze as person {Person} while what that person changed when it left this server still waits for the database, and is turned away: its session should have stayed held")]
    private static partial void LogStillWritten(ILogger logger, int account, int person);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Account} came to a maze as person {Person}, but the reservation of that person belongs to account {ReservedAccount}, and it is turned away")]
    private static partial void LogForeignReservation(ILogger logger, int account, int person, int reservedAccount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Account} came to a maze as person {Person}, but the reservation sends that person to the maze server {Server}, and it is turned away")]
    private static partial void LogOtherServer(ILogger logger, int account, int person, Guid server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Account} came to a maze as person {Person}, but the location {Location} has no maze batch, and it is turned away")]
    private static partial void LogNoMazeBatch(ILogger logger, int account, int person, short location);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Account} came to a maze as person {Person}, but the maze table has no row for the location {Location}, and it is turned away")]
    private static partial void LogNoMazeInfo(ILogger logger, int account, int person, short location);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The maze {Maze} has no navigation mesh, its monsters walk where they like: {Error}")]
    private static partial void LogNoNavigationMesh(ILogger logger, string maze, string? error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The script {Script} of the maze failed to load, the maze runs without it")]
    private static partial void LogScriptFailed(ILogger logger, Exception exception, string script);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The script {Script} of the maze is missing, the maze runs without it")]
    private static partial void LogNoScript(ILogger logger, string script);
}
