using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Boosters;
using OpenWorker.Gameplay.Modules.Boosters.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Persons;

/// <summary>
/// The echelon is a rank of the account. It starts when a character reaches <see cref="StartLevel"/>, fills with the experience
/// the characters of the account gain from then on, and every level of it asks for as much as its row of the client table says.
/// A character below the start gets the booster of the level the account is on. The echelon is told to the player, and, when it
/// rises, to those who see the player.
/// </summary>
public sealed class EchelonService : IMiscTick
{
    /// <summary>
    /// The level a character has to reach for the echelon to start.
    /// </summary>
    public const byte StartLevel = 55;

    private readonly World _world;
    private readonly BoosterManager? _boosters;
    private readonly IEchelonAudience _audience;
    private readonly Dictionary<int, int> _need;
    private readonly Dictionary<int, ushort> _boosterOf;

    private static QueryDescription Characters { get; } = new QueryDescription().WithAll<BoosterComponent, RankComponent, LevelComponent>();

    public EchelonService(
        World world,
        ReadOnlyCollection<EchelonRow> levels,
        ReadOnlyCollection<EchelonRuleRow> rules,
        IEchelonAudience? audience = null,
        BoosterManager? boosters = null)
    {
        _world = world;
        _boosters = boosters;
        _audience = audience ?? new NoEchelonAudience();
        _need = levels.GroupBy(e => (int)e.Id).ToDictionary(e => e.Key, e => e.First().Experience);
        _boosterOf = rules.Where(e => e.Booster != 0).GroupBy(e => (int)e.Id).ToDictionary(e => e.Key, e => e.First().Booster);

        // The rows of the server say which level is the last; without them it is the last of the client table.
        MaxLevel = rules.Where(e => e.Last).Select(e => (int)e.Id).DefaultIfEmpty(_need.Count == 0 ? 0 : _need.Keys.Max()).Min();
    }

    /// <summary>
    /// The highest level of the echelon, 0 when there are no levels at all.
    /// </summary>
    public int MaxLevel { get; }

    /// <summary>
    /// How much experience a level asks for to get to the next one, 0 for the last level.
    /// </summary>
    public int Need(int level)
    {
        return level < MaxLevel && _need.TryGetValue(level, out var need) ? need : 0;
    }

    /// <summary>
    /// The booster a character below <see cref="StartLevel"/> has while the account is on the level, 0 for none.
    /// </summary>
    public short BoosterOf(int level)
    {
        return _boosterOf.TryGetValue(level, out var booster) ? (short)booster : (short)0;
    }

    /// <summary>
    /// A character comes in: an account whose character has already reached the start begins the echelon, and the booster
    /// of the character is the one of the level the account is on.
    /// </summary>
    public async ValueTask EnterAsync(Entity player, CancellationToken cancellationToken)
    {
        Begin(player);

        await RefreshBoosterAsync(player, cancellationToken);
    }

    /// <summary>
    /// A character that has reached <see cref="StartLevel"/> starts the echelon of its account, when that has not started. The
    /// character is told nothing: this is for the entry, which carries the rank of the account.
    /// </summary>
    public void Begin(Entity player)
    {
        if (MaxLevel == 0 || !TryGet(player, out var character, out var rank) || character.Level < StartLevel || rank.Level != 0)
        {
            return;
        }

        _world.Set(player, new RankComponent(1, 0));
        _world.MarkDirty(player, PersonSections.Echelon);
    }

    /// <summary>
    /// A character has just reached <see cref="StartLevel"/> and <paramref name="leftover"/> is what is left of its gain in the
    /// new level. The account starts the echelon when it has not, and the leftover fills it. The player and those who see it
    /// are told as for a level of the echelon, which gives the client the rank to draw. An account that is on its last level
    /// or has nothing to add is told nothing, unless it has just started.
    /// </summary>
    public void Start(Entity player, int leftover)
    {
        if (MaxLevel == 0 || !TryGet(player, out var character, out var rank) || character.Level < StartLevel)
        {
            return;
        }

        if (rank.Level == 0)
        {
            rank = new RankComponent(1, 0);
        }

        else if (leftover <= 0 || rank.Level >= MaxLevel)
        {
            return;
        }

        var (level, experience) = Fill(rank, leftover);

        Update(player, level, experience, levelUp: true);
    }

