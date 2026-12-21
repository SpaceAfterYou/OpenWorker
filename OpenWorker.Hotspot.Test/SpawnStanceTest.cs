using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch.Actions;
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
/// What the spawn box says of a monster's move type and look ratio is what its mind is told.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SpawnStanceTest
{
    private const int Monster = 1000;
    private const int Sector = 1;

    private static (bool IsStatic, float SightRatio) Spawn(string moveType, string ratio)
    {
        var folder = Directory.CreateTempSubdirectory();
        var world = World.Create();

        try
        {
            File.WriteAllText(Path.Join(folder.FullName, "Ai_Still.lua"),
                "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\n  ai:SetFindEnemyInfo(0, 1.0, 100.0)\nend\n");

            var monsters = new ReadOnlyCollection<MonsterRow>([TestRows.Build<MonsterRow>(("Id", Monster), ("AiScript", "Ai_Still"))]);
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

            var body = maze.Creatures.BodyOf(maze.Creatures.FindMonsters((_, _) => true).Single())!;

            return (body.IsStatic, body.SightRatio);
        }

        finally
        {
            World.Destroy(world);
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void TheMoveTypeAndTheLookRatioOfASpawnBoxReachItsMonster()
    {
        Assert.AreEqual((true, 2.5f), Spawn("Static", "2.5000"));
        Assert.AreEqual((false, 3f), Spawn("Free", "3.0000"));
    }
}
