namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// The patrol of a monster whose spawn box gives it a way of points. It walks to its point, stays there as long as the point
/// says, and goes on to the point the way leads to. The place it returns to after a fight is the point it has gone on to. The
/// way may end at a point that removes the monster. When the way is over, the monster patrols round where it stands.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// How many times a monster sets out for a point and stops short of it before it takes the point as reached.
    /// </summary>
    private const int WayTries = 3;

    private void StartRoute(WayRoute route, WayStop stop)
    {
        route.Tries = 0;

        TakePose(route, stop);

        if (_profile.PatrolMonster)
        {
            _host.SetBattlePose(true, false);
        }

        WalkToStop(route, stop);
    }

    private void UpdateRoute(WayRoute route, float elapsed)
    {
        if (route.Stop is not { } stop)
        {
            ChangeState(AiState.Wait);

            return;
        }

        // On its way it looks around for somebody to fight, as it does while it waits.
        if (!_host.CanMove || _host.IsMoving)
        {
            if (_host.IsMoving)
            {
                route.Tries = 0;
            }

            UpdateWait(elapsed);

            return;
        }

        if (AiMath.Distance2D(_host.Position, stop.Centre) > PlaceReached && route.Tries < WayTries)
        {
            WalkToStop(route, stop);

            return;
        }

        if (route.DeleteReserved)
        {
            _host.Die();

            return;
        }

        // The monster may break its wait with a movement of its own the first moment it is there.
        if (stop.Delay > 0f && route.Waited <= 0f)
        {
            PlayWaitAction(stop);
        }

        switch (route.Advance(elapsed))
        {
            case WayStep.Waiting:
                UpdateWait(elapsed);
                break;

            case WayStep.Moved when route.Stop is { } next:
                _host.MoveHome(next.Centre);
                TakePose(route, next);
                WalkToStop(route, next);
                break;

            default:
                ChangeState(AiState.Wait);
                break;
        }
    }

    private void WalkToStop(WayRoute route, WayStop stop)
    {
        route.Tries++;

        // A monster with its weapon drawn runs.
        _host.MoveTo(stop.Centre, _host.IsBattlePose);
    }

    private void TakePose(WayRoute route, WayStop stop)
    {
        if (route.PoseDue)
        {
            route.PoseDue = false;

            _host.SetBattlePose(stop.Battle, false);
        }
    }

    private void PlayWaitAction(WayStop stop)
    {
        if (stop.IdleRatio > 0 && stop.IdleAction.Length > 0)
        {
            if (_random.Next(100) <= stop.IdleRatio)
            {
                _host.PlayAction(stop.IdleAction);
            }
        }
        else if (_host.IsBattlePose)
        {
            _host.SetBattlePose(false, true);
        }
    }
}
