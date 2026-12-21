using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.Extensions.Options;
using OpenWorker.Extensions;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Boosters;
using OpenWorker.Gameplay.Modules.Helpers;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.League;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Progress;
using OpenWorker.Gameplay.Modules.Skill;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.UpdateContent.Res.Rows;
using OpenWorker.Gameplay.Modules.Persistence;

namespace OpenWorker.Gameplay.Modules.Persons;

/// <summary>
/// Gives experience to players and raises their level. A level asks for as much experience as its row of the table says,
/// what is left over after a level counts toward the next one.
/// </summary>
public sealed class ExperienceService
{
    private const int LastRank = 6;

    private const float Percent = 0.01f;

    private readonly float _rate;
    private readonly World _world;
    private readonly InventoryService _inventory;
    private readonly PlayerStatsService? _stats;
    private readonly AchievementManager? _achievements;
    private readonly LeagueGrowth? _league;
    private readonly HelperManager? _helpers;
    private readonly SkillLearning? _skills;
    private readonly BoosterManager? _boosters;
    private readonly EchelonService? _echelon;
    private readonly Dictionary<int, int> _need;
    private readonly Dictionary<int, MonsterExpRow> _monsterExp;
    private readonly Dictionary<int, MonsterRow> _monsters;
    private readonly Dictionary<int, float> _rewards;
    private readonly Dictionary<int, float> _intervals;
    private readonly Dictionary<int, float> _levelGaps;

    public ExperienceService(
        World world,
        InventoryService inventory,
        ReadOnlyCollection<LevelupPointRow> levels,
        ReadOnlyCollection<MonsterExpRow> monsterExp,
        ReadOnlyCollection<PartyExpMobRow> intervals,
        ReadOnlyCollection<MonsterRewardRow> rewards,
        ReadOnlyCollection<MonsterRow> monsters,
        PlayerStatsService? stats = null,
        IOptions<RewardsOptions>? options = null,
        AchievementManager? achievements = null,
        LeagueGrowth? league = null,
        ReadOnlyCollection<PartyExpLevelRow>? levelGaps = null,
        HelperManager? helpers = null,
        SkillLearning? skills = null,
        BoosterManager? boosters = null,
        EchelonService? echelon = null)
    {
        _boosters = boosters;
        _echelon = echelon;
        _rate = options?.Value.ExpRate ?? 1f;
        _world = world;
        _inventory = inventory;
        _stats = stats;
        _achievements = achievements;
        _league = league;
        _helpers = helpers;
        _skills = skills;
        _need = levels.GroupBy(e => (int)e.Id).ToDictionary(e => e.Key, e => e.First().Experience);
        _monsterExp = monsterExp.GroupBy(e => e.Id).ToDictionary(e => (int)e.Key, e => e.First());
        _monsters = monsters.GroupBy(e => e.Id).ToDictionary(e => e.Key, e => e.First());
        _rewards = rewards.GroupBy(e => e.Id).ToDictionary(e => e.Key, e => e.First().ExpRate);
        _intervals = intervals.GroupBy(e => (int)e.Interval).ToDictionary(e => e.Key, e => e.First().Rate);
        _levelGaps = (levelGaps ?? new ReadOnlyCollection<PartyExpLevelRow>([])).GroupBy(e => (int)e.Interval).ToDictionary(e => e.Key, e => e.First().Rate);
    }

    /// <summary>
    /// The highest level the table lets a player reach.
    /// </summary>
    public int MaxLevel => _need.Count == 0 ? 1 : _need.Keys.Max();

    /// <summary>
    /// How much experience a level asks for to get to the next one, 0 for the last level.
    /// </summary>
    public int Need(int level)
    {
        return level < MaxLevel && _need.TryGetValue(level, out var need) ? need : 0;
    }

    /// <summary>
    /// What killing a monster is worth to a player of the same level.
    /// </summary>
    public int ForMonster(int monster)
    {
        if (!_monsters.TryGetValue(monster, out var row) || !_monsterExp.TryGetValue(row.Level, out var table) || row.Rank is < 0 or > LastRank)
        {
            return 0;
        }

        // The client table does not say how much a monster is worth next to others of its rank. Those that hold a sector
        // are worth the whole of it, the rest, such as objects that can be broken, are worth nothing.
        var rate = _rewards.TryGetValue(monster, out var share) ? share : _rewards.Count == 0 && row.Type is 0 or 3 or 11 ? 1f : 0f;

        return (int)(table.ByRank[row.Rank] * rate);
    }

    /// <summary>
    /// Gives the player the experience for a monster of this level, less of it when the player has outgrown the monster.
    /// Returns how much it was.
    /// </summary>
    public int GiveForMonster(Entity player, int monster)
    {
        if (!_monsters.TryGetValue(monster, out var row))
        {
            return 0;
        }

        var experience = (double)ForMonster(monster);

        if (experience <= 0)
        {
            return 0;
        }

        var interval = Math.Clamp(_world.Get<LevelComponent>(player).Level - row.Level, -100, 100);

        if (_intervals.TryGetValue(interval, out var rate))
        {
            experience *= rate;
        }

        return GiveWithBoosters(player, (int)Math.Ceiling(experience * _rate));
    }

