using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using OpenWorker.Persistence;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// A commit whose answer is lost after the database took it, or before it did, as the test says.
/// </summary>
internal sealed class LostCommit(bool landed) : DbTransactionInterceptor
{
    public int Left { get; set; } = 1;

    /// <summary>
    /// How many statements that come after the commit was lost fail too, as the lookup of what it wrote does when the database
    /// is gone just then.
    /// </summary>
    public int LookupFailures { get; set; }

    private bool _lost;

    /// <summary>
    /// Contexts of the database at <paramref name="connection"/> whose commits this spoils.
    /// </summary>
    public IDbContextFactory<PersistenceContext> FactoryOver(string connection)
    {
        var options = new DbContextOptionsBuilder<PersistenceContext>()
            .UseNpgsql(connection)
            .UsePersistenceDefaults()
            .AddInterceptors(this, new Lookup(this));

        return new PooledDbContextFactory<PersistenceContext>((DbContextOptions<PersistenceContext>)options.Options);
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
        InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (!landed && Left > 0)
        {
            Left--;
            _lost = true;

            throw new TimeoutException("The commit did not reach the database.");
        }

        return ValueTask.FromResult(result);
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (landed && Left > 0)
        {
            Left--;
            _lost = true;

            throw new TimeoutException("The answer of the commit was lost.");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Fails the statements a lost commit is followed by, as many as <see cref="LookupFailures"/> says.
    /// </summary>
    private sealed class Lookup(LostCommit owner) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Spoil();

            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Spoil();

            return ValueTask.FromResult(result);
        }

        private void Spoil()
        {
            if (owner._lost && owner.LookupFailures > 0)
            {
                owner.LookupFailures--;

                throw new IOException("The lookup did not reach the database.");
            }
        }
    }
}
