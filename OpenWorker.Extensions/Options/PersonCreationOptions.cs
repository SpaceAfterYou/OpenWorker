using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace OpenWorker.Extensions;

/// <summary>
/// How a new character starts and how soon it may be deleted, in the <c>PersonCreation</c> section of the gate.
/// </summary>
public sealed class PersonCreationOptions : IValidatableObject
{
    public const string SectionName = "PersonCreation";

    /// <summary>
    /// The level a new character has: 1 like in the game, a higher one to try what needs it.
    /// </summary>
    [NumberRange(1, 100, ErrorMessage = "PersonCreation:StartLevel must be a level from 1 to 100.")]
    public byte StartLevel { get; set; } = 1;

    /// <summary>
    /// How long after its creation a character may not be deleted: one day like in the game, zero to delete a character
    /// at once. Written as a time span: <c>1.00:00:00</c> is one day.
    /// </summary>
    public TimeSpan DeleteWait { get; set; } = TimeSpan.FromDays(1);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (DeleteWait < TimeSpan.Zero || DeleteWait > TimeSpan.FromDays(30))
        {
            yield return new ValidationResult("PersonCreation:DeleteWait must be a time from zero to 30 days, for example 1.00:00:00.", [nameof(DeleteWait)]);
        }
    }
}

[OptionsValidator]
internal sealed partial class PersonCreationOptionsValidator : IValidateOptions<PersonCreationOptions>;
