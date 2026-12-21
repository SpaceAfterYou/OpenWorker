using Arch.Core;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Whom each monster that another monster brought in answers to. The link of a summoner that has left is never taken for a
    /// monster that has the same number now: an entity is told apart by its version.
    /// </summary>
    private Dictionary<Entity, Entity> Summoners { get; } = [];

    /// <summary>
    /// A monster has brought in others: they answer to it from now on.
    /// </summary>
    internal void Summoned(Entity summoner, IReadOnlyList<Entity> summons)
    {
        foreach (var summon in summons)
        {
            Summoners[summon] = summoner;
        }
    }

    /// <summary>
    /// A monster has died: the one that brought it in, if it is still here, hears of it.
    /// </summary>
    internal void SummonDied(Entity summon)
    {
        if (Summoners.Remove(summon, out var summoner) && BodyOf(summoner) is { } body)
        {
            body.SummonDied();
        }
    }
}
