using System.Buffers.Binary;
using System.Collections.ObjectModel;
using Microsoft.EntityFrameworkCore;
using OpenWorker.DistrictServer.Server;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Modules.Gestures;
using OpenWorker.Gameplay.Modules.Gestures.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Gestures.Requests;
using OpenWorker.Hotspot.Modules.Gestures.Types;
using OpenWorker.Persistence;
using OpenWorker.Server.Common.Services;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Which gestures a hero may play and keep in a slot.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class GestureOwnershipTest
{
    internal const int LilyGesture = 3000;
    internal const int ErwinGesture = 2000;
    internal const int LilyCostumeGesture = 3200;
    internal const int LilyUnlisted = 3001;
    internal const int NotInTheTable = 9999;
    private const byte ErrorFlag = 0x80;

    private static GestureRow Shown(int id, Hero hero) =>
        TestRows.Build<GestureRow>(("Id", (short)id), ("Class", (byte)hero));

    private static GestureGainRow Gain(int id, ushort gain) =>
        TestRows.Build<GestureGainRow>(("Id", (ushort)id), ("Gain", gain));

    private static ReadOnlyCollection<GestureRow> ClientTable() => new(
    [
        Shown(LilyGesture, Hero.Lily),
        Shown(ErwinGesture, Hero.Erwin),
        Shown(LilyCostumeGesture, Hero.Lily),
        Shown(LilyUnlisted, Hero.Lily)
    ]);

    /// <summary>
    /// The server's table of a newer client than this one: a costume gesture is in the client's table as well, and one
    /// gesture of the client's table is missing from it.
    /// </summary>
    private static ReadOnlyCollection<GestureGainRow> ServerTable() => new(
    [
        Gain(LilyGesture, GestureGainRow.Free), Gain(ErwinGesture, GestureGainRow.Free), Gain(LilyCostumeGesture, 1)
    ]);

    internal static GestureOwnership Ownership() => new(ClientTable(), ServerTable());

    /// <summary>
    /// A gesture of the client's table that no costume is needed for is played by any hero, even one of another class; one a
    /// costume set gives is not, as no item of this client belongs to a set, and one the server's table does not list is not.
    /// With no server's table every gesture of the client's table is played.
    /// </summary>
    [TestMethod]
    public void AGestureIsPlayedWhenItIsInTheTableAndNoCostumeIsNeededForIt()
    {
        var ownership = Ownership();

        Assert.IsTrue(ownership.CanPlay(LilyGesture));
        Assert.IsTrue(ownership.CanPlay(ErwinGesture));
        Assert.IsFalse(ownership.CanPlay(LilyCostumeGesture));
        Assert.IsFalse(ownership.CanPlay(LilyUnlisted));
        Assert.IsFalse(ownership.CanPlay(NotInTheTable));
        Assert.IsFalse(ownership.CanPlay(0));

        Assert.IsTrue(new GestureOwnership(ClientTable(), new ReadOnlyCollection<GestureGainRow>([])).CanPlay(LilyUnlisted));
    }

    /// <summary>
    /// A slot keeps a gesture only of the hero's own class.
    /// </summary>
    [TestMethod]
    public void ASlotKeepsOnlyAGestureOfTheHerosClassThatTheHeroOwns()
    {
        var ownership = Ownership();

        Assert.IsTrue(ownership.CanKeep(LilyGesture, Hero.Lily));
        Assert.IsFalse(ownership.CanKeep(LilyGesture, Hero.Erwin));
        Assert.IsFalse(ownership.CanKeep(LilyCostumeGesture, Hero.Lily));
        Assert.IsFalse(ownership.CanKeep(LilyUnlisted, Hero.Lily));
        Assert.IsFalse(ownership.CanKeep(NotInTheTable, Hero.Lily));
    }

    /// <summary>
    /// A hero comes in with the slots it had, less the gestures it may no longer play: one the table does not know, one a costume
    /// gives and one the server's table does not list are emptied, the rest stay where they are, a repeat and a gesture of
    /// another class too, and what was stored is not touched.
    /// </summary>
    [TestMethod]
    public void ASlotWithAGestureTheHeroMayNotPlayIsEmptiedWhenTheHeroComesIn()
    {
        var stored = new[] { LilyGesture, NotInTheTable, LilyCostumeGesture, ErwinGesture, LilyUnlisted, LilyGesture };

        var cleaned = Ownership().Clean(stored);

        CollectionAssert.AreEqual(new[] { LilyGesture, 0, 0, ErwinGesture, 0, LilyGesture }, cleaned);
        CollectionAssert.AreEqual(new[] { LilyGesture, NotInTheTable, LilyCostumeGesture, ErwinGesture, LilyUnlisted, LilyGesture }, stored);
    }

    /// <summary>
    /// The refusals never reach the database.
    /// </summary>
    private sealed class NoDatabase : IDbContextFactory<PersistenceContext>
    {
        public PersistenceContext CreateDbContext() => throw new NotSupportedException();
    }

    private static GestureService Service(DistrictHarness district) => new(
        district.Ecs,
        new ChannelAudience(district.Ecs, district.Channels),
        new NoDatabase(),
        Ownership());

    private static GestureShowRequest Show(int gesture)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];

        var writer = new PacketWriter(bytes);

        writer.WriteInt32(gesture);

        var reader = new PacketReader(bytes);

        return GestureShowRequest.Read(ref reader);
    }

    private static GestureSlotUpdateRequest Slots(params int[] gestures)
    {
        Span<byte> bytes = stackalloc byte[GesturesModuleDefines.MaxGestureCount * sizeof(int)];

        var writer = new PacketWriter(bytes);

        for (var i = 0; i < GesturesModuleDefines.MaxGestureCount; i++)
        {
            writer.WriteInt32(i < gestures.Length ? gestures[i] : 0);
        }

        var reader = new PacketReader(bytes);

        return GestureSlotUpdateRequest.Read(ref reader);
    }

    /// <summary>
    /// A gesture the player may play is shown to the player and the players near it; one it may not is answered with the
    /// error of the request, which carries the code, and nobody sees it.
    /// </summary>
    [TestMethod]
    public async Task AGestureThePlayerDoesNotOwnIsRefusedWithTheErrorAndSeenByNobody()
    {
        using var district = new DistrictHarness();

        var service = Service(district);
        var player = district.Join(100f, 100f);
        var near = district.Join(150f, 100f);

        await district.ResetAsync(player, near);

        await service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), Show(LilyCostumeGesture));
        await district.SettleAsync(player, near);

        var refusal = player.Received().Single(e => e.Is(GroupOpcode.Gesture, (byte)((byte)GestureOpcode.Show | ErrorFlag)));

        Assert.AreEqual(GesturesModuleDefines.NotOwned, BinaryPrimitives.ReadUInt16LittleEndian(refusal.Body));
        Assert.IsEmpty(near.Received().Where(e => e.Opcode.Group == (byte)GroupOpcode.Gesture));
        Assert.AreEqual(-1, district.Ecs.Get<GestureComponent>(player.Entity).Active);

        await service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), Show(LilyGesture));
        await district.SettleAsync(player, near);

        Assert.IsTrue(player.Received().Any(e => e.Is(GroupOpcode.Gesture, (byte)GestureOpcode.Show)));
        Assert.IsTrue(near.Received().Any(e => e.Is(GroupOpcode.Gesture, (byte)GestureOpcode.Show)));
    }

    /// <summary>
    /// A slot update that holds a gesture the player may not keep, one of another class or one a costume gives, is answered
    /// with the error of the request and the slots stay.
    /// </summary>
    [TestMethod]
    public async Task ASlotUpdateWithAGestureThePlayerMayNotKeepIsRefusedAndTheSlotsStay()
    {
        using var district = new DistrictHarness();

        var service = Service(district);
        var player = district.Join(100f, 100f);
        var slots = new[] { LilyGesture, 0, 0, 0, 0, 0 };

        district.Ecs.Set(player.Entity, new GestureComponent { Collection = slots });

        foreach (var refused in new[] { ErwinGesture, LilyCostumeGesture })
        {
            await district.ResetAsync(player);

            await service.OnHandleAsync(
                new ServiceHandleContext(player.Entity, CancellationToken.None),
                Slots(LilyGesture, refused));
            await district.SettleAsync(player);

            var refusal = player.Received().Single(e => e.Is(GroupOpcode.Gesture, (byte)((byte)GestureOpcode.SlotUpdate | ErrorFlag)));

            Assert.AreEqual(GesturesModuleDefines.NotOwned, BinaryPrimitives.ReadUInt16LittleEndian(refusal.Body));
            CollectionAssert.AreEqual(slots, district.Ecs.Get<GestureComponent>(player.Entity).Collection);
        }
    }

    /// <summary>
    /// A gesture put in two slots changes nothing and is not an ownership error: the client is told the slots it has.
    /// </summary>
    [TestMethod]
    public async Task AGestureInTwoSlotsLeavesTheSlotsAndIsAnsweredWithTheSlotList()
    {
        using var district = new DistrictHarness();

        var service = Service(district);
        var player = district.Join(100f, 100f);
        var slots = new[] { LilyGesture, 0, 0, 0, 0, 0 };

        district.Ecs.Set(player.Entity, new GestureComponent { Collection = slots });

        await district.ResetAsync(player);

        await service.OnHandleAsync(
            new ServiceHandleContext(player.Entity, CancellationToken.None),
            Slots(LilyGesture, LilyGesture));
        await district.SettleAsync(player);

        var received = player.Received();

        Assert.IsFalse(received.Any(e => e.Is(GroupOpcode.Gesture, (byte)((byte)GestureOpcode.SlotUpdate | ErrorFlag))));
        Assert.IsTrue(received.Any(e => e.Is(GroupOpcode.Gesture, (byte)GestureOpcode.SlotLoad)));
        CollectionAssert.AreEqual(slots, district.Ecs.Get<GestureComponent>(player.Entity).Collection);
    }
}
