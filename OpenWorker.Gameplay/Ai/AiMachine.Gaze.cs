using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A gaze: the monster walks along a circle around its target and keeps looking at it.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// A gaze ends when the monster has arrived, or with no target left to look at.
    /// </summary>
    private void UpdateGaze()
    {
        if (Target is null)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        if (_host.IsMoving)
        {
            return;
        }

        ChangeState(AiState.SelectAction);
    }

    private void StartGaze()
    {
        if (Target is not { } target)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        if (_host.IsMoving)
        {
            _host.StopMoving(true);
        }

        _gazing = true;
        _host.SetGaze(true);

        // Walks along a circle around the target, to one side.
        var offset = new Vector2(_host.Position.X - target.Position.X, _host.Position.Y - target.Position.Y);
        var radius = Math.Max(offset.Length(), 1f);
        var wanted = _settings.TargetDistanceMax > 0f ? RandomBetween(_settings.TargetDistanceMin, _settings.TargetDistanceMax) : radius;
        var arc = RandomBetween(_settings.MoveDistanceMin, _settings.MoveDistanceMax);
        var turn = arc / Math.Max(wanted, 1f) * (180f / MathF.PI) * (_random.Next(2) == 0 ? -1 : 1);
        var around = AiMath.Rotate(Vector2.Normalize(offset), turn) * wanted;
        var destination = new Vector3(target.Position.X + around.X, target.Position.Y + around.Y, _host.Position.Z);

        if (arc <= 0f || !_host.MoveTo(destination, false))
        {
            StopGaze();
        }
    }

    private void StopGaze()
    {
        if (!_gazing)
        {
            return;
        }

        _gazing = false;
        _host.SetGaze(false);

        if (_host.IsMoving)
        {
            _host.StopMoving(true);
        }
    }
}
