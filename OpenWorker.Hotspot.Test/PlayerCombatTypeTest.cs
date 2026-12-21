using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The combat type of a player: the one its hero begins with, and the swap a skill of the table does.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PlayerCombatTypeTest
{
    private static Entity Join(World world, Hero hero) =>
        world.Create(new PersonInfoComponent { Name = hero.ToString(), Hero = hero });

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
    /// A skill of the passive type that swaps takes the player to the other combat type and back; no other passive skill does, and
    /// a player that has none keeps none.
    /// </summary>
    [TestMethod]
    public void ASwappingPassiveSkillTakesThePlayerToTheOtherCombatType()
    {
        var world = World.Create();

        try
        {
            var swapping = TestRows.Build<SkillRow>(("Id", 52141011), ("SkillType", (byte)2), ("PassiveType", (byte)14));
            var other = TestRows.Build<SkillRow>(("Id", 52011011), ("SkillType", (byte)2), ("PassiveType", (byte)1));
            var stella = Join(world, Hero.Stella);
            var haru = Join(world, Hero.Haru);

            PlayerCombatType.OnPassiveSkill(world, stella, other);
            Assert.AreEqual(PlayerCombatType.First, PlayerCombatType.Of(world, stella), "Another passive skill leaves it.");

            PlayerCombatType.OnPassiveSkill(world, stella, swapping);
            Assert.AreEqual(PlayerCombatType.Second, PlayerCombatType.Of(world, stella), "The skill swaps it.");

            PlayerCombatType.OnPassiveSkill(world, stella, swapping);
            Assert.AreEqual(PlayerCombatType.First, PlayerCombatType.Of(world, stella), "And swaps it back.");

            PlayerCombatType.OnPassiveSkill(world, haru, swapping);
            Assert.AreEqual(ActionFilter.Any, PlayerCombatType.Of(world, haru), "A hero with none keeps none.");
        }
        finally
        {
            World.Destroy(world);
        }
    }
}
