using System.Numerics;

namespace OpenWorker.Gameplay.Mapping;

/// <summary>
/// The square cells a map is cut into to tell who sees what. What sees what is the same everywhere: a thing sees the things
/// of its own cell and of the eight around it.
/// </summary>
public static class SightCells
{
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
    /// Whether the two cells are the same or next to each other, diagonals included.
    /// </summary>
    public static bool Near(int firstX, int firstY, int secondX, int secondY)
    {
        return Math.Abs(firstX - secondX) <= 1 && Math.Abs(firstY - secondY) <= 1;
    }
}
