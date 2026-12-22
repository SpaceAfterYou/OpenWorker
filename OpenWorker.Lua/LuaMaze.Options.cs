using Arch.Core;
using Lua;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;

namespace OpenWorker.Lua;

/// <summary>
/// The events of a maze the options of the gear of its players answer to.
/// </summary>
public partial class LuaMaze
{
    /// <summary>
    /// What the client says of a move that is a dash.
    /// </summary>
    private const byte DashRun = 100;

    /// <summary>
    /// What the client says of a move that is the start of an evade to a side: 2 to 9, or 20 and more for the evade out of a hit.
    /// Between them are the rolls, which no option hears of.
    /// </summary>
    private const byte LowestEvadeRun = 2;

    private const byte LowestRollRun = 10;

    private const byte LowestHitEvadeRun = 20;

    /// <summary>
    /// The players whose evade or roll was allowed and not yet seen to start: each is heard of once.
    /// </summary>
    private readonly HashSet<Entity> _evading = [];

    private readonly HashSet<Entity> _dashing = [];

    /// <summary>
    /// The player moves, and its client says how: the start of an evade or of a dash is an event for the options of its gear.
    /// </summary>
    [LuaIgnoreMember]
    public void Ran(Entity player, byte run)
    {
        if (!Started || Find(player) is null)
        {
            return;
        }

        if (run != DashRun)
        {
            _dashing.Remove(player);

            if (run >= LowestEvadeRun && _evading.Remove(player) && run is < LowestRollRun or >= LowestHitEvadeRun)
            {
                AnswerEvent(player, OptionCondition.Evades, player);
            }
        }
        else if (_dashing.Add(player))
        {
            AnswerEvent(player, OptionCondition.Dashes, player);
        }
    }

    /// <summary>
    /// The player picks money up: the options of its gear that name it work, and may add to it.
    /// </summary>
    /// <returns>The money they add.</returns>
    [LuaIgnoreMember]
    public int Gathered(Entity player, int gold)
    {
        if (!Started || Find(player) is null || creatureManager.Services is not { Options: { Any: true } options })
        {
            return 0;
        }

        var outcome = options.Answer(player, OptionCondition.GainsGold, player, Clock.Time, () => combat.GetPlayer(Ecs, player), gold);

        creatureManager.ApplyOptions(player, outcome);

        var added = 0;

        foreach (var act in outcome.Acts ?? [])
        {
            if (act.Status == OptionStatus.Gold)
            {
                added += Math.Max(0, (int)act.Value);
            }
        }

        return added;
    }

    /// <summary>
    /// The effects the options of the gear put on the players end when their time is out; a player whose stats changed with it is
    /// told them.
    /// </summary>
    private void StepOptions()
    {
        if (creatureManager.Services is not { Options: { Any: true } options } services)
        {
            return;
        }

        creatureManager.RaiseByOptions(services.Revival?.LetsUp(Maze) ?? true);

        for (var index = 0; index < _members.Count && !Closed; index++)
        {
            if (_members[index] is { Loaded: true, Gone: false } member && options.Expire(member.Player, Clock.Time))
            {
                services.Stats?.Send(member.Player);
            }
        }
    }

    /// <summary>
    /// What a blow of the player deals to a monster with the options of its gear that hold on it: its damage times the percent
    /// they add up to, when they add up to any.
    /// </summary>
    private int WithOptions(Entity attacker, int damage)
    {
        var rate = OptionTotal(attacker, OptionStatus.DamageRate);

        return rate > 0f ? (int)(damage * rate * 0.01f) : damage;
    }

    /// <summary>
    /// What the effects of one status the options of its gear put on the attacker add up to now.
    /// </summary>
    private float OptionTotal(Entity attacker, OptionStatus status)
    {
        return creatureManager.Services is { Options: { Any: true } options } ? options.Total(attacker, status, Clock.Time) : 0f;
    }

    /// <summary>
    /// A blow of the player lands on a monster, or misses it: the options of its gear that answer to it work.
    /// </summary>
    private void AnswerOptions(Entity player, Entity target, HitResults flags, int damage)
    {
        if (creatureManager.Services is { Options: { Any: true } options })
        {
            creatureManager.ApplyOptions(player, options.AnswerBlowDealt(player, flags, target, Clock.Time, () => combat.GetPlayer(Ecs, player), damage), target);
        }
    }

    /// <summary>
    /// Something happened to the player that the options of its gear may answer to.
    /// </summary>
    /// <param name="other">The one on the other side of the event: the player itself when there is nobody else.</param>
    /// <param name="damage">The damage of the blow that made the event.</param>
    private void AnswerEvent(Entity player, OptionCondition condition, Entity other, int damage = 0)
    {
        if (creatureManager.Services is { Options: { Any: true } options })
        {
            creatureManager.ApplyOptions(player, options.Answer(player, condition, other, Clock.Time, () => combat.GetPlayer(Ecs, player), damage), other);
        }
    }

    /// <summary>
    /// A player leaves the maze: what the options of its gear put on it stays behind.
    /// </summary>
    private void LeaveOptions(Entity player)
    {
        _evading.Remove(player);
        _dashing.Remove(player);
        creatureManager.ForgetRising(player);
        creatureManager.Services?.Options?.Leave(player);
    }
}
