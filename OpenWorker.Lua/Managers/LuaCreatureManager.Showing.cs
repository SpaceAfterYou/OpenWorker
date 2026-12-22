using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Mapping;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Hotspot.Modules.World.Types;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    private void Show(List<Entity> created)
    {
        var npcs = created.Where(e => ecs.Get<ActorComponent>(e).Type == ActorType.Npc).ToArray();
        var monsters = created.Except(npcs).ToArray();

        // Each monster is told to those who see the cell it appears in, or to everyone in a maze with no sight.
        foreach (var (cell, group) in ByCell(monsters))
        {
            Tell(cell, DescribeMonsters(group));

            // The monsters that come with an animation of their own play it where they appear.
            var idles = group
                .Select(e => Bodies.TryGetValue(e, out var body) ? body.StartSpawnAction() : null)
                .OfType<MovementIdleEntry>()
                .ToArray();

            if (idles.Length > 0)
            {
                Tell(cell, new MovementIdlesBtResponse { Entries = idles });
            }
        }

        foreach (var (cell, group) in ByCell(npcs))
        {
            Tell(cell, new WorldOtherInfosNpcResponse { List = group.Select(ToNpcEntry).ToArray() });
        }

        // From now on the clients know the monsters, so the monsters start to think.
        foreach (var monster in monsters)
        {
            if (Bodies.TryGetValue(monster, out var body))
            {
                body.Reveal();
            }
        }
    }

    private WorldOtherInfosMonsterResponse DescribeMonsters(Entity[] monsters)
    {
        return new WorldOtherInfosMonsterResponse { Monsters = monsters.Select(DescribeMonster).ToArray() };
    }

    private STMonsterInfo DescribeMonster(Entity monster)
    {
        return MonsterSnapshotMapper.ToStMonsterInfo(ecs, monster, Bodies.TryGetValue(monster, out var body) ? body.IsBattlePose : true);
    }

    /// <summary>
    /// Tells a player who comes into a maze that runs what lives in it now: the monsters and the townsfolk the others see. The
    /// walk of a monster on its way is told to everyone in the maze again, as the original does when a client comes in.
    /// </summary>
    public void ShowAllTo(Entity player)
    {
        var session = ecs.Get<ServerSessionComponent>(player);
        var seen = Creatures.Where(e => !Unseen.Contains(e) && ecs.IsAlive(e)).ToArray();
        var townsfolk = seen.Where(e => ecs.Get<ActorComponent>(e).Type == ActorType.Npc).ToArray();

        // In an open maze of the world only what is in its sight is shown.
        var npcs = townsfolk.Where(e => IsInSightOf(player, e)).ToArray();
        var monsters = seen.Except(townsfolk).Where(e => IsInSightOf(player, e)).ToArray();

        TellMonsters(player, session, monsters);

        if (npcs.Length > 0)
        {
            session.Send(new WorldOtherInfosNpcResponse { List = npcs.Select(ToNpcEntry).ToArray() });
        }

        ShowHidingsTo(session, monsters);

        // The buffs of the monsters and the players it does not see are of no use to it.
        Buffs?.ShowTo(session, e => e == player || IsInSightOf(player, e));
    }

    /// <summary>
    /// Tells a player the monsters it comes to see, each with what it does now. The walk of a monster on its way is told to those
    /// who see it again, as the original does when a client comes in.
    /// </summary>
    private void TellMonsters(Entity player, ServerSessionComponent session, Entity[] monsters)
    {
        if (monsters.Length == 0)
        {
            return;
        }

        session.Send(DescribeMonsters(monsters));

        var idles = monsters
            .Select(e => Bodies.TryGetValue(e, out var body) ? body.CurrentAction() : null)
            .OfType<MovementIdleEntry>()
            .ToArray();

        if (idles.Length > 0)
        {
            session.Send(new MovementIdlesBtResponse { Entries = idles });
        }

        // A monster on its way is told walking from where it is, or the client sees it stand until its next turn.
        foreach (var monster in monsters)
        {
            if (Bodies.TryGetValue(monster, out var body) && body.CurrentWalk() is { } walk)
            {
                using var frame = Frame.Encode(in walk);

                if (frame is not null)
                {
                    session.Send(frame);
                }

                BroadcastAround(monster, frame, player);
            }
        }
    }

    private WorldNpcListEntry ToNpcEntry(Entity npc)
    {
        var creature = ecs.Get<CreatureComponent>(npc);
        var place = ecs.Get<WorldComponent>(npc);
        var nonPlayable = ecs.Get<NonPlayableCreatureComponent>(npc);

        return new WorldNpcListEntry(
            ecs.Get<ActorComponent>(npc),
            place.Position,
            place.Rotation,
            creature.Health,
            nonPlayable.Waypoint,
            nonPlayable.Sector,
            creature.Level,
            creature.Identifier);
    }
}
