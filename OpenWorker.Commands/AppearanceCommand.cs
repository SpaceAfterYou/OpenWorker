using System.Globalization;
using Arch.Core;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Attributes;
using OpenWorker.Gameplay.Modules.Persons;

namespace OpenWorker.Commands;

[CommandTrigger("appearance")]
[CommandDescription("Give the player an appearance by its number, for a number of minutes or for good")]
internal sealed partial class AppearanceCommand : ICommand
{
    [ExternalDependency]
    private AppearanceManager Appearances { get; }

    ValueTask<bool> ICommand.TryExecute(Entity player, string[] tokens)
    {
        var minutes = 0;

        var given = int.TryParse(tokens.ElementAtOrDefault(0), NumberStyles.Integer, CultureInfo.InvariantCulture, out var appearance) &&
                    (tokens.Length < 2 || int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) && minutes >= 0) &&
                    Appearances.Grant(player, appearance, minutes) == AppearanceGrant.Granted;

        return ValueTask.FromResult(given);
    }
}
