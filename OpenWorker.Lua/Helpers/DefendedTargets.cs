using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua.Helpers;

/// <summary>
/// The monsters a mode of a maze asks the players to defend. To the monsters such a monster is an enemy like a helper: they
/// see it, go for it and hit it, and a blow that takes the last of its life fells it. The players cannot hit it; the mode
/// watches its life. An escorted one fights back.
/// </summary>
public sealed class DefendedTargets
{
    private readonly World _ecs;
    private readonly LuaCreatureManager _manager;
    private readonly CombatTables _tables;
    private readonly List<Entity> _targets = [];

    /// <summary>
    /// How much a point of damage angers the escorted at the monster that dealt it.
    /// </summary>
    private const float HatePerDamage = 0.0004f;

    internal DefendedTargets(World ecs, LuaCreatureManager manager, CombatTables tables)
    {
        _ecs = ecs;
        _manager = manager;
        _tables = tables;
    }

    /// <summary>
    /// Whether the monsters have anything to defend.
    /// </summary>
    public bool Any => _targets.Count > 0;

    public bool Contains(Entity creature) => _targets.Contains(creature);

    /// <summary>
    /// The monster is now defended: the monsters go for it, the players cannot hit it, and it starts with its life whole.
    /// </summary>
    public void Add(Entity creature)
    {
        if (!_ecs.IsAlive(creature) || _targets.Contains(creature))
        {
            return;
        }

        var combat = _ecs.Get<MonsterCombatComponent>(creature);

        _ecs.Set(creature, _ecs.Get<CreatureComponent>(creature) with { Health = (int)combat.Stats.MaxHealth });
        _targets.Add(creature);
    }

    public void Remove(Entity creature)
    {
        _targets.Remove(creature);
    }

    public void Clear()
    {
        _targets.Clear();
    }

    /// <summary>
    /// The life of a defended monster, zero when it has fallen or is gone.
    /// </summary>
    public int Health(Entity creature)
    {
        return _ecs.IsAlive(creature) && _ecs.Has<CreatureComponent>(creature) ? _ecs.Get<CreatureComponent>(creature).Health : 0;
    }

    private AiTarget Target(Entity creature)
    {
        var place = _ecs.Get<WorldComponent>(creature);
        var combat = _ecs.Get<MonsterCombatComponent>(creature);

        return new AiTarget(_ecs.Get<ActorComponent>(creature), place.Position, combat.BodyRadius, place.Rotation, _ecs.Get<CreatureComponent>(creature).Health, (int)combat.Stats.MaxHealth, false);
    }

    /// <summary>
    /// A defended monster still standing is an enemy of every monster but itself.
    /// </summary>
    private bool IsFoe(MonsterBody monster, Entity creature)
    {
        return monster.Entity != creature && _ecs.IsAlive(creature) && _ecs.Get<CreatureComponent>(creature).Health > 0;
    }

    /// <summary>
    /// The defended monster of an actor, for a monster that is angry with it.
    /// </summary>
    internal AiTarget? Find(int id)
    {
        foreach (var creature in _targets)
        {
            if (_ecs.IsAlive(creature) && (int)_ecs.Get<ActorComponent>(creature) == id && _ecs.Get<CreatureComponent>(creature).Health > 0)
            {
                return Target(creature);
            }
        }

        return null;
    }

    /// <summary>
    /// The nearest of the target found so far and the defended monsters the monster sees.
    /// </summary>
    internal AiTarget? Nearest(MonsterBody monster, float distance, AiTarget? best)
    {
        var from = monster.Position;
        var nearest = best is { } found ? Vector3.Distance(from, found.Position) - found.Radius : distance;

        foreach (var creature in _targets)
        {
            if (!IsFoe(monster, creature))
            {
                continue;
            }

            var target = Target(creature);
            var between = Vector3.Distance(from, target.Position) - target.Radius;

            if (between <= nearest && _manager.Navigation.CanSee(from, target.Position))
            {
                nearest = between;
                best = target;
            }
        }

        return best;
    }

    internal int CountFoes(MonsterBody monster, float distance)
    {
        var from = monster.Position;
        var count = 0;

        foreach (var creature in _targets)
        {
            if (IsFoe(monster, creature) && Vector3.Distance(from, _ecs.Get<WorldComponent>(creature).Position) <= distance)
            {
                count++;
            }
        }

        return count;
    }

    internal void AddFlightTargets(MonsterBody monster, List<FlightTarget> targets)
    {
        foreach (var creature in _targets)
        {
            if (IsFoe(monster, creature))
            {
                targets.Add(_manager.FlightTargetOf(creature, _ecs.Get<ActorComponent>(creature)));
            }
        }
    }

