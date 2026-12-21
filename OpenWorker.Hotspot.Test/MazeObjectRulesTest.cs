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
    /// The last use of an object with a limited number of uses turns it off and takes it out of sight, unless the table
    /// keeps it in sight; one without a limit stays as it is.
    /// </summary>
    [TestMethod]
    public void TheLastUseTurnsAnObjectOffAndHidesItUnlessItStaysInSight()
    {
        Assert.AreEqual(Ready with { CallCount = 0, Enable = false, Show = false }, MazeObjectRules.AfterUse(Ready, false));
        Assert.AreEqual(Ready with { CallCount = 0, Enable = false }, MazeObjectRules.AfterUse(Ready, true), "kept in sight");
        Assert.AreEqual(Ready with { CallCount = 1 }, MazeObjectRules.AfterUse(Ready with { CallCount = 2 }, false), "one more use left");
        Assert.AreEqual(Ready with { CallCount = 0 }, MazeObjectRules.AfterUse(Ready with { CallCount = 0 }, false), "no limit, no change");
    }
}
