using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Combat;

/// <summary>
/// Where a player is, as the options of its gear tell it: a server says whether the player is in a battle, a district or a room.
/// </summary>
public interface IOptionPlace
{
    OptionPlace PlaceOf(Entity player);
}

/// <summary>
/// Which of the effects of options an event asks for: those that change a stat, the others, or all.
/// </summary>
public enum OptionInvoke : byte
{
    /// <summary>Only the options that change a stat.</summary>
    Stat = 0,

    /// <summary>Only the options that do something else (heal, cut cooldowns).</summary>
    Other = 1,

    All = 2
}

/// <summary>
/// What an option that worked asks of the one who has the place of the player: something that happens once, which the book of
/// options does not hold (a current value given back), or what is to be told about an effect the book holds.
/// </summary>
/// <param name="Life">How long the effect lasts, in milliseconds, for one the client is told of.</param>
public readonly record struct OptionAct(OptionStatus Status, float Value, int Life = 0);

/// <summary>
/// What an event made the options of gear do: whether a stat of the player changed (its stats are worked out and told again),
/// the cuts of running cooldowns it asks for, in percent, one for each option that works, and what else is to be done.
/// </summary>
public readonly record struct OptionOutcome(bool StatsChanged, IReadOnlyList<float>? Cuts, IReadOnlyList<OptionAct>? Acts = null)
{
    public static OptionOutcome None => default;

    /// <summary>What this and a later event did, one after the other.</summary>
    public OptionOutcome And(in OptionOutcome later) => new(StatsChanged || later.StatsChanged, Join(Cuts, later.Cuts), Join(Acts, later.Acts));

    private static IReadOnlyList<T>? Join<T>(IReadOnlyList<T>? first, IReadOnlyList<T>? second)
    {
        return first is null ? second : second is null ? first : [.. first, .. second];
    }
}

/// <summary>
/// The options of function that the gear of a player gives. An event of the fight or of the player's own moves asks
/// <see cref="Raise"/> which of the worn options work now (their place, the one on the other side, their chance and situation),
/// and the ones that do put their effect on the player: a stat for the time the option names, or a cut of the cooldowns at once.
/// The stats of the player read the effects through <see cref="AddTo"/>.
/// </summary>
public sealed class OptionEffects(World world, GearStats? gear = null, ReadOnlyCollection<CreateOptionRow>? rows = null, IOptionPlace? places = null, Random? random = null)
{
    private readonly RowIndex<short, CreateOptionRow> _rows = (rows ?? new ReadOnlyCollection<CreateOptionRow>([])).IndexBy(e => e.Id);
    private readonly Random _random = random ?? Random.Shared;

    private const byte PartnerSelf = 1;

    // What a reference of the table is, by its number.
    private const byte ReferenceAttack = 1;
    private const byte ReferenceDefense = 3;
    private const byte ReferenceHealth = 8;
    private const byte ReferenceSoulGauge = 12;
    private const byte ReferenceStamina = 13;
    private const byte ReferenceSoulVapor = 14;

    /// <summary>The reference numbers that are given by the event: what was dealt or taken, or gained.</summary>
    private const byte ReferenceDamageDealt = 2;
    private const byte ReferenceDamageTaken = 4;
    private const byte ReferenceEther = 5;
    private const byte ReferenceGold = 6;
    private const byte ReferenceExperience = 7;

    /// <summary>Whether the table holds options at all.</summary>
    public bool Any => _rows.Count > 0;

    public OptionPlace PlaceOf(Entity player) => places?.PlaceOf(player) ?? OptionPlace.District;

    /// <summary>
    /// The options of function the player's gear gives and the effects they hold, or null before the first option works.
    /// </summary>
    public OptionBook? BookOf(Entity player)
    {
        return world.IsAlive(player) && world.TryGet<OptionBookComponent>(player, out var component) ? component.Book : null;
    }

