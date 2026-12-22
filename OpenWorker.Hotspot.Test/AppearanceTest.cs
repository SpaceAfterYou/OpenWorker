using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text.Json;
using Arch.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Channel;
using OpenWorker.Commands;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.Extensions;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Items.Requests;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Server.Common;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The appearances of a person: what it owns and wears, what is told when they change, what takes them away. The test of an
/// item that gives one needs the client tables (OPENWORKER_TEST_RES).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AppearanceTest
{
    private const int Actor = 0x0ABCDE;

    private static readonly int[] Table = [1101, 2101, 3101, 5101];

    /// <summary>
    /// Everybody who sees the player but the player, as the district tells them, kept as they were told.
    /// </summary>
    private sealed class Watchers : IPlayerAudience
    {
        public List<ItemAppearanceEquipResponse> Looks { get; } = [];

        public void Chat<T>(Entity player, in T message) where T : IResponseHotspotMessage { }

        public void Nearby<T>(Entity player, in T message) where T : struct, IResponseHotspotMessage, IWireWritable { }

        public void NearbyToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage
        {
            if (message is ItemAppearanceEquipResponse look)
            {
                Looks.Add(look);
            }
        }

        public void Move(Entity player, in MovementMoveBtResponse message) { }

        public void Relocate(Entity player, System.Numerics.Vector3 position) { }
    }

    /// <summary>
    /// A store that holds the book of owned appearances of the person, or none.
    /// </summary>
    private sealed class BookStore : IPersonStore
    {
        public AppearanceBook? Book { get; set; }

        public Task<List<ItemPersistent>> LoadItemsAsync(int person, CancellationToken cancellationToken = default) => Task.FromResult(new List<ItemPersistent>());

        public Task<long[]> ReserveSerialsAsync(int count, CancellationToken cancellationToken = default) => Task.FromResult(new long[count]);

        public Task<string?> LoadDocumentAsync(int person, PersonStateKind kind, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(kind == PersonStateKind.Appearance && Book is not null ? JsonSerializer.Serialize(Book) : null);
        }

        public Task<Dictionary<PersonStateKind, string>> LoadDocumentsAsync(int person, CancellationToken cancellationToken = default) => Task.FromResult(new Dictionary<PersonStateKind, string>());

        public Task SaveChangesAsync(IReadOnlyList<PersonChanges> batch, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>
    /// The request of the appearance window as a server answers it.
    /// </summary>
    private sealed class Items(World world, AppearanceManager appearances) : ItemServiceBase(world, null!, null!, appearances, null!, null!)
    {
        protected override void WornChanged(Entity player, ItemMoveBtResponse notice) { }

        protected override void ItemUsed(Entity player, ItemUseBtResponse notice) { }
    }

    private sealed class Rig : IDisposable
    {
        public World World { get; } = World.Create();

        public FakeTimeProvider Time { get; } = new();

        public Watchers Watchers { get; } = new();

        public RecordingConnection Connection { get; } = new();

        public BookStore Store { get; } = new();

        public PersonDirty Dirty { get; } = new(7);

        public AppearanceManager Appearances { get; }

        public Entity Player { get; }

        public Rig(IEnumerable<int>? table = null, params OwnedAppearance[] owned)
        {
            Appearances = new AppearanceManager(
                World,
                new PersonStateStore(Store),
                new ReadOnlyCollection<AppearanceRow>([.. (table ?? Table).Select(e => TestRows.Build<AppearanceRow>(("Id", e)))]),
                Time,
                new AppearanceAudience(Watchers));

            Player = World.Create(
                Component.GetComponentType(typeof(ActorComponent)),
                Component.GetComponentType(typeof(AppearanceComponent)),
                Component.GetComponentType(typeof(OwnedAppearanceComponent)),
                Component.GetComponentType(typeof(DirtyComponent)),
                Component.GetComponentType(typeof(ServerSessionComponent)));

            World.Set(Player, new ActorComponent(Actor, ActorType.User));
            World.Set(Player, Wearing(0, 0, 0, 0));
            World.Set(Player, new OwnedAppearanceComponent { Person = 7, Book = new AppearanceBook { Owned = [.. owned] } });
            World.Set(Player, new DirtyComponent(Dirty));
            World.Set(Player, new ServerSessionComponent(Connection));
        }

        public void Wear(short hairStyle, short hairColor, short eyeColor, short skinColor)
        {
            World.Set(Player, Wearing(hairStyle, hairColor, eyeColor, skinColor));
        }

        /// <summary>
        /// The person was created with that hair style.
        /// </summary>
        public void CreateWith(short hairStyle)
        {
            var look = World.Get<AppearanceComponent>(Player);

            World.Set(Player, look with { HairStyle = look.HairStyle with { Shape = hairStyle } });
        }

        public (short, short, short, short) Worn()
        {
            var look = World.Get<AppearanceComponent>(Player);

            return (look.HairStyle.Look, look.HairColor.Look, look.EyeColor.Look, look.SkinColor.Look);
        }

        public long Now => Time.GetUtcNow().ToUnixTimeSeconds();

        public Items Handler => new(World, Appearances);

        public ValueTask EquipAsync(ushort hairStyle, ushort hairColor, ushort eyeColor, ushort skinColor)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);

            writer.Write(hairStyle);
            writer.Write(hairColor);
            writer.Write(eyeColor);
            writer.Write(skinColor);
            writer.Flush();
            stream.Position = 0;

            return Handler.OnHandleAsync(new ServiceHandleContext(Player, CancellationToken.None), new ItemAppearanceEquipRequest(new BinaryReader(stream)));
        }

        public void Dispose() => World.Dispose();

        private static AppearanceComponent Wearing(short hairStyle, short hairColor, short eyeColor, short skinColor) => new()
        {
            HairStyle = new AppearanceComponentEntry { Shape = 1, Look = hairStyle },
            HairColor = new AppearanceComponentEntry { Shape = 2, Look = hairColor },
            EyeColor = new AppearanceComponentEntry { Shape = 3, Look = eyeColor },
            SkinColor = new AppearanceComponentEntry { Shape = 4, Look = skinColor }
        };
    }

    /// <summary>
    /// What the player owns that has not ended.
    /// </summary>
    private static OwnedAppearance[] Owned(World world, Entity player, TimeProvider time)
    {
        var now = time.GetUtcNow().ToUnixTimeSeconds();

        return [.. world.Get<OwnedAppearanceComponent>(player).Book!.Owned.Where(e => e.EndsAt == 0 || e.EndsAt > now)];
    }

    private static PlayerFrame[] Told(RecordingConnection connection) =>
        [.. connection.Frames.Select(PlayerFrame.Open).Where(e => e.Opcode.Value != QueueMarker.Code.Value)];

    [TestMethod]
    public async Task ALookIsPutOnFromWhatThePlayerOwnsAndToldToThePlayerAndToThoseWhoSeeIt()
    {
        using var rig = new Rig(null, new OwnedAppearance { Id = 1101 }, new OwnedAppearance { Id = 2101, EndsAt = 1 });

        // The second ended long ago and the third was never owned: only the first stays on.
        await rig.EquipAsync(1101, 2101, 3101, 0);

        Assert.AreEqual(((short)1101, (short)0, (short)0, (short)0), rig.Worn());
        Assert.IsTrue(rig.Dirty.Sections.HasFlag(PersonSections.Look), "the flush writes the look");

        await MetricAssertions.UntilAsync(() => Told(rig.Connection).Length >= 1, "The player is told the look.");

        var frames = Told(rig.Connection);

        Assert.HasCount(1, frames);
        Assert.IsTrue(frames[0].Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceEquip));
        CollectionAssert.AreEqual(new byte[] { 0xDE, 0xBC, 0x0A, 0, 0x4D, 0x04, 0, 0, 0, 0, 0, 0 }, frames[0].Body);

        var seen = rig.Watchers.Looks.Single();

        Assert.AreEqual((Actor, (ushort)1101, (ushort)0, (ushort)0, (ushort)0), (seen.Actor, seen.HairStyle, seen.HairColor, seen.EyeColor, seen.SkinColor));
    }

    [TestMethod]
    public async Task ARequestOfAPlayerWhoseAppearancesAreNotLoadedIsRefusedWithTheCodeOfTheClient()
    {
        using var rig = new Rig();

        rig.World.Set(rig.Player, new OwnedAppearanceComponent { Person = 7, Book = null });

        var stream = new MemoryStream(new byte[8]);

        await rig.Handler.OnHandleAsync(new ServiceHandleContext(rig.Player, CancellationToken.None), new ItemAppearanceEquipRequest(new BinaryReader(stream)));

        await MetricAssertions.UntilAsync(() => Told(rig.Connection).Length >= 1, "The player is told it is refused.");

        var frame = Told(rig.Connection).Single();

        Assert.IsTrue(frame.Is(GroupOpcode.Item, (byte)((byte)ItemOpcode.AppearanceEquip | 0x80)));
        Assert.AreEqual(InventoryService.Refused, BinaryPrimitives.ReadUInt16LittleEndian(frame.Body));
    }

    [TestMethod]
    public async Task AnAppearanceThatEndsIsTakenFromTheListAndFromTheLookAndTold()
    {
        using var rig = new Rig(null, new OwnedAppearance { Id = 1101, EndsAt = 946_684_800 + 100 }, new OwnedAppearance { Id = 2101 });

        rig.Wear(1101, 2101, 0, 0);

        await rig.Appearances.TickAsync(CancellationToken.None);

        Assert.AreEqual(((short)1101, (short)2101, (short)0, (short)0), rig.Worn(), "nothing ended yet");
        Assert.IsEmpty(await QueueMarker.SentAsync(rig.World.Get<ServerSessionComponent>(rig.Player), rig.Connection));

        rig.Time.Advance(TimeSpan.FromSeconds(101));

        await rig.Appearances.TickAsync(CancellationToken.None);

        Assert.AreEqual(((short)0, (short)2101, (short)0, (short)0), rig.Worn());
        CollectionAssert.AreEqual(new ushort[] { 2101 }, Owned(rig.World, rig.Player, rig.Time).Select(e => e.Id).ToArray());
        Assert.IsTrue(rig.Dirty.Sections.HasFlag(PersonSections.Look | PersonSections.MiscState));

        await MetricAssertions.UntilAsync(() => Told(rig.Connection).Length >= 2, "The player is told the look and the list.");

        var frames = Told(rig.Connection);

        Assert.IsTrue(frames[0].Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceEquip));
        Assert.IsTrue(frames[1].Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceLoad));
        CollectionAssert.AreEqual(new byte[] { 1, 0x35, 0x08, 0, 0, 0, 0, 0, 0, 0, 0 }, frames[1].Body, "the list: one appearance that never ends");
        Assert.AreEqual((ushort)0, rig.Watchers.Looks.Single().HairStyle, "those who see the player are told");
    }

    [TestMethod]
    public async Task APlayerWhoOwnsNothingIsToldAnEmptyListWhenItEnters()
    {
        using var rig = new Rig();

        await rig.Appearances.EnterAsync(rig.Player, 7, CancellationToken.None);

        await MetricAssertions.UntilAsync(() => Told(rig.Connection).Length >= 1, "The player is told the list.");

        var frame = Told(rig.Connection).Single();

        Assert.IsTrue(frame.Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceLoad));
        CollectionAssert.AreEqual(new byte[] { 0 }, frame.Body, "the window of the client builds its list from it");
    }

    [TestMethod]
    public async Task ALookThePlayerNoLongerOwnsIsTakenOffWhenItEntersAndToldAndWritten()
    {
        using var rig = new Rig();

        // The hair style has ended, the hair colour was never owned and the eyes are owned for good.
        rig.Store.Book = new AppearanceBook { Owned = [new OwnedAppearance { Id = 1101, EndsAt = 1 }, new OwnedAppearance { Id = 3101 }] };
        rig.Wear(1101, 2101, 3101, 0);

        await rig.Appearances.EnterAsync(rig.Player, 7, CancellationToken.None);

        Assert.AreEqual(((short)0, (short)0, (short)3101, (short)0), rig.Worn());
        CollectionAssert.AreEqual(new ushort[] { 3101 }, Owned(rig.World, rig.Player, rig.Time).Select(e => e.Id).ToArray(), "what ended is dropped");
        Assert.IsTrue(rig.Dirty.Sections.HasFlag(PersonSections.Look | PersonSections.MiscState), "the flush writes the look and the list");

        await MetricAssertions.UntilAsync(() => Told(rig.Connection).Length >= 2, "The player is told the look and the list.");

        var frames = Told(rig.Connection);

        Assert.IsTrue(frames[0].Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceEquip));
        CollectionAssert.AreEqual(new byte[] { 0xDE, 0xBC, 0x0A, 0, 0, 0, 0, 0, 0x1D, 0x0C, 0, 0 }, frames[0].Body);
        Assert.IsTrue(frames[1].Is(GroupOpcode.Item, (byte)ItemOpcode.AppearanceLoad));
        Assert.AreEqual(((ushort)0, (ushort)3101), (rig.Watchers.Looks.Single().HairStyle, rig.Watchers.Looks.Single().EyeColor), "those who see the player are told");
    }

    [TestMethod]
    public void AnAppearanceIsGivenForItsPeriodAndAnotherCopyOfOneThePlayerHasIsRefused()
    {
        using var rig = new Rig();

        Assert.AreEqual(AppearanceGrant.Unknown, rig.Appearances.Grant(rig.Player, 9999, 0), "the table has none of that number");
        Assert.AreEqual(AppearanceGrant.Granted, rig.Appearances.Grant(rig.Player, 1101, 120));
        Assert.AreEqual(AppearanceGrant.AlreadyOwned, rig.Appearances.Grant(rig.Player, 1101, 120));
        Assert.AreEqual(rig.Now + 120 * 60, Owned(rig.World, rig.Player, rig.Time).Single().EndsAt, "the period counts in minutes");

        rig.Time.Advance(TimeSpan.FromMinutes(121));

        Assert.IsEmpty(Owned(rig.World, rig.Player, rig.Time));
        Assert.AreEqual(AppearanceGrant.Granted, rig.Appearances.Grant(rig.Player, 1101, 0), "one that ended is given again");
        Assert.AreEqual(0, Owned(rig.World, rig.Player, rig.Time).Single().EndsAt, "no period is for good");

        rig.CreateWith(2101);

        Assert.AreEqual(AppearanceGrant.AlreadyOwned, rig.Appearances.Grant(rig.Player, 2101, 0), "the player was created with it");
        Assert.AreEqual(1, Owned(rig.World, rig.Player, rig.Time).Length, "and it is not written down");
    }

    [TestMethod]
    public async Task AnItemOfAnAppearanceGivesItOnceAndIsKeptWhenThePlayerOwnsItAlready()
    {
        using var fixture = new ItemSetupFixture();

        var time = new FakeTimeProvider();
        var connection = new RecordingConnection();
        var table = ItemSetupFixture.Load<AppearanceRow>("tb_Appearance");
        var appearances = new AppearanceManager(fixture.World, new PersonStateStore(null!), table, time, new NoAppearanceAudience());
        var limits = new ItemUseLimits(fixture.World, new PersonStateStore(null!), time, Options.Create(new DailyMissionOptions()));
        var use = new ItemUseService(fixture.World, fixture.Inventory, fixture.Catalog, limits, new([]), new([]), new([]), appearances: appearances);

        fixture.World.Add(fixture.Player, new OwnedAppearanceComponent { Person = 7, Book = new AppearanceBook() }, new ServerSessionComponent(connection));

        // The items of the group of appearances the client has in its table.
        var item = ItemSetupFixture.Load<ItemRow>("tb_Item").First(e => fixture.Catalog.Classify(e.Id) is { Group: 19 } && e.UsePeriodValue > 0 && e.LevelLimit <= 1 && e.ClassLimit == (byte)Hero.Haru);
        fixture.Give(item.Id, 3);

        // The item does not stack: two copies are two items.
        var copies = fixture.Bag.Items.Where(e => e.Item == item.Id).ToArray();

        Assert.HasCount(3, copies);

        var result = await use.UseAsync(fixture.Player, copies[0].Storage, copies[0].Slot, copies[0].Serial, CancellationToken.None);

        Assert.IsTrue(result.Ok);
        Assert.IsNull(fixture.Bag.At(copies[0].Storage, copies[0].Slot), "the copy is used up");
        Assert.AreEqual((ushort)item.Model, Owned(fixture.World, fixture.Player, time).Single().Id);
        Assert.AreEqual(time.GetUtcNow().ToUnixTimeSeconds() + item.UsePeriodValue * 60L, Owned(fixture.World, fixture.Player, time).Single().EndsAt);

        result = await use.UseAsync(fixture.Player, copies[1].Storage, copies[1].Slot, copies[1].Serial, CancellationToken.None);

        Assert.AreEqual(ItemUseCodes.AppearanceOwned, result.Error, "the player owns it");
        Assert.IsNotNull(fixture.Bag.At(copies[1].Storage, copies[1].Slot), "and keeps the copy");

        // The player was created with that appearance: it owns it without a record, and the item is kept as well.
        var created = new AppearanceComponentEntry { Shape = (short)item.Model, Look = 0 };

        fixture.World.Get<OwnedAppearanceComponent>(fixture.Player).Book!.Owned.Clear();
        fixture.World.Add(fixture.Player, new AppearanceComponent { HairStyle = created, HairColor = created with { Shape = 0 }, EyeColor = created with { Shape = 0 }, SkinColor = created with { Shape = 0 } });

        result = await use.UseAsync(fixture.Player, copies[2].Storage, copies[2].Slot, copies[2].Serial, CancellationToken.None);

        Assert.AreEqual(ItemUseCodes.AppearanceOwned, result.Error, "the player was created with it");
        Assert.IsNotNull(fixture.Bag.At(copies[2].Storage, copies[2].Slot), "and keeps the copy");
        Assert.IsEmpty(Owned(fixture.World, fixture.Player, time));
    }

    [TestMethod]
    public async Task TheGameMasterGivesAnAppearanceByItsNumber()
    {
        using var rig = new Rig();

        using var services = new ServiceCollection().AddSingleton(rig.Appearances).BuildServiceProvider();
        ICommand command = new AppearanceCommand(services);

        Assert.IsFalse(await command.TryExecute(rig.Player, []));
        Assert.IsFalse(await command.TryExecute(rig.Player, ["9999"]), "the table has none of that number");
        Assert.IsTrue(await command.TryExecute(rig.Player, ["1101"]));
        Assert.IsFalse(await command.TryExecute(rig.Player, ["1101"]), "the player owns it already");
        Assert.IsTrue(await command.TryExecute(rig.Player, ["2101", "60"]));
        CollectionAssert.AreEqual(new long[] { 0, rig.Now + 3600 }, Owned(rig.World, rig.Player, rig.Time).Select(e => e.EndsAt).ToArray());
    }
}
