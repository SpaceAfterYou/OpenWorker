using Arch.Core;
using OpenWorker.Channel.Community;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Attributes;

namespace OpenWorker.Commands;

[CommandTrigger("title-clear")]
[CommandDescription("Take every title the player has away, the ones they wear too")]
internal sealed partial class TitleClearCommand : ICommand
{
    [ExternalDependency]
    private TitleBook Titles { get; }

    async ValueTask<bool> ICommand.TryExecute(Entity player, string[] tokens)
    {
        return await Titles.ClearAsync(player);
    }
}
