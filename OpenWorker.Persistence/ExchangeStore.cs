using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;

namespace OpenWorker.Persistence;

/// <summary>
/// The exchange over the database. A purchase is one statement whose condition says what the listing must still be (on
/// sale, not ended, holding the count, not the buyer's, at the price shown), so two buyers on two servers cannot both take
/// the same item; a limit of a seller is counted in a transaction that holds the row of the seller; a listing taken back
/// is held for the rest of its transaction, so a purchase that comes meanwhile waits and then finds it gone. The letters a
/// change writes go in the same transaction as the change. A change whose commit throws may have landed all the same: it is
/// looked up by the key it wrote under, once the transaction that was lost has ended, and answers as if the answer had come.
/// </summary>
public sealed partial class ExchangeStore(IDbContextFactory<PersistenceContext> factory, TimeProvider? time = null, ILogger<ExchangeStore>? logger = null) : IExchangeStore
{
    /// <summary>
    /// How many times in all the lookup of a lost commit is made when it keeps failing itself, and how long the store waits
    /// between two.
    /// </summary>
    private const int SettleAttempts = 3;

    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(200);

    private readonly ILogger _logger = logger ?? NullLogger<ExchangeStore>.Instance;

    private DateTime Now => (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    #region The items a person keeps an eye on

    public async Task<List<int>> ListInterestsAsync(int person, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        return await database.ExchangeInterests
            .Where(e => e.PersonId == person)
            .OrderBy(e => e.CreatedAt)
            .Select(e => e.Item)
            .ToListAsync(cancellationToken);
    }

    public async Task<ExchangeInterestOutcome> AddInterestAsync(int person, int item, int limit, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await RowLocks.HoldPersonsAsync(database, person, person);

        var items = database.ExchangeInterests.Where(e => e.PersonId == person);

        if (await items.AnyAsync(e => e.Item == item, cancellationToken))
        {
            return ExchangeInterestOutcome.Already;
        }

        if (await items.CountAsync(cancellationToken) >= limit)
        {
            return ExchangeInterestOutcome.Full;
        }

        database.ExchangeInterests.Add(new ExchangeInterestPersistent { PersonId = person, Item = item, CreatedAt = Now });

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ExchangeInterestOutcome.Already;
        }

        await transaction.CommitAsync(cancellationToken);

        return ExchangeInterestOutcome.Added;
    }

    public async Task<bool> RemoveInterestAsync(int person, int item, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        return await database.ExchangeInterests
            .Where(e => e.PersonId == person && e.Item == item)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    #endregion

    #region The listings of a seller

    public async Task<List<ExchangeListingPersistent>> ListMineAsync(int person, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        return await database.ExchangeListings
            .Where(e => e.SellerId == person)
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<ExchangeListingPersistent?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        return await database.ExchangeListings.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
    }

    public Task<ExchangeListingResult> AddWaitingAsync(ExchangeListingDraft draft, int limit, CancellationToken cancellationToken = default)
    {
        return SettledAsync<ExchangeListingResult, ExchangeListingPersistent>(
            committing => AddWaitingOnceAsync(draft, limit, committing, cancellationToken),
            written => FindWaitingAsync(written, cancellationToken),
            cancellationToken);
    }

    private async Task<ExchangeListingResult> AddWaitingOnceAsync(
        ExchangeListingDraft draft,
        int limit,
        Action<ExchangeListingPersistent> committing,
        CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await RowLocks.HoldPersonsAsync(database, draft.Seller, draft.Seller);

        var waiting = await database.ExchangeListings
            .CountAsync(e => e.SellerId == draft.Seller && e.State == ExchangeListingState.Waiting, cancellationToken);

        if (waiting >= limit)
        {
            return new ExchangeListingResult(ExchangeOutcome.Full, null);
        }

        var now = Now;

        // Under a serial known before the write, so that a write whose answer is lost can be found.
        var serial = await database.Database
            .SqlQueryRaw<long>($"""SELECT nextval('"{PersistenceContext.ItemSerialSequence}"') AS "Value" """)
            .SingleAsync(cancellationToken);

        var listing = new ExchangeListingPersistent
        {
            Serial = serial,
            SellerId = draft.Seller,
            SellerName = draft.SellerName,
            SellerHero = draft.SellerHero,
            Item = draft.Goods.Item,
            Goods = draft.Goods,
            InitialCount = draft.Goods.Count,
            Count = draft.Goods.Count,
            State = ExchangeListingState.Waiting,
            Group = draft.Group,
            SubGroup = draft.SubGroup,
            UseClass = draft.UseClass,
            Level = draft.Level,
            Rank = draft.Rank,
            Upgrade = draft.Goods.Upgrade,
            CreatedAt = now,
            UpdatedAt = now
        };

        database.ExchangeListings.Add(listing);

        await database.SaveChangesAsync(cancellationToken);

        committing(listing);

        await transaction.CommitAsync(cancellationToken);

        return new ExchangeListingResult(ExchangeOutcome.Done, listing);
    }

    /// <summary>
    /// The listing that was written under its serial, if the write landed.
    /// </summary>
    private async Task<ExchangeListingResult?> FindWaitingAsync(ExchangeListingPersistent written, CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        // The transaction that was lost held the row of the seller from its first statement: when this gets it, that one has ended.
        await database.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Persons" WHERE "Id" = {written.SellerId} FOR UPDATE""", cancellationToken);

        var listing = await database.ExchangeListings.FirstOrDefaultAsync(e => e.Serial == written.Serial, cancellationToken);

        return listing is null ? null : new ExchangeListingResult(ExchangeOutcome.Done, listing);
    }

