using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Lua;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// A cutscene a player watches in a maze: the whole party is told, the watcher is shielded and the maze waits for them, and
/// the party is told again when it is over.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MazeCutsceneTest
{
    private const string Cutscene = "CutScene/Test/Cutscene.xml";

    private sealed class Party : IDisposable
    {
        public World World { get; } = World.Create();
        public FakeTimeProvider Time { get; } = new();
        public SimulationClock Clock { get; }
        public RecordingConnection FirstLine { get; } = new();
        public RecordingConnection SecondLine { get; } = new();
        public Entity First { get; }
        public Entity Second { get; }
        public LuaMaze Maze { get; }

        public Party(byte channel = 0)
        {
            Clock = TestMazes.Clock(Time);
            First = Player(1, FirstLine);
            Second = Player(2, SecondLine);
            Maze = TestMazes.Create(World, First, clock: Clock, channel: channel);

            Maze.MarkLoaded(First);
            Maze.TryStart();

            Assert.IsTrue(Maze.Join(Second));
            Assert.IsTrue(Maze.MarkLoaded(Second));
        }

        private Entity Player(int person, RecordingConnection connection)
        {
            return World.Create(
                new ActorComponent(person, ActorType.User),
                new ServerSessionComponent(connection),
                new WorldComponent { Location = 0, Position = new Vector3(100f, 100f, 0f), Rotation = 0f, Jump = 0 });
        }

        public void Tick(int steps = 1)
        {
            for (var step = 0; step < steps; step++)
            {
                Time.Advance(SimulationClock.Period);
                Clock.Tick();
            }
        }

        /// <summary>
        /// What the player has been told on an opcode so far: the bodies, in order.
        /// </summary>
        public async Task<byte[][]> ToldAsync(Entity player, MessageOpcode opcode)
        {
            var connection = player == First ? FirstLine : SecondLine;

            await QueueMarker.SettleAsync(World.Get<ServerSessionComponent>(player), connection);

            return connection.Frames.Select(PlayerFrame.Open).Where(e => e.Opcode.Value == opcode.Value).Select(e => e.Body).ToArray();
        }

        public void Dispose()
        {
            Maze.Close();
            World.Dispose();
        }
    }

    private static readonly MessageOpcode PlayCutscene = new PersonPlayCutsceneResponse().Opcode;
    private static readonly MessageOpcode MoveInfo = new MovementInfoBtResponse().Opcode;

    [TestMethod]
    public async Task TheWholePartyIsToldWhenACutsceneStartsAndWhenItIsOverAndOnlyTheSkipperAtOnce()
    {
        using var party = new Party();

        await party.Maze.UpdateCutsceneAsync(party.First, true, Cutscene);

        CollectionAssert.AreEqual(new byte[][] { [2] }, await party.ToldAsync(party.First, PlayCutscene), "the watcher is told");
        CollectionAssert.AreEqual(new byte[][] { [2] }, await party.ToldAsync(party.Second, PlayCutscene), "so is the rest of the party");
        Assert.AreEqual(MazeState.StartBoss, party.Maze.MazeState, "the maze waits for the cutscene");

        await party.Maze.UpdateCutsceneAsync(party.First, false, Cutscene);

        CollectionAssert.AreEqual(new byte[][] { [2], [0] }, await party.ToldAsync(party.First, PlayCutscene), "the skipper is told at once");
        CollectionAssert.AreEqual(new byte[][] { [2] }, await party.ToldAsync(party.Second, PlayCutscene), "the rest is told when the maze has taken its step");

        party.Tick();

        CollectionAssert.AreEqual(new byte[][] { [2], [0], [0] }, await party.ToldAsync(party.First, PlayCutscene));
        CollectionAssert.AreEqual(new byte[][] { [2], [0] }, await party.ToldAsync(party.Second, PlayCutscene), "the notice that asks the party to wait is taken down");
        Assert.AreNotEqual(MazeState.StartBoss, party.Maze.MazeState, "the maze goes on");
    }

    [TestMethod]
    public async Task NothingHurtsAWatcherUntilTheirCutsceneIsOverAndThePartyIsToldSo()
    {
        using var party = new Party();
        var vitals = party.Maze.Creatures.Vitals;

        await party.Maze.UpdateCutsceneAsync(party.First, true, Cutscene);

        Assert.IsTrue(vitals.IsProtected(party.First), "the watcher");
        Assert.IsFalse(vitals.IsProtected(party.Second), "nobody else");

        await party.Maze.UpdateCutsceneAsync(party.First, false, Cutscene);
        party.Tick();

        Assert.IsFalse(vitals.IsProtected(party.First));

        var told = await party.ToldAsync(party.Second, MoveInfo);

        Assert.HasCount(2, told, "the shield on and off");
        CollectionAssert.AreEqual(told[0][..4], told[1][..4], "of the same actor");
        CollectionAssert.AreEqual(new[] { 0, 1 }, Switch(told[0]), "the switch that makes a mover invincible, on");
        CollectionAssert.AreEqual(new[] { 0, 0 }, Switch(told[1]), "and off");
    }

    /// <summary>
    /// The switch and its value of a message of a mover.
    /// </summary>
    private static int[] Switch(byte[] body) => [BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)), BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(8))];

    [TestMethod]
    public async Task ThePartyDoesNotWaitForAPlayerWhoLeavesInTheMiddleOfTheirCutscene()
    {
        using var party = new Party();

        await party.Maze.UpdateCutsceneAsync(party.First, true, Cutscene);

        Assert.IsFalse(party.Maze.Leave(party.First), "the maze goes on for the other player");

        CollectionAssert.AreEqual(new byte[][] { [2], [0] }, await party.ToldAsync(party.Second, PlayCutscene));
        Assert.AreNotEqual(MazeState.StartBoss, party.Maze.MazeState);
    }

    [TestMethod]
    public async Task TheOpenMazeOfTheWorldWaitsForNoCutscene()
    {
        using var party = new Party(channel: 1);

        await party.Maze.UpdateCutsceneAsync(party.First, true, Cutscene);

        Assert.IsTrue(party.Maze.IsWorld);
        Assert.IsFalse(party.Maze.Creatures.Vitals.IsProtected(party.First));
        Assert.AreNotEqual(MazeState.StartBoss, party.Maze.MazeState);
        Assert.IsEmpty(await party.ToldAsync(party.Second, PlayCutscene));
    }
}
