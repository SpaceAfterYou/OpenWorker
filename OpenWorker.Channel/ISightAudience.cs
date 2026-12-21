using Arch.Core;
using OpenWorker.Hotspot.Messages.Abstractions;

namespace OpenWorker.Channel;

/// <summary>
/// Who sees a player, which only the server knows: in a district the players around it in its channel, in a maze the
/// players of its instance. A service of this assembly that must tell them what changed on the player asks it.
/// </summary>
public interface ISightAudience
{
    /// <summary>
    /// To everybody who sees the player, but not the player.
    /// </summary>
    void ToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage;
}