    public Task<ExchangeListingResult> PutOnSaleAsync(
        long serial,
        int seller,
        long priceOne,
        byte saleRate,
        DateTime expiresAt,
        int limit,
        CancellationToken cancellationToken = default)
    {
        return SettledAsync<ExchangeListingResult, ExchangeListingPersistent>(
            committing => PutOnSaleOnceAsync(serial, seller, priceOne, saleRate, expiresAt, limit, committing, cancellationToken),
            written => FindOnSaleAsync(written, cancellationToken),
            cancellationToken);
    }

    private async Task<ExchangeListingResult> PutOnSaleOnceAsync(
        long serial,
        int seller,
        long priceOne,
        byte saleRate,
        DateTime expiresAt,
        int limit,
        Action<ExchangeListingPersistent> committing,
        CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await RowLocks.HoldPersonsAsync(database, seller, seller);

        var listing = await database.ExchangeListings
            .AsTracking()
            .FirstOrDefaultAsync(e => e.Serial == serial && e.SellerId == seller, cancellationToken);

        if (listing is null)
        {
            return new ExchangeListingResult(ExchangeOutcome.Missing, null);
        }

        if (listing.State != ExchangeListingState.Waiting)
        {
            return new ExchangeListingResult(ExchangeOutcome.WrongState, listing);
        }

        var onSale = await database.ExchangeListings
            .CountAsync(e => e.SellerId == seller && e.State == ExchangeListingState.OnSale, cancellationToken);

        if (onSale >= limit)
        {
            return new ExchangeListingResult(ExchangeOutcome.Full, listing);
        }

        listing.State = ExchangeListingState.OnSale;
        listing.PriceOne = priceOne;
        listing.SaleRate = saleRate;
        listing.ExpiresAt = expiresAt;
        listing.UpdatedAt = Now;

        await database.SaveChangesAsync(cancellationToken);

        committing(listing);

        await transaction.CommitAsync(cancellationToken);

        return new ExchangeListingResult(ExchangeOutcome.Done, listing);
    }

    /// <summary>
    /// The listing as this request put it on sale, if the write landed. The same listing on sale at another price or end is
    /// the sale of another request.
    /// </summary>
    private async Task<ExchangeListingResult?> FindOnSaleAsync(ExchangeListingPersistent written, CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        // The transaction that was lost held the row of the seller from its first statement: when this gets it, that one has ended.
        await database.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Persons" WHERE "Id" = {written.SellerId} FOR UPDATE""", cancellationToken);

        var listing = await database.ExchangeListings
            .FirstOrDefaultAsync(e => e.Serial == written.Serial && e.SellerId == written.SellerId, cancellationToken);

        // The database keeps microseconds, the clock of the server counts finer.
        var same = listing is { State: ExchangeListingState.OnSale } &&
                   listing.PriceOne == written.PriceOne &&
                   listing.SaleRate == written.SaleRate &&
                   listing.ExpiresAt is { } ends && written.ExpiresAt is { } wrote &&
                   Math.Abs((ends - wrote).Ticks) <= TimeSpan.TicksPerMicrosecond;

