using Arch.Core;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the tutorial scripts ask of the maze: a monster limited to some kinds of skill.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TutorialCallsTest
{
    private const int Monster = 99001;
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
}
