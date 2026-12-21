using OpenWorker.Hotspot.Modules.Maze.Types;

namespace OpenWorker.Lua;

/// <summary>
/// What an object of a maze is for one person, when the table ties the object to a quest or a class of the person.
/// </summary>
public static class MazeObjectRules
{
    /// <summary>
    /// The object as the person finds it on coming into the maze: one the person may not use is off, and one the person
    /// may not see is not shown. What is already off or hidden for the maze stays so.
    /// </summary>
    public static MazeInteractionValue AtEntry(MazeInteractionValue value, bool mayUse, bool maySee)
    {
        return value with { Enable = value.Enable && mayUse, Show = value.Show && maySee };
    }

    /// <summary>
    /// The object after the person started or stopped holding the quest condition it asks for, or null when nothing changes
    /// for the person. It turns on, and shows, only while it has uses left; turning off leaves it in sight.
    /// </summary>
    public static MazeInteractionValue? OnCondition(MazeInteractionValue value, bool held, int mostUses)
    {
        if (value.Enable == held)
        {
            return null;
        }

        if (!held)
        {
            return value with { Enable = false };
        }

        if (value.CallCount <= 0 && mostUses > 0)
        {
            return null;
        }

        return value with { Enable = true, Show = true };
    }

    /// <summary>
    /// The object after one use: one with a limited number of uses turns off after the last, and then leaves the sight unless
    /// the table keeps it in sight.
    /// </summary>
    public static MazeInteractionValue AfterUse(MazeInteractionValue value, bool staysInSight)
    {
        if (value.CallCount > 0)
        {
            var left = value.CallCount - 1;

            value = value with { CallCount = left, Enable = left > 0 };
        }

        return value with { Show = staysInSight || (value.Enable && value.Show) };
    }
}
