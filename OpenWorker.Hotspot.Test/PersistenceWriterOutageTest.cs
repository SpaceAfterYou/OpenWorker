using System.Buffers.Binary;
using System.Data.Common;
using Arch.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Hotspot.Modules.Persons.Enums;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the writer does when the database is down, and when it has lost the row of a person that is playing.
/// </summary>
[TestClass]
public sealed class PersistenceWriterOutageTest
{
    private sealed class RowRefused : DbException
    {
        public override string? SqlState => "23503";
    }

    /// <summary>
    /// A database that answers once the gate opens: it takes what it is given, refuses what refers to the persons it has
    /// lost, and when none are named, does not answer at all.
    /// </summary>
    private sealed class FailingStore(Task gate, params int[] gone) : IPersonStore
    {
        private readonly Lock _lock = new();
        private readonly List<int> _written = [];
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public int[] Written
        {
            get
            {
                lock (_lock)
                {
                    return [.. _written];
                }
            }
        }

        public async Task SaveChangesAsync(IReadOnlyList<PersonChanges> batch, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);

            await gate;

            if (gone.Length == 0)
            {
                throw new TimeoutException("The database does not answer.");
            }

            if (batch.Any(e => gone.Contains(e.Person)))
            {
                throw new RowRefused();
            }

            lock (_lock)
            {
                _written.AddRange(batch.Select(e => e.Person));
            }
        }

        public Task<List<ItemPersistent>> LoadItemsAsync(int person, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long[]> ReserveSerialsAsync(int count, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> LoadDocumentAsync(int person, PersonStateKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Dictionary<PersonStateKind, string>> LoadDocumentsAsync(int person, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// A player of a person, with a connection of its own and one changed item.
    /// </summary>
    private sealed class Online
    {
        public Online(World world, int person)
        {
            Dirty = new PersonDirty(person);
            Connection = new RecordingConnection();
            Session = new ServerSessionComponent(Connection);
            Entity = world.Create(new DirtyComponent(Dirty), Session, new ClaimsComponent(1000 + person, 0));
            Write = new PersonWrite(Entity, Dirty, PersonSections.Inventory, new PersonChanges { Person = person, Removed = [person] });
        }

        public PersonDirty Dirty { get; }

        public RecordingConnection Connection { get; }

        public ServerSessionComponent Session { get; }

        public Entity Entity { get; }

        public PersonWrite Write { get; }
    }

    /// <summary>
    /// The database does not answer: each round of tries is one line of the log, however many persons wait, instead of one
    /// line for every person and try.
    /// </summary>
    [TestMethod]
    public async Task ADatabaseThatDoesNotAnswerIsLoggedOnceForEachRound()
    {
        using var world = World.Create();
        using var loop = new WorldLoop(NullLogger<WorldLoop>.Instance);

        var time = new FakeTimeProvider();
        var store = new FailingStore(Task.CompletedTask);
        var logger = new FakeLogger<PersistenceWriter>();
        var writer = new PersistenceWriter(store, loop, new PersonSnapshots(world, [], []), logger, time: time);

        await writer.StartAsync(CancellationToken.None);

        var players = await loop.InvokeAsync(() => Enumerable.Range(1, 3).Select(e => new Online(world, e)).ToList());
        var done = writer.EnqueueAsync([.. players.Select(e => e.Write)]);

        await MetricAssertions.UntilAsync(() =>
        {
            time.Advance(PersistenceWriter.RetryDelay);

            return done.IsCompleted;
        }, "the writes are given up after their attempts");

        Assert.IsFalse(await done);
        Assert.AreEqual(PersistenceWriter.MaxAttempts, store.Calls, "the three persons are tried together in every round");
        Assert.AreEqual(store.Calls, logger.Collector.GetSnapshot().Count(e => e.Level == LogLevel.Warning), "one warning for each round");

        await writer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A player whose row is gone from the database is told so and disconnected, and nobody else is: not a player who is
    /// written, nor one that took the entity of a player who had gone by the time the database answered.
    /// </summary>
    [TestMethod]
    public async Task APlayerWhoseRowIsGoneIsDisconnected()
    {
        using var world = World.Create();
        using var loop = new WorldLoop(NullLogger<WorldLoop>.Instance);

        var gate = new TaskCompletionSource();
        var store = new FailingStore(gate.Task, 1, 2);
        var writer = new PersistenceWriter(store, loop, new PersonSnapshots(world, [], []), NullLogger<PersistenceWriter>.Instance);

        await writer.StartAsync(CancellationToken.None);

        var (left, gone, written) = await loop.InvokeAsync(() => (new Online(world, 1), new Online(world, 2), new Online(world, 3)));
        var done = writer.EnqueueAsync([left.Write, gone.Write, written.Write]);

        // The first has left and its entity is taken by another player while the database is still to answer.
        var other = await loop.InvokeAsync(() =>
        {
            world.Destroy(left.Entity);

            return new Online(world, 4);
        });

        gate.SetResult();

        Assert.IsFalse(await done);
        await gone.Session.Closed.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.HasCount(1, gone.Connection.Frames);

        var frame = PlayerFrame.Open(gone.Connection.Frames[0]);

        Assert.IsTrue(frame.Is(GroupOpcode.Character, (byte)CharacterOpcode.KickOut));
        Assert.AreEqual((byte)PersonKickOutReason.DbSyncWorld, frame.Body[0]);
        Assert.AreEqual(1002, BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(1)));
        CollectionAssert.AreEqual(new[] { 3 }, store.Written, "the others are written");

        foreach (var player in new[] { left, written, other })
        {
            Assert.IsFalse(player.Session.Closed.IsCompleted, "a player that is not gone stays connected");
            Assert.IsEmpty(await QueueMarker.SentAsync(player.Session, player.Connection));

            player.Session.Abort();
        }

        await writer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A player whose connection is closing and whose own last write is refused because its row is gone is not told so: it
    /// is leaving already, and a second message to it would only follow the first.
    /// </summary>
    [TestMethod]
    public async Task APlayerWhoIsLeavingIsNotKickedOutWhenItsRowIsGone()
    {
        using var world = World.Create();
        using var loop = new WorldLoop(NullLogger<WorldLoop>.Instance);

        var gate = new TaskCompletionSource();
        var store = new FailingStore(gate.Task, 1);
        var writer = new PersistenceWriter(store, loop, new PersonSnapshots(world, [], []), NullLogger<PersistenceWriter>.Instance);

        await writer.StartAsync(CancellationToken.None);

        var player = await loop.InvokeAsync(() => new Online(world, 1));
        var leaving = await loop.InvokeAsync(() => writer.LeaveAsync(1, [player.Write]));

        gate.SetResult();

        await leaving.WaitAsync(TimeSpan.FromSeconds(10));

        // Everything the writer posted to the loop has run by now; the close sends what was queued, then ends.
        await writer.StopAsync(CancellationToken.None);
        await loop.InvokeAsync(() => player.Session.Disconnect());
        await player.Session.Closed.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsEmpty(player.Connection.Frames, "the leaving player gets nothing from the writer");
    }
}
