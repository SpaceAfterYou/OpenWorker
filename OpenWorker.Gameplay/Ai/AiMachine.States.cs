namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// How the machine goes from state to state: what leaving, entering and ending a state does, and the history it goes back by.
/// </summary>
public sealed partial class AiMachine
{
    private TransitionTimers TimersOf(AiTransition transition)
    {
        if (!_timers.TryGetValue(transition, out var timers))
        {
            timers = new TransitionTimers();
            _timers.Add(transition, timers);
        }

        return timers;
    }

    private IReadOnlyList<AiTransition> TransitionsOf(AiState state)
    {
        return _ordered.TryGetValue(state, out var list) ? list : _profile.GetTransitions(state);
    }

    private bool Has(AiState state) => _profile.States.Contains(state);

    /// <summary>
    /// Takes a state and starts it. The state is ignored when the monster does not have it.
    /// </summary>
    private void ChangeState(AiState state)
    {
        if (_nesting >= MaxNesting)
        {
            return;
        }

        _nesting++;

        try
        {
            SetState(state);
            BeginState();
        }
        finally
        {
            _nesting--;
        }
    }

    private bool SetState(AiState state)
    {
        if (!Has(state))
        {
            return false;
        }

        var old = _state;

        Leave(old);

        _state = state;

        _history.Add(state);

        if (_history.Count > HistorySize)
        {
            _history.RemoveAt(0);
        }

        BeginState();
        StateChanged?.Invoke(old, state);
        Enter(state);

        return true;
    }

    private void GoBack(AiState from)
    {
        if (_history.Count > 0)
        {
            _history.RemoveAt(_history.Count - 1);
        }

        var previous = _history.Count > 0 ? _history[^1] : AiState.Wait;

        if (_history.Count == 0)
        {
            _history.Add(AiState.Wait);
        }

        _state = previous;

        if (Has(from))
        {
            Leave(from);
        }

        BeginState();
        StateChanged?.Invoke(from, previous);

        if (Has(previous))
        {
            Enter(previous);
        }
    }

    /// <summary>
    /// What the machine does when a state starts, before the state itself has its say.
    /// </summary>
    private void BeginState()
    {
        _stateTime = 0f;
        _lifeTime = -1f;
        _moveStart = _host.Position;
        ResetMoveCheck();
        _statePreviousHealth = _host.Health;
        _settings = _profile.GetSettings(_state);

        if (_settings.LifeMin >= 0)
        {
            _lifeTime = _settings.LifeMax <= 0
                ? _settings.LifeMin * 0.001f
                : RandomBetween(_settings.LifeMin, _settings.LifeMax) * 0.001f;
        }
    }

    private void Enter(AiState state)
    {
        var transitions = TransitionsOf(state);

        for (var index = 0; index < transitions.Count; index++)
        {
            var transition = transitions[index];
            var timed = false;

            for (var at = 0; at < transition.Conditions.Count; at++)
            {
                var condition = transition.Conditions[at];

                if (condition.IsRandom)
                {
                    Roll(condition);
                }

                timed |= condition.Variable == AiVariable.Timer;
            }

            if (timed)
            {
                TimersOf(transition).Timer = 0f;
            }
        }

        OnEntered(state);
    }

    private void Leave(AiState state)
    {
        _stateEnded[state] = _now;

        if (state is >= AiState.AttackSkill1 and <= AiState.AttackSkill10)
        {
            _skillStarted = false;
            _skill = null;
        }
        else if (state == AiState.Gaze)
        {
            StopGaze();
        }
        else if (state == AiState.Return)
        {
            if (_profile.ReturnHealth == 0)
            {
                _host.RestoreHealth();
            }

            _host.SetInvincible(false);
        }
        else if (state == AiState.Recovery)
        {
            EndRecovery();
        }
    }

    private void CheckLifeTime()
    {
        if (_lifeTime > 0f && _stateTime >= _lifeTime)
        {
            EndState();
        }
    }

    /// <summary>
    /// The time of a state is over: it chooses where to go, by the weights the script gives.
    /// </summary>
    private void EndState()
    {
        if (_state == AiState.SelectAction)
        {
            SelectAction();

            return;
        }

        var next = _settings.NextStates;
        var total = 0;

        for (var index = 0; index < next.Count; index++)
        {
            total += Math.Max(0, next[index].Weight);
        }

        if (total == 0)
        {
            ChangeState(_settings.DefaultNext);

            return;
        }

        var roll = _random.Next(total);

        for (var index = 0; index < next.Count; index++)
        {
            var (state, weight) = next[index];

            if (roll < weight)
            {
                ChangeState(state);

                return;
            }

            roll -= weight;
        }

        ChangeState(AiState.BeforeState);
    }
}
