using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using OpenWorker.DistrictServer.Server;
using OpenWorker.DistrictServer.Services;
using OpenWorker.DistrictServer.Trade;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Types;
using OpenWorker.Extensions;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Messages.Response.Person.Enums;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Trade.Requests;
using OpenWorker.Hotspot.Modules.Trade.Types;
using OpenWorker.Res.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Trades and private shops through the handlers of the district, between players of one channel whose connections record
/// what they get. The bags are checked before and after.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TradeTest
{
    // Any number is an item to an empty catalog, which keeps every item in the common bag, one per slot.
    private const int Cloth = 710105001;
    private const int Gem = 720000001;

    // The one item of the catalog: a permit to open a shop, of a kind of item that is used as one.
    private const int Permit = 730000001;
    private const int PermitKind = 182701;

    private sealed class Waiting(int person) : IMatchingRoster
    {
        public int Person { get; set; } = person;

        public ValueTask<bool> IsWaitingAsync(int other) => ValueTask.FromResult(other == Person);
    }

    private sealed class NobodyBlocked : IPersonRelations
    {
        public ValueTask<bool> IsFriendAsync(int person, int other) => ValueTask.FromResult(false);

        public ValueTask<bool> IsBlockedAsync(int person, int other) => ValueTask.FromResult(false);
    }

    /// <summary>
    /// A district with one channel and the trade handlers, as the server builds them.
    /// </summary>
    private sealed class Market : IDisposable
    {
        private static ReadOnlyCollection<T> Empty<T>() => new([]);

        private long _serial = 500;

        public Market(IMatchingRoster? matching = null)
        {
            var catalog = new ItemCatalog(
                new ReadOnlyCollection<ItemRow>([TestRows.Build<ItemRow>(("Id", Permit), ("Classify", PermitKind), ("Stack", (short)99))]),
                new ReadOnlyCollection<ItemClassifyRow>([TestRows.Build<ItemClassifyRow>(("Id", PermitKind), ("ItemUseType", ItemUseType.PRIVATE_SHOP))]),
                Empty<InvenSlotExtendRow>(),
                Empty<BankSlotExtendRow>());

            Inventory = new InventoryService(District.Ecs, catalog, new LocalItemSerials());

            var goods = new TradeGoods(District.Ecs, Inventory);

            Trades = new Trades(District.Ecs, District.Channels, goods, NoPersonFlush.Instance, District.Time, NullLogger<Trades>.Instance);

            var limits = new ItemUseLimits(District.Ecs, new PersonStateStore(null!), new FakeTimeProvider(), Options.Create(new DailyMissionOptions()));
            var use = new ItemUseService(District.Ecs, Inventory, catalog, limits, new([]), new([]), new([]), TestAppearances.None(District.Ecs));

            Shops = new PrivateShops(District.Ecs, Trades, goods, use, Zone, new ChannelAudience(District.Ecs, District.Channels), NoPersonFlush.Instance,
                NullLogger<PrivateShops>.Instance);
            Service = new TradeService(District.Ecs, District.Channels, Trades, Shops, new NobodyBlocked(), District.Errors, matching);
        }

        public DistrictHarness District { get; } = new();

        /// <summary>
        /// The one shop area of the district: a square that holds the place every player joins at.
        /// </summary>
        public PrivateShopZone Zone { get; } = new([new PrivateShopArea(new Vector3(0f, 0f, -100f), new Vector3(500f, 500f, 100f), 0f)]);

        public InventoryService Inventory { get; }

        public Trades Trades { get; }

        public PrivateShops Shops { get; }

        public TradeService Service { get; }

        /// <summary>
        /// A player in the channel, near the others, with empty bags and the gold, and the trade password of its account given.
        /// </summary>
        public Player Join(long gold, PasswordProtectionState password = PasswordProtectionState.Authenticated)
        {
            var player = District.Join(100f, 100f);
            var bags = new Inventory(player.Actor);

            District.Ecs.Set(player.Entity, new TradePasswordComponent { Password = "hash", State = password });

            bags.Add(StorageGroup.Common, 24);
            bags.Add(StorageGroup.Costume, 24);

            District.Ecs.Set(player.Entity, new InventoryComponent(bags));
            District.Ecs.Set(player.Entity, new CurrencyComponent { Gold = gold });

            return player;
        }

        /// <summary>
        /// The player walks to a place outside the shop area.
        /// </summary>
        public void LeaveZone(Player player)
        {
            var place = District.Ecs.Get<WorldComponent>(player.Entity);

            District.Ecs.Set(player.Entity, place with { Position = new Vector3(5_000f, 5_000f, 0f) });
        }

        public Inventory BagsOf(Player player) => Inventory.InventoryOf(player.Entity)!;

        public long GoldOf(Player player) => Inventory.Gold(player.Entity);

        public ItemInstance Put(Player player, short slot, int item, short count)
        {
            var instance = new ItemInstance { Serial = ++_serial, Item = item, Count = count };

            BagsOf(player).Place(StorageGroup.Common, slot, instance);

            return instance;
        }

        /// <summary>
        /// A stack of permits to open a shop, in a slot of the common bag.
        /// </summary>
        public ItemInstance PutPermit(Player player, short slot = 20, short count = 1) => Put(player, slot, Permit, count);

        public ValueTask Send<T>(Player player, T request)
        {
            var context = new ServiceHandleContext(player.Entity, CancellationToken.None);

            return request switch
            {
                TradeRequest e => Service.OnHandleAsync(context, e),
                TradeAcceptRequest e => Service.OnHandleAsync(context, e),
                TradeUpdateItemRequest e => Service.OnHandleAsync(context, e),
                TradeUpdateMoneyRequest e => Service.OnHandleAsync(context, e),
                TradeCheckRequest e => Service.OnHandleAsync(context, e),
                TradeConfirmRequest e => Service.OnHandleAsync(context, e),
                TradePrivateShopStartRequest e => Service.OnHandleAsync(context, e),
                TradePrivateShopSelectRequest e => Service.OnHandleAsync(context, e),
                TradePrivateShopItemRequest e => Service.OnHandleAsync(context, e),
                _ => throw new ArgumentException("Not a request of the trade.", nameof(request))
            };
        }

        public void Dispose() => District.Dispose();
    }

    /// <summary>
    /// A player who waits in the matching trades with nobody: whichever of the two waits, the one who asked is told that the
    /// trade does not happen, and the other hears nothing.
    /// </summary>
    [TestMethod]
    public async Task NoTradeBeginsWithAPlayerWhoWaitsInTheMatching()
    {
        var waiting = new Waiting(0);
        using var market = new Market(waiting);

        var asker = market.Join(0);
        var other = market.Join(0);

        foreach (var (inviter, target) in new[] { (asker, other), (other, asker) })
        {
            waiting.Person = asker.Actor;
            DistrictHarness.Forget(inviter, target);

            await market.Send(inviter, Invite(target));

            var cancel = await WaitForAsync(inviter, TradeOpcode.Cancel);

            Assert.AreEqual(TradeCodes.Waiting, BitConverter.ToInt32(cancel.Body, 4));
            Assert.IsFalse(target.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.Request)), "The other player heard nothing.");
            Assert.IsFalse(market.Trades.IsTrading(inviter.Entity));
        }
    }

    private static T Read<T>(Action<BinaryWriter> write, Func<BinaryReader, T> read)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            write(writer);
        }

        stream.Position = 0;

        using var reader = new BinaryReader(stream);

        return read(reader);
    }

    // A text as the client sends it: a 16-bit length of twice the characters and a zero byte, UTF-16, the zero byte.
    private static void Text(BinaryWriter writer, string value)
    {
        writer.Write((short)(2 * value.Length + 1));
        writer.Write(System.Text.Encoding.Unicode.GetBytes(value));
        writer.Write((byte)0);
    }

    // The items put up in a shop of a player: a byte count, then each item.
    private static void Items(BinaryWriter writer, params PrivateShopItemValue[] items)
    {
        writer.Write(checked((byte)items.Length));

        foreach (var item in items)
        {
            writer.Write(WireBytes.Of(item));
        }
    }

    // The request to open a shop with the item at its price, the permit named in the slot.
    private static TradePrivateShopStartRequest OpenShop(ItemInstance permit, ItemInstance goods, long price = 400) =>
        OpenShop(permit.Storage, permit.Slot, goods, price);

    private static TradePrivateShopStartRequest OpenShop(StorageGroup storage, short slot, ItemInstance goods, long price = 400) => Read(w =>
    {
        w.Write((byte)storage);
        w.Write(slot);
        Text(w, "Cloth for sale");
        Items(w, new PrivateShopItemValue { Item = goods.ToValue(), Money = price });
    }, r => new TradePrivateShopStartRequest(r));

    private static int StartRefusals(Player player) => player.Received().Count(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.PrivateShopStart | 0x80));

    /// <summary>
    /// Asks to open a shop that is refused and returns the code of the refusal.
    /// </summary>
    private static async Task<ushort> OpenRefusedAsync(Market market, Player player, TradePrivateShopStartRequest request)
    {
        var before = StartRefusals(player);

        await market.Send(player, request);
        await MetricAssertions.UntilAsync(() => StartRefusals(player) == before + 1, "The player gets the refusal of the shop.");

        return BitConverter.ToUInt16(player.Received().Last(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.PrivateShopStart | 0x80)).Body, 0);
    }

    private static int Raw(Player player) => new ActorValue(player.Actor, ActorType.User);

    private static TradeRequest Invite(Player target) => Read(w => Text(w, "Player" + (target.Actor - 1000)), r => new TradeRequest(r));

    private static TradeAcceptRequest Accept(Player inviter) => Read(w => { w.Write(Raw(inviter)); w.Write((byte)1); }, r => new TradeAcceptRequest(r));

    private static TradeUpdateItemRequest Offer(ItemInstance item) =>
        Read(w => { w.Write((byte)1); w.Write((byte)item.Storage); w.Write(item.Slot); }, r => new TradeUpdateItemRequest(r));

    private static TradeUpdateMoneyRequest Gold(long money) => Read(w => w.Write(money), r => new TradeUpdateMoneyRequest(r));

    private static TradeCheckRequest Lock() => Read(w => w.Write((byte)1), r => new TradeCheckRequest(r));

    /// <summary>
    /// The answer with a code the player got to a request of the trade.
    /// </summary>
    private static async Task<PlayerFrame> RefusalAsync(Player player, TradeOpcode request)
    {
        await MetricAssertions.UntilAsync(() => player.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)((byte)request | 0x80))), $"The player gets the refusal of {request}.");

        return player.Received().Single(e => e.Is(GroupOpcode.Trade, (byte)((byte)request | 0x80)));
    }

    private static async Task<PlayerFrame> WaitForAsync(Player player, TradeOpcode command)
    {
        await MetricAssertions.UntilAsync(() => player.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)command)), $"The player gets {command}.");

        return player.Received().Last(e => e.Is(GroupOpcode.Trade, (byte)command));
    }

    /// <summary>
    /// Two players open a trade, each puts an item on the table and one adds gold, both lock and confirm: the items change
    /// bags, the gold changes purses, and both are told it is done.
    /// </summary>
    [TestMethod]
    public async Task ATradeMovesTheItemsAndTheGoldOfBothSides()
    {
        using var market = new Market();

        var seller = market.Join(gold: 1_000);
        var buyer = market.Join(gold: 50);
        var cloth = market.Put(seller, 3, Cloth, 7);
        var gem = market.Put(buyer, 0, Gem, 1);

        await market.Send(seller, Invite(buyer));
        await WaitForAsync(buyer, TradeOpcode.Request);

        await market.Send(buyer, Accept(seller));
        await WaitForAsync(seller, TradeOpcode.Accept);

        await market.Send(seller, Offer(cloth));
        await market.Send(seller, Gold(300));
        await market.Send(buyer, Offer(gem));

        await market.Send(seller, Lock());
        await market.Send(buyer, Lock());
        await market.Send(seller, new TradeConfirmRequest());
        await market.Send(buyer, new TradeConfirmRequest());

        Assert.AreEqual((byte)TradeResult.Done, (await WaitForAsync(seller, TradeOpcode.Result)).Body[0]);
        Assert.AreEqual((byte)TradeResult.Done, (await WaitForAsync(buyer, TradeOpcode.Result)).Body[0]);

        Assert.IsFalse(market.BagsOf(seller).Items.Any(e => e.Serial == cloth.Serial), "The cloth left the bags of the seller.");
        Assert.IsFalse(market.BagsOf(buyer).Items.Any(e => e.Serial == gem.Serial), "The gem left the bags of the buyer.");

        var got = market.BagsOf(buyer).Items.Single();
        var paid = market.BagsOf(seller).Items.Single();

        Assert.AreEqual((Cloth, (short)7), (got.Item, got.Count));
        Assert.AreEqual(Gem, paid.Item);
        Assert.AreNotEqual(cloth.Serial, got.Serial, "The item lives on under a serial of the new owner.");

        Assert.AreEqual(700, market.GoldOf(seller));
        Assert.AreEqual(350, market.GoldOf(buyer));
        Assert.IsFalse(market.Trades.IsTrading(seller.Entity) || market.Trades.IsTrading(buyer.Entity));
    }

    /// <summary>
    /// An item that changes hands keeps its gems and broaches under the serial it gets with its new owner, whose client keeps
    /// them by serial: it is told them after the item, and an item that carries none is followed by nothing.
    /// </summary>
    [TestMethod]
    public async Task AnItemThatChangesHandsIsToldToItsNewOwnerWithItsGemsAndBroaches()
    {
        using var market = new Market();

        var seller = market.Join(gold: 0);
        var buyer = market.Join(gold: 0);
        var cloth = market.Put(seller, 3, Cloth, 1);
        var plain = market.Put(buyer, 0, Gem, 1);

        cloth.SetSocket(1, new ItemSocket(Gem, Enumerable.Range(0, ItemModuleDefines.OptionCount).Select(_ => new ItemOption(4, 9)).ToArray()));
        cloth.Broaches = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray();

        await market.Send(seller, Invite(buyer));
        await market.Send(buyer, Accept(seller));
        await market.Send(seller, Offer(cloth));
        await market.Send(buyer, Offer(plain));
        await market.Send(seller, Lock());
        await market.Send(buyer, Lock());
        await market.Send(seller, new TradeConfirmRequest());
        await market.Send(buyer, new TradeConfirmRequest());

        Assert.AreEqual((byte)TradeResult.Done, (await WaitForAsync(buyer, TradeOpcode.Result)).Body[0]);
        Assert.AreEqual((byte)TradeResult.Done, (await WaitForAsync(seller, TradeOpcode.Result)).Body[0]);

        var got = market.BagsOf(buyer).Items.Single();
        var frames = buyer.Received();
        var created = Array.FindIndex(frames, e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.Create));
        var sockets = Array.FindIndex(frames, e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.SocketUpdate));
        var broaches = Array.FindIndex(frames, e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.BroachUpdate));

        Assert.IsTrue(created >= 0 && created < sockets && sockets < broaches, "The gems and the broaches follow the item.");
        Assert.AreEqual(1, frames[sockets].Body[0]);
        Assert.AreEqual(got.Serial, BitConverter.ToInt64(frames[sockets].Body, 1), "A gem is told under the serial of the new owner.");
        Assert.AreEqual((Gem, (byte)1), (BitConverter.ToInt32(frames[sockets].Body, 9), frames[sockets].Body[13]));
        Assert.AreEqual(1, frames[broaches].Body[0]);
        Assert.AreEqual(got.Serial, BitConverter.ToInt64(frames[broaches].Body, 1));

        Assert.IsFalse(
            seller.Received().Any(e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.SocketUpdate) || e.Is(GroupOpcode.Item, (byte)ItemOpcode.BroachUpdate)),
            "An item that carries nothing is followed by nothing.");
    }

    /// <summary>
    /// An item offered and locked leaves the bags before the second confirmation: the exchange finds it gone, moves
    /// nothing, and both sides are told the trade is off.
    /// </summary>
    [TestMethod]
    public async Task AnItemGoneBeforeTheConfirmationStopsTheExchange()
    {
        using var market = new Market();

        var seller = market.Join(gold: 0);
        var buyer = market.Join(gold: 500);
        var cloth = market.Put(seller, 3, Cloth, 7);

        await market.Send(seller, Invite(buyer));
        await market.Send(buyer, Accept(seller));
        await market.Send(seller, Offer(cloth));
        await market.Send(buyer, Gold(500));
        await market.Send(seller, Lock());
        await market.Send(buyer, Lock());
        await market.Send(seller, new TradeConfirmRequest());

        // The seller throws part of the stack away with the trade window open.
        market.Inventory.Break(seller.Entity, StorageGroup.Common, 3, cloth.Serial, 2);

        await market.Send(buyer, new TradeConfirmRequest());

        foreach (var player in new[] { seller, buyer })
        {
            var cancel = await WaitForAsync(player, TradeOpcode.Cancel);

            Assert.AreEqual(TradeCodes.ItemsUnavailable, BitConverter.ToInt32(cancel.Body, 4));
            await market.District.SettleAsync(player);
            Assert.IsFalse(player.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.Result)));
        }

        Assert.AreEqual((short)5, market.BagsOf(seller).At(StorageGroup.Common, 3)!.Count);
        Assert.IsEmpty(market.BagsOf(buyer).Items.ToList());
        Assert.AreEqual(0, market.GoldOf(seller));
        Assert.AreEqual(500, market.GoldOf(buyer));
        Assert.IsFalse(market.Trades.IsTrading(seller.Entity) || market.Trades.IsTrading(buyer.Entity));
    }

    /// <summary>
    /// An item offered and locked is changed at a workshop before the second confirmation (here it breaks, as a failed
    /// upgrade leaves it): the other side agreed to the item it saw, so the exchange moves nothing.
    /// </summary>
    [TestMethod]
    public async Task AnItemChangedAfterItWasOfferedIsNotHandedOver()
    {
        using var market = new Market();

        var seller = market.Join(gold: 0);
        var buyer = market.Join(gold: 500);
        var cloth = market.Put(seller, 3, Cloth, 1);

        await market.Send(seller, Invite(buyer));
        await market.Send(buyer, Accept(seller));
        await market.Send(seller, Offer(cloth));
        await market.Send(buyer, Gold(500));
        await market.Send(seller, Lock());
        await market.Send(buyer, Lock());
        await market.Send(seller, new TradeConfirmRequest());

        cloth.Upgrade = 3;

        await market.Send(buyer, new TradeConfirmRequest());

        foreach (var player in new[] { seller, buyer })
        {
            var cancel = await WaitForAsync(player, TradeOpcode.Cancel);

            Assert.AreEqual(TradeCodes.ItemsUnavailable, BitConverter.ToInt32(cancel.Body, 4));
        }

        Assert.IsNotNull(market.BagsOf(seller).At(StorageGroup.Common, 3), "the item stays with its owner");
        Assert.IsEmpty(market.BagsOf(buyer).Items.ToList());
        Assert.AreEqual(500, market.GoldOf(buyer));
    }

    /// <summary>
    /// A player opens a shop with one item; another opens the shop and buys it at the price it was shown: the item and
    /// the gold move, the owner is told of the sale, and the empty shop closes.
    /// </summary>
    [TestMethod]
    public async Task APrivateShopSellsItsItem()
    {
        using var market = new Market();

        var owner = market.Join(gold: 10);
        var customer = market.Join(gold: 1_000);
        var cloth = market.Put(owner, 5, Cloth, 3);
        var permit = market.PutPermit(owner);

        await market.Send(owner, OpenShop(permit, cloth));

        Assert.AreEqual(PrivateShops.Selling, market.District.Ecs.Get<ShopPrivateComponent>(owner.Entity).Type);

        await market.Send(customer, Read(w => w.Write(Raw(owner)), r => new TradePrivateShopSelectRequest(r)));
        await WaitForAsync(customer, TradeOpcode.PrivateShopSelect);

        // The first line, at the price the customer was shown.
        await market.Send(customer, Read(w => { w.Write((byte)StorageGroup.Common); w.Write((short)0); w.Write(400L); },
            r => new TradePrivateShopItemRequest(r)));

        await WaitForAsync(customer, TradeOpcode.PrivateShopBuy);
        await WaitForAsync(owner, TradeOpcode.PrivateShopSell);

        Assert.IsNull(market.BagsOf(owner).At(StorageGroup.Common, 5));
        Assert.AreEqual((Cloth, (short)3), (market.BagsOf(customer).Items.Single().Item, market.BagsOf(customer).Items.Single().Count));
        Assert.AreEqual(410, market.GoldOf(owner));
        Assert.AreEqual(600, market.GoldOf(customer));

        Assert.AreEqual(PrivateShops.Closed, market.District.Ecs.Get<ShopPrivateComponent>(owner.Entity).Type, "A shop with nothing left closes.");
        Assert.IsNull(market.Shops.ShopOf(owner.Entity));
    }

    /// <summary>
    /// The server asks for the trade password itself, not only the client: a player who has not given it (or is locked, or
    /// has none) cannot ask to trade, cannot take an invitation, and cannot open a shop. The refusals are the codes of the
    /// original, and nothing is left open on either side.
    /// </summary>
    [TestMethod]
    public async Task ATradeAndAShopNeedThePasswordGivenOnThisLogin()
    {
        using var market = new Market();

        var trusted = market.Join(gold: 100);
        var locked = market.Join(gold: 100, PasswordProtectionState.Lock);
        var forgetful = market.Join(gold: 100, PasswordProtectionState.UnAuthenticated);
        var cloth = market.Put(locked, 5, Cloth, 3);
        var permit = market.PutPermit(locked);

        // Asking to trade: refused with the code of a request the state does not allow, whoever is asked.
        await market.Send(locked, Invite(trusted));

        Assert.AreEqual(TradeCodes.Refused, BitConverter.ToUInt16((await RefusalAsync(locked, TradeOpcode.Request)).Body, 0));
        Assert.IsFalse(market.Trades.IsTrading(locked.Entity) || market.Trades.IsTrading(trusted.Entity), "Nothing was opened.");
        await market.District.SettleAsync(trusted);

        Assert.IsFalse(trusted.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.Request)), "The other player heard nothing.");

        // Taking an invitation: the answer goes to both as a refusal and the trade is closed.
        await market.Send(trusted, Invite(forgetful));
        await market.Send(forgetful, Accept(trusted));

        foreach (var player in new[] { trusted, forgetful })
        {
            var answer = await WaitForAsync(player, TradeOpcode.Accept);

            Assert.AreEqual((byte)0, answer.Body[0], "Both are told that the invitation was refused.");
        }

        Assert.IsFalse(market.Trades.IsTrading(trusted.Entity) || market.Trades.IsTrading(forgetful.Entity), "The refused invitation is over.");

        // Opening a shop: the code of a shop that cannot be made, and no sign over the head.
        await market.Send(locked, OpenShop(permit, cloth));

        Assert.AreEqual(TradeCodes.ShopItemRefused, BitConverter.ToUInt16((await RefusalAsync(locked, TradeOpcode.PrivateShopStart)).Body, 0));
        Assert.IsNull(market.Shops.ShopOf(locked.Entity));
        Assert.AreEqual((short)1, market.BagsOf(locked).At(StorageGroup.Common, permit.Slot)?.Count, "The permit is not used up.");
        Assert.AreEqual(PrivateShops.Closed, market.District.Ecs.Get<ShopPrivateComponent>(locked.Entity).Type);
    }

    /// <summary>
    /// A player in a trade, with a shop open or waiting in the matching takes no portal and picks no maze: it is answered
    /// with the line of a change of world that failed, before anything of the portal is looked at, and its trade and its
    /// shop stand.
    /// </summary>
    [TestMethod]
    public async Task APlayerInATradeWithAShopOrInTheMatchingIsNotSentThroughAPortal()
    {
        using var market = new Market();
        var waiter = market.Join(gold: 0);

        // The service has nothing but the trades and the matching to ask: reaching anything else would throw.
        var service = new WorldService(
            market.District.Ecs, null!, null!, null!, null!, null!, new ServerChanges(market.District.Ecs, TimeProvider.System), market.Trades,
            matching: new Waiting(waiter.Actor));

        var trader = market.Join(gold: 0);
        var partner = market.Join(gold: 0);
        var owner = market.Join(gold: 0);
        var cloth = market.Put(owner, 5, Cloth, 3);
        var permit = market.PutPermit(owner);

        await market.Send(trader, Invite(partner));
        await market.Send(owner, OpenShop(permit, cloth));
        await WaitForAsync(partner, TradeOpcode.Request);

        foreach (var player in new[] { trader, owner, waiter })
        {
            var context = new ServiceHandleContext(player.Entity, CancellationToken.None);

            await service.OnHandleAsync(context, ServerChangeTest.Enter());
            await service.OnHandleAsync(context, ServerChangeTest.Create());

            await MetricAssertions.UntilAsync(() => player.Received().Count(e => e.Is(GroupOpcode.World, (byte)WorldOpcode.EnterReq | 0x80)) == 1 &&
                                                    player.Received().Count(e => e.Is(GroupOpcode.World, (byte)WorldOpcode.MazeCreateReq | 0x80)) == 1,
                "The player is refused at the portal and at the maze board, once each.");

            Assert.IsTrue(player.Received().Where(e => e.Is(GroupOpcode.World, (byte)WorldOpcode.EnterReq | 0x80) || e.Is(GroupOpcode.World, (byte)WorldOpcode.MazeCreateReq | 0x80))
                .All(e => BitConverter.ToUInt16(e.Body, 0) == TradeCodes.NoWorldChange));
        }

        Assert.IsTrue(market.Trades.IsTrading(trader.Entity) && market.Trades.IsTrading(partner.Entity), "The trade stands.");
        Assert.IsNotNull(market.Shops.ShopOf(owner.Entity), "The shop stands.");
        await market.District.SettleAsync(partner);

        Assert.IsFalse(partner.Received().Any(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.Cancel)), "The partner is not told that the trader has gone.");
    }

    /// <summary>
    /// Gold the partner could not hold is not put on the table: the offer is refused when the purse of the other player would
    /// pass the limit of the inventory, and taken when it just fits.
    /// </summary>
    [TestMethod]
    public async Task GoldThePartnerCannotHoldIsNotOffered()
    {
        using var market = new Market();

        var seller = market.Join(gold: 1_000);
        var buyer = market.Join(gold: InventoryService.WalletLimit - 500);

        await market.Send(seller, Invite(buyer));
        await WaitForAsync(buyer, TradeOpcode.Request);
        await market.Send(buyer, Accept(seller));
        await WaitForAsync(seller, TradeOpcode.Accept);

        await market.Send(seller, Gold(501));

        Assert.AreEqual(TradeCodes.TooMuchGold, BitConverter.ToUInt16((await RefusalAsync(seller, TradeOpcode.UpdateMoney)).Body, 0));

        await market.Send(seller, Gold(500));
        await WaitForAsync(seller, TradeOpcode.UpdateMoney);
    }

    /// <summary>
    /// An item that is bound to its owner, or broken, is never put on the table of a trade, nor into a shop of a player; a
    /// free one is. One rule (<c>ItemBinding.HeldBack</c>) decides for both, and a broken item is asked before a bound one.
    /// </summary>
    [TestMethod]
    public async Task ABoundOrBrokenItemStaysOffTheTableAndOutOfAShop()
    {
        using var market = new Market();

        var seller = market.Join(gold: 100);
        var buyer = market.Join(gold: 100);
        var bound = market.Put(seller, 0, Cloth, 1);
        var broken = market.Put(seller, 1, Cloth, 1);
        var free = market.Put(seller, 2, Cloth, 1);

        bound.BindState = ItemBindState.BoundAndBroach;
        broken.Flag = 2;
        broken.BindState = ItemBindState.Bound;

        await market.Send(seller, Invite(buyer));
        await WaitForAsync(buyer, TradeOpcode.Request);
        await market.Send(buyer, Accept(seller));
        await WaitForAsync(seller, TradeOpcode.Accept);

        async Task<ushort> RefusedAsync(ItemInstance item, int refusals)
        {
            await market.Send(seller, Offer(item));
            await MetricAssertions.UntilAsync(
                () => seller.Received().Count(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.UpdateItem | 0x80)) == refusals,
                "The player gets the refusal.");

            return BitConverter.ToUInt16(seller.Received().Last(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.UpdateItem | 0x80)).Body, 0);
        }

        Assert.AreEqual(TradeCodes.ItemBound, await RefusedAsync(bound, 1), "A bound item, whatever binds it.");
        Assert.AreEqual(TradeCodes.ItemRefused, await RefusedAsync(broken, 2), "A broken item is refused as the one that is not on the list.");

        await market.Send(seller, Offer(free));
        await WaitForAsync(seller, TradeOpcode.UpdateItem);

        Assert.AreEqual(2, seller.Received().Count(e => e.Is(GroupOpcode.Trade, (byte)TradeOpcode.UpdateItem | 0x80)), "The free item was taken.");

        // The same rule keeps them out of a shop of a player; a free item opens one.
        var keeper = market.Join(gold: 100);
        var boundGoods = market.Put(keeper, 0, Cloth, 1);
        var freeGoods = market.Put(keeper, 1, Cloth, 1);
        var permit = market.PutPermit(keeper);

        boundGoods.BindState = ItemBindState.Bound;

        await market.Send(keeper, OpenShop(permit, boundGoods));

        Assert.AreEqual(TradeCodes.ShopItemRefused, BitConverter.ToUInt16((await RefusalAsync(keeper, TradeOpcode.PrivateShopStart)).Body, 0));
        Assert.IsNull(market.Shops.ShopOf(keeper.Entity));

        await market.Send(keeper, OpenShop(permit, freeGoods));

        Assert.IsNotNull(market.Shops.ShopOf(keeper.Entity));
    }

    /// <summary>
    /// A shop area holds a player between the corners of its box as the file writes them, and inside the box turned about
    /// its centre as the client draws it; the height does not matter and the edges are in.
    /// </summary>
    [TestMethod]
    public void AShopAreaHoldsTheBoxAsTheFileAndTheClientHaveIt()
    {
        // A box of 400 by 100 whose turn of 90 degrees makes it stand upright about its centre (200, 50).
        var zone = new PrivateShopZone([new PrivateShopArea(new Vector3(0f, 0f, 0f), new Vector3(400f, 100f, 50f), 90f)]);

        Assert.IsTrue(zone.Contains(new Vector3(350f, 20f, 0f)), "Between the corners as written.");
        Assert.IsTrue(zone.Contains(new Vector3(200f, 200f, 0f)), "Inside the box turned.");
        Assert.IsTrue(zone.Contains(new Vector3(0f, 0f, 0f)), "The corner is in.");
        Assert.IsTrue(zone.Contains(new Vector3(200f, 50f, 9_999f)), "The height is not asked.");
        Assert.IsFalse(zone.Contains(new Vector3(-10f, 50f, 0f)), "Outside both.");
        Assert.IsFalse(zone.Contains(new Vector3(200f, 300f, 0f)), "Past the end of the turned box.");
        Assert.IsFalse(zone.Contains(new Vector3(float.NaN, 50f, 0f)), "A position that is not a number is nowhere.");
        Assert.IsFalse(new PrivateShopZone([]).Contains(new Vector3(200f, 50f, 0f)), "A district with no area has no place for a shop.");
    }

    /// <summary>
    /// A shop opens only in a shop area, and that is asked before anything else: a player outside it is refused with the
    /// client's own code whatever else is wrong, gets no sign over its head and has no shop; the same player inside one
    /// opens the shop.
    /// </summary>
    [TestMethod]
    public async Task AShopOpensOnlyInAShopArea()
    {
        using var market = new Market();

        var owner = market.Join(gold: 10);
        var locked = market.Join(gold: 10, PasswordProtectionState.Lock);
        var cloth = market.Put(owner, 5, Cloth, 3);
        var other = market.Put(locked, 5, Cloth, 3);
        var permit = market.PutPermit(owner);
        var otherPermit = market.PutPermit(locked);

        market.LeaveZone(owner);
        market.LeaveZone(locked);

        await market.Send(owner, OpenShop(permit, cloth));
        await market.Send(locked, OpenShop(otherPermit, other));

        Assert.AreEqual(TradeCodes.NotInShopArea, BitConverter.ToUInt16((await RefusalAsync(owner, TradeOpcode.PrivateShopStart)).Body, 0));
        Assert.AreEqual(TradeCodes.NotInShopArea, BitConverter.ToUInt16((await RefusalAsync(locked, TradeOpcode.PrivateShopStart)).Body, 0),
            "The place is asked before the password.");
        Assert.IsNull(market.Shops.ShopOf(owner.Entity));
        Assert.AreEqual(PrivateShops.Closed, market.District.Ecs.Get<ShopPrivateComponent>(owner.Entity).Type);

        market.District.Ecs.Set(owner.Entity, market.District.Ecs.Get<WorldComponent>(owner.Entity) with { Position = new Vector3(100f, 100f, 0f) });

        await market.Send(owner, OpenShop(permit, cloth));

        Assert.IsNotNull(market.Shops.ShopOf(owner.Entity));
        Assert.AreEqual(PrivateShops.Selling, market.District.Ecs.Get<ShopPrivateComponent>(owner.Entity).Type);
    }

    /// <summary>
    /// The request names the permit by its slot and the server looks at it: a slot with nothing, or one of a bag a trade does
    /// not take from, is a shop that cannot be made; an item that is no permit has its own code; and the permit itself is not
    /// one of the things for sale. Nothing is opened and the permit stays.
    /// </summary>
    [TestMethod]
    public async Task AShopNeedsAPermitToOpen()
    {
        using var market = new Market();

        var owner = market.Join(gold: 10);
        var cloth = market.Put(owner, 5, Cloth, 3);
        var permit = market.PutPermit(owner);

        Assert.AreEqual(TradeCodes.ShopItemRefused, await OpenRefusedAsync(market, owner, OpenShop(StorageGroup.Common, 7, cloth)), "Nothing in the slot.");
        Assert.AreEqual(TradeCodes.ShopItemRefused, await OpenRefusedAsync(market, owner, OpenShop(StorageGroup.Cube, 0, cloth)), "A bag a trade does not take from.");
        Assert.AreEqual(TradeCodes.NotShopPermit, await OpenRefusedAsync(market, owner, OpenShop(cloth, cloth)), "An item that is no permit.");
        Assert.AreEqual(TradeCodes.ShopItemRefused, await OpenRefusedAsync(market, owner, OpenShop(permit, permit)), "The permit is not for sale.");

        Assert.IsNull(market.Shops.ShopOf(owner.Entity));
        Assert.AreEqual(PrivateShops.Closed, market.District.Ecs.Get<ShopPrivateComponent>(owner.Entity).Type);
        Assert.AreEqual((short)1, market.BagsOf(owner).At(StorageGroup.Common, permit.Slot)?.Count, "The permit stays.");
    }

    /// <summary>
    /// A shop uses up one permit, and only when it opens: a shop that is refused leaves the permit alone, and a player who has
    /// a shop is refused a second with the permit still in its bag. The last permit leaves the bag.
    /// </summary>
    [TestMethod]
    public async Task AShopUsesUpOnePermitWhenItOpens()
    {
        using var market = new Market();

        var owner = market.Join(gold: 10);
        var cloth = market.Put(owner, 5, Cloth, 3);
        var bound = market.Put(owner, 6, Cloth, 1);
        var permit = market.PutPermit(owner, count: 2);

        bound.BindState = ItemBindState.Bound;

        short Left() => market.BagsOf(owner).At(StorageGroup.Common, permit.Slot)!.Count;

        Assert.AreEqual(TradeCodes.ShopItemRefused, await OpenRefusedAsync(market, owner, OpenShop(permit, bound)));
        Assert.AreEqual((short)2, Left(), "A refused shop uses up nothing.");

        await market.Send(owner, OpenShop(permit, cloth));

        Assert.IsNotNull(market.Shops.ShopOf(owner.Entity));
        Assert.AreEqual((short)1, Left(), "One permit is used up.");

        Assert.AreEqual(TradeCodes.ShopSelling, await OpenRefusedAsync(market, owner, OpenShop(permit, cloth)), "A player has one shop.");
        Assert.AreEqual((short)1, Left());

        var keeper = market.Join(gold: 10);
        var goods = market.Put(keeper, 5, Cloth, 1);
        var single = market.PutPermit(keeper);

        await market.Send(keeper, OpenShop(single, goods));

        Assert.IsNotNull(market.Shops.ShopOf(keeper.Entity));
        Assert.IsNull(market.BagsOf(keeper).At(StorageGroup.Common, single.Slot), "The last permit leaves the bag.");
    }
}
