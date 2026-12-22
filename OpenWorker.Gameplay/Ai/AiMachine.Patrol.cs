using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// A monster on patrol: it walks the way of its spawn box, to the way point it is given, or to a place drawn near it and kept
/// within reach of its home, and looks for enemies as it walks, if it seeks them. One that patrols with its weapon drawn does
/// not look for an enemy, and uses on its way, with nobody in front of it, a skill its script allows the moment it is ready.
/// </summary>
public sealed partial class AiMachine
{
    /// <summary>
    /// How far in front of itself a monster aims a skill it uses on nobody.
    /// </summary>
    private const float SkillAhead = 100f;

    /// <summary>
    /// How far the monster has walked since its last skill.
    /// </summary>
    private float _travel;

    private Vector3? _lastPlace;

    private void ResetPatrol()
    {
        _travel = 0f;
        _lastPlace = null;
    }

    private void StartPatrol()
    {
        if (!_host.CanMove || _host.IsStatic)
        {
            return;
        }

        if (_host.Route is { Stop: { } stop } route)
        {
            StartRoute(route, stop);

            return;
        }

        if (_host.WayPoint is { } point)
        {
            _host.SetBattlePose(false, false);
            WalkTo(point);

            return;
        }

        var home = _host.HomePosition;
        var angle = RandomBetween(_settings.AngleMin, _settings.AngleMax) * (_random.Next(2) == 0 ? -1 : 1);
        var distance = RandomBetween(_settings.MoveDistanceMin, _settings.MoveDistanceMax);
        var direction = AiMath.Direction(_host.Yaw + angle);
        var destination = _host.Position + new Vector3(direction * distance, 0f);
        var range = _settings.TargetDistanceMax;

        if (range > 0f)
        {
            destination.X = Math.Clamp(destination.X, home.X - range, home.X + range);
            destination.Y = Math.Clamp(destination.Y, home.Y - range, home.Y + range);
        }

        destination.Z = _host.Position.Z;

        // A monster that patrols runs with its weapon drawn.
        var armed = _profile.PatrolMonster;

        _host.SetBattlePose(armed, false);

        if (!_host.MoveTo(destination, armed))
        {
            ChangeState(AiState.Wait);
        }
    }

    /// <summary>
    /// A monster on a way does not stop patrolling at its point: it looks for enemies as it walks, and sets off again whenever
    /// it stands away from the point it is given, for the next one once the old is passed.
    /// </summary>
    private void UpdateWay(Vector3 point, float elapsed)
    {
        UpdateWait(elapsed);

        if (_state != AiState.Patrol || _host.IsMoving || _repathTime <= ApproachLook)
        {
            return;
        }

        _repathTime = 0f;

        WalkTo(point);
    }

    private void WalkTo(Vector3 point)
    {
        if (_host.CanMove && AiMath.Distance2D(_host.Position, point) > PlaceReached)
        {
            _host.MoveTo(point, false);
        }
    }

    /// <summary>
    /// A monster on a random patrol looks for enemies as it walks, if it seeks them, and waits once it has arrived.
    /// </summary>
    private void UpdateWalk(float elapsed)
    {
        if (!_host.IsMoving)
        {
            ChangeState(AiState.Wait);

            return;
        }

        UpdateWait(elapsed);
    }

    /// <summary>
    /// Counts the way the monster walks, and starts counting anew when it uses a skill.
    /// </summary>
    private void TrackTravel()
    {
        if (_host.IsAttacking)
        {
            _travel = 0f;
            _lastPlace = null;

            return;
        }

        // A monster that stands is not looked at again.
        if (!_host.IsMoving)
        {
            _lastPlace = null;

            return;
        }

        var place = _host.Position;

        if (_lastPlace is { } before)
        {
            _travel += AiMath.Distance2D(before, place);
        }

        _lastPlace = place;
    }

    /// <summary>
    /// A monster that patrols uses the first skill of its groups that is ready and that its script allows.
    /// </summary>
    private bool FiresPatrolSkill()
    {
        if (!_profile.PatrolMonster || _host.IsStatic || !_host.CanMove || !_host.CanAttack)
        {
            return false;
        }

        for (var group = 0; group < AiProfile.SkillSlots; group++)
        {
            var slot = ChooseSlot(group);

            if (slot is < 0 or >= AiProfile.SkillSlots || _host.GetSkill(slot) is not { } skill || Cooldown(skill.CooldownGroup) > 0f)
            {
                continue;
            }

            var ahead = _host.Position + new Vector3(AiMath.Direction(_host.Yaw) * SkillAhead, 0f);

            if (!_host.UseSkill(skill, new AiTarget(NoTarget, ahead, 0f, 0f, 1, 1, false)))
            {
                continue;
            }

            StartCooldown(skill);

            _lastSkillTime = 0f;
            _travel = 0f;

            return true;
        }

        return false;
    }
}
