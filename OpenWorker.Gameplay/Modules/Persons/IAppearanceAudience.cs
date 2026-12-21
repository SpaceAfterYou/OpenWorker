using Arch.Core;
using OpenWorker.Hotspot.Modules.Items.Responses;

namespace OpenWorker.Gameplay.Modules.Persons;

/// <summary>
/// Who is told, besides a player, that the look of the player changed: the players who see it.
/// </summary>
public interface IAppearanceAudience
{
    void ToOthers(Entity player, in ItemAppearanceEquipResponse notice);
}

/// <summary>
/// A server where nobody sees the look of another player.
/// </summary>
public sealed class NoAppearanceAudience : IAppearanceAudience
{
    public void ToOthers(Entity player, in ItemAppearanceEquipResponse notice)
    {
    }
}
