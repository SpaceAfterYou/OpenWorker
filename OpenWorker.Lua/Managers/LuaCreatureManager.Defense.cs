using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Every monster of the kind that is in the maze now is limited to one more kind of skill: the ones that come later are not.
    /// </summary>
    public void AllowPassiveType(int identifier, int type)
    {
        foreach (var creature in Creatures)
        {
            if (ecs.IsAlive(creature) && ecs.Get<ActorComponent>(creature).Type == ActorType.Monster && ecs.Get<CreatureComponent>(creature).Identifier == identifier)
            {
                ecs.Set(creature, ecs.Get<MonsterCombatComponent>(creature).AllowingPassiveType(type));
            }
        }
    }

    /// <summary>
    /// Whether a skill of the kind can hurt the monster, which a script may have limited to other kinds.
    /// </summary>
    internal bool AllowsPassiveType(Entity monster, int type)
    {
        return !ecs.IsAlive(monster) || ecs.Get<MonsterCombatComponent>(monster).AllowsPassiveType(type);
    }

    /// <summary>
    /// The places in the list of the targets that a skill of the kind can hurt, or null when it can hurt all of them.
    /// </summary>
    internal int[]? AllowedPlaces(Entity[] targets, int type)
    {
        if (targets.All(e => AllowsPassiveType(e, type)))
        {
            return null;
        }

        return [.. Enumerable.Range(0, targets.Length).Where(i => AllowsPassiveType(targets[i], type))];
    }

    /// <summary>
    /// The targets that a skill of the kind can hurt, in their order.
    /// </summary>
    internal Entity[] Allowed(Entity[] targets, int type)
    {
        return AllowedPlaces(targets, type) is { } places ? [.. places.Select(i => targets[i])] : targets;
    }

    /// <summary>
    /// Armor that has had time to recover is whole again. Says whether it came back now.
    /// </summary>
    internal bool RestoreSuperArmor(Entity monster)
    {
        var combat = ecs.Get<MonsterCombatComponent>(monster);

        if (combat.SuperArmorBrokenUntil is not { } until || until > Time)
        {
            return false;
        }

        ecs.Set(monster, combat with { SuperArmor = combat.MaxSuperArmor, SuperArmorBrokenUntil = null });
        BroadcastAround(monster, new MonsterSuperArmorGageResponse { Actor = ecs.Get<ActorComponent>(monster), Current = combat.MaxSuperArmor, Max = combat.MaxSuperArmor });

        // The mind may have a skill it casts when its armor is whole again.
        if (Bodies.TryGetValue(monster, out var body))
        {
            body.OnSuperArmorRestored();
        }

        return true;
    }

    internal void SetInvincible(Entity monster, bool invincible)
    {
        if (invincible)
        {
            ForceDefense(monster, DefenseType.Invincible);
        }
        else
        {
            RestoreDefense(monster);
        }
    }

    /// <summary>
    /// A monster takes another defense until <see cref="RestoreDefense"/> gives it its own back.
    /// </summary>
    internal void ForceDefense(Entity monster, DefenseType defense)
    {
        if (!ecs.IsAlive(monster))
        {
            return;
        }

        var combat = ecs.Get<MonsterCombatComponent>(monster);

        Defenses.TryAdd(monster, combat.Defense);
        ecs.Set(monster, combat with { Defense = defense });
    }

    internal void RestoreDefense(Entity monster)
    {
        if (ecs.IsAlive(monster) && Defenses.Remove(monster, out var defense))
        {
            ecs.Set(monster, ecs.Get<MonsterCombatComponent>(monster) with { Defense = defense });
        }
    }

    /// <summary>
    /// How a monster takes a hit now: the defense of its table, unless the animation of the skill it plays says another.
    /// </summary>
    internal DefenseType FrameDefenseOf(Entity monster, DefenseType own)
    {
        return Bodies.TryGetValue(monster, out var body) ? body.FrameDefense(own, ecs.Get<MonsterCombatComponent>(monster).SuperArmorBrokenUntil is not null) : own;
    }
}
