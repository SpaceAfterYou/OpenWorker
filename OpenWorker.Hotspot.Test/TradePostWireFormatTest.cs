using System.Globalization;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.Gameplay.Modules.Post;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Extensions;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Post.Requests;
using OpenWorker.Hotspot.Modules.Post.Responses;
using OpenWorker.Hotspot.Modules.Post.Types;
using OpenWorker.Hotspot.Modules.Trade.Requests;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

[TestClass]
public sealed class TradePostWireFormatTest
{
    private const int ItemSize = 4 + 8 + 2 + 1 + 5 * (2 + 4) + 3 + 8 + 3 + 4 + (2 + 15) + 2;

    private static ItemValue CreateItem()
    {
        return new ItemValue
        {
            OptionList = Enumerable.Range(0, 5).Select(_ => new ItemOption(0, 0)).ToList(),
            BroachState = "000000000000000"
        };
    }

    private static byte[] ToBytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        write(writer);
        writer.Flush();

        return stream.ToArray();
    }

    [TestMethod]
    public void ItemHasClientSize()
    {
        Assert.HasCount(ItemSize, ToBytes(writer => WireBridge.Write(writer, CreateItem())));
    }

    [TestMethod]
    [DataRow("", DisplayName = "No state is written as the default one")]
    [DataRow("000000000000000", DisplayName = "The default state")]
    [DataRow("1", DisplayName = "A short state")]
    public void BroachStateFitsWhatTheClientAccepts(string state)
    {
        var item = CreateItem();

        var bytes = ToBytes(writer => WireBridge.Write(writer, new ItemValue { OptionList = item.OptionList, BroachState = state }));

        // The client takes between one and fifteen characters here and has no room for a terminator.
        var length = BitConverter.ToInt16(bytes, ItemSize - 2 - 15 - 2);

        Assert.IsGreaterThanOrEqualTo(1, length);
        Assert.IsLessThanOrEqualTo(15, length);
        Assert.AreEqual(bytes.Length, ItemSize - 15 + length);
    }

    [TestMethod]
    public void SocketStartsWithEquipSerial()
    {
        var bytes = WireBytes.Of(new ItemSocketValue
        {
            EquipSerial = 0x0102030405060708,
            Socket = 0x11121314,
            Position = 0x21,
            Options = Enumerable.Range(0, 5).Select(_ => new ItemOption(0, 0)).ToList()
        });

        Assert.HasCount(8 + 4 + 1 + 5 * 6, bytes);
        Assert.AreEqual(0x08, bytes[0]);
        Assert.AreEqual(0x14, bytes[8]);
        Assert.AreEqual(0x21, bytes[12]);
    }

    [TestMethod]
    public void BroachHasFifteenItems()
    {
        var bytes = WireBytes.Of(new ItemBroachValue { Serial = 1, Items = new int[15] });

        Assert.HasCount(8 + 15 * 4, bytes);
    }

    [TestMethod]
    public void SocketAndBroachListsUseOneByteCount()
    {
        var sockets = ToBytes(writer => writer.Write(Array.Empty<ItemSocketValue>()));
        var broaches = ToBytes(writer => writer.Write(Array.Empty<ItemBroachValue>()));

        Assert.HasCount(1, sockets);
        Assert.HasCount(1, broaches);
    }

    [TestMethod]
    public void PostListsUseClientCountWidth()
    {
        // The count, then the flag.
        var posts = WireBytes.Of(new PostRecvListResponse { Values = [], Flag = 0 });
        var accountPosts = WireBytes.Of(new PostAccountListResponse { Values = [], Flag = 0 });

        Assert.HasCount(1 + 1, posts);
        Assert.HasCount(2 + 1, accountPosts);
    }

    [TestMethod]
    public void PostValueRoundTrips()
    {
        var bytes = WireBytes.Of(new PostValue
        {
            Serial = 1,
            Character = new PostCharacterValue { Character = 2, Class = 3, Name = "Name" },
            Title = "Title",
            Message = "Message",
            Money = 4,
            Items = Enumerable.Range(0, 5).Select(_ => CreateItem()).ToArray(),
            RegisteredTime = 5,
            Flag = 6,
            Type = 7,
            SubType = 8,
            RemainTime = 9,
            Event = 10,
            Sockets = [],
            Broaches = []
        });

        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream);

        var value = new PostValue(reader);

        Assert.AreEqual(stream.Length, stream.Position);
        Assert.AreEqual(1, value.Serial);
        Assert.AreEqual("Name", value.Character.Name);
        Assert.AreEqual("Title", value.Title);
        Assert.AreEqual("Message", value.Message);
        Assert.AreEqual(10, value.Event);
    }

    [TestMethod]
    public void TradeUpdateItemRequestMatchesClient()
    {
        using var stream = new MemoryStream([0x02, 0x03, 0x05, 0x00]);
        using var reader = new BinaryReader(stream);

        var request = new TradeUpdateItemRequest(reader);

        Assert.AreEqual(stream.Length, stream.Position);
        Assert.AreEqual(0x02, request.UpdateType);
        Assert.AreEqual((StorageGroup)0x03, request.Slot.Storage);
        Assert.AreEqual(5, request.Slot.Slot);
    }

    [TestMethod]
    public void PostRecvDelRequestMatchesClient()
    {
        using var stream = new MemoryStream(ToBytes(writer =>
        {
            writer.Write(7);
            writer.Write(8L);
            writer.Write((byte)9);
        }));
        using var reader = new BinaryReader(stream);

        var request = new PostRecvDelRequest(reader);

        Assert.AreEqual(stream.Length, stream.Position);
        Assert.AreEqual(7, request.Npc);
        Assert.AreEqual(8, request.Serial);
        Assert.AreEqual(9, request.State);
    }

    [TestMethod]
    public void AListGoesInPagesOfTenAndOnlyTheLastSaysItIsWhole()
    {
        string Pages(int letters) => string.Join(" ", PostLetters.Pages(Enumerable.Range(0, letters).ToArray()).Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Letters.Length}:{e.Last}")));

        Assert.AreEqual("0:1", Pages(0));
        Assert.AreEqual("10:0 0:1", Pages(10), "a full last page is followed by an empty one");
        Assert.AreEqual("10:0 10:0 10:0 10:0 10:0 0:1", Pages(PostLimits.MaxLetters));
        Assert.AreEqual("10:0 3:1", Pages(13));
    }

    [TestMethod]
    public void AnAccountLetterCarriesItsEndWhereTheClientReadsIt()
    {
        var end = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        var letter = new PostPersistent
        {
            Id = 1234,
            Kind = PostKind.Account,
            ReceiverAccountId = 31,
            SenderName = "SoulWorker",
            Title = "T",
            Body = "M",
            Money = 7,
            MainType = 4,
            SubType = 9,
            State = PostState.Read,
            CreatedAt = end - PostLimits.Lifetime,
            ExpiresAt = end
        };

        var bytes = WireBytes.Of(PostLetters.Account(letter));

        // Serial, account, title and text (a length of 2 x 1 + 1 each), gold, five items; then the times, the flag, the
        // sender (a length in bytes the client takes from 1 to 43), the main and the sub type.
        var times = 8 + 4 + (2 + 3) + (2 + 3) + 8 + 5 * ItemSize;
        var name = times + 8 + 8 + 1;

        Assert.HasCount(name + 2 + 21 + 1 + 1, bytes);
        Assert.AreEqual(31, BitConverter.ToInt32(bytes, 8));
        Assert.AreEqual(7, BitConverter.ToInt64(bytes, times - 5 * ItemSize - 8));
        Assert.AreEqual(new DateTimeOffset(end - PostLimits.Lifetime).ToUnixTimeSeconds(), BitConverter.ToInt64(bytes, times));
        Assert.AreEqual(new DateTimeOffset(end).ToUnixTimeSeconds(), BitConverter.ToInt64(bytes, times + 8), "the end, in Unix seconds");
        Assert.AreEqual((byte)PostState.Read, bytes[times + 16]);
        Assert.AreEqual(21, BitConverter.ToInt16(bytes, name));
        Assert.AreEqual(4, bytes[^2]);
        Assert.AreEqual(9, bytes[^1]);
    }

    /// <summary>
    /// The client shows the gems of an item of a letter by matching the lists at the end of the letter to its items by serial,
    /// so every item needs a serial of its own and the lists name it. What was taken is not listed.
    /// </summary>
    [TestMethod]
    public void TheGemsAndBroachesOfALettersItemsAreListedUnderTheSerialOfTheirItem()
    {
        var end = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

        PostPersistent Letter(long id) => new()
        {
            Id = id,
            Kind = PostKind.Person,
            SenderName = "sender",
            Title = "T",
            Body = "M",
            CreatedAt = end - PostLimits.Lifetime,
            ExpiresAt = end,
            Items =
            [
                new PostItemPersistent
                {
                    Item = 11, Count = 1,
                    Sockets = [0, 9],
                    SocketOptionType = [0, 0, 0, 0, 0, 4, 0, 0, 0, 0],
                    SocketOptionValue = [0, 0, 0, 0, 0, 90, 0, 0, 0, 0],
                    Broaches = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray()
                },
                new PostItemPersistent { Item = 12, Count = 1 },
                new PostItemPersistent { Item = 13, Count = 1, Sockets = [7], SocketOptionType = [0, 0, 0, 0, 0], SocketOptionValue = [0, 0, 0, 0, 0] }
            ]
        };

        var letter = PostLetters.Received(Letter(1234));
        var serials = letter.Items.Take(3).Select(e => e.Serial.Number).ToArray();

        Assert.HasCount(3, serials.Distinct().Where(e => e != 0));
        Assert.AreEqual(0, letter.Items[3].Serial.Number, "an empty place has no item");
        Assert.AreNotEqual(serials[0], PostLetters.Received(Letter(1235)).Items[0].Serial.Number, "the same place of another letter is another item");

        Assert.HasCount(2, letter.Sockets);
        Assert.AreEqual((serials[0], 9, (byte)1), (letter.Sockets[0].EquipSerial, letter.Sockets[0].Socket, letter.Sockets[0].Position));
        Assert.AreEqual(new ItemOption(4, 90), letter.Sockets[0].Options[0]);
        Assert.AreEqual((serials[2], 7, (byte)0), (letter.Sockets[1].EquipSerial, letter.Sockets[1].Socket, letter.Sockets[1].Position));

        Assert.HasCount(1, letter.Broaches);
        Assert.AreEqual(serials[0], letter.Broaches[0].Serial);
        CollectionAssert.AreEqual(Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray(), letter.Broaches[0].Items);

        var taken = Letter(1234);

        taken.State = PostState.Received;

        var after = PostLetters.Received(taken);

        Assert.IsEmpty(after.Sockets);
        Assert.IsEmpty(after.Broaches);
    }

    [TestMethod]
    public void PostReceiptResponseUsesClientLayout()
    {
        var bytes = WireBytes.Of(new PostReceiptResponse { Serial = 1, PostFlag = 2, RemainTime = 3 });

        Assert.HasCount(8 + 1 + 8, bytes);
        Assert.AreEqual(2, bytes[8]);
        Assert.AreEqual(3, bytes[9]);
    }
}
