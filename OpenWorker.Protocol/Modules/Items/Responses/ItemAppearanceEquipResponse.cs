using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.Attributes;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Modules.Items.Responses;

/// <summary>
/// The look an actor wears now, one appearance for each of the four slots, 0 for a slot left bare. The player who changed it
/// and the players who see it are told, and the client redraws that actor.
/// </summary>
[WireMessage]
[HotspotMessage(Group, (byte)Command, HotspotMessageDirection.Response)]
public readonly partial struct ItemAppearanceEquipResponse : IResponseHotspotMessage
{
    private const GroupOpcode Group = GroupOpcode.Item;
    private const ItemOpcode Command = ItemOpcode.AppearanceEquip;

    public MessageOpcode Opcode => new(Group, (byte)Command);

    public required int Actor { get; init; }

    public required ushort HairStyle { get; init; }

    public required ushort HairColor { get; init; }

    public required ushort EyeColor { get; init; }

    public required ushort SkinColor { get; init; }
}
