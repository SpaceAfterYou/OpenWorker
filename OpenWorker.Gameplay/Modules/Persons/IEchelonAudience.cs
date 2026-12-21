using Arch.Core;

namespace OpenWorker.Gameplay.Modules.Persons;

/// <summary>
/// Whoever sees a player is told when the echelon level of the player changes. A server that has players who see each other gives
/// the real one; without it nobody is told.
/// </summary>
public interface IEchelonAudience
{
    /// <summary>
    /// The echelon level of the player has risen, or been set, to the one its rank component holds.
    /// </summary>
    void Changed(Entity player);
}

public sealed class NoEchelonAudience : IEchelonAudience
{
    public void Changed(Entity player)
    {
    }
}
