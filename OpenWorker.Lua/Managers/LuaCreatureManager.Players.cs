using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Items.Types;
using OpenWorker.Hotspot.Modules.Persons.Enums;
using OpenWorker.Hotspot.Modules.Persons.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// A player who is in the maze: the monsters see them, fight them, and the clients of all of them are told what happens.
    /// </summary>
    public void Attach(Entity player)
    {
        if (!Players.Contains(player))
        {
            Players.Add(player);
        }
    }

    /// <summary>
    /// A player who has left the maze: the monsters forget them and their client hears no more of the maze.
    /// </summary>
    public void Detach(Entity player)
    {
        Players.Remove(player);
        Sight?.RemovePlayer(player);
        Grabbed.Remove(player);
        Vitals.Forget(player);
    }

    /// <summary>
    /// The players in the maze, in the order they came.
    /// </summary>
    public IReadOnlyList<Entity> Members => Players;

    /// <summary>
    /// A fallen player gets up where they fell, with all their life and a few seconds in which nothing can hurt them. Whether
    /// they may is for the caller to decide (<c>MazeRevival</c>); a player who has not fallen is left as they are.
    /// </summary>
    public void Revive(Entity player, ReviveType type, int owner = 0)
    {
        if (!ecs.IsAlive(player) || !ecs.Has<ServerSessionComponent>(player) || Vitals.IsAlive(player))
        {
            return;
        }

        Vitals.Restore(player);
        Vitals.Protect(player);

        // Coming back fills the gauges as it fills the life.
        Services?.Gauges?.Fill(player);

        var actor = ecs.Get<ActorComponent>(player);
        var place = ecs.Get<WorldComponent>(player);

        Broadcast(new PersonUpdateStatListResponse
        {
            Type = 1,
            Actor = actor,
            Stats = [new ST_STAT { fValue = Vitals.MaxHealth(player), wStatID = (short)STAT_TYPE.STAT_HP_CUR }]
        });

        Broadcast(new PersonReviveResponse
        {
            Actor = actor,
            Owner = owner,
            Type = (byte)type,
            Position = place.Position,
            Rotation = place.Rotation
        });
    }

    /// <summary>
    /// Brings a player who stands down at once, as a blow that took the last of their life would (the test command of the
    /// chat). Somebody who has fallen already is left as they are.
    /// </summary>
    public void Fell(Entity player)
    {
        if (!ecs.IsAlive(player) || !Vitals.IsAlive(player))
        {
            return;
        }

        Vitals.Hurt(player, int.MaxValue);
        Announce(player);
    }

    /// <summary>
    /// A player has fallen: the maze is told, their buffs go and their gear wears.
    /// </summary>
    private void Announce(Entity victim)
    {
        Broadcast(new PersonDieResponse
        {
            Victim = ecs.Get<ActorComponent>(victim),
            Attacker = default,
            PvpKillCount = 0
        });

        Buffs?.OnDeath(victim);
        Services?.Wear?.Died(victim);
        AnswerDeath(victim);
    }

    /// <summary>
    /// Whether the player lies on the ground after a throw the server dealt it.
    /// </summary>
    internal bool IsLying(Entity player)
    {
        return ecs.TryGet<PlayerPostureComponent>(player, out var posture) && PlayerStance.IsLying(posture, Time);
    }

    /// <summary>
    /// Whether a throw the server dealt the player still holds it in the air.
    /// </summary>
    internal bool IsInTheAir(Entity player)
    {
        return ecs.TryGet<PlayerPostureComponent>(player, out var posture) && PlayerStance.IsInTheAir(posture, Time);
    }

    /// <summary>
    /// Whether the player of an actor lies on the ground.
    /// </summary>
    internal bool IsLying(int actor)
    {
        return FindPlayerEntity(actor) is { } player && IsLying(player);
    }

    /// <summary>
    /// A blow throws the player to a height: it is in the air, then on the ground.
    /// </summary>
    private void Throw(Entity player, ReactionKind kind, float height)
    {
        var posture = PlayerStance.Thrown(Time, kind, height, ecs.TryGet<PlayerPostureComponent>(player, out var current) ? current : default);

        if (ecs.Has<PlayerPostureComponent>(player))
        {
            ecs.Set(player, posture);
        }
        else
        {
            ecs.Add(player, posture);
        }
    }

    /// <summary>
    /// How a player takes a hit now: by the animation of its skill, and a buff that makes it stronger.
    /// </summary>
    internal DefenseType DefenseOfPlayer(Entity player)
    {
        return WithOptions(player, OwnDefenseOfPlayer(player));
    }

    private DefenseType OwnDefenseOfPlayer(Entity player)
    {
        var frames = PlayerFrames?.Invoke(player) ?? DefenseType.Normal;

        return Buffs?.DefenseOf(player, frames) ?? frames;
    }

    /// <summary>
    /// Nothing hurts the player now: it has just come back, or a buff makes it invincible.
    /// </summary>
    internal bool IsShielded(Entity player)
    {
        return Vitals.IsProtected(player) || DefenseOfPlayer(player) == DefenseType.Invincible;
    }

    /// <summary>
    /// A monster may grab a player that lives and is not held by another.
    /// </summary>
    internal bool CanBeGrabbed(Entity player) => Vitals.IsAlive(player) && !Grabbed.Contains(player);

    internal void Grab(Entity player) => Grabbed.Add(player);

    internal void LetGo(Entity player) => Grabbed.Remove(player);

    /// <summary>
    /// The server puts a player at a place: it flew there held by a monster.
    /// </summary>
    internal void Place(Entity player, Vector3 position)
    {
        OpenWorker.Gameplay.Modules.Movement.ServerPlace.Put(ecs, player, position);
    }
}