    /// <summary>
    /// Fills the echelon with experience a character has gained. A character that has not reached <see cref="StartLevel"/>
    /// fills nothing, and the last level takes no more. An account whose echelon has not started starts it with the first gain.
    /// </summary>
    public void Add(Entity player, int experience)
    {
        if (experience <= 0 || MaxLevel == 0 || !TryGet(player, out var character, out var rank) || character.Level < StartLevel || rank.Level >= MaxLevel)
        {
            return;
        }

        var (level, total) = Fill(rank.Level == 0 ? new RankComponent(1, 0) : rank, experience);

        Update(player, level, total, levelUp: level != rank.Level);
    }

    /// <summary>
    /// A game master puts the account on a level of the echelon with the experience towards the next one. False when the
    /// table has no such level or the experience does not fit in it: the last level has none, the others fewer than they ask.
    /// </summary>
    public bool Set(Entity player, int level, int experience)
    {
        if (level < 1 || level > MaxLevel || experience < 0 || (level < MaxLevel ? experience >= Need(level) : experience != 0)
            || !TryGet(player, out _, out _))
        {
            return false;
        }

        Update(player, (byte)level, experience, levelUp: true);

        return true;
    }

    /// <summary>
    /// Gives the character the booster of the echelon level of its account, or takes the one it has when it is not due: a
    /// character that has reached <see cref="StartLevel"/> has none.
    /// </summary>
    public async ValueTask RefreshBoosterAsync(Entity player, CancellationToken cancellationToken)
    {
        if (_boosters is null || _boosterOf.Count == 0 || !TryGetBook(player, out var book))
        {
            return;
        }

        var wanted = Wanted(player);

        foreach (var stale in book.Boosters.Select(e => e.Booster).Where(e => e != wanted && IsEchelonBooster(e)).ToArray())
        {
            await _boosters.RemoveAsync(player, stale, cancellationToken);
        }

        if (wanted != 0 && TryGetBook(player, out book) && book.Find(wanted) is null)
        {
            await _boosters.AddAsync(player, wanted, null, cancellationToken);
        }
    }

    /// <summary>
    /// Brings the booster of every character in line with the echelon of its account, which a gain or a level may have moved.
    /// </summary>
    public async ValueTask TickAsync(CancellationToken cancellationToken)
    {
        var players = new List<Entity>();

        _world.Query(Characters, entity => players.Add(entity));

        foreach (var player in players)
        {
            await RefreshBoosterAsync(player, cancellationToken);
        }
    }

    private (byte Level, int Experience) Fill(RankComponent rank, int experience)
    {
        var level = (int)rank.Level;
        var total = (long)rank.Experience + Math.Max(experience, 0);

        while (level < MaxLevel && Need(level) is var need && need > 0 && total >= need)
        {
            total -= need;
            level++;
        }

        if (level >= MaxLevel)
        {
            total = 0;
        }

        return ((byte)level, (int)Math.Min(total, int.MaxValue));
    }

    private void Update(Entity player, byte level, int experience, bool levelUp)
    {
        _world.Set(player, new RankComponent(level, experience));
        _world.MarkDirty(player, PersonSections.Echelon);

        if (_world.TryGet<ServerSessionComponent>(player, out var session))
        {
            session.Send(new PersonUpdateEchelonInfoResponse { Level = level, Experience = experience, LevelUp = levelUp });
        }

        if (levelUp)
        {
            _audience.Changed(player);
        }
    }

    private short Wanted(Entity player)
    {
        return TryGet(player, out var character, out var rank) && character.Level < StartLevel ? BoosterOf(rank.Level) : (short)0;
    }

    private bool IsEchelonBooster(short booster)
    {
        return _boosterOf.ContainsValue((ushort)booster);
    }

    private bool TryGet(Entity player, out LevelComponent character, out RankComponent rank)
    {
        character = default;
        rank = default;

        return _world.IsAlive(player) && _world.TryGet(player, out character) && _world.TryGet(player, out rank);
    }

    private bool TryGetBook(Entity player, out BoosterBook book)
    {
        if (_world.IsAlive(player) && _world.TryGet<BoosterComponent>(player, out var component) && component.Book is { } loaded)
        {
            book = loaded;

            return true;
        }

        book = null!;

        return false;
    }
}