    /// <summary>
    /// Gives the experience of a kill with what the gear and the boosters of the player add to it: the part they add is told to
    /// the client as a bonus. Returns what the player got in all.
    /// </summary>
    private int GiveWithBoosters(Entity player, int experience)
    {
        var gear = _stats is not null && _world.Has<PersonInfoComponent>(player) ? _stats.Of(player).Special.Of(SpecialEffect.MoreExperience) * Percent : 0f;
        var bonus = (int)(experience * (gear + (_boosters?.GetRate(player, BoosterEffect.IncExp) ?? 0f)));

        Add(player, experience + bonus, bonus);

        return experience + bonus;
    }

    /// <summary>
    /// Gives the members of a party who are there when a monster dies the experience for it, each the whole of it, not a
    /// share: the experience of the monster, times the rate of the party for how far apart the levels of its members are,
    /// times the rate for how far the highest of them is above the monster. A party of one is a player alone
    /// (<see cref="GiveForMonster"/>). Returns how much each member got, in the order of <paramref name="members"/>.
    /// </summary>
    public int[] GiveForParty(IReadOnlyList<Entity> members, int monster)
    {
        var given = new int[members.Count];

        if (members.Count == 1)
        {
            given[0] = GiveForMonster(members[0], monster);

            return given;
        }

        if (members.Count == 0 || !_monsters.TryGetValue(monster, out var row))
        {
            return given;
        }

        var experience = (double)ForMonster(monster);

        if (experience <= 0)
        {
            return given;
        }

        var highest = 0;
        var lowest = int.MaxValue;

        foreach (var member in members)
        {
            var level = (int)_world.Get<LevelComponent>(member).Level;

            highest = Math.Max(highest, level);
            lowest = Math.Min(lowest, level);
        }

        if (_levelGaps.TryGetValue(highest - lowest, out var gap))
        {
            experience *= gap;
        }

        if (_intervals.TryGetValue(Math.Clamp(highest - row.Level, -100, 100), out var interval))
        {
            experience *= interval;
        }

        var each = (int)Math.Ceiling(experience * _rate);

        for (var index = 0; index < members.Count; index++)
        {
            given[index] = GiveWithBoosters(members[index], each);
        }

        return given;
    }

    /// <summary>
    /// Adds experience, raising the level as many times as it pays for. The player is told how much it gained.
    /// </summary>
    public void Add(Entity player, int experience, int bonus = 0)
    {
        if (experience <= 0 || !_world.IsAlive(player))
        {
            return;
        }

        // What a character at the start of the echelon or above it gains fills the echelon too, also when it can rise no more.
        _echelon?.Add(player, experience);

        var rank = _world.Get<LevelComponent>(player);

        if (rank.Level >= MaxLevel)
        {
            return;
        }

        var level = (int)rank.Level;
        var total = (long)rank.Experience + experience;

        while (level < MaxLevel && Need(level) is var need && need > 0 && total >= need)
        {
            total -= need;
            level++;
        }

        // What is left in the level the gain ends in is what fills the echelon of a character that has just come to its start.
        var leftover = (int)Math.Min(total, int.MaxValue);

        if (level >= MaxLevel)
        {
            total = 0;
        }

        _world.Set(player, new LevelComponent((byte)level, (int)total));
        _world.MarkDirty(player, PersonSections.Level);

        if (_world.Has<ServerSessionComponent>(player))
        {
            _world.Get<ServerSessionComponent>(player).Send(new PersonExpResponse { Value = (int)total, Additional = experience, Bonus = bonus });
        }

        if (level != rank.Level)
        {
            LevelChanged(player, rank.Level, (byte)level, leftover);
        }
    }

    /// <summary>
    /// A game master puts the player on a level, up or down: the experience starts over at nothing and the level is taken as
    /// one gained. False when the table has no such level.
    /// </summary>
    public bool SetLevel(Entity player, int level)
    {
        if (level < 1 || level > MaxLevel || !_world.IsAlive(player) || !_world.TryGet<LevelComponent>(player, out var rank))
        {
            return false;
        }

        _world.Set(player, new LevelComponent((byte)level, 0));
        _world.MarkDirty(player, PersonSections.Level);

        if (level != rank.Level)
        {
            LevelChanged(player, rank.Level, (byte)level, 0);
        }

        if (_world.Has<ServerSessionComponent>(player))
        {
            _world.Get<ServerSessionComponent>(player).Send(new PersonExpResponse { Value = 0 });
        }

        return true;
    }

    /// <summary>
    /// A player has reached another level.
    /// </summary>
    public event Action<Entity>? LevelReached;

    private void LevelChanged(Entity player, byte from, byte level, int leftover)
    {
        if (_world.Has<ServerSessionComponent>(player))
        {
            _world.Get<ServerSessionComponent>(player).Send(new PersonLevelResponse { Actor = _world.Get<ActorComponent>(player), Value = level });
        }

        // The class gets stronger with every level.
        _stats?.Send(player);

        _achievements?.OnLevelReached(player, level);
        _league?.OnLevelReached(player, level);
        _helpers?.OnLevelReached(player, level);

        // Every level passed gives its skill points.
        _skills?.OnLevelReached(player, from, level);

        // The character that has come to the start of the echelon starts it for its account and fills it with what is left.
        if (from < EchelonService.StartLevel && level >= EchelonService.StartLevel)
        {
            _echelon?.Start(player, leftover);
        }

        LevelReached?.Invoke(player);
    }
}
