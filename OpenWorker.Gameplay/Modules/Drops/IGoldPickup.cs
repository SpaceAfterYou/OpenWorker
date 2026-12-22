using Arch.Core;

namespace OpenWorker.Gameplay.Modules.Drops;

/// <summary>
/// Hears of the money a player picks up from the ground, on a server where something answers to it.
/// </summary>
public interface IGoldPickup
{
    /// <returns>The money the player gets on top of what it picks up.</returns>
    int Gathered(Entity player, int gold);
}
