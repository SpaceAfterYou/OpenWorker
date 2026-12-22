using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch;
using OpenWorker.Batch.Actions;
using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Types;
using OpenWorker.Extensions;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Maze.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Cache;
using OpenWorker.Hotspot.Messages.Response.Person.Values;
using OpenWorker.Hotspot.Messages.Response.Person.Values.Entries;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.MazeServer.Services;
using OpenWorker.Navigation;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;
using StackExchange.Redis;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The open maze of the world (District 6): everybody of a channel shares one instance, and its monsters come back after the time
/// of their box. The Redis rule needs Redis: set OPENWORKER_TEST_REDIS.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class WorldMazeTest
{
    private const short Gate = 1;
    private const short District6 = 30021;

    private static readonly (Guid Server, string Host, short Port) Unregistered = (Guid.Empty, "maze", 100);

    private static ConnectionMultiplexer? _redis;

    private static async Task<IConnectionMultiplexer> RedisAsync()
    {
        var connection = Environment.GetEnvironmentVariable("OPENWORKER_TEST_REDIS");

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive("OPENWORKER_TEST_REDIS is not set.");
        }

        return _redis ??= await ConnectionMultiplexer.ConnectAsync(new RedisOptions { ConnectionString = connection }.ToConfigurationOptions());
    }

    [ClassCleanup]
    public static void Cleanup()
    {
        _redis?.Dispose();
        _redis = null;
    }

    /// <summary>
    /// The first player of a channel opens the instance, the next ones of the channel are sent into it until it is full; the
    /// record follows the instance that holds it, and the next player after it ended opens a new one.
    /// </summary>
    [TestMethod]
    public async Task EverybodyOfAChannelIsSentIntoOneInstanceUntilItIsFull()
    {
        var redis = await RedisAsync();
        var directory = new WorldMazeDirectory(redis);
        var channel = PartyTest.People(1)[0];

        var first = await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2);
        var second = await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2);

        Assert.IsNotNull(first);
        Assert.AreEqual(first.Value.Instance, second?.Instance, "the second player of the channel is sent where the first is");
        Assert.AreEqual(2, second?.Players);
        Assert.IsNull(await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2), "a full instance takes nobody");

        var other = await directory.RouteAsync(Gate, District6, channel + 1, Unregistered, capacity: 2);

        Assert.AreNotEqual(first.Value.Instance, other?.Instance, "another channel has an instance of its own");

        Assert.IsFalse(await directory.HoldAsync(Gate, District6, channel, Guid.NewGuid(), Unregistered, 0), "another instance does not take the record");
        Assert.IsTrue(await directory.HoldAsync(Gate, District6, channel, first.Value.Instance, Unregistered, 1), "the instance renews its record");
        Assert.AreEqual(first.Value.Instance, (await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2))?.Instance,
            "the renewed count lets one more in");

        await directory.ReleaseAsync(Gate, District6, channel, Guid.NewGuid());

        Assert.IsNull(await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2),
            "the release of another instance leaves the record, full again");

        await directory.ReleaseAsync(Gate, District6, channel, first.Value.Instance);

        Assert.AreNotEqual(first.Value.Instance, (await directory.RouteAsync(Gate, District6, channel, Unregistered, capacity: 2))?.Instance,
            "the next player after the instance ended opens a new one");

        await directory.ReleaseAsync(Gate, District6, channel + 1, other!.Value.Instance);
    }

    private const int Sector = 20001;
    private const int Returning = 101;
    private const int Staying = 102;
    private const int Townsfolk = 103;
    private const int Grave = 104;
    private const int GraveRow = 5001;
    private const int Monster = 5000;
    private const ushort Shield = 900;

    private static string Vector(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0.000},{v.Y:0.000},{v.Z:0.000}");

    private static string Basic(int id, Vector3 low, Vector3 high) =>
        $"""<m_ID type="0" value="{id}" /> <m_iGenerateID type="0" value="{id}" /> <iLayerBitmask type="4" value="Common" /> <m_vPosTopLeft type="7" value="{Vector(low)}" /> <m_vPosBottomRight type="7" value="{Vector(high)}" /> <m_fRotation type="2" value="0.0000" /> <m_vSize type="7" value="{Vector(high - low)}" /> <m_bShowCustomEntity type="5" value="TRUE" /> <m_ColorLDR type="132" value="0,0,0,255" />""";

    private static string SectorBox() =>
        $"""<VSectorBox boxtype="eEventBoxType_Sector"> {Basic(Sector, Vector3.Zero, new Vector3(100000f))} <m_eType type="4" value="General" /> <m_szEnterLua type="12" value="" /> <m_eClearType type="4" value="None" /> <m_iClearKillRatio type="0" value="0" /> <m_szClearLua type="12" value="" /> <m_iSectorTitle type="0" value="0" /> <m_iSectorExitType type="4" value="Portal" /> <m_iSectorExitID type="0" value="0" /> <m_iRelativeSectorID type="0" value="0" /> <m_iConditionKillRatio_1Step type="0" value="0" /> <m_iConditionKillRatio_2Step type="0" value="0" /> <m_iConditionKillRatio_3Step type="0" value="0" /> <m_iConditionKillRatio_4Step type="0" value="0" /> <m_iConditionKillRatio_5Step type="0" value="0" /> </VSectorBox>""";

    /// <summary>
    /// A box that brings one monster in at once, with the respawn time given in milliseconds.
    /// </summary>
    private static string SpawnBox(int id, float respawn, string type = "Monster")
    {
        var text = new StringBuilder($"""<VMonsterSpawnBox boxtype="eEventBoxType_MonsterSpawn"> {Basic(id, new Vector3(500f, 500f, 0f), new Vector3(600f, 600f, 100f))} """);

        for (var slot = 1; slot <= 10; slot++)
        {
            var monster = slot == 1 ? Monster : 0;

            text.Append(CultureInfo.InvariantCulture, $"""<m_eType{slot} type="4" value="{type}" /> <m_iMonsterID{slot} type="0" value="{monster}" /> <m_iChance{slot} type="0" value="{(monster == 0 ? 0 : 10000)}" /> """);
        }

        text.Append(CultureInfo.InvariantCulture, $"""<m_eCreationPositionType type="4" value="Center" /> <m_eMoveType type="4" value="Free" /> <m_eCreationCondition type="4" value="Immediate" /> <m_CreationEffectFile type="12" value="" /> <m_fWaitCreationDelayTime type="2" value="0.0000" /> <m_fWaitCreationSequenceTime type="2" value="0.0000" /> <m_iWaitCreationMaxWave type="0" value="1" /> <m_iMaxEntityCount type="0" value="1" /> <m_eWaitCreationSequenceType type="4" value="All" /> <m_iWaypoint type="0" value="0" /> <m_iAggroGroupID type="0" value="0" /> <m_iAggroDistance type="0" value="0" /> <m_iAggroMaxCount type="0" value="0" /> <m_fLookRatio type="2" value="1.0000" /> <m_bShowSight type="5" value="FALSE" /> <m_szObjectKey type="12" value="" /> <m_eScriptType type="4" value="None" /> <m_iCheckScriptHP1 type="0" value="0" /> <m_iCheckScriptHP2 type="0" value="0" /> <m_iCheckScriptHP3 type="0" value="0" /> <m_iCheckScriptHP4 type="0" value="0" /> <m_iCheckScriptHP5 type="0" value="0" /> <m_iSectorID type="0" value="{Sector}" /> <m_ChangeSpawnAction type="12" value="" /> <m_ProtectionTarget type="0" value="0" /> <m_RespawnTime type="2" value="{respawn:0.0000}" /> <m_iStep type="0" value="1" /> <m_eRespawnType type="4" value="None" /> <m_iRespawnCondition type="0" value="0" /> <m_iGroupID type="0" value="0" /> </VMonsterSpawnBox>""");

        return text.ToString();
    }

    private static string StartBox(int id, Vector3 low) =>
        $"""<VStartEventBox boxtype="eEventBoxType_Start"> {Basic(id, low, low + new Vector3(10f))} <m_eSpawnType type="4" value="Random" /> </VStartEventBox>""";

    private static string Map() =>
        "<root><Batchs eventtype=\"EventBox\">" + SectorBox() + SpawnBox(Returning, 1000f) + SpawnBox(Staying, 0f) +
        StartBox(FirstStart, new Vector3(1000f, 1000f, 0f)) + StartBox(SecondStart, new Vector3(5000f, 5000f, 0f)) +
        "</Batchs><Batchs eventtype=\"EventPoint\"/></root>";

    private const int FirstStart = 3002101;
    private const int SecondStart = 3002102;

    /// <summary>
    /// A player who gets up at its safe place stands at the start box it came in by.
    /// </summary>
    [TestMethod]
    public void TheSafePlaceIsTheStartBoxThePlayerCameInBy()
    {
        var world = World.Create();

        try
        {
            var player = world.Create(
                new ActorComponent(1, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = new Vector3(100f, 100f, 0f), Rotation = 0f, Jump = SecondStart });
            var maze = TestMazes.Create(world, player, map: Map(), channel: 1);

            maze.ReturnToStart(player);

            var place = world.Get<WorldComponent>(player).Position;

            Assert.IsTrue(place.X is >= 5000f and <= 5010f && place.Y is >= 5000f and <= 5010f, $"stands in the box it came in by, at {place}");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// What the map brings comes out as the first player arrives; a monster of a box with a respawn time comes back that many
    /// milliseconds of game time after it falls, one of a box without stays dead, and the sector never clears.
    /// </summary>
    [TestMethod]
    public async Task AMonsterOfAnOpenMazeComesBackAfterTheTimeOfItsBox()
    {
        var world = World.Create();

        try
        {
            var time = new FakeTimeProvider();
            var clock = TestMazes.Clock(time);
            var player = world.Create(
                new ActorComponent(1, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = new Vector3(100f, 100f, 0f), Rotation = 0f, Jump = 0 });
            var maze = TestMazes.Create(world, player, clock: clock, map: Map(), channel: 1);

            int Living() => maze.Creatures.FindMonsters((_, _) => true).Length;

            void Run(TimeSpan span)
            {
                for (var passed = TimeSpan.Zero; passed < span; passed += SimulationClock.Period)
                {
                    time.Advance(SimulationClock.Period);
                    clock.Tick();
                }
            }

            Assert.IsTrue(maze.TryStart());
            Assert.AreEqual(2, Living(), "every box brings its monster at once");

            await maze.ClearSectorAsync(Sector);

            Assert.AreEqual(0, Living());
            Assert.AreEqual(0, maze.Progress.Cleared.Count, "nothing clears in an open maze");
            Assert.IsFalse(maze.IsComplete);

            Run(TimeSpan.FromMilliseconds(900));

            Assert.AreEqual(0, Living(), "the monster is not back before its time");

            Run(TimeSpan.FromMilliseconds(200));

            var back = maze.Creatures.FindMonsters((_, _) => true);

            Assert.HasCount(1, back, "the monster of the box with a respawn time is back, the other stays dead");
            Assert.AreEqual(Monster, world.Get<CreatureComponent>(back[0]).Identifier);
            Assert.AreEqual(Returning, world.Get<NonPlayableCreatureComponent>(back[0]).SpawnBox);

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private sealed class Party(params int[] members) : IPartyRoster
    {
        public ValueTask<IReadOnlyList<int>> MembersAsync(int person) =>
            ValueTask.FromResult<IReadOnlyList<int>>(members.Contains(person) ? members : []);

        public ValueTask<PartyView?> PartyAsync(int person) =>
            ValueTask.FromResult(members.Contains(person) ? new PartyView(1, members[0], members) : null);
    }

    /// <summary>
    /// Where the persons are, as the servers wrote it.
    /// </summary>
    private sealed class Presence(params PresenceRecord[] records) : IPresenceStore
    {
        public ValueTask SetAsync(PresenceRecord record, TimeSpan lifetime) => ValueTask.CompletedTask;

        public ValueTask RemoveAsync(PresenceRecord record) => ValueTask.CompletedTask;

        public ValueTask<PresenceRecord?> GetAsync(int person) => ValueTask.FromResult(records.FirstOrDefault(e => e.Person == person));

        public ValueTask<PresenceRecord?> GetByNameAsync(string name) => ValueTask.FromResult<PresenceRecord?>(null);

        public ValueTask<IReadOnlyList<PresenceRecord?>> GetManyAsync(IReadOnlyList<int> persons) =>
            ValueTask.FromResult<IReadOnlyList<PresenceRecord?>>(persons.Select(e => records.FirstOrDefault(r => r.Person == e)).ToArray());
    }

    /// <summary>
    /// A member of a party goes to the channel where another member already plays the open maze, not to its own.
    /// </summary>
    [TestMethod]
    public async Task APartyMemberGoesToTheChannelWhereAMemberAlreadyPlays()
    {
        var redis = await RedisAsync();
        var directory = new WorldMazeDirectory(redis);
        var world = World.Create();

        // A gate of its own, so the records of the other tests do not meet these.
        const short gate = Gate + 40;

        try
        {
            var channels = new ServiceChannels(Options.Create(new ChannelOptions { From = 1, To = 3 }), world);
            var player = world.Create(new ActorComponent(1, ActorType.User), new ChannelMemberComponent(0));
            var member = new PresenceRecord(Guid.NewGuid(), 2, "Member", 1, 20, District6, 3, true, 0, 0);
            var routes = new WorldMazeRoutes(world, new WorldMazes(TestMazes.None<MazeInfoRow>()), directory,
                Options.Create(new GateOptions { Id = gate }), NullLogger<WorldMazeRoutes>.Instance, channels, new Party(1, 2), new Presence(member));

            var routed = await routes.RouteAsync(player, District6, Unregistered);

            Assert.AreEqual(3, routed?.Channel, "the member goes where the other member plays");

            await directory.ReleaseAsync(gate, District6, 3, routed!.Value.Route.Instance);
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// What the others read as the channel of a player: in the open maze of the world the channel of its instance, whatever channels
    /// the maze server holds (it has one, numbered 0, for every player); in a district the channel the player is on.
    /// </summary>
    [TestMethod]
    public void ThePresenceOfAPlayerNamesTheChannelOfTheOpenMazeItPlays()
    {
        var world = World.Create();

        try
        {
            var batches = new BatchManager(new MazeResourceProvider(TestMazes.None<MazeInfoRow>()), new DistrictResourceProvider(TestMazes.None<DistrictRow>()));
            var maze = new PersonPresenceSource(world, new ServiceChannels(Options.Create(new ChannelOptions { From = 0, To = 0 }), world), batches,
                NullLogger<PersonPresenceSource>.Instance);
            var district = new PersonPresenceSource(world, new ServiceChannels(Options.Create(new ChannelOptions { From = 1, To = 3 }), world), batches,
                NullLogger<PersonPresenceSource>.Instance);

            var player = world.Create(
                new ActorComponent(1, ActorType.User),
                new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
                new WorldComponent { Location = District6, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new ChannelMemberComponent(0),
                new WorldMazeChannelComponent(3));
            var walker = world.Create(
                new ActorComponent(2, ActorType.User),
                new PersonInfoComponent { Name = "Lily", Hero = Hero.Lily },
                new WorldComponent { Location = District6, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new ChannelMemberComponent(1),
                new WorldMazeChannelComponent(0));

            Assert.AreEqual(3, maze.Describe(player, Guid.NewGuid()).Channel, "the player of the open maze is on the channel of its instance");
            Assert.AreEqual(2, district.Describe(walker, Guid.NewGuid()).Channel, "a player of a district is on the channel it stands on");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private sealed class RecordingReporter : MazeReporter
    {
        public RecordingReporter() : base(null!, null!, null!, null!, null!, null!)
        {
        }

        public List<Entity> Killed { get; } = [];

        public List<Entity> PartyKilled { get; } = [];

        public List<int> Cubes { get; } = [];

        public override ValueTask MonsterKilledAsync(Entity player, int monster, uint conditions)
        {
            Killed.Add(player);

            return ValueTask.CompletedTask;
        }

        public override ValueTask PartyMonsterKilledAsync(Entity player, int monster)
        {
            PartyKilled.Add(player);

            return ValueTask.CompletedTask;
        }

        public override void RegisterCube(Entity player, int box, int interaction, TimeSpan duration)
        {
            Cubes.Add(box);
        }
    }

    private static Entity Player(World world, int person, Vector3 position, RecordingConnection? connection = null) =>
        world.Create(
            new ActorComponent(person, ActorType.User),
            new ServerSessionComponent(connection ?? new RecordingConnection()),
            new WorldComponent { Location = District6, Position = position, Rotation = 0f, Jump = 0 });

    /// <summary>
    /// A kill in an open maze counts in full for the killer, and for the quests of the members of its party in the instance;
    /// the others in the instance hear nothing of it.
    /// </summary>
    [TestMethod]
    public async Task AKillInAnOpenMazeCountsForTheQuestsOfTheKillersPartyInIt()
    {
        var world = World.Create();

        try
        {
            var killer = Player(world, 1, Vector3.Zero);
            var member = Player(world, 2, Vector3.Zero);
            var stranger = Player(world, 3, Vector3.Zero);
            var reports = new RecordingReporter();
            var maze = TestMazes.Create(world, killer, reports: reports, channel: 1);

            Assert.IsTrue(maze.Join(member));
            Assert.IsTrue(maze.Join(stranger));

            maze.PartyOf = _ => ValueTask.FromResult<IReadOnlyList<Entity>>([killer, member]);

            await maze.ReportKillAsync(killer, 4242, 0);

            CollectionAssert.AreEqual(new[] { killer }, reports.Killed, "the kill is the killer's");
            CollectionAssert.AreEqual(new[] { member }, reports.PartyKilled, "the quests of its party in the instance count it");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private const string CubeMap =
        """<root><Batchs eventtype="EventBox"><VInterActionBox boxtype="eEventBoxType_InteractionObjectBox"> <m_ID type="0" value="101" /> <m_iGenerateID type="0" value="101" /> <iLayerBitmask type="4" value="Common" /> <m_vPosTopLeft type="7" value="0.000,0.000,0.000" /> <m_vPosBottomRight type="7" value="100.000,100.000,100.000" /> <m_fRotation type="2" value="0.0000" /> <m_vSize type="7" value="100.000,100.000,100.000" /> <m_bShowCustomEntity type="5" value="TRUE" /> <m_ColorLDR type="132" value="0,0,0,255" /> <m_iInteractionID type="0" value="50050" /> <m_sObjectKey type="12" value="UpTown_VaccumCube_1" /> </VInterActionBox></Batchs><Batchs eventtype="EventPoint"/></root>""";

    /// <summary>
    /// The open maze of the world shows none of the cubes its map places, neither as cubes nor as objects; another maze has
    /// them.
    /// </summary>
    [TestMethod]
    public void AnOpenMazeShowsNoCubes()
    {
        var world = World.Create();

        try
        {
            var player = Player(world, 1, Vector3.Zero);
            var reports = new RecordingReporter();
            var cube = new ReadOnlyCollection<InteractionObjectRow>(
                [TestRows.Build<InteractionObjectRow>(("Id", 50050), ("ObjectType", (byte)2), ("EnableState", (byte)1), ("ShowSight", (byte)1))]);
            var open = TestMazes.Create(world, player, reports: reports, map: CubeMap, channel: 1, interactions: cube);
            var other = TestMazes.Create(world, player, reports: reports, map: CubeMap, interactions: cube);

            Assert.IsEmpty(open.ObjectsFor(player), "the client is told of no cube box");
            Assert.IsFalse(open.TryGetObject(player, 101, out _), "a click finds no object");
            Assert.HasCount(1, other.ObjectsFor(player));

            open.RegisterCubes(player);

            Assert.IsEmpty(reports.Cubes, "no cube in the open maze");

            other.RegisterCubes(player);

            CollectionAssert.AreEqual(new[] { 101 }, reports.Cubes, "the same map elsewhere has its cube");

            open.Close();
            other.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// In an open maze only the players around see each other: a far one sees nothing of a player and is not told it came; when
    /// it comes near, both are told about each other, and from then on it sees what the other does.
    /// </summary>
    [TestMethod]
    public async Task InAnOpenMazeOnlyThePlayersAroundSeeEachOther()
    {
        var world = World.Create();

        try
        {
            const float cell = WorldOptions.DefaultVisibilityRadius;

            var provider = ChannelMembers.Provider();
            var nearConnection = new RecordingConnection();
            var farConnection = new RecordingConnection();
            var near = Placed(world, provider, nearConnection, 1, new Vector3(100f, 100f, 0f));
            var far = Placed(world, provider, farConnection, 2, new Vector3(cell * 4f, 100f, 0f));
            var maze = TestMazes.Create(world, near, channel: 1);
            var sight = new WorldMazeSight(world);
            var audience = new MazeAudience(world, sight);

            Assert.IsTrue(maze.Join(far));

            world.Add(near, maze);
            world.Add(far, maze);

            sight.Arrive(near, maze);
            sight.Arrive(far, maze);

            var came = default(WorldInInfoPcResponse).Opcode.Value;
            var acted = new MovementTransportOffResponse { Actor = new ActorValue(0, ActorType.User) }.Opcode.Value;

            audience.Nearby(near, new MovementTransportOffResponse { Actor = new ActorValue(1, ActorType.User) });
            audience.Nearby(far, new MovementTransportOffResponse { Actor = new ActorValue(2, ActorType.User) });

            await MetricAssertions.UntilAsync(() => Opcodes(farConnection).Contains(acted), "the far player hears itself");

            Assert.IsFalse(Opcodes(farConnection).Contains(came), "the far player is not told about the other");
            Assert.AreEqual(1, Opcodes(farConnection).Count(e => e == acted), "the far player does not hear the other");

            world.Set(far, world.Get<WorldComponent>(far) with { Position = new Vector3(cell + 100f, 100f, 0f) });
            audience.Relocate(far, new Vector3(cell + 100f, 100f, 0f));

            await MetricAssertions.UntilAsync(() => Opcodes(nearConnection).Contains(came) && Opcodes(farConnection).Contains(came),
                "the two come into sight of each other");

            audience.Nearby(far, new MovementTransportOffResponse { Actor = new ActorValue(2, ActorType.User) });

            await MetricAssertions.UntilAsync(() => Opcodes(nearConnection).Count(e => e == acted) == 2, "the near player sees what the other does now");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// An open maze with one monster standing in the first cell of the map, and a player near it and one far from it.
    /// </summary>
    private sealed class SightArena : IDisposable
    {
        public const float Cell = WorldOptions.DefaultVisibilityRadius;

        // One buff that lasts long enough not to run out in a test.
        private static readonly ReadOnlyCollection<BuffRow> ShieldRows = new(
        [
            TestRows.Build<BuffRow>(
                ("Id", Shield), ("AllowedPlaces", 10), ("Kind", (byte)BuffKind.Buff), ("Effect", (ushort)BuffEffect.Stats), ("Group", Shield), ("SuccessRate", 10000),
                ("Grade", (byte)1), ("DurationMilliseconds", 10000), ("OverlapCount", (byte)1))
        ]);

        private readonly FakeTimeProvider _time = new();
        private readonly SimulationClock _clock;

        public SightArena(DirectoryInfo folder)
        {
            // A monster that looks for nobody: only the test makes it walk.
            File.WriteAllText(Path.Join(folder.FullName, "Ai_Still.lua"),
                "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\n  ai:SetFindEnemyInfo(0, 1.0, 100.0)\nend\n");

            _clock = TestMazes.Clock(_time);

            var monsters = new ReadOnlyCollection<MonsterRow>([TestRows.Build<MonsterRow>(("Id", WorldMazeTest.Monster), ("AiScript", "Ai_Still"))]);
            var skills = TestMazes.None<SkillRow>();
            var combat = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills, TestMazes.None<CharacterInfoRow>());
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, folder.FullName), new MonsterBehaviorTables(monsters, skills),
                new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), _clock, new NavMeshProvider());
            var batch = TestMazes.Map("<root><Batchs eventtype=\"EventBox\">" + SectorBox() + SpawnBox(Staying, 0f) + SpawnBox(Townsfolk, 0f, "NPC") +
                $"""<VInterActionBox boxtype="eEventBoxType_InteractionObjectBox"> {Basic(Grave, Vector3.Zero, new Vector3(100f))} <m_iInteractionID type="0" value="{GraveRow}" /> <m_sObjectKey type="12" value="Grave" /> </VInterActionBox>""" + "</Batchs><Batchs eventtype=\"EventPoint\"/></root>");
            var provider = ChannelMembers.Provider();

            World = World.Create();
            NearConnection = new RecordingConnection();
            FarConnection = new RecordingConnection();
            Near = Placed(World, provider, NearConnection, 1, new Vector3(100f, 100f, 0f));
            Far = Placed(World, provider, FarConnection, 2, new Vector3(Cell * 4f, 100f, 0f));
            Creatures = new LuaCreatureManager(World, batch, combat, services);
            var graves = new ReadOnlyCollection<InteractionObjectRow>(
                [TestRows.Build<InteractionObjectRow>(("Id", GraveRow), ("EnableState", 1), ("ShowSight", 1), ("ChangeShowSights", (byte)1), ("CoolTime", 100))]);

            Maze = TestMazes.Create(World, Near, batch: batch, creatures: Creatures, buffs: new BuffManager(ShieldRows), tables: combat, clock: _clock, channel: 1,
                interactions: graves);
            Sight = new WorldMazeSight(World);
            Audience = new MazeAudience(World, Sight);

            Assert.IsTrue(Maze.Join(Far));

            World.Add(Near, Maze);
            World.Add(Far, Maze);
        }

        public World World { get; }
        public LuaMaze Maze { get; }
        public LuaCreatureManager Creatures { get; }
        public WorldMazeSight Sight { get; }
        public MazeAudience Audience { get; }
        public Entity Near { get; }
        public Entity Far { get; }
        public RecordingConnection NearConnection { get; }
        public RecordingConnection FarConnection { get; }
        public Entity Monster { get; private set; }
        public MonsterBody Body => Creatures.BodyOf(Monster)!;
        public int Actor => World.Get<ActorComponent>(Monster).Identifier;

        /// <summary>
        /// The near player loads the maze as the maze service has it: it is placed, then the maze starts and brings the monster. The far
        /// player comes after, and is shown what is around it.
        /// </summary>
        public void Start()
        {
            Sight.Arrive(Near, Maze);

            Assert.IsTrue(Maze.TryStart());

            Monster = Creatures.FindMonsters((_, _) => true).Single();

            Sight.Arrive(Far, Maze);
            Creatures.ShowAllTo(Far);
        }

        public Task SettleAsync(Entity player, RecordingConnection connection) => QueueMarker.SettleAsync(World.Get<ServerSessionComponent>(player), connection);

        public void Walk(Entity player, Vector3 position)
        {
            World.Set(player, World.Get<WorldComponent>(player) with { Position = position });
            Audience.Relocate(player, position);
        }

        public void Advance(int steps)
        {
            for (var index = 0; index < steps; index++)
            {
                _time.Advance(SimulationClock.Period);
                _clock.Tick();
                Creatures.Step(SimulationClock.Period);
            }
        }

        /// <summary>
        /// The near player uses the object of the maze, and the maze runs until it has cooled.
        /// </summary>
        public void UseGrave()
        {
            Assert.IsTrue(Maze.TryGetObject(Near, Grave, out var value));

            Maze.TellUse(Near, Grave, new MazeInteractionRunResponse { Result = 0, Interaction = Maze.UseObject(Near, value) });

            _time.Advance(TimeSpan.FromMilliseconds(150));
            Maze.Advance(SimulationClock.Period);
        }

        public void Dispose()
        {
            Maze.Close();
            World.Destroy(World);
        }
    }

    /// <summary>
    /// A townsman is told like a monster: to the player who sees it, again to one who walks up to it, and as gone to one who
    /// walks away.
    /// </summary>
    [TestMethod]
    public Task ATownsmanIsToldOnlyToThePlayersWhoSeeIt() => WithSightAsync(async arena =>
    {
        arena.Start();

        await MetricAssertions.UntilAsync(() => Told(arena.NearConnection, WorldOpcode.OtherInfosNpc).Length == 1, "the near player is shown the townsman");

        Assert.IsEmpty(Told(arena.FarConnection, WorldOpcode.OtherInfosNpc), "the far player is shown no townsman");

        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OtherInfosNpc).Length == 1, "the player who walks up is shown the townsman");

        arena.Walk(arena.Far, new Vector3(SightArena.Cell * 4f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OutInfoNpc).Length == 1, "the player is told the townsman is gone");

        Assert.HasCount(1, Told(arena.FarConnection, WorldOpcode.OutInfoNpc)[0].Actors);
        Assert.IsEmpty(Told(arena.NearConnection, WorldOpcode.OutInfoNpc), "the player who stays near is told nothing");
    });

    private static int Objects(RecordingConnection connection, MazeOpcode opcode) =>
        connection.Frames.Select(PlayerFrame.Open).Count(e => e.Is(GroupOpcode.Maze, (byte)opcode));

    /// <summary>
    /// The use of an object and its turning on again are told to the players who see it; one who walks up to it later is told
    /// how it is now.
    /// </summary>
    [TestMethod]
    public Task AnObjectIsToldOnlyToThePlayersWhoSeeIt() => WithSightAsync(async arena =>
    {
        arena.Start();
        arena.UseGrave();

        await MetricAssertions.UntilAsync(() => Objects(arena.NearConnection, MazeOpcode.eSUB_CMD_INTERACTION_ENABLE) == 1, "the near player sees it turn on again");

        Assert.AreEqual(1, Objects(arena.NearConnection, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_RUN));
        Assert.AreEqual(0, Objects(arena.FarConnection, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_RUN), "the far player hears nothing of the use");
        Assert.AreEqual(0, Objects(arena.FarConnection, MazeOpcode.eSUB_CMD_INTERACTION_ENABLE));

        Assert.IsTrue(arena.Maze.TryGetObject(arena.Far, Grave, out var grave));

        arena.Maze.TellUse(arena.Far, Grave, new MazeInteractionRunResponse { Result = 0, Interaction = grave });

        await MetricAssertions.UntilAsync(() => Objects(arena.FarConnection, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_RUN) == 1,
            "the player who used it is answered, out of sight of it or not");

        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Objects(arena.FarConnection, MazeOpcode.eSUB_CMD_INTERACTION_INFOS) == 1, "the player who walks up is told the object");
    });

    private static async Task WithSightAsync(Func<SightArena, Task> test)
    {
        var folder = Directory.CreateTempSubdirectory();

        try
        {
            using var arena = new SightArena(folder);

            await test(arena);
        }

        finally
        {
            folder.Delete(true);
        }
    }

    private static PlayerFrame[] Told(RecordingConnection connection, WorldOpcode opcode) =>
        connection.Frames.Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.World, (byte)opcode)).ToArray();

    /// <summary>
    /// The buffs the arrival of a player holds, as the client reads them.
    /// </summary>
    private static StatusEffectValueEntry[] ShownWith(RecordingConnection connection, int actor)
    {
        var arrival = Told(connection, WorldOpcode.InInfoPc).Single(e => e.Actor == actor);
        var reader = new PacketReader(arrival.Body);

        return PersonValue.Read(ref reader).StatusEffects;
    }

    private static int Buffs(RecordingConnection connection, int actor) =>
        connection.Frames.Select(PlayerFrame.Open).Count(e => e.Is(GroupOpcode.Skill, (byte)SkillOpcode.BuffUpdateBt) && e.Actor == actor);

    private static int Walks(RecordingConnection connection) =>
        connection.Frames.Select(PlayerFrame.Open).Count(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.MoveBt));

    /// <summary>
    /// In an open maze a monster is told, and what it does goes, to the players who see it and to nobody else: the player far away
    /// is shown nothing when it comes in and hears nothing of the monster.
    /// </summary>
    [TestMethod]
    public Task AMonsterIsToldOnlyToThePlayersWhoSeeIt() => WithSightAsync(async arena =>
    {
        arena.Start();

        Assert.IsTrue(arena.Body.MoveTo(arena.World.Get<WorldComponent>(arena.Monster).Position + new Vector3(2000f, 0f, 0f), run: true));

        arena.Advance(10);

        await MetricAssertions.UntilAsync(() => Walks(arena.NearConnection) > 0, "the near player sees the monster walk");
        await arena.SettleAsync(arena.Far, arena.FarConnection);

        Assert.HasCount(1, Told(arena.NearConnection, WorldOpcode.OtherInfosMonster), "the near player is shown the monster when it appears");
        Assert.IsEmpty(Told(arena.FarConnection, WorldOpcode.OtherInfosMonster), "the far player is shown no monster");
        Assert.AreEqual(0, Walks(arena.FarConnection), "the far player hears nothing of the walk");
    });

    /// <summary>
    /// A player who comes into the sight of a monster is shown it as a player who comes in late is: the monster, then the walk it is
    /// on from where it is.
    /// </summary>
    [TestMethod]
    public Task APlayerWhoComesIntoSightOfAMonsterIsShownItWithItsWalk() => WithSightAsync(async arena =>
    {
        arena.Start();

        Assert.IsTrue(arena.Body.MoveTo(arena.World.Get<WorldComponent>(arena.Monster).Position + new Vector3(2000f, 0f, 0f), run: true));

        arena.Advance(10);

        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OtherInfosMonster).Length == 1 && Walks(arena.FarConnection) > 0,
            "the player is shown the monster and its walk");

        var walk = arena.FarConnection.Frames.Select(PlayerFrame.Open).First(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.MoveBt));

        Assert.AreEqual(arena.World.Get<WorldComponent>(arena.Monster).Position.X, walk.X, 1f, "the walk starts where the monster is");
    });

    /// <summary>
    /// A player who goes out of the sight of a monster is told it is gone, as the others around are not.
    /// </summary>
    [TestMethod]
    public Task APlayerWhoGoesOutOfSightOfAMonsterIsToldItIsGone() => WithSightAsync(async arena =>
    {
        arena.Start();
        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OtherInfosMonster).Length == 1, "the player is shown the monster");

        arena.Walk(arena.Far, new Vector3(SightArena.Cell * 4f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OutInfoMonster).Length == 1, "the player is told the monster is gone");

        CollectionAssert.AreEqual(new[] { arena.Actor }, Told(arena.FarConnection, WorldOpcode.OutInfoMonster)[0].Actors);
        await arena.SettleAsync(arena.Near, arena.NearConnection);

        Assert.IsEmpty(Told(arena.NearConnection, WorldOpcode.OutInfoMonster), "the player who stays near is told nothing");
    });

    /// <summary>
    /// A monster that crosses the edge of a cell comes into the sight of the players of the cells it comes to, with what it does
    /// there, and out of the sight of those of the cells it leaves.
    /// </summary>
    [TestMethod]
    public Task AMonsterThatCrossesTheEdgeOfACellIsToldToThoseWhoComeToSeeItAndRemovedFromThoseWhoDoNot() => WithSightAsync(async arena =>
    {
        arena.Start();
        arena.Walk(arena.Far, new Vector3((SightArena.Cell * 5f) + 100f, 100f, 0f));

        await arena.SettleAsync(arena.Far, arena.FarConnection);

        Assert.IsEmpty(Told(arena.FarConnection, WorldOpcode.OtherInfosMonster), "the player is too far to be shown the monster");

        arena.Body.Teleport(new Vector3((SightArena.Cell * 3f) + 100f, 550f, 0f));
        arena.Advance(1);

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.InInfoMonster).Length == 1 && Told(arena.NearConnection, WorldOpcode.OutInfoMonster).Length == 1,
            "the one who comes to see the monster is shown it and the one who no longer does is told it is gone");

        CollectionAssert.AreEqual(new[] { arena.Actor }, Told(arena.NearConnection, WorldOpcode.OutInfoMonster)[0].Actors);
    });

    /// <summary>
    /// A monster that comes into the sight of a player, by the player walking up to it or the monster walking up to the player, is
    /// shown with the buffs it carries: a buff it was given while the player saw nothing of it is not lost, and a player who loads
    /// the maze is not shown the buffs of a monster it does not see.
    /// </summary>
    [TestMethod]
    public Task AMonsterThatComesIntoSightIsShownWithItsBuffs() => WithSightAsync(async arena =>
    {
        arena.Start();
        arena.World.Set(arena.Monster, arena.World.Get<CreatureComponent>(arena.Monster) with { Health = 1000 });

        Assert.IsTrue(arena.Maze.Buffs.Give(arena.Monster, Shield, 0, roll: false));

        await MetricAssertions.UntilAsync(() => Buffs(arena.NearConnection, arena.Actor) == 1, "the player who sees the monster is told its buff");

        arena.Creatures.ShowAllTo(arena.Far);

        // The player walks up to it: the monster, then what it carries.
        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Buffs(arena.FarConnection, arena.Actor) >= 1, "the player is shown the buff of the monster");

        var frames = arena.FarConnection.Frames.Select(PlayerFrame.Open).ToList();
        var shown = frames.FindIndex(e => e.Is(GroupOpcode.World, (byte)WorldOpcode.OtherInfosMonster));
        var buff = frames.FindIndex(e => e.Is(GroupOpcode.Skill, (byte)SkillOpcode.BuffUpdateBt) && e.Actor == arena.Actor);

        Assert.IsGreaterThanOrEqualTo(0, shown, "the player is shown the monster");
        Assert.IsGreaterThan(shown, buff, "the buff comes after the monster");

        // The player goes away and the monster walks up to it.
        arena.Walk(arena.Far, new Vector3(SightArena.Cell * 4f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.OutInfoMonster).Length == 1, "the player is told the monster is gone");

        arena.Body.Teleport(new Vector3((SightArena.Cell * 3f) + 100f, 550f, 0f));
        arena.Advance(1);

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.InInfoMonster).Length == 1 && Buffs(arena.FarConnection, arena.Actor) == 2,
            "the monster that comes to the player is shown with its buff");
    });

    /// <summary>
    /// Two players who come into each other's sight are shown with the buffs each carries: the arrival of a player holds the
    /// buffs it has, as the client puts them on the player when it makes it, and a player out of sight is told nothing of them.
    /// </summary>
    [TestMethod]
    public Task APlayerThatComesIntoSightIsShownWithItsBuffs() => WithSightAsync(async arena =>
    {
        const int near = 1;
        const int far = 2;

        arena.Start();

        // Only a player who is alive takes a buff.
        foreach (var player in new[] { arena.Near, arena.Far })
        {
            arena.World.Set(player, arena.World.Get<AbilityComponent>(player) with { Health = new AbilityComponentEntry { Current = 100, Max = 100 } });

            Assert.IsTrue(arena.Maze.Buffs.Give(player, Shield, 0, roll: false));
        }

        await arena.SettleAsync(arena.Far, arena.FarConnection);

        Assert.IsEmpty(Told(arena.FarConnection, WorldOpcode.InInfoPc), "the far player is not shown the near one");

        arena.Walk(arena.Far, new Vector3(SightArena.Cell + 100f, 100f, 0f));

        await MetricAssertions.UntilAsync(() => Told(arena.FarConnection, WorldOpcode.InInfoPc).Length == 1 && Told(arena.NearConnection, WorldOpcode.InInfoPc).Length == 1,
            "the two come into sight of each other");

        foreach (var (connection, actor) in new[] { (arena.FarConnection, near), (arena.NearConnection, far) })
        {
            var buffs = ShownWith(connection, actor);

            Assert.HasCount(1, buffs, "the arrival holds the buff of the player");
            Assert.AreEqual(Shield, buffs[0].Id);
            Assert.AreEqual((byte)1, buffs[0].Count);
            Assert.IsGreaterThan(0f, buffs[0].Time);
        }
    });

    private static Entity Placed(World world, OpenWorker.DependencyInjection.ArchComponentProvider provider, RecordingConnection connection, int person, Vector3 position)
    {
        var player = ChannelMembers.Create(world, provider, connection, person);

        world.Set(player, new ActorComponent(person, ActorType.User));
        world.Set(player, new WorldComponent { Location = District6, Position = position, Rotation = 0f, Jump = 0 });

        return player;
    }

    private static short[] Opcodes(RecordingConnection connection) =>
        connection.Frames.Select(PlayerFrame.Open).Select(e => e.Opcode.Value).ToArray();
}
