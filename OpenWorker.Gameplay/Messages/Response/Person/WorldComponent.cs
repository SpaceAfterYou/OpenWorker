using System.Numerics;
using OpenWorker.Domain.Attributes;
using OpenWorker.Domain.Enums;
using OpenWorker.Hotspot.Messages.Response.Person;

namespace OpenWorker.Gameplay.Messages.Response.Person;

[EntityComponent(EntityComponentService.District)]
public readonly record struct WorldComponent
{
    public required short Location { get; init; }
    public MapValue Map { get; init; }
    public required Vector3 Position { get; init; }
    public required float Rotation { get; init; }

    /// <summary>
    /// The start box the player came in by: the one its portal names, or the first of the map when it comes in at its saved place.
    /// </summary>
    public required int Jump { get; init; }
}
