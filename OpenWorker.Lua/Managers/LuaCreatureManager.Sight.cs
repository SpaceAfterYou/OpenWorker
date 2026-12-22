using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Types;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// In the open maze of the world the monsters and the townsfolk are told to the players who see them, not to the whole
/// instance: the cell of each of them and of each player is kept (<see cref="CreatureSight"/>), what a monster does goes to the players of its cell and
/// of those around it, and a monster or a player that crosses the edge of a cell is told to those who come to see it and
/// taken away from those who no longer do. A townsman walks only by the script of a maze, which the open maze has none of,
/// so its cell is that of the place it was shown at. What a player fires goes to those who see the player, wherever the shot
/// flies. Any other maze has no sight and tells everyone.
/// </summary>
public sealed partial class LuaCreatureManager
{
    // The client reads the count of the actors of WorldOutInfoMonster from one byte.
    private const int MaxActorsPerMessage = byte.MaxValue;

    private CreatureSight? Sight { get; set; }

    /// <summary>
    /// Monsters that stepped over the edge of a cell since the last step of the minds, which tells those who see them.
    /// </summary>
    private HashSet<Entity> Crossed { get; } = [];

    /// <summary>
    /// The monsters and the townsfolk are told only to the players who see them, on the cells of <paramref name="cellSize"/> units
    /// that the grid of sight of the players uses. Those that are shown already are placed in it.
    /// </summary>
    public void UseSight(float cellSize)
    {
        if (Sight is not null)
        {
            return;
        }

        Sight = new CreatureSight(cellSize);

        foreach (var creature in Creatures)
        {
            if (!Unseen.Contains(creature) && ecs.IsAlive(creature) && ecs.Get<ActorComponent>(creature).Type is ActorType.Monster or ActorType.Npc)
            {
                Sight.Add(creature, ecs.Get<WorldComponent>(creature).Position);
            }
        }
    }

    /// <summary>
    /// The player stands at a place of the maze. A player who has just come is told what is around it by <see cref="ShowAllTo"/>;
    /// one who crosses the edge of a cell is told the monsters and the townsfolk that come into its sight and that those which
    /// go out of it are gone.
    /// </summary>
    public void PlaceInSight(Entity player, Vector3 position)
    {
        if (Sight is not { } sight || !ecs.IsAlive(player) || !ecs.Has<ServerSessionComponent>(player))
        {
            return;
        }

        var to = sight.CellAt(position);

        if (sight.Place(player, to) is not { } from || from == to)
        {
            return;
        }

        List<ActorValue>? gone = null;
        List<ActorValue>? goneNpcs = null;
        List<Entity>? came = null;
        List<Entity>? cameNpcs = null;

        foreach (var (creature, cell) in sight.Creatures)
        {
            var before = from.Sees(cell);
            var after = to.Sees(cell);

            if (before == after)
            {
                continue;
            }

            var actor = ecs.Get<ActorComponent>(creature);
            var npc = actor.Type == ActorType.Npc;

            if (before)
            {
                if (npc)
                {
                    (goneNpcs ??= []).Add(actor);
                }

                else
                {
                    (gone ??= []).Add(actor);
                }
            }

            else if (npc)
            {
                (cameNpcs ??= []).Add(creature);
            }

            else
            {
                (came ??= []).Add(creature);
            }
        }

        var session = ecs.Get<ServerSessionComponent>(player);

        foreach (var actors in (gone ?? []).Chunk(MaxActorsPerMessage))
        {
            session.Send(new WorldOutInfoMonsterResponse { Actors = actors });
        }

        foreach (var actors in (goneNpcs ?? []).Chunk(MaxActorsPerMessage))
        {
            session.Send(new WorldOutInfoNpcResponse { Actors = actors });
        }

        if (cameNpcs is not null)
        {
            session.Send(new WorldOtherInfosNpcResponse { List = cameNpcs.Select(ToNpcEntry).ToArray() });
        }

        if (came is not null)
        {
            var monsters = came.ToArray();

            TellMonsters(player, session, monsters);
            ShowHidingsTo(session, monsters);
            Buffs?.ShowTo(session, monsters);
        }
    }

