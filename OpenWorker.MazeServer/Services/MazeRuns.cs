using Arch.Core;
using OpenWorker.Lua;
using OpenWorker.Server.Common;

namespace OpenWorker.MazeServer.Services;

/// <summary>
/// In a maze the evades and dashes of a player are events of its fight.
/// </summary>
public sealed class MazeRuns(World world) : IPlayerRuns
{
    public void Ran(Entity player, byte run)
    {
        if (world.IsAlive(player) && world.TryGet(player, out LuaMaze? maze))
        {
            maze?.Ran(player, run);
        }
    }
}
