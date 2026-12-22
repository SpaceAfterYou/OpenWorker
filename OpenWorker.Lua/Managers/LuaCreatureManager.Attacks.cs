using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Buffs;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// How far from the player a monster that throws it at a command may stand.
    /// </summary>
    private const float CommandThrowReach = 3000f;

    /// <summary>
    /// A blow that throws must hurt; the command's hurts as little as a blow can.
    /// </summary>
    private const float CommandThrowDamage = 0.01f;

    /// <summary>
    /// The nearest monster throws the player with a blow of one of its own skills that lifts a standing target, a blow of its body
    /// before a trap or a shot, hurting the player a little: the clients play a blow by the skill and the attack it names.
    /// </summary>
    internal CommandThrow KnockDown(Entity player)
    {
        if (!Vitals.IsAlive(player))
        {
            return default;
        }

        var at = Vitals.PositionOf(player);
        var thrower = Living.Where(e => ecs.IsAlive(e) && BodyOf(e) is { IsDead: false } && Vector3.Distance(ecs.Get<WorldComponent>(e).Position, at) <= CommandThrowReach)
            .OrderBy(e => Vector3.Distance(ecs.Get<WorldComponent>(e).Position, at))
            .FirstOrDefault();

        if (thrower == Entity.Null || BodyOf(thrower) is not { } body)
        {
            return default;
        }

        var throws = Services is not { } services
            ? []
            : body.Behavior.Skills.Where(e => e != 0)
                .SelectMany(skill => services.Actions.GetTimeline(skill, body.Behavior.ActionFile).Hits.Select(hit => (Skill: skill, hit.Trigger)))
                .Where(e => Lifts(e.Trigger))
                .OrderBy(e => !e.Trigger.HitsArea)
                .ToArray();

        if (throws.Length == 0)
        {
            return new CommandThrow(ecs.Get<CreatureComponent>(thrower).Identifier, 0, 0, false);
        }

        var (skill, trigger) = throws[0];
        var hit = HitPlayers(body, skill, trigger with { DamageRate = Math.Min(trigger.DamageRate, CommandThrowDamage) }, [player]) != 0;

        return new CommandThrow(ecs.Get<CreatureComponent>(thrower).Identifier, skill, trigger.Id, hit);
    }

    /// <summary>
    /// Whether a blow throws an enemy that stands on the ground into the air.
    /// </summary>
    private static bool Lifts(AttackTrigger trigger)
    {
        return trigger is { DamageRate: > 0f, ForAllies: false, IsSummon: false, Reaction.Height: > 0f } &&
            MonsterReaction.IsLaunch((ReactionKind)(byte)Math.Clamp(trigger.ReactionType, 0, byte.MaxValue)) && trigger.Reaches(lying: false);
    }

    /// <summary>
    /// A monster has hit the players in the area of an attack: tells everyone how hard, and who has fallen.
    /// </summary>
    /// <param name="from">Where the blow comes from when it is not the monster: the place its shot burst at.</param>
    /// <returns>The actor of the first player the clients are told was hit, zero when none was.</returns>
    internal int HitPlayers(MonsterBody attacker, int skillId, AttackTrigger trigger, IReadOnlyList<Entity> victims, Vector3? from = null)
    {
        // A blow of a monster that deals no damage neither hurts nor throws: only its buff lands, if it has one.
        if (trigger.DamageRate <= 0f)
        {
            Buffs?.GiveFromAttack(attacker.Entity, skillId, trigger, victims);

            return 0;
        }

        return HitPlayers(attacker.Entity, skillId, trigger, victims, from);
    }

    /// <param name="from">Where the blow comes from when it is not the attacker: the place of its trap or where its shot burst.</param>
    /// <returns>The actor of the first player the clients are told was hit, zero when none was.</returns>
    internal int HitPlayers(Entity attacker, int skillId, AttackTrigger trigger, IReadOnlyList<Entity> victims, Vector3? from = null)
    {
        // An attack for the side of the monster is dealt to its side; here only its buff lands. One with neither damage nor a reaction
        // hurts nobody. One with a reaction and no damage throws the players and deals them nothing, and its buff lands too.
        if (trigger.ForAllies || (trigger.DamageRate <= 0f && trigger.ReactionType == 0))
        {
            Buffs?.GiveFromAttack(attacker, skillId, trigger, victims);

            return 0;
        }

        return DealToPlayers(attacker, skillId, trigger, victims, from);
    }

    /// <summary>
    /// The blows of monsters on their own side that landed since the maze last dealt them.
    /// </summary>
    internal List<MonsterStrike> AllyStrikes { get; } = [];

    /// <summary>
    /// An attack of a monster for its side lands on those of that side it reaches. One that carries damage hurts them as it would
    /// enemies, the attacker itself among them when the attack is for it, and its buff lands on whom it left standing. A helper
    /// takes only the buff.
    /// </summary>
    /// <param name="from">Where the attack comes from when it is not the attacker: the place of its trap or where its shot burst.</param>
    /// <returns>Whether it hurt anybody.</returns>
    internal bool StrikeAllies(Entity attacker, int skillId, AttackTrigger trigger, AttackArea area, IReadOnlyList<Entity> allies, Vector3? from = null)
    {
        if (trigger.DamageRate <= 0f)
        {
            Buffs?.GiveFromHit(attacker, trigger, allies);

            return false;
        }

        Entity[] players = [.. allies.Where(e => ecs.Get<ActorComponent>(e).Type == ActorType.User)];
        Entity[] monsters = [.. allies.Where(e => Creatures.Contains(e) && !Helpers.Defended.Contains(e))];

        Buffs?.GiveFromHit(attacker, trigger, [.. allies.Except(players).Except(monsters)]);
        DealToPlayers(attacker, skillId, trigger, players, from);

        if (monsters.Length > 0)
        {
            AllyStrikes.Add(new MonsterStrike(attacker, skillId, trigger, monsters, PartsStruck(monsters, area), from));
        }

        return players.Length > 0 || monsters.Length > 0;
    }

    private int DealToPlayers(Entity attacker, int skillId, AttackTrigger trigger, IReadOnlyList<Entity> victims, Vector3? from)
    {
        if (victims.Count == 0 || !trigger.AffectsTargets || !ecs.IsAlive(attacker))
        {
            return 0;
        }

        var stats = Buffs?.StatsOf(attacker, ecs.Get<MonsterCombatComponent>(attacker).Stats) ?? ecs.Get<MonsterCombatComponent>(attacker).Stats;
        var skill = tables.GetSkill(skillId);
        var hits = new List<SkillDmgValue>();
        var fallen = new List<Entity>();
        List<Entity>? hurt = null;
        var first = 0;
        var origin = ecs.Get<WorldComponent>(attacker);
        var weight = ecs.Get<MonsterCombatComponent>(attacker).WeightRank;
        var kind = DamageContext.MonsterHits(new Opponent(ecs.Get<MonsterCombatComponent>(attacker).Rank, ecs.Get<MonsterCombatComponent>(attacker).Faction, ecs.Get<MonsterCombatComponent>(attacker).StatusType));
        var blow = new Blow(trigger.Reaction, (ReactionKind)(byte)Math.Clamp(trigger.ReactionType, 0, byte.MaxValue), trigger.DamageRate, trigger.Angle, from ?? origin.Position, from ?? origin.Position, origin.Rotation, true, weight, IsMelee: trigger.HitsArea);

        foreach (var victim in victims)
        {
            if (!Vitals.IsAlive(victim))
            {
                continue;
            }

            var defense = DefenseOfPlayer(victim);
            var shielded = Vitals.IsProtected(victim) || defense == DefenseType.Invincible;
            var harmless = shielded || trigger.DamageRate <= 0f;

            if (!harmless)
            {
                ForeseeBlow(victim, attacker);
            }

            var guard = Vitals.StatsOf(victim);
            var result = harmless
                ? new DamageResult(0, HitResults.None)
                : DamageCalculator.Calculate(stats, guard, skill, defense, trigger.DamageRate, Random, context: kind with { Flying = IsInTheAir(victim), Down = IsLying(victim) });

            if (Buffs is not null && !harmless)
            {
                result = result with { Damage = Buffs.Adjust(attacker, victim, result.Damage) };
            }

            var left = Vitals.Hurt(victim, result.Damage);

            Buffs?.AfterHit(attacker, victim, hits.Count, result.Damage, default);

            if (Buffs is not null && !harmless)
            {
                Buffs.OnCondition(victim, result.Flags.HasFlag(HitResults.Critical) ? MazeBuffs.OnCriticallyDamaged : result.Flags.HasFlag(HitResults.Miss) ? MazeBuffs.OnDamagedMissed : MazeBuffs.OnDamaged);

                if (!result.Flags.HasFlag(HitResults.Miss))
                {
                    Buffs.AfterLandedBlow(attacker, victim, stats.Special, guard.Special, result.Damage);
                }
            }

            if (!harmless)
            {
                AnswerOptions(victim, attacker, result);
            }

            var shownDefense = shielded ? DefenseType.Invincible : defense;
            var (extraMove, flySpeed) = shielded
                ? (Vector3.Zero, 0f)
                : PlayerThrow.Told(blow, new Struck(PlaceOf(victim), PlayerVitals.WeightRank, ReactionLimit.None, 0, shownDefense, false), BlowRolls.Roll(Random), Navigation, PlayerVitals.BodyRadius);

            // A player thrown into the air flies, then lies on the ground.
            if (!shielded && extraMove.Z > 0f && MonsterReaction.IsLaunch(blow.Kind) && left > 0)
            {
                Throw(victim, blow.Kind, extraMove.Z);
            }

            if (hits.Count == 0)
            {
                first = ecs.Get<ActorComponent>(victim);
            }

            hits.Add(default(SkillDmgValue) with
            {
                UxActorId = ecs.Get<ActorComponent>(victim),
                ReactionType = shielded ? (byte)0 : (byte)trigger.ReactionType,
                DamageFlags = (byte)result.Flags,
                Damage = result.Damage,
                Health = left,
                ExtraMove = extraMove,
                FlySpeed = flySpeed,
                DefenseType = (byte)shownDefense
            });

            if (left == 0)
            {
                fallen.Add(victim);
            }
            else if (result.Damage > 0)
            {
                (hurt ??= []).Add(victim);
            }
        }

        if (hits.Count == 0)
        {
            return 0;
        }

        var place = ecs.Get<WorldComponent>(attacker);
        var told = hits.ToArray();

        TellHitSlow(told, trigger, [attacker]);

        // A hit of a trap or a shot is told from the trap or from where the shot burst, facing the way its maker faces.
        BroadcastAround(attacker, new SkillActionBroadcastResponse
        {
            SkillDmgValueList = told,
            SkillAction = default(SkillActionValue) with
            {
                SkillActorInfo = default(SkillActorInfoValue) with
                {
                    UxActorId = ecs.Get<ActorComponent>(attacker),
                    SkillPosInfo = default(SkillActionPosInfoValue) with
                    {
                        Position = from ?? place.Position,
                        Angle = place.Rotation,
                        MotionClass = -1
                    }
                },
                Skill = skillId,
                TriggerIndex = (short)trigger.Id,
                ContinuousHit = 1
            }
        });

        // A blow that lands may wear the armour of the player, a fall the weapon and the armour.
        foreach (var victim in hurt ?? [])
        {
            Services?.Wear?.Hit(victim);
        }

        foreach (var victim in fallen)
        {
            Announce(victim);
        }

        Buffs?.GiveFromHit(attacker, trigger, victims);

        return first;
    }
}
