using Arch.Core;
using OpenWorker.Channel;
using OpenWorker.Hotspot.Messages.Abstractions;

namespace OpenWorker.Server.Common;

/// <summary>
/// Those who see a player are the audience of the server: the channel in a district, the instance in a maze.
/// </summary>
public sealed class PlayerSight(IPlayerAudience audience) : ISightAudience
{
    public void ToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage
    {
        audience.NearbyToOthers(player, in message);
    }
}
