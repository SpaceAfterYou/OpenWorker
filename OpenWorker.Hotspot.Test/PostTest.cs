using System.Collections.ObjectModel;
using System.Text;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.DistrictServer.Services;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Post;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Post;
using OpenWorker.Hotspot.Modules.Post.Requests;
using OpenWorker.Hotspot.Modules.Post.Types;
using OpenWorker.Persistence;
using OpenWorker.Res.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The letters against a real Postgres: the store, and the handlers of the district over it. Each run migrates a database
/// of its own and drops it after. Set OPENWORKER_TEST_POSTGRES to a connection string without a database.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PostTest
{
    private const string Variable = "OPENWORKER_TEST_POSTGRES";

    private static IDbContextFactory<PersistenceContext> Factory { get; set; } = null!;

    private static string Connection { get; set; } = null!;

    private static ServiceProvider? Services { get; set; }

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext _)
    {
        var connection = Environment.GetEnvironmentVariable(Variable);

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive($"{Variable} is not set.");
        }

        var database = "openworker_test_" + Guid.NewGuid().ToString("N");

        Connection = connection + ";Database=" + database;

        Services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(connection + ";Database=" + database)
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

    private static PostDraft Draft(int sender, string senderName, string receiverName, long money, params PostItemPersistent[] items)
    {
        return new PostDraft(sender, senderName, (byte)Hero.Haru, receiverName, "Title", "Body", money, 100, items);
    }

    [TestMethod]
    public async Task ALetterReachesItsReceiverWhatItCarriesIsTakenOnceAndItIsNotDeletedWithIt()
    {
        var store = new PostStore(Factory);

        var (_, sender) = await CreatePersonAsync("postfrom");
        var (_, receiver) = await CreatePersonAsync("postto");

        var sword = new PostItemPersistent { Item = 111000001, Count = 1, Upgrade = 7 };

        // The name is found whatever its case.
        var sent = await store.SendAsync(Draft(sender, "postfrom", "PostTo", 500, sword));

        Assert.AreEqual(PostSendOutcome.Sent, sent.Outcome);
        Assert.AreEqual(1, sent.Unread);

        var serial = sent.Letter!.Id;
        var box = await store.ListReceivedAsync(receiver, saved: false);

        Assert.AreEqual(serial, box.Single().Id);
        Assert.AreEqual(7, box.Single().Items.Single().Upgrade, "the item travels with what was done to it");
        Assert.AreEqual(serial, (await store.ListSentAsync(sender)).Single().Id);

        // What it carries is not deleted with it.
        Assert.AreEqual(PostDeleteOutcome.HasAttachments, await store.DeleteReceivedAsync(serial, receiver));

        // Somebody else cannot take it; the receiver takes it once.
        Assert.IsNull(await store.ClaimAsync(serial, sender));
        Assert.AreEqual(500, (await store.ClaimAsync(serial, receiver))?.Money);
        Assert.IsNull(await store.ClaimAsync(serial, receiver), "what a letter carries is taken once");

        // A claim the game could not honour is put back and can be made again.
        await store.ReleaseAsync(serial);

        Assert.IsNotNull(await store.ClaimAsync(serial, receiver));

        // Now the receiver deletes it; the sender lists it until they delete it too, and then it is gone.
        Assert.AreEqual(PostDeleteOutcome.Deleted, await store.DeleteReceivedAsync(serial, receiver));
        Assert.IsEmpty(await store.ListReceivedAsync(receiver, saved: false));
        Assert.HasCount(1, await store.ListSentAsync(sender));
        Assert.AreEqual(PostDeleteOutcome.Deleted, await store.DeleteSentAsync(serial, sender));

        await using var database = await Factory.CreateDbContextAsync();

        Assert.IsFalse(await database.Posts.AnyAsync(e => e.Id == serial), "a letter neither side keeps is gone");
    }

    // An item that does not stack, the only row of the item table of the test.
    private const int Sword = 900_000_001;

    /// <summary>
    /// A row of the item table with nothing but its key: an item that lives in the common bag and does not stack.
    /// </summary>
    private static ItemCatalog Catalog()
    {
        var bytes = new byte[1024];

        BitConverter.TryWriteBytes(bytes, Sword);

        var row = new ItemRow(new BinaryReader(new MemoryStream(bytes)));

        return new ItemCatalog(new ReadOnlyCollection<ItemRow>([row]), new([]), new([]), new([]));
    }

    private static void Text(BinaryWriter writer, string value)
    {
        writer.Write((short)(2 * value.Length + 1));
        writer.Write(Encoding.Unicode.GetBytes(value));
        writer.Write((byte)0);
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

    private static BinaryReader Serial(long serial) => Body(w =>
    {
        w.Write(0);
        w.Write(serial);
    });

    [TestMethod]
    public async Task ALetterWithGoldAndAnItemIsSentListedReadAndTakenOnceThroughTheHandlers()
    {
        var (_, from) = await CreatePersonAsync("sender");
        var (toAccount, to) = await CreatePersonAsync("receiver");

        var catalog = Catalog();
        var community = new MemoryCommunity();

        using var server = new TestServer(community);
        using var sender = server.Join(from, "sender");
        using var receiver = server.Join(to, "receiver");

        var inventory = new InventoryService(server.World, catalog, new LocalItemSerials());
        var factory = new InventoryFactory(catalog, new([]), new LocalItemSerials());

        var service = new PostService(server.World, new PostStore(Factory), inventory, server.Network, TestPersonFlush.Written,
            TestAppearances.None(server.World), NullLogger<PostService>.Instance);

        foreach (var (player, account) in new[] { (sender, 1), (receiver, toAccount) })
        {
            var person = new PersonPersistent
            {
                Id = player.Person, Name = player.Name, Hero = Hero.Lily,
                DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
                EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
                Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
                Account = null!, Gate = null!
            };

            server.World.Add(player.Entity, new InventoryComponent(factory.CreateNew(person)), new CurrencyComponent { Gold = 1_000 },
                new ClaimsComponent(account, 0));
        }

        var bag = server.World.Get<InventoryComponent>(sender.Entity).Value!;

        var sword = new ItemInstance { Serial = 77, Item = Sword, Count = 1, Upgrade = 7 };

        sword.SetSocket(1, new ItemSocket(Sword, Enumerable.Range(0, ItemModuleDefines.OptionCount).Select(_ => new ItemOption(4, 9)).ToArray()));
        sword.Broaches = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray();

        bag.Place(StorageGroup.Common, 3, sword);

        void Handle(TestPlayer player, Func<ServiceHandleContext, ValueTask> handle) =>
            server.Run(async () => await handle(new ServiceHandleContext(player.Entity, CancellationToken.None)));

        // The sender writes to the receiver, with 300 gold and the sword.
        Handle(sender, c => service.OnHandleAsync(c, new PostSendRequest(Body(w =>
        {
            w.Write(0);
            Text(w, "receiver");
            Text(w, "Hello");
            Text(w, "A sword for you.");
            w.Write(300L);

            for (var i = 0; i < PostModuleDefines.ItemCount; i++)
            {
                w.Write((byte)(i == 0 ? StorageGroup.Common : StorageGroup.None));
                w.Write((short)(i == 0 ? 3 : -1));
                w.Write((short)(i == 0 ? 1 : 0));
            }
        }))));

        Assert.IsNull(bag.At(StorageGroup.Common, 3), "the sword left with the letter");
        Assert.AreEqual(1_000 - 300 - PostLetters.Postage, server.World.Get<CurrencyComponent>(sender.Entity).Gold);

        var sent = sender.Read().Single(e => e.Group == (byte)GroupOpcode.Post);

        Assert.AreEqual((byte)PostOpcode.Send, sent.Command);
        Assert.AreEqual(0, BitConverter.ToInt32(sent.Content), "the letter went");

        // The receiver is told and finds it in the box.
        var told = receiver.Read().Single();

        Assert.AreEqual((byte)PostOpcode.Recv, told.Command);

        Handle(receiver, c => service.OnHandleAsync(c, new PostRecvListRequest(Body(w => w.Write(0)))));

        var list = receiver.Read().Single();
        using var reader = new BinaryReader(new MemoryStream(list.Content));

        Assert.AreEqual((byte)PostOpcode.RecvList, list.Command);
        Assert.AreEqual(1, reader.ReadByte());

        var letter = new PostValue(reader);

        Assert.AreEqual("sender", letter.Character.Name);
        Assert.AreEqual(300, letter.Money);
        Assert.AreEqual(Sword, letter.Items[0].Item);

        // The window shows the gem and the broaches of the sword: the lists name the serial the letter gives the sword.
        Assert.AreNotEqual(0, letter.Items[0].Serial.Number);
        Assert.AreEqual(letter.Items[0].Serial.Number, letter.Sockets.Single().EquipSerial);
        Assert.AreEqual((byte)1, letter.Sockets.Single().Position);
        Assert.AreEqual(letter.Items[0].Serial.Number, letter.Broaches.Single().Serial);

        // The client compares the end with the date the server gave it, and takes a letter whose end has passed off its list.
        Assert.IsLessThan(60, Math.Abs(letter.RemainTime - DateTimeOffset.UtcNow.Add(PostLimits.Lifetime).ToUnixTimeSeconds()),
            "the end goes as a moment in Unix seconds");

        Handle(receiver, c => service.OnHandleAsync(c, new PostReadRequest(Serial(letter.Serial))));

        Assert.AreEqual((byte)PostOpcode.Read, receiver.Read().Single().Command);

        // Taking it gives the gold and the sword as it was sent; taking it again gives nothing.
        Handle(receiver, c => service.OnHandleAsync(c, new PostReceiptRequest(Serial(letter.Serial))));
        Handle(receiver, c => service.OnHandleAsync(c, new PostReceiptRequest(Serial(letter.Serial))));

        var swords = server.World.Get<InventoryComponent>(receiver.Entity).Value!.Items.Where(e => e.Item == Sword).ToList();

        Assert.AreEqual(7, swords.Single().Upgrade);
        Assert.AreNotEqual(77, swords.Single().Serial, "the receiver holds it under a serial of its own");
        Assert.AreEqual(1_300, server.World.Get<CurrencyComponent>(receiver.Entity).Gold);

        var received = receiver.Read();
        var answers = received.Where(e => e.Group == (byte)GroupOpcode.Post).ToList();

        Assert.AreEqual((byte)PostOpcode.Receipt, answers[0].Command);
        Assert.AreEqual((byte)PostOpcode.Receipt | 0x80, answers[1].Command, "the second time is refused");
        Assert.AreEqual(PostMessages.Deleted, BitConverter.ToUInt16(answers[1].Content));

        // The client keeps gems and broaches by serial: it is told them under the serial the sword got with the receiver.
        var gems = received.Single(e => e.Group == (byte)GroupOpcode.Item && e.Command == (byte)ItemOpcode.SocketUpdate);
        var broaches = received.Single(e => e.Group == (byte)GroupOpcode.Item && e.Command == (byte)ItemOpcode.BroachUpdate);

        Assert.AreEqual(swords.Single().Serial, BitConverter.ToInt64(gems.Content, 1));
        Assert.AreEqual(swords.Single().Serial, BitConverter.ToInt64(broaches.Content, 1));
    }

    /// <summary>
    /// An item given back to the box of the account keeps its gems and broaches: whoever takes the letter has them in the item,
    /// and the client is told them under the serial the item got.
    /// </summary>
    [TestMethod]
    public async Task AnItemTakenFromALetterOfTheAccountKeepsItsGemsAndBroaches()
    {
        var (account, person) = await CreatePersonAsync("gemtaker");
        var store = new PostStore(Factory);

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "gemtaker");

        var inventory = new InventoryService(server.World, Catalog(), new LocalItemSerials());
        var factory = new InventoryFactory(Catalog(), new([]), new LocalItemSerials());

        var service = new PostService(server.World, store, inventory, server.Network, TestPersonFlush.Written,
            TestAppearances.None(server.World), NullLogger<PostService>.Instance);

        var row = new PersonPersistent
        {
            Id = person, Name = "gemtaker", Hero = Hero.Lily,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
            Account = null!, Gate = null!
        };

        server.World.Add(player.Entity, new InventoryComponent(factory.CreateNew(row)), new CurrencyComponent(), new ClaimsComponent(account, 0));

        var options = Enumerable.Range(1, ItemModuleDefines.OptionCount).Select(e => new ItemOption((short)e, 10 * e)).ToArray();
        var broaches = Enumerable.Range(1, ST_ITEM_BROACH.ItemCount).ToArray();
        var sword = new ItemInstance { Serial = 91, Item = Sword, Count = 1, SocketActive = 3, Broaches = broaches };

        sword.SetSocket(2, new ItemSocket(Sword, options));

        var letter = await store.SendToAccountAsync(new PostAccountDraft(account, "gemtaker", "Title", "Body", 0, [PostLetters.Attach(sword, 1)]));

        server.Run(async () => await service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None),
            new PostAccountReceiptRequest(Serial(letter.Id))));

        var taken = server.World.Get<InventoryComponent>(player.Entity).Value!.Items.Single(e => e.Item == Sword);

        Assert.AreEqual(3, taken.SocketActive);
        Assert.IsTrue(taken.SocketAt(0).IsEmpty);
        Assert.AreEqual(Sword, taken.SocketAt(2).Gem);
        CollectionAssert.AreEqual(options, taken.SocketAt(2).Options);
        CollectionAssert.AreEqual(broaches, taken.Broaches);

        var told = player.Read();
        var gems = told.Single(e => e.Group == (byte)GroupOpcode.Item && e.Command == (byte)ItemOpcode.SocketUpdate);
        var worn = told.Single(e => e.Group == (byte)GroupOpcode.Item && e.Command == (byte)ItemOpcode.BroachUpdate);

        Assert.AreEqual(taken.Serial, BitConverter.ToInt64(gems.Content, 1));
        Assert.AreEqual(taken.Serial, BitConverter.ToInt64(worn.Content, 1));
        Assert.AreEqual((byte)PostOpcode.AccountReceipt, told.Single(e => e.Group == (byte)GroupOpcode.Post).Command);
    }

    /// <summary>
    /// An item the game writes into a letter by its number is made when the letter is taken: it has the options, sockets, binding
    /// and endurance any new item has. An item that was somebody's comes back as it was, even when it has none of them.
    /// </summary>
    [TestMethod]
    public async Task AnItemOfTheGameIsMadeWhenItsLetterIsTakenAndAnItemOfAPersonIsNot()
    {
        const int Kind = 1;
        const int Sockets = 1;

        var (account, person) = await CreatePersonAsync("geartaker");
        var store = new PostStore(Factory);
        var options = PlayerStatsTest.OptionRow();

        var catalog = new ItemCatalog(
            new([TestRows.Build<ItemRow>(("Id", Sword), ("Classify", Kind), ("Stack", (short)1), ("Option", options.Id), ("Socket", Sockets),
                ("Endurance", (byte)80), ("BindType", (byte)ItemBindType.OnPickUp))]),
            new([TestRows.Build<ItemClassifyRow>(("Id", Kind), ("ItemUseType", ItemUseType.ABILITY))]),
            new([]),
            new([]));

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "geartaker");

        var roller = new ItemOptionRoller(
            new([options]),
            new([TestRows.Build<SocketRow>(("Id", Sockets), ("MaxSockets", (byte)3), ("FixedSockets", (byte)2))]),
            roll: (low, _) => low);

        var inventory = new InventoryService(server.World, catalog, new LocalItemSerials(), options: roller);
        var factory = new InventoryFactory(catalog, new([]), new LocalItemSerials());

        var service = new PostService(server.World, store, inventory, server.Network, TestPersonFlush.Written,
            TestAppearances.None(server.World), NullLogger<PostService>.Instance);

        var row = new PersonPersistent
        {
            Id = person, Name = "geartaker", Hero = Hero.Lily,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
            Account = null!, Gate = null!
        };

        server.World.Add(player.Entity, new InventoryComponent(factory.CreateNew(row)), new CurrencyComponent(), new ClaimsComponent(account, 0));

        var plain = new ItemInstance { Serial = 91, Item = Sword, Count = 1, Endurance = 7 };

        var letter = await store.SendToAccountAsync(new PostAccountDraft(account, "game", "Title", "Body", 0,
            [PostLetters.New(Sword, 1), PostLetters.Attach(plain, 1)]));

        server.Run(async () => await service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None),
            new PostAccountReceiptRequest(Serial(letter.Id))));

        var taken = server.World.Get<InventoryComponent>(player.Entity).Value!.Items.Where(e => e.Item == Sword).OrderBy(e => e.Serial).ToArray();

        Assert.HasCount(2, taken);

        Assert.AreEqual(options.Min, taken[0].Options.Count(e => e.Type != 0), "the options are rolled");
        Assert.AreEqual(2, taken[0].SocketActive, "the sockets are open");
        Assert.AreEqual(ItemBindState.Bound, taken[0].BindState);
        Assert.AreEqual(80, taken[0].Endurance);

        Assert.IsTrue(taken[1].Options.All(e => e.Type == 0), "nothing is rolled for an item that was somebody's");
        Assert.AreEqual(0, taken[1].SocketActive);
        Assert.AreEqual(ItemBindState.Free, taken[1].BindState);
        Assert.AreEqual(7, taken[1].Endurance);
    }

    /// <summary>
    /// An item of an appearance is not kept in a bag: taking its letter gives the appearance and tells the client what it owns.
    /// A person who owns the appearance already is refused with the text for it, and the letter keeps what it carries.
    /// </summary>
    [TestMethod]
    public async Task TakingALetterWithAnItemOfAnAppearanceGivesTheAppearanceUnlessThePersonOwnsIt()
    {
        const int Hair = 839_110_001;
        const int HairKind = 190_101;
        const int Look = 1101;

        var (account, person) = await CreatePersonAsync("lookto");
        var store = new PostStore(Factory);

        var catalog = new ItemCatalog(
            new ReadOnlyCollection<ItemRow>([TestRows.Build<ItemRow>(("Id", Hair), ("Classify", HairKind), ("Model", Look), ("Stack", (short)1), ("UsePeriodValue", 120))]),
            new ReadOnlyCollection<ItemClassifyRow>([TestRows.Build<ItemClassifyRow>(("Id", HairKind), ("Group", (byte)19), ("StorageKind", (byte)12))]),
            new([]),
            new([]));

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "lookto");

        var inventory = new InventoryService(server.World, catalog, new LocalItemSerials());
        var factory = new InventoryFactory(catalog, new([]), new LocalItemSerials());

        var appearances = new AppearanceManager(
            server.World,
            new PersonStateStore(null!),
            new ReadOnlyCollection<AppearanceRow>([TestRows.Build<AppearanceRow>(("Id", Look))]),
            TimeProvider.System,
            null!);

        var service = new PostService(server.World, store, inventory, server.Network, TestPersonFlush.Written,
            appearances, NullLogger<PostService>.Instance);

        var row = new PersonPersistent
        {
            Id = person, Name = "lookto", Hero = Hero.Lily,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
            Account = null!, Gate = null!
        };

        server.World.Add(player.Entity, new InventoryComponent(factory.CreateNew(row)), new CurrencyComponent(), new ClaimsComponent(account, 0),
            new AppearanceComponent
            {
                HairStyle = new AppearanceComponentEntry { Shape = 1, Look = 0 },
                HairColor = new AppearanceComponentEntry { Shape = 2, Look = 0 },
                EyeColor = new AppearanceComponentEntry { Shape = 3, Look = 0 },
                SkinColor = new AppearanceComponentEntry { Shape = 4, Look = 0 }
            },
            new OwnedAppearanceComponent { Person = person, Book = new AppearanceBook() },
            new DirtyComponent(new PersonDirty(person)));

        PostItemPersistent[] items = [new() { Item = Hair, Count = 1, Endurance = 100 }];

        var first = await store.SendToPersonAsync(new PostPersonDraft(person, "game", "Title", "Body", 0, items, 1, 8));
        var second = await store.SendToPersonAsync(new PostPersonDraft(person, "game", "Title", "Body", 0, items, 1, 8));

        List<ReceivedFrame> Take(long serial)
        {
            server.Run(async () => await service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), new PostReceiptRequest(Serial(serial))));

            return player.Read();
        }

        var taken = Take(first.Id);

        CollectionAssert.AreEqual(
            new[] { ((byte)GroupOpcode.Item, (byte)ItemOpcode.AppearanceLoad), ((byte)GroupOpcode.Post, (byte)PostOpcode.Receipt) },
            taken.Select(e => (e.Group, e.Command)).ToArray(),
            "the client is told what it owns and then that the letter was taken; no item is created");
        Assert.AreEqual(Look, BitConverter.ToUInt16(taken[0].Content, 1));
        Assert.AreEqual(Look, server.World.Get<OwnedAppearanceComponent>(player.Entity).Book!.Owned.Single().Id);
        Assert.IsFalse(server.World.Get<InventoryComponent>(player.Entity).Value!.Items.Any(e => e.Item == Hair), "no bag holds the item");

        var refused = Take(second.Id).Single();

        Assert.AreEqual((byte)PostOpcode.Receipt | 0x80, refused.Command);
        Assert.AreEqual(PostMessages.AppearanceOwned, BitConverter.ToUInt16(refused.Content));
        Assert.IsNotNull(await store.ClaimAsync(second.Id, person), "the letter still carries it");
    }

    /// <summary>
    /// An item that is bound to its owner, or broken, does not go into a letter: the letter is refused with the text for it, the
    /// item stays in the bag and the sender pays nothing. A free item goes. (The rule is the one of the trade and the shops of
    /// players: <c>ItemBinding.HeldBack</c>.)
    /// </summary>
    [TestMethod]
    public async Task ABoundOrBrokenItemIsNotMailedAndAFreeOneIs()
    {
        var (_, from) = await CreatePersonAsync("bsender");
        var (toAccount, to) = await CreatePersonAsync("breceiver");

        using var server = new TestServer(new MemoryCommunity());
        using var sender = server.Join(from, "bsender");
        using var receiver = server.Join(to, "breceiver");

        var inventory = new InventoryService(server.World, Catalog(), new LocalItemSerials());
        var factory = new InventoryFactory(Catalog(), new([]), new LocalItemSerials());

        var service = new PostService(server.World, new PostStore(Factory), inventory, server.Network, TestPersonFlush.Written,
            TestAppearances.None(server.World), NullLogger<PostService>.Instance);

        foreach (var (player, account) in new[] { (sender, 1), (receiver, toAccount) })
        {
            var person = new PersonPersistent
            {
                Id = player.Person, Name = player.Name, Hero = Hero.Lily,
                DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
                EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
                Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
                Account = null!, Gate = null!
            };

            server.World.Add(player.Entity, new InventoryComponent(factory.CreateNew(person)), new CurrencyComponent { Gold = 1_000 },
                new ClaimsComponent(account, 0));
        }

        var bag = server.World.Get<InventoryComponent>(sender.Entity).Value!;

        bag.Place(StorageGroup.Common, 3, new ItemInstance { Serial = 71, Item = Sword, Count = 1, BindState = ItemBindState.BoundByBroach });
        bag.Place(StorageGroup.Common, 4, new ItemInstance { Serial = 72, Item = Sword, Count = 1, Flag = 2 });
        bag.Place(StorageGroup.Common, 5, new ItemInstance { Serial = 73, Item = Sword, Count = 1 });

        void Send(short slot) => server.Run(async () => await service.OnHandleAsync(
            new ServiceHandleContext(sender.Entity, CancellationToken.None),
            new PostSendRequest(Body(w =>
            {
                w.Write(0);
                Text(w, "breceiver");
                Text(w, "Hello");
                Text(w, "A sword.");
                w.Write(0L);

                for (var i = 0; i < PostModuleDefines.ItemCount; i++)
                {
                    w.Write((byte)(i == 0 ? StorageGroup.Common : StorageGroup.None));
                    w.Write((short)(i == 0 ? slot : -1));
                    w.Write((short)(i == 0 ? 1 : 0));
                }
            }))));

        Send(3);
        Send(4);

        Assert.IsNotNull(bag.At(StorageGroup.Common, 3), "the bound sword stayed");
        Assert.IsNotNull(bag.At(StorageGroup.Common, 4), "the broken sword stayed");
        Assert.AreEqual(1_000, server.World.Get<CurrencyComponent>(sender.Entity).Gold, "nothing was paid");

        var refusals = sender.Read().Where(e => e.Group == (byte)GroupOpcode.Post).ToList();

        Assert.HasCount(2, refusals);
        Assert.IsTrue(refusals.All(e => e.Command == (byte)PostOpcode.Send && BitConverter.ToInt32(e.Content) != 0), "both letters were refused");
        Assert.IsEmpty(receiver.Read().Where(e => e.Group == (byte)GroupOpcode.Post), "the receiver heard nothing");

        Send(5);

        Assert.IsNull(bag.At(StorageGroup.Common, 5), "the free sword went");
    }

    /// <summary>
    /// The gold and the items of a letter are written as gone from the sender before the letter is: when that write fails, the
    /// letter does not go, the sender has them back and is answered. A crash after the write can then only lose them, never
    /// leave them both with the sender and in the letter.
    /// </summary>
    [TestMethod]
    public async Task ALetterWhoseGoldAndItemsAreNotWrittenFirstDoesNotGo()
    {
        var (fromAccount, from) = await CreatePersonAsync("usender");
        await CreatePersonAsync("ureceiver");

        using var server = new TestServer(new MemoryCommunity());
        using var sender = server.Join(from, "usender");

        var inventory = new InventoryService(server.World, Catalog(), new LocalItemSerials());
        var factory = new InventoryFactory(Catalog(), new([]), new LocalItemSerials());
        var commit = new TestPersonFlush(false);

        var service = new PostService(server.World, new PostStore(Factory), inventory, server.Network, commit,
            TestAppearances.None(server.World), NullLogger<PostService>.Instance);

        var person = new PersonPersistent
        {
            Id = from, Name = "usender", Hero = Hero.Lily,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 0, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0,
            Account = null!, Gate = null!
        };

        server.World.Add(sender.Entity, new InventoryComponent(factory.CreateNew(person)), new CurrencyComponent { Gold = 1_000 },
            new ClaimsComponent(fromAccount, 0));

        var bag = server.World.Get<InventoryComponent>(sender.Entity).Value!;

        bag.Place(StorageGroup.Common, 3, new ItemInstance { Serial = 81, Item = Sword, Count = 1, Upgrade = 5 });

        server.Run(async () => await service.OnHandleAsync(
            new ServiceHandleContext(sender.Entity, CancellationToken.None),
            new PostSendRequest(Body(w =>
            {
                w.Write(0);
                Text(w, "ureceiver");
                Text(w, "Hello");
                Text(w, "A sword.");
                w.Write(300L);

                for (var i = 0; i < PostModuleDefines.ItemCount; i++)
                {
                    w.Write((byte)(i == 0 ? StorageGroup.Common : StorageGroup.None));
                    w.Write((short)(i == 0 ? 3 : -1));
                    w.Write((short)(i == 0 ? 1 : 0));
                }
            }))));

        Assert.AreEqual(1, commit.Calls, "what the letter carries was written first");
        Assert.AreEqual(1_000, server.World.Get<CurrencyComponent>(sender.Entity).Gold, "the gold came back");
        Assert.AreEqual(5, bag.Items.Single(e => e.Item == Sword).Upgrade, "the sword came back as it was");

        var answer = sender.Read().Single(e => e.Group == (byte)GroupOpcode.Post);

        Assert.AreEqual((byte)PostOpcode.Send, answer.Command);
        Assert.AreEqual(PostMessages.Deleted, BitConverter.ToInt32(answer.Content), "the sender is answered");

        await using var database = await Factory.CreateDbContextAsync();

        Assert.IsFalse(await database.Posts.AnyAsync(e => e.SenderId == from), "no letter was written");
    }

    /// <summary>
    /// A clock of its own for a test of letters whose time is up, set in a year of its own: the database is shared by the
    /// tests of the class, and a sweep at that time reaches no letter of a test with a later year.
    /// </summary>
    private static FakeTimeProvider Clock(int year) => new(new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero));

    /// <summary>
    /// Letters straight into the table, for a person or an account, sent at the time of the clock.
    /// </summary>
    private static async Task<List<long>> AddLettersAsync(TimeProvider clock, int count, int? person, int? account, PostState state = PostState.None)
    {
        await using var database = await Factory.CreateDbContextAsync();

        var now = clock.GetUtcNow().UtcDateTime;

        var letters = Enumerable.Range(0, count).Select(_ => new PostPersistent
        {
            Kind = person is null ? PostKind.Account : PostKind.Person,
            ReceiverId = person,
            ReceiverAccountId = person is null ? account : null,
            SenderName = "game",
            Title = "Title",
            Body = "Body",
            Money = 10,
            State = state,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now + PostLimits.Lifetime
        }).ToList();

        database.Posts.AddRange(letters);

        await database.SaveChangesAsync();

        return letters.Select(e => e.Id).ToList();
    }

    /// <summary>
    /// A letter whose time is up is gone for both sides with what it carries, whether the sweep has run or not: no list
    /// shows it, no count counts it and it cannot be taken. A letter its receiver keeps has no end.
    /// </summary>
    [TestMethod]
    public async Task ALetterWhoseTimeIsUpIsNotListedAndAKeptOneIs()
    {
        var clock = Clock(2001);
        var store = new PostStore(Factory, clock);

        var (_, sender) = await CreatePersonAsync("deadfrom");
        var (account, receiver) = await CreatePersonAsync("deadto");

        var dead = (await store.SendAsync(Draft(sender, "deadfrom", "deadto", 500))).Letter!.Id;
        var kept = (await store.SendAsync(Draft(sender, "deadfrom", "deadto", 500))).Letter!.Id;
        var shared = (await store.SendToAccountAsync(new PostAccountDraft(account, "game", "Title", "Body", 10, []))).Id;

        Assert.IsNotNull(await store.SaveAsync(kept, receiver));

        clock.Advance(PostLimits.Lifetime + TimeSpan.FromSeconds(1));

        Assert.IsEmpty(await store.ListReceivedAsync(receiver, saved: false));
        Assert.IsEmpty(await store.ListSentAsync(sender), "the sender lists it until its time is up");
        Assert.IsEmpty(await store.ListAccountAsync(account));
        Assert.AreEqual((0, 0), await store.CountUnreadAsync(receiver, account));
        Assert.IsNull(await store.ClaimAsync(dead, receiver), "what it carried is gone with it");
        Assert.IsNull(await store.ClaimAccountAsync(shared, account));

        var box = await store.ListReceivedAsync(receiver, saved: true);

        Assert.AreEqual(kept, box.Single().Id, "a kept letter stays");
        Assert.AreEqual(0, PostLetters.RemainTime(box.Single()), "and shows no end");
        Assert.IsNotNull(await store.ClaimAsync(kept, receiver));
    }

    /// <summary>
    /// The limit of a box counts the letters that live: a box full of letters whose time is up takes a new one.
    /// </summary>
    [TestMethod]
    public async Task ALetterWhoseTimeIsUpTakesNoRoomInTheBox()
    {
        var clock = Clock(2002);
        var store = new PostStore(Factory, clock);

        var (_, sender) = await CreatePersonAsync("fullfrom");
        var (_, receiver) = await CreatePersonAsync("fullto");

        await AddLettersAsync(clock, PostLimits.MaxLetters, receiver, null);

        Assert.AreEqual(PostSendOutcome.Full, (await store.SendAsync(Draft(sender, "fullfrom", "fullto", 0))).Outcome);

        clock.Advance(PostLimits.Lifetime + TimeSpan.FromSeconds(1));

        Assert.AreEqual(PostSendOutcome.Sent, (await store.SendAsync(Draft(sender, "fullfrom", "fullto", 0))).Outcome);
    }

    /// <summary>
    /// The sweep deletes the letters whose time is up, of persons and of accounts, and nothing else: a letter that still
    /// lives and one its receiver keeps stay.
    /// </summary>
    [TestMethod]
    public async Task TheSweepDeletesTheLettersWhoseTimeIsUpAndNothingElse()
    {
        var clock = Clock(2003);
        var store = new PostStore(Factory, clock);

        var (account, receiver) = await CreatePersonAsync("sweepto");

        // What the tests before this one left to the sweep goes first.
        await store.SweepAsync(int.MaxValue);

        var dead = await AddLettersAsync(clock, 3, receiver, null);
        dead.AddRange(await AddLettersAsync(clock, 2, null, account));

        var kept = await AddLettersAsync(clock, 1, receiver, null, PostState.Saved);

        clock.Advance(TimeSpan.FromDays(10));

        var live = await AddLettersAsync(clock, 1, receiver, null);

        clock.Advance(PostLimits.Lifetime - TimeSpan.FromDays(5));

        var service = new PostSweepService(store, clock, NullLogger<PostSweepService>.Instance);

        Assert.AreEqual(dead.Count, await service.SweepAsync(CancellationToken.None));

        await using var database = await Factory.CreateDbContextAsync();

        var left = await database.Posts.Where(e => e.ReceiverId == receiver || e.ReceiverAccountId == account).Select(e => e.Id).ToListAsync();

        CollectionAssert.AreEquivalent(kept.Concat(live).ToList(), left);
    }

    /// <summary>
    /// Two servers that sweep at the same moment delete every letter once between them.
    /// </summary>
    [TestMethod]
    public async Task TwoSweepsAtOnceDeleteEachLetterOnce()
    {
        var clock = Clock(2004);

        var (account, receiver) = await CreatePersonAsync("twosweeps");

        await new PostStore(Factory, clock).SweepAsync(int.MaxValue);

        var dead = await AddLettersAsync(clock, 300, receiver, null);
        dead.AddRange(await AddLettersAsync(clock, 300, null, account));

        clock.Advance(PostLimits.Lifetime + TimeSpan.FromSeconds(1));

        var swept = await Task.WhenAll(
            Task.Run(() => new PostStore(Factory, clock).SweepAsync(dead.Count)),
            Task.Run(() => new PostStore(Factory, clock).SweepAsync(dead.Count)));

        Assert.AreEqual(dead.Count, swept.Sum(), "each letter went once");

        await using var database = await Factory.CreateDbContextAsync();

        Assert.IsFalse(await database.Posts.AnyAsync(e => dead.Contains(e.Id)));
    }

    /// <summary>
    /// A pending letter of the game is seen by nobody and not swept; two servers that deliver it at the same moment deliver it
    /// once, with the items made for it.
    /// </summary>
    [TestMethod]
    public async Task APendingLetterIsSeenByNobodyAndDeliveredOnce()
    {
        var clock = Clock(2005);
        var store = new PostStore(Factory, clock);

        var (account, _) = await CreatePersonAsync("pending");

        var pending = await store.SendPendingToAccountAsync(
            new PostAccountDraft(account, "game", "Title", "Body", 10, [new PostItemPersistent { Item = Sword, Count = 1 }], 4, 9));

        Assert.IsEmpty(await store.ListAccountAsync(account));
        Assert.AreEqual(0, (await store.CountUnreadAsync(0, account)).Account);
        Assert.IsNull(await store.ClaimAccountAsync(pending.Id, account));

        clock.Advance(PostLimits.Lifetime + TimeSpan.FromDays(1));
        await store.SweepAsync(int.MaxValue);

        Assert.AreEqual(pending.Id, (await store.ListPendingAsync(clock.GetUtcNow().UtcDateTime, 100)).Single(e => e.ReceiverAccountId == account).Id,
            "a pending letter is not swept");

        var made = new PostItemPersistent { Item = Sword, Count = 1, Endurance = 50 };

        var delivered = await Task.WhenAll(
            Task.Run(() => new PostStore(Factory, clock).DeliverPendingAsync(pending.Id, [made])),
            Task.Run(() => new PostStore(Factory, clock).DeliverPendingAsync(pending.Id, [made])));

        Assert.AreEqual(1, delivered.Count(e => e is not null), "one of them delivers it");

        var letter = (await store.ListAccountAsync(account)).Single();

        Assert.AreEqual(delivered.Single(e => e is not null)!.Id, letter.Id);
        Assert.AreEqual(50, letter.Items.Single().Endurance, "with the items made for it");
        Assert.AreEqual(clock.GetUtcNow().UtcDateTime + PostLimits.Lifetime, letter.ExpiresAt, "it lives from its delivery");
        Assert.IsFalse((await store.ListPendingAsync(DateTime.MaxValue, 100)).Any(e => e.ReceiverAccountId == account));
    }

    /// <summary>
    /// A letter of the game to a person has no sender and lies in the box of the person, not of its account: it is listed,
    /// counted and taken once, it cannot be sent back, and the sweep deletes it when its time is up.
    /// </summary>
    [TestMethod]
    public async Task ALetterOfTheGameToAPersonHasNoSenderAndLiesInItsBox()
    {
        var clock = Clock(2006);
        var store = new PostStore(Factory, clock);

        var (account, person) = await CreatePersonAsync("gameto");

        // What the tests before this one left to the sweep goes first.
        await store.SweepAsync(int.MaxValue);

        var letter = await store.SendToPersonAsync(new PostPersonDraft(person, "game", "Title", "Body", 10, [new PostItemPersistent { Item = Sword, Count = 1 }], 1, 12));

        Assert.AreEqual(PostKind.Person, letter.Kind);
        Assert.IsNull(letter.SenderId);
        Assert.AreEqual(person, letter.ReceiverId);
        Assert.IsNull(letter.ReceiverAccountId);
        Assert.AreEqual("gameto", letter.ReceiverName);

        Assert.AreEqual(letter.Id, (await store.ListReceivedAsync(person, saved: false)).Single().Id);
        Assert.IsEmpty(await store.ListAccountAsync(account));
        Assert.AreEqual((1, 0), await store.CountUnreadAsync(person, account));

        Assert.AreEqual(PostReturnOutcome.FromTheGame, (await store.SendBackAsync(letter.Id, person)).Outcome);
        Assert.IsNotNull(await store.ClaimAsync(letter.Id, person));
        Assert.IsNull(await store.ClaimAsync(letter.Id, person), "what it carries is taken once");

        clock.Advance(PostLimits.Lifetime + TimeSpan.FromSeconds(1));

        await using var database = await Factory.CreateDbContextAsync();

        Assert.IsTrue(await database.Posts.AnyAsync(e => e.Id == letter.Id), "it stays until the sweep");

        await store.SweepAsync(int.MaxValue);

        Assert.IsFalse(await database.Posts.AnyAsync(e => e.Id == letter.Id), "the sweep deletes it");
    }

    /// <summary>
    /// A pending letter of the game to a person is seen by nobody, not even its person, and delivered to the person.
    /// </summary>
    [TestMethod]
    public async Task APendingLetterOfTheGameToAPersonIsDeliveredToThePerson()
    {
        var clock = Clock(2007);
        var store = new PostStore(Factory, clock);

        var (account, person) = await CreatePersonAsync("pendingto");

        var pending = await store.SendPendingToPersonAsync(new PostPersonDraft(person, "game", "Title", "Body", 10, [new PostItemPersistent { Item = Sword, Count = 1 }], 1, 12));

        Assert.IsEmpty(await store.ListReceivedAsync(person, saved: false));
        Assert.AreEqual((0, 0), await store.CountUnreadAsync(person, account));
        Assert.IsNull(await store.ClaimAsync(pending.Id, person));

        var delivered = await store.DeliverPendingAsync(pending.Id, [new PostItemPersistent { Item = Sword, Count = 1, Endurance = 50 }]);

        Assert.AreEqual(PostKind.Person, delivered!.Kind);
        Assert.AreEqual(person, delivered.ReceiverId);
        Assert.IsNull(delivered.ReceiverAccountId);
        Assert.AreEqual((1, 0), await store.CountUnreadAsync(person, account));

        var letter = (await store.ListReceivedAsync(person, saved: false)).Single();

        Assert.AreEqual(pending.Id, letter.Id);
        Assert.AreEqual(50, letter.Items.Single().Endurance, "with the items made for it");
        Assert.IsEmpty(await store.ListAccountAsync(account));
    }

    private static PostStore StoreWith(LostCommit lost)
    {
        return new PostStore(lost.FactoryOver(Connection));
    }

    /// <summary>
    /// A letter the database took while the answer was lost is sent, once; one it never took is not sent, and cannot land
    /// after the sender was told so.
    /// </summary>
    [TestMethod]
    public async Task ALetterWhoseAnswerIsLostIsKnownAsSentOrNot()
    {
        var (_, sender) = await CreatePersonAsync("lostfrom");
        var (_, receiver) = await CreatePersonAsync("lostto");

        var sent = await StoreWith(new LostCommit(landed: true)).SendAsync(Draft(sender, "lostfrom", "lostto", 500));

        Assert.AreEqual(PostSendOutcome.Sent, sent.Outcome, "the letter that landed is found");
        Assert.AreEqual(1, sent.Unread);

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => StoreWith(new LostCommit(landed: false)).SendAsync(Draft(sender, "lostfrom", "lostto", 700)));

        var store = new PostStore(Factory);

        Assert.AreEqual(sent.Letter!.Id, (await store.ListReceivedAsync(receiver, saved: false)).Single().Id, "one letter, the one that landed");
        Assert.AreEqual(sent.Letter.Id, (await store.ListSentAsync(sender)).Single().Id);
    }

    /// <summary>
    /// A letter of the game written again under its serial is written once, pending or not, and keeps its serial when it is
    /// delivered.
    /// </summary>
    [TestMethod]
    public async Task ALetterOfTheGameUnderItsSerialIsWrittenOnce()
    {
        var store = new PostStore(Factory);

        var (account, _) = await CreatePersonAsync("serial");

        var draft = new PostAccountDraft(account, "game", "Title", "Body", 10, [new PostItemPersistent { Item = Sword, Count = 1 }], 4, 9)
        {
            Serial = await store.ReserveSerialAsync()
        };

        var first = await store.SendToAccountAsync(draft);

        Assert.AreEqual(draft.Serial, first.Id);
        Assert.AreEqual(first.Id, (await store.SendToAccountAsync(draft)).Id);

        var found = await store.SendPendingToAccountAsync(draft);

        Assert.AreEqual(first.Id, found.Id, "a pending letter under the serial of a letter finds the letter");
        Assert.AreEqual(PostState.None, found.State & PostState.Pending);

        var later = draft with { Serial = await store.ReserveSerialAsync() };
        var pending = await store.SendPendingToAccountAsync(later);

        Assert.AreEqual(later.Serial, (await store.DeliverPendingAsync(pending.Id, [new PostItemPersistent { Item = Sword, Count = 1 }]))!.Id);
        Assert.AreNotEqual(PostState.Pending, (await store.SendPendingToAccountAsync(later)).State & PostState.Pending, "a delivered letter is not pending again");

        CollectionAssert.AreEquivalent(new[] { first.Id, later.Serial }, (await store.ListAccountAsync(account)).Select(e => e.Id).ToArray());
    }
}
