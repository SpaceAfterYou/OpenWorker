using OpenWorker.Domain.Attributes;
using OpenWorker.Domain.Enums;

namespace OpenWorker.Gameplay.Combat;

/// <summary>
/// An option of a function that a piece of gear (or a gem, or a set) gives, with the value it gives it at.
/// </summary>
public readonly record struct WornOption(short Option, float Value);

/// <summary>
/// An effect an option has put on its owner and still holds: the stat it changes and by how much, until when, and what ends it.
/// </summary>
public sealed class AppliedOption
{
    /// <summary>The place of the worn option that made it among the options worn: one worn option makes one effect.</summary>
    public required int Source { get; init; }

    public required short Option { get; init; }

    public required OptionStatus Status { get; init; }

    /// <summary>What it changes the stat by, worked out when it was put on.</summary>
    public required float Value { get; init; }

    /// <summary>When it ends by the clock; <c>null</c> for one that waits for an event or for the gear to come off.</summary>
    public TimeSpan? Until { get; set; }

    /// <summary>How long it lasts by the clock, to start again when the same option works again.</summary>
    public int Life { get; init; }

    /// <summary>The event that ends it, when it waits for one.</summary>
    public OptionCondition? ReleasedBy { get; init; }
}

/// <summary>
/// What the gear of a player does through its options of a function: the options worn and the effects they have put on the
/// player.
/// </summary>
public sealed class OptionBook
{
    private readonly List<WornOption> _worn = [];
    private readonly List<AppliedOption> _applied = [];

    public IReadOnlyList<WornOption> Worn => _worn;

    public IReadOnlyList<AppliedOption> Applied => _applied;

    /// <summary>The options are known: they were read from the gear.</summary>
    public bool Known { get; private set; }

    /// <summary>
    /// The gear changed: the worn options are these now, and the effects of options that are no longer worn end. An effect stays
    /// while the same option is worn at the same place.
    /// </summary>
    /// <returns>Whether an effect ended.</returns>
    public bool Wear(IReadOnlyList<WornOption> worn)
    {
        _worn.Clear();
        _worn.AddRange(worn);
        Known = true;

        return _applied.RemoveAll(e => e.Source >= _worn.Count || _worn[e.Source].Option != e.Option) > 0;
    }

    /// <summary>The effect an option worn at the place has now, if it has one.</summary>
    public AppliedOption? EffectOf(int source)
    {
        foreach (var effect in _applied)
        {
            if (effect.Source == source)
            {
                return effect;
            }
        }

        return null;
    }

    public void Put(AppliedOption effect) => _applied.Add(effect);

    /// <summary>The effects that end by the clock and have run out at the time end.</summary>
    /// <returns>Whether one ended.</returns>
    public bool Expire(TimeSpan now) => _applied.RemoveAll(e => e.Until is { } until && until <= now) > 0;

    /// <summary>The effects that wait for the event end with it.</summary>
    /// <returns>Whether one that changes a stat ended.</returns>
    public bool Release(OptionCondition condition)
    {
        var changed = false;

        _applied.RemoveAll(e =>
        {
            if (e.Until is not null || e.ReleasedBy != condition)
            {
                return false;
            }

            changed |= OptionRules.StatEffect(e.Status) != 0;

            return true;
        });

        return changed;
    }

    /// <summary>The player left the place: every effect ends.</summary>
    /// <returns>Whether one ended.</returns>
    public bool Clear() => _applied.RemoveAll(_ => true) > 0;
}

/// <summary>
/// The options of function a player's gear gives and what they have put on it. Made when the first option works.
/// </summary>
[EntityComponent(EntityComponentService.District)]
public readonly record struct OptionBookComponent
{
    public OptionBook? Book { get; init; }
}
