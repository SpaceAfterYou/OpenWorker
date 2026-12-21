using OpenWorker.Domain.Attributes;
using OpenWorker.Domain.Enums;

namespace OpenWorker.Gameplay.Modules.Persons.Components;

/// <summary>
/// The appearances a person owns, null until they are loaded.
/// </summary>
[EntityComponent(EntityComponentService.District)]
public struct OwnedAppearanceComponent
{
    public int Person;

    public AppearanceBook? Book;
}
