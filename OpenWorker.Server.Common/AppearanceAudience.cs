using Arch.Core;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Hotspot.Modules.Items.Responses;

namespace OpenWorker.Server.Common;

/// <summary>
/// The look a player wears is told to the players who see it.
/// </summary>
public sealed class AppearanceAudience(IPlayerAudience audience) : IAppearanceAudience
{
    public void ToOthers(Entity player, in ItemAppearanceEquipResponse notice)
    {
        audience.NearbyToOthers(player, notice);
    }
}
