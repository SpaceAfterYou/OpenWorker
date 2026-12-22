using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Res;
using OpenWorker.Res.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the options of function of gear do to a player: they are kept apart from its stats, the ones that work while the gear is
/// worn change its stats where they work, and the ones that work on an event put an effect on the player for the time their row
/// names.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OptionEffectsTest
{
    private const int Weapon = 100;
    private const int Gem = 200;
    private const byte WeaponClassify = 1;
    private const byte GemClassify = 2;

    private const short WornWhereQuiet = 1023;
    private const short WornInBattle = 1028;
    private const short OnHit = 1017;
    private const short OnDodged = 1002;
    private const short OnOwnEvent = 1019;
    private const short OnSkill = 1044;

    private const byte Battle = 2;
    private const byte Quiet = 3;

    private const byte AttackEffect = 33;

    private sealed class StubPlace(OptionPlace place) : IOptionPlace
    {
        public OptionPlace Value { get; set; } = place;

        public OptionPlace PlaceOf(Entity player) => Value;
    }

    private static ReadOnlyCollection<T> Rows<T>(params T[] rows) => new(rows);

    private static ItemRow Piece(int id, byte classify, params (byte Kind, int Type, int Value)[] options)
    {
        var columns = new List<(string, object)> { ("Id", id), ("Classify", (int)classify), ("Level", (short)1) };

        for (var index = 0; index < options.Length; index++)
        {
            columns.Add(($"StatClass{index + 1}", options[index].Kind));
            columns.Add(($"StatType{index + 1}", (short)options[index].Type));
            columns.Add(($"StatValue{index + 1}", options[index].Value));
        }

        return TestRows.Build<ItemRow>([.. columns]);
    }

    private static ItemCatalog Catalog(params ItemRow[] pieces) => new(
        Rows(pieces),
        Rows(
            TestRows.Build<ItemClassifyRow>(("Id", (int)WeaponClassify), ("ItemUseType", ItemUseType.ABILITY), ("SlotType", (byte)1)),
            TestRows.Build<ItemClassifyRow>(("Id", (int)GemClassify), ("ItemUseType", ItemUseType.ABILITY), ("SubCategory", (byte)3))),
        Rows<InvenSlotExtendRow>(),
        Rows<BankSlotExtendRow>());

    private static CreateOptionRow Option(short id, byte area, byte condition, byte status, byte valueKind, int life, byte situation = 0, byte group = 3)
    {
        return TestRows.Build<CreateOptionRow>(
            ("Id", id), ("Group", group), ("Area", area), ("Target", (byte)1), ("Condition", condition), ("Situation", situation), ("Chance", (byte)100),
            ("ApplyTarget", (byte)1), ("Status", (int)status), ("ValueKind", valueKind), ("Life", life));
    }

    private static readonly ReadOnlyCollection<CreateOptionRow> Table = Rows(
        Option(WornWhereQuiet, Quiet, (byte)OptionCondition.Worn, (byte)OptionStatus.MoveSpeed, 1, 0),
        Option(WornInBattle, Battle, (byte)OptionCondition.Worn, (byte)OptionStatus.MoveSpeed, 1, 0),
        Option(OnHit, Battle, (byte)OptionCondition.AttackLands, (byte)OptionStatus.ClassDamageReduction, 1, 3000),
        Option(OnDodged, Battle, (byte)OptionCondition.DamageMissed, (byte)OptionStatus.DamageReduction, 1, 3),
        Option(OnOwnEvent, Battle, (byte)OptionCondition.Damaged, (byte)OptionStatus.DamageReduction, 1, 1),
        Option(OnSkill, Battle, (byte)OptionCondition.SkillUsed, (byte)OptionStatus.Cooldown, 1, 1));

    private static Inventory Worn(ItemInstance weapon)
    {
        var inventory = new Inventory(7);

        inventory.Add(StorageGroup.AbilityEquip, 20);
        inventory.Place(StorageGroup.AbilityEquip, 0, weapon);

        return inventory;
    }

    private static ItemInstance WeaponWith() => new() { Serial = 1, Item = Weapon, Count = 1 };

    private static (World World, Entity Player, OptionEffects Options, GearStats Gear, StubPlace Place) Create(ItemRow weapon, ItemRow? gem = null, OptionPlace place = OptionPlace.Battle, ItemInstance? worn = null,
        ReadOnlyCollection<CreateOptionRow>? table = null)
    {
        var world = World.Create();
        var catalog = Catalog(gem is { } stone ? [weapon, stone] : [weapon]);
        var gear = new GearStats(catalog);
        var where = new StubPlace(place);
        var options = new OptionEffects(world, gear, table ?? Table, where);
        var player = world.Create(new InventoryComponent(Worn(worn ?? WeaponWith())));

        return (world, player, options, gear, where);
    }

    private static StatSheet SheetOf(GearStats gear, OptionEffects options, World world, Entity player)
    {
        var sheet = new StatSheet();

        gear.Collect(world.Get<InventoryComponent>(player).Value, sheet);
        options.AddTo(player, sheet);

        return sheet;
    }

    [TestMethod]
    public void TheOptionsOfAFunctionAreKeptApartFromTheStatsOfWornGear()
    {
        var weapon = Piece(Weapon, WeaponClassify, (0, AttackEffect, 10), (1, WornWhereQuiet, 3));
        var gem = Piece(Gem, GemClassify, (1, OnSkill, 5));
        var item = new ItemInstance { Serial = 1, Item = Weapon, Count = 1, SocketActive = 1, Sockets = [new ItemSocket(Gem, [])] };
        var catalog = Catalog(weapon, gem);
        var sheet = new StatSheet();

        new GearStats(catalog).Collect(Worn(item), sheet);

        Assert.AreEqual(10f, sheet.Added(STAT_TYPE.STAT_PATK_MAX), "The option of a stat is still a stat.");
        CollectionAssert.AreEqual(new[] { new WornOption(WornWhereQuiet, 3f), new WornOption(OnSkill, 5f) }, sheet.Options.ToArray(), "The item's and the gem's.");

        item.SocketActive = 0;

        var closed = new StatSheet();

        new GearStats(catalog).Collect(Worn(item), closed);

        CollectionAssert.AreEqual(new[] { new WornOption(WornWhereQuiet, 3f) }, closed.Options.ToArray(), "A gem in a closed socket gives nothing.");
    }

    [TestMethod]
    public void AnOptionThatWorksWhileWornChangesTheStatsOnlyWhereItsRowWorks()
    {
        var (world, player, options, gear, place) = Create(Piece(Weapon, WeaponClassify, (1, WornWhereQuiet, 3), (1, WornInBattle, 2)));

        try
        {
            place.Value = OptionPlace.District;
            Assert.AreEqual(3f, SheetOf(gear, options, world, player).Share(STAT_TYPE.STAT_MSR), "Outside a battle.");

            place.Value = OptionPlace.Battle;
            Assert.AreEqual(2f, SheetOf(gear, options, world, player).Share(STAT_TYPE.STAT_MSR), "In a battle.");

            place.Value = OptionPlace.Home;
            Assert.AreEqual(3f, SheetOf(gear, options, world, player).Share(STAT_TYPE.STAT_MSR), "A room is not a battle.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnEventPutsTheEffectOnThePlayerForTheTimeItsRowSaysAndOnlyOnce()
    {
        var (world, player, options, gear, place) = Create(Piece(Weapon, WeaponClassify, (1, OnHit, 4)));

        try
        {
            var monster = OptionOpponent.OfMonster(1, 6, 0);
            var scene = new OptionScene(default, default);

            place.Value = OptionPlace.District;
            Assert.IsFalse(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.Zero).StatsChanged, "A row for a battle does not work outside one.");

            place.Value = OptionPlace.Battle;
            Assert.IsFalse(options.Raise(player, OptionCondition.DamageMissed, monster, scene, TimeSpan.Zero).StatsChanged, "Another event.");
            Assert.IsFalse(options.Raise(player, OptionCondition.AttackLands, default, scene, TimeSpan.Zero).StatsChanged, "Nobody on the other side.");
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));

            Assert.IsTrue(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.Zero, OptionInvoke.Stat).StatsChanged);
            Assert.AreEqual(4f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));

            // The same option working again starts its time again: it does not add a second effect.
            Assert.IsFalse(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.FromSeconds(2)).StatsChanged);
            Assert.IsFalse(options.Expire(player, TimeSpan.FromSeconds(4)), "Three seconds from the second time.");
            Assert.AreEqual(4f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));

            Assert.IsTrue(options.Expire(player, TimeSpan.FromSeconds(5)));
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnEffectThatWaitsForAnEventEndsWithItAndNotBeforeOrWithAnotherOne()
    {
        var (world, player, options, gear, _) = Create(Piece(Weapon, WeaponClassify, (1, OnDodged, 2)));

        try
        {
            var monster = OptionOpponent.OfMonster(1, 6, 0);
            var scene = new OptionScene(default, default);

            Assert.IsTrue(options.Raise(player, OptionCondition.DamageMissed, monster, scene, TimeSpan.Zero, OptionInvoke.Stat).StatsChanged);
            Assert.AreEqual(2f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR));

            Assert.IsFalse(options.Expire(player, TimeSpan.FromHours(1)), "It has no time of its own.");
            Assert.IsFalse(options.Release(player, OptionCondition.AttackLands));
            Assert.IsTrue(options.Release(player, OptionCondition.Damaged));
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnEffectThatLastsOnlyForItsOwnEventLeavesNothingBehind()
    {
        var (world, player, options, gear, _) = Create(Piece(Weapon, WeaponClassify, (1, OnOwnEvent, 2)));

        try
        {
            var scene = new OptionScene(default, default);

            Assert.IsFalse(options.Raise(player, OptionCondition.Damaged, OptionOpponent.OfMonster(1, 6, 0), scene, TimeSpan.Zero).StatsChanged);
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR), "The blow is worked out already.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AStatRaisedBeforeABlowIsWorkedOutCountsForItAndEndsWhenItIsAnswered()
    {
        var (world, player, options, gear, _) = Create(Piece(Weapon, WeaponClassify, (1, OnOwnEvent, 2)));

        try
        {
            var monster = world.Create(new MonsterCombatComponent { Rank = 1, Faction = 6 });

            Assert.IsTrue(options.Foresee(player, monster, TimeSpan.Zero).StatsChanged);
            Assert.AreEqual(2f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR));

            options.AnswerBlowTaken(player, HitResults.None, monster, TimeSpan.Zero, foreseen: true);
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void ABlowEndsTheEffectsThatWaitedForItThenAnswersWithTheEffectsOfTheGear()
    {
        var (world, player, options, gear, _) = Create(Piece(Weapon, WeaponClassify, (1, OnDodged, 2), (1, OnHit, 4)));

        try
        {
            var monster = world.Create(new MonsterCombatComponent { Rank = 1, Faction = 6 });

            Assert.IsFalse(options.Answer(player, OptionCondition.AttackLands, default, TimeSpan.Zero).StatsChanged, "Nobody on the other side.");
            Assert.IsTrue(options.Answer(player, OptionCondition.DamageMissed, monster, TimeSpan.Zero).StatsChanged);
            Assert.IsTrue(options.Answer(player, OptionCondition.AttackLands, monster, TimeSpan.Zero).StatsChanged);

            var sheet = SheetOf(gear, options, world, player);

            Assert.AreEqual(2f, sheet.Added(STAT_TYPE.STAT_PDSR));
            Assert.AreEqual(4f, sheet.Added(STAT_TYPE.STAT_PDPR));

            Assert.IsTrue(options.Answer(player, OptionCondition.Damaged, monster, TimeSpan.Zero).StatsChanged, "The dodge's effect ends with the next blow taken.");
            Assert.IsFalse(options.Answer(player, OptionCondition.Damaged, monster, TimeSpan.Zero).StatsChanged);
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDSR));
            Assert.AreEqual(4f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnEffectEndsWhenItsOptionIsNoLongerWornOrThePlayerLeavesThePlace()
    {
        var (world, player, options, gear, _) = Create(Piece(Weapon, WeaponClassify, (1, OnHit, 4)));

        try
        {
            var monster = OptionOpponent.OfMonster(1, 6, 0);
            var scene = new OptionScene(default, default);

            Assert.IsTrue(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.Zero).StatsChanged);
            Assert.AreEqual(4f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));

            // The weapon comes off: the sheet of the player is made without its option.
            var bare = new StatSheet();

            options.AddTo(player, bare);

            Assert.AreEqual(0f, bare.Added(STAT_TYPE.STAT_PDPR));
            Assert.IsEmpty(options.BookOf(player)!.Applied);

            Assert.IsFalse(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.Zero).StatsChanged, "Nothing is worn that works.");

            // It is put on again: the sheet of the player tells the options worn, and the option works.
            SheetOf(gear, options, world, player);

            Assert.IsTrue(options.Raise(player, OptionCondition.AttackLands, monster, scene, TimeSpan.Zero).StatsChanged);
            Assert.IsTrue(options.Leave(player));
            Assert.IsFalse(options.Leave(player));
            Assert.AreEqual(0f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnOptionWorksWhateverGroupItsRowIsIn()
    {
        var rows = Rows(
            Option(1101, Battle, (byte)OptionCondition.Worn, (byte)OptionStatus.MoveSpeed, 1, 0, group: 1),
            Option(1102, Battle, (byte)OptionCondition.Worn, (byte)OptionStatus.MoveSpeed, 1, 0, group: 2),
            Option(1111, Battle, (byte)OptionCondition.AttackLands, (byte)OptionStatus.ClassDamageReduction, 1, 3000, group: 1),
            Option(1112, Battle, (byte)OptionCondition.AttackLands, (byte)OptionStatus.ClassDamageReduction, 1, 3000, group: 2),
            Option(1113, Battle, (byte)OptionCondition.AttackLands, (byte)OptionStatus.ClassDamageReduction, 1, 3000, group: 3));

        var (world, player, options, gear, _) = Create(
            Piece(Weapon, WeaponClassify, (1, 1101, 1), (1, 1102, 2), (1, 1111, 1), (1, 1112, 2), (1, 1113, 4)), table: rows);

        try
        {
            Assert.AreEqual(3f, SheetOf(gear, options, world, player).Share(STAT_TYPE.STAT_MSR), "Worn: the first and the second group.");

            var scene = new OptionScene(default, default);

            Assert.IsTrue(options.Raise(player, OptionCondition.AttackLands, OptionOpponent.OfMonster(1, 6, 0), scene, TimeSpan.Zero, OptionInvoke.Stat).StatsChanged);
            Assert.AreEqual(7f, SheetOf(gear, options, world, player).Added(STAT_TYPE.STAT_PDPR), "On an event: the first, the second and the third group.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The rows of the client's own table, which hold the groups and places the synthetic rows above only imitate.
    /// </summary>
    [TestMethod]
    public void TheCooldownOptionsOfTheClientTableAskForACut()
    {
        if (Environment.GetEnvironmentVariable("OPENWORKER_TEST_RES") is not { Length: > 0 } folder)
        {
            Assert.Inconclusive("OPENWORKER_TEST_RES is not set.");

            return;
        }

        var real = BinaryResourceTables.LoadFromDirectory<CreateOptionRow>(folder);

        // Option 1009 works in a battle on every skill used; 1011 anywhere, by chance; both cut by the value of the item.
        var (world, player, options, _, _) = Create(Piece(Weapon, WeaponClassify, (1, 1009, 10)), table: real);

        try
        {
            var outcome = options.Raise(player, OptionCondition.SkillUsed, OptionOpponent.OfPlayer(Hero.Haru), new OptionScene(default, default), TimeSpan.Zero);

            CollectionAssert.AreEqual(new[] { 10f }, outcome.Cuts?.ToArray());
        }

        finally
        {
            World.Destroy(world);
        }
    }

    [TestMethod]
    public void AnOptionOfCooldownsAsksForACutAtOnceAndLeavesNoEffect()
    {
        var (world, player, options, _, _) = Create(Piece(Weapon, WeaponClassify, (1, OnSkill, 5)));

        try
        {
            var scene = new OptionScene(default, default);
            var outcome = options.Raise(player, OptionCondition.SkillUsed, OptionOpponent.OfPlayer(Hero.Haru), scene, TimeSpan.Zero);

            Assert.IsFalse(outcome.StatsChanged);
            CollectionAssert.AreEqual(new[] { 5f }, outcome.Cuts!.ToArray());
            Assert.IsEmpty(options.BookOf(player)!.Applied);

            Assert.IsNull(options.Raise(player, OptionCondition.SkillUsed, OptionOpponent.OfPlayer(Hero.Haru), scene, TimeSpan.Zero, OptionInvoke.Stat).Cuts, "Not a stat.");
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
