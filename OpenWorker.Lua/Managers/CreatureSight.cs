using System.Numerics;
using Arch.Core;
using OpenWorker.Gameplay.Mapping;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// Who sees which creature in an open maze of the world. The cells are those of the grid of sight of its players, so a creature
/// is told to the players of its own cell and of the eight around it. A creature and a player change cell here only when the
/// clients are told about it, so the cells say what each client has been told.
/// </summary>
internal sealed class CreatureSight(float cellSize)
{
    private readonly Dictionary<Entity, SightCell> _players = [];
    private readonly Dictionary<Entity, SightCell> _creatures = [];

    /// <summary>
    /// The creatures the players are told about, with the cell each stands in.
    /// </summary>
    public IReadOnlyDictionary<Entity, SightCell> Creatures => _creatures;

    public SightCell CellAt(Vector3 position)
    {
        var (x, y) = SightCells.Of(position, cellSize);

        return new SightCell(x, y);
    }

    /// <summary>
    /// The creature is shown to those around it from now on.
    /// </summary>
    public SightCell Add(Entity creature, Vector3 position) => _creatures[creature] = CellAt(position);

    public void Remove(Entity creature) => _creatures.Remove(creature);

    public void Move(Entity creature, SightCell cell) => _creatures[creature] = cell;

    /// <summary>
    /// The cell the clients have been told a creature or a player stands in; nothing for a thing that is not in the sight.
    /// </summary>
    public bool TryCellOf(Entity thing, out SightCell cell) => _creatures.TryGetValue(thing, out cell) || _players.TryGetValue(thing, out cell);

    public bool TryCellOfPlayer(Entity player, out SightCell cell) => _players.TryGetValue(player, out cell);

    /// <summary>
    /// Places a player. Gives the cell it was in, or nothing when it has just come.
    /// </summary>
    public SightCell? Place(Entity player, SightCell cell)
    {
        var before = _players.TryGetValue(player, out var was) ? was : (SightCell?)null;

        _players[player] = cell;

        return before;
    }

    public void RemovePlayer(Entity player) => _players.Remove(player);

    /// <summary>
    /// Whether a player placed in the sight sees a cell.
    /// </summary>
    public bool PlayerSees(Entity player, SightCell cell) => _players.TryGetValue(player, out var at) && at.Sees(cell);

    public void Clear()
    {
        _players.Clear();
        _creatures.Clear();
    }
}

/// <summary>
/// A cell of the grid of sight.
/// </summary>
internal readonly record struct SightCell(int X, int Y)
{
    /// <summary>
    /// Whether what stands in one cell sees what stands in the other: the same cell or one of the eight around it.
    /// </summary>
    public bool Sees(SightCell other) => SightCells.Near(X, Y, other.X, other.Y);
}
