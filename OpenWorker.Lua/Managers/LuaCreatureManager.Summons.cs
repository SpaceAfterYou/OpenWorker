using Arch.Core;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// Whom each monster that another monster brought in answers to, for as long as both are in the maze.
    /// </summary>
    private Dictionary<Entity, Entity> Summoners { get; } = [];

    private readonly List<Entity> _orphans = [];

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

    /// <summary>
    /// A monster is gone: it answers to nobody, and what it brought in answers to nobody.
    /// </summary>
    private void ForgetSummons(Entity creature)
    {
        if (Summoners.Count == 0)
        {
            return;
        }

        Summoners.Remove(creature);

        foreach (var (summon, summoner) in Summoners)
        {
            if (summoner == creature)
            {
                _orphans.Add(summon);
            }
        }

        foreach (var summon in _orphans)
        {
            Summoners.Remove(summon);
        }

        _orphans.Clear();
    }
}
