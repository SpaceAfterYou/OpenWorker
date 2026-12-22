using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// The state of one skill: the monster comes into reach of its target, turns to it, uses the skill and goes on.
/// </summary>
public sealed partial class AiMachine
{
    private void StartAttackSkill(int group)
    {
        if (_profile.HasSkillGroups && group >= AiProfile.SkillSlots)
        {
            ChangeState(AiState.SelectAction);

            return;
        }

        var slot = ChooseSlot(group);

        if (slot is < 0 or >= AiProfile.SkillSlots || _host.GetSkill(slot) is not { } skill)
        {
            ChangeState(AiState.SelectAction);

            return;
        }

        if (TargetFor(skill) is not { } target)
        {
            ChangeState(AiState.Wait);

            return;
        }

        _skill = skill;
        _skillSlot = slot;
        _skillGroup = group;
        _skillStarted = false;

        TakePlace(target, skill);
    }

    private void UpdateAttackSkill(float elapsed)
    {
        var target = _skill is { } chosen ? TargetFor(chosen) : Target;

        if (target is null)
        {
            ClearTarget();
            ChangeState(AiState.Wait);

            return;
        }

        if (_skillStarted)
        {
            if (!_host.IsAttacking)
            {
                var next = ActionAfterSkill(_skillSlot, _skillGroup);

                _skill = null;
                _skillSlot = -1;
                _skillGroup = -1;
                _skillStarted = false;

                ChangeState(next != AiState.None ? next : AiState.SelectAction);
            }

            return;
        }

        if (_skill is null || _stateTime > SkillGiveUpTime || AreMet(_profile.CancelSkillConditions) && _profile.CancelSkillConditions.Count > 0)
        {
            ChangeState(AiState.SelectAction);

            return;
        }

        var distance = SkillDistance(_host.Position, target.Value.Position);

        // In reach it starts the skill when it looks at the target; one that looks away walks on to its place, and turns there.
        if (_host.CanAttack && distance >= _skill.RangeMin - RangeSlack && distance <= _skill.RangeMax + target.Value.Radius
            && (LooksAt(target.Value, _skill) || !_host.IsMoving && (!_host.CanMove || IsAtPlace(target.Value))))
        {
            _host.FaceTo(target.Value.Position);

            if (_host.IsMoving)
            {
                _host.StopMoving(true);
            }

            UseSkillOn(target.Value, _skill);

            return;
        }

        if (_host.IsRooted)
        {
            // A monster that cannot walk gives up on a target that stays out of reach.
            if (_stateTime > RootedGiveUpTime)
            {
                ChangeState(AiState.Wait);
            }

            return;
        }

        if (!_host.CanMove)
        {
            return;
        }

        // A walk that is blocked gets nowhere: the monster uses the skill from where it stands, if it can, and tries again at
        // the next look.
        if (IsWalkBlocked())
        {
            if (_host.CanAttack && LooksAt(target.Value, _skill))
            {
                _host.StopMoving(true);

                UseSkillOn(target.Value, _skill);
            }

            return;
        }

        Approach(target.Value, _skill);
    }

    private void UseSkillOn(AiTarget target, AiSkill skill)
    {
        if (!_host.UseSkill(skill, target))
        {
            return;
        }

        StartCooldown(skill);

        _skillStarted = true;
        _preSkillDamageCount = 0;
        _hitCount = 0;
        _lastSkillTime = 0f;
    }

    /// <summary>
    /// Whether the monster may start the skill the way it looks: the target lies within the skill's angle of it (never under
    /// <see cref="DefaultSkillAngle"/>), the skill starts whatever way it looks, the monster never walks, or the target is
    /// close against it.
    /// </summary>
    private bool LooksAt(AiTarget target, AiSkill skill)
    {
        if (skill.IgnoresRotation || _host.IsRooted || AiMath.Distance2D(_host.Position, target.Position) <= _host.Radius + LookSlack)
        {
            return true;
        }

        return AiMath.AngleBetween(_host.Yaw, AiMath.YawTo(_host.Position, target.Position)) <= Math.Max(skill.Angle, DefaultSkillAngle);
    }

    /// <summary>
    /// The monster stands at the place it holds around the target.
    /// </summary>
    private bool IsAtPlace(AiTarget target)
    {
        return _place != TargetPlaces.None && _placeTarget == target.Id
            && AiMath.Distance2D(_host.Position, target.Position + new Vector3(_placeOffset, 0f)) < PlaceReached;
    }

    /// <summary>
    /// Below this height between the two, the reach of a skill is the distance less that height.
    /// </summary>
    private const float SkillReachLevel = 200f;

    /// <summary>
    /// How far a target is for the reach of a skill: the distance, less the height between the two when they stand on nearly one
    /// level, so a target a little above or below is reached as if it stood level.
    /// </summary>
    private static float SkillDistance(Vector3 from, Vector3 to)
    {
        var distance = Vector3.Distance(from, to);
        var height = MathF.Abs(to.Z - from.Z);

        return height < SkillReachLevel ? distance - height : distance;
    }
}
