using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A monster too far from home goes back there, and cannot be hurt on the way.
/// </summary>
public sealed partial class AiMachine
{
    private bool IsFarFromHome()
    {
        // A helper goes where its owner goes and never returns to where it appeared.
        if (IsFollower || Vector3.Distance(_host.Position, _host.HomePosition) <= _profile.ReturnDistance)
        {
            return false;
        }

        ChangeState(AiState.Return);

        return true;
    }

    private void StartReturn()
    {
        ClearTarget();

        if (_host.CanMove)
        {
            _host.SetBattlePose(true, false);
            _host.StopMoving(false);
            UpdateReturn();
            _host.SetInvincible(true);
        }
    }

    private void UpdateReturn()
    {
        if (_stateTime > ReturnGiveUpTime)
        {
            _host.Teleport(_host.HomePosition);
            ChangeState(AiState.SelectAction);

            return;
        }

        if (_host.IsMoving || !_host.CanMove)
        {
            return;
        }

        // A way home that is not found now is looked for again until the time is up and the monster is put there.
        if (AiMath.Distance2D(_host.Position, _host.HomePosition) >= _host.Radius + ReturnArrival)
        {
            if (_host.MoveTo(_host.HomePosition, true))
            {
                ClearTarget();
            }

            return;
        }

        // Near its home is home: the monster stays where it stopped and waits.
        ChangeState(AiState.Wait);
    }
}
