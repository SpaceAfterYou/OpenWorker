using Arch.Core;
using Arch.Core.Extensions;
using OpenWorker.Batch.Entities;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Hotspot.Modules.World.Responses;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// A monster fell below a health mark of its box: its id in the table and the percent of its life left.
/// </summary>
internal readonly record struct HealthMark(int Monster, int Percent);

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// The monsters whose box has the script told how their life goes, each with the marks still to tell.
    /// </summary>
    private Dictionary<Entity, HealthTrace> Traces { get; } = [];

    private List<Entity> SpentTraces { get; } = [];

    private void StartTrace(Entity monster, MonsterSpawnBox spawn)
    {
        if (HealthTrace.Of(spawn) is { } trace)
        {
            Traces[monster] = trace;
        }
    }

    /// <summary>
    /// Looks at the life of every monster whose box asks the script about it, and adds to <paramref name="told"/> one entry for
    /// each mark a monster has fallen below since the last look.
    /// </summary>
    internal void TraceHealth(List<HealthMark> told)
    {
        if (Closed || Traces.Count == 0)
        {
            return;
        }

        foreach (var (monster, trace) in Traces)
        {
            if (!ecs.IsAlive(monster))
            {
                SpentTraces.Add(monster);

                continue;
            }

            var creature = ecs.Get<CreatureComponent>(monster);
            var passed = trace.Look(creature.Health, (int)ecs.Get<MonsterCombatComponent>(monster).Stats.MaxHealth, out var percent);

            for (var mark = 0; mark < passed; mark++)
            {
                told.Add(new HealthMark(creature.Identifier, percent));
            }

            if (trace.IsDone)
            {
                SpentTraces.Add(monster);
            }
        }

        foreach (var monster in SpentTraces)
        {
            Traces.Remove(monster);
        }

        SpentTraces.Clear();
    }
}
