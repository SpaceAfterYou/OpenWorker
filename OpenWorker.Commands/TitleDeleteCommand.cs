using System.Globalization;
using Arch.Core;
using OpenWorker.Channel.Community;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Attributes;

namespace OpenWorker.Commands;

[CommandTrigger("title-delete")]
[CommandDescription("Take a title the player has away by its number; a title they wear stays")]
internal sealed partial class TitleDeleteCommand : ICommand
{
    [ExternalDependency]
    private TitleBook Titles { get; }

    async ValueTask<bool> ICommand.TryExecute(Entity player, string[] tokens)
    {
        return int.TryParse(tokens.ElementAtOrDefault(0), NumberStyles.Integer, CultureInfo.InvariantCulture, out var title) &&
               await Titles.RemoveAsync(player, title);
    }
}
