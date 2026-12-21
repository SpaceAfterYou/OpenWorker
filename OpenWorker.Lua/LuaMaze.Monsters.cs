using Lua;

namespace OpenWorker.Lua;

public partial class LuaMaze
{
    /// <summary>
    /// Monsters do not turn into others here: the script goes on with the old ones.
    /// </summary>
    [LuaMember]
    public void ChangeMonster(string from, string to)
    {
        NotDone("ChangeMonster");
        Logger.IgnoredChangeMonster(from, to);
    }

    /// <summary>
    /// The monsters of the kind that stand in the maze are hurt only by skills of the kinds the script has named for them; each
    /// call names one more. Monsters that appear later are not limited.
    /// </summary>
    [LuaMember]
    public void SetMonsterAllowPassiveType(int monster, int type)
    {
        creatureManager.AllowPassiveType(monster, type);
    }

    [LuaMember]
    public void SetMonsterDefenceType(int monster, int type, float time)
    {
        NotDone("SetMonsterDefenceType");
        Logger.IgnoredSetMonsterDefenceType(monster, type, time);
    }
}
