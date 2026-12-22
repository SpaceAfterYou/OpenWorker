using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Lua.Ai;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Somebody has hurt a monster: the monster remembers who did it, and the more damage and the more the skill is made to draw
    /// hate, the more it cares.
    /// </summary>
    public void OnMonsterHit(Entity monster, Entity attacker, int damage, int skill = 0, AiHitKind kind = AiHitKind.Skill)
    {
        if (Bodies.TryGetValue(monster, out var body) && ecs.IsAlive(attacker))
        {
            var hate = (Services?.Aggro ?? SkillAggro.None).Hate(skill, damage, LevelOrder(attacker));

            body.Machine.OnDamaged(new AiHit(ecs.Get<ActorComponent>(attacker), hate, damage, kind));
        }
    }

    /// <summary>
    /// Something other than a blow angers a monster at a creature of the maze: its hate for that creature grows, and a monster
    /// with no enemy turns on it.
    /// </summary>
    public void Provoke(Entity monster, Entity target, float hate)
    {
        if (Bodies.TryGetValue(monster, out var body) && ecs.IsAlive(target))
        {
            body.Machine.Provoke(ecs.Get<ActorComponent>(target), hate);
        }
    }

    /// <summary>
    /// How many players of the maze are of a lower level than the one who dealt a blow, those of the same level counted by the
    /// order they came in. The lower the level, the more the blow angers a monster.
    /// </summary>
    private int LevelOrder(Entity attacker)
    {
        var at = Players.IndexOf(attacker);

        if (at < 0 || !ecs.TryGet<LevelComponent>(attacker, out var level))
        {
            return 0;
        }

        var order = 0;

        for (var index = 0; index < Players.Count; index++)
        {
            if (index != at && ecs.IsAlive(Players[index]) && ecs.TryGet<LevelComponent>(Players[index], out var other)
                && (other.Level < level.Level || other.Level == level.Level && index < at))
            {
                order++;
            }
        }

        return order;
    }

    /// <summary>
    /// A buff turns the monster on the actor that gave it, for as long as the buff lasts.
    /// </summary>
    internal void Provoke(Entity monster, int actor)
    {
        if (Bodies.TryGetValue(monster, out var body))
        {
            body.Machine.Taunt(actor);
        }
    }

    /// <summary>
    /// The taunt on a monster is over: its hate decides whom it fights again.
    /// </summary>
    internal void EndTaunt(Entity monster)
    {
        if (Bodies.TryGetValue(monster, out var body))
        {
            body.Machine.ReleaseTaunt();
        }
    }

    /// <summary>
    /// A monster of a group fights somebody: the monsters of its group within the reach of the spawn box that have no enemy
    /// turn on that one, as many as the box allows. The monster that called counts among them.
    /// </summary>
    internal void AlertGroup(MonsterBody caller, int target)
    {
        var group = caller.Group;

        if (group.Id == 0)
        {
            return;
        }

        var origin = caller.Position;
        var called = 0;

        foreach (var body in Bodies.Values)
        {
            if (body.Group.Id != group.Id || !body.IsRevealed || body.IsDead || Vector3.Distance(body.Position, origin) >= group.Distance)
            {
                continue;
            }

            if (body.Machine.TargetId == AiMachine.NoTarget)
            {
                body.Machine.Alert(target);
            }

            if (++called >= group.MaxCount)
            {
                break;
            }
        }
    }
}
