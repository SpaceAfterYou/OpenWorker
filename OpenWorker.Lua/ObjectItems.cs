using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Lua;

/// <summary>
/// What using an object asks of the bags of the player: an item the player must hold, one the use takes and one it gives.
/// An item of 0 is none; the row of a table that names an item with no count, or a count below one, asks nothing of it.
/// </summary>
public readonly record struct ObjectItems(int Check, int CheckCount, int Take, int TakeCount, int Give, int GiveCount)
{
    /// <summary>
    /// Whether using the object asks nothing of the bags.
    /// </summary>
    public bool IsNone => Check == 0 && Take == 0 && Give == 0;

    /// <summary>
    /// What the row of the object asks of the bags.
    /// </summary>
    public static ObjectItems Of(InteractionObjectRow row)
    {
        var check = row.CheckItem > 0 && row.CheckItemCount > 0;
        var take = row.RemoveItem > 0 && row.RemoveItemCount > 0;
        var give = row.AddItem > 0 && row.AddItemCount > 0;

        return new ObjectItems(
            check ? row.CheckItem : 0,
            check ? row.CheckItemCount : 0,
            take ? row.RemoveItem : 0,
            take ? row.RemoveItemCount : 0,
            give ? row.AddItem : 0,
            give ? row.AddItemCount : 0);
    }
}
