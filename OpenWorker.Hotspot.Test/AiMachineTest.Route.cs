using System.Numerics;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    private static WayStop Stop(
        int id,
        float x,
        PointType type,
        int before = 0,
        int[]? next = null,
        float delay = 0f,
        bool battle = false,
        int repeat = 0,
        string idleAction = "",
        int idleRatio = 0)
    {
        return new WayStop(id, new Vector3(x, 0f, 0f), type, battle, before, next ?? [0, 0, 0, 0], idleAction, idleRatio, delay, repeat);
    }

    private static WayRoute Way(params WayStop[] stops) => new(stops.ToDictionary(stop => stop.Id), stops[0].Id, new Random(1));

    private static (AiMachine Machine, Host Host) Walker(WayRoute route, AiProfileBuilder? builder = null)
    {
        var host = new Host { Player = Player(new Vector3(9000, 0, 0)), Route = route, Position = route.Stop!.Centre, HomePosition = route.Stop.Centre };
        var machine = Create(builder ?? Watcher(false), host);

        machine.Start(AiState.Patrol);

        return (machine, host);
    }

    /// <summary>
    /// The points the way is at over a time, each once.
    /// </summary>
    private static List<int> Points(AiMachine machine, Host host, WayRoute route, float seconds)
    {
        var points = new List<int>();

        for (var elapsed = 0f; elapsed < seconds; elapsed += Step)
        {
            host.Advance(Step);
            machine.Update(Step);

            var id = route.Stop?.Id ?? 0;

            if (points.Count == 0 || points[^1] != id)
            {
                points.Add(id);
            }
        }

        return points;
    }

    /// <summary>
    /// A way that returns goes to its end and back to its start as many times as it says, then it is over and the monster waits.
    /// </summary>
    [TestMethod]
    public void AWayThatReturnsIsWalkedBackAndForthAndEnds()
    {
        var route = Way(
            Stop(1, 0f, PointType.StartReturnGo, next: [2, 0, 0, 0], repeat: 2),
            Stop(2, 300f, PointType.Return, before: 1));
        var (machine, host) = Walker(route);

        var points = Points(machine, host, route, 12f);

        CollectionAssert.AreEqual(new[] { 1, 2, 1, 2, 1, 0 }, points);
        Assert.AreEqual(AiState.Wait, machine.State);
    }

    /// <summary>
    /// The monster stays at a point for the time the point says, and the place it returns to after a fight is the point it has gone on to.
    /// </summary>
    [TestMethod]
    public void AMonsterStaysAtItsPointForTheDelayAndTakesThePointForHome()
    {
        var route = Way(
            Stop(1, 0f, PointType.StartReturnWait, next: [2, 0, 0, 0]),
            Stop(2, 300f, PointType.Wait, delay: 3f));
        var (machine, host) = Walker(route);

        Points(machine, host, route, 3f);

        Assert.AreEqual(2, route.Stop?.Id, "It is still at the point.");
        Assert.AreEqual(300f, host.HomePosition.X);

        Points(machine, host, route, 3f);

        Assert.IsNull(route.Stop, "It has waited and the way has nothing more.");
    }

    /// <summary>
    /// A monster whose point shows its weapon runs to it; it walks to any other.
    /// </summary>
    [TestMethod]
    public void AMonsterRunsToAPointThatDrawsItsWeapon()
    {
        var calm = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 300f, PointType.None));
        var armed = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0], battle: true), Stop(2, 300f, PointType.None, battle: true));
        var (calmMachine, calmHost) = Walker(calm);
        var (armedMachine, armedHost) = Walker(armed);

        Points(calmMachine, calmHost, calm, 1f);
        Points(armedMachine, armedHost, armed, 1f);

        Assert.DoesNotContain("run", calmHost.Log);
        Assert.IsTrue(armedHost.IsBattlePose);
        Assert.Contains("run", armedHost.Log);
    }

    /// <summary>
    /// A way that ends at a point that removes the monster takes it out of the maze when it gets there.
    /// </summary>
    [TestMethod]
    public void AMonsterIsRemovedAtAPointThatRemovesIt()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 300f, PointType.Delete));
        var (machine, host) = Walker(route);

        Points(machine, host, route, 0.5f);

        Assert.IsFalse(host.IsDead, "It is on its way.");

        Points(machine, host, route, 4f);

        Assert.IsTrue(host.IsDead);
    }

    /// <summary>
    /// A monster that cannot find a way to its point does not stand at the old one for good: after a few tries it goes on.
    /// </summary>
    [TestMethod]
    public void AMonsterThatCannotReachItsPointGoesOn()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 300f, PointType.None));
        var (machine, host) = Walker(route);

        host.NoWay = true;

        Points(machine, host, route, 3f);

        Assert.IsNull(route.Stop);
        Assert.AreEqual(AiState.Wait, machine.State);
    }

    /// <summary>
    /// A point with several links leads to each of them in turn, and never to the empty one.
    /// </summary>
    [TestMethod]
    public void APointWithSeveralLinksLeadsToAnyOfThem()
    {
        var reached = new HashSet<int>();

        for (var seed = 0; seed < 40; seed++)
        {
            var route = new WayRoute(
                new Dictionary<int, WayStop>
                {
                    [1] = Stop(1, 0f, PointType.None, next: [2, 3, 4, 0]),
                    [2] = Stop(2, 0f, PointType.None),
                    [3] = Stop(3, 0f, PointType.None),
                    [4] = Stop(4, 0f, PointType.None)
                },
                1,
                new Random(seed));

            route.Advance(0f);
            reached.Add(route.Stop?.Id ?? 0);
        }

        CollectionAssert.AreEquivalent(new[] { 2, 3, 4 }, reached.ToArray());
    }

    /// <summary>
    /// At a point with a delay the monster may play the point's animation the first moment it is there.
    /// </summary>
    [TestMethod]
    public void AMonsterMayPlayTheAnimationOfAPointItWaitsAt()
    {
        var route = Way(
            Stop(1, 0f, PointType.StartReturnWait, next: [2, 0, 0, 0]),
            Stop(2, 300f, PointType.Wait, delay: 3f, idleAction: "B_Idle_02", idleRatio: 100));
        var (machine, host) = Walker(route);

        Points(machine, host, route, 3f);

        Assert.AreEqual(1, host.Log.Count(entry => entry == "action B_Idle_02"), "It plays it once, not at every look.");
    }

    /// <summary>
    /// A monster with its weapon drawn that waits at a point with no animation to play, or with no chance to play it, puts its
    /// weapon away.
    /// </summary>
    [TestMethod]
    public void AMonsterWithNoAnimationToPlayPutsItsWeaponAwayAtAPointItWaitsAt()
    {
        foreach (var (idleAction, idleRatio) in new[] { (string.Empty, 100), ("B_Idle_02", 0) })
        {
            var route = Way(
                Stop(1, 0f, PointType.StartReturnWait, next: [2, 0, 0, 0], battle: true),
                Stop(2, 300f, PointType.Wait, delay: 3f, battle: true, idleAction: idleAction, idleRatio: idleRatio));
            var (machine, host) = Walker(route);

            Points(machine, host, route, 0.5f);

            Assert.IsTrue(host.IsBattlePose, "It sets out with its weapon drawn.");

            Points(machine, host, route, 2f);

            Assert.IsFalse(host.IsBattlePose);
            Assert.DoesNotContain("action B_Idle_02", host.Log);
        }
    }

    /// <summary>
    /// A way is given to a monster only when its box names a point of the map and does not keep it in place.
    /// </summary>
    [TestMethod]
    public void ABoxGivesAWayOnlyToAMonsterThatMovesAndNamesAPointOfTheMap()
    {
        var stops = new Dictionary<int, WayStop> { [0] = Stop(0, 0f, PointType.None), [5] = Stop(5, 0f, PointType.None) };
        var random = new Random(1);

        Assert.AreEqual(5, WayRoute.From(stops, 5, false, random)?.Stop?.Id);
        Assert.IsNull(WayRoute.From(stops, 5, true, random), "A monster kept in place does not walk.");
        Assert.IsNull(WayRoute.From(stops, 0, false, random), "Zero names no point, whatever the map holds.");
        Assert.IsNull(WayRoute.From(stops, 6, false, random), "The point is not on the map.");
    }
}
