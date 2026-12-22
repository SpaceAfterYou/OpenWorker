using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Items;

/// <summary>
/// What became of a request to set the quick slots.
/// </summary>
public enum QuickSlotUpdate
{
    /// <summary>Every slot holds what the client asked for.</summary>
    Stored,

    /// <summary>An item slot asked for an item the person has none of: it is empty, and the other slots hold what was asked.</summary>
    Emptied,

    /// <summary>Two of the cards give one effect, the same card twice included: nothing changed. A client sends it in good faith.</summary>
    Overlap,

    /// <summary>The request names a card or an item the tables do not know, which no client sends: nothing changed.</summary>
    Refused
}

/// <summary>
/// The quick slots of a person: five for the cards of its akashic record book and two for items of its bags. The client sends
/// the whole set at every change. A card must be one the tables know, and no two of the cards may give the same effect; an
/// item must be one the tables know. What the person has not got (a card out of the book, an item it has used up) is emptied,
/// as the original does when it loads the slots, and the client is shown the slots as they are kept. The client has no table of
/// the effects, so it may send two cards of one effect in good faith: that is told to it and not held against it.
/// </summary>
public sealed class QuickSlots
{
    /// <summary>The client's own message for a quick slot change that did not go through as asked.</summary>
    public const ushort UpdateFailed = 52109;

    public const int CardSlots = 5;

    public const int ItemSlots = 2;

    private readonly InventoryService _inventory;
    private readonly IItemField _field;
    private readonly RowIndex<int, AkashicRecordsRow> _cards;
    private readonly RowIndex<int, AkashicEffectRow> _effects;

    public QuickSlots(InventoryService inventory, ReadOnlyCollection<AkashicRecordsRow> cards, ReadOnlyCollection<AkashicEffectRow> effects, IItemField field)
    {
        _inventory = inventory;
        _field = field;
        _cards = cards.IndexBy(e => e.Id);
        _effects = effects.IndexBy(e => e.Id);
    }

    /// <summary>
    /// Puts the cards the client asked for into the quick slots of the book. A card that is not in the book leaves its slot
    /// empty and is no failure, for the client keeps a card it has taken apart in its own table and the slots told put it right.
    /// Two cards of one effect change nothing; a card the tables do not know refuses the whole request, wherever it stands in it.
    /// </summary>
    public QuickSlotUpdate SetCards(Entity player, ReadOnlySpan<int> asked)
    {
        if (_inventory.InventoryOf(player) is not { } bag)
        {
            return QuickSlotUpdate.Refused;
        }

        var kept = new int[CardSlots];
        var effects = new HashSet<int>(CardSlots);
        var overlap = false;

        for (var slot = 0; slot < kept.Length && slot < asked.Length; slot++)
        {
            var card = asked[slot];

            if (card == 0)
            {
                continue;
            }

            if (!_cards.TryGet(card, out var row))
            {
                return QuickSlotUpdate.Refused;
            }

            if (bag.AkashicRecords.At(row.Position)?.Card != card)
            {
                continue;
            }

            if (!effects.Add(EffectOf(card)))
            {
                // Read on: a card the tables do not know refuses the request all the same.
                overlap = true;

                continue;
            }

            kept[slot] = card;
        }

        if (overlap)
        {
            return QuickSlotUpdate.Overlap;
        }

        // A card whose slot gets something else, or nothing, takes its buff with it, also when it moves to another slot.
        for (var slot = 0; slot < kept.Length && slot < bag.QuickSlotCards.Length; slot++)
        {
            if (bag.QuickSlotCards[slot] != kept[slot])
            {
                TakeBuffOf(player, bag.QuickSlotCards[slot]);
            }
        }

        bag.QuickSlotCards = kept;
        bag.MarkChanged();

        return QuickSlotUpdate.Stored;
    }

    /// <summary>
    /// Puts the items the client asked for into the two quick slots of the bags. An item the person has none of leaves its slot
    /// empty; one the tables do not know refuses the whole request. The same item may be in both slots.
    /// </summary>
    public QuickSlotUpdate SetItems(Entity player, ReadOnlySpan<int> asked)
    {
        if (_inventory.InventoryOf(player) is not { } bag)
        {
            return QuickSlotUpdate.Refused;
        }

        var kept = new int[ItemSlots];
        var emptied = false;

        for (var slot = 0; slot < kept.Length && slot < asked.Length; slot++)
        {
            var item = asked[slot];

            if (item == 0)
            {
                continue;
            }

            if (!_inventory.Catalog.Exists(item))
            {
                return QuickSlotUpdate.Refused;
            }

            if (_inventory.CountOf(player, item) < 1)
            {
                emptied = true;

                continue;
            }

            kept[slot] = item;
        }

        bag.QuickSlotItems = kept;
        bag.MarkChanged();

        return emptied ? QuickSlotUpdate.Emptied : QuickSlotUpdate.Stored;
    }

    /// <summary>
    /// A card has left the book: the slots that held it are emptied and its buff is taken away. The slots are replaced, not
    /// edited, for what reads them (the passive cards of a maze) reads them again when they change. False when no slot held the
    /// card.
    /// </summary>
    public bool Release(Entity player, Inventory bag, int card)
    {
        if (card == 0 || Array.IndexOf(bag.QuickSlotCards, card) < 0)
        {
            return false;
        }

        TakeBuffOf(player, card);

        bag.QuickSlotCards = [.. bag.QuickSlotCards.Select(e => e == card ? 0 : e)];
        bag.MarkChanged();

        return true;
    }

    /// <summary>
    /// Empties the slots of the cards the book does not hold, for slots read from storage.
    /// </summary>
    public static void KeepBooked(Inventory bag)
    {
        if (bag.QuickSlotCards.Any(card => card != 0 && !bag.AkashicRecords.Records.Exists(e => e.Card == card)))
        {
            bag.QuickSlotCards = [.. bag.QuickSlotCards.Select(card => bag.AkashicRecords.Records.Exists(e => e.Card == card) ? card : 0)];
            bag.MarkChanged();
        }
    }

    private void TakeBuffOf(Entity player, int card)
    {
        if (_cards.TryGet(card, out var row) && row.Buff != 0)
        {
            _field.TakeBuff(player, row.Buff & ushort.MaxValue);
        }
    }

    /// <summary>
    /// The effect a card gives: its group, or the card itself when the server has no group for it.
    /// </summary>
    private int EffectOf(int card)
    {
        return _effects.TryGet(card, out var effect) && effect.EffectGroup != 0 ? effect.EffectGroup : card;
    }
}
