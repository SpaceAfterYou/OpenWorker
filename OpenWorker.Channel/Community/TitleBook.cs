using Arch.Core;
using OpenWorker.Gameplay.Combat;
using Microsoft.EntityFrameworkCore;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Messages.Response.Person.Values;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Persistence;

namespace OpenWorker.Channel.Community;

/// <summary>
/// Where a title came from. The client is told with the title, and it is what the logs keep.
/// </summary>
public enum TitleSource
{
    Cheat = 0,
    Achievement = 1,
    Quest = 2,
    Item = 3,
    Echelon = 4
}

/// <summary>
/// The titles a person has earned. Whatever rewards a title (a quest, an achievement, a rank) hands it over with GrantAsync.
/// </summary>
public sealed class TitleBook(
    World world,
    TitleCatalog catalog,
    IDbContextFactory<PersistenceContext> factory,
    PlayerStatsService? stats = null,
    OpenTitleManager? openTitles = null,
    ServiceChannels? channels = null)
{
    public TitleCatalog Catalog => catalog;

    /// <summary>
    /// The titles of the abilities have changed: the player is told the stats they change.
    /// </summary>
    public void AbilitiesChanged(Entity player)
    {
        stats?.Send(player);
    }

    public bool Owns(Entity player, int title)
    {
        return world.Get<TitleComponent>(player).Owned?.Contains(title) == true;
    }

    /// <summary>
    /// A title can be worn if there is none (zero), or it is one the person has, of the kind of the place it goes to and
    /// of their class.
    /// </summary>
    public bool CanWear(Entity player, int title, TitleKind kind)
    {
        if (title <= 0)
        {
            return true;
        }

        return catalog.TryGet(title, out var definition) &&
               definition.Kind == kind &&
               definition.CanBeUsedBy(world.Get<PersonInfoComponent>(player).Hero) &&
               Owns(player, title);
    }

    /// <summary>
    /// Gives the person a title they can use and do not have yet. They are told, and it is kept.
    /// </summary>
    public async ValueTask<bool> GrantAsync(Entity player, int title, TitleSource source)
    {
        if (!catalog.TryGet(title, out var definition) ||
            !definition.CanBeUsedBy(world.Get<PersonInfoComponent>(player).Hero) ||
            Owns(player, title))
        {
            return false;
        }

        var current = world.Get<TitleComponent>(player);
        var owned = (int[])[.. current.Owned ?? [], title];

        world.Set(player, current with { Owned = owned });
        world.Get<ServerSessionComponent>(player).Send(new PersonAddTitleResponse { Title = title, Value = (int)source });

        await factory.SaveTitleListAsync(world.Get<ActorComponent>(player).Identifier, owned);

        return true;
    }

    /// <summary>
    /// Gives the person every title they can use, and the client the whole list instead of one at a time.
    /// </summary>
    public async ValueTask<int> GrantAllAsync(Entity player)
    {
        var hero = world.Get<PersonInfoComponent>(player).Hero;
        var current = world.Get<TitleComponent>(player);
        var had = current.Owned ?? [];

        var added = catalog.All
            .Where(e => e.CanBeUsedBy(hero) && !had.Contains(e.Id))
            .OrderBy(e => e.Id)
            .Select(e => e.Id)
            .ToArray();

        if (added.Length == 0)
        {
            return 0;
        }

        int[] owned = [.. had, .. added];

        world.Set(player, current with { Owned = owned });
        Send(player);

        await factory.SaveTitleListAsync(world.Get<ActorComponent>(player).Identifier, owned);

        return added.Length;
    }

    /// <summary>
    /// Takes a title the person has away: the client is told and the list is kept. A title that is worn stays until the
    /// person takes it off. Returns whether it was taken.
    /// </summary>
    public async ValueTask<bool> RemoveAsync(Entity player, int title)
    {
        var current = world.Get<TitleComponent>(player);

        if (current.Owned is not { } had || !had.Contains(title) || Wears(current, title))
        {
            return false;
        }

        int[] owned = [.. had.Where(e => e != title)];

        world.Set(player, current with { Owned = owned });
        world.Get<ServerSessionComponent>(player).Send(new PersonDeleteTitleResponse { Title = title });

        await factory.SaveTitleListAsync(world.Get<ActorComponent>(player).Identifier, owned);

        return true;
    }

    /// <summary>
    /// Takes every title the person has away, the ones they wear too. The client forgets its list, gets the open titles
    /// again and is told that none is chosen; those who see the person in the channel are told the title over its head is
    /// gone. Returns whether the person had anything to lose.
    /// </summary>
    public async ValueTask<bool> ClearAsync(Entity player)
    {
        var current = world.Get<TitleComponent>(player);
        var abilities = current.AbilityPrimary != 0 || current.AbilitySecondary != 0;
        var represented = current.Primary != 0 || current.Secondary != 0;

        if (current.Owned is not { Length: > 0 } && !abilities && !represented)
        {
            return false;
        }

        var session = world.Get<ServerSessionComponent>(player);
        var actor = world.Get<ActorComponent>(player);

        world.Set(player, new TitleComponent { Primary = 0, Secondary = 0 });

        // The client forgets every title it knows, the open ones too: they are told again with the list.
        session.Send(new PersonClearTitleResponse());
        Send(player);
        session.Send(new PersonUpdateTitleResponse { Ability = default, Represent = default, Result = true });

        if (abilities)
        {
            AbilitiesChanged(player);
        }

        // A maze has no channels, and there those who see the person are not told.
        if (represented && channels is { Count: > 0 } && world.Has<ChannelMemberComponent>(player))
        {
            channels.Get(player).BroadcastNearbyToOthers(player, new PersonUpdateTitleBroadcastResponse { Title = default, Actor = actor });
        }

        await factory.ClearTitlesAsync(actor.Identifier);

        return true;
    }

    /// <summary>
    /// Tells the client which titles the person has and which are open. A list longer than the client can take comes in
    /// pieces, each adding to what it already knows.
    /// </summary>
    public void Send(Entity player)
    {
        var session = world.Get<ServerSessionComponent>(player);

        foreach (var message in Messages(world.Get<TitleComponent>(player).Owned ?? [], openTitles?.OpenOf(player)))
        {
            session.Send(message);
        }
    }

    private static bool Wears(in TitleComponent current, int title)
    {
        return title == current.AbilityPrimary || title == current.AbilitySecondary || title == current.Primary || title == current.Secondary;
    }

    public static IEnumerable<PersonLoadTitleResponse> Messages(IReadOnlyList<int> owned, IReadOnlyList<int>? open = null)
    {
        var limit = PersonLoadTitleResponse.MaxListLength;
        var length = Math.Max(owned.Count, open?.Count ?? 0);

        for (var from = 0; from == 0 || from < length; from += limit)
        {
            yield return new PersonLoadTitleResponse
            {
                TitleList = owned.Skip(from).Take(limit).ToArray(),
                OpenList = open?.Skip(from).Take(limit).ToArray() ?? [],
                Result = true
            };
        }
    }
}
