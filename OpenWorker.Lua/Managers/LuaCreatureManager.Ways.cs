using System.Numerics;
using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    private const float MillisecondsInSecond = 1000f;

    private Dictionary<int, WayStop>? _wayStops;

    /// <summary>
    /// The points of the ways the map gives its monsters, by number.
    /// </summary>
    private Dictionary<int, WayStop> WayStops => _wayStops ??= ReadWayStops();

    private Dictionary<int, WayStop> ReadWayStops()
    {
        var stops = new Dictionary<int, WayStop>();

        foreach (var point in batch.EventPoint.WayPoints)
        {
            // The centre of a point: its middle on the ground, at the height of its lower corner.
            var centre = new Vector3(
                (point.PosTopLeft.X + point.PosBottomRight.X) / 2f,
                (point.PosTopLeft.Y + point.PosBottomRight.Y) / 2f,
                point.PosBottomRight.Z);

            stops.TryAdd(
                point.Id,
                new WayStop(
                    point.Id,
                    centre,
                    point.Type,
                    point.BattleType == BattleType.Battle,
                    point.BeforePoint,
                    point.NextPointList,
                    point.IdleAction,
                    point.IdleActionRatio,
                    point.DelayTime / MillisecondsInSecond,
                    point.RepeatCount));
        }

        return stops;
    }

    /// <summary>
    /// The way the spawn box gives its monster, when it names a point of the map and the monster is not kept in place.
    /// </summary>
    private WayRoute? RouteOf(MonsterSpawnBox spawn)
    {
        if (spawn.MoveType == MoveType.Static || spawn.Waypoint <= 0 || !WayStops.ContainsKey(spawn.Waypoint))
        {
            return null;
        }

        return new WayRoute(WayStops, spawn.Waypoint, Random);
    }
}
