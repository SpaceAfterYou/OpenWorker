using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Res.Types;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.UpdateContent.Res.Rows;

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
    private const int RunningGroup = 77;

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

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

    [TestMethod]
    public async Task ASkillWithAnOptionOfCooldownsCutsWhatRunsThenCutsItsOwnAndTellsThePlayerEachTime()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var weapon = TestRows.Build<ItemRow>(("Id", Weapon), ("Classify", 1), ("Level", (short)1), ("StatClass1", (byte)1), ("StatType1", CutOption), ("StatValue1", 10));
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
                new InventoryComponent(inventory),
                new DirtyComponent(new PersonDirty(1)));

            // The option works anywhere, with the chance of every roll, and cuts by the value of the item.
            var table = Rows(TestRows.Build<CreateOptionRow>(
                ("Id", CutOption), ("Class", (byte)1), ("Area", (byte)1), ("Target", (byte)1), ("Condition", (byte)OptionCondition.SkillUsed), ("Chance", (byte)100),
                ("ApplyTarget", (byte)1), ("Status", (int)OptionStatus.Cooldown), ("ValueKind", (byte)2), ("Life", 1)));

            var options = new OptionEffects(world, new GearStats(catalog), table);
            var use = new SkillUse(world, Skills, new PlayerGauges(world, Tables()), options: options);

            use.Use(player, Strike, 2 * Second);

            var left = world.Get<SkillCooldownComponent>(player).Groups!;

            // Before the skill: ten seconds from the start cut by a tenth (nine), and the skill's own five seconds begin at the
            // second it was used; then both are cut by a tenth again.
            Assert.AreEqual(TimeSpan.FromMilliseconds(8100), left[RunningGroup].End);
            Assert.AreEqual(2 * Second, left[Strike].Start);
            Assert.AreEqual(TimeSpan.FromMilliseconds(6500), left[Strike].End);

            await MetricAssertions.UntilAsync(() => Told(connection).Length == 2, "The player is told both cuts.");

            foreach (var frame in Told(connection))
            {
                CollectionAssert.AreEqual(Body(10f), frame.Body, "The actor, then the share.");
            }
        }

        finally
        {
            World.Destroy(world);
        }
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
