using Arch.Core;
using Lua;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Hotspot.Modules.World.Responses;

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
    /// One attack of a player as the options of its gear hear of it. The targets are struck one after the other: what an option
    /// changes on the roll of a blow counts for that blow and for the targets after it.
    /// </summary>
    private sealed class HeardAttack(LuaMaze maze, OptionEffects options, CombatTables tables, Entity player, CombatStats stats)
    {
        /// <summary>
        /// The stats the next blow of the attack is dealt with.
        /// </summary>
        public CombatStats Stats { get; private set; } = stats;

        /// <summary>
        /// What is told how the blow on the target is rolled, and gives the stats for the rest of it.
        /// </summary>
        public Func<HitResults, CombatStats> On(Entity target) => rolled =>
        {
            var outcome = options.ForeseeBlowDealt(player, rolled, target, maze.Clock.Time, Now);

            maze.Creatures.ApplyOptions(player, outcome, target);

            if (outcome.StatsChanged)
            {
                Stats = Now();
            }

            return Stats;
        };

        /// <summary>
        /// The blow on the target is worked out: the options that change no stat work.
        /// </summary>
        public void Dealt(Entity target, in DamageResult result)
        {
            maze.Creatures.ApplyOptions(player, options.AnswerBlowDealt(player, result.Flags, target, maze.Clock.Time, Now, result.Damage), target);
        }

        /// <summary>
        /// Every target is struck: what lasted for the events of this blow, or waited for them, ends.
        /// </summary>
        public void End(HitResults flags)
        {
            maze.Creatures.ApplyOptions(player, new OptionOutcome(options.EndBlowDealt(player, flags), null));
        }

        private CombatStats Now() => tables.GetPlayer(maze.Ecs, player);
    }

    /// <summary>
    /// The attack of a player for the options of its gear, or null when there are none. The blows of a weapon the player fires are
    /// the weapon's own: its gear hears of none.
    /// </summary>
    private HeardAttack? HearAttack(Entity player, in CombatStats stats, bool ofWeapon)
    {
        return !ofWeapon && creatureManager.Services is { Options: { Any: true } options } ? new HeardAttack(this, options, combat, player, stats) : null;
    }

    /// <summary>
    /// A helper struck the targets: what it kills its owner has killed, so the options of the owner's gear that name a kill work,
    /// and the effects that waited for a blow to land end with the helper's too.
    /// </summary>
    private void AnswerHelper(Entity owner, Entity[] targets, SkillDmgValue[] hits)
    {
        if (creatureManager.Services is not { Options: { Any: true } options } || !Ecs.IsAlive(owner) || Find(owner) is null)
        {
            return;
        }

        for (var i = 0; i < targets.Length; i++)
        {
            if (((HitResults)hits[i].DamageFlags & HitResults.Miss) == 0)
            {
                creatureManager.ApplyOptions(owner, new OptionOutcome(options.Release(owner, OptionCondition.AttackLands), null));
            }

            if (Ecs.Get<CreatureComponent>(targets[i]).Health == 0)
            {
                AnswerEvent(owner, OptionCondition.Killed, targets[i], hits[i].Damage);
            }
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
