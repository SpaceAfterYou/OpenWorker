using System.Buffers.Binary;
using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.Extensions.Options;
using OpenWorker.Channel;
using OpenWorker.Extensions;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.ItemSetup;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Enums;
using OpenWorker.Hotspot.Handler;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Requests;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Server.Common;
using OpenWorker.Server.Common.Services;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The quick slots the client sets: what a person may put into them, and how a request that asks for more is answered.
/// </summary>
[TestClass]
public sealed class QuickSlotsTest
{
    // Two levels of one card give one effect; the third card gives another.
    private const int Card = 381000101;
    private const int SameEffect = 381000102;
    private const int Other = 382020101;
    private const int NotInBook = 382020102;
    private const int Potion = 300000001;
    private const int Missing = 300000002;

    private sealed class Items(World world, InventoryService inventory, QuickSlots slots, HandlerExecutor errors)
        : ItemServiceBase(world, inventory, null!, null!, slots, errors)
    {
        protected override void WornChanged(Entity player, ItemMoveBtResponse notice)
        {
        }

        protected override void ItemUsed(Entity player, ItemUseBtResponse notice)
        {
        }
    }

    private sealed class Field : IItemField
    {
        public bool InMaze { get; set; }

        public ItemPlace PlaceOf(Entity player) => new(InMaze, true, true, false, false);

        public bool GiveBuff(Entity player, int buff) => false;

        public List<int> Taken { get; } = [];

        public void TakeBuff(Entity player, int buff) => Taken.Add(buff);
    }

    /// <summary>
    /// A person with the three cards of the book and a potion in its bag, which taking a card apart gives back.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        private int _told;

        public DistrictHarness District { get; } = new();

        public RecordingConnection Connection { get; } = new();

        public InventoryService Inventory { get; }

        public QuickSlots Slots { get; }

        public Field Place { get; } = new();

        public AkashicService Akashic { get; }

        public Items Handler { get; }

        public Inventory Bag { get; } = new(1);

        public Entity Player { get; }

        /// <param name="effectTable">Whether the server has the table of the effects of the cards.</param>
        public Rig(bool effectTable = true)
        {
            var catalog = new ItemCatalog(
                new ReadOnlyCollection<ItemRow>([TestRows.Build<ItemRow>(("Id", Potion)), TestRows.Build<ItemRow>(("Id", Missing))]),
                new ReadOnlyCollection<ItemClassifyRow>([]),
                new([]),
                new([]));

            var cards = new ReadOnlyCollection<AkashicRecordsRow>(
            [
                TestRows.Build<AkashicRecordsRow>(("Id", Card), ("Position", (short)1), ("Disassemble", 1), ("Buff", 1)),
                TestRows.Build<AkashicRecordsRow>(("Id", SameEffect), ("Position", (short)2), ("Disassemble", 1), ("Buff", 2)),
                TestRows.Build<AkashicRecordsRow>(("Id", Other), ("Position", (short)3), ("Disassemble", 1), ("Buff", 3)),
                TestRows.Build<AkashicRecordsRow>(("Id", NotInBook), ("Position", (short)4), ("Disassemble", 1))
            ]);

            Inventory = new InventoryService(District.Ecs, catalog, new LocalItemSerials());
            Slots = new QuickSlots(
                Inventory,
                cards,
                new ReadOnlyCollection<AkashicEffectRow>(effectTable ? [new(Card, 1), new(SameEffect, 1), new(Other, 2), new(NotInBook, 3)] : []),
                Place);
            Akashic = new AkashicService(
                Inventory,
                cards,
                new ReadOnlyCollection<AkashicMakeRow>([]),
                new ReadOnlyCollection<AkashicDisassembleRow>([TestRows.Build<AkashicDisassembleRow>(("Id", 1), ("Item", Potion))]),
                new ItemSetupAnswers(District.Ecs),
                Slots);
            Handler = new Items(District.Ecs, Inventory, Slots, District.Errors);

            Bag.Add(StorageGroup.Common, 8);
            Bag.Place(StorageGroup.Common, 0, new ItemInstance { Serial = 1, Item = Potion, Count = 5 });
            Bag.AkashicRecords.Records.AddRange(
            [
                new AkashicRecord { Card = Card, Position = 1 },
                new AkashicRecord { Card = SameEffect, Position = 2 },
                new AkashicRecord { Card = Other, Position = 3 }
            ]);

            Player = District.Ecs.Create(new ServerSessionComponent(Connection), new InventoryComponent(Bag), new CurrencyComponent());
        }

        public async ValueTask SetCardsAsync(params int[] cards)
        {
            await Handler.OnHandleAsync(Context, new ItemUpdateQuickslotCardRequest(Reader(cards)));
        }

