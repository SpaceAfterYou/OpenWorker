namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// Whom the monster looks for, takes as its target and lets go.
/// </summary>
public sealed partial class AiMachine
{
    private AiTarget? Target => _targetId == NoTarget ? null : _host.GetTarget(_targetId);

    private void AddAggro(int id, float value)
    {
        if (!_aggro.TryGetValue(id, out var aggro))
        {
            aggro = new Aggro();
            _aggro.Add(id, aggro);
        }

        aggro.Value += value;
        aggro.Time = _now;
        _aggroChanged = true;
    }

    private void ChangeTarget(int id)
    {
        // A taunt holds the monster on the one who gave it for as long as that one is there to be fought.
        if (_taunt != NoTarget)
        {
            if (_host.GetTarget(_taunt) is not null)
            {
                id = _taunt;
            }
            else
            {
                _taunt = NoTarget;
            }
        }

        if (_targetId == id)
        {
            return;
        }

        _targetId = id;

        LeavePlace();

        _host.SetTarget(id);

        // A new target starts the waiting of the transitions of the state anew.
        if (_state == AiState.SelectAction)
        {
            var transitions = TransitionsOf(_state);

            for (var index = 0; index < transitions.Count; index++)
            {
                var timers = TimersOf(transitions[index]);

                timers.Timer = 0f;
                timers.Attack = 0f;
                timers.Move = 0f;
            }
        }
    }

    private void ClearTarget()
    {
        ChangeTarget(NoTarget);
    }

    private void SearchTarget()
    {
        var sight = SightDistance;

        if (sight <= 0f || _host.FindEnemy(sight) is not { } enemy)
        {
            return;
        }

        if (enemy.Id != _targetId)
        {
            AddAggro(enemy.Id, AggroPerSighting);
            ChooseEnemyByHate();

            if (_targetId != NoTarget && CallsGroup)
            {
                AlertGroup();
            }
        }
    }
}
