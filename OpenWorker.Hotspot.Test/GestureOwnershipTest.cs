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
    private const int LilyGesture = 3000;
    private const int ErwinGesture = 2000;
    private const int LilyCostumeGesture = 3200;
    private const int NotInTheTable = 9999;
    private const byte ErrorFlag = 0x80;

    private static GestureRow Shown(int id, Hero hero) =>
        TestRows.Build<GestureRow>(("Id", (short)id), ("Class", (byte)hero));

    private static GestureGainRow Gain(int id, ushort gain) =>
        TestRows.Build<GestureGainRow>(("Id", (ushort)id), ("Gain", gain));

    /// <summary>
    /// The client's table of a newer client than this one: a costume gesture is in it as well.
    /// </summary>
    private static GestureOwnership Ownership() => new(
        new ReadOnlyCollection<GestureRow>(
        [
            Shown(LilyGesture, Hero.Lily), Shown(ErwinGesture, Hero.Erwin), Shown(LilyCostumeGesture, Hero.Lily)
        ]),
        new ReadOnlyCollection<GestureGainRow>([Gain(LilyGesture, GestureGainRow.Free), Gain(LilyCostumeGesture, 1)]));

    /// <summary>
    /// A gesture of the client's table that no costume is needed for is played by any hero, even one of another class; one a
    /// costume set gives is not, as no item of this client belongs to a set, and one the table does not have is not.
    /// </summary>
    [TestMethod]
    public void AGestureIsPlayedWhenItIsInTheTableAndNoCostumeIsNeededForIt()
    {
        var ownership = Ownership();

        Assert.IsTrue(ownership.CanPlay(LilyGesture));
        Assert.IsTrue(ownership.CanPlay(ErwinGesture), "The server's table has no row for it: it is free.");
        Assert.IsFalse(ownership.CanPlay(LilyCostumeGesture));
        Assert.IsFalse(ownership.CanPlay(NotInTheTable));
        Assert.IsFalse(ownership.CanPlay(0));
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
        Assert.IsFalse(ownership.CanKeep(NotInTheTable, Hero.Lily));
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
        new ReadOnlyCollection<GestureRow>([Shown(LilyGesture, Hero.Lily), Shown(LilyCostumeGesture, Hero.Lily)]),
        new ReadOnlyCollection<GestureGainRow>([Gain(LilyCostumeGesture, 1)]));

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
    /// A slot update that holds a gesture the player may not keep is answered with the error of the request and the slots stay.
    /// </summary>
    [TestMethod]
    public async Task ASlotUpdateWithAGestureThePlayerMayNotKeepIsRefusedAndTheSlotsStay()
    {
        using var district = new DistrictHarness();

        var service = Service(district);
        var player = district.Join(100f, 100f);
        var slots = new[] { LilyGesture, 0, 0, 0, 0, 0 };

        district.Ecs.Set(player.Entity, new GestureComponent { Collection = slots });

        await district.ResetAsync(player);

        await service.OnHandleAsync(
            new ServiceHandleContext(player.Entity, CancellationToken.None),
            Slots(LilyGesture, LilyCostumeGesture));
        await district.SettleAsync(player);

        var refusal = player.Received().Single(e => e.Is(GroupOpcode.Gesture, (byte)((byte)GestureOpcode.SlotUpdate | ErrorFlag)));

        Assert.AreEqual(GesturesModuleDefines.NotOwned, BinaryPrimitives.ReadUInt16LittleEndian(refusal.Body));
        CollectionAssert.AreEqual(slots, district.Ecs.Get<GestureComponent>(player.Entity).Collection);
    }
}
