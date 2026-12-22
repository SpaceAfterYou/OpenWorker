using OpenWorker.Hotspot.Modules.Maze.Types;
using OpenWorker.Lua;

namespace OpenWorker.Hotspot.Test;

[TestClass]
public sealed class MazeObjectRulesTest
{
    private static readonly MazeInteractionValue Ready = new(true, true, 701, 1);

    /// <summary>
    /// An object tied to a quest is off and out of sight for a player who comes in without the quest, and nothing turns on
    /// what is off for the whole maze.
    /// </summary>
    [TestMethod]
    public void AnObjectIsOffForAPlayerWhoMayNotUseIt()
    {
        Assert.AreEqual(Ready, MazeObjectRules.AtEntry(Ready, true, true), "a player with the quest finds it ready");
        Assert.AreEqual(Ready with { Enable = false, Show = false }, MazeObjectRules.AtEntry(Ready, false, false), "one without does not");
        Assert.AreEqual(Ready with { Enable = false }, MazeObjectRules.AtEntry(Ready with { Enable = false }, true, true), "off for the maze stays off");
    }

    /// <summary>
    /// The object turns on and shows when the player comes to hold its quest condition, and off, still in sight, when the
    /// condition is done. One with no use left does not turn on again.
    /// </summary>
    [TestMethod]
    public void AnObjectFollowsTheQuestConditionOfThePlayer()
    {
        var hidden = Ready with { Enable = false, Show = false };

        Assert.AreEqual(Ready, MazeObjectRules.OnCondition(hidden, true, 1, true), "taking the quest turns it on");
        Assert.AreEqual(Ready with { Enable = false }, MazeObjectRules.OnCondition(Ready, false, 1, true), "the condition done turns it off");
        Assert.IsNull(MazeObjectRules.OnCondition(Ready, true, 1, true), "nothing to tell when it is on already");
        Assert.IsNull(MazeObjectRules.OnCondition(hidden with { CallCount = 0 }, true, 1, true), "used up, it stays off");
        Assert.AreEqual(Ready with { CallCount = 0 }, MazeObjectRules.OnCondition(hidden with { CallCount = 0 }, true, 0, true), "one without a limit turns on");
    }

    /// <summary>
    /// An object of the maze belongs to everyone: the condition of one player turns it on and never off, and a player who
    /// takes the condition is told it is on even when it is on already.
    /// </summary>
    [TestMethod]
    public void TheQuestOfOnePlayerNeverTurnsOffAnObjectOfTheMaze()
    {
        var hidden = Ready with { Enable = false, Show = false };

        Assert.AreEqual(Ready, MazeObjectRules.OnCondition(hidden, true, 1, false), "taking the quest turns it on for the maze");
        Assert.AreEqual(Ready, MazeObjectRules.OnCondition(Ready, true, 1, false), "the player is told, though it is on already");
        Assert.IsNull(MazeObjectRules.OnCondition(Ready, false, 1, false), "the condition done changes nothing");
    }

    /// <summary>
    /// The last use of an object with a number of uses turns it off and takes it out of sight, unless the table keeps it in
    /// sight.
    /// </summary>
    [TestMethod]
    public void TheLastUseTurnsAnObjectOffAndHidesItUnlessItStaysInSight()
    {
        Assert.AreEqual(Ready with { CallCount = 0, Enable = false, Show = false }, MazeObjectRules.AfterUse(Ready, false, 1, false));
        Assert.AreEqual(Ready with { CallCount = 0, Enable = false }, MazeObjectRules.AfterUse(Ready, true, 1, false), "kept in sight");
        Assert.AreEqual(Ready with { CallCount = 1 }, MazeObjectRules.AfterUse(Ready with { CallCount = 2 }, false, 2, false), "one more use left");
    }

    /// <summary>
    /// In a maze an object whose row gives no number of uses has a single use, and one whose row gives a negative number is
    /// off after every use; in the open world the object can be used again.
    /// </summary>
    [TestMethod]
    public void AnObjectWithoutANumberOfUsesIsOffAfterTheUseInAMaze()
    {
        var single = Ready with { CallCount = 0 };
        var unlimited = Ready with { CallCount = -1 };

        Assert.AreEqual(single with { Enable = false }, MazeObjectRules.AfterUse(single, true, 0, false), "no number: one use");
        Assert.AreEqual(unlimited with { Enable = false }, MazeObjectRules.AfterUse(unlimited, true, -1, false), "a negative number: off after each use");
        Assert.AreEqual(single with { Enable = false, Show = false }, MazeObjectRules.AfterUse(single, false, 0, false), "and out of sight unless the table keeps it");

        Assert.AreEqual(single, MazeObjectRules.AfterUse(single, false, 0, true), "no number, in the open world");
        Assert.AreEqual(unlimited, MazeObjectRules.AfterUse(unlimited, false, -1, true), "a negative number, in the open world");
    }

    /// <summary>
    /// In the open world a use counts a counted object down and never turns it off: it cools instead, after the last counted use
    /// too, and the click is refused once the uses are spent. The clients are told it is off, and out of sight unless the table
    /// keeps it in sight, only while it cools.
    /// </summary>
    [TestMethod]
    public void AnObjectOfTheOpenWorldStaysOnAndCoolsAfterEveryUse()
    {
        var cool = TimeSpan.FromMilliseconds(5000);
        var last = Ready with { CallCount = 1 };
        var spent = last with { CallCount = 0 };

        Assert.AreEqual(spent, MazeObjectRules.AfterUse(last, false, 3, true), "the last counted use leaves it on");
        Assert.IsFalse(MazeObjectRules.HasUseLeft(spent, 3), "and refuses the next click");

        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(spent, 3, 5000, true), "the last counted use cools");
        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(spent, 0, 5000, true), "no number: a use cools");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(spent, 0, 0, true), "a row with no time");

        Assert.AreEqual(Ready with { Enable = false, Show = false }, MazeObjectRules.ToldAfterUse(Ready, false, cool), "off and out of sight while it cools");
        Assert.AreEqual(Ready with { Enable = false }, MazeObjectRules.ToldAfterUse(Ready, true, cool), "kept in sight");
        Assert.AreEqual(Ready, MazeObjectRules.ToldAfterUse(Ready, false, TimeSpan.Zero), "one that does not cool is told as it is");
    }

    /// <summary>
    /// An object whose row gives a number of uses cannot be used once they are spent, though a script turned it on again;
    /// one whose row gives none has no use to count.
    /// </summary>
    [TestMethod]
    public void AnObjectWhoseUsesAreSpentHasNoUseLeft()
    {
        Assert.IsTrue(MazeObjectRules.HasUseLeft(Ready, 1));
        Assert.IsFalse(MazeObjectRules.HasUseLeft(Ready with { CallCount = 0 }, 1), "spent");
        Assert.IsTrue(MazeObjectRules.HasUseLeft(Ready with { CallCount = 0 }, 0), "no number of uses");
        Assert.IsTrue(MazeObjectRules.HasUseLeft(Ready with { CallCount = -1 }, -1), "a negative number");
    }
}
