using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using OpenWorker.Channel;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Extensions;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Res.Types;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Server.Common;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The options of gear that cut the cooldowns of skills: a cut shortens every cooldown that runs by a share of its whole time,
/// counted from its start, and the player is told each cut as its client makes the same cut on its own.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SkillCooldownCutTest
{
    private const int Strike = 12001211;
    private const int Weapon = 100;
    private const short CutOption = 1044;
    private const short OtherCutOption = 1045;
    private const int RunningGroup = 77;

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static readonly Vector3 Spot = new(150f, 100f, 0f);

    private static ReadOnlyCollection<T> Rows<T>(params T[] rows) => new(rows);

    private static readonly ReadOnlyCollection<SkillRow> Skills = Rows(
        TestRows.Build<SkillRow>(
            ("Id", Strike), ("Group", Strike), ("Level", (byte)1), ("UsePosition", 1), ("UseClass", 1), ("RequiredLevel", 1), ("SkillType", 2),
            ("CostAttribute", 2), ("Cost", 10), ("Cooldown", 5000), ("CooldownGroup", Strike), ("GlobalCooldown", 500)));

    private static CombatTables Tables() =>
        new(new ReadOnlyCollection<MonsterRow>([]), new ReadOnlyCollection<StatusRow>([]), Skills, new ReadOnlyCollection<CharacterInfoRow>([]));

    [TestMethod]
    public void ACutShortensACooldownByAShareOfItsWholeTimeFromItsStart()
    {
        var running = new SkillCooldown(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(14));

        Assert.AreEqual(TimeSpan.FromSeconds(9), running.Cut(50f).End, "Five of the ten seconds are cut from the start.");
        Assert.AreEqual(TimeSpan.FromSeconds(4), running.Cut(100f).End, "All of it: it is over where it began.");
        Assert.AreEqual(TimeSpan.FromSeconds(4), running.Cut(250f).End, "Never before the start.");
        Assert.AreEqual(TimeSpan.FromMilliseconds(13250), running.Cut(7.5f).End, "The total is kept to the millisecond.");
        Assert.AreEqual(running.Start, running.Cut(40f).Start);
    }

    [TestMethod]
    public void ACutTouchesTheCooldownsThatRunAndLeavesTheGlobalOneAlone()
    {
        var world = World.Create();

        try
        {
            var player = world.Create(new SkillCooldownComponent
            {
                Groups = new Dictionary<int, SkillCooldown>
                {
                    [1] = new(TimeSpan.Zero, 10 * Second),
                    [2] = new(TimeSpan.Zero, 3 * Second)
                },
                Global = 8 * Second
            });

            var use = new SkillUse(world, Skills, new PlayerGauges(world, Tables()));

            use.ReduceCooldowns(player, 50f, 4 * Second);

            var left = world.Get<SkillCooldownComponent>(player);

            Assert.AreEqual(5 * Second, left.Groups![1].End, "A cooldown that runs is cut.");
            Assert.AreEqual(3 * Second, left.Groups[2].End, "One that is over stays.");
            Assert.AreEqual(8 * Second, left.Global);
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A player in a maze whose weapon carries two options that cut cooldowns, by a tenth and by a fifth; a cooldown of ten seconds
    /// runs since the second 0.
    /// </summary>
    private static (Entity Player, SkillUse Use) Wearer(World world, RecordingConnection connection)
    {
        var weapon = TestRows.Build<ItemRow>(
            ("Id", Weapon), ("Classify", 1), ("Level", (short)1), ("StatClass1", (byte)1), ("StatType1", CutOption), ("StatValue1", 10), ("StatClass2", (byte)1), ("StatType2", OtherCutOption),
            ("StatValue2", 20));
        var catalog = new ItemCatalog(
            Rows(weapon),
            Rows(TestRows.Build<ItemClassifyRow>(("Id", 1), ("ItemUseType", ItemUseType.ABILITY), ("SlotType", (byte)1))),
            Rows<InvenSlotExtendRow>(),
            Rows<BankSlotExtendRow>());

        var inventory = new Inventory(7);

        inventory.Add(StorageGroup.AbilityEquip, 20);
        inventory.Place(StorageGroup.AbilityEquip, 0, new ItemInstance { Serial = 1, Item = Weapon, Count = 1 });

        var player = world.Create(
            new ActorComponent(100, ActorType.User),
            new ServerSessionComponent(connection),
            new AbilityComponent
            {
                Health = new AbilityComponentEntry { Current = 100, Max = 100 },
                SoulGain = new AbilityComponentEntry { Current = 100, Max = 200 },
                SoulVapor = default,
                Stamina = new AbilityComponentEntry { Current = 100, Max = 100 },
                SuperArmor = default,
                Speed = new SpeedComponentEntry { Attack = 1, Move = 1 }
            },
            new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
            new LevelComponent(1, 0),
            new GaugeComponent { SoulGauge = 100, Stamina = 100, Ready = true, SoulCounted = true },
            new SkillCooldownComponent { Groups = new Dictionary<int, SkillCooldown> { [RunningGroup] = new(TimeSpan.Zero, 10 * Second) } },
            new SkillPointComponent { TotalSkillPoint = 0, FreeSkillPoint = 0 },
            new SkillLearnedComponent { Values = [new SkillInfoValue { Skill = Strike }] },
            new SkillDeckComponent { SlotCount = 3, SlotList = [new SkillDeckValue { Position = 0, Skill1 = Strike }] },
            new InventoryComponent(inventory),
            new WorldComponent { Location = 1, Position = Spot, Rotation = 0f, Jump = 0 },
            new DirtyComponent(new PersonDirty(1)));

        // Both options work anywhere, with the chance of every roll, and cut by the value of the item.
        var table = Rows(
            Cut(CutOption),
            Cut(OtherCutOption));

        var options = new OptionEffects(world, new GearStats(catalog), table);

        return (player, new SkillUse(world, Skills, new PlayerGauges(world, Tables()), options: options));
    }

    private static CreateOptionRow Cut(short id) => TestRows.Build<CreateOptionRow>(
        ("Id", id), ("Group", (byte)3), ("Area", (byte)1), ("Target", (byte)1), ("Condition", (byte)OptionCondition.SkillUsed), ("Chance", (byte)100),
        ("ApplyTarget", (byte)1), ("Status", (int)OptionStatus.Cooldown), ("ValueKind", (byte)2), ("Life", 1));

    [TestMethod]
    public async Task EachOptionOfCooldownsCutsEveryRunningCooldownOnceAfterTheSkillHasStartedItsOwnIncludedAndTellsThePlayer()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var (player, use) = Wearer(world, connection);

            use.Use(player, Strike, 2 * Second);

            var left = world.Get<SkillCooldownComponent>(player).Groups!;

            Assert.AreEqual(10 * Second, left[RunningGroup].End, "Using the skill cuts nothing: the options work once it has started.");
            Assert.AreEqual(new SkillCooldown(2 * Second, 7 * Second), left[Strike], "The skill's own cooldown begins whole.");
            await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(player), connection);

            Assert.IsEmpty(Told(connection));

            use.Started(player, Strike, 2 * Second);

            // Ten seconds from the start, cut by a tenth, then by a fifth of what is left: 7.2 s. The five seconds of the skill: 3.6 s.
            Assert.AreEqual(TimeSpan.FromMilliseconds(7200), left[RunningGroup].End);
            Assert.AreEqual(new SkillCooldown(2 * Second, TimeSpan.FromMilliseconds(5600)), left[Strike]);

            await MetricAssertions.UntilAsync(() => Told(connection).Length == 2, "The player is told each cut.");

            var told = Told(connection);

            CollectionAssert.AreEqual(Body(10f), told[0].Body, "The actor, then the share, one frame for each option.");
            CollectionAssert.AreEqual(Body(20f), told[1].Body);
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A skill the player plays in a maze: the client is answered (06/09) before the options of the gear cut the cooldowns, so that
    /// it has begun the skill's own cooldown when it reads the cuts.
    /// </summary>
    [TestMethod]
    public async Task TheAnswerToASkillComesBeforeTheCutsOfCooldownsItsOptionsAsk()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var (player, use) = Wearer(world, connection);
            var pace = new MovementPace(new Dictionary<Hero, float>(), new WorldOptions(), TimeProvider.System);
            var service = MazeRequestGuardTest.Service(world, pace: pace, skillUse: use, clock: TestMazes.Clock(), audience: new Unseen());

            await service.OnHandleAsync(MazeRequestGuardTest.Context(player), PlayerSkillSeenTest.Request(Strike, 0, 0, 0));

            await MetricAssertions.UntilAsync(() => connection.Frames.Length >= 3, "The answer and both cuts are told.");

            CollectionAssert.AreEqual(
                new[] { (byte)SkillOpcode.ActiveSkillRes, (byte)SkillOpcode.SkillCooltimeReduce, (byte)SkillOpcode.SkillCooltimeReduce },
                connection.Frames.Select(PlayerFrame.Open).Where(e => e.Opcode.Group == (byte)GroupOpcode.Skill).Select(e => e.Opcode.Command).ToArray());

            var own = world.Get<SkillCooldownComponent>(player).Groups![Strike];

            Assert.AreEqual(TimeSpan.FromMilliseconds(3600), own.End - own.Start, "The skill's own cooldown is cut too.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>Nobody else sees the player of this test.</summary>
    private sealed class Unseen : IPlayerAudience
    {
        public void Chat<T>(Entity player, in T message) where T : IResponseHotspotMessage { }

        public void Nearby<T>(Entity player, in T message) where T : struct, IResponseHotspotMessage, IWireWritable { }

        public void NearbyToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage { }

        public void Move(Entity player, in MovementMoveBtResponse message) { }

        public void Relocate(Entity player, Vector3 position) { }
    }

    /// <summary>The actor 100 as a player, then the share, as the client reads them.</summary>
    private static byte[] Body(float rate) => [.. new byte[] { 100, 0, 0, 0 }, .. BitConverter.GetBytes(rate)];

    private static PlayerFrame[] Told(RecordingConnection connection) =>
        connection.Frames.Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Skill, (byte)SkillOpcode.SkillCooltimeReduce)).ToArray();

    [TestMethod]
    public void TheCutOfCooldownsIsAnActorAndAShareOnTheWire()
    {
        var bytes = WireBytes.Of(new SkillCooltimeReduceResponse { Actor = new ActorComponent(100, ActorType.User), ReduceRate = 25f });

        CollectionAssert.AreEqual(Body(25f), bytes);
    }
}
