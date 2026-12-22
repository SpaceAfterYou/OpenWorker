using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// The maze is opened for a party of <paramref name="members"/>: the monsters that appear are made for that many.
    /// </summary>
    public void StartParty(int members)
    {
        PartyCount = Math.Max(1, members);
    }

    /// <summary>
    /// The monsters of the kind made from now on take their level, status row and life from the server's own monster table, when
    /// the server has that table and a row for them.
    /// </summary>
    public void UseServerStats(int identifier)
    {
        _serverStats.Add(identifier);
    }

    /// <summary>
    /// What the tables make of a monster of the kind before the party's rates.
    /// </summary>
    private MonsterCombatComponent Table(int identifier)
    {
        return _serverStats.Contains(identifier) && Services?.Revision is { } revision && revision.TryGetMonster(identifier, out var row)
            ? tables.GetMonster(identifier, row.Level, row.StatusId, row.StatusType, row.AddHealth)
            : tables.GetMonster(identifier);
    }

    /// <summary>
    /// The monster as strong as it is for the number of members: what its group says when the tables have a row for it, else
    /// what its own table gives and a guessed gauge for its super armor.
    /// </summary>
    private MonsterCombatComponent Strength(int identifier, int members)
    {
        var combat = Table(identifier);

        if (Services?.Revision is { } revision && revision.TryGet(identifier, members, out _))
        {
            return revision.Apply(combat, identifier, members);
        }

        if (combat.Defense == DefenseType.SuperArmor)
        {
            var gauge = combat.Stats.MaxHealth * SuperArmorShare;

            combat = combat with { SuperArmor = gauge, MaxSuperArmor = gauge };
        }

        return combat;
    }

    /// <summary>
    /// The party of the maze has <paramref name="members"/> members now, which it has when a member leaves it. The monsters
    /// that are alive become as strong as that many members make them, each with the same share of its life and of its super
    /// armor as before; a monster of a kind other than the plain one is left as it is. The members are told of the change.
    /// </summary>
    public void ResizeParty(int members)
    {
        PartyCount = Math.Max(1, members);

        if (Services?.Revision is not { } revision)
        {
            return;
        }

        foreach (var creature in Creatures.ToArray())
        {
            if (!ecs.IsAlive(creature) || ecs.Get<ActorComponent>(creature).Type != ActorType.Monster)
            {
                continue;
            }

            var state = ecs.Get<CreatureComponent>(creature);

            if (!revision.IsRevised(state.Identifier))
            {
                continue;
            }

            Restrengthen(creature, state, revision);
        }

        Broadcast(new MazeNoticeResponse { Type = PartyStrengthNotice });
    }

    /// <summary>
    /// The notice the clients show when the monsters change their strength because the party has changed.
    /// </summary>
    private const int PartyStrengthNotice = 80;

    private void Restrengthen(Entity creature, CreatureComponent state, PartyRevision revision)
    {
        var before = ecs.Get<MonsterCombatComponent>(creature);
        var after = revision.Apply(Table(state.Identifier), state.Identifier, PartyCount);

        // The share of life the monster has left stays, and so does the share of its super armor.
        var share = state.Health > 0 && before.Stats.MaxHealth > 0f ? state.Health / before.Stats.MaxHealth : 1f;
        var armorShare = before.SuperArmor > 0f && before.MaxSuperArmor > 0f ? before.SuperArmor / before.MaxSuperArmor : 1f;
        var health = state.Health > 0 ? Math.Max(1, (int)(after.Stats.MaxHealth * share)) : 0;

        after = after with { SuperArmor = (int)(after.MaxSuperArmor * armorShare), LastCountedHit = before.LastCountedHit, AllowedPassiveTypes = before.AllowedPassiveTypes };

        // What the fight did to the monster is not in its table: an armor that is broken stays broken until its time is up,
        // then comes back whole at the new gauge, and a defense its mind forced on it (an escape, the way home) stays until the
        // mind gives the monster its own back, which is the one of the new table.
        if (before.SuperArmorBrokenUntil is not null)
        {
            after = after with { SuperArmor = 0f, SuperArmorBrokenUntil = before.SuperArmorBrokenUntil };
        }

        if (Defenses.ContainsKey(creature))
        {
            Defenses[creature] = after.Defense;
            after = after with { Defense = before.Defense };
        }

        ecs.Set(creature, after);
        ecs.Set(creature, state with { Health = health });

        var changes = CombatStats.Differences(before.Stats, after.Stats)
            .Select(e => new StatKeyValuePair { byIndex = e.Type, statValue = e.Value })
            .Append(new StatKeyValuePair { byIndex = STAT_TYPE.STAT_HP_CUR, statValue = health })
            .ToArray();
        var actor = ecs.Get<ActorComponent>(creature);

        BroadcastAround(creature, new MonsterUpdateStatListResponse { Actor = actor, Stats = changes });

        if (after.MaxSuperArmor > 0f)
        {
            BroadcastAround(creature, new MonsterSuperArmorGageResponse { Actor = actor, Current = after.SuperArmor, Max = after.MaxSuperArmor });
        }
    }

    /// <summary>
    /// How much a monster with super armor can take before it breaks, as a share of its health. The tables of this client
    /// do not say, so this is a guess.
    /// </summary>
    private const float SuperArmorShare = 0.2f;
}