    /// <summary>
    /// The defended monsters a blow of a monster over an area reaches.
    /// </summary>
    internal IEnumerable<Entity> StruckBy(MonsterBody attacker, AttackArea area)
    {
        return _targets.Where(e => IsFoe(attacker, e) && _manager.Strikes(e, area, out _));
    }

    /// <summary>
    /// A blow of a monster lands on the defended monsters in its area, by the cylinder and the hit bones of each, or on the one its
    /// projectile ran into. Everybody sees the blow; a monster whose life it takes falls, and the players see it die.
    /// </summary>
    /// <param name="from">Where the blow comes from when it is not the monster: its trap, or where its shot burst.</param>
    /// <param name="among">Those the blow may land on, null for everyone in the area.</param>
    internal void HitBy(MonsterBody attacker, int skillId, AttackTrigger trigger, AttackArea area, int? collider, bool colliderOnly, Vector3? from = null, IReadOnlyList<Entity>? among = null)
    {
        if (!trigger.AffectsTargets || !_ecs.IsAlive(attacker.Entity) || trigger.ForAllies || (trigger.Buff > 0 && trigger.DamageRate <= 0f))
        {
            return;
        }

        var buffs = _manager.Buffs;
        var combatOfAttacker = _ecs.Get<MonsterCombatComponent>(attacker.Entity);
        var stats = buffs?.StatsOf(attacker.Entity, combatOfAttacker.Stats) ?? combatOfAttacker.Stats;
        var skill = _tables.GetSkill(skillId);
        var attackerActor = _ecs.Get<ActorComponent>(attacker.Entity);
        var hits = new List<SkillDmgValue>();
        var fallen = new List<Entity>();

        // The blow is told to the players who see the one who strikes or any of those it strikes.
        var seen = new List<Entity> { attacker.Entity };

        foreach (var creature in _targets)
        {
            if (!IsFoe(attacker, creature))
            {
                continue;
            }

            var combat = _ecs.Get<MonsterCombatComponent>(creature);
            var actor = _ecs.Get<ActorComponent>(creature);

            if (!(collider == (int)actor || !colliderOnly && among?.Contains(creature) != false && _manager.Strikes(creature, area, out _)))
            {
                continue;
            }

            var state = _ecs.Get<CreatureComponent>(creature);
            var defense = buffs?.DefenseOf(creature, combat.Defense) ?? combat.Defense;
            var result = defense == DefenseType.Invincible
                ? new DamageResult(0, HitResults.None)
                : DamageCalculator.Calculate(stats, buffs?.StatsOf(creature, combat.Stats) ?? combat.Stats, skill, defense, trigger.DamageRate, _manager.Random);
            var left = Math.Max(0, state.Health - result.Damage);

            _ecs.Set(creature, state with { Health = left });

            // The escorted turns on the monster that hurt it.
            if (left > 0 && _manager.BodyOf(creature) is EscortBody escort)
            {
                escort.Machine.OnDamaged(new AiHit(attackerActor, result.Damage * HatePerDamage, result.Damage, collider is null ? AiHitKind.Skill : AiHitKind.Projectile));
            }

            seen.Add(creature);

            hits.Add(default(SkillDmgValue) with
            {
                UxActorId = actor,
                ReactionType = 0,
                DamageFlags = (byte)result.Flags,
                Damage = result.Damage,
                Health = left,
                DefenseType = (byte)defense
            });

            if (left == 0)
            {
                fallen.Add(creature);
            }
        }

        if (hits.Count == 0)
        {
            return;
        }

        var position = _ecs.Get<WorldComponent>(attacker.Entity);

        _manager.BroadcastAround(seen, new SkillActionBroadcastResponse
        {
            SkillDmgValueList = hits.ToArray(),
            SkillAction = default(SkillActionValue) with
            {
                SkillActorInfo = default(SkillActorInfoValue) with
                {
                    UxActorId = attackerActor,
                    SkillPosInfo = default(SkillActionPosInfoValue) with
                    {
                        Position = from ?? position.Position,
                        Angle = position.Rotation,
                        MotionClass = -1
                    }
                },
                Skill = skillId,
                TriggerIndex = (short)trigger.Id,
                ContinuousHit = 1
            }
        });

        foreach (var creature in fallen)
        {
            _manager.BroadcastAround(creature, new MonsterDieResponse { Actor = _ecs.Get<ActorComponent>(creature) });
        }
    }
}
