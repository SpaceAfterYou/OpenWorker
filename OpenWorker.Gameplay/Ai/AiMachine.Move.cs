using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A move: the monster walks up to its target, or to its owner.
/// </summary>
public sealed partial class AiMachine
{
    private void StartMove()
    {
        if (StartFollowing())
        {
            return;
        }

        if (Target is not { } target)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        var distance = Vector3.Distance(_host.Position, target.Position);
        var stop = Math.Max(_settings.TargetDistanceMax, target.Radius + _host.Radius);
        var run = distance > _profile.RunDistance || _host.IsBattlePose;

        if (distance <= stop)
        {
            ChangeState(_host.IsBattlePose ? AiState.SelectAction : AiState.Wait);

            return;
        }

        var toward = Vector3.Normalize(target.Position - _host.Position);
        var wanted = Math.Max(_settings.TargetDistanceMin, target.Radius + _host.Radius);

        if (!_host.MoveTo(target.Position - toward * Math.Min(wanted, distance), run))
        {
            ChangeState(_host.IsBattlePose ? AiState.SelectAction : AiState.Wait);
        }
    }

    private void UpdateMove()
    {
        if (UpdateFollowing() || IsFarFromHome())
        {
            return;
        }

        if (!_host.IsMoving)
        {
            ChangeState(_host.IsBattlePose ? AiState.SelectAction : AiState.Wait);
        }
    }
}
