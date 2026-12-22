using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Lua;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.Res;
using OpenWorker.Res.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What the options of the gear of a player put on it in a maze ends with the clock of the maze, and with the player leaving.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OptionEffectsMazeTest
{
    private const int Weapon = 100;
    private const short OnHit = 1017;

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static ReadOnlyCollection<T> Rows<T>(params T[] rows) => new(rows);

    private sealed class InBattle : IOptionPlace
    {
        public OptionPlace PlaceOf(Entity player) => OptionPlace.Battle;
    }

    [TestMethod]
    public void WhatAnOptionPutOnAPlayerEndsWithTheClockOfTheMazeAndWhenThePlayerLeaves()
    {
        var weapon = TestRows.Build<ItemRow>(("Id", Weapon), ("Classify", 1), ("Level", (short)1), ("StatClass1", (byte)1), ("StatType1", OnHit), ("StatValue1", 4));
        var catalog = new ItemCatalog(
            Rows(weapon),
            Rows(TestRows.Build<ItemClassifyRow>(("Id", 1), ("ItemUseType", ItemUseType.ABILITY), ("SlotType", (byte)1))),
            Rows<InvenSlotExtendRow>(),
            Rows<BankSlotExtendRow>());

        var table = Rows(TestRows.Build<CreateOptionRow>(
            ("Id", OnHit), ("Group", (byte)3), ("Area", (byte)2), ("Target", (byte)1), ("Condition", (byte)OptionCondition.AttackLands), ("Chance", (byte)100),
            ("ApplyTarget", (byte)1), ("Status", (int)OptionStatus.ClassDamageReduction), ("ValueKind", (byte)1), ("Life", 3000)));

        var world = World.Create();

        try
        {
            var inventory = new Inventory(7);

            inventory.Add(StorageGroup.AbilityEquip, 20);
            inventory.Place(StorageGroup.AbilityEquip, 0, new ItemInstance { Serial = 1, Item = Weapon, Count = 1 });

            var player = world.Create(
                new ActorComponent(100, ActorType.User),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new LevelComponent(10, 0),
                new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
                new InventoryComponent(inventory));

            var options = new OptionEffects(world, new GearStats(catalog), table, new InBattle());
            var time = new FakeTimeProvider();
            var clock = TestMazes.Clock(time);
            var none = TestMazes.None<SkillRow>();
            var actions = new SkillActionProvider(none, NullLogger<SkillActionProvider>.Instance);
            var services = new CreatureServices(
                new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, Path.Combine(Path.GetTempPath(), "no-such-folder")),
                new MonsterBehaviorTables(TestMazes.None<MonsterRow>(), none), actions, clock, new NavMeshProvider(), options: options);

            var combat = new CombatTables(TestMazes.None<MonsterRow>(), TestMazes.None<StatusRow>(), none, TestMazes.None<CharacterInfoRow>());
            var batch = TestMazes.Map(TestMazes.EmptyMap);
            var creatures = new LuaCreatureManager(world, batch, combat, services, NullLogger.Instance);
            var maze = new LuaMaze(LuaState.Create(), world, player, creatures, new BuffManager(TestMazes.None<BuffRow>()), TestMazes.Quests(world), batch,
                TestMazes.None<InteractionObjectRow>().IndexBy(e => e.Id), actions, combat, default, null!, clock, NullLogger<LuaMaze>.Instance);

            Assert.IsTrue(maze.MarkLoaded(player));

            void Step(TimeSpan span)
            {
                for (var passed = TimeSpan.Zero; passed < span; passed += SimulationClock.Period)
                {
                    time.Advance(SimulationClock.Period);
                    clock.Tick();
                    maze.Advance(SimulationClock.Period);
                }
            }

            bool Hit() => options.Raise(player, OptionCondition.AttackLands, OptionOpponent.OfMonster(1, 6, 0), new OptionScene(default, default), clock.Time).StatsChanged;

            Assert.IsTrue(Hit());
            Assert.HasCount(1, options.BookOf(player)!.Applied);

            Step(2 * Second);
            Assert.HasCount(1, options.BookOf(player)!.Applied, "Three seconds are not over.");

            Step(2 * Second);
            Assert.IsEmpty(options.BookOf(player)!.Applied, "The clock of the maze ended it.");

            Assert.IsTrue(Hit());
            _ = maze.Leave(player);
            Assert.IsEmpty(options.BookOf(player)!.Applied, "It stays behind with the maze.");
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
