using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Lua.Ai;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Spare bodies of one script kept at most: a maze has a few kinds of monster and spawns them in waves.
    /// </summary>
    private const int MaxSpareBodies = 32;

    /// <summary>
    /// A monster with a script thinks. Objects and the rest just stand.
    /// </summary>
    private void GiveMind(Entity creature, int identifier, Vector3 home, MonsterSpawnBox spawn)
    {
        if (Services is not { } services || services.Behaviors.Get(identifier) is not { } behavior)
        {
            return;
        }

        var profile = services.Scripts.Get(behavior.AiScript);

        // A script that could not be read leaves the monster without a mind.
        if (ReferenceEquals(profile, AiProfile.Empty))
        {
            return;
        }

        var body = SpareBodies.TryGetValue(profile, out var spare) && spare.TryPop(out var used)
            ? used.Revive(creature, behavior, home)
            : new MonsterBody(ecs, this, services.Actions, creature, behavior, profile, home);

        body.SetGroup(new AggroGroup(spawn.AggroGroup, spawn.AggroDistance, spawn.AggroMaxCount));
        body.SetStance(spawn.MoveType == MoveType.Static, spawn.LookRatio);
        body.SetRoute(RouteOf(spawn));
        body.SetSpawnAction(spawn.ChangeSpawnAction is ChangeSpawnActionType.Empty or ChangeSpawnActionType.Zero ? string.Empty : spawn.ChangeSpawnAction.ToString());

        Bodies.Add(creature, body);
        Minds.Add(body);
    }

    /// <summary>
    /// The mind of a monster that is gone waits for the next monster of its script.
    /// </summary>
    private void Retire(MonsterBody body)
    {
        body.Retired();
        Minds.Remove(body);

        if (body is EscortBody)
        {
            return;
        }

        if (!SpareBodies.TryGetValue(body.Machine.Profile, out var spare))
        {
            spare = new Stack<MonsterBody>();
            SpareBodies.Add(body.Machine.Profile, spare);
        }

        if (spare.Count < MaxSpareBodies)
        {
            spare.Push(body);
        }
    }

    /// <summary>
    /// The monster is escorted: from now on it thinks with a body that walks the way the maze gives it and fights the monsters.
    /// Nothing for a monster without a mind.
    /// </summary>
    internal EscortBody? Escort(Entity creature)
    {
        if (!Bodies.TryGetValue(creature, out var body) || Services is not { } services)
        {
            return null;
        }

        if (body is EscortBody escorted)
        {
            return escorted;
        }

        body.StopMoving(true);
        body.Machine.LeavePlace();
        Minds.Remove(body);

        var escort = new EscortBody(ecs, this, services.Actions, creature, body.Behavior, body.Machine.Profile, body.HomePosition);

        escort.SetStance(body.IsStatic, body.SightRatio);
        escort.RaiseSight(body.SightFloor);

        Bodies[creature] = escort;
        Minds.Add(escort);

        escort.Reveal();

        return escort;
    }

    /// <summary>
    /// A buff holds a monster: it stops where it stands and drops the attack it was making.
    /// </summary>
    internal void Hold(Entity monster)
    {
        if (Bodies.TryGetValue(monster, out var body))
        {
            body.Stagger(0f);
        }

        Helpers.Hold(monster);
    }

    /// <summary>
    /// A monster that ends its own life. The progress of its sector is the business of the maze, so it only stops being.
    /// </summary>
    internal void Kill(Entity monster)
    {
        Logger.MonsterWantsToDie(monster.Id);
    }

    internal MonsterBody? BodyOf(Entity monster) => Bodies.GetValueOrDefault(monster);

    /// <summary>
    /// A monster whose row holds the skill plays it at the player now and thinks no more after it; a still one plays it where it
    /// stands. False when its row lacks the skill or it cannot start it now.
    /// </summary>
    internal bool PlaySkillAt(Entity monster, Entity player, int skill)
    {
        if (BodyOf(monster) is not { IsDead: false } body || !body.Behavior.Skills.Contains(skill) || body.FindSkill(skill) is not { } found ||
            !Vitals.IsAlive(player))
        {
            return false;
        }

        Puppets.Add(monster);
        Still.Remove(monster);

        return body.UseSkill(found, Describe(player));
    }
}