        public async ValueTask SetItemsAsync(params int[] items)
        {
            await Handler.OnHandleAsync(Context, new ItemUpdateQuickslotItemRequest(Reader(items)));
        }

        /// <summary>
        /// The next frames the client is told, once they have come.
        /// </summary>
        public async ValueTask<PlayerFrame[]> NextAsync(int count)
        {
            await MetricAssertions.UntilAsync(() => Connection.Frames.Length >= _told + count, "The frames are told.");

            var next = Connection.Frames[_told..(_told + count)].Select(PlayerFrame.Open).ToArray();

            _told += count;

            return next;
        }

        /// <summary>
        /// Every frame the client is told from now on, once the one that ends the answer to a request has come.
        /// </summary>
        public async ValueTask<PlayerFrame[]> UntilAsync(GroupOpcode group, byte command)
        {
            await MetricAssertions.UntilAsync(() => Connection.Frames.Select(PlayerFrame.Open).Skip(_told).Any(e => e.Is(group, command)), "The answer is told.");

            var next = Connection.Frames.Select(PlayerFrame.Open).Skip(_told).ToArray();

            _told += next.Length;

            return next;
        }

        public int Faults => District.Ecs.TryGet(Player, out HandlerErrorsComponent errors) ? errors.Count : 0;

        public void Dispose() => District.Dispose();

        private ServiceHandleContext Context => new(Player, CancellationToken.None);

