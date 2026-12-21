using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Hotspot.Modules.Shop.Types;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Persons;

/// <summary>
/// An appearance a person owns.
/// </summary>
public sealed class OwnedAppearance
{
    public ushort Id { get; set; }

    /// <summary>
    /// When it ends, seconds since 1970; 0 for one that never ends.
    /// </summary>
    public long EndsAt { get; set; }
}

/// <summary>
/// The appearances a person owns, kept as a document of the person (<c>PersonStateKind.Appearance</c>).
/// </summary>
public sealed class AppearanceBook
{
    public List<OwnedAppearance> Owned { get; set; } = [];
}

/// <summary>
/// What becomes of the grant of an appearance.
/// </summary>
public enum AppearanceGrant
{
    Granted,

    /// <summary>
    /// The person owns it and it has not ended, or was created with it.
    /// </summary>
    AlreadyOwned,

    /// <summary>
    /// The table of appearances has none of that number, or the person's appearances are not loaded.
    /// </summary>
    Unknown
}

/// <summary>
/// The appearances of a person: which it owns, until when, and which it wears in the four slots (hair style, hair colour,
/// eyes, skin). The owned ones are told when the person enters and whenever they change. A look is worn only from owned
/// appearances that have not ended; one that ends is taken off and told to everybody who sees the person. A change marks its
/// part of the person and the flush writes it.
/// </summary>
public sealed class AppearanceManager(
    World world,
    PersonStateStore store,
    ReadOnlyCollection<AppearanceRow> appearances,
    TimeProvider time,
    IAppearanceAudience audience) : IMiscTick
{
    /// <summary>
    /// The seconds in a unit of the period of an item.
    /// </summary>
    private const int SecondsPerPeriodUnit = 60;

    private static QueryDescription Persons { get; } = new QueryDescription().WithAll<OwnedAppearanceComponent>();

    private readonly RowIndex<int, AppearanceRow> _table = appearances.IndexBy(e => e.Id);

    private long Now => time.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>
    /// The book of the owned appearances as the flush writes it.
    /// </summary>
    public static IPersonDocumentSource Document { get; } =
        new PersonDocumentSource<OwnedAppearanceComponent>(PersonStateKind.Appearance, PersonSections.MiscState, e => e.Book);

    /// <summary>
    /// Loads the appearances of the person, takes off the ones it no longer owns and tells the client what it owns, even
    /// when that is nothing: the window of the client builds its list from that message.
    /// </summary>
    public async ValueTask EnterAsync(Entity player, int person, CancellationToken cancellationToken)
    {
        var book = await store.LoadAsync<AppearanceBook>(person, PersonStateKind.Appearance, cancellationToken) ?? new AppearanceBook();

        if (!world.IsAlive(player))
        {
            return;
        }

        var now = Now;
        var before = book.Owned.Count;

        book.Owned = [.. book.Owned.Where(e => !Ended(e, now)).DistinctBy(e => e.Id)];

        world.Set(player, new OwnedAppearanceComponent { Person = person, Book = book });

        if (book.Owned.Count != before)
        {
            world.MarkDirty(player, PersonSections.MiscState);
        }

        // The person comes in with the look it left with, which its client was told already: what it can no longer wear comes off.
        if (TakeOff(player, book, now) && world.TryGet<AppearanceComponent>(player, out var look))
        {
            Tell(player, look);
        }

        SendList(player, book, now);
    }

    /// <summary>
    /// Whether the table has an appearance of that number.
    /// </summary>
    public bool Exists(int appearance) => _table.TryGet(appearance, out _);

    /// <summary>
    /// Gives the person an appearance for a number of the units of the period of an item (none for good), unless it owns it
    /// and it has not ended, or the person was created with it. An appearance that has ended is given again from now. The
    /// client is told what it owns.
    /// </summary>
    public AppearanceGrant Grant(Entity player, int appearance, int units)
    {
        var (state, book) = Assess(player, appearance);

        if (state != AppearanceGrant.Granted || book is null)
        {
            return state;
        }

        var now = Now;
        var id = (ushort)appearance;

        book.Owned.RemoveAll(e => e.Id == id);
        book.Owned.Add(new OwnedAppearance { Id = id, EndsAt = units > 0 ? now + (long)units * SecondsPerPeriodUnit : 0 });

        world.MarkDirty(player, PersonSections.MiscState);
        SendList(player, book, now);

        return AppearanceGrant.Granted;
    }

    /// <summary>
    /// What a grant of the appearance would come to, without giving it: <see cref="AppearanceGrant.Granted"/> when it would be.
    /// </summary>
    public AppearanceGrant CanGrant(Entity player, int appearance) => Assess(player, appearance).State;

    private (AppearanceGrant State, AppearanceBook? Book) Assess(Entity player, int appearance)
    {
        if (BookOf(player) is not { } book || !Exists(appearance) || appearance is <= 0 or > ushort.MaxValue)
        {
            return (AppearanceGrant.Unknown, null);
        }

        var now = Now;
        var id = (ushort)appearance;

        return CreatedWith(player, appearance) || book.Owned.Exists(e => e.Id == id && !Ended(e, now))
            ? (AppearanceGrant.AlreadyOwned, book)
            : (AppearanceGrant.Granted, book);
    }

    /// <summary>
    /// The person puts on the look it asked for: each slot keeps its appearance only when the person owns it and it has not
    /// ended, and is left bare otherwise. The person and everybody who sees it are told the look it wears now.
    /// </summary>
    public bool Equip(Entity player, ushort hairStyle, ushort hairColor, ushort eyeColor, ushort skinColor)
    {
        if (BookOf(player) is not { } book || !world.TryGet<AppearanceComponent>(player, out var current))
        {
            return false;
        }

        var now = Now;

        ushort Worn(ushort id) => id != 0 && book.Owned.Exists(e => e.Id == id && !Ended(e, now)) ? id : (ushort)0;

        var look = current with
        {
            HairStyle = current.HairStyle with { Look = unchecked((short)Worn(hairStyle)) },
            HairColor = current.HairColor with { Look = unchecked((short)Worn(hairColor)) },
            EyeColor = current.EyeColor with { Look = unchecked((short)Worn(eyeColor)) },
            SkinColor = current.SkinColor with { Look = unchecked((short)Worn(skinColor)) }
        };

        if (look != current)
        {
            world.Set(player, look);
            world.MarkDirty(player, PersonSections.Look);
        }

        Tell(player, look);

        return true;
    }

    /// <summary>
    /// Takes the appearances that have ended from the persons who own them, and from the looks they wear, and tells them.
    /// </summary>
    public ValueTask TickAsync(CancellationToken cancellationToken)
    {
        var players = new List<Entity>();

        world.Query(Persons, entity => players.Add(entity));

        var now = Now;

        foreach (var player in players)
        {
            if (BookOf(player) is not { } book || !book.Owned.Exists(e => Ended(e, now)))
            {
                continue;
            }

            book.Owned.RemoveAll(e => Ended(e, now));
            world.MarkDirty(player, PersonSections.MiscState);

            if (TakeOff(player, book, now) && world.TryGet<AppearanceComponent>(player, out var look))
            {
                Tell(player, look);
            }

            SendList(player, book, now);
        }

        return ValueTask.CompletedTask;
    }

    private static bool Ended(OwnedAppearance owned, long now) => owned.EndsAt != 0 && owned.EndsAt <= now;

    /// <summary>
    /// Whether the appearance is one of the four the person was created with: those it owns without a record.
    /// </summary>
    private bool CreatedWith(Entity player, int appearance)
    {
        return world.TryGet<AppearanceComponent>(player, out var look)
            && (look.HairStyle.Shape == appearance || look.HairColor.Shape == appearance
                || look.EyeColor.Shape == appearance || look.SkinColor.Shape == appearance);
    }

    private AppearanceBook? BookOf(Entity player)
    {
        return world.IsAlive(player) && world.TryGet<OwnedAppearanceComponent>(player, out var component) ? component.Book : null;
    }

    /// <summary>
    /// Takes off what the person wears and does not own (or no longer). True when something came off.
    /// </summary>
    private bool TakeOff(Entity player, AppearanceBook book, long now)
    {
        if (!world.TryGet<AppearanceComponent>(player, out var current))
        {
            return false;
        }

        short Kept(short id) => id == 0 || book.Owned.Exists(e => e.Id == unchecked((ushort)id) && !Ended(e, now)) ? id : (short)0;

        var look = current with
        {
            HairStyle = current.HairStyle with { Look = Kept(current.HairStyle.Look) },
            HairColor = current.HairColor with { Look = Kept(current.HairColor.Look) },
            EyeColor = current.EyeColor with { Look = Kept(current.EyeColor.Look) },
            SkinColor = current.SkinColor with { Look = Kept(current.SkinColor.Look) }
        };

        if (look == current)
        {
            return false;
        }

        world.Set(player, look);
        world.MarkDirty(player, PersonSections.Look);

        return true;
    }

    /// <summary>
    /// Tells the person and everybody who sees it the look it wears.
    /// </summary>
    private void Tell(Entity player, AppearanceComponent look)
    {
        if (!world.TryGet<ActorComponent>(player, out var actor))
        {
            return;
        }

        var notice = new ItemAppearanceEquipResponse
        {
            Actor = actor.Identifier,
            HairStyle = unchecked((ushort)look.HairStyle.Look),
            HairColor = unchecked((ushort)look.HairColor.Look),
            EyeColor = unchecked((ushort)look.EyeColor.Look),
            SkinColor = unchecked((ushort)look.SkinColor.Look)
        };

        if (world.TryGet<ServerSessionComponent>(player, out var session))
        {
            session.Send(notice);
        }

        audience.ToOthers(player, in notice);
    }

    private void SendList(Entity player, AppearanceBook book, long now)
    {
        var list = book.Owned.Where(e => !Ended(e, now)).Select(e => new CashAppearanceValue { Appearance = e.Id, EndsAt = e.EndsAt }).ToArray();

        if (world.TryGet<ServerSessionComponent>(player, out var session))
        {
            session.Send(new ItemAppearanceLoadResponse { List = list.Length > byte.MaxValue ? list[..byte.MaxValue] : list });
        }
    }
}
