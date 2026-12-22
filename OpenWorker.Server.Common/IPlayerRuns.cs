using Arch.Core;

namespace OpenWorker.Server.Common;

/// <summary>
/// Hears how the players of the server move, on a server where that matters to the game.
/// </summary>
public interface IPlayerRuns
{
    /// <param name="run">What the client says of the move: a walk, a run, an evade or a dash.</param>
    void Ran(Entity player, byte run);
}
