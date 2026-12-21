using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Batch.Enums;

namespace OpenWorker.Lua.Managers;

/// <summary>
/// The health marks of a monster's spawn box that the script wants to hear about. Each mark is told once, the first time
/// the share of life the monster has left is below it.
/// </summary>
internal sealed class HealthTrace
{
    /// <summary>
    /// A box that tells the script when its monster is first hurt has one mark at the whole of the life.
    /// </summary>
    private const int FirstBlowMark = 100;

    private readonly List<int> _marks;
    private int _seen = -1;

    private HealthTrace(List<int> marks)
    {
        _marks = marks;
    }

    /// <summary>
    /// The trace of the monsters of a box, or none when the box asks the script nothing.
    /// </summary>
    public static HealthTrace? Of(MonsterSpawnBox spawn)
    {
        var marks = spawn.ScriptType switch
        {
            ScriptType.Spawn => [FirstBlowMark],
            ScriptType.Health => spawn.CheckScriptHps.Where(mark => mark > 0).Select(mark => (int)mark).ToList(),
            _ => new List<int>()
        };

        return marks.Count == 0 ? null : new HealthTrace(marks);
    }

    /// <summary>
    /// Every mark has been told.
    /// </summary>
    public bool IsDone => _marks.Count == 0;

    /// <summary>
    /// The monster has <paramref name="health"/> of <paramref name="maxHealth"/> left. Marks are checked only when the
    /// health differs from the last look, and a mark the share has fallen below is spent. Returns how many marks that was;
    /// <paramref name="percent"/> is the share the script is told for each of them.
    /// </summary>
    public int Look(int health, int maxHealth, out int percent)
    {
        percent = 0;

        if (_marks.Count == 0 || health == _seen || maxHealth <= 0)
        {
            return 0;
        }

        _seen = health;
        percent = Percent(health, maxHealth);

        var left = percent;

        return _marks.RemoveAll(mark => left < mark);
    }

    /// <summary>
    /// The percent of life left, cut off to a whole number and not rounded.
    /// </summary>
    public static int Percent(int health, int maxHealth)
    {
        var share = (float)health / maxHealth;

        return (int)(float)(share * 100.0);
    }
}
