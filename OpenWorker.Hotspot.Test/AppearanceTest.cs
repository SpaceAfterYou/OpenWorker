using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The appearances of a person: what it owns and wears, what is told when they change, what takes them away.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AppearanceTest
{
    private const int Actor = 0x0ABCDE;

    private static readonly int[] Table = [1101, 2101, 3101, 5101];

    private sealed class Rig : IDisposable
    {
        public World World { get; } = World.Create();

        public FakeTimeProvider Time { get; } = new();

        public RecordingConnection Connection { get; } = new();

        public PersonDirty Dirty { get; } = new(7);

        public AppearanceManager Appearances { get; }

        public Entity Player { get; }

        public Rig(IEnumerable<int>? table = null, params OwnedAppearance[] owned)
        {
            Appearances = new AppearanceManager(
                World,
                new PersonStateStore(null!),
                new ReadOnlyCollection<AppearanceRow>([.. (table ?? Table).Select(e => TestRows.Build<AppearanceRow>(("Id", e)))]),
                Time,
                new NoAppearanceAudience());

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

        public (short, short, short, short) Worn()
        {
            var look = World.Get<AppearanceComponent>(Player);

            return (look.HairStyle.Look, look.HairColor.Look, look.EyeColor.Look, look.SkinColor.Look);
        }

        public long Now => Time.GetUtcNow().ToUnixTimeSeconds();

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

    private static PlayerFrame[] Told(RecordingConnection connection) => [.. connection.Frames.Select(PlayerFrame.Open)];

    [TestMethod]
    public async Task AnAppearanceThatEndsIsTakenFromTheListAndFromTheLookAndTold()
    {
        using var rig = new Rig(null, new OwnedAppearance { Id = 1101, EndsAt = 946_684_800 + 100 }, new OwnedAppearance { Id = 2101 });

        rig.Wear(1101, 2101, 0, 0);

        await rig.Appearances.TickAsync(CancellationToken.None);

        Assert.AreEqual(((short)1101, (short)2101, (short)0, (short)0), rig.Worn(), "nothing ended yet");
        Assert.IsEmpty(rig.Connection.Frames);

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
    }
}
