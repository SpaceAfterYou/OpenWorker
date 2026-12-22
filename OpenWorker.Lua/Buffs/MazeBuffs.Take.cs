using Arch.Core;
using OpenWorker.Gameplay.Buffs;

namespace OpenWorker.Lua.Buffs;

public sealed partial class MazeBuffs
{
    /// <summary>
    /// Takes a buff away from a carrier by its number, and tells the maze.
    /// </summary>
    public void Take(Entity carrier, int buff)
    {
        if (!_books.TryGetValue(carrier, out var book) || !_ecs.IsAlive(carrier))
        {
            return;
        }

        BuffRules.Take(book, _catalog, buff, Carrier(carrier), _changes);
        Process(carrier, book);
        Flush();
    }
}
