namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// The skills of the monster: their cooldowns, the one a group uses now, and the order the attack state weighs them in.
/// </summary>
public sealed partial class AiMachine
{
    private double CooldownEnd(int group) => _cooldowns.GetValueOrDefault(group);

    private float Cooldown(int group)
    {
        var end = Math.Max(CooldownEnd(group), _globalCooldownEnd);

        return (float)Math.Max(0, end - _now);
    }

    private bool IsGroupCooling(int group)
    {
        if (group is < 0 or >= AiProfile.SkillSlots)
        {
            return false;
        }

        var slots = _profile.SkillGroups[group];

        for (var index = 0; index < slots.Count; index++)
        {
            var slot = slots[index];

            if (slot > 0 && _host.GetSkill(slot - 1) is { } skill && Cooldown(skill.CooldownGroup) > 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsSkillCooling(int skillId)
    {
        for (var slot = 0; slot < AiProfile.SkillSlots; slot++)
        {
            if (_host.GetSkill(slot) is { } skill && skill.Id == skillId)
            {
                return Cooldown(skill.CooldownGroup) > 0;
            }
        }

        return false;
    }

    private void StartCooldown(AiSkill skill)
    {
        if (skill.Cooldown <= 0f && skill.GlobalCooldown <= 0f)
        {
            return;
        }

        var end = _now + skill.Cooldown;

        _cooldowns[skill.CooldownGroup] = Math.Max(CooldownEnd(skill.CooldownGroup), end);
        _globalCooldownEnd = Math.Max(_globalCooldownEnd, _now + skill.GlobalCooldown);
    }

    private bool CanChoose(int slot, int group)
    {
        if (group is >= 0 and < AiProfile.SkillSlots && !AreMet(_profile.SkillGroupRules[group][slot].Conditions))
        {
            return false;
        }

        return AreMet(_profile.SkillRules[slot].Conditions);
    }

    /// <summary>
    /// The slot of the skill a group of skills uses now.
    /// </summary>
    private int ChooseSlot(int group)
    {
        if (!_profile.HasSkillGroups)
        {
            return group;
        }

        Span<int> order = [0, 1, 2];

        switch (_profile.SkillSortTypes[group])
        {
            case 1:
                _random.Shuffle(order);
                break;

            case 2:
                order[0] = _skillOrder[group];
                order[1] = (_skillOrder[group] + 1) % 3;
                order[2] = (_skillOrder[group] + 2) % 3;
                break;
        }

        foreach (var position in order)
        {
            var number = _profile.SkillGroups[group][position];

            if (number <= 0 || number > AiProfile.SkillSlots)
            {
                continue;
            }

            var slot = number - 1;

            if (_host.GetSkill(slot) is { } skill && Cooldown(skill.CooldownGroup) <= 0f && CanChoose(slot, group))
            {
                if (_profile.SkillSortTypes[group] == 2)
                {
                    _skillOrder[group] = (position + 1) % 3;
                }

                return slot;
            }
        }

        if (_profile.SkillSortTypes[group] == 2)
        {
            _skillOrder[group] = 1;
        }

        // Nothing fits: the first skill is the one that is used, but a monster that patrols uses none.
        return _profile.PatrolMonster ? -1 : 0;
    }

    private AiState ActionAfterSkill(int slot, int group)
    {
        if (group is < 0 or >= AiProfile.SkillSlots || slot is < 0 or >= AiProfile.SkillSlots)
        {
            return AiState.None;
        }

        var rule = _profile.ActionsAfterSkill[group][slot];

        return AreMet(rule.Conditions) ? rule.NextState : AiState.None;
    }

    /// <summary>
    /// The attack state orders its ways out anew each time: the groups of skills the script weighs come first.
    /// </summary>
    private void OrderAttacks()
    {
        if (!_profile.HasSkillGroups)
        {
            return;
        }

        var ratios = _profile.SkillGroupRatios;
        Span<int> weights = stackalloc int[ratios.Count];
        Span<AiState> order = stackalloc AiState[ratios.Count];
        var count = 0;
        var total = 0;

        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = ratios[i];
            total += weights[i];
        }

        while (total > 0)
        {
            var roll = _random.Next(total);

            for (var i = 0; i < weights.Length; i++)
            {
                if (roll < weights[i])
                {
                    order[count++] = AiState.AttackSkill1 + i;
                    total -= weights[i];
                    weights[i] = 0;

                    break;
                }

                roll -= weights[i];
            }
        }

        // The list is the machine's own and is laid out anew each time.
        if (!_ordered.TryGetValue(AiState.Attack, out var list))
        {
            list = [];
            _ordered[AiState.Attack] = list;
        }

        list.Clear();
        list.AddRange(_profile.GetTransitions(AiState.Attack));

        for (var i = count - 1; i >= 0; i--)
        {
            var index = IndexOf(list, order[i]);

            if (index > 0)
            {
                var transition = list[index];

                list.RemoveAt(index);
                list.Insert(0, transition);
            }
        }
    }

    private static int IndexOf(List<AiTransition> transitions, AiState output)
    {
        for (var index = 0; index < transitions.Count; index++)
        {
            if (transitions[index].Output == output)
            {
                return index;
            }
        }

        return -1;
    }
}
