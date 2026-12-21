using System.Numerics;
using System.Xml.Linq;
using Arch.Core;
using Lua;
using Lua.Standard;
using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The script hears of a monster whose life falls below a health mark its spawn box names, once for each mark.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class HealthMarkTest
{
    private const int Wolf = 1000;
    private const int Sector = 1;

    private static string Box(string script, int first, int second)
    {
        var box = PartyMazeTest.MapWithMonster(Wolf);

        return box
            .Replace("<m_eScriptType type=\"4\" value=\"None\" />", $"<m_eScriptType type=\"4\" value=\"{script}\" />", StringComparison.Ordinal)
            .Replace("<m_iCheckScriptHP1 type=\"0\" value=\"0\" />", $"<m_iCheckScriptHP1 type=\"0\" value=\"{first}\" />", StringComparison.Ordinal)
            .Replace("<m_iCheckScriptHP2 type=\"0\" value=\"0\" />", $"<m_iCheckScriptHP2 type=\"0\" value=\"{second}\" />", StringComparison.Ordinal);
    }

    private static HealthTrace? Trace(string script, int first, int second)
    {
        var text = Box(script, first, second);
        var start = text.IndexOf("<VMonsterSpawnBox", StringComparison.Ordinal);
        var end = text.IndexOf("</VMonsterSpawnBox>", StringComparison.Ordinal) + "</VMonsterSpawnBox>".Length;

        return HealthTrace.Of(new MonsterSpawnBox(XElement.Parse(text[start..end])));
    }

    /// <summary>
    /// Each mark is spent by the first look that finds the life below it, and the script is told the percent of that look.
    /// </summary>
    [TestMethod]
    public void AMarkIsToldOnceWhenTheLifeFallsBelowIt()
    {
        var trace = Trace("HP", 70, 50)!;

        Assert.AreEqual(0, trace.Look(1000, 1000, out _), "A whole life is below no mark");
        Assert.AreEqual(1, trace.Look(600, 1000, out var percent));
        Assert.AreEqual(60, percent);
        Assert.AreEqual(0, trace.Look(600, 1000, out _), "The mark is spent");
        Assert.AreEqual(1, trace.Look(499, 1000, out percent));
        Assert.AreEqual(49, percent, "The percent is cut off, not rounded");
        Assert.IsTrue(trace.IsDone);

        // One look that finds the life below both marks tells both, each with the same percent.
        trace = Trace("HP", 70, 50)!;

        Assert.AreEqual(2, trace.Look(400, 1000, out percent));
        Assert.AreEqual(40, percent);
    }

    /// <summary>
    /// A box that asks about the first blow is told at the first loss of life; a box that asks nothing has no trace.
    /// </summary>
    [TestMethod]
    public void TheKindOfTheBoxChoosesTheMarks()
    {
        var trace = Trace("Spawn", 0, 0)!;

        Assert.AreEqual(0, trace.Look(10, 10, out _));
        Assert.AreEqual(1, trace.Look(9, 10, out var percent));
        Assert.AreEqual(90, percent);

        Assert.IsNull(Trace("None", 70, 50), "No kind, no marks");
        Assert.IsNull(Trace("HP", 0, 0), "A kind of health with no mark in it");
    }

    private static void SetLife(World world, Entity monster, int health, int maximum)
    {
        var combat = world.Get<MonsterCombatComponent>(monster);

        world.Set(monster, combat with { Stats = combat.Stats with { MaxHealth = maximum } });
        world.Set(monster, world.Get<CreatureComponent>(monster) with { Health = health });
    }

    /// <summary>
    /// The script of the maze is called after the monsters have thought, for a monster hurt by any means, with the id of the
    /// monster as a string.
    /// </summary>
    [TestMethod]
    public async Task TheScriptHearsAMonsterWhoseLifeFallsBelowAMark()
    {
        var world = World.Create();

        try
        {
            var player = world.Create(
                new ActorComponent(1, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 });
            var state = LuaState.Create();

            state.OpenStandardLibraries();

            var maze = TestMazes.Create(world, player, state: state, map: Box("HP", 70, 50));

            await state.DoStringAsync("""
                Told = {}
                function OnMonsterProcessHP(nMonster, nPercent, pMaze)
                    Told[#Told + 1] = nMonster .. ":" .. nPercent
                end
                """);

            maze.SpawnSector(Sector);

            var monster = maze.Creatures.FindMonsters((_, _) => true).Single();

            string[] Told()
            {
                var told = state.Environment["Told"].Read<LuaTable>();

                return Enumerable.Range(1, told.ArrayLength).Select(index => told[index].Read<string>()).ToArray();
            }

            void Hurt(int health)
            {
                SetLife(world, monster, health, 1000);
                maze.Advance(TimeSpan.FromMilliseconds(50));
            }

            Hurt(1000);
            Assert.IsEmpty(Told());

            Hurt(600);
            CollectionAssert.AreEqual(new[] { "1000:60" }, Told());

            Hurt(600);
            Hurt(650);
            CollectionAssert.AreEqual(new[] { "1000:60" }, Told(), "Nothing new for the same life or a life that came back");

            Hurt(400);
            CollectionAssert.AreEqual(new[] { "1000:60", "1000:40" }, Told());

            Hurt(100);
            CollectionAssert.AreEqual(new[] { "1000:60", "1000:40" }, Told(), "Both marks are spent");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