    /// <summary>
    /// Adds what the options do to the stats of a player into its sheet: the options its gear gives whenever it is worn, and the
    /// effects of the options that worked on an event. The sheet also tells the book the options worn now. A value that is a share
    /// of a stat is that share of the stat the sheet makes without any of this.
    /// </summary>
    public void AddTo(Entity player, StatSheet sheet, Func<StatSheet, CombatStats>? basis = null)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        var book = BookOf(player);

        book?.Wear(sheet.Options);

        List<(int Effect, float Value)>? effects = null;
        CombatStats? origin = null;
        var place = PlaceOf(player);

        foreach (var worn in sheet.Options)
        {
            // A worn option that works for as long as the gear is worn has no chance to roll and no situation to ask.
            if (!_rows.TryGet(worn.Option, out var row) || row.Condition != (byte)OptionCondition.Worn || row.Situation != 0 || row.Chance is not (0 or 100)
                || !OptionRules.WorksIn(row, place))
            {
                continue;
            }

            var effect = OptionRules.StatEffect((OptionStatus)row.Status);

            if (effect == 0)
            {
                continue;
            }

            var reference = 0f;

            if (OptionRules.NeedsReference(row))
            {
                origin ??= basis?.Invoke(sheet);

                if (origin is not { } stats || !TryReference(row.Reference, () => stats, 0f, out reference))
                {
                    continue;
                }
            }

            (effects ??= []).Add((effect, OptionRules.ValueOf(row, worn.Value, reference)));
        }

        if (book is not null)
        {
            foreach (var applied in book.Applied)
            {
                if (OptionRules.StatEffect(applied.Status) is var effect and not 0)
                {
                    (effects ??= []).Add((effect, applied.Value));
                }
            }
        }

