using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// How fast townsfolk walk, in units a second: the pace of a walking hero, as the tables give townsfolk no speed of their own.
    /// </summary>
    public const float NpcWalkSpeed = 300f;

    /// <summary>
    /// The townsman of the maze that the actor names, as a client names it in a request: by the number the maze gave it.
    /// </summary>
    public bool TryFindNpc(int actor, out Entity found)
    {
        foreach (var creature in Creatures)
        {
            if (ecs.IsAlive(creature) && ecs.Get<ActorComponent>(creature) is { Type: ActorType.Npc } place && place.Identifier == actor)
            {
                found = creature;
                return true;
            }
        }

        found = Entity.Null;
        return false;
    }

    /// <summary>
    /// A townsman sets off towards a place: the client sees it walk there. The time the walk takes comes back, in seconds.
    /// </summary>
    public float Walk(Entity npc, Vector3 target)
    {
        var place = ecs.Get<WorldComponent>(npc);
        var distance = Vector2.Distance(new Vector2(place.Position.X, place.Position.Y), new Vector2(target.X, target.Y));
        var yaw = distance > 0f ? AiMath.YawTo(place.Position, target) : place.Rotation;

        ecs.Set(npc, place with { Rotation = yaw });

        Broadcast(new MovementMoveBtResponse
        {
            Actor = ecs.Get<ActorComponent>(npc),
            Map = place.Map,
            Pos = place.Position,
            Yaw = yaw,
            TargetPosX = target.X,
            TargetPosY = target.Y,
            RunBit = 0,
            Pitch = 0f,
            MoveSpeed = NpcWalkSpeed,
            ChangeMotion = 0
        });

        return distance / NpcWalkSpeed;
    }

    /// <summary>
    /// A townsman turns where it stands, and the client sees it.
    /// </summary>
    public void Turn(Entity npc, float yaw)
    {
        ecs.Set(npc, ecs.Get<WorldComponent>(npc) with { Rotation = yaw });

        Broadcast(new MovementUpdateDirResponse { Actor = ecs.Get<ActorComponent>(npc), Yaw = yaw, Pitch = 0f, Direct = false });
    }

    /// <summary>
    /// A townsman plays an animation of its action file where it stands, and the clients see it. Nothing plays, and false comes
    /// back, when the maze knows no action file of the townsman or the file has no such animation.
    /// </summary>
    public bool PlayAnimation(Entity npc, string animation)
    {
        if (Services is not { Npcs: { } npcs } services)
        {
            return false;
        }

        var file = npcs.ActionFileOf(ecs.Get<CreatureComponent>(npc).Identifier);

        if (file.Length == 0 || services.Actions.GetTownsmanAnimationNumber(file, animation) is not { } number)
        {
            return false;
        }

        var place = ecs.Get<WorldComponent>(npc);

        Broadcast(new MovementIdleBtResponse
        {
            Actor = ecs.Get<ActorComponent>(npc),
            Position = place.Position,
            Yaw = place.Rotation,
            Animation = number,
            DefaultStep = 0,
            Delay = 0f
        });

        return true;
    }

    /// <summary>
    /// A townsman has arrived: it stands at the place, and the client sees it stop there.
    /// </summary>
    public void Arrive(Entity npc, Vector3 target)
    {
        var place = ecs.Get<WorldComponent>(npc) with { Position = target };

        ecs.Set(npc, place);

        Broadcast(new MovementStopBtResponse
        {
            Actor = ecs.Get<ActorComponent>(npc),
            MapId = place.Map,
            PosX = target.X,
            PosY = target.Y,
            PosZ = target.Z,
            Yaw = place.Rotation,
            Pitch = 0f
        });
    }
}
