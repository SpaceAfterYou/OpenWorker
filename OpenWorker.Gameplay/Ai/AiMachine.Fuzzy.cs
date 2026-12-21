namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// How a monster leans towards a kind of action: what the script registers as fuzzy conditions raises the weight of the
/// matching ways out of the select-action state, and lowers the weight of the others.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// How long a worked-out lean stays as it is, in seconds.
    /// </summary>
    private const float FuzzyDelay = 1f;

    /// <summary>
    /// The ways out of the select-action state, in the order the weights are laid out.
    /// </summary>
    private const int SelectActions = 7;

    private const int MoveType = 1;

    private readonly float[] _fuzzyValues = new float[AiProfile.FuzzyTypes];
    private float _fuzzyTime = FuzzyDelay;
    private int _fuzzyBusy;

    private void ResetFuzzy()
    {
        Array.Clear(_fuzzyValues);
        _fuzzyTime = FuzzyDelay;
        _fuzzyBusy = 0;
    }

    /// <summary>
    /// The weights of the select-action state with the lean of the monster in them. A monster with nothing to lean on, or with
    /// one way out, keeps the weights of its script.
    /// </summary>
    private IReadOnlyList<(AiState State, int Weight)> Fuzzified(IReadOnlyList<(AiState State, int Weight)> next)
    {
        if (!_profile.HasFuzzyConditions)
        {
            return next;
        }

        var count = 0;

        for (var index = 0; index < next.Count; index++)
        {
            if (SelectIndex(next[index].State) >= 0)
            {
                count++;
            }
        }

        if (count <= 1)
        {
            return next;
        }

        Span<int> chance = stackalloc int[SelectActions];

        for (var index = 0; index < next.Count; index++)
        {
            var (state, weight) = next[index];
            var action = SelectIndex(state);

            if (action >= 0 && weight != 0 && FuzzyTypeOf(action) is var type and >= 0)
            {
                chance[action] = Chance(type, weight);
            }
        }

        // The values worked out now hold for the next second.
        if (_fuzzyTime >= FuzzyDelay)
        {
            _fuzzyTime = 0f;
        }

        // What an action that leans takes from the others: its chance shared among them. Looking at an enemy and moving go together.
        Span<float> taken = stackalloc float[AiProfile.FuzzyTypes];

        taken[0] = Share(chance[0], count);
        taken[2] = Share(chance[2], count);
        taken[3] = Share(chance[3], count);
        taken[MoveType] = chance[6] > 0 ? Share(chance[6], count) : Share(chance[4], count);

        var result = new List<(AiState, int)>(next.Count);

        for (var index = 0; index < next.Count; index++)
        {
            var (state, weight) = next[index];
            var action = SelectIndex(state);

            if (action < 0 || weight == 0)
            {
                result.Add((state, weight));

                continue;
            }

            var own = FuzzyTypeOf(action);
            var minus = 0f;

            for (var type = 0; type < AiProfile.FuzzyTypes; type++)
            {
                if (type != own)
                {
                    minus += taken[type];
                }
            }

            result.Add((state, Math.Max(0, chance[action] + weight - (int)(minus + 0.5f))));
        }

        return result;
    }

    private static float Share(int chance, int count) => chance > 0 ? chance / (count - 1) : 0f;

    private static int SelectIndex(AiState state)
    {
        return state switch
        {
            AiState.Attack => 0,
            AiState.BattleMove => 1,
            AiState.Runaway => 2,
            AiState.Protection => 3,
            AiState.Gaze => 4,
            AiState.BattleWait => 5,
            AiState.Move => 6,
            _ => -1
        };
    }

    /// <summary>
    /// The kind of lean that goes with a way out of the select-action state, or none: waiting and battle moves have none.
    /// </summary>
    private static int FuzzyTypeOf(int action)
    {
        return action switch
        {
            0 => 0,
            2 => 2,
            3 => 3,
            4 or 6 => MoveType,
            _ => -1
        };
    }

    /// <summary>
    /// How much a lean adds to the weight of an action: up to half of the weight, and never more than takes it to a hundred.
    /// </summary>
    private int Chance(int type, int weight)
    {
        var most = weight * 0.5f;

        if (most + weight > 100f)
        {
            most = 100f - weight;
        }

        return (int)(most * FuzzyValue(type) + 0.5f);
    }

    /// <summary>
    /// How much the monster leans towards a kind of action, from none (0) to wholly (1). It is worked out again once a second.
    /// </summary>
    private float FuzzyValue(int type)
    {
        if (type is < 0 or >= AiProfile.FuzzyTypes || _profile.FuzzyConditions[type].Count == 0)
        {
            return 0f;
        }

        // A script whose leans lean on each other round in a circle gets what was worked out last.
        if (FuzzyDelay > _fuzzyTime || (_fuzzyBusy & (1 << type)) != 0)
        {
            return _fuzzyValues[type];
        }

        _fuzzyBusy |= 1 << type;

        var value = 0f;
        var conditions = _profile.FuzzyConditions[type];

        for (var index = 0; index < conditions.Count; index++)
        {
            var condition = conditions[index];

            if (TryReadFuzzy(condition, out var current))
            {
                value += Membership(condition.Low, condition.High, current) * condition.Rate;
            }
        }

        _fuzzyBusy &= ~(1 << type);
        _fuzzyValues[type] = value;

        return value;
    }

    /// <summary>
    /// The number a condition looks at. A variable the monster cannot tell counts for nothing.
    /// </summary>
    private bool TryReadFuzzy(AiFuzzyCondition condition, out float value)
    {
        switch (condition.Variable)
        {
            case AiVariable.Fuzzy:
                value = FuzzyValue(condition.Parameter);

                return true;

            case AiVariable.TargetDistance or AiVariable.TargetDistanceCapsule or AiVariable.TargetDirection or AiVariable.TargetLook
                or AiVariable.CreationPositionDistance or AiVariable.StateTime or AiVariable.Health or AiVariable.TargetHealth
                or AiVariable.LastSkillTime or AiVariable.LastDamageTime or AiVariable.SpawnTime or AiVariable.ActivateTime
                or AiVariable.EnemyCount or AiVariable.UserCount or AiVariable.AggroCount or AiVariable.HitCount:
                var read = Read(condition.Variable, condition.Parameter);

                value = AiCondition.IsInteger(condition.Variable) ? (int)read : (float)read;

                return value != -1f;

            default:
                value = 0f;

                return false;
        }
    }

    /// <summary>
    /// How far a number is between the two ends of a range: nothing at the first end, everything at the second.
    /// </summary>
    private static float Membership(float first, float second, float current)
    {
        if (first == second)
        {
            return 0f;
        }

        if (second <= first)
        {
            if (current >= first)
            {
                return 0f;
            }

            return second < current ? (first - current) / (first - second) : 1f;
        }

        if (current <= first)
        {
            return 0f;
        }

        return current < second ? (current - first) / (second - first) : 1f;
    }
}
