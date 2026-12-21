using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua;

public partial class LuaMaze
{
    private readonly List<HealthMark> _healthMarks = [];

    /// <summary>
    /// The script hears of every monster whose life has fallen below a mark its box names, after the monsters have thought.
    /// </summary>
    private void StepHealthMarks()
    {
        creatureManager.TraceHealth(_healthMarks);

        for (var index = 0; index < _healthMarks.Count && !Closed; index++)
        {
            Run(State.OnMonsterProcessHp(_healthMarks[index].Monster, _healthMarks[index].Percent, this));
        }

        _healthMarks.Clear();
    }
}
