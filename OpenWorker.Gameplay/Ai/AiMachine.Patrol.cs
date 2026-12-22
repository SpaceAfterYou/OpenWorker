using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// What a monster does that patrols with its weapon drawn. Whatever skill its script lets it use, it uses on its way, with
/// nobody in front of it, the moment the skill is ready. It does not look for an enemy.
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
