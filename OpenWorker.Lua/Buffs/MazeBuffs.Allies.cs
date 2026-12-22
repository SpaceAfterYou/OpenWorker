using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;

namespace OpenWorker.Lua.Buffs;

/// <summary>
/// Whom an attack for the side of its attacker reaches. Its friends are everyone of a side its own is at peace with: players,
/// monsters and helpers alike. Its party is, for a player, the players of the party and, when there is one, their helpers; a
/// monster has no party but itself.
/// </summary>
public sealed partial class MazeBuffs
{
    /// <summary>
    /// An attack for the side of the attacker gives its buff to those of its side its area reaches, by the body of each; an
    /// attack of the attacker on itself to the attacker alone, wherever it is. It hurts nobody.
    /// </summary>
    public void GiveToAllies(Entity attacker, in AttackTrigger trigger) => GiveToAllies(attacker, trigger, null);

    /// <param name="party">The players of the attacker's party in the maze, null for a player without a party.</param>
    /// <param name="skill">The skill of the attack, which says how many it reaches.</param>
    internal void GiveToAllies(Entity attacker, in AttackTrigger trigger, IReadOnlyList<Entity>? party, int skill = 0)
    {
        if ((trigger.Buff <= 0 && trigger.Aura <= 0) || !_ecs.IsAlive(attacker))
        {
            return;
        }

        var place = _ecs.Get<WorldComponent>(attacker);

        var allies = AlliesIn(attacker, trigger, new AttackArea(trigger, place.Position, place.Rotation), party);

        GiveFromHit(attacker, trigger, _creatures.Nearest(allies, skill, place.Position));
    }

    /// <summary>
    /// An attack for its side of a body that fights for a player, such as a called card: it reaches from where that body
    /// stands, and the player is one of its friends.
    /// </summary>
    internal void GiveToAlliesOfBody(Entity player, in AttackTrigger trigger, Vector3 position, float yaw, IReadOnlyList<Entity>? party, int skill = 0)
    {
        if ((trigger.Buff <= 0 && trigger.Aura <= 0) || !_ecs.IsAlive(player))
        {
            return;
        }

        var friends = trigger with { TargetType = trigger.TargetType is AttackTrigger.SelfAndParty or AttackTrigger.Party ? AttackTrigger.SelfAndParty : AttackTrigger.SelfAndFriends };

        GiveFromHit(player, trigger, _creatures.Nearest(AlliesIn(player, friends, new AttackArea(trigger, position, yaw), party), skill, position));
    }

    /// <summary>
    /// Those of the side of the attacker an attack of it reaches in an area.
    /// </summary>
    internal IReadOnlyList<Entity> AlliesIn(Entity attacker, in AttackTrigger trigger, AttackArea area, IReadOnlyList<Entity>? party = null)
    {
        if (trigger.TargetType == AttackTrigger.Self)
        {
            return [attacker];
        }

        var player = _ecs.Get<ActorComponent>(attacker).Type == ActorType.User;
        var toParty = trigger.TargetType is AttackTrigger.SelfAndParty or AttackTrigger.Party;
        var side = player ? _tables.PlayerFaction : _ecs.Get<MonsterCombatComponent>(attacker).Faction;
        var allies = new List<Entity>();

        if (player || (!toParty && AreFriends(side, _tables.PlayerFaction)))
        {
            foreach (var other in _creatures.PlayersTouching(area))
            {
                // Without a party a player's party is itself.
                if (!toParty || other == attacker || party?.Contains(other) == true)
                {
                    allies.Add(other);
                }
            }
        }

        if (!toParty)
        {
            foreach (var monster in _creatures.MonstersIn(area))
            {
                if (AreFriends(side, _ecs.Get<MonsterCombatComponent>(monster).Faction))
                {
                    allies.Add(monster);
                }
            }
        }
        else if (!player && _ecs.Has<MonsterCombatComponent>(attacker) && _creatures.Strikes(attacker, area, out _))
        {
            allies.Add(attacker);
        }

        if (!toParty || (player && party is not null))
        {
            foreach (var (helper, owner) in _creatures.Helpers.Reached(area))
            {
                if (toParty ? owner == attacker || party!.Contains(owner) : AreFriends(side, _ecs.Get<MonsterCombatComponent>(helper).Faction))
                {
                    allies.Add(helper);
                }
            }
        }

        if (!trigger.IncludesAttacker)
        {
            allies.Remove(attacker);
        }

        return allies;
    }

    /// <summary>
    /// Whether one side is at peace with another: its own, or one the tables pair with it so.
    /// </summary>
    private bool AreFriends(byte side, byte other)
    {
        return side == other || _creatures.Services is { } services && !services.Behaviors.AreEnemies(side, other);
    }
}