        return same ? new ExchangeListingResult(ExchangeOutcome.Done, listing) : null;
    }

    public async Task<ExchangeRecallResult> RecallAsync(
        long serial,
        int seller,
        Func<ExchangeListingPersistent, PostPersistent> letter,
        CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        // Held until the end: a purchase of it waits, and finds it gone.
        await database.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "ExchangeListings" WHERE "Serial" = {serial} AND "SellerId" = {seller} FOR UPDATE""",
            cancellationToken);

        var listing = await database.ExchangeListings
            .AsTracking()
            .FirstOrDefaultAsync(e => e.Serial == serial && e.SellerId == seller, cancellationToken);

        if (listing is null)
        {
            return new ExchangeRecallResult(ExchangeOutcome.Missing, null, null);
        }

        var written = letter(listing);

        database.ExchangeListings.Remove(listing);
        database.Posts.Add(written);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ExchangeRecallResult(ExchangeOutcome.Done, listing, written);
    }

    #endregion

    #region Buyers

    public async Task<(int Total, List<ExchangeListingPersistent> Page)> SearchAsync(
        ExchangeSearch search,
        int page,
        int pageSize,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        var listings = database.ExchangeListings
            .Where(e => e.State == ExchangeListingState.OnSale && e.Count > 0 && e.ExpiresAt > now);

        if (search.Item > 0)
        {
            listings = listings.Where(e => e.Item == search.Item);
        }

        if (search.Group >= 0)
        {
            listings = listings.Where(e => e.Group == search.Group);
        }

        if (search.SubGroup >= 0)
        {
            listings = listings.Where(e => e.SubGroup == search.SubGroup);
        }

        // An item for every character matches any character.
        if (search.UseClass >= 0)
        {
            listings = listings.Where(e => e.UseClass == search.UseClass || e.UseClass == 0);
        }

        if (search.LevelMin >= 0)
        {
            listings = listings.Where(e => e.Level >= search.LevelMin);
        }

        if (search.LevelMax >= 0)
        {
            listings = listings.Where(e => e.Level <= search.LevelMax);
        }

        if (search.RankMin >= 0)
        {
            listings = listings.Where(e => e.Rank >= search.RankMin);
        }

        if (search.RankMax >= 0)
        {
            listings = listings.Where(e => e.Rank <= search.RankMax);
        }

        if (search.PriceMax >= 0)
        {
            listings = listings.Where(e => e.PriceOne <= search.PriceMax);
        }

        if (search.UpgradeMin >= 0)
        {
            listings = listings.Where(e => e.Upgrade >= search.UpgradeMin);
        }

        var total = await listings.CountAsync(cancellationToken);

        var found = await listings
            .OrderBy(e => e.PriceOne)
            .ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (total, found);
    }

    public Task<ExchangeBuyResult> BuyAsync(
        int id,
        int buyer,
        int item,
        short count,
        long priceOne,
        DateTime now,
        ExchangeSaleLetters letters,
        CancellationToken cancellationToken = default)
    {
        return SettledAsync<ExchangeBuyResult, ExchangeBuyResult>(
            committing => BuyOnceAsync(id, buyer, item, count, priceOne, now, letters, committing, cancellationToken),
            written => FindSaleAsync(id, written, cancellationToken),
            cancellationToken);
    }

    private async Task<ExchangeBuyResult> BuyOnceAsync(
        int id,
        int buyer,
        int item,
        short count,
        long priceOne,
        DateTime now,
        ExchangeSaleLetters letters,
        Action<ExchangeBuyResult> committing,
        CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        // The one statement that decides: of two buyers of the last item, the second finds the count gone.
        var taken = await database.ExchangeListings
            .Where(e => e.Id == id &&
                        e.Item == item &&
                        e.State == ExchangeListingState.OnSale &&
                        e.ExpiresAt > now &&
                        e.Count >= count &&
                        e.SellerId != buyer &&
                        e.PriceOne == priceOne)
            .ExecuteUpdateAsync(e => e
                .SetProperty(x => x.Count, x => x.Count - count)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);

        if (taken == 0)
        {
            var listing = await database.ExchangeListings.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

            return new ExchangeBuyResult(Refusal(listing, buyer, item, count, priceOne, now), listing, null, null);
        }

        var sold = await database.ExchangeListings
            .AsTracking()
            .FirstAsync(e => e.Id == id, cancellationToken);

        // The letter to the buyer is written under a serial known before the write, so that a write whose answer is lost can
        // be found.
        var serial = await PostStore.NextSerialAsync(database, cancellationToken);

        var (toBuyer, toSeller) = letters(sold, count, serial);

        database.Posts.Add(toBuyer);
        database.Posts.Add(toSeller);
        database.ExchangeSales.Add(new ExchangeSalePersistent { Item = sold.Item, Count = count, PriceOne = priceOne, SoldAt = now });

        // Sold out: it leaves the list of the seller.
        if (sold.Count == 0)
        {
            database.ExchangeListings.Remove(sold);
        }

        await database.SaveChangesAsync(cancellationToken);

        var result = new ExchangeBuyResult(ExchangeOutcome.Done, sold, toBuyer, toSeller);

        committing(result);

        await transaction.CommitAsync(cancellationToken);

        return result;
    }

    /// <summary>
    /// The sale as it was made, if its letters landed.
    /// </summary>
    private async Task<ExchangeBuyResult?> FindSaleAsync(int id, ExchangeBuyResult written, CancellationToken cancellationToken)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        // The purchase holds the row of the listing from its first statement to its end; when it sold the listing out, the wait
        // ends with the delete.
        await database.Database.ExecuteSqlAsync($"""SELECT 1 FROM "ExchangeListings" WHERE "Id" = {id} FOR UPDATE""", cancellationToken);

        var serial = written.ToBuyer!.Id;

        return await database.Posts.AnyAsync(e => e.Id == serial, cancellationToken) ? written : null;
    }

    public async Task<List<ExchangeSalePersistent>> ListSalesAsync(int item, int count, CancellationToken cancellationToken = default)
    {
        await using var database = await factory.CreateDbContextAsync(cancellationToken);

        return await database.ExchangeSales
            .Where(e => e.Item == item)
            .OrderByDescending(e => e.SoldAt)
            .ThenByDescending(e => e.Id)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a change that is written in one transaction. When its commit throws, the transaction may have landed all the same:
    /// <paramref name="settle"/> is asked, in a context of its own, after the rows the lost transaction held are free (so it
    /// has ended, one way or the other, and cannot land later), whether what the change wrote is there; it answers as the
    /// change would have, or nothing, and then the failure goes on. A lookup that fails itself is made again a few times;
    /// when none of them gets an answer, the failure of the commit goes on, not the failure of the lookup. A failure before
    /// the commit is not settled: the transaction is rolled back. The change names what it wrote just before it commits.
    /// </summary>
    private async Task<T> SettledAsync<T, TWritten>(
        Func<Action<TWritten>, Task<T>> change,
        Func<TWritten, Task<T?>> settle,
        CancellationToken cancellationToken)
        where T : struct
    {
        TWritten? written = default;
        var committing = false;

        try
        {
            return await change(wrote =>
            {
                written = wrote;
                committing = true;
            });
        }

        catch (Exception) when (committing && !cancellationToken.IsCancellationRequested)
        {
            if (await SettleAsync(settle, written!, cancellationToken) is { } landed)
            {
                return landed;
            }

            throw;
        }
    }

    /// <summary>
    /// Asks <paramref name="settle"/> again while it fails, up to <see cref="SettleAttempts"/> times in all: it holds a row and
    /// reads, so asking twice changes nothing. Null when it said the change did not land, and when it never answered.
    /// </summary>
    private async Task<T?> SettleAsync<T, TWritten>(Func<TWritten, Task<T?>> settle, TWritten written, CancellationToken cancellationToken)
        where T : struct
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await settle(written);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogSettleFailed(_logger, exception, attempt, SettleAttempts);

                if (attempt == SettleAttempts)
                {
                    return null;
                }
            }

            await Task.Delay(SettleDelay, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking up whether a lost commit of the exchange landed failed (attempt {Attempt} of {Attempts})")]
    private static partial void LogSettleFailed(ILogger logger, Exception exception, int attempt, int attempts);

    /// <summary>
    /// Why a purchase found nothing to take, read after the statement that decided.
    /// </summary>
    private static ExchangeOutcome Refusal(ExchangeListingPersistent? listing, int buyer, int item, short count, long priceOne, DateTime now)
    {
        if (listing is null)
        {
            return ExchangeOutcome.Missing;
        }

        if (listing.SellerId == buyer)
        {
            return ExchangeOutcome.Own;
        }

        if (listing.State != ExchangeListingState.OnSale || listing.Item != item || listing.PriceOne != priceOne)
        {
            return ExchangeOutcome.Changed;
        }

        if (listing.ExpiresAt <= now)
        {
            return ExchangeOutcome.Expired;
        }

        return listing.Count < count ? ExchangeOutcome.NotEnough : ExchangeOutcome.Changed;
    }

    #endregion
}
