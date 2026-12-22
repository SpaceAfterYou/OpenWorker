using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging;
using OpenWorker.Channel;
using OpenWorker.Gameplay.Modules.HiddenEvents;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler;
using OpenWorker.Hotspot.Modules.Movement.Responses;

namespace OpenWorker.Server.Common.Services;

/// <summary>
/// A move is heard by the audience of the server: in a district the players of the channel who see the mover, once per pass
/// of the world loop, and the mover moves across the visibility grid; in a maze the mover alone.
/// </summary>
public sealed class MovementService(
    World world,
    IPlayerAudience audience,
    MovementPace pace,
    HandlerExecutor errors,
    ILogger<MovementService> logger,
    HiddenEventCounter? hiddenEvents = null,
    SimulationClock? clock = null,
    IPlayerRuns? runs = null
) :
    MovementServiceBase(world, pace, errors, logger, clock)
{
    protected override void Broadcast<T>(Entity player, in T message)
    {
        audience.Nearby(player, in message);
    }

    protected override void BroadcastToOthers<T>(Entity player, in T message)
    {
        audience.NearbyToOthers(player, in message);
    }

    protected override void Move(Entity player, in MovementMoveBtResponse message)
    {
        audience.Move(player, in message);
    }

    protected override void OnPlaced(Entity player, Vector3 position)
    {
        audience.Relocate(player, position);
    }

    protected override void OnRan(Entity player, byte run)
    {
        runs?.Ran(player, run);
    }

    protected override void OnJumped(Entity player)
    {
        hiddenEvents?.Count(player, HiddenEventTarget.Jump, 0, 1);
    }
}
