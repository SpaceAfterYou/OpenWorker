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
    /// Contexts of the database at <paramref name="connection"/> whose commits this spoils.
    /// </summary>
    public IDbContextFactory<PersistenceContext> FactoryOver(string connection)
    {
        var options = new DbContextOptionsBuilder<PersistenceContext>()
            .UseNpgsql(connection)
            .UsePersistenceDefaults()
            .AddInterceptors(this);

        return new PooledDbContextFactory<PersistenceContext>((DbContextOptions<PersistenceContext>)options.Options);
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
        InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (!landed && Left > 0)
        {
            Left--;

            throw new TimeoutException("The commit did not reach the database.");
        }

        return ValueTask.FromResult(result);
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (landed && Left > 0)
        {
            Left--;

            throw new TimeoutException("The answer of the commit was lost.");
        }

        return Task.CompletedTask;
    }
}
