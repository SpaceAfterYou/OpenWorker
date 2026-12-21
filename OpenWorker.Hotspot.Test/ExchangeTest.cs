using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Exchange;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Post;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Hotspot.Enums;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Messages.Response.Person.Enums;
using OpenWorker.Hotspot.Modules.Exchange.Requests;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Persistence;
using OpenWorker.Server.Common.Services;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The exchange against a real Postgres: the store, and the handlers over it on one server and across two. Each run migrates
/// a database of its own and drops it after. Set OPENWORKER_TEST_POSTGRES to a connection string without a database.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ExchangeTest
{
    private const string Variable = "OPENWORKER_TEST_POSTGRES";

    // An item that does not stack, of a kind whose fee is 3000, the only rows of the tables of the test.
    private const int Sword = 900_000_001;
    private const int Kind = 110101;
    private const long Fee = 3000;

    private static IDbContextFactory<PersistenceContext> Factory { get; set; } = null!;

    private static string Connection { get; set; } = null!;

    private static ServiceProvider? Services { get; set; }

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext _)
    {
        var connection = Environment.GetEnvironmentVariable(Variable);

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive("OPENWORKER_TEST_POSTGRES is not set.");
        }

        var database = "openworker_test_" + Guid.NewGuid().ToString("N");

        Connection = connection + ";Database=" + database;

        Services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(Connection)
                .UsePersistenceDefaults())
            .BuildServiceProvider();

        Factory = Services.GetRequiredService<IDbContextFactory<PersistenceContext>>();

        await using var context = await Factory.CreateDbContextAsync();

        await context.Database.MigrateAsync();
    }

    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if (Services is null)
        {
            return;
        }

        await using (var context = await Factory.CreateDbContextAsync())
        {
            await context.Database.EnsureDeletedAsync();
        }

        await Services.DisposeAsync();
    }

    private static async Task<(int Account, int Person)> CreatePersonAsync(string name)
    {
        await using var database = await Factory.CreateDbContextAsync();

        var account = new AccountPersistent { Username = name, PasswordHash = [], SaltHash = [] };
        var gate = new GatePersistent { Name = name };

        var person = new PersonPersistent
        {
            Name = name,
            Hero = Hero.Haru,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 10003, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0,
            FatiguePointCommon = 200,
            Account = account,
            Gate = gate
        };

        database.AddRange(account, gate, person);

        await database.SaveChangesAsync();

        return (account.Id, person.Id);
    }

    private static ExchangeListingDraft Draft(int seller, short count = 1, byte upgrade = 0)
    {
        return new ExchangeListingDraft(seller, "seller", 1, new PostItemPersistent { Item = Sword, Count = count, Upgrade = upgrade }, 11, 1, 0, 1, 3);
    }

    private static (PostPersistent, PostPersistent) Letters(ExchangeListingPersistent listing, short count, long serial, int buyer)
    {
        return ExchangeListings.SaleLetters(listing, count, serial, buyer, "buyer", 1, DateTime.UtcNow);
    }

    #region Tables of the test

    private static ItemCatalog Catalog()
    {
        var item = new byte[1024];

        BitConverter.TryWriteBytes(item, Sword);
        BitConverter.TryWriteBytes(item.AsSpan(4), Kind);

        // The kind: group 11, sub group 1, the common bag.
        var kind = new byte[1024];

        BitConverter.TryWriteBytes(kind, Kind);
        kind[4] = 11;
        kind[7] = 1;

        return new ItemCatalog(
            new ReadOnlyCollection<ItemRow>([new ItemRow(new BinaryReader(new MemoryStream(item)))]),
            new ReadOnlyCollection<ItemClassifyRow>([new ItemClassifyRow(new BinaryReader(new MemoryStream(kind)))]),
            new([]),
            new([]));
    }

    private static ReadOnlyCollection<ItemClassifyFeeRow> Fees()
    {
        var row = new byte[19];

        BitConverter.TryWriteBytes(row, Kind);
        BitConverter.TryWriteBytes(row.AsSpan(15), (ushort)Fee);

        return new ReadOnlyCollection<ItemClassifyFeeRow>([new ItemClassifyFeeRow(new BinaryReader(new MemoryStream(row)))]);
    }

    private static void Equip(TestServer server, TestPlayer player, int account, ItemCatalog catalog, long gold)
    {
        var factory = new InventoryFactory(catalog, new([]), new LocalItemSerials());

        var person = new PersonPersistent
        {
            Id = player.Person, Name = player.Name, Hero = Hero.Lily,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
            Account = null!, Gate = null!
        };

        server.World.Add(player.Entity,
            new InventoryComponent(factory.CreateNew(person)),
            new CurrencyComponent { Gold = gold },
            new ClaimsComponent(account, 0),
            new TradePasswordComponent { Password = "hash", State = PasswordProtectionState.Authenticated },
            new AccessComponent(AccessLevel.None),
            new ExchangeSearchComponent());
    }

    private static ExchangeService Service(
        TestServer server,
        ItemCatalog catalog,
        IExchangeStore? store = null,
        IPersonFlush? persons = null,
        TimeProvider? time = null)
    {
        var inventory = new InventoryService(server.World, catalog, new LocalItemSerials());

        return new ExchangeService(server.World, store ?? new ExchangeStore(Factory), new PostStore(Factory), inventory, server.Network,
            persons ?? TestPersonFlush.Written, Fees(), NullLogger<ExchangeService>.Instance, time: time);
    }

    /// <summary>
    /// The store of the exchange with a purchase that fails the way a lost connection does.
    /// </summary>
    public class PurchaseFails : System.Reflection.DispatchProxy
    {
        public IExchangeStore Inner { get; set; } = null!;

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IExchangeStore.BuyAsync))
            {
                return Task.FromException<ExchangeBuyResult>(new TimeoutException("the database does not answer"));
            }

            return targetMethod.Invoke(Inner, args);
        }
    }

    /// <summary>
    /// The database fails in the middle of a purchase: nothing was sold, so the buyer keeps its gold, and is answered with the
    /// code of the purchase rather than left waiting.
    /// </summary>
    [TestMethod]
    public async Task APurchaseTheDatabaseFailsCostsTheBuyerNothing()
    {
        var (_, seller) = await CreatePersonAsync("failseller");
        var (buyerAccount, buyer) = await CreatePersonAsync("failbuyer");

        var real = new ExchangeStore(Factory);
        var waiting = await real.AddWaitingAsync(Draft(seller, upgrade: 0), 10);
        var listing = (await real.PutOnSaleAsync(waiting.Listing!.Serial, seller, 2_000, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;

        var failing = System.Reflection.DispatchProxy.Create<IExchangeStore, PurchaseFails>();

        ((PurchaseFails)(object)failing).Inner = real;

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(buyer, "failbuyer");

        Equip(server, player, buyerAccount, catalog, 5_000);

        var service = Service(server, catalog, failing);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = listing.Id, Item = Sword, Count = 1 }));

        Assert.AreEqual(5_000, server.World.Get<CurrencyComponent>(player.Entity).Gold);
        Assert.AreEqual((short)1, (await real.FindAsync(listing.Id))!.Count, "the listing is untouched");

        var answer = player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange);

        Assert.AreEqual((byte)ExchangeOpcode.ItemBuy, answer.Command);
        Assert.AreEqual(ExchangeCodes.Mismatch, Result(answer), "the buyer is answered");

        // The tests of this class share one exchange: the listing leaves it again.
        await real.RecallAsync(listing.Serial, seller, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
    }

    /// <summary>
    /// The price of a purchase is written before the store is asked: when that write fails, nothing is bought, the gold comes
    /// back and the buyer is answered. A crash after the write can then only lose the price, never leave the item bought and
    /// the price still in the purse.
    /// </summary>
    [TestMethod]
    public async Task APurchaseWhosePriceIsNotWrittenFirstIsNotMade()
    {
        var (_, seller) = await CreatePersonAsync("unpaidseller");
        var (buyerAccount, buyer) = await CreatePersonAsync("unpaidbuyer");

        var store = new ExchangeStore(Factory);
        var waiting = await store.AddWaitingAsync(Draft(seller), 10);
        var listing = (await store.PutOnSaleAsync(waiting.Listing!.Serial, seller, 2_000, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(buyer, "unpaidbuyer");

        Equip(server, player, buyerAccount, catalog, 5_000);

        var commit = new TestPersonFlush(false);
        var service = Service(server, catalog, store, commit);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = listing.Id, Item = Sword, Count = 1 }));

        Assert.AreEqual(1, commit.Calls, "the price was written first");
        Assert.AreEqual((short)1, (await store.FindAsync(listing.Id))!.Count, "the store was not asked");
        Assert.AreEqual(5_000, server.World.Get<CurrencyComponent>(player.Entity).Gold);
        Assert.AreEqual(ExchangeCodes.Mismatch, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange)));

        await store.RecallAsync(listing.Serial, seller, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
    }

    /// <summary>
    /// The store of the exchange whose database does not answer at all.
    /// </summary>
    public class StoreFails : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.ReturnType.GetGenericArguments().Single();
            var fail = typeof(Task).GetMethod(nameof(Task.FromException), 1, [typeof(Exception)])!.MakeGenericMethod(result);

            return fail.Invoke(null, [new TimeoutException("the database does not answer")]);
        }
    }

    /// <summary>
    /// The database does not answer: every request of the exchange still gets its answer, its own result or the error answer
    /// of the request, and no exception leaves a handler for the error budget of the session.
    /// </summary>
    [TestMethod]
    public async Task EveryRequestIsAnsweredWhenTheDatabaseFails()
    {
        var (account, person) = await CreatePersonAsync("nodb");

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "nodb");

        Equip(server, player, account, catalog, 10_000);

        var service = Service(server, catalog, System.Reflection.DispatchProxy.Create<IExchangeStore, StoreFails>());

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeInterestListRequest { Person = person }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeMyListRequest { Person = person }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeSearchRequest { Page = 1, Category = -1, SubCategory = -1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangePriceHistoryRequest { Person = person, Item = Sword }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeInterestItemRequest { Person = person, Item = Sword, Add = 1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeSellRegisterRequest { Serial = 1, Price = 1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemRecallRequest { Serial = 1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = 1, Item = Sword, Count = 1 }));

        var answers = player.Read().Where(e => e.Group == (byte)GroupOpcode.Exchange).ToList();

        CollectionAssert.AreEqual(
            new[]
            {
                (byte)ExchangeOpcode.InterestList | 0x80, (byte)ExchangeOpcode.MyList | 0x80, (byte)ExchangeOpcode.Search | 0x80,
                (byte)ExchangeOpcode.PriceHistory | 0x80, (byte)ExchangeOpcode.InterestItem, (byte)ExchangeOpcode.SellRegister,
                (byte)ExchangeOpcode.ItemRecall, (byte)ExchangeOpcode.ItemBuy
            },
            answers.Select(e => (int)e.Command).ToArray());
        Assert.AreEqual(ExchangeCodes.ItemError, BitConverter.ToInt32(answers[4].Content, 8), "the result of the item watched");
        Assert.AreEqual(ExchangeCodes.ItemError, Result(answers[5]));
        Assert.AreEqual(ExchangeCodes.ItemError, Result(answers[6]));
        Assert.AreEqual(ExchangeCodes.Mismatch, Result(answers[7]));
        Assert.AreEqual(10_000, server.World.Get<CurrencyComponent>(player.Entity).Gold);
    }

    private static void Handle(TestServer server, TestPlayer player, Func<ServiceHandleContext, ValueTask> handle) =>
        server.Run(async () => await handle(new ServiceHandleContext(player.Entity, CancellationToken.None)));

    private static int Result(ReceivedFrame frame) => BitConverter.ToInt32(frame.Content);

    #endregion

    /// <summary>
    /// The last item of a listing, bought by two buyers at the same moment: one statement decides, so one gets it and the
    /// other is refused; one sale, one pair of letters, and the listing is gone.
    /// </summary>
    [TestMethod]
    public async Task TwoBuyersOfTheLastItemNeverBothGetIt()
    {
        var store = new ExchangeStore(Factory);

        var (_, seller) = await CreatePersonAsync("lastseller");
        var (_, first) = await CreatePersonAsync("lastbuyer1");
        var (_, second) = await CreatePersonAsync("lastbuyer2");

        var waiting = await store.AddWaitingAsync(Draft(seller), 10);
        var listing = (await store.PutOnSaleAsync(waiting.Listing!.Serial, seller, 500, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;

        var buys = await Task.WhenAll(
            Task.Run(() => store.BuyAsync(listing.Id, first, Sword, 1, 500, DateTime.UtcNow, (l, c, serial) => Letters(l, c, serial, first))),
            Task.Run(() => store.BuyAsync(listing.Id, second, Sword, 1, 500, DateTime.UtcNow, (l, c, serial) => Letters(l, c, serial, second))));

        Assert.AreEqual(1, buys.Count(e => e.Outcome == ExchangeOutcome.Done));
        Assert.IsTrue(buys.Any(e => e.Outcome is ExchangeOutcome.Missing or ExchangeOutcome.NotEnough), "the second buyer is refused");

        await using var database = await Factory.CreateDbContextAsync();

        Assert.IsFalse(await database.ExchangeListings.AnyAsync(e => e.Id == listing.Id), "a listing sold out is gone");
        Assert.AreEqual(1, await database.ExchangeSales.CountAsync(e => e.Item == Sword && e.PriceOne == 500));
        Assert.AreEqual(1, await database.Posts.CountAsync(e => e.ReceiverId == seller), "one letter with the gold");
        Assert.AreEqual(1, await database.Posts.CountAsync(e => e.ReceiverId == first || e.ReceiverId == second), "one letter with the item");
    }

    /// <summary>
    /// The limit of the waiting listings of a seller is counted under the row of the seller: twelve at once with a limit of
    /// ten store ten.
    /// </summary>
    [TestMethod]
    public async Task TheLimitOfWaitingListingsHoldsForRequestsAtOnce()
    {
        var store = new ExchangeStore(Factory);

        var (_, seller) = await CreatePersonAsync("limitseller");

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => store.AddWaitingAsync(Draft(seller), 10))));

        Assert.AreEqual(10, results.Count(e => e.Outcome == ExchangeOutcome.Done));
        Assert.AreEqual(2, results.Count(e => e.Outcome == ExchangeOutcome.Full));
        Assert.HasCount(10, await store.ListMineAsync(seller));
    }

    /// <summary>
    /// The entry lists of a new player are empty; the list of the items it keeps an eye on takes ten and refuses the eleventh
    /// with the original's code.
    /// </summary>
    [TestMethod]
    public async Task TheEntryListsAreEmptyAtFirstAndTheInterestListHoldsTen()
    {
        var (account, person) = await CreatePersonAsync("watcher");

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "watcher");

        Equip(server, player, account, catalog, 0);

        var service = Service(server, catalog);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeInterestListRequest { Person = person }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeMyListRequest { Person = person }));

        var entry = player.Read();

        Assert.AreEqual((byte)ExchangeOpcode.InterestList, entry[0].Command);
        CollectionAssert.AreEqual(BitConverter.GetBytes(person).Concat(new byte[2]).ToArray(), entry[0].Content, "the person, no items");
        Assert.AreEqual((byte)ExchangeOpcode.MyList, entry[1].Command);
        CollectionAssert.AreEqual(new byte[2], entry[1].Content, "no listings");

        // The test has one item; the list counts rows, so the other nine are written as the store would.
        var store = new ExchangeStore(Factory);

        for (var item = 1; item < ExchangeRules.InterestLimit; item++)
        {
            Assert.AreEqual(ExchangeInterestOutcome.Added, await store.AddInterestAsync(person, item, ExchangeRules.InterestLimit));
        }

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeInterestItemRequest { Person = person, Item = Sword, Add = 1 }));

        Assert.AreEqual(0, BitConverter.ToInt32(player.Read().Single().Content, 8), "the tenth is taken");
        Assert.AreEqual(ExchangeInterestOutcome.Full, await store.AddInterestAsync(person, 99, ExchangeRules.InterestLimit));
        Assert.HasCount(ExchangeRules.InterestLimit, await store.ListInterestsAsync(person));
    }

    /// <summary>
    /// An item given to the exchange leaves the bag and waits; put on sale it costs the fee of its kind and gets an end; taken
    /// back it comes home by letter with what was done to it, and the listing leaves the list.
    /// </summary>
    [TestMethod]
    public async Task AnItemGoesToTheExchangeOnSaleAndComesBackByLetter()
    {
        var (account, person) = await CreatePersonAsync("lister");

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "lister");

        Equip(server, player, account, catalog, 10_000);

        var bag = server.World.Get<InventoryComponent>(player.Entity).Value!;

        bag.Place(StorageGroup.Common, 3, new ItemInstance { Serial = 77, Item = Sword, Count = 1, Upgrade = 7 });

        var service = Service(server, catalog);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeWaitRegisterRequest
        {
            Item = Sword, Count = 1, Storage = (byte)StorageGroup.Common, Slot = 3
        }));

        Assert.IsNull(bag.At(StorageGroup.Common, 3), "the sword left the bag");

        var given = player.Read().Where(e => e.Group == (byte)GroupOpcode.Exchange).ToList();

        Assert.AreEqual(0, Result(given.Single(e => e.Command == (byte)ExchangeOpcode.WaitRegister)));

        var mine = await new ExchangeStore(Factory).ListMineAsync(person);
        var serial = mine.Single().Serial;

        Assert.AreEqual(ExchangeListingState.Waiting, mine.Single().State);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeSellRegisterRequest { Serial = serial, Price = 1_000 }));

        var sold = player.Read().Where(e => e.Group == (byte)GroupOpcode.Exchange).ToList();

        Assert.AreEqual(0, Result(sold.Single(e => e.Command == (byte)ExchangeOpcode.SellRegister)));
        Assert.AreEqual(10_000 - Fee, server.World.Get<CurrencyComponent>(player.Entity).Gold, "the fee of the kind is paid");

        var onSale = (await new ExchangeStore(Factory).ListMineAsync(person)).Single();

        Assert.AreEqual(ExchangeListingState.OnSale, onSale.State);
        Assert.AreEqual(ExchangeRules.SaleRate, onSale.SaleRate);
        Assert.IsTrue(onSale.ExpiresAt > DateTime.UtcNow.AddHours(23), "a sale runs a day");

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemRecallRequest { Serial = serial }));

        var back = player.Read();
        var recall = back.Single(e => e.Group == (byte)GroupOpcode.Exchange);

        Assert.AreEqual(0, Result(recall));
        Assert.AreEqual(serial, BitConverter.ToInt64(recall.Content, 4));
        Assert.IsTrue(back.Any(e => e.Group == (byte)GroupOpcode.Post && e.Command == (byte)PostOpcode.Recv), "the letter is announced");

        var letter = (await new PostStore(Factory).ListReceivedAsync(person, saved: false)).Single();

        Assert.AreEqual(GameLetters.ExchangeTakenBack, letter.SubType);
        Assert.AreEqual(7, letter.Items.Single().Upgrade, "the item comes back as it went");
        Assert.IsEmpty(await new ExchangeStore(Factory).ListMineAsync(person));
    }

    /// <summary>
    /// A buyer on one server buys the listing of a seller on another: the buyer pays and gets the item by letter, the seller
    /// is told on its own server of the listing sold out and of the letter with the gold less the commission. The listing is
    /// gone for the next buyer, whose gold comes back.
    /// </summary>
    [TestMethod]
    public async Task ABuyerOnOneServerPaysAndTheSellerOnAnotherIsTold()
    {
        var (sellerAccount, seller) = await CreatePersonAsync("farseller");
        var (buyerAccount, buyer) = await CreatePersonAsync("farbuyer");

        var store = new ExchangeStore(Factory);
        var waiting = await store.AddWaitingAsync(Draft(seller, upgrade: 5), 10);
        var listing = (await store.PutOnSaleAsync(waiting.Listing!.Serial, seller, 2_000, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;

        var catalog = Catalog();
        var community = new MemoryCommunity();

        using var near = new TestServer(community);
        using var far = new TestServer(community);
        using var sellerPlayer = near.Join(seller, "farseller");
        using var buyerPlayer = far.Join(buyer, "farbuyer");

        Equip(near, sellerPlayer, sellerAccount, catalog, 0);
        Equip(far, buyerPlayer, buyerAccount, catalog, 5_000);

        var service = Service(far, catalog);

        Handle(far, buyerPlayer, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = listing.Id, Item = Sword, Count = 1 }));

        var bought = buyerPlayer.Read();

        Assert.AreEqual(0, Result(bought.Single(e => e.Group == (byte)GroupOpcode.Exchange)));
        Assert.IsTrue(bought.Any(e => e.Group == (byte)GroupOpcode.Post && e.Command == (byte)PostOpcode.Recv));
        Assert.AreEqual(3_000, far.World.Get<CurrencyComponent>(buyerPlayer.Entity).Gold);

        var told = sellerPlayer.Read();
        var mine = told.Single(e => e.Group == (byte)GroupOpcode.Exchange);

        Assert.AreEqual((byte)ExchangeOpcode.MyList, mine.Command);
        Assert.AreEqual(1, BitConverter.ToInt16(mine.Content), "one listing changed");
        Assert.IsTrue(told.Any(e => e.Group == (byte)GroupOpcode.Post && e.Command == (byte)PostOpcode.Recv), "the seller is told of the gold");

        var gold = (await new PostStore(Factory).ListReceivedAsync(seller, saved: false)).Single();

        Assert.AreEqual(ExchangeRules.SellerGets(2_000, 9), gold.Money);
        Assert.AreEqual(1_820, gold.Money, "the exchange keeps nine in a hundred");
        Assert.AreEqual((byte)6, gold.SubType, "the row of a sale");
        Assert.AreEqual(Sword.ToString(System.Globalization.CultureInfo.InvariantCulture), gold.Title, "the client names the item by the title");
        Assert.AreEqual("1", gold.Body, "and the count by the text");
        Assert.AreEqual(5, (await new PostStore(Factory).ListReceivedAsync(buyer, saved: false)).Single().Items.Single().Upgrade);

        // Sold out: the next buyer finds nothing, and keeps its gold.
        Handle(far, buyerPlayer, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = listing.Id, Item = Sword, Count = 1 }));

        Assert.AreEqual(ExchangeCodes.Gone, Result(buyerPlayer.Read().Single()));
        Assert.AreEqual(3_000, far.World.Get<CurrencyComponent>(buyerPlayer.Entity).Gold);
    }

    /// <summary>
    /// A player searches at most once a second: a search sooner is dropped without an answer, the next one after the second
    /// is answered.
    /// </summary>
    [TestMethod]
    public async Task ASearchWithinASecondOfTheLastIsDropped()
    {
        var (account, person) = await CreatePersonAsync("searcher");

        var catalog = Catalog();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "searcher");

        Equip(server, player, account, catalog, 0);

        var service = Service(server, catalog, time: clock);
        var search = new ExchangeSearchRequest { Page = 1, Item = Sword, Category = -1, SubCategory = -1 };

        Handle(server, player, c => service.OnHandleAsync(c, search));
        Assert.HasCount(1, player.Read(), "the first search is answered");

        clock.Advance(TimeSpan.FromMilliseconds(900));
        Handle(server, player, c => service.OnHandleAsync(c, search));
        Assert.IsEmpty(player.Read(), "a search within the second is dropped");

        clock.Advance(TimeSpan.FromMilliseconds(100));
        Handle(server, player, c => service.OnHandleAsync(c, search));
        Assert.AreEqual((byte)ExchangeOpcode.Search, player.Read().Single().Command, "a second after the last, it is answered");
    }

    /// <summary>
    /// A game master may not give an item to the exchange, put one on sale or buy: each is refused with the client's text for
    /// it before anything of the request is looked at.
    /// </summary>
    [TestMethod]
    public async Task AGameMasterMayNotSellOrBuy()
    {
        var (account, person) = await CreatePersonAsync("master");

        var catalog = Catalog();

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "master");

        Equip(server, player, account, catalog, 10_000);
        server.World.Set(player.Entity, new AccessComponent(AccessLevel.GameMaster));

        var service = Service(server, catalog);

        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeWaitRegisterRequest { Item = Sword, Count = 1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeSellRegisterRequest { Serial = 1, Price = 1 }));
        Handle(server, player, c => service.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = 1, Item = Sword, Count = 1 }));

        var answers = player.Read();

        CollectionAssert.AreEqual(
            new[] { (byte)ExchangeOpcode.WaitRegister | 0x80, (byte)ExchangeOpcode.SellRegister | 0x80, (byte)ExchangeOpcode.ItemBuy | 0x80 },
            answers.Select(e => (int)e.Command).ToArray());
        Assert.IsTrue(answers.All(e => BitConverter.ToUInt16(e.Content) == 52415), "the text: a game master cannot trade");
        Assert.AreEqual(10_000, server.World.Get<CurrencyComponent>(player.Entity).Gold);
    }

    /// <summary>
    /// What the exchange owes a person goes to its box whatever the box holds: a box of forty letters still gets the letter
    /// that returns a listing, a letter of the game with the row of the client's table, and it is the first one listed.
    /// </summary>
    [TestMethod]
    public async Task ALetterOfTheExchangeReachesAFullBox()
    {
        var store = new ExchangeStore(Factory);

        var (_, seller) = await CreatePersonAsync("fullbox");

        await using (var database = await Factory.CreateDbContextAsync())
        {
            var now = DateTime.UtcNow;

            database.Posts.AddRange(Enumerable.Range(0, PostLimits.MaxLetters).Select(_ => new PostPersistent
            {
                Kind = PostKind.Person, SenderName = "friend", ReceiverId = seller, ReceiverName = "fullbox",
                Title = "Hello", Body = "Hello", Items = [], CreatedAt = now, UpdatedAt = now, ExpiresAt = now + PostLimits.Lifetime
            }));

            await database.SaveChangesAsync();
        }

        var waiting = await store.AddWaitingAsync(Draft(seller), 10);
        var recall = await store.RecallAsync(waiting.Listing!.Serial, seller, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));

        Assert.AreEqual(ExchangeOutcome.Done, recall.Outcome);

        var listed = await new PostStore(Factory).ListReceivedAsync(seller, saved: false);

        Assert.HasCount(PostLimits.MaxLetters, listed);
        Assert.AreEqual(recall.Letter!.Id, listed[0].Id, "the letter of the exchange is in the box");
        Assert.AreEqual((byte)1, listed[0].MainType, "a letter of the game");
        Assert.AreEqual((byte)7, listed[0].SubType, "the row of a listing taken back");
        Assert.AreEqual(1, listed[0].Items.Single().Count);
    }

    /// <summary>
    /// A sale that has ended is not found by a search and not bought; taken back, it comes with the letter of an ended sale.
    /// </summary>
    [TestMethod]
    public async Task AnEndedSaleIsNotFoundNorBoughtAndComesBackAsEnded()
    {
        var store = new ExchangeStore(Factory);

        var (_, seller) = await CreatePersonAsync("endseller");
        var (_, buyer) = await CreatePersonAsync("endbuyer");

        var waiting = await store.AddWaitingAsync(Draft(seller), 10);
        var listing = (await store.PutOnSaleAsync(waiting.Listing!.Serial, seller, 700, 9, DateTime.UtcNow.AddSeconds(-1), 10)).Listing!;

        var search = ExchangeRules.Filter(Sword, -1, -1, -1, -1, -1, -1, -1, -1, -1);
        var (total, _) = await store.SearchAsync(search, 1, ExchangeRules.PageSize, DateTime.UtcNow);

        Assert.AreEqual(0, total);

        var buy = await store.BuyAsync(listing.Id, buyer, Sword, 1, 700, DateTime.UtcNow, (l, c, serial) => Letters(l, c, serial, buyer));

        Assert.AreEqual(ExchangeOutcome.Expired, buy.Outcome);

        var recall = await store.RecallAsync(listing.Serial, seller, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));

        Assert.AreEqual(ExchangeOutcome.Done, recall.Outcome);
        Assert.AreEqual(GameLetters.ExchangeEnded, recall.Letter!.SubType);
        Assert.AreEqual(1, recall.Letter.Items.Single().Count);
    }

    private static ExchangeStore StoreWith(LostCommit lost)
    {
        return new ExchangeStore(lost.FactoryOver(Connection));
    }

    /// <summary>
    /// An item given to the exchange whose answer is lost after the database took it is listed and not given back; one the
    /// database never took is given back, and no listing is left.
    /// </summary>
    [TestMethod]
    public async Task AnItemGivenWhoseAnswerIsLostIsListedOrGivenBack()
    {
        var (account, person) = await CreatePersonAsync("lostgiver");

        var catalog = Catalog();
        var store = new ExchangeStore(Factory);

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "lostgiver");

        Equip(server, player, account, catalog, 0);

        var bag = server.World.Get<InventoryComponent>(player.Entity).Value!;
        var give = new ExchangeWaitRegisterRequest { Item = Sword, Count = 1, Storage = (byte)StorageGroup.Common, Slot = 3 };

        bag.Place(StorageGroup.Common, 3, new ItemInstance { Serial = 77, Item = Sword, Count = 1 });

        var landed = Service(server, catalog, StoreWith(new LostCommit(landed: true)));

        Handle(server, player, c => landed.OnHandleAsync(c, give));

        Assert.AreEqual(0, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange && e.Command == (byte)ExchangeOpcode.WaitRegister)));
        Assert.AreEqual(0, bag.Items.Count(e => e.Item == Sword), "the item stays given");
        Assert.HasCount(1, await store.ListMineAsync(person));

        bag.Place(StorageGroup.Common, 3, new ItemInstance { Serial = 78, Item = Sword, Count = 1 });

        var lost = Service(server, catalog, StoreWith(new LostCommit(landed: false)));

        Handle(server, player, c => lost.OnHandleAsync(c, give));

        Assert.AreEqual(ExchangeCodes.ItemError, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange && e.Command == (byte)ExchangeOpcode.WaitRegister)));
        Assert.AreEqual(1, bag.Items.Count(e => e.Item == Sword), "the item is given back");
        Assert.HasCount(1, await store.ListMineAsync(person), "no second listing");

        await store.RecallAsync((await store.ListMineAsync(person)).Single().Serial, person, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
    }

    /// <summary>
    /// A sale whose answer is lost after the database took it is on sale and its fee is not given back; one the database never
    /// took is not on sale and its fee is given back.
    /// </summary>
    [TestMethod]
    public async Task AFeeWhoseSaleIsLostIsKeptOrGivenBack()
    {
        var (account, person) = await CreatePersonAsync("lostlister");

        var catalog = Catalog();
        var store = new ExchangeStore(Factory);
        var first = (await store.AddWaitingAsync(Draft(person), 10)).Listing!;
        var second = (await store.AddWaitingAsync(Draft(person), 10)).Listing!;

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "lostlister");

        Equip(server, player, account, catalog, 10_000);

        var landed = Service(server, catalog, StoreWith(new LostCommit(landed: true)));

        Handle(server, player, c => landed.OnHandleAsync(c, new ExchangeSellRegisterRequest { Serial = first.Serial, Price = 1_000 }));

        Assert.AreEqual(0, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange && e.Command == (byte)ExchangeOpcode.SellRegister)));
        Assert.AreEqual(10_000 - Fee, server.World.Get<CurrencyComponent>(player.Entity).Gold, "the fee stays paid");
        Assert.AreEqual(ExchangeListingState.OnSale, (await store.FindAsync(first.Id))!.State);

        var lost = Service(server, catalog, StoreWith(new LostCommit(landed: false)));

        Handle(server, player, c => lost.OnHandleAsync(c, new ExchangeSellRegisterRequest { Serial = second.Serial, Price = 1_000 }));

        Assert.AreEqual(ExchangeCodes.ItemError, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange && e.Command == (byte)ExchangeOpcode.SellRegister)));
        Assert.AreEqual(10_000 - Fee, server.World.Get<CurrencyComponent>(player.Entity).Gold, "the fee is given back");
        Assert.AreEqual(ExchangeListingState.Waiting, (await store.FindAsync(second.Id))!.State);

        await store.RecallAsync(first.Serial, person, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
        await store.RecallAsync(second.Serial, person, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
    }

    /// <summary>
    /// A purchase whose answer is lost after the database took it is made, once, and its price is not given back; one the
    /// database never took is not made and its price is given back.
    /// </summary>
    [TestMethod]
    public async Task APriceWhosePurchaseIsLostIsKeptOrGivenBack()
    {
        var (_, seller) = await CreatePersonAsync("lostvendor");
        var (buyerAccount, buyer) = await CreatePersonAsync("lostpayer");

        var catalog = Catalog();
        var store = new ExchangeStore(Factory);
        var posts = new PostStore(Factory);

        var bought = (await store.PutOnSaleAsync((await store.AddWaitingAsync(Draft(seller), 10)).Listing!.Serial, seller, 2_000, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;
        var missed = (await store.PutOnSaleAsync((await store.AddWaitingAsync(Draft(seller), 10)).Listing!.Serial, seller, 2_000, 9, DateTime.UtcNow.AddHours(1), 10)).Listing!;

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(buyer, "lostpayer");

        Equip(server, player, buyerAccount, catalog, 5_000);

        var landed = Service(server, catalog, StoreWith(new LostCommit(landed: true)));

        Handle(server, player, c => landed.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = bought.Id, Item = Sword, Count = 1 }));

        Assert.AreEqual(0, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange)));
        Assert.AreEqual(3_000, server.World.Get<CurrencyComponent>(player.Entity).Gold, "the price stays paid");
        Assert.IsNull(await store.FindAsync(bought.Id), "the listing is sold out");
        Assert.HasCount(1, await posts.ListReceivedAsync(buyer, saved: false), "one letter with the item");
        Assert.AreEqual(1_820, (await posts.ListReceivedAsync(seller, saved: false)).Single().Money, "one letter with the gold");

        var lost = Service(server, catalog, StoreWith(new LostCommit(landed: false)));

        Handle(server, player, c => lost.OnHandleAsync(c, new ExchangeItemBuyRequest { Exchange = missed.Id, Item = Sword, Count = 1 }));

        Assert.AreEqual(ExchangeCodes.Mismatch, Result(player.Read().Single(e => e.Group == (byte)GroupOpcode.Exchange)));
        Assert.AreEqual(3_000, server.World.Get<CurrencyComponent>(player.Entity).Gold, "the price is given back");
        Assert.AreEqual((short)1, (await store.FindAsync(missed.Id))!.Count, "the listing is whole");
        Assert.HasCount(1, await posts.ListReceivedAsync(buyer, saved: false), "no second letter");

        await store.RecallAsync(missed.Serial, seller, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
    }

    /// <summary>
    /// The lookup of a lost commit that fails is made again, and finds what landed; when none of the lookups gets an answer,
    /// the failure of the commit goes on, not the failure of the lookup.
    /// </summary>
    [TestMethod]
    public async Task ALookupOfALostCommitThatFailsIsMadeAgain()
    {
        var (_, person) = await CreatePersonAsync("lostlooker");

        var once = new LostCommit(landed: true) { LookupFailures = 1 };
        var found = await StoreWith(once).AddWaitingAsync(Draft(person), 10);

        Assert.AreEqual(ExchangeOutcome.Done, found.Outcome, "the listing that landed is found by the second lookup");
        Assert.AreEqual(0, once.LookupFailures, "the first lookup did fail");

        var always = new LostCommit(landed: true) { LookupFailures = 10 };

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => StoreWith(always).AddWaitingAsync(Draft(person), 10));

        var store = new ExchangeStore(Factory);

        foreach (var listing in await store.ListMineAsync(person))
        {
            await store.RecallAsync(listing.Serial, person, e => ExchangeListings.ReturnLetter(e, DateTime.UtcNow));
        }
    }
}
