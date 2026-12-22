using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A monster in a fight chooses what to do next: it watches its target, and picks a way out by weight.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// The monster in a fight picks what to do next from the weights of its select-action state.
    /// </summary>
    private void SelectAction()
    {
        var next = Fuzzified(_profile.GetSettings(AiState.SelectAction).NextStates);
        var skipRunaway = _profile.RunawayHealth > 0 && HealthPercent() > _profile.RunawayHealth
            || _runawayCount >= _profile.RunawayCount;
        var count = 0;
        var total = 0;
        var only = AiState.None;

        for (var index = 0; index < next.Count; index++)
        {
            if (IsOption(next[index], skipRunaway))
            {
                count++;
                total += next[index].Weight;
                only = next[index].State;
            }
        }

        if (count == 1)
        {
            ChangeState(only);

            return;
        }

        if (total == 0)
        {
            ChangeState(AiState.BeforeState);

            return;
        }

        var roll = _random.Next(total);

        for (var index = 0; index < next.Count; index++)
        {
            if (!IsOption(next[index], skipRunaway))
            {
                continue;
            }

            var (state, weight) = next[index];

            if (roll < weight)
            {
                ChangeState(state);

                return;
            }

            roll -= weight;
        }
    }

    /// <summary>
    /// A way out of the select-action state the monster may take now: one of the fighting states, weighed, and not a run away it has
    /// no reason or no runs left for.
    /// </summary>
    private static bool IsOption((AiState State, int Weight) option, bool skipRunaway)
    {
        return option.Weight > 0
            && option.State is AiState.Attack or AiState.BattleMove or AiState.Runaway or AiState.Gaze or AiState.BattleWait or AiState.Move
            && !(skipRunaway && option.State == AiState.Runaway);
    }

    private void StartSelectAction()
    {
        _host.SetBattlePose(true, true);

        if (_lastSkillTime < 0f)
        {
            _lastSkillTime = 0f;
        }

        if (_host.IsMoving)
        {
            _host.StopMoving(true);
        }

        UpdateSelectAction(0f);
    }

    private void UpdateSelectAction(float elapsed)
    {
        if (IsFarFromHome())
        {
            return;
        }

        var target = Target;

        if (target is null)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        if (_profile.TargetLostDistance > 0f && Vector3.Distance(_host.Position, target.Value.Position) > _profile.TargetLostDistance)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        if (_retargetTime > RetargetPause)
        {
            _retargetTime = 0f;

            ForgetCalmEnemy();

            if (_host.CanMove && Target is { } enemy)
            {
                _host.FaceTo(enemy.Position);
            }
        }
    }
}
