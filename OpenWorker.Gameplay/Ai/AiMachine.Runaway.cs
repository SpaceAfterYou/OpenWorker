namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A runaway: the monster runs from its target to a place far from it. When the time of the run is over and the target is still
/// near, it runs again, and it stops for good once its moves have added up to the distance the state allows.
/// </summary>
public sealed partial class AiMachine
{
    private float _runawayTime;
    private float _runawayDuration;

    private void ResetRunaway()
    {
        _runawayTime = 0f;
        _runawayDuration = 0f;
    }

    private void StartRunaway()
    {
        // The time of a run starts over only when a run is made.
        _runawayTime = _profile.RunawayMaxTime;

        if (Target is not { } target || !_host.CanMove)
        {
            return;
        }

        _runawayCount++;

        if (RunAway(target))
        {
            _runawayTime = 0f;
        }

        _runawayDuration = RandomBetween(_profile.RunawayMinTime, _profile.RunawayMaxTime);
    }

    /// <summary>
    /// A run ends when the monster has arrived. Once its time is over, it ends when the moves of the monster in the state
    /// have added up to the state's distance; short of that it runs again while the target stands nearer than the state's
    /// distance from it.
    /// </summary>
    private void UpdateRunaway(float elapsed)
    {
        if (IsFarFromHome())
        {
            return;
        }

        if (Target is not { } target)
        {
            ChangeState(AiState.SelectAction);

            return;
        }

        _runawayTime += elapsed;

        if (_runawayTime <= _runawayDuration)
        {
            if (!_host.IsMoving)
            {
                ChangeState(AiState.SelectAction);
            }

            return;
        }

        if (!_host.CanMove)
        {
            return;
        }

        if (MovedDistance() >= _settings.MoveDistanceMax)
        {
            ChangeState(AiState.SelectAction);

            return;
        }

        if (AiMath.Distance2D(_host.Position, target.Position) < _settings.TargetDistanceMin && RunAway(target))
        {
            _runawayTime = 0f;
            _runawayDuration = RandomBetween(_profile.RunawayMinTime, _profile.RunawayMaxTime);

            return;
        }

        // A monster that stands still with nothing to run from chooses again.
        if (!_host.IsMoving)
        {
            ChangeState(AiState.SelectAction);
        }
    }

    /// <summary>
    /// Sets off for a place away from the target, at the distance of the state.
    /// </summary>
    private bool RunAway(AiTarget target)
    {
        var distanceMax = Math.Max(_settings.TargetDistanceMax, _settings.TargetDistanceMin);
        var destination = PlaceAround(target, _settings.TargetDistanceMin, distanceMax, 180f - _settings.AngleMax, 180f);

        return _host.MoveTo(destination, true);
    }
}
