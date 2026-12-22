using System.Numerics;
using OpenWorker.Batch.Entities.Basic;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Modules.World.Enums;
using Arch.Core;
using OpenWorker.Batch.Extensions;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.World.Requests;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua;
using OpenWorker.Hotspot.Handler;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    /// <summary>
    /// A portal that leads to another place on this map. It shuts behind the player, and what lies beyond is alive: the
    /// portal woke it when it opened, or the arrival wakes it.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, WorldWarpRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        // Everyone in the maze goes through a portal together: it opens at once when all stand at it, and the others are waited
        // for otherwise (04/0F counts the seconds, 04/0E takes everybody through).
        var maze = ecs.Get<LuaMaze>(context.Player);

        // A portal is stepped into: one named from afar is a claim the client cannot make, as for the other boxes.
        if (maze.Batch.EventBox.Portals.Find(request.Portal) is { } portal && !IsAtBox(portal, ecs.Get<WorldComponent>(context.Player).Position))
        {
            LogFarFromBox(nameof(WorldWarpRequest), portal.Id);

            errors.Charge(context.Player, MessageOpcode.From(GroupOpcode.World, WorldOpcode.WarpReq), HandlerErrorReason.Violation);
            SendError(context.Player, WorldOpcode.WarpReq, WarpFailed);

            return ValueTask.CompletedTask;
        }

        if (!maze.EnterPortal(context.Player, request.Location, request.Portal, request.Jump))
        {
            SendError(context.Player, WorldOpcode.WarpReq, WarpFailed);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player stepped out of a portal they stood at: the others do not wait for them any more.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, WorldWarpOutRequest request)
    {
        if (ecs.Has<LuaMaze>(context.Player))
        {
            ecs.Get<LuaMaze>(context.Player).LeavePortal(context.Player);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The client reached a box that opens a gate when its sector is cleared.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, WorldCheckSectorRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            SendError(context.Player, WorldOpcode.CheckSectorReq, SectorNotFound);

            return ValueTask.CompletedTask;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);
        var box = maze.Batch.EventBox.CheckSectors.Find(request.Box);

        if (box is null)
        {
            SendError(context.Player, WorldOpcode.CheckSectorReq, SectorNotFound);
        }
        else if (request.Location != ecs.Get<WorldComponent>(context.Player).Location)
        {
            SendError(context.Player, WorldOpcode.CheckSectorReq, SectorWrongMap);
        }
        else
        {
            maze.SetGateFlag(box.CheckGate, maze.Progress.IsSectorCleared(box.CheckSector));
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// A player who got stuck goes back to the start of the current sector.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, WorldEscapeRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);
        var world = ecs.Get<WorldComponent>(context.Player);
        var events = maze.Batch.EventBox;

        var sector = FindSector(maze, world.Position);

        BasicEntity? start = sector is null ? null : events.StartOf(sector.Id);
        start ??= events.StartEvents.Find(world.Jump);

        if (start is not null)
        {
            Warp(context.Player, start.GetRandomPosition(), start.Rotation);
        }

        return ValueTask.CompletedTask;
    }

    private void Warp(Entity player, Vector3 position, float rotation)
    {
        OpenWorker.Gameplay.Modules.Movement.ServerPlace.Put(ecs, player, position, rotation);

        ecs.Get<ServerSessionComponent>(player).Send(new WorldWarpResponse
        {
            Actor = ecs.Get<ActorComponent>(player),
            Position = position,
            Rotation = rotation,
            Result = WorldWrapResult.Ok
        });
    }
}