    /// <summary>
    /// The cell a placed player stands in; nothing in a maze with no sight.
    /// </summary>
    internal SightCell? CellOfPlayer(Entity player) => Sight is { } sight && sight.TryCellOfPlayer(player, out var cell) ? cell : null;

    /// <summary>
    /// The cell of a place; nothing in a maze with no sight.
    /// </summary>
    internal SightCell? CellAt(Vector3 position) => Sight?.CellAt(position);

    /// <summary>
    /// Tells the players who see a place, and one more who is told wherever it stands; everyone in a maze with no sight.
    /// </summary>
    internal void BroadcastAt<T>(Vector3 position, in T message, Entity also) where T : IResponseHotspotMessage
    {
        if (Sight is not { } sight)
        {
            Broadcast(in message);

            return;
        }

        using var frame = Frame.Encode(in message);

        if (frame is null)
        {
            return;
        }

        var cell = sight.CellAt(position);

        foreach (var player in Players)
        {
            if ((player == also || sight.PlayerSees(player, cell)) && ecs.IsAlive(player) && ecs.Has<ServerSessionComponent>(player))
            {
                ecs.Get<ServerSessionComponent>(player).Send(frame);
            }
        }
    }

    /// <summary>
    /// A monster has been put at a new place. When that is in another cell, the players are told at the end of the step.
    /// </summary>
    internal void Moved(Entity monster)
    {
        if (Sight is { } sight && sight.Creatures.TryGetValue(monster, out var cell) && sight.CellAt(ecs.Get<WorldComponent>(monster).Position) != cell)
        {
            Crossed.Add(monster);
        }
    }

    /// <summary>
    /// The monsters that crossed the edge of a cell come into the sight of the players of the cells they have come to and go out of
    /// the sight of those of the cells they left.
    /// </summary>
    private void TellCrossings()
    {
        if (Crossed.Count == 0)
        {
            return;
        }

        if (Sight is { } sight)
        {
            foreach (var monster in Crossed)
            {
                if (ecs.IsAlive(monster) && sight.Creatures.TryGetValue(monster, out var from))
                {
                    TellCrossing(sight, monster, from, sight.CellAt(ecs.Get<WorldComponent>(monster).Position));
                }
            }
        }

        Crossed.Clear();
    }

    private void TellCrossing(CreatureSight sight, Entity monster, SightCell from, SightCell to)
    {
        if (from == to)
        {
            return;
        }

        sight.Move(monster, to);

        Frame? gone = null;
        Frame? came = null;
        Frame? idle = null;
        Frame? walk = null;

        try
        {
            foreach (var player in Players)
            {
                if (!sight.TryCellOfPlayer(player, out var at) || !ecs.IsAlive(player) || !ecs.Has<ServerSessionComponent>(player))
                {
                    continue;
                }

                var was = at.Sees(from);
                var sees = at.Sees(to);

                if (was == sees)
                {
                    continue;
                }

                var session = ecs.Get<ServerSessionComponent>(player);

                if (was)
                {
                    gone ??= Frame.Encode(new WorldOutInfoMonsterResponse { Actors = [ecs.Get<ActorComponent>(monster)] });

                    Send(session, gone);

                    continue;
                }

                // The monster is shown with what it does now, or the client sees it stand until its next turn.
                came ??= Frame.Encode(new WorldInInfoMonsterResponse { Monsters = [DescribeMonster(monster)] });

                Send(session, came);

                if (Bodies.TryGetValue(monster, out var body))
                {
                    if (idle is null && body.CurrentAction() is { } action)
                    {
                        idle = Frame.Encode(new MovementIdlesBtResponse { Entries = [action] });
                    }

                    if (walk is null && body.CurrentWalk() is { } current)
                    {
                        walk = Frame.Encode(in current);
                    }
                }

                Send(session, idle);
                Send(session, walk);

                ShowHidingsTo(session, [monster]);
                Buffs?.ShowTo(session, [monster]);
            }
        }

        finally
        {
            gone?.Dispose();
            came?.Dispose();
            idle?.Dispose();
            walk?.Dispose();
        }
    }

