using OpenWorker.Extensions;
using OpenWorker.Res.Attributes;

namespace OpenWorker.UpdateContent.Res.Rows;

/// <summary>
/// What an echelon level gives, from the server's own <c>tb_Echelon</c>: the booster that goes with it and whether it is the
/// last one. The client's table has the experience each level asks for, and it is the one read for it.
/// </summary>
[BinaryResourceTable("tb_Echelon", Server = true)]
public readonly struct EchelonRuleRow
{
    /// <summary>
    /// What the column that marks the last level holds on that level.
    /// </summary>
    private const byte LastMark = 2;

    public EchelonRuleRow(BinaryReader reader)
    {
        Id = reader.ReadByte();

        // The name and the tooltip of the level, and the two icons.
        reader.ReadInt16();
        reader.ReadInt16();
        reader.ReadUtf16UnicodeStringWithoutTerminator();
        reader.ReadUtf16UnicodeStringWithoutTerminator();

        // The experience of the level in the scale of the server's own table.
        reader.ReadInt32();

        Booster = reader.ReadUInt16();
        Last = reader.ReadByte() == LastMark;

        // The title the level gives.
        reader.ReadUInt32();
    }

    /// <summary>
    /// The echelon level.
    /// </summary>
    public byte Id { get; }

    /// <summary>
    /// The booster a character below the level that starts the echelon gets while the account is on this level.
    /// </summary>
    public ushort Booster { get; }

    /// <summary>
    /// No level comes after this one: it takes no more experience.
    /// </summary>
    public bool Last { get; }
}
