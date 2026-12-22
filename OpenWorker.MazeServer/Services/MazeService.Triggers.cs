using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Persons.Requests;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Lua;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeSceneDirectingRequest request)
    {
        ecs.Get<ServerSessionComponent>(context.Player).Send(new MazeSceneDirectingResponse
        {
            Box = request.Box,
            Actor = request.Actor
        });

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeCheckEventSpawnBoxRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);
        // The box id comes from the client, which can name a box that this map does not have.
        if (maze.Batch.EventBox.CheckEventSpawns.Find(request.Box) is not { } box)
        {
            RefuseUnknownBox(context.Player, MazeOpcode.eSUB_CMD_CHECK_EVENT_SPAWN_BOX_REQ, nameof(MazeCheckEventSpawnBoxRequest), request.Box);

            return ValueTask.CompletedTask;
        }

        if (!StandsAt(context.Player, box, MazeOpcode.eSUB_CMD_CHECK_EVENT_SPAWN_BOX_REQ, nameof(MazeCheckEventSpawnBoxRequest)))
        {
            return ValueTask.CompletedTask;
        }

        if (maze.Progress.TryUseBox(box.Id))
        {
            if (box.EventType == EventType.Hidden)
            {
                maze.OnHiddenEventBox(context.Player, box.Id, box.EventRate);
            }

            foreach (var spawn in box.SpawnBoxList.Where(e => e != 0))
            {
                maze.ExecuteEventSpawnLua(spawn);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeQuestMoveCheckRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);
        if (maze.Batch.EventBox.QuestMoveChecks.Find(request.Box) is not { } box)
        {
            RefuseUnknownBox(context.Player, MazeOpcode.eSUB_CMD_MAZE_QUEST_MOVE_CHECK_REQ, nameof(MazeQuestMoveCheckRequest), request.Box);

            return ValueTask.CompletedTask;
        }

        // The box counts where the person stands, not where the client says it stepped.
        if (!StandsAt(context.Player, box, MazeOpcode.eSUB_CMD_MAZE_QUEST_MOVE_CHECK_REQ, nameof(MazeQuestMoveCheckRequest)))
        {
            return ValueTask.CompletedTask;
        }

        if (maze.Progress.TryUseBox(box.Id))
        {
            questManager.TryApplyConditionProgress(context.Player, box.EpisodeCondition, 1);

            // A condition that counts for the group counts for everyone in the maze, and the box is told to all of them.
            if (questManager.CountsForGroup(box.EpisodeCondition))
            {
                foreach (var other in maze.Members.Where(e => e != context.Player && ecs.IsAlive(e)))
                {
                    questManager.TryApplyConditionProgress(other, box.EpisodeCondition, 1);
                }
            }

            maze.Creatures.Broadcast(new MazeQuestMoveCheckResponse { Box = box.Id });
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Monsters that a client controls and that summon others are not here: the server keeps every monster
    /// of this maze itself.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeMonsterClientSpawnRequest request)
    {
        return ValueTask.CompletedTask;
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, PersonUpdateCutsceneRequest request)
    {
        if (ecs.Has<LuaMaze>(context.Player))
        {
            await ecs.Get<LuaMaze>(context.Player).UpdateCutsceneAsync(context.Player, request.Play, request.Name);
        }
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeEventSpawnBoxRequest request)
    {
        if (!TryGetMaze(context.Player, nameof(MazeEventSpawnBoxRequest), out var maze))
        {
            return ValueTask.CompletedTask;
        }

        // The box id comes from the client, which can name a box that this map does not have.
        if (maze.Batch.EventBox.CheckMonsterSpawns.Find(request.Box) is not { } boxes)
        {
            RefuseUnknownBox(context.Player, MazeOpcode.eSUB_CMD_EVENT_SPAWN_BOX_REQ, nameof(MazeEventSpawnBoxRequest), request.Box);

            return ValueTask.CompletedTask;
        }

        if (!StandsAt(context.Player, boxes, MazeOpcode.eSUB_CMD_EVENT_SPAWN_BOX_REQ, nameof(MazeEventSpawnBoxRequest)))
        {
            return ValueTask.CompletedTask;
        }

        // The box wakes its monsters once: a request that is repeated would make them again and again.
        if (!maze.Progress.TryUseBox(boxes.Id))
        {
            return ValueTask.CompletedTask;
        }

        foreach (var box in boxes.CheckBoxList.Where(x => x is not 0))
        {
            maze.ExecuteEventSpawnLua(box);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, MazeOperationEndRequest request)
    {
        if (!TryGetMaze(context.Player, nameof(MazeOperationEndRequest), out var maze))
        {
            return;
        }

        await maze.State
            .CheckConditionAsync(0, request.Operation, maze);
    }

    public async ValueTask OnHandleAsync(ServiceHandleContext context, MazeLuaFunctionRequest request)
    {
        if (!TryGetMaze(context.Player, nameof(MazeLuaFunctionRequest), out var maze))
        {
            return;
        }

        // The box id comes from the client, which can name a box that this map does not have.
        if (maze.Batch.EventBox.LuaFunctions.Find(request.Box) is not { } function)
        {
            RefuseUnknownBox(context.Player, MazeOpcode.eSUB_CMD_MAZE_LUA_FUNCTION_REQ, nameof(MazeLuaFunctionRequest), request.Box);

            return;
        }

        // A box of a townsman or a monster is entered by that actor (the guide walking ahead), not by the player: where the
        // player stands says nothing about it.
        if (function.Type is not (LuaFunctionType.Npc or LuaFunctionType.Monster) &&
            !StandsAt(context.Player, function, MazeOpcode.eSUB_CMD_MAZE_LUA_FUNCTION_REQ, nameof(MazeLuaFunctionRequest)))
        {
            return;
        }

        await maze.RunFunctionBoxAsync(context.Player, function.Function, request.Box);

        // The script may have taken a while, and the player may have left meanwhile.
        if (ecs.IsAlive(context.Player))
        {
            ecs.Get<ServerSessionComponent>(context.Player).Send(new MazeLuaFunctionResponse { Box = request.Box });
        }
    }
}