        if (effects is not null)
        {
            foreach (var (effect, value) in effects)
            {
                sheet.Apply(effect, value);
            }
        }
    }

    /// <summary>
    /// Something happened to the player that the options of its gear answer to. Every worn option that names the condition and
    /// works in the place against the one on the other side, rolls its chance and finds its situation met, puts its effect on
    /// the player: an option that already has an effect only starts the time of it again.
    /// </summary>
    /// <param name="other">The one on the other side of the event; the player itself for the player's own moves.</param>
    /// <param name="scene">What the situations of the options look at.</param>
    /// <param name="stats">The stats of the player now, for a value that is a share of one; asked only when an option needs them.</param>
    /// <param name="reference">What the event dealt, took or gained, for a value that is a share of it.</param>
    /// <param name="lasts">The event goes on after this and is ended with <see cref="Release"/>: until then an option that lasts for
    /// its own event keeps its effect, and one that does something once does it once.</param>
    public OptionOutcome Raise(
        Entity player,
        OptionCondition condition,
        in OptionOpponent other,
        in OptionScene scene,
        TimeSpan now,
        OptionInvoke invoke = OptionInvoke.All,
        Func<CombatStats>? stats = null,
        float reference = 0f,
        bool lasts = false)
    {
        if (_rows.Count == 0 || !world.IsAlive(player) || Ensure(player) is not { } book)
        {
            return OptionOutcome.None;
        }

        var place = PlaceOf(player);
        var changed = false;
        List<float>? cuts = null;
        List<OptionAct>? acts = null;

        for (var source = 0; source < book.Worn.Count; source++)
        {
            var worn = book.Worn[source];

            if (!_rows.TryGet(worn.Option, out var row) || row.Condition != (byte)condition)
            {
                continue;
            }

            var status = (OptionStatus)row.Status;
            var isStat = OptionRules.IsStatKind(status);

            // A status that is not built does nothing.
            if (!OptionRules.IsBuilt(status) || (invoke == OptionInvoke.Stat && !isStat) || (invoke == OptionInvoke.Other && isStat))
            {
                continue;
            }

            if (!OptionRules.WorksIn(row, place) || !OptionRules.WorksAgainst(row.Target, other) || !OptionRules.Rolls(row, worn.Value, _random))
            {
                continue;
            }

            // The side an option works on is the player itself when it says so, and the other side's vitals otherwise.
            var seen = row.ApplyTarget == PartnerSelf ? scene with { Other = scene.Owner } : scene;

            if (!OptionRules.SituationHolds(row, seen))
            {
                continue;
            }

            if (book.EffectOf(source) is { } held)
            {
                if (held.Until is not null)
                {
                    held.Until = now + TimeSpan.FromMilliseconds(held.Life);

                    // The client counts the time down by itself, so it is told of the new one.
                    if (OptionRules.IsTold(status))
                    {
                        (acts ??= []).Add(new OptionAct(status, held.Value, held.Life));
                    }
                }

                continue;
            }

            var share = 0f;

            if (OptionRules.NeedsReference(row) && !TryReference(row.Reference, stats, reference, out share))
            {
                continue;
            }

            var value = OptionRules.ValueOf(row, worn.Value, share);

            // A cut of the cooldowns acts at once and leaves nothing to end.
            if (status == OptionStatus.Cooldown)
            {
                (cuts ??= []).Add(value);

                continue;
            }

            var byClock = OptionRules.EndsByClock(row);

            // What happens once is done at once; the book keeps it only for the time its row names or while the event lasts, so as
            // not to do it again.
            if (OptionRules.IsInstant(status))
            {
                (acts ??= []).Add(new OptionAct(status, value));

                if (!byClock && !lasts)
                {
                    continue;
                }
            }

            // An effect that lasts only while its own event is processed changes something only before the blow is worked out,
            // when the stats alone are raised; afterwards it would change nothing.
            if (!byClock && !lasts && invoke != OptionInvoke.Stat && OptionRules.ReleasedBy(row) == condition)
            {
                continue;
            }

            book.Put(new AppliedOption
            {
                Source = source,
                Option = worn.Option,
                Status = status,
                Value = value,
                Life = row.Life,
                Until = byClock ? now + TimeSpan.FromMilliseconds(row.Life) : null,
                ReleasedBy = byClock ? null : OptionRules.ReleasedBy(row)
            });

            changed |= OptionRules.StatEffect(status) != 0;

            if (OptionRules.IsTold(status))
            {
                (acts ??= []).Add(new OptionAct(status, value, byClock ? row.Life : 0));
            }
        }

        return new OptionOutcome(changed, cuts, acts);
    }

    /// <summary>
    /// A blow of a fight lands, is missed, or hurts: the effects that waited for this event end, then the options of the gear of
    /// the player that name it work against the one on the other side.
    /// </summary>
    /// <param name="other">The monster or the player on the other side of the blow.</param>
    /// <param name="stats">The stats of the player now, for a value that is a share of one.</param>
    /// <param name="reference">The damage the blow dealt or took, for a value that is a share of it.</param>
    public OptionOutcome Answer(Entity player, OptionCondition condition, Entity other, TimeSpan now, Func<CombatStats>? stats = null, float reference = 0f,
        OptionInvoke invoke = OptionInvoke.All)
    {
        if (_rows.Count == 0 || !world.IsAlive(player))
        {
            return OptionOutcome.None;
        }

        var released = new OptionOutcome(Release(player, condition), null);

        return released.And(Raise(player, condition, OpponentOf(other), SceneOf(player), now, invoke, stats, reference));
    }

    /// <summary>
    /// A blow of a monster is about to be worked out against the player: the options of its gear that change a stat when it is
    /// hurt work first, so that they change this blow too. Those that last only for their own event end when the blow is
    /// answered.
    /// </summary>
    public OptionOutcome Foresee(Entity player, Entity other, TimeSpan now, Func<CombatStats>? stats = null)
    {
        if (_rows.Count == 0 || !world.IsAlive(player))
        {
            return OptionOutcome.None;
        }

        var released = new OptionOutcome(Release(player, OptionCondition.Damaged), null);

        return released.And(Raise(player, OptionCondition.Damaged, OpponentOf(other), SceneOf(player), now, OptionInvoke.Stat, stats));
    }

    /// <summary>
    /// A blow of the player is rolled and not worked out yet: the options of its gear that change a stat when it lands, misses or
    /// is critical work first, so that they change this blow too.
    /// </summary>
    /// <param name="rolled">What has just been rolled: a miss, a critical blow, or neither for one that lands.</param>
    public OptionOutcome ForeseeBlowDealt(Entity player, HitResults rolled, Entity other, TimeSpan now, Func<CombatStats>? stats = null)
    {
        if (_rows.Count == 0 || !world.IsAlive(player))
        {
            return OptionOutcome.None;
        }

        // The last event of a blow is the one its last roll made.
        return Raise(player, OptionRules.ConditionsOfBlow(rolled, false)[^1], OpponentOf(other), SceneOf(player), now, OptionInvoke.Stat, stats, lasts: true);
    }

    /// <summary>
    /// A blow of the player is worked out: the options of its gear that name its events and change no stat work against the monster
    /// hit (see <see cref="OptionRules.ConditionsOfBlow"/>). The events last until <see cref="EndBlowDealt"/>.
    /// </summary>
    /// <param name="other">The monster the blow is dealt to.</param>
    /// <param name="damage">The damage the blow dealt.</param>
    public OptionOutcome AnswerBlowDealt(Entity player, HitResults flags, Entity other, TimeSpan now, Func<CombatStats>? stats = null, float damage = 0f)
    {
        var outcome = OptionOutcome.None;

        if (_rows.Count == 0 || !world.IsAlive(player))
        {
            return outcome;
        }

        foreach (var condition in OptionRules.ConditionsOfBlow(flags, false))
        {
            outcome = outcome.And(Raise(player, condition, OpponentOf(other), SceneOf(player), now, OptionInvoke.Other, stats, damage, lasts: true));
        }

        return outcome;
    }

    /// <summary>
    /// All the blows of an attack of the player are worked out: the effects that lasted for the events of this one, or waited for
    /// them, end. True when a stat of the player changed with it.
    /// </summary>
    public bool EndBlowDealt(Entity player, HitResults flags)
    {
        var changed = false;

        foreach (var condition in OptionRules.ConditionsOfBlow(flags, false))
        {
            changed |= Release(player, condition);
        }

        return changed;
    }

    /// <summary>
    /// A blow of a monster hurts the player, is dodged or is critical: the effects that waited for each event of the blow end and
    /// the options of the gear that name it work against the monster (see <see cref="OptionRules.ConditionsOfBlow"/>).
    /// </summary>
    /// <param name="other">The monster that strikes.</param>
    /// <param name="damage">The damage the blow took.</param>
    /// <param name="foreseen">The blow was told before it was worked out (<see cref="Foresee"/>), so the stats of being hurt
    /// are raised already.</param>
    public OptionOutcome AnswerBlowTaken(Entity player, HitResults flags, Entity other, TimeSpan now, Func<CombatStats>? stats = null, float damage = 0f, bool foreseen = false)
    {
        var outcome = OptionOutcome.None;

        foreach (var condition in OptionRules.ConditionsOfBlow(flags, true))
        {
            var invoke = foreseen && condition == OptionCondition.Damaged ? OptionInvoke.Other : OptionInvoke.All;

            outcome = outcome.And(Answer(player, condition, other, now, stats, damage, invoke));
        }

        return outcome;
    }

    /// <summary>
    /// What the effects of one status on the player add up to now: zero when it has none.
    /// </summary>
    public float Total(Entity player, OptionStatus status, TimeSpan now)
    {
        var total = 0f;

        foreach (var effect in BookOf(player)?.Applied ?? [])
        {
            if (effect.Status == status && !(effect.Until <= now))
            {
                total += effect.Value;
            }
        }

        return total;
    }

    /// <summary>
    /// Who stands on the other side of an event, as the options tell them apart: a monster by its rank and faction, a player by its hero.
    /// </summary>
    private OptionOpponent OpponentOf(Entity other)
    {
        if (!world.IsAlive(other))
        {
            return default;
        }

        if (world.TryGet<MonsterCombatComponent>(other, out var monster))
        {
            return OptionOpponent.OfMonster(monster.Rank, monster.Faction, 0);
        }

        return world.TryGet<PersonInfoComponent>(other, out var person) ? OptionOpponent.OfPlayer(person.Hero) : default;
    }

    /// <summary>
    /// An event ends the effects that wait for it. True when a stat of the player changed with it.
    /// </summary>
    public bool Release(Entity player, OptionCondition condition) => BookOf(player)?.Release(condition) ?? false;

    /// <summary>
    /// Time passes: the effects that last by the clock end when their time is out. True when a stat of the player changed with it.
    /// </summary>
    public bool Expire(Entity player, TimeSpan now) => BookOf(player)?.Expire(now) ?? false;

    /// <summary>
    /// The player leaves the place it was in: what the options put on it ends. True when a stat of the player changed with it.
    /// </summary>
    public bool Leave(Entity player) => BookOf(player)?.Clear() ?? false;

    /// <summary>
    /// What the situations of the options look at for the player: its life and gauges as its abilities hold them.
    /// </summary>
    public OptionScene SceneOf(Entity player, int party = 0)
    {
        var states = BuffBook.Of(world, player) is { } book ? (Func<int, bool>)(effect => book.Buffs.Any(e => (int)e.Definition.Effect == effect)) : null;

        return new OptionScene(world.TryGet<AbilityComponent>(player, out var ability) ? VitalsOf(ability) : default, default, party, states);
    }

    private static OptionVitals VitalsOf(in AbilityComponent ability)
    {
        return new OptionVitals(
            ability.Health.Current, ability.Health.Max, ability.SoulGain.Current, ability.SoulGain.Max, ability.Stamina.Current, ability.Stamina.Max,
            ability.SuperArmor.Current, ability.SuperArmor.Max);
    }

    /// <summary>
    /// The book of the player, made when it is first needed with the options its gear gives.
    /// </summary>
    private OptionBook? Ensure(Entity player)
    {
        if (BookOf(player) is { } found)
        {
            return found;
        }

        if (!world.TryGet<InventoryComponent>(player, out var inventory))
        {
            return null;
        }

        var book = new OptionBook();
        var sheet = new StatSheet();

        gear?.Collect(inventory.Value, sheet);
        book.Wear(sheet.Options);

        if (world.Has<OptionBookComponent>(player))
        {
            world.Set(player, new OptionBookComponent { Book = book });
        }
        else
        {
            world.Add(player, new OptionBookComponent { Book = book });
        }

        return book;
    }

    /// <summary>
    /// The number a value that is a share of a stat or of what an event dealt is a share of; false for a reference nothing here
    /// can give.
    /// </summary>
    private static bool TryReference(byte kind, Func<CombatStats>? stats, float given, out float value)
    {
        value = 0f;

        switch (kind)
        {
            case ReferenceDamageDealt or ReferenceDamageTaken or ReferenceEther or ReferenceGold or ReferenceExperience:
                value = given;

                return true;

            case ReferenceAttack or ReferenceDefense or ReferenceHealth or ReferenceSoulGauge or ReferenceStamina or ReferenceSoulVapor when stats is not null:
                var now = stats();

                value = kind switch
                {
                    ReferenceAttack => now.Physical.AttackMax,
                    ReferenceDefense => now.Physical.Defense,
                    ReferenceHealth => now.MaxHealth,
                    ReferenceSoulGauge => now.SoulGaugeMax,
                    ReferenceStamina => now.StaminaMax,
                    _ => now.SoulVaporMax
                };

                return true;

            default:
                return false;
        }
    }
}
