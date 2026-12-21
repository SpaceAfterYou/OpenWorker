using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;

namespace OpenWorker.Domain.Stores;

/// <summary>
/// What changed for one person since the last save: items to write and remove, the numbers kept on the person,
/// where it stands and the progress documents of its features. Each part is the state at the moment it was taken,
/// so writing the same part twice, or an older part after a newer one of another person, is harmless.
/// </summary>
public sealed class PersonChanges
{
    public required int Person { get; init; }

    /// <summary>
    /// Items the database has not seen yet. They are written the same way as <see cref="Changed"/>: a retry of a save
    /// that did reach the database finds them there and rewrites them.
    /// </summary>
    public IReadOnlyList<ItemPersistent> Added { get; init; } = [];

    public IReadOnlyList<ItemPersistent> Changed { get; init; } = [];
    public IReadOnlyList<long> Removed { get; init; } = [];
    public PersonStateChanges? State { get; init; }
    public PersonPlace? Place { get; init; }
    public PersonEchelon? Echelon { get; init; }
    public IReadOnlyList<PersonDocument> Documents { get; init; } = [];

    public bool IsEmpty => Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0 && State is null && Place is null &&
                           Echelon is null && Documents.Count == 0;
}

/// <summary>
/// The numbers of a person kept in its row: level, experience, the wallet, how far its storages are extended,
/// its quick slots and, when the server knows them, its fatigue and the look it wears.
/// </summary>
public sealed record PersonStateChanges(
    byte Level,
    int Experience,
    long Gold,
    long BattlePoint,
    long Ether,
    long[] Currencies,
    byte[] StorageGrades,
    int[] QuickSlotCards,
    int[] QuickSlotItems,
    PersonFatigue? Fatigue = null,
    PersonLook? Look = null);

/// <summary>
/// The fatigue of a person: the points of the day, the points saved up, and when they were last filled up.
/// </summary>
public readonly record struct PersonFatigue(short Common, short Bonus, DateTime? RefilledAt);

/// <summary>
/// The appearance a person wears in each of the four slots, 0 for a slot left bare.
/// </summary>
public readonly record struct PersonLook(short HairStyle, short HairColor, short EyeColor, short SkinColor);

/// <summary>
/// Where a person stands in a district, kept so that the next entry from the gate starts there.
/// </summary>
public readonly record struct PersonPlace(short Location, float X, float Y, float Z, float Rotation);

/// <summary>
/// How far the account of a person has come in the echelon, kept on the account and not on the person.
/// </summary>
public readonly record struct PersonEchelon(byte Level, int Experience);

/// <summary>
/// The progress document of one feature of a person (<see cref="PersonStatePersistent"/>), already serialized.
/// </summary>
public readonly record struct PersonDocument(PersonStateKind Kind, string Payload);
