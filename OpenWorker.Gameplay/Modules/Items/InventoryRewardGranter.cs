using System.Globalization;
using Arch.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Persistent;
using OpenWorker.Domain.Stores;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Gameplay.Modules.Post;
using OpenWorker.Gameplay.Modules.Rewards;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Post;
using OpenWorker.Hotspot.Modules.Post.Responses;
using OpenWorker.Hotspot.Modules.Shop.Enums;

namespace OpenWorker.Gameplay.Modules.Items;

/// <summary>
/// Gives the rewards of the features that hand out items: into the bags of the person, with its gold, ether and battle
/// points. Experience is not money: the feature that gives it raises the level through the experience of the person.
/// <para>
/// What the bags cannot hold depends on where the reward comes from. A quest, a soul metry, a cube and a helper refuse the
/// whole reward and keep it for later, as the original does. The reward of a daily mission always goes by letter; the
/// reward of a day of attendance, of the time played and of an achievement goes into the bags, and what does not fit goes by
/// letter, with gold the purse cannot hold. The letter is one of the game, written after the reward counts as given, the
/// way the original sends it, so the feature that gives it waits for nothing. The letter of a daily mission goes to the box
/// of the person (<see cref="IPostStore.SendToPersonAsync"/>), the others to the box of its account
/// (<see cref="IPostStore.SendToAccountAsync"/>).
/// </para>
/// <para>
/// A letter the database does not take at once is kept as a pending letter (<see cref="IPostStore.SendPendingToAccountAsync"/>,
/// <see cref="IPostStore.SendPendingToPersonAsync"/>), which nobody sees, and delivered from it, to the box it was written
/// for: by the tries that follow, or, when they fail or the server stops, by <see cref="DeliverPendingAsync"/> at the next
/// start of a district. A pending letter is delivered once, by whichever comes first, so the reward is neither lost nor
/// given twice.
/// </para>
/// </summary>
public sealed partial class InventoryRewardGranter(
    InventoryService inventory,
    World world,
    IPostStore? post = null,
    TimeProvider? time = null,
    ILogger<InventoryRewardGranter>? logger = null) : IRewardGranter
{
    private const string Sender = "SoulWorker";

    /// <summary>
    /// How long a letter the database did not take waits before it is tried again; after the last wait it is given up.
    /// </summary>
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    /// <summary>
    /// The most pending letters one call of <see cref="DeliverPendingAsync"/> delivers.
    /// </summary>
    private const int PendingBatch = 100;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<InventoryRewardGranter>.Instance;

    private enum Delivery : byte
    {
        /// <summary>All of it into the bags, or none of it.</summary>
        Bag,

        /// <summary>Into the bags what fits, the rest by letter.</summary>
        BagThenLetter,

        /// <summary>The items by letter, the money into the purse.</summary>
        Letter
    }

    /// <summary>
    /// The account of the player and the person it plays.
    /// </summary>
    private readonly record struct Mailbox(int Account, int Person);

    private static Delivery DeliveryOf(RewardSource source) => source switch
    {
        RewardSource.DailyMission => Delivery.Letter,
        RewardSource.Attendance or RewardSource.PlayTime or RewardSource.Achievement => Delivery.BagThenLetter,
        _ => Delivery.Bag
    };

    /// <summary>
    /// Where the letter of a reward is written: the box of the person for a daily mission, as the original does, the box of
    /// the account for the others.
    /// </summary>
    private static bool ToPerson(RewardSource source) => source == RewardSource.DailyMission;

    public ValueTask<bool> TryGrantAsync(Entity player, Reward reward, RewardSource source, CancellationToken cancellationToken)
    {
        var delivery = DeliveryOf(source);

        // Without a post, or for a person that has no account here, nothing can go by letter.
        if (delivery == Delivery.Bag || post is null || !world.IsAlive(player) || !world.TryGet<ClaimsComponent>(player, out var claims))
        {
            return ValueTask.FromResult(TryGrant(player, reward));
        }

        // Only a letter to a person needs the person; the others go to the account.
        var hasActor = world.TryGet<ActorComponent>(player, out var actor);

        if (!hasActor && ToPerson(source))
        {
            return ValueTask.FromResult(TryGrant(player, reward));
        }

        return ValueTask.FromResult(TryGrantOrMail(player, new Mailbox(claims.Account, hasActor ? actor.Identifier : 0), reward, source, delivery));
    }

    /// <summary>
    /// Gives all of the reward or none of it.
    /// </summary>
    public bool TryGrant(Entity player, Reward reward)
    {
        if (inventory.InventoryOf(player) is null ||
            !inventory.CanReceive(player, ShopCurrency.Gold, reward.Gold) ||
            !inventory.CanReceive(player, ShopCurrency.Ether, reward.Ether) ||
            !inventory.CanReceive(player, ShopCurrency.Bp, reward.BattlePoints))
        {
            return false;
        }

        var items = ItemsOf(reward);

        if (!inventory.CanGiveAll(player, items))
        {
            return false;
        }

        foreach (var (item, count) in items)
        {
            inventory.TryGive(player, item, count);
        }

        AddCurrencies(player, reward.Gold, reward);

        return true;
    }

    /// <summary>
    /// Gives what goes into the bags and sends the rest by letter. Everything is settled before anything is given, on the
    /// loop and without waiting, so the reward is given once: what the bags take is in them when this returns, and the
    /// letter is on its way. Refused, with nothing given, only for what no letter carries: an item the tables do not know,
    /// ether or battle points the purse cannot hold.
    /// </summary>
    private bool TryGrantOrMail(Entity player, Mailbox box, Reward reward, RewardSource source, Delivery delivery)
    {
        var items = ItemsOf(reward);

        if (inventory.InventoryOf(player) is null ||
            items.Any(e => !inventory.Catalog.Exists(e.Item)) ||
            !inventory.CanReceive(player, ShopCurrency.Ether, reward.Ether) ||
            !inventory.CanReceive(player, ShopCurrency.Bp, reward.BattlePoints))
        {
            return false;
        }

        var bag = new List<(int Item, int Count)>();
        var mail = new List<(int Item, int Count)>();

        foreach (var item in items)
        {
            // An item goes whole: into the bags if it fits after those before it, else into the letter.
            if (delivery == Delivery.BagThenLetter && inventory.CanGiveAll(player, [.. bag, item]))
            {
                bag.Add(item);
            }
            else
            {
                mail.Add(item);
            }
        }

        var gold = inventory.CanReceive(player, ShopCurrency.Gold, reward.Gold) ? reward.Gold : 0;
        var mailGold = reward.Gold - gold;

        foreach (var (item, count) in bag)
        {
            // It was counted with the others, so it fits; if the bags say otherwise, it goes by letter all the same.
            if (!inventory.TryGive(player, item, count))
            {
                mail.Add((item, count));
            }
        }

        AddCurrencies(player, gold, reward);

        if (mail.Count > 0 || mailGold > 0)
        {
            // A letter carries five items at most; the gold goes with the first.
            (int Item, int Count)[][] letters = mail.Count == 0 ? [[]] : mail.Chunk(PostModuleDefines.ItemCount).ToArray();

            for (var i = 0; i < letters.Length; i++)
            {
                _ = MailAsync(player, box, source, letters[i], i == 0 ? mailGold : 0);
            }
        }

        return true;
    }

    private static List<(int Item, int Count)> ItemsOf(Reward reward)
    {
        return reward.Items
            .Where(e => e.Item > 0 && e.Count > 0)
            .Select(e => (e.Item, (int)e.Count))
            .ToList();
    }

    private void AddCurrencies(Entity player, long gold, Reward reward)
    {
        if (gold != 0)
        {
            inventory.TryAddCurrency(player, ShopCurrency.Gold, gold);
        }

        if (reward.Ether != 0)
        {
            inventory.TryAddCurrency(player, ShopCurrency.Ether, reward.Ether);
        }

        if (reward.BattlePoints != 0)
        {
            inventory.TryAddCurrency(player, ShopCurrency.Bp, reward.BattlePoints);
        }
    }

    /// <summary>
    /// Writes one letter of the reward to the box of the source and tells the person when it is in, if the person is still
    /// here. The items are made when the letter is written, with what the tables give a new item, and are taken out of the
    /// letter under serials of their own. A letter that is not written at once is kept pending and delivered from there.
    /// Every write is under one serial of the letter, so a write whose answer was lost is found by the next instead of
    /// written twice.
    /// </summary>
    private async Task MailAsync(Entity player, Mailbox box, RewardSource source, (int Item, int Count)[] items, long gold)
    {
        PostPersistent? letter = null;
        PostPersistent? pending = null;
        long serial = 0;

        for (var attempt = 0; letter is null; attempt++)
        {
            try
            {
                if (serial == 0)
                {
                    serial = await post!.ReserveSerialAsync(CancellationToken.None);
                }

                if (attempt == 0)
                {
                    letter = await WriteAsync(box, source, serial, gold, await MakeAsync(items), pending: false);

                    continue;
                }

                // Each item with its count only: the items are made when the letter is delivered.
                pending ??= await WriteAsync(box, source, serial, gold,
                    items.Select(e => new PostItemPersistent { Item = e.Item, Count = (short)e.Count }).ToList(), pending: true);

                // The letter itself when an earlier write landed after all.
                letter = (pending.State & PostState.Pending) == 0 ? pending : await DeliverAsync(pending.Id, items);

                if (letter is null)
                {
                    // Another server delivered it.
                    return;
                }
            }

            catch (Exception e) when (attempt == 0)
            {
                // The pending letter is written at once.
                LogLetterRetried(e, box.Person, box.Account, source, 1);
            }

            catch (Exception e) when (attempt <= RetryDelays.Length)
            {
                LogLetterRetried(e, box.Person, box.Account, source, attempt + 1);

                await Task.Delay(RetryDelays[attempt - 1], _time);
            }

            catch (Exception e)
            {
                if (pending is not null)
                {
                    LogLetterPending(e, box.Person, box.Account, source, pending.Id);
                }
                else
                {
                    LogLetterLost(e, box.Person, box.Account, source, gold, string.Join(", ", items.Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Item} x {x.Count}"))));
                }

                return;
            }
        }

        await TellAsync(player, box, letter);
    }

    private Task<PostPersistent> WriteAsync(Mailbox box, RewardSource source, long serial, long gold, List<PostItemPersistent> items, bool pending)
    {
        var (title, body, row) = Text(source);

        if (ToPerson(source))
        {
            var draft = new PostPersonDraft(box.Person, Sender, title, body, gold, items, GameLetters.PersonKind, row) { Serial = serial };

            return pending ? post!.SendPendingToPersonAsync(draft, CancellationToken.None) : post!.SendToPersonAsync(draft, CancellationToken.None);
        }

        var forAccount = new PostAccountDraft(box.Account, Sender, title, body, gold, items, GameLetters.AccountKind, row) { Serial = serial };

        return pending ? post!.SendPendingToAccountAsync(forAccount, CancellationToken.None) : post!.SendToAccountAsync(forAccount, CancellationToken.None);
    }

    /// <summary>
    /// Delivers the pending letters of rewards written before a moment: those whose server stopped, or gave them up, before
    /// they were written. Runs on the world loop, which makes the items. Tells how many were delivered here.
    /// </summary>
    public async Task<int> DeliverPendingAsync(DateTime writtenBefore, CancellationToken cancellationToken)
    {
        if (post is null)
        {
            return 0;
        }

        var delivered = 0;

        foreach (var letter in await post.ListPendingAsync(writtenBefore, PendingBatch, cancellationToken))
        {
            try
            {
                if (await DeliverAsync(letter.Id, letter.Items.Select(e => (e.Item, (int)e.Count)).ToArray()) is not null)
                {
                    delivered++;
                }
            }

            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogPendingNotDelivered(e, letter.ReceiverId, letter.ReceiverAccountId, letter.Id);
            }
        }

        return delivered;
    }

    private async Task<PostPersistent?> DeliverAsync(long pending, (int Item, int Count)[] items)
    {
        return await post!.DeliverPendingAsync(pending, await MakeAsync(items), CancellationToken.None);
    }

    private async Task<List<PostItemPersistent>> MakeAsync((int Item, int Count)[] items)
    {
        await inventory.EnsureSerialsAsync(items.Select(e => (e.Item, 1)));

        if (!inventory.CanMake(items.Length))
        {
            throw new ItemSerialsExhaustedException();
        }

        return items.Select(e => PostLetters.Attach(inventory.Create(e.Item, e.Count), (short)e.Count)).ToList();
    }

    private static (string Title, string Body, byte Row) Text(RewardSource source)
    {
        // The client has a row for the reward of a daily mission and none for the others: those letters show their own text.
        return source switch
        {
            RewardSource.DailyMission => ("[System] Daily Mission Completion Reward",
                "[Daily Mission] Your completion reward has arrived. Please clear some space in your inventory to claim the attachment.",
                GameLetters.DailyMissionReward),
            RewardSource.PlayTime => ("[System] Play Time Reward",
                "Your inventory had no room for all of your play time reward, so the rest is kept here. Please clear some space in your inventory to claim the attachment.",
                GameLetters.OwnText),
            RewardSource.Achievement => ("[System] Achievement Reward",
                "Your inventory had no room for all of your achievement reward, so the rest is kept here. Please clear some space in your inventory to claim the attachment.",
                GameLetters.OwnText),
            _ => ("[System] Attendance Reward",
                "Your inventory had no room for all of your attendance reward, so the rest is kept here. Please clear some space in your inventory to claim the attachment.",
                GameLetters.OwnText)
        };
    }

    private async Task TellAsync(Entity player, Mailbox box, PostPersistent letter)
    {
        var toPerson = letter.Kind == PostKind.Person;
        int unread;

        try
        {
            var (mine, shared) = await post!.CountUnreadAsync(box.Person, box.Account);

            unread = toPerson ? mine : shared;
        }

        catch (Exception e)
        {
            // The letter is in; the person sees it when the post is opened.
            LogNotTold(e, box.Person, box.Account, letter.Id);

            return;
        }

        if (!world.IsAlive(player) || !world.Has<ServerSessionComponent>(player))
        {
            return;
        }

        var session = world.Get<ServerSessionComponent>(player);
        var count = (short)Math.Min(unread, short.MaxValue);

        if (toPerson)
        {
            session.Send(new PostRecvResponse { PostCount = count, Value = PostLetters.Received(letter) });
        }
        else
        {
            session.Send(new PostAccountRecvResponse { PostCount = count, Value = PostLetters.Account(letter) });
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The letter with a reward from {Source} for person {Person} of account {Account} was not written (attempt {Attempt}); it is tried again")]
    private partial void LogLetterRetried(Exception exception, int person, int account, RewardSource source, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The letter with a reward from {Source} for person {Person} of account {Account} is kept as pending letter {Letter}; a district delivers it at its next start")]
    private partial void LogLetterPending(Exception exception, int person, int account, RewardSource source, long letter);

    [LoggerMessage(Level = LogLevel.Error, Message = "The pending letter {Letter} for person {Person} or account {Account} was not delivered; it is tried again later")]
    private partial void LogPendingNotDelivered(Exception exception, int? person, int? account, long letter);

    [LoggerMessage(Level = LogLevel.Error, Message = "The letter with a reward from {Source} for person {Person} of account {Account} is lost: {Gold} gold, items {Items}")]
    private partial void LogLetterLost(Exception exception, int person, int account, RewardSource source, long gold, string items);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Person {Person} of account {Account} was not told of the letter {Letter} with a reward")]
    private partial void LogNotTold(Exception exception, int person, int account, long letter);
}
