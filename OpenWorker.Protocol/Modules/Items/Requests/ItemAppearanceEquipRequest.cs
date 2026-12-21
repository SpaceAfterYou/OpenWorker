using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.Attributes;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Modules.Items.Requests;

/// <summary>
/// The look the player picked in the appearance window: one appearance for each of the four slots, 0 for a slot left bare.
/// </summary>
[WireMessage]
[HotspotMessage(Group, (byte)Command, HotspotMessageDirection.Request)]
public readonly partial struct ItemAppearanceEquipRequest : IRequestHotspotMessage
{
    private const GroupOpcode Group = GroupOpcode.Item;
    private const ItemOpcode Command = ItemOpcode.AppearanceEquip;

    public ushort HairStyle { get; }

    public ushort HairColor { get; }

    public ushort EyeColor { get; }

    public ushort SkinColor { get; }

    public MessageOpcode Opcode => new(Group, (byte)Command);
}
