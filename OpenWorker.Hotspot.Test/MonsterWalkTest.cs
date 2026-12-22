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

        await arena.SettleAsync();

        var walks = Walks(arena);
        var before = HeldMonsterTest.Stops(arena).Length;

        Assert.IsGreaterThan(0, walks, "The walk is told.");

        arena.Body.StopMoving(true);
        arena.Body.StopMoving(true);

        Assert.IsTrue(arena.Body.MoveTo(arena.Far, run: true));
        arena.Advance(1);

        await arena.SettleAsync();

        Assert.IsGreaterThan(walks, Walks(arena), "The next walk is told.");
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

        var newcomer = arena.World.Create(new ServerSessionComponent(late));

        arena.Maze.Creatures.ShowAllTo(newcomer);

        await QueueMarker.SettleAsync(arena.World.Get<ServerSessionComponent>(newcomer), late);

        Assert.IsGreaterThan(0, Walks(late), "The walk is told to the client that came in.");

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

        await arena.SettleAsync();

        var late = new RecordingConnection();
        var told = Walks(arena);

        Assert.IsGreaterThan(0, told, "The walk is told.");

        // The maze service has the client among the players already when it tells it what lives there.
        var newcomer = arena.World.Create(new ServerSessionComponent(late));

        arena.Maze.Creatures.Attach(newcomer);
        arena.Maze.Creatures.ShowAllTo(newcomer);

        await arena.SettleAsync();
        await QueueMarker.SettleAsync(arena.World.Get<ServerSessionComponent>(newcomer), late);

        Assert.AreEqual(told + 1, Walks(arena), "Once to each of those in the maze.");
        Assert.AreEqual(1, Walks(late), "Once to the client that came in.");
    });

    private static int Walks(HeldMonsterTest.Arena arena) => Walks(arena.Connection);

    private static int Walks(RecordingConnection connection) => connection.Frames.Select(PlayerFrame.Open)
        .Count(e => e.Is(GroupOpcode.Move, (byte)MoveOpcode.MoveBt));
}
