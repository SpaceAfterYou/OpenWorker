using OpenWorker.Hotspot.Modules.Maze.Types;

namespace OpenWorker.Lua;

/// <summary>
/// What an object of a maze is for one person, when the table ties the object to a quest or a class of the person.
/// </summary>
public static class MazeObjectRules
{
    /// <summary>
    /// The player holds none of the item the object asks for.
    /// </summary>
    public const ushort ItemMissing = 54008;

    /// <summary>
    /// The player holds some of the item the object asks for, but fewer than it asks.
    /// </summary>
    public const ushort ItemShort = 54010;

    /// <summary>
    /// The player holds none of the item the use of the object takes.
    /// </summary>
    public const ushort TakeMissing = 54011;

    /// <summary>
    /// The player holds fewer of the item the use of the object takes than it takes.
    /// </summary>
    public const ushort TakeShort = 54012;

    /// <summary>
    /// The item the use of the object gives does not fit into the bags of the player.
    /// </summary>
    public const ushort NoRoom = 54013;

    /// <summary>
    /// The object as the person finds it on coming into the maze: one the person may not use is off, and one the person
    /// may not see is not shown. What is already off or hidden for the maze stays so.
    /// </summary>
    public static MazeInteractionValue AtEntry(MazeInteractionValue value, bool mayUse, bool maySee)
    {
        return value with { Enable = value.Enable && mayUse, Show = value.Show && maySee };
    }

    /// <summary>
    /// The object after the person started or stopped holding the quest condition it asks for, or null when the person is told
    /// nothing. It turns on, and shows, only while it has uses left. A private object is the person's own and turns off with
    /// the condition, staying in sight. A public one is the maze's: one person's condition never turns it off, and a person who
    /// takes the condition is told it is on even when the maze has it on already.
    /// </summary>
    public static MazeInteractionValue? OnCondition(MazeInteractionValue value, bool held, int mostUses, bool isPrivate)
    {
        if (!held)
        {
            return isPrivate && value.Enable ? value with { Enable = false } : null;
        }

        if (isPrivate && value.Enable)
        {
            return null;
        }

        if (value.CallCount <= 0 && mostUses > 0)
        {
            return null;
        }

        return value with { Enable = true, Show = true };
    }

    /// <summary>
    /// Whether the object has a use left: one whose table gives a number of uses is refused once they are spent, also when a
    /// script turned it on again. Any other can be used while it is on.
    /// </summary>
    public static bool HasUseLeft(MazeInteractionValue value, int mostUses)
    {
        return mostUses <= 0 || value.CallCount > 0;
    }

    /// <summary>
    /// The code the use of the object is refused with, or null when the bags of the player allow it: the first of the item the
    /// object asks the player to hold, the item it takes and the item it gives that the bags cannot meet. What the player holds
    /// is counted over all the stacks of the item.
    /// </summary>
    public static ushort? ItemRefusal(ObjectItems items, long checkHeld, long takeHeld, bool giveFits)
    {
        if (items.Check != 0 && checkHeld < items.CheckCount)
        {
            return checkHeld == 0 ? ItemMissing : ItemShort;
        }

        if (items.Take != 0 && takeHeld < items.TakeCount)
        {
            return takeHeld == 0 ? TakeMissing : TakeShort;
        }

        return items.Give != 0 && !giveFits ? NoRoom : null;
    }

    /// <summary>
    /// How long the object cannot be used again after the use that left it as <paramref name="used"/>: the time its table
    /// gives, while it has uses left. An object with a negative number of uses turns off after each use and cools for when a
    /// script turns it on again. One without a number has a single use and is spent by it, as one whose last use is gone. In
    /// the open world every use cools for the time of the table, the last of a counted object too: nothing there turns an
    /// object off for good.
    /// </summary>
    public static TimeSpan CoolingAfter(MazeInteractionValue used, int mostUses, int coolMilliseconds, bool inWorld)
    {
        var cools = inWorld || mostUses < 0 || (mostUses > 0 && used.CallCount > 0);

        return coolMilliseconds <= 0 || !cools ? TimeSpan.Zero : TimeSpan.FromMilliseconds(coolMilliseconds);
    }

    /// <summary>
    /// The object after one use. One with a number of uses turns off after the last. In a maze one without a number has a
    /// single use and one with a negative number turns off after each use (a script turns it on again); an object that turned
    /// off leaves the sight unless the table keeps it in sight. In the open world a use only counts a counted object down and
    /// never turns an object off: the cooling after it keeps it from being used again, and the click is refused after the last
    /// counted use.
    /// </summary>
    public static MazeInteractionValue AfterUse(MazeInteractionValue value, bool staysInSight, int mostUses, bool inWorld)
    {
        if (inWorld)
        {
            return value.CallCount > 0 ? value with { CallCount = value.CallCount - 1 } : value;
        }

        if (mostUses <= 0)
        {
            value = value with { Enable = false };
        }

        else if (value.CallCount > 0)
        {
            var left = value.CallCount - 1;

            value = value with { CallCount = left, Enable = left > 0 };
        }

        return value with { Show = staysInSight || (value.Enable && value.Show) };
    }

    /// <summary>
    /// What the client is told after a use in the open world: an object that cools down is shown off, and in sight as its table
    /// says, until the maze turns it on again; the object itself stays on in the maze and refuses a click while it cools.
    /// One that does not cool is told as it is.
    /// </summary>
    public static MazeInteractionValue ToldAfterUse(MazeInteractionValue used, bool staysInSight, TimeSpan cooling)
    {
        return cooling > TimeSpan.Zero ? used with { Enable = false, Show = staysInSight } : used;
    }
}
