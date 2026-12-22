using System.Collections.ObjectModel;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.SoulMetry;

/// <summary>
/// One thing to find in a maze: the interaction object, the maze it stands in and how often it shows up.
/// </summary>
public readonly record struct SoulMetryObject(int ObjectId, int Maze, int SpawnRate);

/// <summary>
/// A reward of a soul metry. The type tells what the item column holds: 1 is an item, 2 is a row of the
/// quest reward table with an item for every class.
/// </summary>
public readonly record struct SoulMetryReward(byte Type, int Item, byte Count);

public sealed record SoulMetryDefinition(
    short Id,
    int CompleteBit,
    IReadOnlyList<SoulMetryObject> Objects,
    IReadOnlyList<SoulMetryReward> Rewards)
{
    /// <summary>
    /// The bits of all objects of the soul metry, set when every one is found.
    /// </summary>
    public const short AllFound = 1023;

    /// <summary>
    /// The bits the person has when the soul metry is added: the ones of the missing objects are set.
    /// </summary>
    public short InitialBits
    {
        get
        {
            var bits = AllFound;

            for (var i = 0; i < Objects.Count; i++)
            {
                bits &= (short)~(1 << i);
            }

            return bits;
        }
    }
}

public sealed class SoulMetryCatalog
{
    private readonly Dictionary<short, SoulMetryDefinition> _byId;
    private readonly Dictionary<int, SoulMetryDefinition> _byBit;

    // The chance of an object, in ten thousandths, when the server's own table does not give one.
    private const int Always = 10000;

    /// <summary>
    /// The soul metries of the client's table with the chances of the server's own; without that table every object shows up.
    /// </summary>
    public SoulMetryCatalog(ReadOnlyCollection<SoulMetryRow> rows, ReadOnlyCollection<SoulMetryChanceRow> chances)
        : this(Join(rows, chances.IndexBy(e => e.Id)))
    {
    }

    private SoulMetryCatalog(SoulMetryDefinition[] definitions)
    {
        _byId = definitions.ToDictionary(e => e.Id);
        _byBit = _byId.Values.GroupBy(e => e.CompleteBit).ToDictionary(e => e.Key, e => e.First());
    }

    public static SoulMetryCatalog From(IEnumerable<SoulMetryDefinition> definitions) => new(definitions.ToArray());

    public IEnumerable<SoulMetryDefinition> All => _byId.Values;

    public bool TryGet(short id, out SoulMetryDefinition definition) => _byId.TryGetValue(id, out definition!);

    public bool TryGetByBit(int bit, out SoulMetryDefinition definition) => _byBit.TryGetValue(bit, out definition!);

    private static SoulMetryDefinition[] Join(ReadOnlyCollection<SoulMetryRow> rows, RowIndex<short, SoulMetryChanceRow> chances)
    {
        return [.. rows.Select(e => Create(e, chances.TryGet(e.Id, out var row) ? row.Chances : null))];
    }

    // The table has five slots of every column, an empty slot has the object 0.
    private static SoulMetryDefinition Create(SoulMetryRow row, ushort[]? chances)
    {
        int[] mazes = [row.Maze1, row.Maze2, row.Maze3, row.Maze4, row.Maze5];
        int[] objects = [row.Object1, row.Object2, row.Object3, row.Object4, row.Object5];

        var found = new List<SoulMetryObject>();

        for (var i = 0; i < objects.Length; i++)
        {
            if (objects[i] != 0)
            {
                found.Add(new SoulMetryObject(objects[i], mazes[i], chances?[i] ?? Always));
            }
        }

        var rewards = new List<SoulMetryReward>();

        if (row.RewardItem1 > 0)
        {
            rewards.Add(new SoulMetryReward(row.RewardType1, row.RewardItem1, row.RewardCount1));
        }

        if (row.RewardItem2 > 0)
        {
            rewards.Add(new SoulMetryReward(row.RewardType2, row.RewardItem2, row.RewardCount2));
        }

        return new SoulMetryDefinition(row.Id, row.CompleteBit, found, rewards);
    }
}
