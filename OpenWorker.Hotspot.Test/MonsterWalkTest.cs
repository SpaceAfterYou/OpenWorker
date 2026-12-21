using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the clients are told of a monster's walk.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MonsterWalkTest
{
    /// <summary>
    /// A monster that has stopped and is told to stop again where it stands is not told to the clients twice: a second stop
    /// makes the client walk it back to the place of the message.
    /// </summary>
    [TestMethod]
    public Task AStopIsToldOncePerPlace() => HeldMonsterTest.WithArenaAsync(async arena =>
    {
        Assert.IsTrue(arena.Body.MoveTo(arena.Far, run: true));

        arena.Advance(20);

        await MetricAssertions.UntilAsync(() => Walks(arena) > 0, "The walk is told.");

        var before = HeldMonsterTest.Stops(arena).Length;

        arena.Body.StopMoving(true);
        arena.Body.StopMoving(true);

        // The next walk is told after the stops, so once it is there every stop is.
        var walks = Walks(arena);

        Assert.IsTrue(arena.Body.MoveTo(arena.Far, run: true));
        arena.Advance(1);

        await MetricAssertions.UntilAsync(() => Walks(arena) > walks, "The next walk is told.");

        Assert.HasCount(before + 1, HeldMonsterTest.Stops(arena));
    });

    /// <summary>
    /// A client that comes in while a monster walks is told the walk from where the monster is, after the monster itself.
    /// </summary>
    [TestMethod]
    public Task AClientThatComesInIsToldAWalkInProgress() => HeldMonsterTest.WithArenaAsync(async arena =>
    {
        Assert.IsTrue(arena.Body.MoveTo(arena.Far, run: true));

        arena.Advance(10);

        var late = new RecordingConnection();

        arena.Maze.Creatures.ShowAllTo(arena.World.Create(new ServerSessionComponent(late)));

        await MetricAssertions.UntilAsync(() => Walks(late) > 0, "The walk is told to the client that came in.");

        var walk = late.Frames.Select(PlayerFrame.Open).First(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.MoveBt));

        Assert.AreEqual(arena.Position.X, walk.X, 1f);
    });

    /// <summary>
    /// The walk told because a client comes in goes to everyone in the maze, once each, the client that came in included.
    /// </summary>
    [TestMethod]
    public Task AWalkInProgressIsToldToEveryoneWhenAClientComesIn() => HeldMonsterTest.WithArenaAsync(async arena =>
    {
        Assert.IsTrue(arena.Body.MoveTo(arena.Far, run: true));

        arena.Advance(10);

        await MetricAssertions.UntilAsync(() => Walks(arena) > 0, "The walk is told.");

        var late = new RecordingConnection();
        var told = Walks(arena);

        // The maze service has the client among the players already when it tells it what lives there.
        var newcomer = arena.World.Create(new ServerSessionComponent(late));

        arena.Maze.Creatures.Attach(newcomer);
        arena.Maze.Creatures.ShowAllTo(newcomer);

        await MetricAssertions.UntilAsync(() => Walks(arena) > told && Walks(late) > 0, "The walk is told to those in the maze and to the client that came in.");
        await Task.Delay(100);

        Assert.AreEqual(told + 1, Walks(arena), "Once to each of those in the maze.");
        Assert.AreEqual(1, Walks(late), "Once to the client that came in.");
    });

    private static int Walks(HeldMonsterTest.Arena arena) => Walks(arena.Connection);

    private static int Walks(RecordingConnection connection) => connection.Frames.Select(PlayerFrame.Open)
        .Count(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.MoveBt));
}
