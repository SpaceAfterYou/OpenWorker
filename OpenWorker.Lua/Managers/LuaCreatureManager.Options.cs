using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Hotspot.Modules.Persons.Enums;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Hotspot.Modules.Skill.Enums;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.System.Responses;
using OpenWorker.Hotspot;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// What the options of the gear of the players of a maze do when the events of a fight happen to them.
/// </summary>
public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// The fallen whose gear gets them up: they rise at the next step of the maze.
    /// </summary>
    private readonly List<Entity> _rising = [];

    /// <summary>
    /// A blow of a monster is about to be worked out against a player: what its gear raises when it is hurt counts for it.
    /// </summary>
    private void ForeseeBlow(Entity player, Entity attacker)
    {
        if (Services is { Options: { Any: true } options })
        {
            ApplyOptions(player, options.Foresee(player, attacker, Time, () => tables.GetPlayer(ecs, player)), attacker);
        }
    }

    /// <summary>
    /// A monster hurts a player, or misses it: the options of the gear of the player that answer to it work, those for a
    /// player caught in the air or on the ground among them.
    /// </summary>
    private void AnswerOptions(Entity player, Entity attacker, in DamageResult result)
    {
        if (Services is not { Options: { Any: true } options })
        {
            return;
        }

        CombatStats Stats() => tables.GetPlayer(ecs, player);

        var outcome = options.AnswerBlowTaken(player, result.Flags, attacker, Time, Stats, result.Damage, foreseen: true);

        // How the player was when the blow came: the throw of this blow is not dealt yet.
        if (IsInTheAir(player))
        {
            outcome = outcome.And(options.Answer(player, OptionCondition.KnockedBack, attacker, Time, Stats, result.Damage));
        }

        if (IsLying(player))
        {
            outcome = outcome.And(options.Answer(player, OptionCondition.KnockedDown, attacker, Time, Stats, result.Damage));
        }

        ApplyOptions(player, outcome, attacker);
    }

    /// <summary>
    /// A buff takes life from a player: it is hurt, so the options of its gear that answer to that work.
    /// </summary>
    /// <param name="owner">The actor who gave the buff.</param>
    internal void AnswerBuffDamage(Entity player, int owner, int damage)
    {
        if (Services is not { Options: { Any: true } options })
        {
            return;
        }

        // The buff holds its giver as the wire names it: a monster is found by its number without its kind.
        var giver = (ActorComponent)owner;
        var other = FindPlayerEntity(owner) ?? (giver.Type == ActorType.Monster ? FindMonster(giver.Identifier) : null) ?? Entity.Null;

        ApplyOptions(player, options.AnswerBlowTaken(player, default, other, Time, () => tables.GetPlayer(ecs, player), damage), other);
    }

    /// <summary>
    /// A player has fallen: the options of its gear that answer to that work.
    /// </summary>
    internal void AnswerDeath(Entity player)
    {
        if (Services is { Options: { Any: true } options })
        {
            ApplyOptions(player, options.Answer(player, OptionCondition.Died, player, Time));
        }
    }

    /// <summary>
    /// The fallen whose gear gets them up stand again, as one who comes back by itself does. In a maze that lets nobody get up
    /// they stay down and are told so.
    /// </summary>
    internal void RaiseByOptions(bool letsUp)
    {
        foreach (var player in _rising)
        {
            if (!ecs.IsAlive(player))
            {
                continue;
            }

            if (letsUp)
            {
                Revive(player, ReviveType.Auto, ecs.Get<ActorComponent>(player).Identifier);
            }
            else if (ecs.TryGet<ServerSessionComponent>(player, out var session))
            {
                session.Send(new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Character, CharacterOpcode.ReviveRes), MazeRevival.NotInThisMaze));
            }
        }

        _rising.Clear();
    }

    /// <summary>
    /// The player has left the maze: its gear gets it up here no more.
    /// </summary>
    internal void ForgetRising(Entity player) => _rising.Remove(player);

    /// <summary>
    /// A monster gets damage back: it keeps at least one point of life, and nothing happens to one that nothing can hurt or
    /// whose life is that of its parts.
    /// </summary>
    private void Reflect(Entity monster, int amount)
    {
        if (amount <= 0 || !ecs.IsAlive(monster) || !ecs.TryGet<CreatureComponent>(monster, out var creature) || creature.Health <= 0 || PartsOf(monster).Any)
        {
            return;
        }

        var defense = FrameDefenseOf(monster, ecs.Get<MonsterCombatComponent>(monster).Defense);

        if ((Buffs?.DefenseOf(monster, defense) ?? defense) == DefenseType.Invincible)
        {
            return;
        }

        var left = Math.Max(1, creature.Health - amount);

        ecs.Set(monster, creature with { Health = left });
        BroadcastAround(monster, new MonsterUpdateStatListResponse { Actor = ecs.Get<ActorComponent>(monster), Stats = [new StatKeyValuePair { byIndex = STAT_TYPE.STAT_HP_CUR, statValue = left }] });
    }

    /// <summary>
    /// The defence of a player with what the options of its gear hold on it: super armour over a player that has no better.
    /// </summary>
    private DefenseType WithOptions(Entity player, DefenseType defense)
    {
        return defense == DefenseType.Normal && Services is { Options: { Any: true } options } && options.Total(player, OptionStatus.SuperArmorDefense, Time) > 0f
            ? DefenseType.SuperArmor
            : defense;
    }

    /// <summary>
    /// Does what the options that worked ask for: the player is told the stats that changed and gets the current values given
    /// back. A player who has fallen gets none.
    /// </summary>
    /// <param name="other">The one on the other side of the event, for what an option does to it.</param>
    internal void ApplyOptions(Entity player, in OptionOutcome outcome, Entity other = default)
    {
        if (outcome.StatsChanged)
        {
            Services?.Stats?.Send(player);
        }

        if (outcome.Acts is not { } acts)
        {
            return;
        }

        foreach (var act in acts)
        {
            if (act.Status == OptionStatus.Revival)
            {
                _rising.Add(player);

                continue;
            }

            // The player alone is told: its own client shows the armour and counts its time down.
            if (act.Status == OptionStatus.SuperArmorDefense)
            {
                // A client told of it drops the defence it holds, so not over a stronger one of an animation or a buff.
                if (ecs.IsAlive(player) && OwnDefenseOfPlayer(player) == DefenseType.Normal && ecs.TryGet<ServerSessionComponent>(player, out var session))
                {
                    session.Send(new SkillDefenceTypeResponse
                    {
                        Actor = ecs.Get<ActorComponent>(player),
                        Defense = CreatureDefenseType.SuperArmor,
                        Time = act.Life / 1000f
                    });
                }

                continue;
            }

            var amount = (int)act.Value;

            // The one who struck gets a share of its own blow back.
            if (act.Status == OptionStatus.Reflection)
            {
                Reflect(other, amount);

                continue;
            }

            if (amount <= 0 || !Vitals.IsAlive(player))
            {
                continue;
            }

            switch (act.Status)
            {
                case OptionStatus.Health:
                    var health = Vitals.Heal(player, amount);
                    BroadcastAround(player, new PersonUpdateStatListResponse { Actor = ecs.Get<ActorComponent>(player).Identifier, Stats = [new ST_STAT { wStatID = (short)STAT_TYPE.STAT_HP_CUR, fValue = health }] });
                    break;

                case OptionStatus.Stamina:
                    Services?.Gauges?.Restore(player, SkillCostKind.Stamina, amount, false);
                    break;

                case OptionStatus.SoulVapor:
                    PlayerSoulVapor.Gain(ecs, player, amount);
                    break;
            }
        }
    }
}
