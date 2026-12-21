using Arch.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.Gameplay.Modules.Persistence;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the writer logs when the database is down.
/// </summary>
[TestClass]
public sealed class PersistenceWriterOutageTest
{
    /// <summary>
    /// A database that does not answer.
    /// </summary>
    private sealed class FailingStore : IPersonStore
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task SaveChangesAsync(IReadOnlyList<PersonChanges> batch, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);

            return Task.FromException(new TimeoutException("The database does not answer."));
        }

        public Task<List<ItemPersistent>> LoadItemsAsync(int person, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long[]> ReserveSerialsAsync(int count, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> LoadDocumentAsync(int person, PersonStateKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Dictionary<PersonStateKind, string>> LoadDocumentsAsync(int person, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// A player of a person, with one changed item.
    /// </summary>
    private sealed class Online
    {
        public Online(World world, int person)
        {
            var dirty = new PersonDirty(person);

            Write = new PersonWrite(world.Create(new DirtyComponent(dirty)), dirty, PersonSections.Inventory, new PersonChanges { Person = person, Removed = [person] });
        }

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
        var store = new FailingStore();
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
}
