using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using OpenWorker.Batch.Entities;
using OpenWorker.Batch.Extensions;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    private static ComponentType[] Archetype { get; } = [
        ComponentRegistry.Add<ActorComponent>(),
        ComponentRegistry.Add<CreatureComponent>(),
        ComponentRegistry.Add<NonPlayableCreatureComponent>(),
        ComponentRegistry.Add<WorldComponent>(),
        ComponentRegistry.Add<MonsterCombatComponent>(),
    ];

    private const int NpcHealth = 250;

    public void Create(int box)
    {
        // Maps can point at boxes they no longer have, and a client walks through such a trigger like any other.
        if (batch.EventBox.MonsterSpawns.Find(box) is not { } spawn)
        {
            return;
        }

        SpawnedBoxes.Add(box);

        Logger.SpawnBox(box, spawn.LayerBitmask);

        var created = new List<Entity>();

        foreach (var monster in spawn.MonsterList.Where(x => x.Id is not 0))
        {
            CreateOf(spawn, monster, created);
        }

        switch (spawn.CreationCondition)
        {
            case CreationConditionType.Immediate:
                Show(created);
                break;

            case CreationConditionType.WaitSignal:
                ShowLater(created, TimeSpan.FromSeconds(float.IsFinite(spawn.WaitCreationDelayTime) ? Math.Clamp(spawn.WaitCreationDelayTime, 0f, 86_400f) : 0f));
                break;
        }
    }

    /// <summary>
    /// Makes what one slot of a box holds, by the kind it is.
    /// </summary>
    private void CreateOf(MonsterSpawnBox spawn, Monster monster, List<Entity> created)
    {
        switch (monster.Type)
        {
            case MonsterSpawnType.Npc:
                created.Add(CreateNpc(monster.Id, spawn));
                break;

            case MonsterSpawnType.Monster:
                created.Add(CreateMonster(monster.Id, spawn));
                break;

            case MonsterSpawnType.DestructionObject or MonsterSpawnType.TreasureBox or MonsterSpawnType.Unit:
                var scenery = CreateMonster(monster.Id, spawn);
                Scenery.Add(scenery);
                created.Add(scenery);
                break;

            default:
                // One kind of object the server cannot show must not stop the rest of the map.
                Logger.UnsupportedMonsterType(spawn.Id, monster.Id, monster.Type);
                break;
        }
    }

    /// <summary>
    /// One wave of a box that waits for a signal: each of the slots makes as many creatures as the box allows at once, and the
    /// clients see them at once. The box counts as appeared only when <paramref name="last"/> says this is its last wave, so a
    /// sector that waits for the box is not cleared between two waves.
    /// </summary>
    public IReadOnlyList<Entity> SpawnWave(MonsterSpawnBox spawn, IReadOnlyList<int> slots, bool last)
    {
        var created = new List<Entity>();

        foreach (var slot in slots)
        {
            if (slot is < 0 or >= 10 || slot >= spawn.MonsterList.Count || spawn.MonsterList[slot].Id is 0)
            {
                continue;
            }

            for (var count = 0; count < spawn.MaxEntityCount; count++)
            {
                CreateOf(spawn, spawn.MonsterList[slot], created);
            }
        }

        if (last)
        {
            SpawnedBoxes.Add(spawn.Id);
        }

        if (created.Count > 0)
        {
            Show(created);
        }

        return created;
    }

    private void Create(Entity creature, int identifier, MonsterSpawnBox spawn)
    {
        ecs.Set(creature, new CreatureComponent { Identifier = identifier, Health = NpcHealth });
        ecs.Set(creature, new NonPlayableCreatureComponent { SpawnBox = spawn.Id, Sector = spawn.Sector, Waypoint = spawn.Waypoint });
        ecs.Set(creature, new WorldComponent { Location = 0, Position = OnFloor(spawn.GetPosition()), Rotation = spawn.Rotation, Jump = 0 });
    }

    /// <summary>
    /// A box says where in it a creature appears, not how high: the creature stands on the floor under that place.
    /// </summary>
    private Vector3 OnFloor(Vector3 position)
    {
        return Navigation.TryGetFloor(position, out var height) ? position with { Z = height } : position;
    }

    public Entity CreateMonster(int identifier, MonsterSpawnBox spawn)
    {
        var creature = ecs.Create(Archetype);

        ecs.Set(creature, new ActorComponent { Identifier = Offset++, Type = ActorType.Monster });

        Create(creature, identifier, spawn);

        var combat = Strength(identifier, PartyCount);

        ecs.Set(creature, combat);
        ecs.Set(creature, ecs.Get<CreatureComponent>(creature) with { Level = combat.Stats.Level, Health = (int)combat.Stats.MaxHealth });

        GiveParts(creature, identifier);

        if (combat.HoldsSector)
        {
            GetKillProgress(spawn.Sector).Added();
        }

        Creatures.Add(creature);

        GiveMind(creature, identifier, ecs.Get<WorldComponent>(creature).Position, spawn);
        StartTrace(creature, spawn);

        return creature;
    }

    /// <summary>
    /// Monsters of no box of the map, brought in where they are asked for and shown to the clients at once. Still ones stay
    /// where they are brought in.
    /// </summary>
    public IReadOnlyList<Entity> CreateMonstersAt(int identifier, IEnumerable<Vector3> positions, float rotation, int sector, bool still = false)
    {
        var created = positions.Select(e => CreateMonster(identifier, MonsterSpawnBox.At(identifier, e, rotation, sector))).ToList();

        if (still)
        {
            Still.UnionWith(created);
        }

        Show(created);

        return created;
    }

    public Entity CreateNpc(int identifier, MonsterSpawnBox spawn)
    {
        var creature = ecs.Create(Archetype);

        ecs.Set(creature, new ActorComponent { Identifier = Offset++, Type = ActorType.Npc });

        Create(creature, identifier, spawn);

        Creatures.Add(creature);

        return creature;
    }

    /// <summary>
    /// Spawns the box the first time a sector asks for it: entering a sector again must not repeat it.
    /// </summary>
    public void SpawnOnce(int box)
    {
        if (SpawnedBoxes.Add(box))
        {
            Create(box);
        }
    }

    /// <summary>
    /// Whether the box has appeared, or has been told it never will.
    /// </summary>
    public bool HasAppeared(int box) => SpawnedBoxes.Contains(box);

    /// <summary>
    /// A box that has not appeared yet never will.
    /// </summary>
    public void Terminate(int box)
    {
        SpawnedBoxes.Add(box);
    }

    /// <summary>
    /// The creatures of a box that waits for a signal show themselves after its delay, if the maze still runs.
    /// </summary>
    private void ShowLater(List<Entity> created, TimeSpan delay)
    {
        if (Schedule is not { } schedule)
        {
            Show(created);

            return;
        }

        Unseen.UnionWith(created);

        schedule.Schedule(delay, () =>
        {
            if (!Closed)
            {
                Unseen.ExceptWith(created);

                Show(created.Where(ecs.IsAlive).ToList());
            }
        });
    }
}
