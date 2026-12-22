using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Lua.Ai;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// What a hit does to the monster that takes it, as the clients are told in the hit: the defense type and the gauge of the
    /// armor after the blow, and the throw.
    /// </summary>
    public readonly record struct HitEffect(byte Defense, float SuperArmor, Vector3 ExtraMove, float FlySpeed);

    /// <summary>
    /// A monster takes a blow. Its super armor takes the share of the hit that the skill gives it: while the armor holds the
    /// monster shows no reaction and is not moved, unless the blow is hard; when it breaks the monster reacts like any other
    /// and, if it has a motion for it, stands helpless through the break. The reaction then runs on the body of the monster.
    /// </summary>
    /// <param name="defense">The defense type of the monster, buffs counted.</param>
    /// <param name="damage">What the hit deals.</param>
    /// <param name="armorShare">The share of the damage the skill gives to the armor, in percent.</param>
    /// <param name="survives">The monster lives on.</param>
    public HitEffect ReceiveBlow(Entity monster, in Blow blow, DefenseType defense, int damage, float armorShare, bool survives)
    {
        // The clients count the time of a broken armor themselves and break an armor they hold whole on a hit that says it
        // is empty, so an armor whose time is up is whole for this blow, not from the next step of the maze on.
        RestoreSuperArmor(monster);

        var combat = ecs.Get<MonsterCombatComponent>(monster);
        var broken = combat.SuperArmorBrokenUntil is not null;
        var seconds = 0f;
        var gauge = combat.MaxSuperArmor > 0f ? combat.SuperArmor : 0f;
        _ = Bodies.TryGetValue(monster, out var body);

        if (defense == DefenseType.SuperArmor && combat.MaxSuperArmor > 0f)
        {
            if (broken)
            {
                defense = DefenseType.Normal;
            }
            else
            {
                var taken = SuperArmorRules.Take(combat.SuperArmor, SuperArmorRules.Damage(damage, armorShare), blow.Reaction.Hardness);

                gauge = taken.Gauge;

                if (taken.Broken)
                {
                    defense = DefenseType.Normal;
                    seconds = SuperArmorRules.BreakSeconds(Animation(body, "B_SABreak_Start"), Animation(body, "B_SABreak_End"), combat.SuperArmorRecovery);
                    combat = combat with { SuperArmorBrokenUntil = Time + TimeSpan.FromSeconds(seconds) };
                }

                ecs.Set(monster, combat with { SuperArmor = gauge });
            }
        }

        var rolls = BlowRolls.Roll(Random);
        var outcome = new HitOutcome(Vector3.Zero, Vector3.Zero, 0f, false, MotionClass.None);

        if (body is not null)
        {
            if (seconds > 0f && combat.ArmorBreakMotion)
            {
                body.BreakArmor(seconds);
            }

            outcome = body.ReceiveBlow(blow, defense, survives, rolls);
        }
        else
        {
            // A monster with no mind cannot be moved by the server; the clients are told as if it could.
            var profile = new ReactionProfile(combat.WeightRank, combat.ReactionLimit, combat.StandType, combat.Rank, combat.BodyRadius);

            outcome = new MonsterReaction(profile, Navigation, static _ => 0f, Random).Hit(blow, defense, survives, ecs.Get<WorldComponent>(monster).Position, rolls);
        }

        return new HitEffect((byte)defense, gauge, outcome.ExtraMove, outcome.FlySpeed);
    }

    /// <summary>
    /// A weak blow that slows its targets by chance tells those who see the creatures it is about that it did, before it tells how
    /// hard the blow was.
    /// </summary>
    internal void TellHitSlow(SkillDmgValue[] hits, in AttackTrigger trigger, IReadOnlyList<Entity> around)
    {
        if (trigger.Reaction.SlowTime <= 0f)
        {
            return;
        }

        foreach (var hit in hits)
        {
            var time = HitSlow.TimeToTell(trigger.Reaction, (DefenseType)hit.DefenseType, HitSlow.Roll(Random));

            if (time > 0f)
            {
                BroadcastAround(around, new MovementStiffenBtResponse { Actor = hit.UxActorId, Rate = trigger.Reaction.SlowRate, Time = time });
            }
        }
    }

    private float Animation(MonsterBody? body, string name)
    {
        return body is null ? 0f : Services?.Actions.GetAnimationLength(body.Behavior.ActionFile, name) ?? 0f;
    }

    /// <summary>
    /// What a player's hit needs to know of the monster it hits: its kind, and whether it is in the air or on the ground.
    /// </summary>
    internal DamageContext ContextOf(Entity monster)
    {
        var combat = ecs.Get<MonsterCombatComponent>(monster);
        var body = BodyOf(monster);

        return DamageContext.PlayerHits(new Opponent(combat.Rank, combat.Faction, combat.StatusType), body?.IsAirborne ?? false, body?.IsLying ?? false);
    }
}
