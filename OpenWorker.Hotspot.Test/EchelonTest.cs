using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;
using Arch.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Commands;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Persons;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Boosters;
using OpenWorker.Gameplay.Modules.Boosters.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Boosters.Enums;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Server.Common;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The echelon: a rank of the account that a character at the level that starts it fills with what it gains, and that a
/// character below the level has as a booster. The tables are small ones made for the test; the sizes of the client's own
/// are checked by the table tests.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EchelonTest
{
    private const byte Start = EchelonService.StartLevel;

    // The levels of the echelon: one asks for 100, the next for 200, the last for nothing.
    private const int FirstNeed = 100;
    private const int SecondNeed = 200;

    // The boosters of the levels, one group of which only one is on at a time.
    private const short FirstBooster = 101;
    private const short SecondBooster = 102;
    private const short ThirdBooster = 103;

    private static ReadOnlyCollection<EchelonRow> Levels() => new(
    [
        TestRows.Build<EchelonRow>(("Id", (byte)1), ("Experience", FirstNeed)),
        TestRows.Build<EchelonRow>(("Id", (byte)2), ("Experience", SecondNeed)),
        TestRows.Build<EchelonRow>(("Id", (byte)3))
    ]);

    private static EchelonRuleRow Rule(byte level, short booster, bool last)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);

        writer.Write(level);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write(0);
        writer.Write((ushort)booster);
        writer.Write((byte)(last ? 2 : 1));
        writer.Write(0u);
        writer.Flush();
        stream.Position = 0;

        return new EchelonRuleRow(new BinaryReader(stream, Encoding.Unicode));
    }

    private static ReadOnlyCollection<EchelonRuleRow> Rules() => new(
    [
        Rule(1, FirstBooster, false),
        Rule(2, SecondBooster, false),
        Rule(3, ThirdBooster, true)
    ]);

    private static BoosterCatalog BoosterTable() => BoosterCatalog.From(
    [
        new BoosterDefinition(FirstBooster, 101, BoosterTime.Endless, 0, [new BoosterEffectValue(BoosterEffect.IncExp, BoosterApply.Rate, 500)]),
        new BoosterDefinition(SecondBooster, 101, BoosterTime.Endless, 0, [new BoosterEffectValue(BoosterEffect.IncExp, BoosterApply.Rate, 1000)]),
        new BoosterDefinition(ThirdBooster, 101, BoosterTime.Endless, 0, [new BoosterEffectValue(BoosterEffect.IncExp, BoosterApply.Rate, 1500)])
    ]);

    private sealed class Audience(World world) : IEchelonAudience
    {
        public List<byte> Told { get; } = [];

        public void Changed(Entity player) => Told.Add(world.Get<RankComponent>(player).Level);
    }

    private sealed class Fixture : IDisposable
    {
        public World World { get; } = World.Create();
        public RecordingConnection Connection { get; } = new();
        public Audience Told { get; }
        public EchelonService Echelon { get; }
        public ExperienceService Experience { get; }
        public BoosterManager Boosters { get; }
        public Entity Player { get; }

        public Fixture(byte level = Start, byte echelon = 0)
        {
            Told = new Audience(World);

            Boosters = new BoosterManager(World, null!, BoosterTable(), TimeProvider.System, NullLogger<BoosterManager>.Instance);
            Echelon = new EchelonService(World, Levels(), Rules(), Told, Boosters);

            var catalog = new ItemCatalog(Empty<ItemRow>(), Empty<ItemClassifyRow>(), Empty<InvenSlotExtendRow>(), Empty<BankSlotExtendRow>());

            // The levels of the characters end at the start: a character there gains experience that is not kept.
            Experience = new ExperienceService(
                World,
                new InventoryService(World, catalog, new LocalItemSerials()),
                new ReadOnlyCollection<LevelupPointRow>(
                [
                    TestRows.Build<LevelupPointRow>(("Id", (byte)(Start - 1)), ("Experience", 1000)),
                    TestRows.Build<LevelupPointRow>(("Id", Start), ("Experience", 1000))
                ]),
                Empty<MonsterExpRow>(),
                Empty<PartyExpMobRow>(),
                Empty<MonsterRewardRow>(),
                Empty<MonsterRow>(),
                echelon: Echelon);

            Player = World.Create(
                new ActorComponent(100, ActorType.User),
                new ServerSessionComponent(Connection),
                new LevelComponent(level, 0),
                new RankComponent(echelon, 0),
                new BoosterComponent { Person = 1, Book = new BoosterBook(), Area = BoosterConsumeArea.District, LastTick = DateTimeOffset.UtcNow });
        }

        public RankComponent Rank => World.Get<RankComponent>(Player);

        public short[] BoostersOn => World.Get<BoosterComponent>(Player).Book!.Boosters.Select(e => e.Booster).ToArray();

        public void Dispose()
        {
            World.Destroy(World);
        }
    }

    private static ReadOnlyCollection<T> Empty<T>() => new([]);

    private static (byte Level, int Experience, bool LevelUp)[] Told(Fixture fixture) => fixture.Connection.Frames
        .Select(PlayerFrame.Open)
        .Where(e => e.Is(GroupOpcode.Character, (byte)CharacterOpcode.UpdateEchelonInfo))
        .Select(e => (e.Body[0], BinaryPrimitives.ReadInt32LittleEndian(e.Body.AsSpan(1)), e.Body[5] != 0))
        .ToArray();

    /// <summary>
    /// The echelon starts with the first character that reaches the level for it, and what is left of the gain that took the
    /// character there is the first thing in it. It then fills with what the characters at that level gain, also when they
    /// are at the last level and keep none of it. A character below the level does not fill it.
    /// </summary>
    [TestMethod]
    public async Task TheEchelonStartsAtTheLevelWithWhatIsLeftAndFillsWithWhatIsGainedFromThere()
    {
        using var fixture = new Fixture(level: Start - 1);

        fixture.Experience.Add(fixture.Player, 10);
        Assert.AreEqual(new RankComponent(0, 0), fixture.Rank, "Below the start nothing fills it.");

        fixture.Experience.Add(fixture.Player, 1050);
        Assert.AreEqual(Start, fixture.World.Get<LevelComponent>(fixture.Player).Level);
        Assert.AreEqual(new RankComponent(1, 60), fixture.Rank, "The character that comes to the start begins it with what is left of the gain.");

        fixture.Experience.Add(fixture.Player, 130);
        Assert.AreEqual(new RankComponent(2, 90), fixture.Rank, "The gain pays for the first level and the rest counts toward the second.");

        fixture.Experience.Add(fixture.Player, 1000);
        Assert.AreEqual(new RankComponent(3, 0), fixture.Rank, "The last level keeps no experience.");

        fixture.Experience.Add(fixture.Player, 1000);
        Assert.AreEqual(new RankComponent(3, 0), fixture.Rank);

        await MetricAssertions.UntilAsync(() => Told(fixture).Length == 3, "The player is told of the start and the two gains.");

        CollectionAssert.AreEqual(new[] { ((byte)1, 60, true), ((byte)2, 90, true), ((byte)3, 0, true) }, Told(fixture));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, fixture.Told.Told, "Those who see the player are told of the start and of each level, and of nothing else.");
    }

    /// <summary>
    /// The client draws the rank of a character from what it is told, so the echelon that starts is told also when nothing is
    /// left of the gain, as when a game master puts a character on the level.
    /// </summary>
    [TestMethod]
    public async Task TheEchelonThatStartsIsToldWhateverIsLeft()
    {
        using var fixture = new Fixture(level: Start - 1);

        Assert.IsTrue(fixture.Experience.SetLevel(fixture.Player, Start));
        Assert.AreEqual(new RankComponent(1, 0), fixture.Rank);

        await MetricAssertions.UntilAsync(() => Told(fixture).Length == 1, "The player is told.");

        Assert.AreEqual(((byte)1, 0, true), Told(fixture).Single());
        CollectionAssert.AreEqual(new byte[] { 1 }, fixture.Told.Told);
    }

    /// <summary>
    /// An account whose echelon has begun keeps its level when another character reaches the start: what is left of the gain is
    /// added to it and told, and nothing is told when nothing is left.
    /// </summary>
    [TestMethod]
    public async Task ACharacterThatReachesTheStartAddsWhatIsLeftToTheEchelonThatHasBegun()
    {
        using var fixture = new Fixture(level: Start - 1, echelon: 2);

        fixture.Experience.Add(fixture.Player, 1030);
        Assert.AreEqual(new RankComponent(2, 30), fixture.Rank);

        fixture.World.Set(fixture.Player, new LevelComponent(Start - 1, 0));
        Assert.IsTrue(fixture.Experience.SetLevel(fixture.Player, Start));
        Assert.AreEqual(new RankComponent(2, 30), fixture.Rank, "Nothing is left of a level that a game master gave.");

        await MetricAssertions.UntilAsync(() => Told(fixture).Length == 1, "The player is told of the one gain.");

        Assert.AreEqual(((byte)2, 30, true), Told(fixture).Single());
        CollectionAssert.AreEqual(new byte[] { 2 }, fixture.Told.Told);
    }

    /// <summary>
    /// A character below the level that starts the echelon has the booster of the level of its account, and loses it when
    /// the account is on another level or the character has reached the start itself.
    /// </summary>
    [TestMethod]
    public async Task ACharacterBelowTheStartHasTheBoosterOfTheRankOfItsAccount()
    {
        using var fixture = new Fixture(level: Start - 1, echelon: 2);

        await fixture.Echelon.EnterAsync(fixture.Player, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { SecondBooster }, fixture.BoostersOn);

        await fixture.Echelon.EnterAsync(fixture.Player, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { SecondBooster }, fixture.BoostersOn, "It is not given twice.");

        fixture.World.Set(fixture.Player, new RankComponent(3, 0));
        await fixture.Echelon.TickAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { ThirdBooster }, fixture.BoostersOn, "The booster of the new level takes the place of the old one.");

        fixture.World.Set(fixture.Player, new LevelComponent(Start, 0));
        await fixture.Echelon.TickAsync(CancellationToken.None);
        Assert.IsEmpty(fixture.BoostersOn, "A character at the start has none.");
    }

    /// <summary>
    /// A game master puts the account on a level with the experience that fits in it; what does not fit, or is no level of the
    /// table, changes nothing. The booster follows at once, and the characters who see the player are told.
    /// </summary>
    [TestMethod]
    public async Task TheEchelonCommandSetsAnExistingLevelThatTheExperienceFitsIn()
    {
        using var fixture = new Fixture(level: Start - 1);

        var services = new ServiceCollection().AddSingleton(fixture.Echelon).BuildServiceProvider();
        ICommand command = new EchelonCommand(services);

        async Task<bool> RunAsync(params string[] tokens) => await command.TryExecute(fixture.Player, tokens);

        Assert.IsFalse(await RunAsync(), "No level.");
        Assert.IsFalse(await RunAsync("two"), "Not a number.");
        Assert.IsFalse(await RunAsync("0"), "No level 0.");
        Assert.IsFalse(await RunAsync("4"), "Past the table.");
        Assert.IsFalse(await RunAsync("1", "100"), "As much as the level asks for is the next level.");
        Assert.IsFalse(await RunAsync("3", "1"), "The last level has no experience.");
        Assert.IsFalse(await RunAsync("1", "-1"));
        Assert.AreEqual(new RankComponent(0, 0), fixture.Rank);

        Assert.IsTrue(await RunAsync("2", "150"));
        Assert.AreEqual(new RankComponent(2, 150), fixture.Rank);
        CollectionAssert.AreEqual(new[] { SecondBooster }, fixture.BoostersOn);
        CollectionAssert.AreEqual(new byte[] { 2 }, fixture.Told.Told);

        await MetricAssertions.UntilAsync(() => Told(fixture).Length == 1, "The player is told.");
        Assert.AreEqual(((byte)2, 150, true), Told(fixture).Single());
    }

    /// <summary>
    /// What those who see a player are told is the echelon level the player has come to.
    /// </summary>
    [TestMethod]
    public void ThoseWhoSeeAPlayerAreToldItsEchelonLevel()
    {
        using var world = World.Create();

        var player = world.Create(new ActorComponent(100, ActorType.User), new RankComponent(4, 0));
        var heard = new HeardAudience();

        new EchelonAudience(world, heard).Changed(player);

        var message = (PersonUpdateEchelonBroadcastResponse)heard.Messages.Single();

        Assert.AreEqual((byte)4, message.Level);
        Assert.AreEqual(100, message.Actor.Identifier);
    }

    private sealed class HeardAudience : IPlayerAudience
    {
        public List<object> Messages { get; } = [];

        public void Chat<T>(Entity player, in T message) where T : IResponseHotspotMessage => throw new NotSupportedException();

        public void Nearby<T>(Entity player, in T message) where T : struct, IResponseHotspotMessage, IWireWritable => throw new NotSupportedException();

        public void NearbyToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage => Messages.Add(message);

        public void Move(Entity player, in OpenWorker.Hotspot.Modules.Movement.Responses.MovementMoveBtResponse message) => throw new NotSupportedException();

        public void Relocate(Entity player, System.Numerics.Vector3 position) => throw new NotSupportedException();
    }
}
