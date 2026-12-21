using Arch.Core;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Attributes;
using OpenWorker.Lua;

namespace OpenWorker.Commands.Persons;

/// <summary>
/// Kills the player: <c>/die</c>. The player falls as a blow that took the last of its life would bring it down, and may get
/// up. It works in a maze (District 6 is one) and is refused elsewhere: a district keeps no life, and nothing there could get
/// the player up again.
/// </summary>
[CommandTrigger("die")]
[CommandDescription("Kill player")]
internal sealed partial class PersonDieCommand : ICommand
{
    [ExternalDependency]
    private World World { get; }

    ValueTask<bool> ICommand.TryExecute(Entity player, string[] tokens)
    {
        if (tokens.Length != 0 || !World.Has<LuaMaze>(player))
        {
            return ValueTask.FromResult(false);
        }

        World.Get<LuaMaze>(player).Creatures.Fell(player);

        return ValueTask.FromResult(true);
    }
}
