using OpenWorker.Extensions;
using OpenWorker.Res.Attributes;

namespace OpenWorker.UpdateContent.Res.Rows;

/// <summary>
/// The server's own <c>tb_Akashic_Records</c>: the effect group of a card, which the client's copy leaves out. Cards of one
/// group give the same effect, so a person keeps only one of them in its quick slots. The rest of the row is read to reach
/// its end.
/// </summary>
[BinaryResourceTable("tb_Akashic_Records", Server = true, Optional = true)]
public readonly struct AkashicEffectRow
{
    public AkashicEffectRow(BinaryReader reader)
    {
        Id = reader.ReadInt32();

        // The name, then the family of the card.
        reader.ReadUtf16UnicodeStringWithoutTerminator();
        reader.ReadUInt32();

        EffectGroup = reader.ReadInt32();

        // Its place in the book, kind, cash kind, rank, rarity and whether it is hidden.
        reader.ReadBytes(sizeof(ushort) + 5 * sizeof(byte));

        // The name of its effect file.
        reader.ReadUtf16UnicodeStringWithoutTerminator();

        // The group of its actions, the kind of combo it counts, the skill the player uses, the condition and chance a passive card
        // takes effect by, the skill, the cooldown with its group, whether it is kept, the cooldown of all cards and the limit.
        reader.ReadBytes(sizeof(ushort) + sizeof(byte) + sizeof(uint) + sizeof(byte) + sizeof(ushort) + 3 * sizeof(uint) + sizeof(byte)
            + sizeof(ushort) + sizeof(byte));

        // Taking it apart, the experience it gives, its points of combining, its gold and the experience it needs, the highest
        // level, the lease, the gold it costs and sends, the base experience and what the making of its group asks for.
        reader.ReadBytes(5 * sizeof(uint) + sizeof(byte) + 5 * sizeof(uint) + sizeof(byte) + sizeof(uint));
    }

    public AkashicEffectRow(int id, int effectGroup)
    {
        Id = id;
        EffectGroup = effectGroup;
    }

    /// <summary>The card: the same number as its row of the client's table.</summary>
    public int Id { get; }

    /// <summary>The group of the effect the card gives. Cards of one group may not be in the quick slots together.</summary>
    public int EffectGroup { get; }
}
