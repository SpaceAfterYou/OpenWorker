using Arch.Core;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Messages.Abstractions;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Tells every player of the maze, written once for all of them; a message given as its struct is not boxed.
    /// </summary>
    public void Broadcast<T>(in T message) where T : IResponseHotspotMessage
    {
        if (Players.Count == 0)
        {
            return;
        }

        using var frame = Frame.Encode(in message);

        Broadcast(frame, Entity.Null);
    }

    /// <summary>
    /// Tells every player of the maze but one.
    /// </summary>
    public void BroadcastToOthers<T>(Entity except, in T message) where T : IResponseHotspotMessage
    {
        if (Players.Count < 2)
        {
            return;
        }

        using var frame = Frame.Encode(in message);

        Broadcast(frame, except);
    }

    /// <summary>
    /// Sends a message written already to every player of the maze but <paramref name="except"/>.
    /// </summary>
    public void Broadcast(Frame? frame, Entity except)
    {
        if (frame is null)
        {
            return;
        }

        foreach (var player in Players)
        {
            if (player != except && ecs.IsAlive(player) && ecs.Has<ServerSessionComponent>(player))
            {
                ecs.Get<ServerSessionComponent>(player).Send(frame);
            }
        }
    }
}
