using System.Collections.ObjectModel;
using System.Text;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Commands;
using OpenWorker.Commands.Abstractions;
using OpenWorker.DistrictServer.Services;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.CashShop;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Shop.Enums;
using OpenWorker.Hotspot.Modules.Shop.Requests;
using OpenWorker.Hotspot.Modules.Shop.Types;
using OpenWorker.Hotspot.Modules.System.Responses;
using OpenWorker.MazeServer.Services;
using OpenWorker.Persistence;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The cash shop: where a price comes from, the periods limited products are counted in, the draw of a gacha, and the
/// purchase that takes the balance, counts the limits and writes the letters in one transaction (against a real Postgres,
/// OPENWORKER_TEST_POSTGRES).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CashShopTest
{
    private const string Variable = "OPENWORKER_TEST_POSTGRES";

    private const int Ticket = 837_000_044;
    private const int Pack = 837_000_045;
    private const int CashKind = 1;

    private static ItemCatalog Items()
    {
        return new ItemCatalog(
            new ReadOnlyCollection<ItemRow>(
            [
                TestRows.Build<ItemRow>(("Id", Ticket), ("Classify", CashKind), ("Stack", (short)99)),
                TestRows.Build<ItemRow>(("Id", Pack), ("Classify", CashKind), ("Stack", (short)99))
            ]),
            new ReadOnlyCollection<ItemClassifyRow>([TestRows.Build<ItemClassifyRow>(("Id", CashKind), ("Group", (byte)18), ("StorageKind", (byte)13))]),
            new([]),
            new([]));
    }

    private static CashBillingRow ServerPrices(ushort id, params (int Item, int Count, int Price)[] choices)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(id);
        writer.Write((short)0);

        foreach (var column in new Func<(int Item, int Count, int Price), int>[] { e => e.Item, e => e.Count, e => e.Price, e => e.Price })
        {
            for (var index = 0; index < CashBillingRow.Choices; index++)
            {
                writer.Write(index < choices.Length ? column(choices[index]) : 0);
            }
        }

        for (var index = 1; index < CashBillingRow.Choices; index++)
        {
            writer.Write((short)0);
        }

        writer.Flush();
        stream.Position = 0;

        return new CashBillingRow(new BinaryReader(stream));
    }

    /// <summary>
    /// The client's table says what a product gives, the server's what it costs: a choice is sold while the two tables agree on
    /// its item and count and the price is not 0, and the choices end at the first that is not, as the client counts them.
    /// </summary>
    [TestMethod]
    public void AChoiceIsSoldWhileBothTablesAgreeOnItAndItHasAPrice()
    {
        var catalog = new CashShopCatalog(
            new ReadOnlyCollection<CashShopRow>([TestRows.Build<CashShopRow>(("Id", 9), ("Item", Ticket), ("SellActive", (byte)1), ("Billing", (short)9))]),
            new ReadOnlyCollection<CashBillingInfoRow>([TestRows.Build<CashBillingInfoRow>(
                ("Id", (short)9), ("Item1", Ticket), ("Count1", 1), ("Item2", Pack), ("Count2", 5), ("Item3", Ticket), ("Count3", 10))]),
            new ReadOnlyCollection<CashBillingRow>([ServerPrices(9, (Ticket, 1, 300), (Pack, 6, 1000), (Ticket, 10, 2500))]),
            Items());

        Assert.IsTrue(catalog.TryGet(9, out var product));
        Assert.HasCount(1, product.Choices, "the second choice gives another count in each table, so it and all after it are not sold");
        Assert.AreEqual(300, product.Choices[0].Price);
        Assert.AreEqual(300, catalog.Listing[0].CashInfoList[0].Price);
    }

    private static CashItemEntry Entry(int index, byte select = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(index);
        writer.Write(select);
        writer.Flush();
        stream.Position = 0;

        return new CashItemEntry(new BinaryReader(stream));
    }

    private const int Hair = 839_110_001;
    private const int HairKind = 190_101;
    private const int Look = 1101;

    /// <summary>
    /// A shop of one product, a hair style that costs 300 and may be given as a present.
    /// </summary>
    private static CashShopOrders AppearanceShop()
    {
        var items = new ItemCatalog(
            new ReadOnlyCollection<ItemRow>([TestRows.Build<ItemRow>(("Id", Hair), ("Classify", HairKind), ("Model", Look), ("Stack", (short)1))]),
            new ReadOnlyCollection<ItemClassifyRow>([TestRows.Build<ItemClassifyRow>(("Id", HairKind), ("Group", (byte)19), ("StorageKind", (byte)12))]),
            new([]),
            new([]));

        return new CashShopOrders(
            new CashShopCatalog(
                new ReadOnlyCollection<CashShopRow>([TestRows.Build<CashShopRow>(("Id", Look), ("Item", Hair), ("SellActive", (byte)1), ("Gift", (byte)1), ("Billing", (short)Look))]),
                new ReadOnlyCollection<CashBillingInfoRow>([TestRows.Build<CashBillingInfoRow>(("Id", (short)Look), ("Item1", Hair), ("Count1", 1))]),
                new ReadOnlyCollection<CashBillingRow>([ServerPrices(Look, (Hair, 1, 300))]),
                items),
            items);
    }

    /// <summary>
    /// A product of an appearance is sold as the item of its letter, once to an order and never to one who owns the appearance
    /// already; a server that cannot give appearances sells none.
    /// </summary>
    [TestMethod]
    public void AnAppearanceProductIsSoldOnceToAnOrderAndNotToOneWhoOwnsIt()
    {
        var orders = AppearanceShop();
        var buyer = new CashBuyer(3, 1, "buyer", (byte)Hero.Haru);
        var now = DateTimeOffset.UtcNow;
        CashItemEntry[] one = [Entry(Look)];

        var (order, code) = orders.Check(one, buyer, false, now, _ => AppearanceGrant.Granted);

        Assert.AreEqual(0, code);
        Assert.AreEqual(300, order!.Price);
        Assert.AreEqual(Hair, order.Items.Single().Item, "the letter carries the item and taking it gives the appearance");

        Assert.AreEqual(CashShopCodes.AppearanceOwned, orders.Check(one, buyer, false, now, _ => AppearanceGrant.AlreadyOwned).Code);
        Assert.AreEqual(CashShopCodes.AppearanceOwned, orders.Check([Entry(Look), Entry(Look)], buyer, false, now, _ => AppearanceGrant.Granted).Code,
            "a second copy could never be taken");
        Assert.AreEqual(CashShopCodes.WrongProduct, orders.Check(one, buyer, false, now, _ => AppearanceGrant.Unknown).Code, "no such appearance");
        Assert.AreEqual(CashShopCodes.WrongProduct, orders.Check(one, buyer, false, now).Code, "a server that gives no appearances sells none");
        Assert.AreEqual(0, orders.Check(one, buyer, true, now, _ => AppearanceGrant.Granted).Code, "as a present");
    }

    /// <summary>
    /// The handlers of the shop sell an appearance to a buyer who does not own it and charge it, refuse one who owns it with
    /// the text for it and charge nothing, send it as a present whatever the receiver owns, and sell none without the manager
    /// of appearances.
    /// </summary>
    [TestMethod]
    public async Task TheShopSellsAnAppearanceToOneWhoDoesNotOwnItAndSendsItToAnyReceiver()
    {
        using var world = World.Create();

        var orders = AppearanceShop();
        var contents = new ServerContent { [ServerContentIndex.CashShop] = true };
        var window = EmptyWindow(world, contents);
        var connection = new RecordingConnection();
        var buyer = Player(world, connection, 3);
        var friend = Player(world, new RecordingConnection(), 4);
        var bought = new List<CashPurchaseDraft>();

        world.Add(buyer, new PersonInfoComponent { Name = "buyer", Hero = Hero.Haru }, new OwnedAppearanceComponent { Person = 7, Book = new AppearanceBook() });
        world.Add(friend, new PersonInfoComponent { Name = "friend", Hero = Hero.Haru },
            new OwnedAppearanceComponent { Person = 8, Book = new AppearanceBook { Owned = [new OwnedAppearance { Id = Look }] } });

        var receiver = new CashReceiver(world.Get<ActorComponent>(friend).Identifier, 4, "friend", (byte)Hero.Haru);
        var store = new Balances(1000, draft =>
        {
            bought.Add(draft);

            return new CashPurchaseResult(CashPurchaseOutcome.Done, 1000 - draft.Price);
        }, receiver);

        var appearances = new AppearanceManager(world, new PersonStateStore(null!), new ReadOnlyCollection<AppearanceRow>([TestRows.Build<AppearanceRow>(("Id", Look))]),
            TimeProvider.System, null!);

        var service = new CashShopService(world, orders, window, store, null!, null!, NullLogger<CashShopService>.Instance, appearances: appearances);
        var context = new ServiceHandleContext(buyer, CancellationToken.None);

        MessageOpcode Answer(ShopOpcode command) => MessageOpcode.From(GroupOpcode.Shop, command);

        // Not owned: charged, and the letter carries the item.
        await service.OnHandleAsync(context, Buy(Look));

        var sent = Drain(world, buyer, connection);

        CollectionAssert.AreEqual(new[] { Balance, Answer(ShopOpcode.CashBuy) }, sent.Select(e => e.Opcode).ToArray());
        Assert.AreEqual(700, BitConverter.ToInt32(sent[0].Body));
        Assert.AreEqual(300, bought.Single().Price);
        Assert.AreEqual(Hair, bought.Single().Letters.Single().Items.Single().Item);

        // Owned: refused with the text for it, and nothing is charged.
        world.Get<OwnedAppearanceComponent>(buyer).Book!.Owned.Add(new OwnedAppearance { Id = Look });

        await service.OnHandleAsync(context, Buy(Look));

        var refused = Drain(world, buyer, connection).Single();

        Assert.AreEqual(new ErrorMessageResponse(Answer(ShopOpcode.CashBuy), 0).Opcode, refused.Opcode);
        Assert.AreEqual((ushort)CashShopCodes.AppearanceOwned, BitConverter.ToUInt16(refused.Body));
        Assert.HasCount(1, bought, "the refused order is not paid");

        // A present is sent whatever the receiver owns; the sender owns it too, and is charged.
        await service.OnHandleAsync(context, Gift("friend", Look));

        var given = Drain(world, buyer, connection);

        CollectionAssert.AreEqual(new[] { Balance, Answer(ShopOpcode.CashGift) }, given.Select(e => e.Opcode).ToArray());
        Assert.HasCount(2, bought);
        Assert.AreEqual(receiver.Person, bought[1].Letters.Single().ReceiverId);
        Assert.AreEqual(Hair, bought[1].Letters.Single().Items.Single().Item);

        // A server without the manager sells none.
        var without = new CashShopService(world, orders, window, store, null!, null!, NullLogger<CashShopService>.Instance);

        await without.OnHandleAsync(context, Buy(Look));

        var none = Drain(world, buyer, connection).Single();

        Assert.AreEqual((ushort)CashShopCodes.WrongProduct, BitConverter.ToUInt16(none.Body));
        Assert.HasCount(2, bought);
    }

    private static BinaryReader Body(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);

        write(writer);
        writer.Flush();
        stream.Position = 0;

        return new BinaryReader(stream);
    }

    private static void Entries(BinaryWriter writer, int[] products)
    {
        writer.Write(products.Length);

        foreach (var product in products)
        {
            writer.Write(product);
            writer.Write((byte)0);
        }
    }

    private static ShopCashBuyRequest Buy(params int[] products) => new(Body(writer => Entries(writer, products)));

    private static ShopCashGiftRequest Gift(string name, params int[] products) => new(Body(writer =>
    {
        writer.Write((short)(2 * name.Length + 1));
        writer.Write(Encoding.Unicode.GetBytes(name));
        writer.Write((byte)0);
        Entries(writer, products);
    }));

    /// <summary>
    /// A day of the counts starts at 09:00, a week on Tuesday at 09:00, a month on its first day at 09:00; a count for good has
    /// one period.
    /// </summary>
    [TestMethod]
    public void LimitedProductsAreCountedInPeriodsThatStartAtNine()
    {
        var offset = TimeSpan.FromHours(9);
        var mondayMorning = new DateTimeOffset(2026, 11, 2, 8, 0, 0, offset);

        Assert.AreEqual(new DateTimeOffset(2026, 11, 1, 9, 0, 0, offset).UtcDateTime, CashLimits.PeriodOf(CashLimitKind.AccountDay, mondayMorning));
        Assert.AreEqual(new DateTimeOffset(2026, 10, 27, 9, 0, 0, offset).UtcDateTime, CashLimits.PeriodOf(CashLimitKind.CharacterWeek, mondayMorning));
        Assert.AreEqual(new DateTimeOffset(2026, 11, 3, 9, 0, 0, offset).UtcDateTime,
            CashLimits.PeriodOf(CashLimitKind.CharacterWeek, new DateTimeOffset(2026, 11, 3, 9, 0, 0, offset)));
        Assert.AreEqual(new DateTimeOffset(2026, 10, 1, 9, 0, 0, offset).UtcDateTime,
            CashLimits.PeriodOf(CashLimitKind.AccountMonth, new DateTimeOffset(2026, 11, 1, 8, 59, 0, offset)));
        Assert.AreEqual(CashLimits.Always, CashLimits.PeriodOf(CashLimitKind.Character, mondayMorning));
    }

    /// <summary>
    /// A roll falls on the first chance it does not pass, the chances taken in order, for the group and then for the item.
    /// </summary>
    [TestMethod]
    public void AGachaGivesTheItemTheRollFallsOn()
    {
        static T Read<T>(Action<BinaryWriter> write) where T : struct
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            write(writer);
            writer.Flush();
            stream.Position = 0;

            return (T)Activator.CreateInstance(typeof(T), new BinaryReader(stream))!;
        }

        var chances = Read<GachaGroupRow>(writer =>
        {
            writer.Write((ushort)1);
            writer.Write((short)0);
            writer.Write((ushort)7);
            writer.Write((byte)1);

            for (var index = 0; index < GachaGroupRow.Groups; index++)
            {
                writer.Write((ushort)(index < 2 ? 5000 : 0));
            }
        });

        var gacha = Read<GachaRow>(writer =>
        {
            writer.Write((ushort)11);
            writer.Write(Ticket);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write(new byte[8]);
            writer.Write((ushort)7);

            for (var index = 0; index < GachaGroupRow.Groups; index++)
            {
                writer.Write((ushort)(index switch { 0 => 100, 1 => 200, _ => 0 }));
            }
        });

        GachaDrawRow Draw(ushort id, int item, byte type) => Read<GachaDrawRow>(writer =>
        {
            writer.Write(id);

            for (var index = 0; index < GachaDrawRow.Items; index++)
            {
                writer.Write(index < 2 ? item + index : 0);
            }

            for (var index = 0; index < GachaDrawRow.Items; index++)
            {
                writer.Write((ushort)(index < 2 ? 5000 : 0));
            }

            for (var index = 0; index < GachaDrawRow.Items; index++)
            {
                writer.Write(type);
            }
        });

        var rolls = new Queue<int>([5001, 5000, 1, 10_000]);

        var draws = new CashShopGacha(
            new ReadOnlyCollection<GachaGroupRow>([chances]),
            new ReadOnlyCollection<GachaRow>([gacha]),
            new ReadOnlyCollection<GachaDrawRow>([Draw(100, Ticket, 1), Draw(200, Ticket, 2)]),
            Items(),
            (_, _) => rolls.Dequeue());

        var results = draws.Draw(gacha, 2);

        Assert.IsNotNull(results);
        Assert.AreEqual(new GachaResultValue { Item = Ticket, Type = 2 }, results[0], "5001 passes the first group; 5000 is the first item");
        Assert.AreEqual(new GachaResultValue { Item = Pack, Type = 1 }, results[1], "1 is the first group; 10000 the second item");
    }

    /// <summary>
    /// A purchase takes the price, adds to the count of a limited product and writes the letter at once; one that the balance
    /// or the limit refuses changes none of them.
    /// </summary>
    [TestMethod]
    public async Task APurchaseTakesTheBalanceCountsAndWritesTheLetterOrNothing()
    {
        var connection = Environment.GetEnvironmentVariable(Variable);

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive($"{Variable} is not set.");
        }

        await using var services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(connection + ";Database=openworker_test_" + Guid.NewGuid().ToString("N"))
                .UsePersistenceDefaults())
            .BuildServiceProvider();

        var factory = services.GetRequiredService<IDbContextFactory<PersistenceContext>>();

        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.MigrateAsync();
        }

        try
        {
            int person, account;

            await using (var database = await factory.CreateDbContextAsync())
            {
                var row = new PersonPersistent
                {
                    Name = "buyer",
                    Hero = Hero.Haru,
                    Level = 1,
                    DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
                    EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
                    Location = 10003, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
                    Account = new AccountPersistent { Username = "buyer", PasswordHash = [], SaltHash = [] },
                    Gate = new GatePersistent { Name = "buyer" }
                };

                database.Add(row);
                await database.SaveChangesAsync();

                (person, account) = (row.Id, row.Account.Id);
            }

            var store = new CashShopStore(factory);
            var buyer = new CashBuyer(person, account, "buyer", (byte)Hero.Haru);
            var order = new CashOrder(300, [new CashLimitDraft(9, false, CashLimits.Always, 1, 1)],
                [new PostItemPersistent { Item = Ticket, Count = 1, Endurance = 100 }]);

            Assert.AreEqual(1000, await store.GiveAsync(account, 1000, InventoryService.CashLimit));

            var bought = await store.BuyAsync(new CashPurchaseDraft(account, person, order.Price, order.Limits,
                CashShopOrders.Letters(order, buyer, null, DateTime.UtcNow)));

            Assert.AreEqual(new CashPurchaseResult(CashPurchaseOutcome.Done, 700), bought);

            var again = await store.BuyAsync(new CashPurchaseDraft(account, person, order.Price, order.Limits,
                CashShopOrders.Letters(order, buyer, null, DateTime.UtcNow)));

            Assert.AreEqual(new CashPurchaseResult(CashPurchaseOutcome.Limit, 700), again, "the limit of one is reached: the price stays");

            var tooDear = await store.BuyAsync(new CashPurchaseDraft(account, person, 701, [],
                CashShopOrders.Letters(order, buyer, null, DateTime.UtcNow)));

            Assert.AreEqual(new CashPurchaseResult(CashPurchaseOutcome.NotEnough, 700), tooDear);
            Assert.IsNull(await store.GiveAsync(account, -701, InventoryService.CashLimit), "the balance never goes below zero");

            await using var check = await factory.CreateDbContextAsync();

            Assert.AreEqual(1, await check.Posts.CountAsync(e => e.ReceiverId == person), "one letter for the one purchase");
            Assert.AreEqual(1, await check.CashShopPurchases.Where(e => e.AccountId == account).SumAsync(e => e.Count));
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync();

            await context.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// The window of the client cannot open before it has the products, so a client from the character selection is given
    /// the banners, the products in parts with the last one marked, the balance and the lists at the entry, while the cash shop
    /// is open; a login given them is not given them again at its next entry.
    /// </summary>
    [TestMethod]
    public async Task AClientFromTheCharacterSelectionIsGivenTheShopAtTheEntryOncePerLogin()
    {
        using var world = World.Create();
        var (window, contents) = Window(world, new MemoryCashShopLogins());
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);

        contents[ServerContentIndex.CashShop] = true;

        await window.EnterAsync(player, true, CancellationToken.None);
        await window.EnterAsync(player, false, CancellationToken.None);

        var sent = Drain(world, player, connection);

        CollectionAssert.AreEqual(ShopBurst, sent.Select(e => e.Opcode).ToArray(), "only the entry from the character selection");
        Assert.AreEqual((0, CashShopCatalog.PartSize), (sent[0].Body[0], BitConverter.ToInt32(sent[0].Body, 1)));
        Assert.AreEqual((1, 1), (sent[1].Body[0], BitConverter.ToInt32(sent[1].Body, 1)));
        Assert.AreEqual(1234, BitConverter.ToInt32(sent[2].Body));
    }

    /// <summary>
    /// A login that came in while the shop was closed has no products: once the shop has opened, its next entry into a
    /// district gives them, though it does not come from the character selection.
    /// </summary>
    [TestMethod]
    public async Task ALoginThatCameWhileTheShopWasClosedIsGivenItAtItsNextEntry()
    {
        using var world = World.Create();
        var (window, contents) = Window(world, new MemoryCashShopLogins());
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);

        await window.EnterAsync(player, true, CancellationToken.None);

        contents[ServerContentIndex.CashShop] = true;

        await window.EnterAsync(player, false, CancellationToken.None);

        CollectionAssert.AreEqual(ShopBurst.Prepend(Balance).ToArray(), Drain(world, player, connection).Select(e => e.Opcode).ToArray());
    }

    /// <summary>
    /// The bags show the balance of the account, so a client from the character selection is told it while the shop is closed
    /// too, and only it; a later entry of the login tells nothing.
    /// </summary>
    [TestMethod]
    public async Task TheBalanceIsToldAtTheEntryFromTheCharacterSelectionWhileTheShopIsClosed()
    {
        using var world = World.Create();
        var (window, _) = Window(world, new MemoryCashShopLogins());
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);

        await window.EnterAsync(player, true, CancellationToken.None);
        await window.EnterAsync(player, false, CancellationToken.None);

        var sent = Drain(world, player, connection);

        CollectionAssert.AreEqual(new[] { Balance }, sent.Select(e => e.Opcode).ToArray());
        Assert.AreEqual(1234, BitConverter.ToInt32(sent[0].Body));
    }

    /// <summary>
    /// While the shop of a district is closed, every request of its window is refused with the code the client shows for a
    /// shop that cannot open, whatever its menu shows.
    /// </summary>
    [TestMethod]
    public async Task EveryRequestOfTheShopIsRefusedWhileItIsClosed()
    {
        using var world = World.Create();
        var window = EmptyWindow(world, new ServerContent());
        var orders = new CashShopOrders(
            new CashShopCatalog(new ReadOnlyCollection<CashShopRow>([]), new ReadOnlyCollection<CashBillingInfoRow>([]), new ReadOnlyCollection<CashBillingRow>([]), Items()),
            Items());
        var service = new CashShopService(world, orders, window, new Balances(0), null!, null!, NullLogger<CashShopService>.Instance);
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);
        var context = new ServiceHandleContext(player, CancellationToken.None);

        await service.OnHandleAsync(context, default(ShopCashLoadRequest));
        await service.OnHandleAsync(context, default(ShopCashBuyRequest));
        await service.OnHandleAsync(context, default(ShopCashGiftRequest));
        await service.OnHandleAsync(context, default(ShopCashSetRequest));
        await service.OnHandleAsync(context, default(ShopCashSetDelRequest));

        AssertRefused(Drain(world, player, connection));
    }

    /// <summary>
    /// A maze has no cash shop: the client refuses the window there, and a request that comes anyway gets the same code.
    /// </summary>
    [TestMethod]
    public async Task AMazeRefusesEveryRequestOfTheShop()
    {
        using var world = World.Create();
        var service = new MazeCashShopService(world);
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);
        var context = new ServiceHandleContext(player, CancellationToken.None);

        await service.OnHandleAsync(context, default(ShopCashLoadRequest));
        await service.OnHandleAsync(context, default(ShopCashBuyRequest));
        await service.OnHandleAsync(context, default(ShopCashGiftRequest));
        await service.OnHandleAsync(context, default(ShopCashSetRequest));
        await service.OnHandleAsync(context, default(ShopCashSetDelRequest));

        AssertRefused(Drain(world, player, connection));
    }

    /// <summary>
    /// A count of a day, a week or a month that is over is swept; the counts for good and those of running periods stay.
    /// </summary>
    [TestMethod]
    public async Task CountsOfPeriodsThatAreOverAreSwept()
    {
        var connection = Environment.GetEnvironmentVariable(Variable);

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive($"{Variable} is not set.");
        }

        await using var services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(connection + ";Database=openworker_test_" + Guid.NewGuid().ToString("N"))
                .UsePersistenceDefaults())
            .BuildServiceProvider();

        var factory = services.GetRequiredService<IDbContextFactory<PersistenceContext>>();

        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.MigrateAsync();
        }

        try
        {
            var now = new DateTimeOffset(2026, 11, 12, 12, 0, 0, TimeSpan.FromHours(9));
            var running = CashLimits.PeriodOf(CashLimitKind.AccountWeek, now);
            var day = CashLimits.PeriodOf(CashLimitKind.AccountDay, now);
            var lastMonth = CashLimits.PeriodOf(CashLimitKind.AccountMonth, now.AddMonths(-1));

            await using (var database = await factory.CreateDbContextAsync())
            {
                var account = new AccountPersistent { Username = "counts", PasswordHash = [], SaltHash = [] };

                database.Add(account);
                await database.SaveChangesAsync();

                foreach (var (product, period) in new[] { (1, CashLimits.Always), (2, running), (3, day), (4, lastMonth), (5, running.AddDays(-14)) })
                {
                    database.CashShopPurchases.Add(new CashShopPurchasePersistent { AccountId = account.Id, Product = product, Period = period, Count = 1 });
                }

                await database.SaveChangesAsync();
            }

            var sweep = new CashShopSweepService(new CashShopStore(factory), new FakeTimeProvider(now), NullLogger<CashShopSweepService>.Instance);

            Assert.AreEqual(2, await sweep.SweepAsync(CancellationToken.None));

            await using var check = await factory.CreateDbContextAsync();

            CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, await check.CashShopPurchases.Select(e => e.Product).ToListAsync());
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync();

            await context.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// The cash of the shop is the account's, given with /cash: /currency refuses that kind, says so, and leaves the wallet of
    /// the person as it was.
    /// </summary>
    [TestMethod]
    public async Task TheCurrencyCommandLeavesTheCashToTheAccount()
    {
        using var world = World.Create();
        await using var services = new ServiceCollection().AddSingleton(world).BuildServiceProvider();
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);

        world.Add(player, new CurrencyComponent());

        ICommand command = new CurrencyCommand(services);

        Assert.IsFalse(await command.TryExecute(player, ["5000", nameof(ShopCurrency.Cash)]));
        Assert.AreEqual(0, world.Get<CurrencyComponent>(player).Cash);
        CollectionAssert.AreEqual(new[] { MessageOpcode.From(GroupOpcode.Chat, ChatOpcode.Normal) },
            Drain(world, player, connection).Select(e => e.Opcode).ToArray());
    }

    /// <summary>
    /// /currency tells each kind in its own message; a kind the client has no message for is told by a line of the chat.
    /// </summary>
    [TestMethod]
    public async Task TheCurrencyCommandTellsEachKindInItsOwnMessage()
    {
        using var world = World.Create();
        await using var services = new ServiceCollection().AddSingleton(world).BuildServiceProvider();
        var connection = new RecordingConnection();
        var player = Player(world, connection, 3);

        world.Add(player, new CurrencyComponent());

        ICommand command = new CurrencyCommand(services);

        (ShopCurrency Kind, MessageOpcode Message)[] kinds =
        [
            (ShopCurrency.Gold, MessageOpcode.From(GroupOpcode.Item, ItemOpcode.UpdateInvenMoney)),
            (ShopCurrency.Bp, MessageOpcode.From(GroupOpcode.Item, ItemOpcode.UpdateBp)),
            (ShopCurrency.Ether, MessageOpcode.From(GroupOpcode.Item, ItemOpcode.UpdateEther)),
            (ShopCurrency.Token, MessageOpcode.From(GroupOpcode.Chat, ChatOpcode.Normal))
        ];

        foreach (var (kind, _) in kinds)
        {
            Assert.IsTrue(await command.TryExecute(player, ["5000", kind.ToString()]));
            Assert.AreEqual(5000, world.Get<CurrencyComponent>(player)[kind]);
        }

        CollectionAssert.AreEqual(kinds.Select(e => e.Message).ToArray(), Drain(world, player, connection).Select(e => e.Opcode).ToArray());
    }

    private static void AssertRefused(PlayerFrame[] sent)
    {
        ShopOpcode[] requests = [ShopOpcode.CashLoad, ShopOpcode.CashBuy, ShopOpcode.CashGift, ShopOpcode.CashSet, ShopOpcode.CashSetDel];

        CollectionAssert.AreEqual(
            requests.Select(e => new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Shop, e), 0).Opcode).ToArray(),
            sent.Select(e => e.Opcode).ToArray());

        foreach (var frame in sent)
        {
            Assert.AreEqual((ushort)CashShopCodes.NotHere, BitConverter.ToUInt16(frame.Body));
        }
    }

    /// <summary>
    /// When the shop opens, the notice that enables the entry of the menu reaches a player only after the products: a login
    /// without them is given them first, one that has them gets the notice alone.
    /// </summary>
    [TestMethod]
    public async Task TheShopIsQueuedBeforeTheNoticeThatItHasOpened()
    {
        using var world = World.Create();
        var logins = new MemoryCashShopLogins();
        var (window, contents) = Window(world, logins);
        var lacking = new RecordingConnection();
        var given = new RecordingConnection();
        var players = new[] { Player(world, lacking, 3), Player(world, given, 4) };

        await logins.GiveAsync(world.Get<ClaimsComponent>(players[1]).Key);

        contents[ServerContentIndex.CashShop] = true;

        await window.OpenAsync(players, new SystemServerOptionUpdateResponse { Contents = contents }, CancellationToken.None);

        var notice = MessageOpcode.From(GroupOpcode.System, SystemOpcode.ServerOptionUpdate);

        CollectionAssert.AreEqual(ShopBurst.Append(notice).ToArray(), Wait(lacking, 5).Select(e => e.Opcode).ToArray());
        CollectionAssert.AreEqual(new[] { notice }, Wait(given, 1).Select(e => e.Opcode).ToArray());
    }

    private static readonly MessageOpcode Balance = MessageOpcode.From(GroupOpcode.Item, ItemOpcode.UpdateCash);

    private static readonly MessageOpcode[] ShopBurst =
    [
        MessageOpcode.From(GroupOpcode.Shop, ShopOpcode.CashLoad),
        MessageOpcode.From(GroupOpcode.Shop, ShopOpcode.CashLoad),
        MessageOpcode.From(GroupOpcode.Item, ItemOpcode.UpdateCash),
        MessageOpcode.From(GroupOpcode.Shop, ShopOpcode.CashSetLoad)
    ];

    /// <summary>
    /// A window over two parts of products, the second of one, with a balance of 1234, and the server's contents it reads.
    /// </summary>
    private static (CashShopWindow Window, ServerContent Contents) Window(World world, ICashShopLogins logins)
    {
        var rows = Enumerable.Range(1, CashShopCatalog.PartSize + 1)
            .Select(e => TestRows.Build<CashShopRow>(("Id", e), ("Item", Ticket), ("SellActive", (byte)1), ("Billing", (short)9)))
            .ToList();

        var catalog = new CashShopCatalog(
            new ReadOnlyCollection<CashShopRow>(rows),
            new ReadOnlyCollection<CashBillingInfoRow>([TestRows.Build<CashBillingInfoRow>(("Id", (short)9), ("Item1", Ticket), ("Count1", 1))]),
            new ReadOnlyCollection<CashBillingRow>([ServerPrices(9, (Ticket, 1, 300))]),
            Items());

        var contents = new ServerContent();

        return (new CashShopWindow(world, catalog, new Balances(1234), logins, contents, NullLogger<CashShopWindow>.Instance), contents);
    }

    /// <summary>
    /// A window with nothing to sell, for a test that only needs one to exist.
    /// </summary>
    internal static CashShopWindow EmptyWindow(World world, ServerContent contents)
    {
        return new CashShopWindow(
            world,
            new CashShopCatalog(new ReadOnlyCollection<CashShopRow>([]), new ReadOnlyCollection<CashBillingInfoRow>([]), new ReadOnlyCollection<CashBillingRow>([]), Items()),
            new Balances(0),
            new MemoryCashShopLogins(),
            contents,
            NullLogger<CashShopWindow>.Instance);
    }

    private static Entity Player(World world, RecordingConnection connection, int account)
    {
        return world.Create(new ActorComponent(account + 4, ActorType.User), new ClaimsComponent(account, 0), new ServerSessionComponent(connection));
    }

    /// <summary>
    /// The frames sent to the player since the last call: a marker is queued after them, and they are all written once it is.
    /// </summary>
    private static PlayerFrame[] Drain(World world, Entity player, RecordingConnection connection)
    {
        var marker = MessageOpcode.From(GroupOpcode.System, SystemOpcode.ServerOptionUpdate);

        int Markers() => connection.Frames.Select(PlayerFrame.Open).Count(e => e.Opcode.Equals(marker));

        var before = Markers();

        world.Get<ServerSessionComponent>(player).Send(new SystemServerOptionUpdateResponse { Contents = new ServerContent() });

        var until = DateTime.UtcNow.AddSeconds(5);

        while (Markers() == before && DateTime.UtcNow < until)
        {
            Thread.Sleep(10);
        }

        var frames = connection.Frames.Select(PlayerFrame.Open).ToArray();
        var start = 0;

        for (var seen = 0; seen < before; start++)
        {
            seen += frames[start].Opcode.Equals(marker) ? 1 : 0;
        }

        return frames.Skip(start).TakeWhile(e => !e.Opcode.Equals(marker)).ToArray();
    }

    private static PlayerFrame[] Wait(RecordingConnection connection, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(5);

        while (connection.Frames.Length < count && DateTime.UtcNow < until)
        {
            Thread.Sleep(10);
        }

        Thread.Sleep(50);

        return connection.Frames.Select(PlayerFrame.Open).ToArray();
    }

    private sealed class MemoryCashShopLogins : ICashShopLogins
    {
        private readonly HashSet<long> _given = [];

        public Task<bool> IsGivenAsync(long session, CancellationToken cancellationToken = default) => Task.FromResult(_given.Contains(session));

        public Task GiveAsync(long session, CancellationToken cancellationToken = default)
        {
            _given.Add(session);

            return Task.CompletedTask;
        }
    }

    private sealed class Balances(long balance, Func<CashPurchaseDraft, CashPurchaseResult>? buy = null, CashReceiver? receiver = null) : ICashShopStore
    {
        public Task<long> BalanceAsync(int account, CancellationToken cancellationToken = default) => Task.FromResult(balance);

        public Task<List<CashShopSetPersistent>> ListSetsAsync(int person, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<CashShopSetPersistent>());

        public Task<long?> GiveAsync(int account, long amount, long limit, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CashPurchaseResult> BuyAsync(CashPurchaseDraft draft, CancellationToken cancellationToken = default) =>
            buy is null ? throw new NotSupportedException() : Task.FromResult(buy(draft));

        public Task<CashReceiver?> FindPersonAsync(string name, CancellationToken cancellationToken = default) =>
            receiver is null ? throw new NotSupportedException() : Task.FromResult(receiver);

        public Task SaveSetAsync(CashShopSetPersistent list, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteSetAsync(int person, byte setNo, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> SweepPurchasesAsync(DateTime after, DateTime before, int limit, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
