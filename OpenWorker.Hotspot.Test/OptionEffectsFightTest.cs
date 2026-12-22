using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Helpers.Types;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Modules.Skill.Enums;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Buffs;
using OpenWorker.Lua.Helpers;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.Res.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The options of the gear of a player are asked where the game asks them: when the stats of the player are worked out, and when a
/// blow of a fight reaches or misses it or a monster.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OptionEffectsFightTest
{
    private const int Monster = 1000;
    private const int Weapon = 100;

    private const short WornAttack = 1060;
    private const short OnDamaged = 1061;
    private const short OnLanded = 1062;
    private const short OnMissed = 1063;
    private const short HealOnLanded = 1064;
    private const short HealOnMissed = 1065;
    private const short OnKilled = 1066;
    private const short OnDashed = 1067;
    private const short OnEvaded = 1068;
    private const short OnFallen = 1069;
    private const short ArmouredOnDamaged = 1070;
    private const short ReflectsOnDamaged = 1071;
    private const short StrongerOnLanded = 1072;
    private const short StrongerOnMissed = 1073;
    private const short OnCaughtInTheAir = 1074;
    private const short MoreGold = 1075;
    private const short HealOnEvaded = 1076;
    private const short ArmourBreakerOnLanded = 1077;
    private const short SureHit = 1079;
    private const short AttackWhileLanding = 1080;

    private const ushort Burn = 902;
    private const ushort LandedMight = 903;
    private const ushort MissedMight = 904;

    private const int CardOnLanded = 38100;
    private const int CardOnMissed = 38101;
    private const int ArmourSkill = 5;
    private const int StrikeSkill = 6;

    /// <summary>Haru's evade.</summary>
    private const int EvadeSkill = 12040011;

    private static readonly AttackTrigger OwnBlow = new(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);

    private static ReadOnlyCollection<T> Rows<T>(params T[] rows) => new(rows);

    private sealed class InBattle : IOptionPlace
    {
        public OptionPlace PlaceOf(Entity player) => OptionPlace.Battle;
    }

    private static CreateOptionRow Option(short id, OptionCondition condition, OptionStatus status, int life) => TestRows.Build<CreateOptionRow>(
        ("Id", id), ("Group", (byte)3), ("Area", (byte)2), ("Target", (byte)1), ("Condition", (byte)condition), ("Chance", (byte)100), ("ApplyTarget", (byte)1),
        ("Status", (int)status), ("ValueKind", (byte)1), ("Life", life));

    private static readonly ReadOnlyCollection<CreateOptionRow> Table = Rows(
        Option(WornAttack, OptionCondition.Worn, OptionStatus.Attack, 0),
        Option(OnDamaged, OptionCondition.Damaged, OptionStatus.Defense, 5000),
        Option(OnLanded, OptionCondition.AttackLands, OptionStatus.Defense, 5000),
        Option(OnMissed, OptionCondition.AttackMissed, OptionStatus.Defense, 5000),
        Option(HealOnLanded, OptionCondition.AttackLands, OptionStatus.Health, 1),
        Option(HealOnMissed, OptionCondition.AttackMissed, OptionStatus.Health, 1),
        Option(OnKilled, OptionCondition.Killed, OptionStatus.Defense, 30000),
        Option(OnDashed, OptionCondition.Dashes, OptionStatus.MoveSpeed, 5000),
        Option(OnEvaded, OptionCondition.Evades, OptionStatus.Defense, 5000),
        Option(OnFallen, OptionCondition.Died, OptionStatus.Revival, 1),
        Option(ArmouredOnDamaged, OptionCondition.Damaged, OptionStatus.SuperArmorDefense, 2000),
        Option(ReflectsOnDamaged, OptionCondition.Damaged, OptionStatus.Reflection, 1),
        Option(StrongerOnLanded, OptionCondition.AttackLands, OptionStatus.DamageRate, 5000),
        Option(StrongerOnMissed, OptionCondition.AttackMissed, OptionStatus.DamageRate, 5000),
        Option(OnCaughtInTheAir, OptionCondition.KnockedBack, OptionStatus.Defense, 0),
        Option(MoreGold, OptionCondition.GainsGold, OptionStatus.Gold, 1),
        Option(HealOnEvaded, OptionCondition.Evades, OptionStatus.Health, 1),
        Option(ArmourBreakerOnLanded, OptionCondition.AttackLands, OptionStatus.SuperArmorAttackDecrease, 5000),
        Option(SureHit, OptionCondition.Worn, OptionStatus.Accuracy, 0),
        Option(AttackWhileLanding, OptionCondition.AttackLands, OptionStatus.Attack, 1));

    private static (ItemCatalog Catalog, Inventory Inventory) Wearing(params short[] options)
    {
        var columns = new List<(string Column, object Value)> { ("Id", Weapon), ("Classify", 1), ("Level", (short)1) };

        for (var index = 0; index < options.Length; index++)
        {
            columns.Add(($"StatClass{index + 1}", (byte)1));
            columns.Add(($"StatType{index + 1}", options[index]));
            columns.Add(($"StatValue{index + 1}", options[index] is StrongerOnLanded or StrongerOnMissed or ArmourBreakerOnLanded or SureHit or AttackWhileLanding ? 1000 : 7));
        }

        var catalog = new ItemCatalog(
            Rows(TestRows.Build<ItemRow>([.. columns])),
            Rows(TestRows.Build<ItemClassifyRow>(("Id", 1), ("ItemUseType", ItemUseType.ABILITY), ("SlotType", (byte)1))),
            Rows<InvenSlotExtendRow>(),
            Rows<BankSlotExtendRow>());

        var inventory = new Inventory(7);

        inventory.Add(StorageGroup.AbilityEquip, 20);
        inventory.Place(StorageGroup.AbilityEquip, 0, new ItemInstance { Serial = 1, Item = Weapon, Count = 1 });

        return (catalog, inventory);
    }

    private static Entity Person(World world, Inventory inventory) => world.Create(
        new ActorComponent(100, ActorType.User),
        new ServerSessionComponent(new RecordingConnection()),
        new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
        new LevelComponent(10, 0),
        new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
        new InventoryComponent(inventory),
        new AbilityComponent
        {
            Health = new AbilityComponentEntry { Current = 100000, Max = 100000 },
            SoulGain = default,
            SoulVapor = default,
            Stamina = default,
            SuperArmor = default,
            Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f }
        });

    [TestMethod]
    public void TheStatsOfAPlayerAreWorkedOutWithTheOptionsItsGearWorks()
    {
        var (catalog, inventory) = Wearing(WornAttack);
        var world = World.Create();

        try
        {
            var options = new OptionEffects(world, new GearStats(catalog), Table, new InBattle());
            var tables = new CombatTables(TestMazes.None<MonsterRow>(), TestMazes.None<StatusRow>(), TestMazes.None<SkillRow>(), TestMazes.None<CharacterInfoRow>(), items: catalog, options: options);
            var player = Person(world, new Inventory(7));
            var bare = tables.GetPlayer(world, player).Physical.AttackMax;

            world.Set(player, new InventoryComponent(inventory));

            Assert.AreEqual(bare + 7f, tables.GetPlayer(world, player).Physical.AttackMax, "The option that works while worn is in the stats the player is told.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private static BuffRow Might(ushort id) => TestRows.Build<BuffRow>(
        ("Id", id), ("AllowedPlaces", (byte)10), ("Kind", (byte)BuffKind.Buff), ("Effect", (ushort)BuffEffect.Stats), ("Group", id), ("SuccessRate", 10000),
        ("Grade", (byte)1), ("DurationMilliseconds", 10000), ("OverlapCount", (byte)1), ("Stat1", (byte)34), ("Value1", 10));

    private static AkashicRecordsRow Card(int id, short position, byte condition, ushort buff) => TestRows.Build<AkashicRecordsRow>(
        ("Id", id), ("Position", position), ("InvokeCondition", condition), ("InvokeRate", (short)10000), ("Buff", (int)buff));

    /// <summary>
    /// A maze with one monster that stands still, and a player in it whose weapon carries the options.
    /// </summary>
    private static async Task WithArenaAsync(short[] worn, Func<OptionEffects, LuaMaze, Entity, Entity, Task> test, SkillActionProvider? actions = null,
        MazeRevival? revival = null)
    {
        var folder = Directory.CreateTempSubdirectory();
        var world = World.Create();

        try
        {
            File.WriteAllText(Path.Join(folder.FullName, "Ai_Still.lua"),
                "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\n  ai:SetFindEnemyInfo(0, 1.0, 100.0)\nend\n");

            var (catalog, inventory) = Wearing(worn);
            var time = new FakeTimeProvider();
            var clock = TestMazes.Clock(time);
            var options = new OptionEffects(world, new GearStats(catalog), Table, new InBattle());
            var monsters = Rows(TestRows.Build<MonsterRow>(("Id", Monster), ("AiScript", "Ai_Still")));
            var skills = Rows(TestRows.Build<SkillRow>(("Id", ArmourSkill), ("SuperArmorAttack", 100f)),
                TestRows.Build<SkillRow>(("Id", StrikeSkill), ("DamageRate", 100f)));
            var buffs = Rows(TestRows.Build<BuffRow>(
                ("Id", Burn), ("AllowedPlaces", 10), ("Kind", (byte)BuffKind.Debuff), ("Effect", (ushort)BuffEffect.Burn), ("Group", Burn), ("SuccessRate", 10000),
                ("Grade", (byte)1), ("DurationMilliseconds", 3500), ("TickMilliseconds", 1000), ("OverlapCount", (byte)1), ("Stat1", (byte)13), ("Value1", 10)),
                Might(LandedMight), Might(MissedMight));
            var cards = Rows(Card(CardOnLanded, 1, MazeBuffs.OnAttack, LandedMight), Card(CardOnMissed, 2, MazeBuffs.OnMissedAttack, MissedMight));
            var combat = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills, TestMazes.None<CharacterInfoRow>(), items: catalog, options: options);
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, folder.FullName), new MonsterBehaviorTables(monsters, skills),
                new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), clock, new NavMeshProvider(), options: options, revival: revival);
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(Monster));
            var player = Person(world, inventory);
            var quests = TestMazes.Quests(world);
            var reports = new MazeReporter(null!, null!, null!, null!, quests, NullLogger<MazeReporter>.Instance);
            var maze = TestMazes.Create(world, player, batch: batch, creatures: new LuaCreatureManager(world, batch, combat, services), tables: combat, clock: clock, quests: quests, reports: reports,
                actions: actions, buffs: new BuffManager(buffs, cards: cards));

            Assert.IsTrue(maze.TryStart());
            Assert.IsTrue(maze.MarkLoaded(player));
            maze.SpawnSector(1);

            var monster = maze.Creatures.FindMonsters((_, _) => true).First();

            world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = 100000 });

            await test(options, maze, player, monster);
        }

        finally
        {
            World.Destroy(world);
            folder.Delete(true);
        }
    }

    [TestMethod]
    public Task ABlowOfAMonsterOnThePlayerWorksTheOptionsOfItsGearThatNameTheBlowsTaken() => WithArenaAsync([OnDamaged], (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0f, 0f, 500f, 500f, 0f, DamageRate: 1f);

        Assert.IsEmpty(options.BookOf(player)?.Applied ?? []);
        Assert.AreNotEqual(0, maze.Creatures.HitPlayers(maze.Creatures.BodyOf(monster)!, 0, blow, [player]));
        CollectionAssert.AreEqual(new[] { OnDamaged }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray(), "Whether the blow was dodged, critical or neither, it hurt.");

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task ABlowOfThePlayerOnAMonsterWorksTheOptionsOfItsGearThatNameTheBlowsDealt() => WithArenaAsync([OnLanded, OnMissed], async (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);

        await maze.HitAsync(player, 0, blow, [monster]);

        var worked = options.BookOf(player)!.Applied.Select(e => e.Option).ToArray();

        Assert.HasCount(1, worked, "A blow is landed or missed, never both.");
        Assert.IsTrue(worked[0] is OnLanded or OnMissed);
    });

    [TestMethod]
    public Task AnOptionThatGivesACurrentValueBackGivesItOnceWhenItsEventHappens() => WithArenaAsync([HealOnLanded, HealOnMissed], async (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);
        var world = maze.Ecs;
        var ability = world.Get<AbilityComponent>(player);

        world.Set(player, ability with { Health = ability.Health with { Current = 50, Max = 100 } });

        await maze.HitAsync(player, 0, blow, [monster]);

        Assert.AreEqual(57, world.Get<AbilityComponent>(player).Health.Current);
        Assert.IsEmpty(options.BookOf(player)?.Applied ?? [], "Nothing is left to wear off.");
    });

    [TestMethod]
    public Task AMonsterThePlayerKillsWorksTheOptionsOfItsGearThatNameAKill() => WithArenaAsync([OnKilled], async (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);

        maze.Ecs.Set(monster, maze.Ecs.Get<CreatureComponent>(monster) with { Health = 1 });

        // A blow may be dodged.
        for (var i = 0; i < 100 && maze.Ecs.IsAlive(monster) && maze.Ecs.Get<CreatureComponent>(monster).Health > 0; i++)
        {
            await maze.HitAsync(player, 0, blow, [monster]);
        }

        CollectionAssert.AreEqual(new[] { OnKilled }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray());
    });

    [TestMethod]
    public Task ADashIsHeardOfByTheOptionsOfTheGearAndAnEvadeTheServerDidNotAllowIsNot() => WithArenaAsync([OnDashed, OnEvaded], (options, maze, player, monster) =>
    {
        maze.Ran(player, 2);

        Assert.IsEmpty(options.BookOf(player)?.Applied ?? []);

        maze.Ran(player, 100);

        CollectionAssert.AreEqual(new[] { OnDashed }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray());

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task APlayerWhoseGearRevivesGetsUpAtTheNextStepAfterFalling() => WithArenaAsync([OnFallen], (options, maze, player, monster) =>
    {
        maze.Creatures.Fell(player);

        Assert.IsFalse(maze.Creatures.Vitals.IsAlive(player), "The fall comes first.");

        maze.Advance(TimeSpan.FromMilliseconds(100));

        Assert.IsTrue(maze.Creatures.Vitals.IsAlive(player));

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AGearRevivalGetsNobodyUpInAMazeThatLetsNobodyGetUp() => WithArenaAsync([OnFallen], (options, maze, player, monster) =>
    {
        var connection = new RecordingConnection();

        maze.Ecs.Set(player, new ServerSessionComponent(connection));
        maze.Creatures.Fell(player);
        maze.Advance(TimeSpan.FromMilliseconds(100));

        Assert.IsFalse(maze.Creatures.Vitals.IsAlive(player));

        bool Refused() => connection.Frames.Select(PlayerFrame.Open).Any(e => e.Is(GroupOpcode.Character, (byte)CharacterOpcode.ReviveRes | 0x80));

        Assert.IsTrue(SpinWait.SpinUntil(Refused, TimeSpan.FromSeconds(2)), "The player is told why.");

        return Task.CompletedTask;
    }, revival: new MazeRevival(MazeRuleRows.Rules(MazeRuleRows.Rule(0, revivalType: 1)), null!));

    [TestMethod]
    public async Task AnEvadeTheServerAllowedIsHeardOfOnceAndARollIsNot()
    {
        var folder = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");

        if (string.IsNullOrEmpty(folder))
        {
            Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
        }

        var actions = new SkillActionProvider(TestTables.Load<SkillRow>("tb_Skill"), NullLogger<SkillActionProvider>.Instance) { Folder = folder };

        await WithArenaAsync([HealOnEvaded], (options, maze, player, monster) =>
        {
            var ability = maze.Ecs.Get<AbilityComponent>(player);

            maze.Ecs.Set(player, ability with { Health = ability.Health with { Current = 50, Max = 100 } });

            int After(byte run)
            {
                maze.Ran(player, run);

                return maze.Ecs.Get<AbilityComponent>(player).Health.Current;
            }

            maze.Evade(player, EvadeSkill);

            Assert.AreEqual(57, After(2));
            Assert.AreEqual(57, After(2), "One evade is heard once.");

            maze.Evade(player, EvadeSkill);

            Assert.AreEqual(57, After(10), "A roll.");

            maze.Evade(player, EvadeSkill);

            Assert.AreEqual(64, After(20), "The evade out of a hit.");

            return Task.CompletedTask;
        }, actions);
    }

    [TestMethod]
    public Task DamageOfABuffHurtsAndFellsAsFarAsTheOptionsOfTheGearGo() => WithArenaAsync([OnDamaged, OnFallen], (options, maze, player, monster) =>
    {
        var ability = maze.Ecs.Get<AbilityComponent>(player);

        maze.Ecs.Set(player, ability with { Health = ability.Health with { Current = 15, Max = 100 } });

        Assert.IsTrue(maze.Buffs.Give(player, Burn, monster));
        Assert.IsTrue(OptionRules.SituationHolds(TestRows.Build<CreateOptionRow>(("Situation", (byte)80)), options.SceneOf(player)), "The player burns.");

        maze.Buffs.Step(0.6f);
        maze.Buffs.Step(0.6f);

        CollectionAssert.AreEqual(new[] { OnDamaged }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray());

        maze.Buffs.Step(1f);

        Assert.IsFalse(maze.Creatures.Vitals.IsAlive(player));

        maze.Advance(TimeSpan.FromMilliseconds(100));

        Assert.IsTrue(maze.Creatures.Vitals.IsAlive(player), "The fall was heard of.");

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AKillByABuffIsNoKillForTheOptionsOfTheGear() => WithArenaAsync([OnKilled], (options, maze, player, monster) =>
    {
        maze.Ecs.Set(monster, maze.Ecs.Get<CreatureComponent>(monster) with { Health = 5 });

        Assert.IsTrue(maze.Buffs.Give(monster, Burn, player));

        maze.Buffs.Step(0.6f);
        maze.Buffs.Step(0.6f);

        Assert.IsFalse(maze.Ecs.IsAlive(monster));
        Assert.IsEmpty(options.BookOf(player)?.Applied ?? []);

        return Task.CompletedTask;
    });

    [TestMethod]
    public async Task AnOptionOfSuperArmourDamageMultipliesWhatTheBlowThatRaisesItTakesFromTheArmourOfAMonster()
    {
        async Task<float> LostAsync(params short[] worn)
        {
            var lost = 0f;

            await WithArenaAsync(worn, async (options, maze, player, monster) =>
            {
                maze.Ecs.Set(monster, maze.Ecs.Get<MonsterCombatComponent>(monster) with { Defense = DefenseType.SuperArmor, SuperArmor = 1000000, MaxSuperArmor = 1000000 });

                await maze.HitAsync(player, ArmourSkill, OwnBlow, [monster]);

                lost = 1000000 - maze.Ecs.Get<MonsterCombatComponent>(monster).SuperArmor;
            });

            return lost;
        }

        var plain = await LostAsync(SureHit);

        Assert.IsGreaterThan(0f, plain);
        Assert.IsGreaterThan(plain * 5, await LostAsync(SureHit, ArmourBreakerOnLanded));
    }

    [TestMethod]
    public Task AStatRaisedByABlowOfThePlayerCountsForThatBlowAndEndsWithItWhenItLastsNoLonger() => WithArenaAsync([SureHit, AttackWhileLanding], async (options, maze, player, monster) =>
    {
        var body = maze.Ecs.Get<MonsterCombatComponent>(monster);

        maze.Ecs.Set(monster, body with { Stats = body.Stats with { Level = 10 } });

        await maze.HitAsync(player, StrikeSkill, OwnBlow, [monster]);

        Assert.IsGreaterThan(500, 100000 - maze.Ecs.Get<CreatureComponent>(monster).Health, "The attack of the option is in the blow.");
        Assert.IsEmpty(options.BookOf(player)!.Applied, "The blow is over.");
    });

    [TestMethod]
    public Task ABlowOverSeveralTargetsGivesACurrentValueBackOnce() => WithArenaAsync([SureHit, HealOnLanded], async (options, maze, player, monster) =>
    {
        var ability = maze.Ecs.Get<AbilityComponent>(player);

        maze.Ecs.Set(player, ability with { Health = ability.Health with { Current = 50, Max = 100 } });

        await maze.HitAsync(player, 0, OwnBlow, [monster, monster]);

        Assert.AreEqual(57, maze.Ecs.Get<AbilityComponent>(player).Health.Current);
    });

    /// <summary>
    /// A helper strikes with its own stats, and the passive cards of its owner answer to how its blow comes out.
    /// </summary>
    [TestMethod]
    public Task ABlowOfAHelperIsDealtWithItsOwnStatsAndTheCardsOfItsOwnerAnswerIt() => WithArenaAsync([], (_, maze, player, monster) =>
    {
        // The owner has no accuracy: a blow dealt with its stats would never land.
        var sure = new CombatStats { Level = 10, MaxHealth = 100, Physical = new DamageStats { Accuracy = 1000f } };
        var record = new HelperValue { Helper = Monster, Summoned = true };
        var helper = maze.SummonHelper(player, sure, record)!;
        var bag = maze.Ecs.Get<InventoryComponent>(player).Value!;

        bag.QuickSlotCards = [CardOnLanded, CardOnMissed, 0, 0, 0];
        bag.AkashicRecords.Records.Add(new AkashicRecord { Card = CardOnLanded, Position = 1 });
        bag.AkashicRecords.Records.Add(new AkashicRecord { Card = CardOnMissed, Position = 2 });

        bool Has(ushort buff) => BuffBook.Of(maze.Ecs, player) is { } book && book.IndexOf(buff) >= 0;

        void Strike()
        {
            maze.Helpers.Queue(new HelperStrike(helper, 0, OwnBlow, [monster], [0]));
            maze.Creatures.Step(TimeSpan.FromMilliseconds(50));
        }

        Strike();

        Assert.IsTrue(Has(LandedMight), "The blow landed.");
        Assert.IsFalse(Has(MissedMight));

        maze.RefitHelper(player, sure with { Physical = default }, record);
        Strike();

        Assert.IsTrue(Has(MissedMight), "The blow missed.");

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AMonsterAHelperKillsWorksTheOptionsOfTheGearOfItsOwnerThatNameAKill() => WithArenaAsync([OnKilled], async (options, maze, player, monster) =>
    {
        maze.Ecs.Set(monster, maze.Ecs.Get<CreatureComponent>(monster) with { Health = 1 });

        var helper = maze.SummonHelper(player, new CombatStats { Level = 10, MaxHealth = 100 }, new HelperValue { Helper = Monster, Summoned = true })!;

        maze.Helpers.Queue(new HelperStrike(helper, 0, OwnBlow, [monster], [0]));
        maze.Creatures.Step(TimeSpan.FromMilliseconds(50));

        await MetricAssertions.UntilAsync(() => !maze.Ecs.IsAlive(monster), "The monster dies.");

        CollectionAssert.AreEqual(new[] { OnKilled }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray());
    });

    [TestMethod]
    public Task AnOptionOfSuperArmourArmoursThePlayerForItsTimeAndTellsItsClient() => WithArenaAsync([ArmouredOnDamaged], (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0f, 0f, 500f, 500f, 0f, DamageRate: 1f);
        var connection = new RecordingConnection();

        maze.Ecs.Set(player, new ServerSessionComponent(connection));

        Assert.AreEqual(DefenseType.Normal, maze.Creatures.DefenseOfPlayer(player));

        maze.Creatures.HitPlayers(maze.Creatures.BodyOf(monster)!, 0, blow, [player]);

        Assert.AreEqual(DefenseType.SuperArmor, maze.Creatures.DefenseOfPlayer(player));

        bool Told() => connection.Frames.Select(PlayerFrame.Open).Any(e => e.Is(GroupOpcode.Skill, (byte)SkillOpcode.SkillDefenceType));

        Assert.IsTrue(SpinWait.SpinUntil(Told, TimeSpan.FromSeconds(2)), "The client is told of its armour.");

        return Task.CompletedTask;
    });

    [TestMethod]
    public void TheDefenceOfAnActorIsToldWithItsTimeInSeconds()
    {
        var bytes = WireBytes.Of(new SkillDefenceTypeResponse { Actor = 100, Defense = CreatureDefenseType.SuperArmor, Time = 2f });

        CollectionAssert.AreEqual(new byte[] { 100, 0, 0, 0, 2, 0, 0, 0, 0x40 }, bytes);
    }

    [TestMethod]
    public Task AnOptionThatReflectsTakesLifeFromTheOneWhoStruckButNeverItsLast() => WithArenaAsync([ReflectsOnDamaged], (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0f, 0f, 500f, 500f, 0f, DamageRate: 1f);
        var body = maze.Creatures.BodyOf(monster)!;

        maze.Creatures.HitPlayers(body, 0, blow, [player]);

        Assert.AreEqual(100000 - 7, maze.Ecs.Get<CreatureComponent>(monster).Health);

        maze.Ecs.Set(monster, maze.Ecs.Get<CreatureComponent>(monster) with { Health = 3 });
        maze.Creatures.HitPlayers(body, 0, blow, [player]);

        Assert.AreEqual(1, maze.Ecs.Get<CreatureComponent>(monster).Health);

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AnOptionOfDamageRateMultipliesTheBlowsThatFollowTheOneThatRaisedIt() => WithArenaAsync([StrongerOnLanded, StrongerOnMissed], async (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);
        int Lost() => 100000 - maze.Ecs.Get<CreatureComponent>(monster).Health;

        // A blow may be dodged.
        for (var i = 0; i < 100 && Lost() == 0; i++)
        {
            await maze.HitAsync(player, 0, blow, [monster]);
        }

        var plain = Lost();
        var most = 0;

        for (var i = 0; i < 20; i++)
        {
            var before = Lost();

            await maze.HitAsync(player, 0, blow, [monster]);
            most = Math.Max(most, Lost() - before);
        }

        Assert.IsGreaterThan(plain * 5, most);
    });

    [TestMethod]
    public Task ABlowThatCatchesThePlayerInTheAirWorksTheOptionsThatNameAKnockBack() => WithArenaAsync([OnCaughtInTheAir], (options, maze, player, monster) =>
    {
        var blow = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0f, 0f, 500f, 500f, 0f, DamageRate: 1f);
        var body = maze.Creatures.BodyOf(monster)!;

        maze.Creatures.HitPlayers(body, 0, blow, [player]);

        Assert.IsEmpty(options.BookOf(player)?.Applied ?? []);

        maze.Ecs.Add(player, PlayerStance.Thrown(maze.Clock.Time, ReactionKind.LaunchUp, 100f, default));
        maze.Creatures.HitPlayers(body, 0, blow, [player]);

        CollectionAssert.AreEqual(new[] { OnCaughtInTheAir }, options.BookOf(player)!.Applied.Select(e => e.Option).ToArray());

        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AnOptionOfGoldAddsToTheMoneyThePlayerPicksUp() => WithArenaAsync([MoreGold], (options, maze, player, monster) =>
    {
        Assert.AreEqual(7, maze.Gathered(player, 100));

        return Task.CompletedTask;
    });
}
