using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.Npcs;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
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
    /// number the client gives the animation (the second one of the file that the client does not name itself).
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
            maze.ChangeNpcAnimation(Townsman + 1, "N_Switch_On");

            await QueueMarker.SettleAsync(session, connection);

            var told = connection.Frames.Skip(before).Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.IdleBt)).ToArray();

            Assert.HasCount(1, told, "Only the animation the file has plays, and only for a townsman the maze has.");

            Assert.IsTrue(maze.Creatures.TryFindCreature(Townsman, out var npc));

            var place = world.Get<WorldComponent>(npc);

            Assert.AreEqual(world.Get<ActorComponent>(npc).Identifier, told[0].Actor);
            Assert.AreEqual(place.Position.X, BinaryPrimitives.ReadSingleLittleEndian(told[0].Body.AsSpan(4)));
            Assert.AreEqual(46100, BinaryPrimitives.ReadInt32LittleEndian(told[0].Body.AsSpan(4 + 16)));
            Assert.AreEqual(0f, BinaryPrimitives.ReadSingleLittleEndian(told[0].Body.AsSpan(4 + 16 + 4 + 1)), "The client does not wait before it moves the townsman again.");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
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
