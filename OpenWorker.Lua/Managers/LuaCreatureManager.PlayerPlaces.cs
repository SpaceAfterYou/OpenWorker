using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Movement;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Whether a player stands within a distance of a place, bodies counted: a monster that slides there is stopped.
    /// </summary>
    internal bool IsPlayerNear(Vector3 place, float distance)
    {
        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player) && AiMath.Distance2D(PlaceOf(player), place) <= distance + PlayerVitals.BodyRadius)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The longest a player is taken to run on after its last move: a client sends one well before this while it runs.
    /// </summary>
    private static readonly TimeSpan RunAhead = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A player as the monsters see it: a running player has gone on along its run since its last move.
    /// </summary>
    private AiTarget Describe(Entity player)
    {
        var place = ecs.Get<WorldComponent>(player);
        var (position, moving) = RunPlaceOf(player, place.Position);

        return new AiTarget(ecs.Get<ActorComponent>(player), position, PlayerVitals.BodyRadius, place.Rotation, Vitals.Health(player), Vitals.MaxHealth(player), moving);
    }

    /// <summary>
    /// Where the monsters take a player to be: a running player has gone on along its run since its last move.
    /// </summary>
    internal Vector3 PlaceOf(Entity player) => RunPlaceOf(player, Vitals.PositionOf(player)).Position;

    private (Vector3 Position, bool Moving) RunPlaceOf(Entity player, Vector3 place)
    {
        if (ecs.TryGet<PlayerRunComponent>(player, out var run) && run.Reached(place, Min(Time, run.At + RunAhead)) is { } reached)
        {
            return reached;
        }

        return (place, false);

        static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;
    }

    /// <summary>
    /// The players as something a projectile can run into, named by the actor.
    /// </summary>
    internal void AddPlayerTargets(List<FlightTarget> targets)
    {
        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player))
            {
                targets.Add(new FlightTarget(ecs.Get<ActorComponent>(player).Identifier, PlaceOf(player), PlayerVitals.BodyRadius, PlayerVitals.BodyHeight));
            }
        }
    }

    internal Entity? FindPlayerEntity(int identifier)
    {
        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player) && ecs.Get<ActorComponent>(player).Identifier == identifier)
            {
                return player;
            }
        }

        return null;
    }

    internal AiTarget? FindPlayer(int id)
    {
        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player) && (int)ecs.Get<ActorComponent>(player) == id)
            {
                return Describe(player);
            }
        }

        return null;
    }

    internal AiTarget? NearestPlayer(Vector3 from, float distance)
    {
        AiTarget? best = null;
        var nearest = distance;

        foreach (var player in Players)
        {
            if (!ecs.IsAlive(player) || !Vitals.IsAlive(player))
            {
                continue;
            }

            var target = Describe(player);
            var between = Vector3.Distance(from, target.Position) - target.Radius;

            if (between <= nearest && Navigation.CanSee(from, target.Position))
            {
                nearest = between;
                best = target;
            }
        }

        return best;
    }

    internal int CountPlayers(Vector3 from, float distance)
    {
        var count = 0;

        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player) && Vector3.Distance(from, PlaceOf(player)) <= distance)
            {
                count++;
            }
        }

        return count;
    }

    internal Vector3 PositionOf(Entity player) => PlaceOf(player);

    internal IReadOnlyList<Entity> PlayersTouching(AttackArea area)
    {
        List<Entity>? touched = null;

        foreach (var player in Players)
        {
            if (ecs.IsAlive(player) && Vitals.IsAlive(player) && area.Touches(PlaceOf(player), PlayerVitals.BodyRadius, PlayerVitals.BodyHeight))
            {
                (touched ??= []).Add(player);
            }
        }

        return touched ?? (IReadOnlyList<Entity>)[];
    }
}