    private static void Send(ServerSessionComponent session, Frame? frame)
    {
        if (frame is not null)
        {
            session.Send(frame);
        }
    }

    /// <summary>
    /// Whether the player sees the monster. Anything the sight does not hold is seen by everybody.
    /// </summary>
    private bool IsInSightOf(Entity player, Entity creature)
    {
        return Sight is not { } sight || !sight.TryCellOf(creature, out var cell) || sight.PlayerSees(player, cell);
    }

    /// <summary>
    /// The creatures that come out by one box or one call, each with the cell it stands in; all of them with no cell when the
    /// maze has no sight. A creature is placed in the sight as it is shown.
    /// </summary>
    private (SightCell? Cell, Entity[] Creatures)[] ByCell(Entity[] creatures)
    {
        if (creatures.Length == 0)
        {
            return [];
        }

        if (Sight is not { } sight)
        {
            return [(null, creatures)];
        }

        return creatures
            .GroupBy(e => sight.Add(e, ecs.Get<WorldComponent>(e).Position))
            .Select(e => ((SightCell?)e.Key, e.ToArray()))
            .ToArray();
    }

    /// <summary>
    /// Tells the players who see a cell; everyone when the cell is not known.
    /// </summary>
    private void Tell<T>(SightCell? cell, in T message) where T : IResponseHotspotMessage
    {
        if (cell is not { } at)
        {
            Broadcast(in message);

            return;
        }

        using var frame = Frame.Encode(in message);

        SendAround(at, frame, Entity.Null);
    }

    private void SendAround(SightCell cell, Frame? frame, Entity except)
    {
        if (frame is null || Sight is not { } sight)
        {
            return;
        }

        foreach (var player in Players)
        {
            if (player != except && sight.PlayerSees(player, cell) && ecs.IsAlive(player) && ecs.Has<ServerSessionComponent>(player))
            {
                ecs.Get<ServerSessionComponent>(player).Send(frame);
            }
        }
    }

    /// <summary>
    /// Tells the players who see the creature, written once for all of them. A maze with no sight, or a creature it does not hold,
    /// tells everyone.
    /// </summary>
    internal void BroadcastAround<T>(Entity creature, in T message) where T : IResponseHotspotMessage
    {
        if (Sight is not { } sight || !sight.TryCellOf(creature, out var cell))
        {
            Broadcast(in message);

            return;
        }

        if (Players.Count == 0)
        {
            return;
        }

        using var frame = Frame.Encode(in message);

        SendAround(cell, frame, Entity.Null);
    }

    /// <summary>
    /// Tells the players who see any of the creatures, once each.
    /// </summary>
    internal void BroadcastAround<T>(IReadOnlyList<Entity> creatures, in T message) where T : IResponseHotspotMessage
    {
        if (creatures.Count == 1)
        {
            BroadcastAround(creatures[0], in message);

            return;
        }

        if (creatures.Count == 0)
        {
            Broadcast(in message);

            return;
        }

        if (Sight is not { } sight || Players.Count == 0)
        {
            Broadcast(in message);

            return;
        }

        var cells = new List<SightCell>(creatures.Count);

        foreach (var creature in creatures)
        {
            if (!sight.TryCellOf(creature, out var cell))
            {
                Broadcast(in message);

                return;
            }

            cells.Add(cell);
        }

        using var frame = Frame.Encode(in message);

        if (frame is null)
        {
            return;
        }

        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && ecs.Has<ServerSessionComponent>(player) && cells.Exists(e => sight.PlayerSees(player, e)))
            {
                ecs.Get<ServerSessionComponent>(player).Send(frame);
            }
        }
    }

    /// <inheritdoc cref="BroadcastAround{T}(Entity, in T)"/>
    internal void BroadcastAround(Entity creature, Frame? frame, Entity except)
    {
        if (Sight is not { } sight || !sight.TryCellOf(creature, out var cell))
        {
            Broadcast(frame, except);

            return;
        }

        SendAround(cell, frame, except);
    }
}
