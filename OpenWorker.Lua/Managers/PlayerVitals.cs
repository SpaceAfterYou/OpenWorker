using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Persons.Types;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// How much life a player in a maze has left, and whether they can be hurt.
/// </summary>
/// <param name="time">The game time of the maze.</param>
public sealed class PlayerVitals(World ecs, CombatTables tables, Func<TimeSpan> time)
{
    /// <summary>
    /// The size of a player as a blow lands on it: a standing cylinder with no bones, as wide as the character table says for every
    /// class.
    /// </summary>
    public const float BodyRadius = 30f;

    public const float BodyHeight = 170f;

    /// <summary>
    /// How heavy a player is to a blow that throws by weight: every body weighs this much unless its table says otherwise, and
    /// the table of a player says nothing.
    /// </summary>
    public const int WeightRank = 5;

    /// <summary>
    /// Somebody who has just come back cannot be hurt for this long.
    /// </summary>
    public static readonly TimeSpan ReviveProtection = TimeSpan.FromSeconds(5);

    private Dictionary<Entity, TimeSpan> Protected { get; } = [];

    /// <summary>
    /// The players nothing hurts until it is switched off.
    /// </summary>
    private HashSet<Entity> Invincible { get; } = [];

    /// <summary>
    /// The life of a player has changed: the others of a party in the maze are told.
    /// </summary>
    public event Action<Entity>? HealthChanged;

    public CombatStats StatsOf(Entity player)
    {
        return tables.GetPlayer(ecs, player);
    }

    public int Health(Entity player) => ecs.Get<AbilityComponent>(player).Health.Current;

    public int MaxHealth(Entity player) => ecs.Get<AbilityComponent>(player).Health.Max;

    public bool IsAlive(Entity player) => ecs.IsAlive(player) && Health(player) > 0;

    /// <summary>
    /// Sets the life of a player who has entered a maze to what the class and the level give.
    /// </summary>
    public void Initialize(Entity player)
    {
        var maximum = (int)Math.Max(1f, StatsOf(player).MaxHealth);

        SetHealth(player, maximum, maximum);
    }

    /// <summary>
    /// Whether the player cannot be hurt now.
    /// </summary>
    public bool IsProtected(Entity player)
    {
        return Invincible.Contains(player) || Protected.TryGetValue(player, out var until) && time() < until;
    }

    /// <summary>
    /// Nothing hurts the player until it is switched off (a cutscene the player watches).
    /// </summary>
    public void SetInvincible(Entity player, bool on)
    {
        if (on)
        {
            Invincible.Add(player);
        }
        else
        {
            Invincible.Remove(player);
        }
    }

    public void Protect(Entity player)
    {
        Protect(player, ReviveProtection);
    }

    /// <summary>
    /// Nothing hurts the player for the given time (a ride that carries it over the map).
    /// </summary>
    public void Protect(Entity player, TimeSpan length)
    {
        Protected[player] = time() + length;
    }

    public void Forget(Entity player)
    {
        Protected.Remove(player);
        Invincible.Remove(player);
    }

    /// <summary>
    /// Takes life away. Returns what is left.
    /// </summary>
    public int Hurt(Entity player, int amount)
    {
        var ability = ecs.Get<AbilityComponent>(player);
        var left = Math.Max(0, ability.Health.Current - Math.Max(0, amount));

        SetHealth(player, left, ability.Health.Max);

        return left;
    }

    /// <summary>
    /// Gives life back, up to the greatest. Returns what the player has now.
    /// </summary>
    public int Heal(Entity player, int amount)
    {
        var ability = ecs.Get<AbilityComponent>(player);
        var health = (int)Math.Min((long)ability.Health.Max, (long)ability.Health.Current + Math.Max(0, amount));

        SetHealth(player, health, ability.Health.Max);

        return health;
    }

    /// <summary>
    /// The greatest life of a player has changed (a buff): what they have stays, up to the new greatest.
    /// </summary>
    public void Resize(Entity player, int maximum)
    {
        var ability = ecs.Get<AbilityComponent>(player);

        SetHealth(player, Math.Min(ability.Health.Current, maximum), maximum);
    }

    /// <summary>
    /// Fills the life of a player up.
    /// </summary>
    public void Restore(Entity player)
    {
        SetHealth(player, MaxHealth(player), MaxHealth(player));
    }

    public Vector3 PositionOf(Entity player) => ecs.Get<WorldComponent>(player).Position;

    private void SetHealth(Entity player, int current, int maximum)
    {
        var ability = ecs.Get<AbilityComponent>(player);

        ecs.Set(player, ability with { Health = new AbilityComponentEntry { Current = current, Max = maximum } });

        if (ability.Health.Current != current || ability.Health.Max != maximum)
        {
            HealthChanged?.Invoke(player);
        }
    }
}
