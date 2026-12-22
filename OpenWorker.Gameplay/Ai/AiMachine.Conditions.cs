namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// The ways out of a state: the monster takes the first transition whose conditions hold, and a state none leads out of ticks on.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// Looks for a way out of the state. Returns whether the state was left or the monster stayed by its own decision.
    /// </summary>
    private bool Evaluate(float elapsed)
    {
        var previous = _state;

        if (!Has(previous))
        {
            return false;
        }

        var transitions = TransitionsOf(previous);

        if (transitions.Count == 0 && !HasUpdate(previous))
        {
            GoBack(previous);

            return true;
        }

        for (var index = 0; index < transitions.Count; index++)
        {
            var transition = transitions[index];
            var timers = TimersOf(transition);

            timers.Timer += elapsed;

            if (!AreMet(transition, timers))
            {
                continue;
            }

            if (transition.Output == AiState.BeforeState)
            {
                GoBack(previous);
            }
            else if (previous != transition.Output)
            {
                SetState(transition.Output);
            }

            return true;
        }

        if (previous == _state)
        {
            Tick(previous, elapsed);
        }

        return false;
    }

    private static bool HasUpdate(AiState state) => state != AiState.Attack;

    private bool AreMet(AiTransition transition, TransitionTimers timers)
    {
        for (var index = 0; index < transition.Conditions.Count; index++)
        {
            var condition = transition.Conditions[index];

            if (AiCondition.IsTimer(condition.Variable))
            {
                var time = condition.Variable switch
                {
                    AiVariable.CanAttackTime => timers.Attack,
                    AiVariable.CanMoveTime => timers.Move,
                    _ => timers.Timer
                };

                if (!condition.IsMet(time, condition.Low))
                {
                    return false;
                }

                switch (condition.Variable)
                {
                    case AiVariable.CanAttackTime:
                        timers.Attack = 0f;
                        break;

                    case AiVariable.CanMoveTime:
                        timers.Move = 0f;
                        break;

                    default:
                        timers.Timer = 0f;
                        break;
                }

                continue;
            }

            if (!IsMet(condition))
            {
                return false;
            }

            if (condition.IsRandom)
            {
                Roll(condition);
            }
        }

        return true;
    }

    private bool IsMet(AiCondition condition)
    {
        var argument = AiCondition.TakesArgument(condition.Variable) ? (int)condition.High : 0;
        var low = condition.IsRandom ? Rolled(condition) : condition.Low;

        return condition.IsMet(Read(condition.Variable, argument), low);
    }

    private bool AreMet(IReadOnlyList<AiCondition> conditions)
    {
        for (var index = 0; index < conditions.Count; index++)
        {
            if (!IsMet(conditions[index]))
            {
                return false;
            }
        }

        return true;
    }

    private double Rolled(AiCondition condition)
    {
        if (!_rolled.TryGetValue(condition, out var value))
        {
            value = Roll(condition);
        }

        return value;
    }

    private double Roll(AiCondition condition)
    {
        var low = Math.Min(condition.Low, condition.High);
        var high = Math.Max(condition.Low, condition.High);
        var value = AiCondition.IsInteger(condition.Variable)
            ? RandomBetween((int)low, (int)high)
            : low + _random.NextDouble() * (high - low);

        _rolled[condition] = value;

        return value;
    }
}
