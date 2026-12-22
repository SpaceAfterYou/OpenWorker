using Arch.Core;
using Arch.Core.Extensions;
using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using OpenWorker.Hotspot.Modules.Channels.Enums;
using OpenWorker.DistrictServer.Server;
using OpenWorker.DistrictServer.Trade;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Hotspot.Handler.Attributes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.SocialItems;
using OpenWorker.Hotspot.Modules.Channels.Requests;
using OpenWorker.Hotspot.Modules.World.Requests;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Hotspot.Modules.World.Types;

namespace OpenWorker.DistrictServer.Services;

public sealed class ChannelService(
    World world,
    NpcManager npcManager,
    ServiceChannels serviceChannels,
    ServerChannels serverChannels,
    Trades trades,
    CommunityNetwork community,
    SocialItems objects,
    IMatchingRoster? matching = null
) :
    IHotspotHandler<WorldObjectRequest>,
    IHotspotHandler<ChannelInfoRequest>,
    IHotspotHandler<ChannelChangeRequest>
{
    public async ValueTask OnHandleAsync(ServiceHandleContext context, ChannelChangeRequest request)
    {
        // Who waits in the matching stays in the channel it waits from.
        if (matching is not null && await matching.IsWaitingAsync(world.Get<ActorComponent>(context.Player).Identifier))
        {
            if (world.IsAlive(context.Player))
            {
                serverChannels.Refuse(context.Player, MatchingCodes.NoMove);
            }

            return;
        }

        if (!world.IsAlive(context.Player))
        {
            return;
        }

        // A trade runs between two players of one channel.
        if (trades.IsTrading(context.Player))
        {
            serverChannels.Refuse(context.Player, TradeCodes.NoWorldChange);

            return;
        }

        // A party shows the channel of its members: the others are told of the new one.
        if (serverChannels.Switch(context.Player, request.Channel) is ChannelSwitchResult.Ok && world.IsAlive(context.Player))
        {
            // The objects of the old channel are left behind: the one the player put down goes.
            objects.Leave(context.Player);

            await community.ChangedAsync(context.Player);
        }
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, ChannelInfoRequest request)
    {
        await serverChannels.SendListAsync(context.Player, context.CancellationToken);
    }

    /// <summary>
    /// The client asks what is around it when it has finished loading a district or changed the channel.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, WorldObjectRequest request)
    {
        var session = world.Get<ServerSessionComponent>(context.Player);
        var channel = world.Get<ChannelMemberComponent>(context.Player);

        var npcWireList = npcManager.Collection
            .Select(e =>
            {
                var a = e.Get<ActorComponent>();
                var n = e.Get<NpcComponent>();
                return new WorldNpcListEntry(
                    a,
                    n.Position,
                    n.Rotation,
                    n.Health,
                    n.Waypoint,
                    n.Sector,
                    n.Level,
                    n.Prototype);
            })
            .ToArray();

        session.Send(new WorldOtherInfosNpcResponse { List = npcWireList });

        serviceChannels[channel.Index].SendOthers(context.Player, world);
        objects.Show(context.Player);

        return ValueTask.CompletedTask;
    }
}
