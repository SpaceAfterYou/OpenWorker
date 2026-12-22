using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Persons.Responses;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// What the options of the gear of the players of a maze do when the events of a fight happen to them.
/// </summary>
public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// A monster hurts a player, or misses it: the options of the gear of the player that answer to it work.
    /// </summary>
    private void AnswerOptions(Entity player, Entity attacker, in DamageResult result)
    {
        if (Services is not { Options: { Any: true } options })
        {
            return;
        }

        ApplyOptions(player, options.AnswerBlowTaken(player, result.Flags, attacker, Time, () => tables.GetPlayer(ecs, player), result.Damage));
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

        var other = FindPlayerEntity(owner) ?? FindMonster(owner) ?? Entity.Null;

        ApplyOptions(player, options.AnswerBlowTaken(player, default, other, Time, () => tables.GetPlayer(ecs, player), damage));
    }

    /// <summary>
    /// Does what the options that worked ask for: the player is told the stats that changed and gets the current values given
    /// back. A player who has fallen gets none.
    /// </summary>
    internal void ApplyOptions(Entity player, in OptionOutcome outcome)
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
            var amount = (int)act.Value;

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
