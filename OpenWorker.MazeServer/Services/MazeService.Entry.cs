using OpenWorker.Gameplay.Mapping;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    /// <summary>
    /// The client has finished loading the maze, so what the script does now reaches it. The first player starts the maze;
    /// a member of the party who comes later finds it where it stands: what lives in it, the other members, and they the
    /// newcomer.
    /// </summary>
    public async ValueTask OnHandleAsync(ServiceHandleContext context, MazeCompleteRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);

        if (!maze.MarkLoaded(context.Player))
        {
            return;
        }

        // In the open maze of the world the player is placed before the maze starts, so what the start brings in reaches it.
        if (maze.IsWorld)
        {
            sight?.Arrive(context.Player, maze);
        }

        var first = maze.TryStart();

        if (first)
        {
            maze.HideUnfoundSoulObjects(context.Player);
        }

        SendProgress(context.Player, maze);

        if (!first)
        {
            maze.Creatures.ShowAllTo(context.Player);
            maze.Helpers.ShowTo(ecs.Get<ServerSessionComponent>(context.Player));
        }

        ShowMembers(context.Player, maze);
        maze.ShowRidesTo(context.Player);
        maze.ShowClientSyncsTo(context.Player);

        maze.RegisterCubes(context.Player);

        if (FindSector(maze, ecs.Get<WorldComponent>(context.Player).Position) is { } sector)
        {
            maze.SpawnSector(sector.Id);
        }

        // A player alone has its helpers called by themselves, if it asked for that.
        if (helpers is not null)
        {
            await helpers.AutoSummonAsync(context.Player);

            if (!ecs.IsAlive(context.Player) || maze.IsClosed)
            {
                return;
            }
        }

        await maze.State.OnEnterPlayerAsync(ecs.Get<ActorComponent>(context.Player), maze);
    }

    /// <summary>
    /// The player and the other members of the party in the maze see each other.
    /// </summary>
    private void ShowMembers(Entity player, LuaMaze maze)
    {
        // In the open maze of the world only those around see each other, as it was placed when it loaded.
        if (maze.IsWorld && sight is not null)
        {
            return;
        }

        if (maze.MemberCount < 2)
        {
            return;
        }

        var session = ecs.Get<ServerSessionComponent>(player);

        foreach (var other in maze.Members)
        {
            if (other != player && ecs.IsAlive(other))
            {
                session.Send(Arrival(other));
            }
        }

        maze.Creatures.BroadcastToOthers(player, Arrival(player));
    }

    private WorldInInfoPcResponse Arrival(Entity player)
    {
        return new WorldInInfoPcResponse
        {
            Person = PersonSnapshotMapper.CreatePersonValue(ecs, player, player),
            World = PersonSnapshotMapper.CreateWorldValue(ecs, player)
        };
    }

    private void SendProgress(Entity player, LuaMaze maze)
    {
        var session = ecs.Get<ServerSessionComponent>(player);
        var progress = maze.Progress;

        session.Send(new MazeSectorInfosResponse
        {
            Cleared = progress.Cleared,
            Current = FindSector(maze, ecs.Get<WorldComponent>(player).Position)?.Id ?? 0
        });
        session.Send(new MazeGateInfosResponse { ReEnter = false, Open = progress.OpenGates });
        session.Send(new MazeDieMonstersResponse { SpawnBoxes = progress.FallenSpawnBoxes });
        session.Send(new MazePortalInfosResponse { Open = progress.OpenPortals, Closed = progress.ClosedPortals });
        session.Send(new MazeInteractionInfosResponse { Interactions = maze.ObjectsFor(player) });
    }

    /// <summary>
    /// The call of a party into a maze is made in a district (<c>PartyMazeEntry</c> of the district server); in a maze
    /// nobody is asked.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeEnterPartyAnswerRequest request)
    {
        return ValueTask.CompletedTask;
    }
}
