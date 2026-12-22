using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    public Entity[] FindMonsters(Func<Vector3, MonsterCombatComponent, bool> touches)
    {
        return Creatures
            .Where(e => ecs.Get<ActorComponent>(e).Type == ActorType.Monster && !IsHidden(e))
            .Where(e => touches(ecs.Get<WorldComponent>(e).Position, ecs.Get<MonsterCombatComponent>(e)))
            .ToArray();
    }

    /// <summary>
    /// A monster that has hidden cannot be hit while it is gone, and one the players are asked to defend, or a defensive weapon,
    /// cannot be hit by them at all.
    /// </summary>
    private bool IsHidden(Entity creature)
    {
        return Bodies.TryGetValue(creature, out var body) && body.IsOutOfReach || Helpers.Defended.Contains(creature) ||
               ecs.Get<MonsterCombatComponent>(creature).IsDefensiveWeapon;
    }

    public Entity? FindMonster(int identifier)
    {
        foreach (var creature in Creatures)
        {
            var actor = ecs.Get<ActorComponent>(creature);

            if (actor.Type == ActorType.Monster && actor.Identifier == identifier)
            {
                return creature;
            }
        }

        return null;
    }

    public FlightTarget[] GetFlightTargets()
    {
        return Creatures
            .Where(e => ecs.Get<ActorComponent>(e).Type == ActorType.Monster && !IsHidden(e))
            .Select(e => FlightTargetOf(e, ecs.Get<ActorComponent>(e).Identifier))
            .ToArray();
    }

    /// <summary>
    /// The creature of a table id that the maze holds, the first one when there are several.
    /// </summary>
    public bool TryFindCreature(int identifier, out Entity found)
    {
        // Asking a default entity whether it lives reads the world of id 0, which another maze may have destroyed.
        foreach (var creature in Creatures)
        {
            if (ecs.IsAlive(creature) && ecs.Get<CreatureComponent>(creature) == identifier)
            {
                found = creature;
                return true;
            }
        }

        found = Entity.Null;
        return false;
    }

    internal int CountMonsters(int sector)
    {
        var count = 0;

        foreach (var creature in Creatures)
        {
            if (ecs.Get<ActorComponent>(creature).Type == ActorType.Monster && ecs.Get<NonPlayableCreatureComponent>(creature).Sector == sector)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Whether a monster of a table lives in the maze.
    /// </summary>
    internal bool IsMonsterAlive(int table)
    {
        foreach (var monster in Creatures)
        {
            if (ecs.IsAlive(monster) && ecs.Get<ActorComponent>(monster).Type == ActorType.Monster && ecs.Get<CreatureComponent>(monster) is { Health: > 0 } creature &&
                creature.Identifier == table)
            {
                return true;
            }
        }

        return false;
    }
}
