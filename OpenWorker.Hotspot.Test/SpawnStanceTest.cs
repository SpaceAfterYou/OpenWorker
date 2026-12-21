using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch.Actions;
using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the spawn box says of a monster's move type and look ratio is what its mind is told, and what a monster that replaces
/// another keeps of it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SpawnStanceTest
{
    private const int Monster = 1000;
    private const int Other = 1001;
    private const int Sector = 1;

    /// <summary>
    /// What the script of the test monsters says of their sight.
    /// </summary>
    private const float ScriptSight = 100f;

    private static void Spawn(string moveType, string ratio, Action<LuaCreatureManager, Entity> read)
    {
        var folder = Directory.CreateTempSubdirectory();
        var world = World.Create();

        try
        {
            File.WriteAllText(Path.Join(folder.FullName, "Ai_Still.lua"),
                "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\n  ai:SetFindEnemyInfo(0, 1.0, 100.0)\nend\n");

            var monsters = new ReadOnlyCollection<MonsterRow>([TestRows.Build<MonsterRow>(("Id", Monster), ("AiScript", "Ai_Still")), TestRows.Build<MonsterRow>(("Id", Other), ("AiScript", "Ai_Still"))]);
            var skills = TestMazes.None<SkillRow>();
            var combat = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills, TestMazes.None<CharacterInfoRow>());
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, folder.FullName), new MonsterBehaviorTables(monsters, skills),
                new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), TestMazes.Clock(), new NavMeshProvider());
            var map = PartyMazeTest.MapWithMonster(Monster)
                .Replace("""<m_eMoveType type="4" value="Free" />""", $"""<m_eMoveType type="4" value="{moveType}" />""", StringComparison.Ordinal)
                .Replace("""<m_fLookRatio type="2" value="3.0000" />""", $"""<m_fLookRatio type="2" value="{ratio}" />""", StringComparison.Ordinal);
            var batch = TestMazes.Map(map);
            var player = world.Create(
                new ActorComponent(100, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 });
            var maze = TestMazes.Create(world, player, batch: batch, creatures: new LuaCreatureManager(world, batch, combat, services), tables: combat);

            maze.SpawnSector(Sector);

            read(maze.Creatures, maze.Creatures.FindMonsters((_, _) => true).Single());
        }

        finally
        {
            World.Destroy(world);
            folder.Delete(recursive: true);
        }
    }

    private static (bool IsStatic, float SightRatio) Stance(string moveType, string ratio)
    {
        var stance = (false, 0f);

        Spawn(moveType, ratio, (creatures, monster) => stance = (creatures.BodyOf(monster)!.IsStatic, creatures.BodyOf(monster)!.SightRatio));

        return stance;
    }

    [TestMethod]
    public void TheMoveTypeAndTheLookRatioOfASpawnBoxReachItsMonster()
    {
        Assert.AreEqual((true, 2.5f), Stance("Static", "2.5000"));
        Assert.AreEqual((false, 3f), Stance("Free", "3.0000"));
    }

    /// <summary>
    /// A monster a part of which broke sights as far as the first did, but is free and has no ratio, and the body it takes up
    /// again later has forgotten that sight.
    /// </summary>
    [TestMethod]
    public void AChangedMonsterSightsAsFarAsItDidAndIsFreeAgain()
    {
        Spawn("Static", "3.0000", (creatures, monster) =>
        {
            Assert.AreEqual(ScriptSight * 3f, creatures.BodyOf(monster)!.Machine.SightDistance);

            var second = creatures.ChangeMonster(monster, Other);
            var changed = creatures.BodyOf(second)!;

            Assert.IsFalse(changed.IsStatic);
            Assert.AreEqual(1f, changed.SightRatio);
            Assert.AreEqual(ScriptSight * 3f, changed.Machine.SightDistance, "the distance the box gave goes on");

            var third = creatures.ChangeMonster(second, Monster);

            Assert.AreEqual(ScriptSight * 3f, creatures.BodyOf(third)!.Machine.SightDistance, "through every change");

            var place = MonsterSpawnBox.At(Monster, Vector3.Zero, 0f, Sector);

            Assert.AreEqual(ScriptSight, creatures.BodyOf(creatures.CreateMonster(Monster, place))!.Machine.SightDistance, "a body that served a changed monster is reset");
        });
    }

    /// <summary>
    /// The escorted monster is the same monster: it stays where it is put and sights as far as it did.
    /// </summary>
    [TestMethod]
    public void AnEscortedMonsterKeepsItsStanceAndItsSight()
    {
        Spawn("Static", "3.0000", (creatures, monster) =>
        {
            var changed = creatures.ChangeMonster(monster, Other);
            var escort = creatures.Escort(changed)!;

            Assert.IsFalse(escort.IsStatic);
            Assert.AreEqual(ScriptSight * 3f, escort.Machine.SightDistance, "the sight it was changed with");

            var still = creatures.Escort(creatures.CreateMonster(Monster, MonsterSpawnBox.At(Monster, Vector3.Zero, 0f, Sector)))!;

            Assert.AreEqual(ScriptSight, still.Machine.SightDistance);
        });

        Spawn("Static", "3.0000", (creatures, monster) =>
        {
            var escort = creatures.Escort(monster)!;

            Assert.IsTrue(escort.IsStatic);
            Assert.AreEqual(3f, escort.SightRatio);
            Assert.AreEqual(ScriptSight * 3f, escort.Machine.SightDistance);
        });
    }
}
