using System.Buffers.Binary;
using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Channel;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Requests;
using OpenWorker.Hotspot.Modules.Items.Responses;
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
        : ItemServiceBase(world, inventory, null!, null, slots, errors)
    {
        protected override void WornChanged(Entity player, ItemMoveBtResponse notice)
        {
        }

        protected override void ItemUsed(Entity player, ItemUseBtResponse notice)
        {
        }
    }

    /// <summary>
    /// A person with the three cards of the book and a potion in its bag.
    /// </summary>
    private sealed class Rig : IDisposable
    {
        public DistrictHarness District { get; } = new();

        public RecordingConnection Connection { get; } = new();

        public InventoryService Inventory { get; }

        public QuickSlots Slots { get; }

        public Items Handler { get; }

        public Inventory Bag { get; } = new(1);

        public Entity Player { get; }

        public Rig()
        {
            var catalog = new ItemCatalog(
                new ReadOnlyCollection<ItemRow>([TestRows.Build<ItemRow>(("Id", Potion)), TestRows.Build<ItemRow>(("Id", Missing))]),
                new ReadOnlyCollection<ItemClassifyRow>([]),
                new([]),
                new([]));

            Inventory = new InventoryService(District.Ecs, catalog, new LocalItemSerials());
            Slots = new QuickSlots(
                Inventory,
                new ReadOnlyCollection<AkashicRecordsRow>(
                [
                    TestRows.Build<AkashicRecordsRow>(("Id", Card), ("Position", (short)1)),
                    TestRows.Build<AkashicRecordsRow>(("Id", SameEffect), ("Position", (short)2)),
                    TestRows.Build<AkashicRecordsRow>(("Id", Other), ("Position", (short)3)),
                    TestRows.Build<AkashicRecordsRow>(("Id", NotInBook), ("Position", (short)4))
                ]),
                new ReadOnlyCollection<AkashicEffectRow>([new(Card, 1), new(SameEffect, 1), new(Other, 2), new(NotInBook, 3)]));
            Handler = new Items(District.Ecs, Inventory, Slots, District.Errors);

            Bag.Add(StorageGroup.Common, 8);
            Bag.Place(StorageGroup.Common, 0, new ItemInstance { Serial = 1, Item = Potion, Count = 5 });
            Bag.AkashicRecords.Records.AddRange(
            [
                new AkashicRecord { Card = Card, Position = 1 },
                new AkashicRecord { Card = SameEffect, Position = 2 },
                new AkashicRecord { Card = Other, Position = 3 }
            ]);

            Player = District.Ecs.Create(new ServerSessionComponent(Connection), new InventoryComponent(Bag));
        }

        public async ValueTask SetCardsAsync(params int[] cards)
        {
            await Handler.OnHandleAsync(Context, new ItemUpdateQuickslotCardRequest(Reader(cards)));
        }

        public async ValueTask SetItemsAsync(params int[] items)
        {
            await Handler.OnHandleAsync(Context, new ItemUpdateQuickslotItemRequest(Reader(items)));
        }

        public PlayerFrame[] Told() => [.. Connection.Frames.Select(PlayerFrame.Open)];

        public int Faults => District.Ecs.TryGet(Player, out HandlerErrorsComponent errors) ? errors.Count : 0;

        public void Dispose() => District.Dispose();

        private ServiceHandleContext Context => new(Player, CancellationToken.None);

        private static BinaryReader Reader(int[] values)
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
    /// A card stays in a slot when the book holds it; one the book does not hold leaves its slot empty; a card the tables do not
    /// know, or two cards of one effect, change nothing.
    /// </summary>
    [TestMethod]
    public void ACardIsKeptWhenTheBookHoldsItAndItsEffectIsInOneSlot()
    {
        using var rig = new Rig();

        Assert.AreEqual(QuickSlotUpdate.Stored, rig.Slots.SetCards(rig.Player, [Card, 0, Other, 0, 0]));
        CollectionAssert.AreEqual(new[] { Card, 0, Other, 0, 0 }, rig.Bag.QuickSlotCards);

        Assert.AreEqual(QuickSlotUpdate.Emptied, rig.Slots.SetCards(rig.Player, [0, NotInBook, SameEffect, 0, 0]));
        CollectionAssert.AreEqual(new[] { 0, 0, SameEffect, 0, 0 }, rig.Bag.QuickSlotCards, "What the book does not hold is left out, the rest is kept");

        var kept = rig.Bag.QuickSlotCards;

        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetCards(rig.Player, [Card, 0, 0, 12345, 0]), "No card of the tables");
        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetCards(rig.Player, [Card, SameEffect, 0, 0, 0]), "Two cards of one effect");
        Assert.AreEqual(QuickSlotUpdate.Refused, rig.Slots.SetCards(rig.Player, [Card, 0, 0, 0, Card]), "The same card twice");
        Assert.AreSame(kept, rig.Bag.QuickSlotCards, "A refused request changes nothing");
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
    /// The client is shown the slots as they are kept: a request that did not go through as asked comes with the client's own
    /// message first, and one that asks for what no client sends counts against the budget of the session.
    /// </summary>
    [TestMethod]
    public async Task ARequestThatDoesNotGoThroughAsAskedIsToldAndOnlyAnImpossibleOneCounts()
    {
        using var rig = new Rig();

        await rig.SetCardsAsync(Card, 0, 0, 0, 0);
        await MetricAssertions.UntilAsync(() => rig.Told().Length >= 1, "The slots are told.");

        var stored = rig.Told().Single();

        Assert.IsTrue(stored.Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickSlotCard));
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(stored.Body));
        Assert.AreEqual(0, rig.Faults);

        await rig.SetItemsAsync(Missing, 0);
        await MetricAssertions.UntilAsync(() => rig.Told().Length >= 3, "The item slots are told with the message.");

        var emptied = rig.Told()[1..];

        Assert.IsTrue(emptied[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickslotItem | 0x80)));
        Assert.AreEqual(QuickSlots.UpdateFailed, BinaryPrimitives.ReadUInt16LittleEndian(emptied[0].Body));
        Assert.IsTrue(emptied[1].Is(GroupOpcode.Item, (byte)ItemOpcode.UpdateQuickslotItem));
        CollectionAssert.AreEqual(new byte[8], emptied[1].Body, "The slot the person has nothing for is shown empty");
        Assert.AreEqual(0, rig.Faults, "An item used up in the meantime is no fault");

        await rig.SetCardsAsync(Card, SameEffect, 0, 0, 0);
        await MetricAssertions.UntilAsync(() => rig.Told().Length >= 5, "The refusal is told with the slots as they are.");

        var refused = rig.Told()[3..];

        Assert.IsTrue(refused[0].Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.UpdateQuickSlotCard | 0x80)));
        Assert.AreEqual(QuickSlots.UpdateFailed, BinaryPrimitives.ReadUInt16LittleEndian(refused[0].Body));
        Assert.AreEqual(Card, BinaryPrimitives.ReadInt32LittleEndian(refused[1].Body), "The slots the client is shown are the ones kept");
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(refused[1].Body.AsSpan(4)));
        Assert.AreEqual(1, rig.Faults);
    }
}
