namespace OpenWorker.Hotspot.Modules.Items.Types;

public static class ItemModuleDefines
{
    public const int EquipCount = 6;

    public const int EquippedItemCount = 13;
    public const int OptionCount = 5;

    /// <summary>
    /// How many gems, or broaches, the client takes from one message: it reads the count as a signed byte and, for a count
    /// below zero, reads none.
    /// </summary>
    public const int MaxGemList = sbyte.MaxValue;
}