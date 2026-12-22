using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using Arch.Core;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Lua;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    public async ValueTask OnHandleAsync(ServiceHandleContext context, MazeInteractionClickRequest request)
    {
        if (!ecs.Has<LuaMaze>(context.Player))
        {
            return;
        }

        var maze = ecs.Get<LuaMaze>(context.Player);

        // A gift needs the serials of its stacks. The wait lets other work run: the maze and the object are read after it.
        if (maze.ItemsOf(request.Box) is { Give: not 0 } gift)
        {
            await inventory.EnsureSerialsAsync([(gift.Give, gift.GiveCount)]);

            if (!ecs.IsAlive(context.Player) || !ecs.Has<LuaMaze>(context.Player))
            {
                return;
            }

            maze = ecs.Get<LuaMaze>(context.Player);
        }

        if (!maze.TryGetObject(context.Player, request.Box, out var interaction) || !interaction.Enable)
        {
            SendError(context.Player, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ, InteractionFailed);
            return;
        }

        if (maze.IsCooling(interaction) || !maze.HasUseLeft(interaction))
        {
            SendError(context.Player, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ, InteractionBusy);
            return;
        }

        if (maze.Batch.EventBox.InterActions.Find(request.Box) is { } place &&
            !StandsAt(context.Player, place, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ, nameof(MazeInteractionClickRequest)))
        {
            SendError(context.Player, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ, InteractionFailed);
            return;
        }

        // The bags are asked before the object changes, so a use that is refused is not spent.
        if (TakeAndGive(context.Player, maze.ItemsOf(request.Box)) is { } refused)
        {
            SendError(context.Player, MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ, refused);
            return;
        }

        var run = new MazeInteractionRunResponse
        {
            Result = 0,
            Interaction = maze.UseObject(context.Player, interaction)
        };

        // An object that is private to whoever uses it changes for that player alone; any other changes for those who see it.
        if (maze.Progress.IsPrivate(request.Box))
        {
            ecs.Get<ServerSessionComponent>(context.Player).Send(run);
        }

        else
        {
            maze.TellUse(context.Player, request.Box, run);
        }

        await maze.CollectSoulObjectAsync(context.Player, request.Box);

        // A mode of the maze may be waiting for this object.
        maze.ModeInteracted(context.Player, request.Box);

        await maze.State.OnInteractionObject(request.Box, maze);
    }

    /// <summary>
    /// Checks the bags against what the use of an object asks, then takes and gives what it takes and gives. Null when the
    /// use may go on; otherwise the code of the refusal. A refusal of the checks changes nothing: the room for the gift is
    /// asked before the take, and the slot a take frees does not count for it. The take and the give that follow the checks
    /// cannot fail; were one to, its refusal would come after the take, which is not undone.
    /// </summary>
    private ushort? TakeAndGive(Entity player, ObjectItems items)
    {
        if (items.IsNone)
        {
            return null;
        }

        var refusal = MazeObjectRules.ItemRefusal(
            items,
            items.Check != 0 ? inventory.CountOf(player, items.Check) : 0,
            items.Take != 0 ? inventory.CountOf(player, items.Take) : 0,
            items.Give == 0 || inventory.CanGive(player, items.Give, items.GiveCount));

        if (refusal is not null)
        {
            return refusal;
        }

        if (items.Take != 0 && !inventory.TryTake(player, items.Take, items.TakeCount))
        {
            return MazeObjectRules.TakeShort;
        }

        return items.Give != 0 && !inventory.TryGive(player, items.Give, items.GiveCount) ? MazeObjectRules.NoRoom : null;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeSwitchNpcClickRequest request)
    {
        if (ecs.Has<LuaMaze>(context.Player))
        {
            ecs.Get<LuaMaze>(context.Player).ClickSwitchNpc(request.Npc);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The client tells that it starts or breaks off the timed use of an object and runs the gauge by itself; the use
    /// comes as the click when the time is over. As the original does, nothing is answered and nobody is told: the
    /// client reads no notice of it.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, MazeInteractionMotionRequest request)
    {
        return ValueTask.CompletedTask;
    }
}
