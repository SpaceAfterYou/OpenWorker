using OpenWorker.Res.Attributes;

namespace OpenWorker.UpdateContent.Res.Rows;

/// <summary>
/// The server's own <c>tb_Gesture</c>: how a hero comes by each gesture, which the client's copy does not say. The table
/// lists far more gestures than the client's, the ones a costume set gives among them.
/// </summary>
[BinaryResourceTable("tb_Gesture", Server = true)]
public readonly struct GestureGainRow
{
    /// <summary>A gesture every hero of its class has.</summary>
    public const ushort Free = 0;

    public GestureGainRow(BinaryReader reader)
    {
        Id = reader.ReadUInt16();
        Class = reader.ReadByte();
        LevelLimit = reader.ReadByte();
        Starting = reader.ReadByte();
        CoolDown = reader.ReadInt32();
        GlobalCoolDown = reader.ReadUInt16();
        Kind = reader.ReadByte();
        Gain = reader.ReadUInt16();
    }

    public ushort Id { get; }

    public byte Class { get; }

    public byte LevelLimit { get; }

    /// <summary>1 in every row.</summary>
    public byte Starting { get; }

    /// <summary>Milliseconds before the gesture may be made again.</summary>
    public int CoolDown { get; }

    /// <summary>Milliseconds before any gesture may be made again.</summary>
    public ushort GlobalCoolDown { get; }

    /// <summary>1 a gesture of peace, 2 one of battle.</summary>
    public byte Kind { get; }

    /// <summary><see cref="Free"/>, or how the gesture is given: by a costume set.</summary>
    public ushort Gain { get; }
}
