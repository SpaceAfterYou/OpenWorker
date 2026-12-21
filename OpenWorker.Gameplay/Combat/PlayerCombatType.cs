using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Combat;

/// <summary>
/// The combat type a player has taken since it began, one of <see cref="PlayerCombatType.First"/> and <see cref="PlayerCombatType.Second"/>.
/// A player that has not taken one has the combat type its hero begins with.
/// </summary>
public readonly record struct PlayerCombatTypeComponent(int Type);

/// <summary>
/// The combat type of a player, which picks the events of the animations of its skills that are for it (a hero of two forms
/// attacks differently in each). Jin, Stella and Iris begin in the first and a skill of the table swaps it for the other, as
/// the client does when it plays the skill; the other heroes have no combat type, and every event is for them.
/// The clients are not told: they swap by themselves and have no reader for the broadcast of the original server.
/// </summary>
public static class PlayerCombatType
{
    public const int First = 0;

    public const int Second = 1;

    /// <summary>
    /// The passive type of the skills of the table that swap the combat type of the player who plays them.
    /// </summary>
    private const byte SwappingPassiveType = 14;

    /// <summary>
    /// The combat type the hero begins with; <see cref="ActionFilter.Any"/> for a hero that has none.
    /// </summary>
    public static int StartOf(Hero hero) => hero is Hero.Jin or Hero.Stella or Hero.Iris ? First : ActionFilter.Any;

    /// <summary>
    /// The combat type of the player now, <see cref="ActionFilter.Any"/> when it has none.
    /// </summary>
    public static int Of(World world, Entity player)
    {
        if (world.TryGet<PlayerCombatTypeComponent>(player, out var kept))
        {
            return kept.Type;
        }

        return world.TryGet<PersonInfoComponent>(player, out var person) ? StartOf(person.Hero) : ActionFilter.Any;
    }

    /// <summary>
    /// The player plays a skill that was allowed, active or passive: one of the passive type that swaps the combat type does it,
    /// as the client does when it plays the skill.
    /// </summary>
    public static void OnSkillPlayed(World world, Entity player, in SkillRow skill)
    {
        if (skill.PassiveType == SwappingPassiveType)
        {
            Swap(world, player);
        }
    }

    /// <summary>
    /// The player takes the other combat type. A player that has none keeps none.
    /// </summary>
    public static void Swap(World world, Entity player)
    {
        var current = Of(world, player);

        if (current == ActionFilter.Any)
        {
            return;
        }

        var swapped = new PlayerCombatTypeComponent(current == First ? Second : First);

        if (world.Has<PlayerCombatTypeComponent>(player))
        {
            world.Set(player, swapped);
        }
        else
        {
            world.Add(player, swapped);
        }
    }
}
