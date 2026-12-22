using System.Numerics;

namespace OpenWorker.Gameplay.Mapping;

/// <summary>
/// The square cells a map is cut into to tell who sees what. What sees what is the same everywhere: a thing sees the things
/// of its own cell and of the cells within <see cref="Reach"/> of it, five by five cells in all.
/// </summary>
public static class SightCells
{
    /// <summary>
    /// How many cells away, along either axis, a thing still sees another.
    /// </summary>
    public const int Reach = 2;

    // The largest cell index: far enough for any map, and its neighbours stay within an int.
    private const int MaxCell = 1 << 24;

    /// <summary>
    /// The index of the cell a coordinate falls in. A place is finite; a far one still lands in a cell, at the edge of the grid.
    /// </summary>
    public static int Index(float coordinate, float cellSize)
    {
        return (int)Math.Clamp(MathF.Floor(coordinate / cellSize), -MaxCell, MaxCell);
    }

    public static (int X, int Y) Of(Vector3 position, float cellSize)
    {
        return (Index(position.X, cellSize), Index(position.Y, cellSize));
    }

    /// <summary>
    /// Whether the two cells are within sight of each other: no more than <see cref="Reach"/> cells apart along either axis.
    /// </summary>
    public static bool Near(int firstX, int firstY, int secondX, int secondY)
    {
        return Math.Abs(firstX - secondX) <= Reach && Math.Abs(firstY - secondY) <= Reach;
    }
}
