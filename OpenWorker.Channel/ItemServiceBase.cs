using Arch.Core;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Items.Requests;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Hotspot.Modules.System.Responses;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Helpers.Types;
using OpenWorker.Domain.Components;

namespace OpenWorker.Channel;

/// <summary>
/// The requests of the client about its inventory. A district and a maze answer them the same way.
/// </summary>
public abstract class ItemServiceBase(
    World world,
    InventoryService inventory,
    ItemUseService use,
    AppearanceManager appearances,
    QuickSlots quickSlots,
    HandlerExecutor errors) :
    IHotspotHandler<ItemInventoryInfoRequest>,
    IHotspotHandler<ItemBankInfoRequest>,
    IHotspotHandler<ItemMoveRequest>,
    IHotspotHandler<ItemCombineRequest>,
    IHotspotHandler<ItemDivideRequest>,
    IHotspotHandler<ItemBreakRequest>,
    IHotspotHandler<ItemUseRequest>,
    IHotspotHandler<ItemAddSlotRequest>,
    IHotspotHandler<ItemLineUpRequest>,
    IHotspotHandler<ItemUpdateQuickslotCardRequest>,
    IHotspotHandler<ItemUpdateQuickslotItemRequest>,
    IHotspotHandler<ItemAppearanceEquipRequest>
{
    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemInventoryInfoRequest request)
    {
        var player = context.Player;

        if (inventory.InventoryOf(player) is not { } bag)
        {
            return ValueTask.CompletedTask;
        }

        var session = world.Get<ServerSessionComponent>(player);

        session.Send(inventory.DescribeSlots(player, request.IdentifierList));
        session.Send(new ItemInventoryInfoResponse { List = inventory.ListItems(player, request.IdentifierList) });

        // The client asks for the bags once it is in the game, which is also when it wants its quick slots.
        if (request.IdentifierList.Contains(StorageGroup.Common))
        {
            session.Send(new ItemLoadQuickslotResponse { Cards = bag.QuickSlotCards, Items = bag.QuickSlotItems });
            session.Send(new ItemAkashicRecordLoadResponse { Records = bag.AkashicRecords.Values() });

            // And the gems and broaches of all the items, which the items themselves only count.
            if (inventory.ListSockets(player) is { Length: > 0 } sockets)
            {
                session.Send(new ItemSocketLoadResponse { Sockets = sockets });
            }

            if (inventory.ListBroaches(player) is { Length: > 0 } broaches)
            {
                session.Send(new ItemBroachLoadResponse { Broaches = broaches });
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemBankInfoRequest request)
    {
        var player = context.Player;

        if (inventory.InventoryOf(player) is null)
        {
            return ValueTask.CompletedTask;
        }

        var session = world.Get<ServerSessionComponent>(player);

        session.Send(inventory.DescribeSlots(player, request.IdentifierList));
        session.Send(new ItemBankInfoResponse { List = inventory.ListItems(player, request.IdentifierList) });

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemMoveRequest request)
    {
        var bag = inventory.InventoryOf(context.Player);
        var moving = bag?.At(request.Src.Storage, request.Src.Index);

        // A memory place of the equipment takes no item, and gives none, until an item has opened it.
        foreach (var (storage, slot) in (ReadOnlySpan<(StorageGroup, short)>)[(request.Src.Storage, request.Src.Index), (request.Dest.Storage, request.Dest.Index)])
        {
            if (ItemUseService.IsMemoryPlace(storage, slot) && !use.IsMemoryPlaceOpen(context.Player, slot))
            {
                RefuseMove(context.Player, ItemUseService.PlaceShut);

                return ValueTask.CompletedTask;
            }
        }

        if (MoveHeldBack(context.Player, request.Src, request.Dest) is var held and not 0)
        {
            RefuseMove(context.Player, held);

            return ValueTask.CompletedTask;
        }

        inventory.Move(context.Player, request.Src, request.Dest);

        // The others see what the player wears: the worn slots of a move that took place.
        if (bag is null || moving is null || bag.At(request.Dest.Storage, request.Dest.Index) != moving)
        {
            return ValueTask.CompletedTask;
        }

        var worn = new List<StorageValue>(2);

        foreach (var (storage, slot) in (ReadOnlySpan<(StorageGroup, short)>)[(request.Src.Storage, request.Src.Index), (request.Dest.Storage, request.Dest.Index)])
        {
            if (IsWorn(storage))
            {
                worn.Add(new StorageValue { Storage = storage, Slot = slot, Item = bag.At(storage, slot)?.ToValue() ?? HelperValue.NoItem });
            }
        }

        if (worn.Count > 0)
        {
            WornChanged(context.Player, new ItemMoveBtResponse { Actor = world.Get<ActorComponent>(context.Player).Identifier, Slots = worn });
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The places whose items the others see on the player: the look, the gear (the weapon among it) and the costume look.
    /// </summary>
    private static bool IsWorn(StorageGroup storage) => storage is StorageGroup.ShapeEquip or StorageGroup.AbilityEquip or StorageGroup.LookEquip;

    /// <summary>
    /// Tells the players who see the player what it now wears; the server knows who they are.
    /// </summary>
    protected abstract void WornChanged(Entity player, ItemMoveBtResponse notice);

    /// <summary>
    /// The code a move is refused with for what the server holds the items for; zero when nothing holds them.
    /// </summary>
    protected virtual ushort MoveHeldBack(Entity player, MoveItemValue src, MoveItemValue dest) => 0;

    private void RefuseMove(Entity player, ushort code)
    {
        if (world.Has<ServerSessionComponent>(player))
        {
            world.Get<ServerSessionComponent>(player).Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Item, ItemOpcode.Move), code));
        }
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemCombineRequest request)
    {
        inventory.Combine(context.Player, request.Src, request.Dest, request.Count);

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemDivideRequest request)
    {
        inventory.Divide(context.Player, request.Src, request.DestStorage, request.DestIndex, request.Count);

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemBreakRequest request)
    {
        inventory.Break(context.Player, request.Storage, request.Index, request.Serial, request.Count);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Tells the players who see the player which item it used and from which slot: they play its motion, and the player's
    /// own client starts the cooldown of the slot.
    /// </summary>
    protected abstract void ItemUsed(Entity player, ItemUseBtResponse notice);

    /// <summary>
    /// The player has used up an item, whether the others see it or not.
    /// </summary>
    protected virtual void ItemSpent(Entity player, int item)
    {
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, ItemUseRequest request)
    {
        var result = await use.UseAsync(context.Player, request.Storage, request.Slot, request.Serial.Number, context.CancellationToken);

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        if (!result.Ok)
        {
            world.Get<ServerSessionComponent>(context.Player).Send(new ErrorMessageResponse(
                MessageOpcode.From(GroupOpcode.Item, ItemOpcode.Use),
                result.Error));

            return;
        }

        ItemSpent(context.Player, result.Item);

        if (result.Motion)
        {
            ItemUsed(context.Player, new ItemUseBtResponse
            {
                Actor = world.Get<ActorComponent>(context.Player).Identifier,
                Item = result.Item,
                Slot = result.Slot
            });
        }
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemAddSlotRequest request)
    {
        inventory.GradeUp(context.Player, request.Storage);

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemLineUpRequest request)
    {
        inventory.LineUp(context.Player, request.Storage);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Whether the person may not set its cards where it stands. Its request gets no answer: the client sets nothing until it
    /// is told the slots, so its dialog stays as it was.
    /// </summary>
    protected virtual bool CardSlotsLocked(Entity player) => false;

    /// <summary>
    /// The player sets the cards of its quick slots. The client is shown the slots as they are kept; two cards of one effect
    /// come with its message, and a card the tables do not know counts against the budget of the session as well.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemUpdateQuickslotCardRequest request)
    {
        if (CardSlotsLocked(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        if (inventory.InventoryOf(context.Player) is not { } bag)
        {
            Refuse(context.Player, request.Opcode);

            return ValueTask.CompletedTask;
        }

        var update = quickSlots.SetCards(context.Player, request.Cards);

        Answer(context.Player, request.Opcode, update, new ItemUpdateQuickslotCardResponse { Cards = bag.QuickSlotCards });

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player sets the items of its quick slots. An item it has none of is told with the client's message and left out.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemUpdateQuickslotItemRequest request)
    {
        if (inventory.InventoryOf(context.Player) is not { } bag)
        {
            Refuse(context.Player, request.Opcode);

            return ValueTask.CompletedTask;
        }

        var update = quickSlots.SetItems(context.Player, request.Items);

        Answer(context.Player, request.Opcode, update, new ItemUpdateQuickslotItemResponse { Items = bag.QuickSlotItems });

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Tells the client how its quick slots stand. A change that did not go through as asked comes with the client's own
    /// message before the slots. Only a value no client sends counts against the budget of the session.
    /// </summary>
    private void Answer<T>(Entity player, MessageOpcode opcode, QuickSlotUpdate update, T slots) where T : struct, IResponseHotspotMessage
    {
        var session = world.Get<ServerSessionComponent>(player);

        if (update != QuickSlotUpdate.Stored)
        {
            session.Send(new ErrorMessageResponse(opcode, QuickSlots.UpdateFailed));
        }

        session.Send(slots);

        // The last, for it may close the session.
        if (update == QuickSlotUpdate.Refused)
        {
            errors.Charge(player, opcode, HandlerErrorReason.Violation);
        }
    }

    /// <summary>
    /// Tells a person that has no inventory that its quick slots did not change, so that its dialog does not wait.
    /// </summary>
    private void Refuse(Entity player, MessageOpcode opcode)
    {
        world.Get<ServerSessionComponent>(player).Send(new ErrorMessageResponse(opcode, QuickSlots.UpdateFailed));
    }

    /// <summary>
    /// The player picks the look it wears: what it owns of the four appearances it asks for is put on, and the player and
    /// everybody who sees it are told the look. A player whose appearances are not loaded is refused.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, ItemAppearanceEquipRequest request)
    {
        if (!appearances.Equip(context.Player, request.HairStyle, request.HairColor, request.EyeColor, request.SkinColor) &&
            world.TryGet<ServerSessionComponent>(context.Player, out var session))
        {
            session.Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Item, ItemOpcode.AppearanceEquip), InventoryService.Refused));
        }

        return ValueTask.CompletedTask;
    }
}
