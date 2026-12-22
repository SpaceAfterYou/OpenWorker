using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Lua;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch.Actions;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.Res;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Lua;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Buffs as the original server keeps them: a hit gives the buff of its reaction, a buff changes the stats it names until it
/// ends, a second one of a group stacks by the rule of the group, what hurts ticks on the clock and stops at its end or at
/// death, a script gives a buff to a player.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BuffTest
{
    private const int Sector = 1;

    private const ushort Stun = 900;
    private const ushort Might = 901;
    private const ushort Burn = 902;
    private const ushort Rage = 910;
    private const ushort Fury = 911;
    private const ushort FreeSkills = 920;
    private const ushort NoCooldowns = 921;
    private const ushort Mend = 10000;
    private const ushort Once = 930;
    private const ushort Absent = 931;

    private const byte FlatAttack = 33;
    private const byte FlatHealth = 13;
    private const byte HealthShare = 14;
    private const byte FreeSkillsStat = 66;

    private static BuffRow Row(ushort id, BuffKind kind, BuffEffect effect, int duration, ushort? group = null, int tick = 0, byte overlapType = 0,
        byte overlapCount = 1, byte grade = 1, ushort change = 0, byte stat = 0, int value = 0) =>
        TestRows.Build<BuffRow>(
            ("Id", id), ("AllowedPlaces", 10), ("Kind", (byte)kind), ("Effect", (ushort)effect), ("Group", group ?? id), ("SuccessRate", 10000),
            ("Grade", grade), ("DurationMilliseconds", duration), ("TickMilliseconds", tick), ("OverlapType", overlapType), ("OverlapCount", overlapCount),
            ("ChangeBuff", change), ("Stat1", stat), ("Value1", value));

    private static readonly ReadOnlyCollection<BuffRow> Buffs = new(
    [
        Row(Stun, BuffKind.Debuff, BuffEffect.Stun, 3000),
        Row(Might, BuffKind.Buff, BuffEffect.Stats, 1000, stat: FlatAttack, value: 100),
        Row(Burn, BuffKind.Debuff, BuffEffect.Burn, 3500, tick: 1000, stat: FlatHealth, value: 10),
        Row(Rage, BuffKind.Buff, BuffEffect.Stats, 5000, overlapType: 1, overlapCount: 3, grade: 2, change: Fury),
        Row(Fury, BuffKind.Buff, BuffEffect.Stats, 10000),
        // Skills free of soul gauge and half as long to cool down; and skills that start no cooldown.
        Row(FreeSkills, BuffKind.Buff, BuffEffect.FreeSkills, 10000, stat: FreeSkillsStat, value: 50),
        Row(NoCooldowns, BuffKind.Buff, BuffEffect.Cooldown, 10000),
        // The tutorial's own: a share of the life back every half second, for as long as it is in the maze.
        Row(Mend, BuffKind.Buff, BuffEffect.Stats, 0, tick: 500, stat: HealthShare, value: 5),
        // One that cannot be given again while it holds.
        Row(Once, BuffKind.Buff, BuffEffect.Stats, 10000, overlapCount: 0)
    ]);

    private static Entity Player(World world, RecordingConnection connection, int health = 100)
    {
        return world.Create(
            new ActorComponent(100, ActorType.User),
            new ServerSessionComponent(connection),
            new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
            new LevelComponent(10, 0),
            new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
            new AbilityComponent
            {
                Health = new AbilityComponentEntry { Current = health, Max = 100 },
                SoulGain = default,
                SoulVapor = default,
                Stamina = default,
                SuperArmor = default,
                Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f }
            });
    }

    private static LuaMaze Maze(World world, Entity player, ILogger<LuaMaze>? logger = null) =>
        TestMazes.Create(world, player, logger, map: PartyMazeTest.MapWithMonster(1000), buffs: new BuffManager(Buffs));

    private static PlayerFrame[] Received(RecordingConnection connection, SkillOpcode command) =>
        connection.Frames.Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Skill, (byte)command)).ToArray();

    private static ushort BuffOf(PlayerFrame frame) => BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.AsSpan(4));

    private static CombatStats Stats(World world, Entity player) =>
        new CombatTables(TestMazes.None<MonsterRow>(), TestMazes.None<StatusRow>(), TestMazes.None<SkillRow>(), TestMazes.None<CharacterInfoRow>()).GetPlayer(world, player);

    /// <summary>
    /// The buff the reaction of an attack names reaches the monster the attack hit, once, and everyone in the maze sees it.
    /// </summary>
    [TestMethod]
    public async Task AHitWhoseReactionNamesABuffGivesItToTheTargetOnce()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var maze = Maze(world, player);

            maze.SpawnSector(Sector);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();
            var actor = (int)world.Get<ActorComponent>(monster);
            var hit = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 100, 100, 0, 1f, 1, Buff: Stun);

            maze.Buffs.GiveFromHit(player, hit, [monster]);

            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffUpdateBt).Length > 0, "The buff is shown.");

            var shown = Received(connection, SkillOpcode.BuffUpdateBt);

            Assert.HasCount(1, shown);
            Assert.AreEqual(actor, BinaryPrimitives.ReadInt32LittleEndian(shown[0].Body));
            Assert.AreEqual(Stun, BuffOf(shown[0]));
            Assert.IsTrue(maze.Buffs.IsHeld(monster), "A stun holds the monster.");
            Assert.IsFalse(maze.Buffs.IsHeld(player));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A buff raises the stat it names while it lasts, the player is told, and the stat comes back when it runs out.
    /// </summary>
    [TestMethod]
    public async Task ABuffChangesTheStatItNamesAndTheChangeIsUndoneWhenItEnds()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var maze = Maze(world, player);
            var before = Stats(world, player).Physical.AttackMax;

            Assert.IsTrue(maze.Buffs.Give(player, Might, player));
            Assert.AreEqual(before + 100f, Stats(world, player).Physical.AttackMax);

            maze.Buffs.Step(0.6f);
            Assert.AreEqual(before + 100f, Stats(world, player).Physical.AttackMax, "Not over yet.");

            maze.Buffs.Step(0.6f);
            Assert.AreEqual(before, Stats(world, player).Physical.AttackMax, "Over.");

            var stats = new MessageOpcode(GroupOpcode.Character, (byte)CharacterOpcode.UpdateStatList);

            await MetricAssertions.UntilAsync(() => connection.Frames.Select(PlayerFrame.Open).Count(e => e.Opcode.Value == stats.Value) == 2, "The player is told both changes.");
            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffDeleteBt).Length == 1, "The end is shown.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private static SpecialEffects Wearing(params (int Effect, float Value)[] effects)
    {
        var sheet = new StatSheet();

        foreach (var (effect, value) in effects)
        {
            sheet.Apply(effect, value);
        }

        return sheet.Special;
    }

    /// <summary>
    /// A blow that lands gives the buffs the gear of either side names: the attacker's debuff to the one hit and its buff to
    /// itself. The one hit sends its share of the damage back; damage sent back that fells the attacker fells it at the next step.
    /// </summary>
    [TestMethod]
    public async Task ABlowThatLandsGivesTheBuffsOfTheGearAndSendsBackItsShare()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var maze = Maze(world, player);

            maze.SpawnSector(Sector);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();

            world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = 1000 });

            maze.Buffs.AfterLandedBlow(player, monster, Wearing((123, Stun), (146, Might)), SpecialEffects.None, 100);

            Assert.IsTrue(maze.Buffs.IsHeld(monster), "The debuff of the attacker's gear stuns the one hit.");
            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffUpdateBt).Any(e => BuffOf(e) == Might), "The attacker gives itself its buff.");

            maze.Buffs.AfterLandedBlow(monster, player, SpecialEffects.None, Wearing((125, 50f)), 100);
            Assert.AreEqual(950, world.Get<CreatureComponent>(monster).Health, "Half the damage comes back.");

            var fallen = new List<Entity>();

            maze.Buffs.MonsterKilled += (dead, _) => fallen.Add(dead);
            world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = 30 });
            maze.Buffs.AfterLandedBlow(monster, player, SpecialEffects.None, Wearing((125, 50f)), 100);

            Assert.AreEqual(0, world.Get<CreatureComponent>(monster).Health);
            Assert.IsEmpty(fallen, "The attacker does not fall in the middle of its own blow.");

            maze.Buffs.Step(0.1f);

            CollectionAssert.AreEqual(new[] { monster }, fallen, "It falls at the next step.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A group that stacks up to three renews its time with every stack, refuses a lower grade, and turns into its change
    /// buff at the top.
    /// </summary>
    [TestMethod]
    public void ASecondBuffOfAGroupFollowsTheStackingRuleOfTheGroup()
    {
        var catalog = new BuffCatalog(Buffs);
        var book = new BuffBook();
        var carrier = new BuffCarrier(1, 100, 100, false);
        var changes = new List<BuffChange>();
        var random = new Random(1);

        Assert.IsTrue(BuffRules.Give(book, catalog, Rage, 7, carrier, random, changes));
        BuffRules.Step(book, catalog, 2f, carrier, changes);

        Assert.IsTrue(BuffRules.Give(book, catalog, Rage, 7, carrier, random, changes));
        Assert.AreEqual(2, book.Buffs.Single().Count);
        Assert.AreEqual(5f, book.Buffs.Single().Remaining, "A group that starts its time again is renewed.");

        // A buff of the group of a lower grade does not stick.
        Assert.IsTrue(catalog.TryGet(Rage, out var rage));
        Assert.IsFalse(BuffRules.Apply(book, catalog, rage with { Id = 999, Grade = 1 }, 7, carrier, changes));

        changes.Clear();
        BuffRules.Give(book, catalog, Rage, 7, carrier, random, changes);

        Assert.AreEqual(Fury, book.Buffs.Single().Buff, "The top of the stack turns into the change buff.");
        Assert.IsTrue(changes.Any(e => e.Kind == BuffChangeKind.Deleted && e.Buff == Rage));
        Assert.IsTrue(changes.Any(e => e.Kind == BuffChangeKind.Updated && e.Buff == Fury));
    }

    /// <summary>
    /// A buff that lets skills start no cooldown takes no share off the cooldowns, whichever came before it, and tells that the
    /// cooldowns running end; the flag goes with the buff.
    /// </summary>
    [TestMethod]
    public void ABuffOfNoCooldownsFreesTheCarrierOfThemAndTakesNoShare()
    {
        var catalog = new BuffCatalog(Buffs);
        var carrier = new BuffCarrier(1, 100, 100, false);
        var random = new Random(1);

        foreach (var order in new[] { new[] { FreeSkills, NoCooldowns }, [NoCooldowns, FreeSkills] })
        {
            var book = new BuffBook();
            var changes = new List<BuffChange>();

            foreach (var buff in order)
            {
                Assert.IsTrue(BuffRules.Give(book, catalog, buff, 7, carrier, random, changes));
            }

            Assert.AreEqual(50f, book.CooldownRate, 0.001f, "Only the free skills cut the cooldowns.");
            Assert.IsTrue(book.IgnoresCooldown);
            Assert.IsTrue(book.FreeSoulGauge);
            Assert.AreEqual(1, changes.Count(e => e.Kind == BuffChangeKind.CooldownsEnded && e.Buff == NoCooldowns));

            BuffRules.Remove(book, catalog, book.IndexOf(NoCooldowns), false, carrier, changes);

            Assert.IsFalse(book.IgnoresCooldown);
        }
    }

    /// <summary>
    /// A buff that lets a player's skills start no cooldown ends the cooldowns and the global cooldown the player has running when
    /// it comes, as the client does on its own.
    /// </summary>
    [TestMethod]
    public void ABuffOfNoCooldownsEndsTheCooldownsAPlayerHasRunning()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);

            world.Add(player, new SkillCooldownComponent { Groups = new Dictionary<int, SkillCooldown> { [1] = new SkillCooldown(TimeSpan.Zero, TimeSpan.FromSeconds(30)) }, Global = TimeSpan.FromSeconds(5) });

            var maze = Maze(world, player);

            Assert.IsTrue(maze.Buffs.Give(player, Might, player));
            Assert.HasCount(1, world.Get<SkillCooldownComponent>(player).Groups!, "Another buff leaves them.");

            Assert.IsTrue(maze.Buffs.Give(player, NoCooldowns, player));

            var left = world.Get<SkillCooldownComponent>(player);

            Assert.IsTrue(left.Groups is null or { Count: 0 });
            Assert.AreEqual(TimeSpan.Zero, left.Global);
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A burn takes its value at every tick of the clock until it runs out; on a player it stops when the player falls.
    /// </summary>
    [TestMethod]
    public async Task ABuffThatHurtsTicksOnTheClockAndStopsAtItsEndOrAtDeath()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection, health: 25);
            var maze = Maze(world, player);

            maze.SpawnSector(Sector);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();

            world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = 1000 });

            Assert.IsTrue(maze.Buffs.Give(monster, Burn, player));
            Assert.IsTrue(maze.Buffs.Give(player, Burn, monster));

            for (var step = 0; step < 10; step++)
            {
                maze.Buffs.Step(0.5f);
            }

            Assert.AreEqual(970, world.Get<CreatureComponent>(monster).Health, "Three ticks in three and a half seconds, then nothing.");
            Assert.AreEqual(0, world.Get<AbilityComponent>(player).Health.Current, "The third tick fells the player.");

            var died = new MessageOpcode(GroupOpcode.Character, (byte)CharacterOpcode.Die);

            await MetricAssertions.UntilAsync(() => connection.Frames.Select(PlayerFrame.Open).Any(e => e.Opcode.Value == died.Value), "The player falls.");

            // The ticks are queued behind the fall of the player and reach the connection a moment after it.
            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffDamageBt).Length >= 6, "Every tick of both burns is told.");

            var playerActor = (int)world.Get<ActorComponent>(player);
            var hurt = Received(connection, SkillOpcode.BuffDamageBt).Select(e => BinaryPrimitives.ReadInt32LittleEndian(e.Body)).ToArray();

            Assert.AreEqual(3, hurt.Count(e => e == playerActor), "Death ends the burn of the player.");
            Assert.AreEqual(3, hurt.Count(e => e != playerActor));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A monster that thinks stands still while a stun holds it: it neither moves nor attacks the player next to it, and acts
    /// again when the stun is over. It needs the tables, the AI scripts and the action files of the client.
    /// </summary>
    [TestMethod]
    public async Task AStunnedMonsterDoesNotActUntilTheStunEnds()
    {
        var scripts = Environment.GetEnvironmentVariable("OPENWORKER_TEST_AI");
        var actions = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");

        if (scripts is null)
        {
            Assert.Inconclusive("OPENWORKER_TEST_AI is not set.");
        }

        if (actions is null)
        {
            Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
        }

        var monsters = TestTables.Load<MonsterRow>("tb_Monster");
        var skills = TestTables.Load<SkillRow>("tb_Skill");
        var combat = new CombatTables(monsters, TestTables.Load<StatusRow>("tb_Status"), skills, TestTables.Load<CharacterInfoRow>("tb_Character_Info"));
        var behaviors = new MonsterBehaviorTables(monsters, skills);
        var loader = new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, scripts);
        var time = new FakeTimeProvider();
        var clock = TestMazes.Clock(time);
        var provider = new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance) { Folder = actions };
        var services = new CreatureServices(loader, behaviors, provider, clock, new NavMeshProvider());

        // A plain monster of a low level whose script makes it go for the player it sees.
        var monster = monsters.First(e => e.Type == 0 && e.Level is > 1 and < 20 && behaviors.Get(e.Id) is { } behavior &&
            !ReferenceEquals(loader.Get(behavior.AiScript), AiProfile.Empty) && File.Exists(Path.Join(actions, behavior.ActionFile + ".adf")));
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(monster.Id));
            var creatures = new LuaCreatureManager(world, batch, combat, services, NullLogger.Instance);
            var maze = new LuaMaze(LuaState.Create(), world, player, creatures, new BuffManager(Buffs), TestMazes.Quests(world), batch,
                TestMazes.None<InteractionObjectRow>().IndexBy(e => e.Id), provider, combat, default, null!, clock, NullLogger<LuaMaze>.Instance);

            maze.SpawnSector(Sector);

            var body = creatures.FindMonsters((_, _) => true).Single();
            var actor = world.Get<ActorComponent>(body).Identifier;

            // The player stands next to the monster.
            world.Set(player, world.Get<WorldComponent>(player) with { Position = world.Get<WorldComponent>(body).Position + new Vector3(80f, 0f, 0f) });

            Assert.IsTrue(maze.Buffs.Give(body, Stun, player));

            var before = await ActsAsync(world, player, connection, actor);

            // One step of the maze on its clock.
            void Step()
            {
                time.Advance(SimulationClock.Period);
                clock.Tick();
                maze.Advance(SimulationClock.Period);
            }

            // Two and a half seconds of the three of the stun.
            for (var step = 0; step < 50; step++)
            {
                Step();
            }

            Assert.AreEqual(before, await ActsAsync(world, player, connection, actor), "A held monster does nothing.");

            // The stun ends, and the monster has ten seconds to act.
            for (var step = 0; step < 200 && await ActsAsync(world, player, connection, actor) == before; step++)
            {
                Step();
            }

            Assert.IsFalse(maze.Buffs.IsHeld(body));
            Assert.IsGreaterThan(before, await ActsAsync(world, player, connection, actor), "Free again, the monster acts.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A burn hurts a monster that has not seen anybody: at the first tick it turns on the player who gave the burn, as a blow
    /// would make it, and hates that player for the damage over time.
    /// </summary>
    [TestMethod]
    public void ABurnWakesTheMonsterAndAngersItAtTheOneWhoGaveIt()
    {
        const int Monster = 1000;
        var folder = Directory.CreateTempSubdirectory();
        var world = World.Create();

        try
        {
            // A monster that waits for a blow: it looks for nobody itself.
            File.WriteAllText(Path.Join(folder.FullName, "Ai_Sleeper.lua"),
                "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\n  ai:SetFindEnemyInfo(0, 1.0, 100.0)\nend\n");

            var monsters = new ReadOnlyCollection<MonsterRow>([TestRows.Build<MonsterRow>(("Id", Monster), ("AiScript", "Ai_Sleeper"))]);
            var skills = TestMazes.None<SkillRow>();
            var combat = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills, TestMazes.None<CharacterInfoRow>());
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, folder.FullName), new MonsterBehaviorTables(monsters, skills),
                new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), TestMazes.Clock(), new NavMeshProvider());
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(Monster));
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var maze = TestMazes.Create(world, player, batch: batch, creatures: new LuaCreatureManager(world, batch, combat, services), buffs: new BuffManager(Buffs),
                tables: combat);

            maze.SpawnSector(Sector);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();
            var mind = maze.Creatures.BodyOf(monster)!.Machine;
            var giver = (int)world.Get<ActorComponent>(player);

            world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = 1000 });

            Assert.AreEqual(AiMachine.NoTarget, mind.TargetId, "The player is far away and the monster looks for nobody.");
            Assert.IsTrue(maze.Buffs.Give(monster, Burn, player));

            maze.Buffs.Step(0.6f);
            maze.Buffs.Step(0.6f);

            Assert.AreEqual(990, world.Get<CreatureComponent>(monster).Health, "One tick.");
            Assert.AreEqual(giver, mind.TargetId);
            Assert.AreEqual(AiState.SelectAction, mind.State);
            Assert.AreEqual(SkillAggro.OverTime(10), mind.AggroList.Single(e => e.Key == giver).Value);
        }

        finally
        {
            World.Destroy(world);
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// What a monster has done that the clients saw: moves, turns, battle poses and skills.
    /// </summary>
    private static async Task<int> ActsAsync(World world, Entity player, RecordingConnection connection, int actor)
    {
        // Everything sent to the player before has arrived once the marker sent after it has.
        await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(player), connection);

        return connection.Frames.Select(PlayerFrame.Open)
            .Count(e => (e.Opcode.Group == (byte)GroupOpcode.Move || e.Is(GroupOpcode.Skill, (byte)SkillOpcode.ActiveSkillBt)) && e.Actor == actor);
    }

    /// <summary>
    /// The buff a script gives (the tutorial's, here) is shown to the player and gives its life back at its ticks.
    /// </summary>
    [TestMethod]
    public async Task ABuffAScriptGivesReachesThePlayer()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection, health: 50);
            var maze = Maze(world, player);

            maze.ApplyBuff(world.Get<ActorComponent>(player), Mend);

            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffUpdateBt).Any(e => BuffOf(e) == Mend), "The player is shown the buff.");

            Assert.AreEqual(55, world.Get<AbilityComponent>(player).Health.Current, "The buff gives five in a hundred of the life when it begins.");

            maze.Buffs.Step(0.6f);

            Assert.AreEqual(60, world.Get<AbilityComponent>(player).Health.Current, "And again at each tick.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A script is told its buff is unknown only when the buff table lacks it; a buff the table has that is not given (the
    /// actor is not in the maze, or the buff is refused) is a line of its own.
    /// </summary>
    [TestMethod]
    public async Task AScriptBuffIsUnknownOnlyWhenTheTableLacksIt()
    {
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var logger = new FakeLogger<LuaMaze>();
            var player = Player(world, connection);
            var maze = Maze(world, player, logger);
            var actor = world.Get<ActorComponent>(player);

            maze.ApplyBuff(actor, Once);
            maze.ApplyBuff(actor, Once);
            maze.ApplyBuff(new ActorComponent(999, ActorType.Monster), Once);
            maze.ApplyBuff(actor, Absent);

            await MetricAssertions.UntilAsync(() => Received(connection, SkillOpcode.BuffUpdateBt).Any(e => BuffOf(e) == Once), "The player is shown the buff.");

            var records = logger.Collector.GetSnapshot();

            Assert.AreEqual(1, records.Count(e => e.Level == LogLevel.Warning && e.Message.Contains($"buff {Absent} ", StringComparison.Ordinal)), "The buff the table lacks.");
            Assert.AreEqual(1, records.Count(e => e.Level == LogLevel.Warning), "And no other.");
            Assert.AreEqual(2, records.Count(e => e.Level == LogLevel.Debug && e.Message.Contains("not given", StringComparison.Ordinal)), "The second one is refused, the third has no one to go to.");
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
