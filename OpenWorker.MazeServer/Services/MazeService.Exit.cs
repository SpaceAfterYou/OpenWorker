using OpenWorker.Batch;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Hotspot.Modules.System.Responses;
using Arch.Core;
using OpenWorker.Batch.Extensions;
using OpenWorker.Channel;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Cache.Types;
using OpenWorker.Hotspot.Enums;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Login.Components;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Persons.Enums;
using OpenWorker.Hotspot.Modules.Persons.Types;
using OpenWorker.Hotspot.Modules.World.Requests;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Domain.Batch.Enums;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    /// <summary>
    /// The player takes a portal of the maze's map into a district or another maze, or the tutorial moves it on to its second
    /// maze. The way out asks what the portal of a district asks (<see cref="MazeAdmission"/>): the player stands at a portal
    /// of this map, and a maze asks its level, the maze before it, its daily limit, its fatigue and its item; the tutorial
    /// mazes are entered from wherever the story puts the player. The portal leads where the map says, from the start point the
    /// map says (<see cref="MazeAdmission.CheckWay"/>). A refusal is the error of the request with the code.
    /// </summary>
    public async ValueTask OnHandleAsync(ServiceHandleContext context, WorldEnterRequest request)
    {
        if (!ecs.IsAlive(context.Player) || changes.IsLeaving(context.Player))
        {
            return;
        }

        var item = 0;

        if ((admission.CheckWay(context.Player, request.Location, request.Portal, request.Jump, out var start) ??
             admission.Check(context.Player, request.Location, request.Portal, out item)) is { } code)
        {
            ecs.Get<ServerSessionComponent>(context.Player)
                .Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.World, WorldOpcode.EnterReq), code, item > 0 ? (uint)item : null));

            return;
        }

        await worldManager
            .EnterAsync(context.Player, request.Location, start);
    }

    /// <summary>
    /// Where a portal of the maze leads out of it, or the escape box when the client names no such portal.
    /// </summary>
    private static (int Field, int EventObject)? FindWayOut(VBatchFile batch, int portal)
    {
        if (batch.EventBox.Portals.Find(portal) is { JumpType: JumpType.Field } leaving)
        {
            return (leaving.JumpMap, leaving.Jump);
        }

        return batch.EventBox.MazeEscapes is [var escape, ..] ? (escape.Field, escape.EventObject) : null;
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, MazeExitRequest request)
    {
        // A player already told where to go is not sent anywhere again.
        if (changes.IsLeaving(context.Player))
        {
            return;
        }

        // The way out of the last tutorial maze ends the prologue.
        await prologue.LeaveAsync(context.Player);

        if (!ecs.IsAlive(context.Player))
        {
            return;
        }

        await LeaveMazeAsync(context.Player, request.Portal);
    }

    /// <summary>
    /// The player leaves the maze for the district its way out leads to: the portal it names when that leads to a district, the
    /// escape box of the maze otherwise. The client is told where to go; the maze goes on for the rest of the party.
    /// </summary>
    public async ValueTask LeaveMazeAsync(Entity player, int portal)
    {
        var claims = ecs.Get<ClaimsComponent>(player);
        var world = ecs.Get<WorldComponent>(player);

        var session = ecs.Get<ServerSessionComponent>(player);

        // The player leaves through the portal of the maze that leads out of it, or through the escape box.
        if (!batches.TryGetAndCache(world.Location, out var mazeBatch) ||
            FindWayOut(mazeBatch, portal) is not var (field, eventObject))
        {
            session.Send(new WorldEnterResponse { Map = EnterMapResultValue.Error });
            return;
        }

        var placement = await worldManager.GetDistrictAsync(field);

        // The player may have left while the servers were looked up.
        if (!ecs.IsAlive(player))
        {
            return;
        }

        if (placement is null)
        {
            LogNoDistrictToExit(world.Location, field);

            session.Send(new WorldEnterResponse { Map = EnterMapResultValue.Failed(EnterMapResultValue.ServerUnavailable) });
            return;
        }

        var (districtCache, channelCache) = placement;

        if (!batches.TryGetAndCache(districtCache.Location, out var districtBatch))
        {
            session.Send(new WorldEnterResponse { Map = EnterMapResultValue.Error });
            return;
        }

        // The way out lands at the box it names in the district (the exit box of the maze's portal there), else at the start.
        var exit = districtBatch.EventBox.LandingOf(eventObject) ??
                   districtBatch.EventBox.StartEvents.Find(districtCache.Location * 100 + 1);

        if (exit is null)
        {
            session.Send(new WorldEnterResponse { Map = EnterMapResultValue.Error });
            return;
        }

        var map = new MapValue
        {
            Location = districtCache.Location,
            Channel = channelCache.Identifier,
            Server = Gate
        };

        var position = exit.GetLandingPosition();

        var location = new WorldValue
        {
            Location = districtCache.Location,
            Position = position,
            Rotation = exit.Rotation,
            Map = map
        };

        var enter = new EnterMapResultValue
        {
            Zone = new ZoneValue
            {
                Actor = ecs.Get<ActorComponent>(player).Identifier,
                Account = claims,
                World = location,
                Jump = exit.Id,
                Address = districtCache.Host,
                Port = districtCache.Port,
                Type = EnterMapType.EnterDistrict,
                Map = map
            },
            ChangeServer = true,
            ChangeType = ChangeServerType.EnterDistrict
        };

        var cache = new DistrictReserveCache
        {
            Account = claims,
            Person = ecs.Get<ActorComponent>(player).Identifier,
            District = districtCache.Guid,
            Channel = channelCache.Guid,
            Jump = exit.Id,
            X = position.X,
            Y = position.Y,
            Z = position.Z,
            R = exit.Rotation
        };

        // The district loads the person from the database: what the maze has must be there first.
        await persons.FlushAsync(player);

        await districtReserves
            .InsertAsync(cache, WorldManager.ReservationLifetime);

        session.Send(new WorldEnterResponse { Map = enter });
        changes.Begin(player);

        // The player is on the way out: the maze goes on for the rest of the party, and the last one out ends it.
        await instances.LeaveAsync(player);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The maze {Maze} leads to location {Location}, but no district of it can take a player")]
    private partial void LogNoDistrictToExit(int maze, int location);
}
