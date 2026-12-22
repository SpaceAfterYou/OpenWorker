using Arch.Core;
using OpenWorker.Lua;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The players of a maze watch their cutscenes on their own clients. The maze holds while anyone watches, shields the watchers,
/// tells the party when the first cutscene starts and when the last is over, and ends a cutscene whose client says nothing.
/// It does not run beside other tests: the components of a world are numbered by the first test that uses them.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CutsceneWatchTest
{
    private sealed class Maze : CutsceneWatch.IHost, IDisposable
    {
        private readonly World _world = World.Create();

        public TimeSpan Now { get; set; }
        public bool Held { get; set; }
        public List<string> Told { get; } = [];
        public CutsceneWatch Watch { get; }

        public Maze() => Watch = new CutsceneWatch(() => Now, this);

        public Entity Player() => _world.Create();

        public bool IsHeld => Held;

        public void Hold()
        {
            if (!Held)
            {
                Held = true;
                Told.Add("hold");
            }
        }

        public void Release()
        {
            Held = false;
            Told.Add("release");
        }

        public void Over(string name) => Told.Add($"over {name}");

        public void Shield(Entity player, bool shielded) => Told.Add($"{(shielded ? "shield" : "unshield")} {player.Id}");

        public void TellStarted() => Told.Add("started");

        public void TellEnded() => Told.Add("ended");

        public void TellSkipped(Entity player) => Told.Add($"skipped {player.Id}");

        /// <summary>
        /// The maze takes a step, a moment after the last.
        /// </summary>
        public void Step(TimeSpan by = default)
        {
            Now += by == default ? TimeSpan.FromMilliseconds(50) : by;
            Watch.Update();
        }

        public void Dispose() => _world.Dispose();
    }

    [TestMethod]
    public void ThePartyIsToldWhenTheFirstCutsceneStartsAndWhenTheLastIsOverAndEachWatcherIsShieldedForItsOwn()
    {
        using var maze = new Maze();
        var first = maze.Player();
        var second = maze.Player();

        maze.Watch.Start(first, "one");

        CollectionAssert.AreEqual(new[] { $"shield {first.Id}", "hold", "started" }, maze.Told);

        maze.Told.Clear();
        maze.Watch.Start(second, "two");

        CollectionAssert.AreEqual(new[] { $"shield {second.Id}" }, maze.Told, "the second cutscene tells nobody again");

        maze.Told.Clear();
        maze.Watch.Skip(first);

        CollectionAssert.AreEqual(new[] { $"skipped {first.Id}" }, maze.Told, "the one who skips is told at once");

        maze.Told.Clear();
        maze.Step();

        CollectionAssert.AreEqual(new[] { $"unshield {first.Id}" }, maze.Told, "the second still watches: the maze holds and nobody is told");

        maze.Told.Clear();
        maze.Watch.Skip(second);
        maze.Told.Clear();
        maze.Step();

        CollectionAssert.AreEqual(new[] { $"unshield {second.Id}", "release", "over two", "ended" }, maze.Told);
    }

    [TestMethod]
    public void ACutsceneItsClientNeverEndsIsEndedAfterAMinute()
    {
        using var maze = new Maze();
        var player = maze.Player();

        maze.Watch.Start(player, "one");
        maze.Told.Clear();

        maze.Step(CutsceneWatch.Limit - TimeSpan.FromSeconds(1));

        Assert.IsEmpty(maze.Told, "not yet");

        maze.Step(TimeSpan.FromSeconds(2));

        CollectionAssert.AreEqual(new[] { $"unshield {player.Id}", "release", "over one", "ended" }, maze.Told);
    }

    [TestMethod]
    public void APlayerWhoLeavesInTheMiddleOfACutsceneEndsItForTheOthers()
    {
        using var maze = new Maze();
        var leaving = maze.Player();
        var staying = maze.Player();

        maze.Watch.Start(leaving, "one");
        maze.Told.Clear();

        maze.Watch.Remove(staying);

        Assert.IsEmpty(maze.Told, "one who watched nothing leaves: nothing changes");

        maze.Watch.Remove(leaving);

        CollectionAssert.AreEqual(new[] { "release", "ended" }, maze.Told, "the cutscene was not finished, so the script hears of none");
    }

    [TestMethod]
    public void APlayerWhoWatchedEarlierAndLeavesWhileTheScriptHoldsTheMazeLetsItStay()
    {
        using var maze = new Maze();
        var player = maze.Player();

        maze.Watch.Start(player, "one");
        maze.Watch.Skip(player);
        maze.Step();

        // The script holds the maze for a cinematic of its own.
        maze.Held = true;
        maze.Told.Clear();

        maze.Watch.Remove(player);

        Assert.IsEmpty(maze.Told);
        Assert.IsTrue(maze.Held);
    }

    [TestMethod]
    public void AskingAgainForTheCutsceneBeingWatchedDoesNotGiveItAnotherMinute()
    {
        using var maze = new Maze();
        var player = maze.Player();

        maze.Watch.Start(player, "one");
        maze.Step(CutsceneWatch.Limit - TimeSpan.FromSeconds(1));
        maze.Watch.Start(player, "one");
        maze.Told.Clear();
        maze.Step(TimeSpan.FromSeconds(2));

        CollectionAssert.AreEqual(new[] { $"unshield {player.Id}", "release", "over one", "ended" }, maze.Told);
    }

    [TestMethod]
    public void TheScriptHearsACutsceneOnceAndOnlyFromAMazeThatWasHeld()
    {
        using var maze = new Maze();
        var player = maze.Player();

        maze.Watch.Start(player, "one");
        maze.Watch.Skip(player);
        maze.Step();
        maze.Watch.Start(player, "one");
        maze.Watch.Skip(player);
        maze.Step();

        Assert.AreEqual(1, maze.Told.Count(e => e == "over one"), "once for the name");

        // The script let the maze go itself before the cutscene was over: nothing is left to release.
        maze.Told.Clear();
        maze.Watch.Start(player, "two");
        maze.Held = false;
        maze.Watch.Skip(player);
        maze.Step();

        Assert.DoesNotContain("over two", maze.Told);
        Assert.DoesNotContain("release", maze.Told);
    }

    [TestMethod]
    public void TheScriptHearsOfNoMoreNamesThanTheLimitHoldsAndNoEmptyOne()
    {
        using var maze = new Maze();
        var player = maze.Player();

        maze.Watch.Start(player, string.Empty);

        Assert.IsEmpty(maze.Told, "a cutscene without a name is none");

        for (var name = 0; name < CutsceneWatch.MostNames + 10; name++)
        {
            maze.Watch.Start(player, $"cutscene {name}");
            maze.Watch.Skip(player);
            maze.Step();
        }

        Assert.AreEqual(CutsceneWatch.MostNames, maze.Told.Count(e => e.StartsWith("over ", StringComparison.Ordinal)));
    }
}
