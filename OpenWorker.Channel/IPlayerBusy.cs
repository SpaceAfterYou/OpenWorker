using Arch.Core;

namespace OpenWorker.Channel;

/// <summary>
/// Whether a server holds a player at something other players are part of, which must not be broken into: an exchange with
/// another player or a private shop. Only the district has them, so it gives this; a server without one is never asked.
/// </summary>
public interface IPlayerBusy
{
    bool IsBusy(Entity player);
}
