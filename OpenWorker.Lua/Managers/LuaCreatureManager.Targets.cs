using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// Whom of those an attack reaches it lands on, when its skill reaches fewer.
/// </summary>
public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Those of the targets a skill lands on: the nearest to the attacker, wherever the area of the attack is.
    /// </summary>
    internal Entity[] Nearest(IReadOnlyList<Entity> targets, int skill, Vector3 from)
    {
        return NearestPlaces(targets, skill, from) is { } places ? [.. places.Select(i => targets[i])] : targets as Entity[] ?? [.. targets];
    }

    /// <summary>
    /// The places in the list of the targets a skill lands on, or null when it lands on all of them.
    /// </summary>
    internal int[]? NearestPlaces(IReadOnlyList<Entity> targets, int skill, Vector3 from)
    {
        var cap = tables.TargetCapOf(skill);

        return targets.Count <= cap ? null : TargetCap.Nearest([.. targets.Select(StandsAt)], from, cap);
    }

    /// <summary>
    /// Those of the targets in a trap it takes at one look, any of them. A trap anybody sets off draws among all who are in it,
    /// so those it does nothing to take the places of its targets.
    /// </summary>
    internal IReadOnlyList<Entity> DrawFromTrap(IReadOnlyList<Entity> targets, int skill, TrapInfo? trap, AttackArea area, Entity maker)
    {
        if (targets.Count == 0)
        {
            return targets;
        }

        var cap = tables.TargetCapOf(skill);
        var bystanders = trap is { Faction: TrapInfo.AnybodyElse } ? CountBystanders(targets, area, maker, cap) : 0;

        return TargetCap.AtRandom(targets.Count + bystanders, cap, Random) is { } places ? [.. places.Where(i => i < targets.Count).Select(i => targets[i])] : targets;
    }

    private int CountBystanders(IReadOnlyList<Entity> targets, AttackArea area, Entity maker, int cap)
    {
        // With so few in the maze nobody is left out.
        if (Players.Count + Creatures.Count + Helpers.Count <= cap)
        {
            return 0;
        }

        return PlayersTouching(area).Concat(MonstersIn(area)).Concat(Helpers.Reached(area).Select(e => e.Helper)).Count(e => e != maker && !targets.Contains(e));
    }

    private Vector3 StandsAt(Entity target)
    {
        return ecs.Get<ActorComponent>(target).Type == ActorType.User ? PlaceOf(target) : ecs.Get<WorldComponent>(target).Position;
    }
}
