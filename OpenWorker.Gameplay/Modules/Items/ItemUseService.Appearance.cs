using Arch.Core;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Hotspot.Modules.Items.Responses;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Items;

public sealed partial class ItemUseService
{
    // The group of the classify table that holds the items of an appearance: one subgroup for each slot of the look.
    private const int AppearanceGroup = 19;

    /// <summary>
    /// An item of an appearance gives the person that appearance, for the time the item names (for good when it names none).
    /// A person who owns it already keeps the item.
    /// </summary>
    private ItemUseResult UseAppearance(Entity player, ItemInstance item, ItemRow row)
    {
        if (appearances is null)
        {
            return ItemUseResult.Refused();
        }

        var grant = appearances.Grant(player, row.Model, row.UsePeriodValue);

        if (grant != AppearanceGrant.Granted)
        {
            return ItemUseResult.Refused(grant == AppearanceGrant.AlreadyOwned ? ItemUseCodes.AppearanceOwned : ItemUseCodes.NotUsable);
        }

        inventory.Spend(player, item, 1);
        Tell(player, new ItemUseResponse { Item = item.Item, Gain = new ItemUseGainValue { Items = [] } });

        return ItemUseResult.Used();
    }
}