        public static BinaryReader Reader(int[] values)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);

            foreach (var value in values)
            {
                writer.Write(value);
            }

            writer.Flush();
            stream.Position = 0;

            return new BinaryReader(stream);
        }
    }

    /// <summary>
    /// A card stays in a slot when the book holds it; one the book does not hold leaves its slot empty; two cards of one effect
    /// change nothing; a card the tables do not know changes nothing and is told apart from them, wherever it stands.
    /// </summary>
    [TestMethod]
    public void ACardIsKeptWhenTheBookHoldsItAndItsEffectIsInOneSlot()
    {
        using var rig = new Rig();

        Assert.AreEqual(QuickSlotUpdate.Stored, rig.Slots.SetCards(rig.Player, [Card, 0, Other, 0, 0]));
        CollectionAssert.AreEqual(new[] { Card, 0, Other, 0, 0 }, rig.Bag.QuickSlotCards);

        Assert.AreEqual(QuickSlotUpdate.Stored, rig.Slots.SetCards(rig.Player, [0, NotInBook, SameEffect, 0, 0]));
        CollectionAssert.AreEqual(new[] { 0, 0, SameEffect, 0, 0 }, rig.Bag.QuickSlotCards, "What the book does not hold is left out, the rest is kept");

        var kept = rig.Bag.QuickSlotCards;

        Assert.AreEqual(QuickSlotUpdate.Overlap, rig.Slots.SetCards(rig.Player, [Card, SameEffect, 0, 0, 0]), "Two cards of one effect");
        Assert.AreEqual(QuickSlotUpdate.Overlap, rig.Slots.SetCards(rig.Player, [Card, 0, 0, 0, Card]), "The same card twice");
        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetCards(rig.Player, [Card, 0, 0, 12345, 0]), "No card of the tables");
        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetCards(rig.Player, [Card, SameEffect, 0, 12345, 0]), "No card of the tables after two of one effect");
        Assert.AreSame(kept, rig.Bag.QuickSlotCards, "A request that is not kept changes nothing");
    }

    /// <summary>
    /// Without the server's table of the effects every card is its own effect: two levels of one card are both kept, and only
    /// the same card twice is one effect.
    /// </summary>
    [TestMethod]
    public void WithoutTheTableOfTheEffectsEveryCardIsItsOwnEffect()
    {
        using var rig = new Rig(effectTable: false);

        Assert.AreEqual(QuickSlotUpdate.Stored, rig.Slots.SetCards(rig.Player, [Card, SameEffect, Other, 0, 0]));
        CollectionAssert.AreEqual(new[] { Card, SameEffect, Other, 0, 0 }, rig.Bag.QuickSlotCards);

        var kept = rig.Bag.QuickSlotCards;

        Assert.AreEqual(QuickSlotUpdate.Overlap, rig.Slots.SetCards(rig.Player, [Card, 0, 0, 0, Card]));
        Assert.AreSame(kept, rig.Bag.QuickSlotCards);
    }

    /// <summary>
    /// An item stays in a slot when the bags hold it; an item the person has none of leaves its slot empty; an item the tables do
    /// not know changes nothing.
    /// </summary>
    [TestMethod]
    public void AnItemIsKeptWhenTheBagsHoldIt()
    {
        using var rig = new Rig();

        Assert.AreEqual(QuickSlotUpdate.Stored, rig.Slots.SetItems(rig.Player, [Potion, Potion]));
        CollectionAssert.AreEqual(new[] { Potion, Potion }, rig.Bag.QuickSlotItems);

        Assert.AreEqual(QuickSlotUpdate.Emptied, rig.Slots.SetItems(rig.Player, [Missing, Potion]));
        CollectionAssert.AreEqual(new[] { 0, Potion }, rig.Bag.QuickSlotItems);

        var kept = rig.Bag.QuickSlotItems;

        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetItems(rig.Player, [Potion, -7]), "No item of the tables");
        Assert.AreSame(kept, rig.Bag.QuickSlotItems, "A refused request changes nothing");
    }

    /// <summary>
    /// The client is always shown the slots as they are kept, with its own message first when a change did not go through as
    /// asked. A card the book has lost is no failure, two cards of one effect are told but not held against the client, and
    /// only a card or an item the tables do not know counts against the budget of the session.
    /// </summary>
    [TestMethod]
    public async Task ARequestThatDoesNotGoThroughAsAskedIsToldAndOnlyAnUnknownValueCounts()
    {
        using var rig = new Rig();

        await rig.SetCardsAsync(Card, 0, 0, 0, 0);

        var stored = (await rig.NextAsync(1)).Single();

        Assert.IsTrue(stored.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickSlotCard));
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(stored.Body));
        Assert.AreEqual(0, rig.Faults);

        await rig.SetCardsAsync(Card, NotInBook, 0, 0, 0);

        var left = (await rig.NextAsync(1)).Single();

        Assert.IsTrue(left.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickSlotCard), "A card out of the book comes with no message");
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(left.Body));
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(left.Body.AsSpan(4)), "Its slot is shown empty");
        Assert.AreEqual(0, rig.Faults);

        await rig.SetItemsAsync(Missing, 0);

        var emptied = await rig.NextAsync(2);

        Assert.IsTrue(emptied[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickslotItem | 0x80)));
        Assert.AreEqual(QuickSlots.UpdateFailed, BinaryPrimitives.ReadUInt16LittleEndian(emptied[0].Body));
        Assert.IsTrue(emptied[1].Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickslotItem));
        CollectionAssert.AreEqual(new byte[8], emptied[1].Body, "The slot the person has nothing for is shown empty");
        Assert.AreEqual(0, rig.Faults, "An item used up in the meantime is no fault");

        await rig.SetCardsAsync(Card, SameEffect, 0, 0, 0);

        var overlap = await rig.NextAsync(2);

        Assert.IsTrue(overlap[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickSlotCard | 0x80)));
        Assert.AreEqual(QuickSlots.UpdateFailed, BinaryPrimitives.ReadUInt16LittleEndian(overlap[0].Body));
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(overlap[1].Body), "The slots the client is shown are the ones kept");
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(overlap[1].Body.AsSpan(4)));
        Assert.AreEqual(0, rig.Faults, "A client with no table of the effects sends two cards of one effect in good faith");

        await rig.SetCardsAsync(Card, 0, 12345, 0, 0);

        var unknown = await rig.NextAsync(2);

        Assert.IsTrue(unknown[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickSlotCard | 0x80)));
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(unknown[1].Body));
        Assert.AreEqual(1, rig.Faults, "No card of the tables is what no client sends");
    }

    /// <summary>
    /// A card taken out of the book leaves the quick slots that held it, and the client is told its slots before it is told the
    /// card is out; a card no slot held tells nothing of the kind.
    /// </summary>
    [TestMethod]
    public async Task ACardTakenApartLeavesItsQuickSlotsAndTheClientIsToldTheSlotsFirst()
    {
        using var rig = new Rig();

        await rig.SetCardsAsync(Card, 0, Other, 0, 0);
        await rig.NextAsync(1);

        var before = rig.Bag.QuickSlotCards;

        rig.Akashic.Disassemble(rig.Player, Card);

        var told = await rig.UntilAsync(GroupOpcode.ItemSetup, (byte)ItemSetupOpcode.AkashicDisassemble);
        var slots = Array.FindIndex(told, e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickSlotCard));
        var created = Array.FindIndex(told, e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.Create));

        CollectionAssert.AreEqual(new[] { 0, 0, Other, 0, 0 }, rig.Bag.QuickSlotCards, "Only the slot of the card is emptied");
        Assert.AreNotSame(before, rig.Bag.QuickSlotCards, "The slots are replaced, for what reads them follows the array");
        Assert.IsTrue(slots >= 0 && slots < created, "The client is told its slots before it is told the card is out");
        CollectionAssert.AreEqual(rig.Bag.QuickSlotCards, Enumerable.Range(0, 5).Select(e => BinaryPrimitives.ReadInt32LittleEndian(told[slots].Body.AsSpan(4 * e))).ToArray());

        var kept = rig.Bag.QuickSlotCards;

        rig.Akashic.Disassemble(rig.Player, SameEffect);

        var plain = await rig.UntilAsync(GroupOpcode.ItemSetup, (byte)ItemSetupOpcode.AkashicDisassemble);

        Assert.IsFalse(plain.Any(e => e.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickSlotCard)), "No slot held the card");
        Assert.AreSame(kept, rig.Bag.QuickSlotCards);
    }

    /// <summary>
    /// A card whose slot gets something else takes its buff with it, also when it only moves to another slot or is taken
    /// apart; a slot that keeps its card, and a request that changes nothing, take no buff.
    /// </summary>
    [TestMethod]
    public async Task ACardThatLeavesItsSlotTakesItsBuffWithIt()
    {
        using var rig = new Rig();

        await rig.SetCardsAsync(Card, 0, Other, 0, 0);
        await rig.SetCardsAsync(Card, 0, Other, 0, 0);
        await rig.SetCardsAsync(SameEffect, Card, 0, 0, 0);

        Assert.IsEmpty(rig.Place.Taken, "Empty slots, unchanged slots and two cards of one effect take nothing");

        await rig.SetCardsAsync(0, Card, Other, 0, 0);

        CollectionAssert.AreEqual(new[] { 1 }, rig.Place.Taken, "The card moved to another slot");

        rig.Akashic.Disassemble(rig.Player, Other);

        CollectionAssert.AreEqual(new[] { 1, 3 }, rig.Place.Taken, "The card left the book");
    }

    /// <summary>
    /// In a maze only a game master sets its cards: the request of anyone else gets no answer and changes nothing, while its items
    /// are set as everywhere; in a city everybody sets its cards.
    /// </summary>
    [TestMethod]
    public async Task OnlyAGameMasterSetsItsCardsInAMaze()
    {
        using var rig = new Rig();

        var place = new Field();
        var items = new ItemService(rig.District.Ecs, rig.Inventory, null!, null!, null!, rig.Slots, rig.District.Errors, place,
            new CommandAccess(rig.District.Ecs, Options.Create(new CommandOptions())));
        var context = new ServiceHandleContext(rig.Player, CancellationToken.None);

        await items.OnHandleAsync(context, new ItemUpdateQuickslotCardRequest(Rig.Reader([Card, 0, 0, 0, 0])));

        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian((await rig.NextAsync(1)).Single().Body), "A city lets everybody set its cards");

        place.InMaze = true;

        await items.OnHandleAsync(context, new ItemUpdateQuickslotCardRequest(Rig.Reader([Other, 0, 0, 0, 0])));
        await items.OnHandleAsync(context, new ItemUpdateQuickslotItemRequest(Rig.Reader([Potion, 0])));

        var told = (await rig.NextAsync(1)).Single();

        Assert.IsTrue(told.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickslotItem), "The request of a card gets no answer, the one of an item does");
        CollectionAssert.AreEqual(new[] { Card, 0, 0, 0, 0 }, rig.Bag.QuickSlotCards);
        Assert.AreEqual(0, rig.Faults, "A request the original drops is no fault");

        rig.District.Ecs.Add(rig.Player, new AccessComponent(AccessLevel.GameMaster));

        await items.OnHandleAsync(context, new ItemUpdateQuickslotCardRequest(Rig.Reader([Other, 0, 0, 0, 0])));

        Assert.AreEqual(Other, BinaryPrimitives.ReadInt32LittleEndian((await rig.NextAsync(1)).Single().Body), "A game master sets its cards in a maze");
    }

    /// <summary>
    /// A person with no inventory is not left waiting: it is told that its quick slots did not change.
    /// </summary>
    [TestMethod]
    public async Task APersonWithoutAnInventoryIsToldItsQuickSlotsDidNotChange()
    {
        using var rig = new Rig();

        var bare = rig.District.Ecs.Create(new ServerSessionComponent(rig.Connection));

        await rig.Handler.OnHandleAsync(new ServiceHandleContext(bare, CancellationToken.None), new ItemUpdateQuickslotCardRequest(Rig.Reader([Card, 0, 0, 0, 0])));
        await rig.Handler.OnHandleAsync(new ServiceHandleContext(bare, CancellationToken.None), new ItemUpdateQuickslotItemRequest(Rig.Reader([Potion, 0])));

        var told = await rig.NextAsync(2);

        Assert.IsTrue(told[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickSlotCard | 0x80)));
        Assert.IsTrue(told[1].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickslotItem | 0x80)));
        Assert.AreEqual(QuickSlots.UpdateFailed, BinaryPrimitives.ReadUInt16LittleEndian(told[1].Body));
    }
}
