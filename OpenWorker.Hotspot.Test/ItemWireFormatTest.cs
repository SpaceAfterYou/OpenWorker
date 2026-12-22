using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Hotspot.Modules.Items.Extensions;
using OpenWorker.Hotspot.Modules.Items.Requests;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.ItemSetup.Requests;
using OpenWorker.Hotspot.Modules.ItemSetup.Responses;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Shop.Types;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The sizes of what the client reads for sockets, broaches and the answers of the inventory.
/// </summary>
[TestClass]
public sealed class ItemWireFormatTest
{
    private static byte[] ToBytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        write(writer);
        writer.Flush();

        return stream.ToArray();
    }

    [TestMethod]
    public void TheAnswerToTheUseOfAnItemIsTheItemAndWhatItGaveAsTheClientReadsIt()
    {
        var answer = new ItemUseResponse
        {
            Item = 16909060,
            Gain = new ItemUseGainValue
            {
                Experience = 1, Gold = 2, BattlePoint = 3, Ether = 4, Title = 5, SecondTitle = 6, Helper = 7,
                Items = [new ItemUseGainItem { Item = 168496141, Count = 258 }]
            }
        };

        var bytes = WireBytes.Of(answer);

        // The item, seven numbers of four bytes, then the count of items as one byte and each item as four bytes and two.
        Assert.HasCount(4 + 7 * 4 + 1 + 4 + 2, bytes);
        CollectionAssert.AreEqual(new byte[] { 4, 3, 2, 1 }, bytes[..4]);
        CollectionAssert.AreEqual(new byte[] { 1, 0, 0, 0, 2, 0, 0, 0 }, bytes[4..12], "Experience, then gold");
        CollectionAssert.AreEqual(new byte[] { 7, 0, 0, 0, 1, 0x0D, 0x0C, 0x0B, 0x0A, 0x02, 0x01 }, bytes[28..]);
    }

    [TestMethod]
    public void TheMotionOfAnItemIsTheActorTheItemAndTheSlotAndTheLimitsOfADayAreTheirCountedList()
    {
        var motion = WireBytes.Of(new ItemUseBtResponse { Actor = 1, Item = 2, Slot = 3 });

        CollectionAssert.AreEqual(new byte[] { 1, 0, 0, 0, 2, 0, 0, 0, 3, 0 }, motion);

        var list = WireBytes.Of(new ItemUseInfoListResponse
        {
            UpdatedAt = 5,
            List = [new ItemUseInfoValue { Type = 12, Count = 2, UsedAt = 9 }]
        });

        // When it was updated, the count of entries as one byte, then the kind, how often and when each was used.
        Assert.HasCount(8 + 1 + 4 + 1 + 8, list);
        Assert.AreEqual(5, list[0]);
        Assert.AreEqual(1, list[8]);
        Assert.AreEqual(12, list[9]);
        Assert.AreEqual(2, list[13]);
        Assert.AreEqual(9, list[14]);
    }

    [TestMethod]
    public void TheAppearanceWindowIsTheListOfWhatIsOwnedAndTheLookOfAnActorAsTheClientReadsThem()
    {
        var list = WireBytes.Of(new ItemAppearanceLoadResponse
        {
            List = [new CashAppearanceValue { Appearance = 0x0102, EndsAt = 0x0A }, new CashAppearanceValue { Appearance = 7, EndsAt = 0 }]
        });

        // The count as one byte, then each appearance as two bytes and the end time as eight.
        CollectionAssert.AreEqual(
            ToBytes(w =>
            {
                w.Write((byte)2);
                w.Write((ushort)0x0102);
                w.Write(0x0AL);
                w.Write((ushort)7);
                w.Write(0L);
            }),
            list);

        var look = WireBytes.Of(new ItemAppearanceEquipResponse { Actor = 0x01020304, HairStyle = 1, HairColor = 2, EyeColor = 3, SkinColor = 0x0405 });

        CollectionAssert.AreEqual(new byte[] { 4, 3, 2, 1, 1, 0, 2, 0, 3, 0, 5, 4 }, look);

        var picked = new MemoryStream(new byte[] { 1, 0, 2, 0, 3, 0, 5, 4 });
        var request = new ItemAppearanceEquipRequest(new BinaryReader(picked));

        Assert.AreEqual(((ushort)1, (ushort)2, (ushort)3, (ushort)0x0405), (request.HairStyle, request.HairColor, request.EyeColor, request.SkinColor));
        Assert.AreEqual(picked.Length, picked.Position, "the request is the four slots and nothing more");
    }

    [TestMethod]
    public void SocketListHasOneByteCountAndTheSerialOfTheGear()
    {
        var socket = new ST_SOCKET_DATA
        {
            biEquipSerial = new SerialValue(0x0102030405060708),
            dwSocketID = 9,
            bySocketPos = 2,
            stExtendOption = Enumerable.Range(0, 5).Select(_ => new ItemOption(1, 2)).ToList()
        };

        var bytes = WireBytes.Of(new ItemSocketLoadResponse { Sockets = [socket] });

        Assert.HasCount(1 + 8 + 4 + 1 + 5 * 6, bytes);
        Assert.AreEqual(1, bytes[0]);
        Assert.AreEqual(0x08, bytes[1]);
    }

    [TestMethod]
    public void BroachListHasOneByteCountAndFifteenItems()
    {
        var broach = new ST_ITEM_BROACH
        {
            biSerial = new SerialValue(5),
            dwItemID = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray()
        };

        var bytes = WireBytes.Of(new ItemBroachLoadResponse { Broaches = [broach] });

        Assert.HasCount(1 + 8 + 15 * 4, bytes);
        Assert.AreEqual(1, bytes[0]);
    }

    [TestMethod]
    public void TheUpdateListsAreTheLoadListsUnderTheirOwnCommands()
    {
        var socket = new ST_SOCKET_DATA
        {
            biEquipSerial = new SerialValue(0x0102),
            dwSocketID = 9,
            bySocketPos = 2,
            stExtendOption = Enumerable.Range(0, 5).Select(_ => new ItemOption(1, 2)).ToList()
        };

        var broach = new ST_ITEM_BROACH
        {
            biSerial = new SerialValue(5),
            dwItemID = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray()
        };

        var sockets = new ItemSocketUpdateResponse { Sockets = [socket] };
        var broaches = new ItemBroachUpdateResponse { Broaches = [broach] };

        CollectionAssert.AreEqual(WireBytes.Of(new ItemSocketLoadResponse { Sockets = [socket] }), WireBytes.Of(sockets));
        CollectionAssert.AreEqual(WireBytes.Of(new ItemBroachLoadResponse { Broaches = [broach] }), WireBytes.Of(broaches));
        Assert.AreEqual(((byte)GroupOpcode.Item, (byte)ItemOpcode.SocketUpdate), (sockets.Opcode.Group, sockets.Opcode.Command));
        Assert.AreEqual(((byte)GroupOpcode.Item, (byte)ItemOpcode.BroachUpdate), (broaches.Opcode.Group, broaches.Opcode.Command));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 1, 0, 0, 0, 0, 0, 0, 9, 0, 0, 0, 2 }, WireBytes.Of(sockets)[..14]);
    }

    /// <summary>
    /// The client reads the count of a list of gems or broaches as a signed byte and takes nothing from a message that
    /// counts more than 127; a load clears what it holds. A person with more is told the first 127 in the load and the rest
    /// in updates, which add, and no message goes out that the writer would refuse.
    /// </summary>
    [TestMethod]
    public void AWholeLoadOfGemsAndBroachesGoesInMessagesTheClientTakesWhateverTheirNumber()
    {
        const int Items = 300;

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(7, "gems");

        var bag = new Inventory(7);

        bag.Add(StorageGroup.Common, Items);

        for (var i = 0; i < Items; i++)
        {
            var item = new ItemInstance { Serial = 1_000 + i, Item = 1, Count = 1 };

            item.SetSocket(0, new ItemSocket(9, new ItemOption[ItemModuleDefines.OptionCount]));
            item.Broaches = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray();
            bag.Place(StorageGroup.Common, i, item);
        }

        server.World.Add(player.Entity, new InventoryComponent(bag));

        var service = new InventoryService(server.World, new ItemCatalog(new([]), new([]), new([]), new([])), new LocalItemSerials());

        server.Run(() =>
        {
            service.TellGemLoad(player.Entity);

            return Task.CompletedTask;
        });

        var told = player.Read().Where(e => e.Group == (byte)GroupOpcode.Item).Select(e => (e.Command, (int)e.Content[0])).ToArray();

        CollectionAssert.AreEqual(
            new[]
            {
                ((byte)ItemOpcode.SocketLoad, 127), ((byte)ItemOpcode.SocketUpdate, 127), ((byte)ItemOpcode.SocketUpdate, 46),
                ((byte)ItemOpcode.BroachLoad, 127), ((byte)ItemOpcode.BroachUpdate, 127), ((byte)ItemOpcode.BroachUpdate, 46)
            },
            told,
            "the load first, so that what follows is added to it");
    }

    [TestMethod]
    public void APersonWithoutGemsIsStillToldTheLoadSoThatTheClientDropsWhatItKept()
    {
        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(7, "nogems");

        server.World.Add(player.Entity, new InventoryComponent(new Inventory(7)));

        var service = new InventoryService(server.World, new ItemCatalog(new([]), new([]), new([]), new([])), new LocalItemSerials());

        server.Run(() =>
        {
            service.TellGemLoad(player.Entity);

            return Task.CompletedTask;
        });

        var told = player.Read().Where(e => e.Group == (byte)GroupOpcode.Item).Select(e => (e.Command, Convert.ToHexString(e.Content))).ToArray();

        CollectionAssert.AreEqual(new[] { ((byte)ItemOpcode.SocketLoad, "00"), ((byte)ItemOpcode.BroachLoad, "00") }, told);
    }

    [TestMethod]
    public void BroachEquipAnswerIsOneBroachWithoutCount()
    {
        var broach = new ST_ITEM_BROACH
        {
            biSerial = new SerialValue(0x0102030405060708),
            dwItemID = Enumerable.Repeat(-1, ST_ITEM_BROACH.ItemCount).ToArray()
        };

        var bytes = WireBytes.Of(new ItemSetupBroachEquipResponse { Broach = broach });

        Assert.HasCount(8 + 15 * 4, bytes);
        Assert.AreEqual(0x08, bytes[0]);
        Assert.AreEqual(-1, BitConverter.ToInt32(bytes, 8));
    }

    [TestMethod]
    public void LineUpEntryHasTheSizeTheClientReads()
    {
        var response = new ItemLineUpResponse { Entries = [new ItemLineUpEntry(StorageGroup.Common, 3, 77, 5)] };

        var bytes = WireBytes.Of(response);

        Assert.HasCount(2 + 1 + 2 + 8 + 2, bytes);
        Assert.AreEqual(1, bytes[0]);
    }

    [TestMethod]
    public void QuickSlotsHaveTheNumbersTheClientReads()
    {
        Assert.HasCount(8 * 4, WireBytes.Of(new ItemLoadQuickslotResponse { Cards = [1], Items = [2] }));
        Assert.HasCount(5 * 4, WireBytes.Of(new ItemUpdateQuickslotCardResponse { Cards = [1, 2, 3, 4, 5] }));
        Assert.HasCount(2 * 4, WireBytes.Of(new ItemUpdateQuickslotItemResponse { Items = [1, 2] }));
    }

    [TestMethod]
    public void BankAnswerListsItemsLikeTheBags()
    {
        Assert.HasCount(4, WireBytes.Of(new ItemBankInfoResponse { List = [] }));
        Assert.HasCount(4, WireBytes.Of(new ItemUpdateResponse { List = [] }));
    }

    [TestMethod]
    public void MazeRewardWindowPutsEachFieldWhereTheClientReadsIt()
    {
        var bytes = WireBytes.Of(new MazeRewardInfoResponse { Rank = 5, ClearTime = 3661, TotalCombo = 7, PlayGold = 9, CashItem = 1234, CashItemCount = 2 });

        // A byte, two numbers, the time as a short, eight numbers, three pairs of an item and its count, and a byte.
        Assert.HasCount(1 + 4 + 4 + 2 + 8 * 4 + 3 * (4 + 2) + 1, bytes);
        Assert.AreEqual(5, bytes[0]);

        // The client splits the short into hours, minutes and seconds, and offers the keys when the item and the count of
        // the second pair are both above zero: the reward was in the wrong places before.
        Assert.AreEqual(3661, BitConverter.ToUInt16(bytes, 9));
        Assert.AreEqual(7, BitConverter.ToInt32(bytes, 11));
        Assert.AreEqual(9, BitConverter.ToInt32(bytes, 19));
        Assert.AreEqual(1234, BitConverter.ToInt32(bytes, 49));
        Assert.AreEqual(2, BitConverter.ToInt16(bytes, 53));
    }

    [TestMethod]
    public void MazeRewardGroupListsEachMember()
    {
        var bytes = WireBytes.Of(new MazeRewardPartyInfoResponse { Members = [new MazeRewardPartyMember(1, 5, 7, "Haru", 100)] });

        Assert.AreEqual(1, bytes[0]);
        Assert.AreEqual(1, bytes[1]);
        Assert.AreEqual(5, bytes[2]);
        Assert.AreEqual(7, BitConverter.ToInt32(bytes, 3));
        Assert.AreEqual(100, BitConverter.ToInt32(bytes, bytes.Length - 4));
    }

    [TestMethod]
    public void MakeRequestNamesTheSlotOfTheFirstMaterialAfterTheRecipe()
    {
        byte[] bytes = [7, 0, 0, 0, 0x2D, 0x5F, 0x9E, 0x06, (byte)StorageGroup.Common, 12, 0];

        var reader = new PacketReader(bytes);
        var request = ItemSetupMakeRequest.Read(ref reader);

        Assert.AreEqual(0, reader.Remaining);
        Assert.AreEqual(7, request.Npc);
        Assert.AreEqual(111042349, request.MakeIndex);
        Assert.AreEqual(StorageGroup.Common, request.Material.Storage);
        Assert.AreEqual(12, request.Material.Slot);
    }

    [TestMethod]
    public void EvolutionRequestReadsTheItemInTheLayoutTheServerWritesIt()
    {
        var item = new ItemValue
        {
            Item = 113000030,
            Serial = new SerialValue(0x0102030405060708),
            Count = 1,
            BindState = ItemBindState.Bound,
            OptionList = Enumerable.Range(1, 5).Select(e => new ItemOption((short)e, e * 10)).ToList(),
            Upgrade = 9,
            Endurance = 80,
            SocketActiveCount = 2,
            DueTo = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            UpgradeCount = 3,
            UpgradeLimit = 4,
            Flag = 2,
            Exp = 1234,
            BroachState = "000000000000000",
            RestoreCount = 5,
            SealCount = 6
        };

        var bytes = ToBytes(writer =>
        {
            writer.Write(7);
            writer.Write((byte)StorageGroup.Common);
            writer.Write((short)12);
            WireBridge.Write(writer, item);
        });

        var reader = new PacketReader(bytes);
        var request = ItemSetupEvolutionRequest.Read(ref reader);

        Assert.AreEqual(0, reader.Remaining);
        Assert.AreEqual(7, request.Npc);
        Assert.AreEqual(12, request.Target.Slot);
        Assert.AreEqual(item.Serial.Number, request.Item.Serial.Number);
        Assert.AreEqual(50, request.Item.OptionList[4].Option);
        Assert.AreEqual(item.DueTo, request.Item.DueTo);
        Assert.AreEqual(item.BroachState, request.Item.BroachState);
        Assert.AreEqual(6, request.Item.SealCount);
    }
}
