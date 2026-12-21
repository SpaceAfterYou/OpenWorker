using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Types;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.Npcs;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the tutorial scripts ask of the maze: a monster limited to some kinds of skill, and a townsman that plays an animation.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TutorialCallsTest
{
    private const int Monster = 99001;
    private const int Townsman = 101001;
    private const int Jump = 16;

    /// <summary>
    /// A monster no script has limited is hit by every kind of skill; each kind a script names is added to those it is hit by.
    /// </summary>
    [TestMethod]
    public void AMonsterLimitedByAScriptIsHitOnlyByTheKindsItNames()
    {
        var world = World.Create();

        try
        {
            var maze = TestMazes.Create(world, MonsterArmorTest.Player(world), map: PartyMazeTest.MapWithMonster(Monster));

            maze.SpawnSector(1);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();

            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, 0));
            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, Jump));

            maze.SetMonsterAllowPassiveType(Monster, Jump);

            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, Jump));
            Assert.IsFalse(maze.Creatures.AllowsPassiveType(monster, 0));

            maze.SetMonsterAllowPassiveType(Monster, 0);

            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, 0), "A second kind is added to the first.");
            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, Jump));
            Assert.IsFalse(maze.Creatures.AllowsPassiveType(monster, 1));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The limit is of the monsters of the table id the script names: the other kinds are not touched.
    /// </summary>
    [TestMethod]
    public void TheLimitIsOfTheMonstersOfTheNamedKindOnly()
    {
        var world = World.Create();

        try
        {
            var maze = TestMazes.Create(world, MonsterArmorTest.Player(world), map: PartyMazeTest.MapWithMonster(Monster));

            maze.SpawnSector(1);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();

            maze.SetMonsterAllowPassiveType(Monster + 1, Jump);

            Assert.IsTrue(maze.Creatures.AllowsPassiveType(monster, 0), "Another kind of monster is not limited.");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A townsman plays an animation of its action file where it stands, and the clients are told once: who, where, and the
    /// number the client gives the animation (the first one of the file that the client does not name itself).
    /// </summary>
    [TestMethod]
    public async Task ATownsmanPlaysAnAnimationOfItsActionFileWhereItStands()
    {
        var folder = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");

        if (string.IsNullOrEmpty(folder))
        {
            Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
        }

        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Person(world, connection);
            var monsters = TestTables.Load<MonsterRow>("tb_Monster");
            var skills = TestTables.Load<SkillRow>("tb_Skill");
            var tables = new CombatTables(monsters, TestTables.Load<StatusRow>("tb_Status"), skills, TestTables.Load<CharacterInfoRow>("tb_Character_Info"));
            var actions = new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance) { Folder = folder };
            var clock = TestMazes.Clock();
            var batch = TestMazes.Map(TownsmanMap);
            var services = new CreatureServices(null!, new MonsterBehaviorTables(monsters, skills), actions, clock, new Navigation.NavMeshProvider(),
                npcs: new NpcCatalog(TestTables.Load<NPCRow>("tb_NPC")));
            var maze = TestMazes.Create(world, player, clock: clock, batch: batch, creatures: new LuaCreatureManager(world, batch, tables, services), actions: actions, tables: tables);

            Assert.IsTrue(maze.TryStart());
            maze.MarkLoaded(player);
            maze.SpawnSector(1);

            var session = world.Get<ServerSessionComponent>(player);

            await QueueMarker.SettleAsync(session, connection);

            var before = connection.Frames.Length;

            maze.ChangeNpcAnimation(Townsman, "N_Switch_On");
            maze.ChangeNpcAnimation(Townsman, "No_Such_Animation");
            maze.ChangeNpcAnimation(Townsman, "N_Walk");
            maze.ChangeNpcAnimation(Townsman + 1, "N_Switch_On");

            await QueueMarker.SettleAsync(session, connection);

            var told = connection.Frames.Skip(before).Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.IdleBt)).ToArray();

            Assert.HasCount(1, told, "Only an animation the file has and the client does not name itself plays, and only for a townsman the maze has.");

            Assert.IsTrue(maze.Creatures.TryFindCreature(Townsman, out var npc));

            var place = world.Get<WorldComponent>(npc);

            Assert.AreEqual(world.Get<ActorComponent>(npc).Identifier, told[0].Actor);
            Assert.AreEqual(place.Position.X, BinaryPrimitives.ReadSingleLittleEndian(told[0].Body.AsSpan(4)));
            Assert.AreEqual(AnimationNumbers.FirstMotion * 1000 + 100, BinaryPrimitives.ReadInt32LittleEndian(told[0].Body.AsSpan(4 + 16)));
            Assert.AreEqual(0f, BinaryPrimitives.ReadSingleLittleEndian(told[0].Body.AsSpan(4 + 16 + 4 + 1)), "The client does not wait before it moves the townsman again.");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The client names the stand, the idle and the walk of a townsman itself, so the file's animations of those names take no
    /// class of their own, and the first of the others takes the first class after the ones the client names for every mover.
    /// </summary>
    [TestMethod]
    public void ATownsmanIsNumberedByTheNamesTheClientGivesATownsman()
    {
        var folder = Environment.GetEnvironmentVariable("OPENWORKER_TEST_ACTION");

        if (string.IsNullOrEmpty(folder))
        {
            Assert.Inconclusive("OPENWORKER_TEST_ACTION is not set.");
        }

        var file = new NpcCatalog(TestTables.Load<NPCRow>("tb_NPC")).ActionFileOf(Townsman);
        var actions = new SkillActionProvider(TestTables.Load<SkillRow>("tb_Skill"), NullLogger<SkillActionProvider>.Instance) { Folder = folder };

        Assert.IsNull(actions.GetTownsmanAnimationNumber(file, "N_Stand"));
        Assert.IsNull(actions.GetTownsmanAnimationNumber(file, "N_Idle_01"));
        Assert.IsNull(actions.GetTownsmanAnimationNumber(file, "N_Walk"));
        Assert.AreEqual(AnimationNumbers.FirstMotion * 1000 + 100, actions.GetTownsmanAnimationNumber(file, "N_Switch_On"));
    }

    /// <summary>
    /// A monster that a script limited to a kind of skill takes no damage and is told no hit from a skill of another kind, and is
    /// hurt by one of its kind; in a blow over several, the part and the share of each stay with the monster that is hit.
    /// </summary>
    [TestMethod]
    public async Task ALimitedMonsterTakesNoHitFromAnotherKindOfSkill()
    {
        var skills = TestTables.Load<SkillRow>("tb_Skill");
        var monsters = TestTables.Load<MonsterRow>("tb_Monster");
        var tables = new CombatTables(monsters, TestTables.Load<StatusRow>("tb_Status"), skills, TestTables.Load<CharacterInfoRow>("tb_Character_Info"));
        var jump = skills.First(e => e.PassiveType == Jump && e.DamageRate > 0f).Id;
        var plain = skills.First(e => e.PassiveType == 0 && e.DamageRate > 0f).Id;
        var sturdy = monsters.Where(e => e.Type == 0 && e.Level is > 1 and < 40 && tables.GetMonster(e.Id) is { Defense: DefenseType.Normal, Stats.MaxHealth: > 5000f }).Take(2).ToArray();

        Assert.HasCount(2, sturdy);

        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Person(world, connection);
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(sturdy[0].Id).Replace("</Batchs><Batchs eventtype=\"EventPoint\"/>",
                AnotherBox(sturdy[1].Id) + "</Batchs><Batchs eventtype=\"EventPoint\"/>", StringComparison.Ordinal));
            var maze = TestMazes.Create(world, player, batch: batch, creatures: new LuaCreatureManager(world, batch, tables), tables: tables,
                actions: new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance));

            Assert.IsTrue(maze.TryStart());
            maze.MarkLoaded(player);
            maze.SpawnSector(1);

            var found = maze.Creatures.FindMonsters((_, _) => true);

            Assert.HasCount(2, found);

            // The first monster is hurt only by the jump strike, the second only by the plain skills.
            var jumper = found.Single(e => world.Get<CreatureComponent>(e).Identifier == sturdy[0].Id);
            var plainer = found.Single(e => world.Get<CreatureComponent>(e).Identifier == sturdy[1].Id);

            maze.SetMonsterAllowPassiveType(sturdy[0].Id, Jump);
            maze.SetMonsterAllowPassiveType(sturdy[1].Id, 0);

            var session = world.Get<ServerSessionComponent>(player);
            var trigger = new AttackTrigger(1, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 300, 300, 0, DamageRate: 1f);

            async Task<PlayerFrame[]> StrikeAsync(int skill, Entity[] targets, float[]? shares, byte[]? parts)
            {
                var before = connection.Frames.Length;

                await maze.HitAsync(player, skill, trigger, targets, shares, parts);
                await QueueMarker.SettleAsync(session, connection);

                return [.. connection.Frames.Skip(before).Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Skill, (byte)SkillOpcode.ActionSkillBt))];
            }

            // Who a hit message names, the damage each took and the part each was struck on.
            static (ActorValue Actor, int Damage, byte Part)[] Named(PlayerFrame frame) =>
                [.. Enumerable.Range(0, frame.Body[0]).Select(i => (Actor: (ActorValue)BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(1 + i * 37)),
                    Damage: BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(1 + i * 37 + 6)), Part: frame.Body[1 + i * 37 + 36]))];

            CollectionAssert.AreEqual(new[] { jumper }, maze.Creatures.Allowed([plainer, jumper], Jump), "A skill that starts to play finds only the monsters it can hurt.");
            Assert.IsEmpty(maze.Creatures.Allowed([plainer], Jump));

            var jumperLife = world.Get<CreatureComponent>(jumper).Health;
            var plainerLife = world.Get<CreatureComponent>(plainer).Health;

            Assert.IsEmpty(await StrikeAsync(plain, [jumper], null, null), "A plain skill is told to nobody on the monster that only the jump strike hurts.");
            Assert.IsEmpty(await StrikeAsync(jump, [plainer], null, null), "The jump strike is told to nobody on the monster that only the plain skills hurt.");
            Assert.AreEqual(jumperLife, world.Get<CreatureComponent>(jumper).Health);
            Assert.AreEqual(plainerLife, world.Get<CreatureComponent>(plainer).Health);

            // Over both, the jump strike hurts the first only; its part and share are the first's and not the second's: the share of
            // the one left out would kill the other many times over.
            var hurt = false;
            var killing = tables.GetMonster(sturdy[0].Id).Stats.MaxHealth;

            for (var blow = 0; blow < 40 && !hurt; blow++)
            {
                var told = await StrikeAsync(jump, [plainer, jumper], [100f, 1f], [3, 7]);

                Assert.HasCount(1, told);

                var (actor, damage, part) = Named(told[0]).Single();

                Assert.AreEqual(world.Get<ActorComponent>(jumper).Identifier, actor.Identifier, "Only the monster the jump strike may hurt is told.");
                Assert.AreEqual((byte)7, part, "The part of the monster that is hit, not the part of the one that was left out.");
                Assert.IsLessThan(killing, damage, "The share of the monster that is hit, not the share of the one that was left out.");

                hurt = world.Get<CreatureComponent>(jumper).Health < jumperLife;
            }

            Assert.IsTrue(hurt, "A blow of its own kind hurts the monster, whatever the others around it take.");
            Assert.AreEqual(plainerLife, world.Get<CreatureComponent>(plainer).Health, "The other takes nothing from the jump strike.");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A second spawn box of the map of <see cref="PartyMazeTest.MapWithMonster"/>, for another monster.
    /// </summary>
    private static string AnotherBox(int monster)
    {
        var map = PartyMazeTest.MapWithMonster(monster);
        var from = map.IndexOf("<VMonsterSpawnBox", StringComparison.Ordinal);
        var box = map[from..(map.IndexOf("</VMonsterSpawnBox>", StringComparison.Ordinal) + "</VMonsterSpawnBox>".Length)];

        return box.Replace("<m_ID type=\"0\" value=\"7\" />", "<m_ID type=\"0\" value=\"8\" />", StringComparison.Ordinal)
            .Replace("<m_iGenerateID type=\"0\" value=\"140000\" />", "<m_iGenerateID type=\"0\" value=\"140001\" />", StringComparison.Ordinal);
    }

    private static string TownsmanMap => PartyMazeTest.MapWithMonster(Townsman).Replace("<m_eType1 type=\"4\" value=\"Monster\" />", "<m_eType1 type=\"4\" value=\"NPC\" />", StringComparison.Ordinal);

    private static Entity Person(World world, RecordingConnection connection)
    {
        var life = new AbilityComponentEntry { Current = 100, Max = 100 };

        return world.Create(
            new ActorComponent(1, ActorType.User),
            new ServerSessionComponent(connection),
            new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
            new LevelComponent(20, 0),
            new PersonInfoComponent { Name = "Watcher", Hero = Hero.Haru },
            new AbilityComponent { Health = life, SoulGain = life, SoulVapor = life, Stamina = life, SuperArmor = life, Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f } });
    }
}
