using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Channel;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Extensions;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Messages.Abstractions;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Server.Common;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Wire;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The combat type of a player: the one its hero begins with, and the swap a skill of the table does when the client plays it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PlayerCombatTypeTest
{
    private const int Swapping = 52141011;
    private const int Plain = 52011011;
    private const int ForHaruOnly = 12141011;

    private static readonly Vector3 Spot = new(150f, 100f, 0f);

    private static readonly ReadOnlyCollection<SkillRow> Skills = new(
    [
        Active(Swapping, 14),
        Active(Plain, 1),
        Active(ForHaruOnly, 14, (byte)Hero.Haru)
    ]);

    private static SkillRow Active(int id, byte passiveType, byte useClass = 0) =>
        TestRows.Build<SkillRow>(
            ("Id", id), ("Group", id), ("Level", 1), ("UsePosition", 1), ("UseClass", useClass), ("RequiredLevel", 1),
            ("SkillType", (byte)2), ("PassiveType", passiveType), ("CooldownGroup", id));

    /// <summary>
    /// Nobody sees the player of this test.
    /// </summary>
    private sealed class Silence : IPlayerAudience
    {
        public void Chat<T>(Entity player, in T message) where T : IResponseHotspotMessage { }

        public void Nearby<T>(Entity player, in T message) where T : struct, IResponseHotspotMessage, IWireWritable { }

        public void NearbyToOthers<T>(Entity player, in T message) where T : IResponseHotspotMessage { }

        public void Move(Entity player, in MovementMoveBtResponse message) { }

        public void Relocate(Entity player, Vector3 position) { }
    }

    private static Entity Join(World world, Hero hero) =>
        world.Create(
            new AbilityComponent
            {
                Health = new AbilityComponentEntry { Current = 100, Max = 100 },
                SoulGain = new AbilityComponentEntry { Current = 100, Max = 200 },
                SoulVapor = new AbilityComponentEntry { Current = 0, Max = 0 },
                Stamina = new AbilityComponentEntry { Current = 100, Max = 100 },
                SuperArmor = new AbilityComponentEntry { Current = 0, Max = 0 },
                Speed = new SpeedComponentEntry { Attack = 1, Move = 1 }
            },
            new PersonInfoComponent { Name = hero.ToString(), Hero = hero },
            new ActorComponent(1, ActorType.User),
            new LevelComponent(1, 0),
            new GaugeComponent { SoulGauge = 100, Stamina = 100, Ready = true, SoulCounted = true },
            new SkillCooldownComponent(),
            new SkillPointComponent { TotalSkillPoint = 0, FreeSkillPoint = 0 },
            new SkillLearnedComponent { Values = [new SkillInfoValue { Skill = Swapping }, new SkillInfoValue { Skill = Plain }] },
            new SkillDeckComponent
            {
                SlotCount = 3,
                SlotList = [new SkillDeckValue { Position = 0, Skill1 = Swapping }, new SkillDeckValue { Position = 1, Skill1 = Plain }]
            },
            new DirtyComponent(new PersonDirty(1)),
            new ServerSessionComponent(new RecordingConnection()),
            new WorldComponent { Location = 1, Position = Spot, Rotation = 0f, Jump = 0 });

    /// <summary>
    /// Jin, Stella and Iris begin in the first combat type; the other heroes have none.
    /// </summary>
    [TestMethod]
    public void OnlyTheHeroesOfTwoFormsHaveACombatType()
    {
        var world = World.Create();

        try
        {
            foreach (var hero in Enum.GetValues<Hero>())
            {
                var expected = hero is Hero.Jin or Hero.Stella or Hero.Iris ? PlayerCombatType.First : ActionFilter.Any;

                Assert.AreEqual(expected, PlayerCombatType.Of(world, Join(world, hero)), hero.ToString());
            }
        }
        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The client asks for its skills of the swapping passive type as active skills (06/08), so that is where the player takes the
    /// other combat type: after the skill is allowed and started, and back with the next one. A skill of another passive type or
    /// one that is refused leaves it, and a hero with none keeps none.
    /// </summary>
    [TestMethod]
    public async Task ASkillOfTheSwappingPassiveTypeThatTheClientPlaysTakesThePlayerToTheOtherCombatType()
    {
        var world = World.Create();

        try
        {
            var use = new SkillUse(world, Skills, new PlayerGauges(world, new CombatTables(
                TestMazes.None<MonsterRow>(), TestMazes.None<StatusRow>(), Skills, TestMazes.None<CharacterInfoRow>())));
            var pace = new MovementPace(new Dictionary<Hero, float>(), new WorldOptions(), TimeProvider.System);
            var service = MazeRequestGuardTest.Service(world, pace: pace, skillUse: use, clock: TestMazes.Clock(), audience: new Silence());
            var stella = Join(world, Hero.Stella);
            var haru = Join(world, Hero.Haru);

            async Task PlayAsync(Entity player, int skill) =>
                await service.OnHandleAsync(MazeRequestGuardTest.Context(player), PlayerSkillSeenTest.Request(skill, 0, 0, 0));

            await PlayAsync(stella, Plain);
            Assert.AreEqual(PlayerCombatType.First, PlayerCombatType.Of(world, stella), "A skill of another passive type leaves it.");

            await PlayAsync(stella, ForHaruOnly);
            Assert.AreEqual(PlayerCombatType.First, PlayerCombatType.Of(world, stella), "A skill that is refused leaves it.");

            await PlayAsync(stella, Swapping);
            Assert.AreEqual(PlayerCombatType.Second, PlayerCombatType.Of(world, stella), "The skill swaps it.");

            await PlayAsync(stella, Swapping);
            Assert.AreEqual(PlayerCombatType.First, PlayerCombatType.Of(world, stella), "And swaps it back.");

            await PlayAsync(haru, Swapping);
            Assert.AreEqual(ActionFilter.Any, PlayerCombatType.Of(world, haru), "A hero with none keeps none.");
        }
        finally
        {
            World.Destroy(world);
        }
    }
}
