using OpenWorker.Res.Attributes;

namespace OpenWorker.UpdateContent.Res.Rows;

/// <summary>
/// The server's own <c>tb_soul_metry</c>: how often each object of a soul metry shows up in its maze, which the client's table
/// leaves out. The rest of the row is read to reach its end.
/// </summary>
[BinaryResourceTable("tb_soul_metry", Server = true)]
public readonly struct SoulMetryChanceRow
{
    /// <summary>The objects a row has room for.</summary>
    public const int Places = 5;

    public SoulMetryChanceRow(BinaryReader reader)
    {
        Id = reader.ReadInt16();

        // The bit of the finished ones, then the maze and the object of each place.
        reader.ReadBytes(sizeof(ushort) + Places * (sizeof(ushort) + sizeof(uint)));

        Chances = new ushort[Places];

        for (var i = 0; i < Places; i++)
        {
            Chances[i] = reader.ReadUInt16();
        }

        // The kinds, the items and the counts of the two rewards.
        reader.ReadBytes(2 * (sizeof(byte) + sizeof(uint) + sizeof(byte)));
    }

    public short Id { get; }

    /// <summary>The chance of the object of each place, in ten thousandths.</summary>
    public ushort[] Chances { get; }
}
