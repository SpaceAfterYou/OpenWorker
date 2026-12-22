using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Extensions;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Mapping;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Skill.Requests;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What a player fires with a skill is bounded by the skill, with the client's tables and action files: a projectile leaves
/// from where the server has the player, a skill fires no more shots or chains than it lets go, a player who is down fires
/// nothing, a trap dragged with the mouse stays within the reach of the mouse, and a player who leaves lets go of what it carries.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PlayerShotTest
{
    /// <summary>
    /// A skill of Haru that throws one projectile (attack 1701 of its only animation).
    /// </summary>
    private const int Flying = 12000911;

    private const short FlyingAttack = 1701;

    /// <summary>
    /// When the shot of that skill comes, in seconds after the start, near enough.
    /// </summary>
    private const double FlyingShotTime = 0.5;

    /// <summary>
    /// Haru's evade.
    /// </summary>
    private const int Evade = 12040011;

    /// <summary>
    /// A skill of Haru that charges, and a shot of the end of its third level.
    /// </summary>
    private const int ChargedSkill = 12000632;

    private const short ChargedShot = 1853;

    /// <summary>
    /// Erwin's skill whose trap follows the mouse, placed as the loop held with the key begins.
    /// </summary>
    private const int MouseTrap = 24000111;

    /// <summary>
    /// A skill of Stella whose loop, played while the key is held, lets its chains go as it begins (attack 1201 among them).
    /// </summary>
    private const int Chain = 52000711;

    private const short ChainAttack = 1201;

    /// <summary>
    /// A skill of Haru that carries away what stands before it, and a monster light enough to be carried.
    /// </summary>
    private const int PierceStep = 12000411;

    private const int LightMonster = 30103001;

    /// <summary>
    /// Haru's First Blade, and the number the client gives the animation of its combo by the right button (seen in the client).
    /// </summary>
    private const int FirstBlade = 12000211;

    private const int FirstBladeCombo = 71100;

    /// <summary>
    /// The number of First Blade's own animation, which no combo offers.
    /// </summary>
    private const int FirstBladeItself = 70100;

    /// <summary>
    /// The shot of a skill leaves from where the server has the player, whatever place the client names, the way the client aims.
    /// </summary>
    [TestMethod]
    public async Task AShotLeavesFromWhereTheServerHasThePlayer()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();
            var player = world.Get<WorldComponent>(arena.Player).Position;

            arena.Maze.StartSkill(arena.Player, Flying, default);
            arena.Run(FlyingShotTime);

            Assert.AreEqual(ClaimVerdict.Taken, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, player + new Vector3(5000f, 5000f, 0f))));

            await MetricAssertions.UntilAsync(() => Frames(arena.Connection, SkillOpcode.ProjectileBt).Length == 1, "The others see the shot.");

            var body = Frames(arena.Connection, SkillOpcode.ProjectileBt).Single().Body;
            var start = new Vector2(BinaryPrimitives.ReadSingleLittleEndian(body.AsSpan(4 + 4 + 2)), BinaryPrimitives.ReadSingleLittleEndian(body.AsSpan(4 + 4 + 2 + 4)));

            Assert.IsLessThan(500f, Vector2.Distance(start, new Vector2(player.X, player.Y)), $"The shot leaves from the player, not from the place the client named: {start}.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// Where the players are told by sight, a shot and a chain, with every monster the chain takes, go to those who see the player
    /// that let them go, itself among them, and to nobody else.
    /// </summary>
    [TestMethod]
    [DataRow(Hero.Haru, Flying, SkillOpcode.ProjectileBt)]
    [DataRow(Hero.Stella, Chain, SkillOpcode.ChainBt)]
    public async Task WhatAPlayerFiresIsToldToThoseWhoSeeThePlayer(Hero hero, int skill, SkillOpcode told)
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, hero, 350f).Open();
            var (near, far) = arena.Watched();

            arena.Maze.StartSkill(arena.Player, skill, default);
            arena.Maze.PressKey(arena.Player, true);
            arena.Run(skill == Chain ? 1.2 : FlyingShotTime);

            // A chain let go with nobody in reach takes the monster when it comes, which is told on its own.
            var place = world.Get<WorldComponent>(arena.Monster);

            world.Set(arena.Monster, place with { Position = place.Position - new Vector3(0f, 9000f, 0f) });

            var fired = skill == Chain
                ? arena.Maze.FireChain(arena.Player, ChainOf(Chain, ChainAttack))
                : arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, world.Get<WorldComponent>(arena.Player).Position));

            Assert.AreEqual(ClaimVerdict.Taken, fired);

            world.Set(arena.Monster, place);
            arena.Run(0.3);

            await SettleAsync(world, (arena.Player, arena.Connection), near, far);

            SkillOpcode[] shots = [told, SkillOpcode.ChainUpdateTarget];
            var own = shots.Sum(e => Frames(arena.Connection, e).Length);

            Assert.HasCount(1, Frames(arena.Connection, told), "The player sees what it fired.");
            Assert.AreEqual(skill == Chain, own > 1, "A chain is followed by the monsters it takes.");
            Assert.AreEqual(own, shots.Sum(e => Frames(near.Connection, e).Length), "The one who sees the player sees all of it.");
            Assert.AreEqual(0, shots.Sum(e => Frames(far.Connection, e).Length), "The one far away hears nothing of it.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// Where the players are told by sight, a trap a skill of a player lays is told to those who see the player, and to nobody else.
    /// </summary>
    [TestMethod]
    public async Task ATrapAPlayerLaysIsToldToThoseWhoSeeThePlayer()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Erwin, 350f).Open();
            var (near, far) = arena.Watched();

            arena.Maze.StartSkill(arena.Player, MouseTrap, default);
            arena.Maze.PressKey(arena.Player, true);
            arena.Run(1.7);

            await SettleAsync(world, (arena.Player, arena.Connection), near, far);

            Assert.HasCount(1, Frames(arena.Connection, SkillOpcode.ProjectileBt), "The player sees its trap.");
            Assert.HasCount(1, Frames(near.Connection, SkillOpcode.ProjectileBt), "So does the one who sees the player.");
            Assert.IsEmpty(Frames(far.Connection, SkillOpcode.ProjectileBt), "The one far away hears nothing of it.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A skill fires the shots its animations let go and no more: the next one is refused and counts against the error budget,
    /// the ones the client sends in the same second only do nothing. A chain is bounded the same way.
    /// </summary>
    [TestMethod]
    public void ASkillFiresNoMoreShotsThanItLetsGo()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();
            var place = world.Get<WorldComponent>(arena.Player).Position;

            arena.Maze.StartSkill(arena.Player, Flying, default);
            arena.Run(FlyingShotTime);

            Assert.AreEqual(ClaimVerdict.Taken, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)));
            Assert.AreEqual(ClaimVerdict.Refused, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)), "The animation let one shot go.");
            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)), "The fault is counted once a second.");
            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireProjectile(arena.Player, Shot(Flying, 99, place)), "The skill has no such attack.");

            arena.Run(1.2f);
            arena.Maze.StartSkill(arena.Player, Flying + 1, default);

            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)), "Another skill has cut it.");

            arena.Maze.Close();

            var stella = new Arena(world, Hero.Stella, 350f).Open();

            stella.Maze.StartSkill(stella.Player, Chain, default);
            stella.Maze.PressKey(stella.Player, true);

            Assert.AreEqual(ClaimVerdict.Refused, stella.Maze.FireChain(stella.Player, ChainOf(Chain, ChainAttack)), "The loop that lets the chain go has not begun.");

            stella.Run(1.2f);

            Assert.AreEqual(ClaimVerdict.Taken, stella.Maze.FireChain(stella.Player, ChainOf(Chain, ChainAttack)));
            Assert.AreEqual(ClaimVerdict.Refused, stella.Maze.FireChain(stella.Player, ChainOf(Chain, ChainAttack)), "The loop let one chain go.");

            stella.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A player who is down fires nothing, lets no chain go and drags no trap: the requests do nothing and are no fault.
    /// </summary>
    [TestMethod]
    public void APlayerWhoIsDownFiresNothing()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();
            var place = world.Get<WorldComponent>(arena.Player).Position;

            arena.Maze.StartSkill(arena.Player, Flying, default);

            var ability = world.Get<AbilityComponent>(arena.Player);

            world.Set(arena.Player, ability with { Health = ability.Health with { Current = 0 } });

            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)));
            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireChain(arena.Player, ChainOf(Flying, FlyingAttack)));
            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.MoveTrap(arena.Player, place));

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A trap dragged with the mouse goes where the client puts it within the reach of the mouse from where the server has the
    /// player; a place beyond is refused, and counts against the error budget once a second.
    /// </summary>
    [TestMethod]
    public void ATrapIsDraggedOnlyWithinTheReachOfTheMouse()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Erwin, 350f).Open();
            var place = world.Get<WorldComponent>(arena.Player).Position;

            Assert.AreEqual(ClaimVerdict.Taken, arena.Maze.MoveTrap(arena.Player, place + new Vector3(2400f, 2400f, 0f)));
            Assert.AreEqual(ClaimVerdict.Refused, arena.Maze.MoveTrap(arena.Player, place + new Vector3(3000f, 3000f, 0f)));
            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.MoveTrap(arena.Player, place + new Vector3(float.MaxValue, 0f, 0f)), "The fault is counted once a second.");

            arena.Run(1.1f);

            Assert.AreEqual(ClaimVerdict.Refused, arena.Maze.MoveTrap(arena.Player, place + new Vector3(float.MaxValue, 0f, 0f)));

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A player who leaves the maze while it carries monsters lets them go where they stand: nothing steps the carry of a player
    /// who is gone, and they would stand still for good.
    /// </summary>
    [TestMethod]
    public void APlayerWhoLeavesLetsGoOfWhatItCarries()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 120f, LightMonster).Open();
            var stays = Arena.Person(world, 2, Hero.Haru, new RecordingConnection());

            Assert.IsTrue(arena.Maze.Join(stays));

            var body = arena.Creatures.BodyOf(arena.Monster)!;

            arena.Maze.StartSkill(arena.Player, PierceStep, default);

            for (var step = 0; step < 40 && !body.IsCarried; step++)
            {
                arena.Run(SimulationClock.Period.TotalSeconds);
            }

            Assert.IsTrue(body.IsCarried, "The skill carries the monster in front of the player.");
            Assert.IsFalse(arena.Maze.Leave(arena.Player), "The maze goes on for the one who stays.");
            Assert.IsFalse(body.IsCarried, "The monster is let go.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The skill a player plays is cut by another only once it may be: Haru's skill that throws gives way to no other before it
    /// is about to end, so the client cannot start it again to fire its shot over and over.
    /// </summary>
    [TestMethod]
    public void ASkillIsCutOnlyOnceItMayBe()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();

            arena.Maze.StartSkill(arena.Player, Flying, default);

            Assert.IsFalse(arena.Maze.MayStartSkill(arena.Player), "The skill has just begun.");

            arena.Run(1.5);

            Assert.IsTrue(arena.Maze.MayStartSkill(arena.Player), "It is about to end.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// An evade ends the skill the player plays: its shots are no longer the player's to fire, and the evade plays in its place.
    /// </summary>
    [TestMethod]
    public void AnEvadeEndsTheSkillThatPlays()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();
            var place = world.Get<WorldComponent>(arena.Player).Position;

            arena.Maze.StartSkill(arena.Player, Flying, default);
            arena.Maze.Evade(arena.Player, Evade);

            Assert.AreEqual(Evade, arena.Maze.PlayingSkill(arena.Player));

            arena.Run(FlyingShotTime);

            Assert.AreEqual(ClaimVerdict.Dropped, arena.Maze.FireProjectile(arena.Player, Shot(Flying, FlyingAttack, place)));

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A skill that charges ends with the animation of the level it reached, and the shots of that animation are the skill's.
    /// </summary>
    [TestMethod]
    public void TheShotsOfAChargedEndAreTheSkills()
    {
        var folder = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");

        if (string.IsNullOrEmpty(folder))
        {
            Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
        }

        var actions = new SkillActionProvider(TestTables.Load<SkillRow>("tb_Skill"), NullLogger<SkillActionProvider>.Instance) { Folder = folder };

        Assert.IsTrue(actions.TryGetProjectile(ChargedSkill, Hero.Haru, ChargedShot, out _));
    }

    /// <summary>
    /// A trap dragged with the mouse follows it no faster than the client moves it: a place far from the trap is reached over
    /// the next moments, not at once.
    /// </summary>
    [TestMethod]
    public void ATrapFollowsTheMouseNoFasterThanTheClientMovesIt()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Erwin, 350f).Open();
            var place = world.Get<WorldComponent>(arena.Player).Position;
            var target = place + new Vector3(2000f, 0f, 0f);

            arena.Maze.StartSkill(arena.Player, MouseTrap, default);
            arena.Maze.PressKey(arena.Player, true);
            arena.Run(1.7);

            Assert.AreEqual(ClaimVerdict.Taken, arena.Maze.MoveTrap(arena.Player, target, out var first));
            Assert.IsLessThan(1000f, Vector3.Distance(first, place), $"The trap went part of the way: {first}.");

            arena.Run(0.5);
            arena.Maze.MoveTrap(arena.Player, target, out var second);

            Assert.IsGreaterThan(Vector3.Distance(first, place), Vector3.Distance(second, place), "It goes on toward the mouse.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    private static SkillProjectileRequest Shot(int skill, short attack, Vector3 place)
    {
        Span<byte> bytes = stackalloc byte[4 + 2 + (12 * 3) + 4 + 4 + 2 + 2 + 4 + 4];

        var writer = new PacketWriter(bytes);

        writer.WriteInt32(skill);
        writer.WriteInt16(attack);
        writer.WriteSingle(place.X);
        writer.WriteSingle(place.Y);
        writer.WriteSingle(place.Z);

        // The camera looks the way the player does, along yaw 0.
        writer.WriteSingle(180f);
        writer.WriteSingle(0f);
        writer.WriteSingle(0f);
        writer.WriteSingle(-1f);
        writer.WriteSingle(0f);
        writer.WriteSingle(0f);
        writer.WriteSingle(0f);
        writer.WriteSingle(0f);
        writer.WriteInt16(0);
        writer.WriteInt16(0);
        writer.WriteUInt32(0);
        writer.WriteInt32(0);

        var reader = new PacketReader(bytes);

        return SkillProjectileRequest.Read(ref reader);
    }

    private static SkillProjectileValue ChainOf(int skill, short attack) => default(SkillProjectileValue) with { Skill = skill, TriggerIndex = attack };

    /// <summary>
    /// The skill a player follows with the animation of a combo (06/4A names it by its number) lands the blows of that animation
    /// too, the ones for the mode the skill is played in; a number no combo of the skill offers plays nothing.
    /// </summary>
    [TestMethod]
    public async Task TheAnimationOfAComboLandsItsBlows()
    {
        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 350f).Open();
            var mode = new SkillMode(1, 0);
            var combo = arena.Actions.GetNumberedAnimation(Hero.Haru, FirstBladeCombo);

            Assert.IsNotNull(combo);

            var blows = combo.Attacks.Where(e => e.HitsArea && !mode.At(0).Excludes(e.Filter)).Select(e => (short)e.Id).ToHashSet();

            world.Set(arena.Monster, world.Get<CreatureComponent>(arena.Monster) with { Health = 1_000_000 });
            arena.Maze.StartSkill(arena.Player, FirstBlade, default, mode);

            Assert.IsFalse(arena.Maze.FollowWithCombo(arena.Player, FirstBladeItself), "No combo offers it.");
            Assert.IsTrue(arena.Maze.FollowWithCombo(arena.Player, FirstBladeCombo), "Taken as the combo comes.");

            arena.Run(4.0);

            await MetricAssertions.UntilAsync(() => Frames(arena.Connection, SkillOpcode.ActionSkillBt).Any(e => blows.Contains(TriggerOf(e.Body))),
                "A blow of the animation of the combo lands.");

            Assert.HasCount(1, blows, "One blow of that animation is for a skill without a divergence.");

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A blow over more monsters than its skill reaches lands on the nearest to the player.
    /// </summary>
    [TestMethod]
    public void ABlowLandsOnTheNearestItsSkillReaches()
    {
        const int life = 1_000_000;

        var world = World.Create();

        try
        {
            var arena = new Arena(world, Hero.Haru, 150f, LightMonster).Open();
            var reach = TestTables.Load<SkillRow>("tb_Skill").First(e => e.Id == FirstBlade).TargetCount;
            var middle = world.Get<WorldComponent>(arena.Monster).Position;

            Assert.IsTrue(arena.Maze.CallMonsters(arena.Player, world.Get<CreatureComponent>(arena.Monster).Identifier, reach + 1, still: true));

            var monsters = arena.Creatures.FindMonsters((_, _) => true).ToArray();

            for (var i = 0; i < monsters.Length; i++)
            {
                // The first of the list stand the farthest.
                world.Set(monsters[i], world.Get<WorldComponent>(monsters[i]) with { Position = middle + new Vector3(monsters.Length - i, 0f, 0f) });
                world.Set(monsters[i], world.Get<CreatureComponent>(monsters[i]) with { Health = life });
            }

            arena.Maze.StartSkill(arena.Player, FirstBlade, default, new SkillMode(1, 0));

            bool[] Hurt() => [.. monsters.Select(e => world.Get<CreatureComponent>(e).Health < life)];

            for (var step = 0; step < 100 && !Hurt().Any(e => e); step++)
            {
                arena.Run(SimulationClock.Period.TotalSeconds);
            }

            CollectionAssert.AreEqual(monsters.Select((_, i) => i >= monsters.Length - reach).ToArray(), Hurt());

            arena.Maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The attack a hit (06/13) names: the short six bytes before its end.
    /// </summary>
    private static short TriggerOf(byte[] body) => BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(body.Length - 6));

    private static async Task SettleAsync(World world, params (Entity Player, RecordingConnection Connection)[] watchers)
    {
        foreach (var (player, connection) in watchers)
        {
            await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(player), connection);
        }
    }

    private static PlayerFrame[] Frames(RecordingConnection connection, SkillOpcode command) =>
        connection.Frames.Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Skill, (byte)command)).ToArray();

    /// <summary>
    /// A maze of the client's tables and files with one monster, and a player of the hero who stands the given distance behind it,
    /// facing it along yaw 0.
    /// </summary>
    private sealed class Arena(World world, Hero hero, float distance, int monster = 0)
    {
        public FakeTimeProvider Time { get; } = new();
        public RecordingConnection Connection { get; } = new();
        public SimulationClock Clock { get; private set; } = null!;
        public Entity Player { get; private set; }
        public Entity Monster { get; private set; }
        public LuaCreatureManager Creatures { get; private set; } = null!;
        public LuaMaze Maze { get; private set; } = null!;
        public SkillActionProvider Actions { get; private set; } = null!;

        public Arena Open()
        {
            var folder = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");
            var skills = TestTables.Load<SkillRow>("tb_Skill");

            if (string.IsNullOrEmpty(folder))
            {
                Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
            }

            var heroes = TestTables.Load<CharacterInfoRow>("tb_Character_Info");
            var monsters = TestTables.Load<MonsterRow>("tb_Monster");
            var tables = new CombatTables(monsters, TestTables.Load<StatusRow>("tb_Status"), skills, heroes);
            var kind = monster != 0 ? monster : monsters.First(e => e.Level is > 1 and < 20 && e.Type == 0 && e.Rank <= 6 && tables.GetMonster(e.Id).Stats.MaxHealth >= 100f).Id;
            var actions = new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance) { Folder = folder };

            Actions = actions;

            Clock = TestMazes.Clock(Time);
            Player = Person(world, 1, hero, Connection);

            // Only a monster with a mind has a body that can be carried.
            var minds = monster != 0 ? Environment.GetEnvironmentVariable("OPENWORKER_TEST_AI") : null;

            if (monster != 0 && string.IsNullOrEmpty(minds))
            {
                Assert.Inconclusive("OPENWORKER_TEST_AI is not set.");
            }

            var services = minds is null
                ? new CreatureServices(null!, new Gameplay.Ai.MonsterBehaviorTables(TestMazes.None<MonsterRow>(), TestMazes.None<SkillRow>()), actions, Clock,
                    new Navigation.NavMeshProvider())
                : new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, minds),
                    new Gameplay.Ai.MonsterBehaviorTables(monsters, skills, TestTables.Load<FactionRow>("tb_Faction")), actions, Clock, new Navigation.NavMeshProvider());
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(kind));

            Creatures = new LuaCreatureManager(world, batch, tables, services);
            Maze = TestMazes.Create(world, Player, clock: Clock, batch: batch, creatures: Creatures, actions: actions, tables: tables);

            Assert.IsTrue(Maze.TryStart());
            Maze.MarkLoaded(Player);
            Maze.SpawnSector(1);

            Monster = Creatures.FindMonsters((_, _) => true).Single();

            var target = world.Get<WorldComponent>(Monster).Position;

            world.Set(Player, world.Get<WorldComponent>(Player) with { Position = target + new Vector3(0f, distance, 0f), Rotation = 0f });

            return this;
        }

        /// <summary>
        /// Turns the sight of an open maze on and brings in two more players: one two cells from the player, the furthest it is seen
        /// from, and one a cell further.
        /// </summary>
        public ((Entity Player, RecordingConnection Connection) Near, (Entity Player, RecordingConnection Connection) Far) Watched()
        {
            const float cell = WorldOptions.DefaultVisibilityRadius;

            var place = world.Get<WorldComponent>(Player).Position;

            Creatures.UseSight(cell);
            Creatures.PlaceInSight(Player, place);

            return (Watcher(2, place + new Vector3(cell * SightCells.Reach, 0f, 0f)), Watcher(3, place + new Vector3(cell * (SightCells.Reach + 1), 0f, 0f)));
        }

        private (Entity Player, RecordingConnection Connection) Watcher(int person, Vector3 place)
        {
            var connection = new RecordingConnection();
            var watcher = Person(world, person, hero, connection);

            Assert.IsTrue(Maze.Join(watcher));

            world.Set(watcher, world.Get<WorldComponent>(watcher) with { Position = place });
            Creatures.PlaceInSight(watcher, place);

            return (watcher, connection);
        }

        public static Entity Person(World world, int person, Hero hero, RecordingConnection connection)
        {
            var life = new AbilityComponentEntry { Current = 100, Max = 100 };

            return world.Create(
                new ActorComponent(person, ActorType.User),
                new ServerSessionComponent(connection),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new LevelComponent(20, 0),
                new PersonInfoComponent { Name = "Shooter" + person, Hero = hero },
                new AbilityComponent { Health = life, SoulGain = life, SoulVapor = life, Stamina = life, SuperArmor = life, Speed = new SpeedComponentEntry { Move = 1f, Attack = 100f } });
        }

        public void Run(double seconds)
        {
            for (var tick = 0; tick < seconds / SimulationClock.Period.TotalSeconds; tick++)
            {
                Time.Advance(SimulationClock.Period);
                Clock.Tick();
            }
        }
    }
}
