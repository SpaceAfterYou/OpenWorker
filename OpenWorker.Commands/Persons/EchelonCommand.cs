using System.Globalization;
using Arch.Core;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Attributes;
using OpenWorker.Gameplay.Modules.Persons;

namespace OpenWorker.Commands.Persons;

/// <summary>
/// Puts the account on a level of the echelon, with the experience towards the next one: <c>/echelon 5</c> or <c>/echelon 5 1000</c>.
/// </summary>
[CommandTrigger("echelon")]
[CommandDescription("Set the echelon level of the account and, optionally, its experience")]
internal sealed partial class EchelonCommand : ICommand
{
    [ExternalDependency]
    private EchelonService Echelon { get; }

    async ValueTask<bool> ICommand.TryExecute(Entity player, string[] tokens)
    {
        if (tokens.Length is < 1 or > 2 || !int.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
        {
            return false;
        }

        var experience = 0;

        if (tokens.Length == 2 && !int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out experience))
        {
            return false;
        }

        if (!Echelon.Set(player, level, experience))
        {
            return false;
        }

        await Echelon.RefreshBoosterAsync(player, CancellationToken.None);

        return true;
    }
}
