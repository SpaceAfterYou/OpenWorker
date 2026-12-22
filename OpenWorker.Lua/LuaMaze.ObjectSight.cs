using System.Numerics;
using Arch.Core;
using Lua;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Maze.Types;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua;

/// <summary>
/// In the open maze of the world what happens to an object is told to the players who see where it stands, and a player who
/// comes to see it is told how it is now. Any other maze tells everyone.
/// </summary>
public partial class LuaMaze
{
    // The client reads the count of the objects of MazeInteractionInfos from one byte.
    private const int MaxObjectsPerMessage = byte.MaxValue;

    /// <summary>
    /// The player stands at a place of the open maze: it is told the creatures and the objects that come into its sight, and
    /// that the creatures which go out of it are gone.
    /// </summary>
    [LuaIgnoreMember]
    public void PlaceInSight(Entity player, Vector3 position)
    {
        var before = creatureManager.CellOfPlayer(player);

        creatureManager.PlaceInSight(player, position);

        if (before is { } from && creatureManager.CellOfPlayer(player) is { } to && from != to)
        {
            ShowObjects(player, from, to);
        }
    }

    /// <summary>
    /// Tells the use of an object that is the same for everybody to those who see it, and to the player who used it.
    /// </summary>
    [LuaIgnoreMember]
    public void TellUse(Entity player, int box, in MazeInteractionRunResponse answer)
    {
        if (Batch.EventBox.InterActions.Find(box) is { } place)
        {
            creatureManager.BroadcastAt(MiddleOf(place), in answer, player);
        }

        else
        {
            creatureManager.Broadcast(answer);
        }
    }

    // An object that changes for each player alone is told only to the player it changes for.
    private void ShowObjects(Entity player, SightCell from, SightCell to)
    {
        List<MazeInteractionValue> came = [];

        foreach (var box in Batch.EventBox.InterActions.DistinctBy(e => e.Id))
        {
            if (creatureManager.CellAt(MiddleOf(box)) is { } cell && !from.Sees(cell) && to.Sees(cell) &&
                !Progress.IsPrivate(box.Id) && Progress.TryGetInteraction(box.Id, out var value))
            {
                came.Add(value);
            }
        }

        if (!TrySession(player, out var session))
        {
            return;
        }

        foreach (var objects in came.Chunk(MaxObjectsPerMessage))
        {
            session.Send(new MazeInteractionInfosResponse { Interactions = objects });
        }
    }
}
