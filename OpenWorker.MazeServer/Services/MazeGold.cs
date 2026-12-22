using Arch.Core;
using OpenWorker.Gameplay.Modules.Drops;
using OpenWorker.Lua;

namespace OpenWorker.MazeServer.Services;

/// <summary>
/// In a maze the money a player picks up is an event of its fight.
/// </summary>
public sealed class MazeGold(World world) : IGoldPickup
{
    public int Gathered(Entity player, int gold)
    {
        return world.IsAlive(player) && world.TryGet(player, out LuaMaze? maze) && maze is not null ? maze.Gathered(player, gold) : 0;
    }
}
