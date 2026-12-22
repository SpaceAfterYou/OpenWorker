using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Options;
using OpenWorker.Channel;
using OpenWorker.Extensions;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Lua;

namespace OpenWorker.MazeServer.Services;

/// <summary>
/// Who sees whom in an open maze of the world, which holds up to fifty players: a grid of sight for each instance, as a channel
/// of a district has. A player is placed in it when its client has loaded the maze, sees and is seen by those of its cell and
/// the cells around, and is told who comes and goes as it crosses a cell. Everything runs on the world loop.
/// </summary>
public sealed class WorldMazeSight(World world, IOptions<WorldOptions>? sight = null)
{
    private readonly Dictionary<LuaMaze, ServiceChannel> _grids = [];

    private float CellSize { get; } = sight?.Value.VisibilityRadius ?? WorldOptions.DefaultVisibilityRadius;

    /// <summary>
    /// The grid the player stands in, when it plays an open maze of the world and has been placed in it.
    /// </summary>
    public ServiceChannel? Of(Entity player)
    {
        return world.IsAlive(player) && world.TryGet(player, out LuaMaze? maze) && maze is { IsWorld: true } &&
               _grids.TryGetValue(maze, out var grid) && grid.Contains(player)
            ? grid
            : null;
    }

    /// <summary>
    /// The client of the player has loaded the maze: those around see it come, and it sees them.
    /// </summary>
    public void Arrive(Entity player, LuaMaze maze)
    {
        if (!maze.IsWorld || !world.IsAlive(player))
        {
            return;
        }

        if (!_grids.TryGetValue(maze, out var grid))
        {
            grid = new ServiceChannel(CellSize);
            _grids.Add(maze, grid);

            maze.Creatures.UseSight(CellSize);
        }

        if (grid.Contains(player))
        {
            return;
        }

        grid.Join(player, world);
        grid.ShowAround(player, world);

        maze.Creatures.PlaceInSight(player, world.TryGet(player, out WorldComponent place) ? place.Position : Vector3.Zero);
    }

    /// <summary>
    /// The player has been put at a place of the maze: those who come into its sight and go out of it are told, and the player is
    /// told about the players and the monsters it comes to see and that are gone.
    /// </summary>
    public void Relocate(Entity player, Vector3 position)
    {
        if (!world.IsAlive(player) || !world.TryGet(player, out LuaMaze? maze) || maze is not { IsWorld: true } ||
            !_grids.TryGetValue(maze, out var grid) || !grid.Contains(player))
        {
            return;
        }

        grid.Relocate(player, position, world);

        maze.Creatures.PlaceInSight(player, position);
    }

    /// <summary>
    /// The player leaves the maze: those who saw it are told it is gone. The grid goes with its last player.
    /// </summary>
    public void Leave(Entity player, LuaMaze maze)
    {
        if (!_grids.TryGetValue(maze, out var grid))
        {
            return;
        }

        grid.Leave(player);

        if (grid.Online == 0)
        {
            _grids.Remove(maze);
        }
    }
}
