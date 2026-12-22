using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Helpers.Types;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Whom a buff for the side of an attacker reaches: everyone of a side at peace with it, or the party of a player.
/// </summary>
[TestClass]
public sealed class AllyBuffTest
{
    private const ushort Gift = 901;

    /// <summary>
    /// A monster of a side at peace with the players, one of a side that fights them, one of a third side that is at peace
    /// with them as well, and a helper.
    /// </summary>
    private const int FriendId = 1000;

    private const int FoeId = 1001;
    private const int CasterId = 1002;
    private const int HelperId = 1003;

    /// <summary>
    /// A skill whose attacks land on one target.
    /// </summary>
    private const int ForOne = 5;

    private const byte Players = 4;
    private const byte Allied = 10;
    private const byte Hostile = 6;

    private static AttackTrigger Attack(int targetType) =>
        new(0, 0, 0, 0, 0f, 360f, Vector3.Zero, 0, 0, 500, 500, 0, Buff: Gift, TargetType: targetType);

    [TestMethod]
    public void APlayersBuffForItsFriendsReachesEveryoneOfASideAtPeaceWithIt()
    {
        using var maze = new Stage();

        var helper = maze.Summon(maze.Player);

        maze.Maze.Buffs.GiveToAllies(maze.Player, Attack(AttackTrigger.SelfAndFriends));

        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Friend, maze.Caster, helper }, maze.Buffed(helper));
    }

    [TestMethod]
    public void APlayersBuffForItsPartyReachesAHelperOnlyWhenThereIsAParty()
    {
        using var maze = new Stage(party: 1);

        var own = maze.Summon(maze.Player);
        var theirs = maze.Summon(maze.Other);

        // Without a party the party of a player is itself, its helper not included.
        maze.Maze.Buffs.GiveToAllies(maze.Player, Attack(AttackTrigger.SelfAndParty));

        CollectionAssert.AreEquivalent(new[] { maze.Player }, maze.Buffed(own, theirs));

        maze.Maze.Buffs.GiveToAllies(maze.Player, Attack(AttackTrigger.SelfAndParty), [maze.Player, maze.Other]);

        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Other, own, theirs }, maze.Buffed(own, theirs));
    }

    [TestMethod]
    public void AMonstersBuffForItsFriendsReachesBySides()
    {
        using var maze = new Stage();

        var helper = maze.Summon(maze.Player);

        maze.Maze.Buffs.GiveToAllies(maze.Caster, Attack(AttackTrigger.Friends));

        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Friend, helper }, maze.Buffed(helper), "its side is at peace with the players");

        using var hostile = new Stage();

        hostile.Maze.Buffs.GiveToAllies(hostile.Foe, Attack(AttackTrigger.SelfAndFriends));

        CollectionAssert.AreEquivalent(new[] { hostile.Foe }, hostile.Buffed(), "a side the table pairs with no other has itself only");
    }

    /// <summary>
    /// A buff for friends reaches as many as its skill does, the nearest to the attacker, itself first.
    /// </summary>
    [TestMethod]
    public void ABuffForFriendsReachesTheNearestItsSkillDoes()
    {
        using var maze = new Stage();

        maze.Move(maze.Caster, new Vector3(100f, 0f, 0f));
        maze.Maze.Buffs.GiveToAllies(maze.Caster, Attack(AttackTrigger.SelfAndFriends), null, ForOne);

        CollectionAssert.AreEquivalent(new[] { maze.Caster }, maze.Buffed());
    }

    /// <summary>
    /// Those a trap does nothing to take the places of its targets when anybody sets it off, and none when only enemies do.
    /// </summary>
    [TestMethod]
    [DataRow((short)0, true)]
    [DataRow((short)4, false)]
    public void ATrapAnybodySetsOffIsDrawnAmongAllWhoAreInIt(short setBy, bool crowded)
    {
        using var maze = new Stage();

        var trap = new TrapInfo(0f, false, 0, 0f, 0f, 0f, Vector3.Zero, 1, 0f, null, 0f, setBy);
        var area = new AttackArea(Attack(AttackTrigger.Enemies), Vector3.Zero, 0f);
        var missed = Enumerable.Range(0, 200).Count(_ => maze.Maze.Creatures.DrawFromTrap([maze.Foe], ForOne, trap, area, maze.Player).Count == 0);

        Assert.AreEqual(crowded, missed > 0, $"{missed} looks of 200 missed the one it is for.");
    }

    /// <summary>
    /// An attack of a monster for its friends that carries damage takes the life of those it reaches, gives those it left standing
    /// its buff, and the one it kills leaves the maze.
    /// </summary>
    [TestMethod]
    public void AnAttackForFriendsThatCarriesDamageHurtsThem()
    {
        using var maze = new Stage();

        var blow = Attack(AttackTrigger.Friends) with { DamageRate = 1f };

        maze.Live(maze.Friend, 1000);
        maze.Live(maze.Foe, 1000);
        maze.Strike(maze.Caster, blow);

        Assert.IsLessThan(1000, maze.Life(maze.Friend));
        Assert.AreEqual(1000, maze.Life(maze.Foe), "It is for friends.");
        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Friend }, maze.Buffed());

        maze.Live(maze.Friend, 1);
        maze.Strike(maze.Caster, blow);

        Assert.IsFalse(maze.Maze.Creatures.FindMonsters((_, _) => true).Contains(maze.Friend), "It has died.");
    }

    /// <summary>
    /// The body that strikes for a player reaches from where it stands, and the player is one of its friends.
    /// </summary>
    [TestMethod]
    public void ABuffOfACardReachesItsOwnerFromWhereTheCardStands()
    {
        using var maze = new Stage();

        var far = new Vector3(5000f, 0f, 0f);

        maze.Maze.Buffs.GiveToAlliesOfBody(maze.Player, Attack(AttackTrigger.Friends), far, 0f, null);

        Assert.IsEmpty(maze.Buffed(), "nobody stands near the card");

        maze.Maze.Buffs.GiveToAlliesOfBody(maze.Player, Attack(AttackTrigger.Friends), Vector3.Zero, 0f, null);

        CollectionAssert.Contains(maze.Buffed(), maze.Player);
    }

    [TestMethod]
    public async Task ACastForThePartyInAMazeReachesItsMembers()
    {
        using var maze = new Stage(party: 1);

        await maze.Maze.HitAsync(maze.Player, 0, Attack(AttackTrigger.SelfAndParty), []);

        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Other }, maze.Buffed());
    }

    /// <summary>
    /// The open maze of the world holds strangers, so the party is asked for.
    /// </summary>
    [TestMethod]
    public async Task ACastForThePartyInAnOpenMazeReachesThoseOfThePartyInIt()
    {
        using var maze = new Stage(channel: 1);

        maze.Maze.PartyOf = _ => ValueTask.FromResult<IReadOnlyList<Entity>>([maze.Player, maze.Other]);

        await maze.Maze.HitAsync(maze.Player, 0, Attack(AttackTrigger.SelfAndParty), []);

        CollectionAssert.AreEquivalent(new[] { maze.Player, maze.Other }, maze.Buffed());
    }

    /// <summary>
    /// A started maze with a player, a second one, and one monster of each side, all at its origin.
    /// </summary>
    private sealed class Stage : IDisposable
    {
        private readonly DirectoryInfo _scripts = Directory.CreateTempSubdirectory();
        private readonly World _world = World.Create();

        public Stage(int party = 0, byte channel = 0)
        {
            var monsters = new ReadOnlyCollection<MonsterRow>(
            [
                Monster(FriendId, Allied), Monster(FoeId, Hostile), Monster(CasterId, Players), Monster(HelperId, Allied)
            ]);
            var factions = new ReadOnlyCollection<FactionRow>([Peace(Players, Allied), Peace(Allied, Players)]);
            var skills = new ReadOnlyCollection<SkillRow>([TestRows.Build<SkillRow>(("Id", ForOne), ("TargetCount", (byte)1))]);
            var tables = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills,
                new ReadOnlyCollection<CharacterInfoRow>([TestRows.Build<CharacterInfoRow>(("PC_Faction", Players))]));
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, _scripts.FullName), new MonsterBehaviorTables(monsters, skills, factions),
                new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), TestMazes.Clock(), new NavMeshProvider());
            var buffs = new ReadOnlyCollection<BuffRow>(
            [
                TestRows.Build<BuffRow>(("Id", Gift), ("AllowedPlaces", 10), ("Kind", (byte)BuffKind.Buff), ("Group", Gift), ("SuccessRate", 10000), ("Grade", 1),
                    ("DurationMilliseconds", 60_000), ("OverlapCount", 1))
            ]);
            var batch = TestMazes.Map();

            Player = Person(1);
            Other = Person(2);
            Maze = TestMazes.Create(_world, Player, batch: batch, creatures: new LuaCreatureManager(_world, batch, tables, services), buffs: new BuffManager(buffs),
                tables: tables, party: party, channel: channel);

            if (party != 0 || channel != 0)
            {
                Assert.IsTrue(Maze.Join(Other));
                Maze.MarkLoaded(Other);
            }

            Maze.MarkLoaded(Player);
            Maze.TryStart();

            Friend = Call(FriendId);
            Foe = Call(FoeId);
            Caster = Call(CasterId);
        }

        public LuaMaze Maze { get; }

        public Entity Player { get; }

        public Entity Other { get; }

        public Entity Friend { get; }

        public Entity Foe { get; }

        public Entity Caster { get; }

        /// <summary>
        /// An attack of a monster for its side lands, and the maze deals it.
        /// </summary>
        public void Strike(Entity attacker, AttackTrigger trigger)
        {
            var area = new AttackArea(trigger, Vector3.Zero, 0f);

            Maze.Creatures.StrikeAllies(attacker, 0, trigger, area, Maze.Buffs.AlliesIn(attacker, trigger, area));
            Maze.Advance(TimeSpan.Zero);
        }

        public void Live(Entity creature, int health) => _world.Set(creature, _world.Get<CreatureComponent>(creature) with { Health = health });

        public int Life(Entity creature) => _world.Get<CreatureComponent>(creature).Health;

        public void Move(Entity creature, Vector3 place) => _world.Set(creature, _world.Get<WorldComponent>(creature) with { Position = place });

        public Entity Summon(Entity owner)
        {
            var stats = new CombatStats { MaxHealth = 100f };

            return Maze.SummonHelper(owner, stats, new HelperValue { Helper = HelperId, Summoned = true })!.Entity;
        }

        /// <summary>
        /// Who of the players, the monsters and the helpers given carries the gift.
        /// </summary>
        public Entity[] Buffed(params Entity[] helpers)
        {
            return new[] { Player, Other, Friend, Foe, Caster }.Concat(helpers).Where(e => Maze.Buffs.Carried(e).Any(buff => buff.Buff == Gift)).ToArray();
        }

        public void Dispose()
        {
            Maze.Close();
            World.Destroy(_world);
            _scripts.Delete(true);
        }

        private Entity Call(int monster)
        {
            var before = Maze.Creatures.FindMonsters((_, _) => true).ToArray();

            Assert.IsTrue(Maze.CallMonsters(Player, monster, 1, still: true));

            return Maze.Creatures.FindMonsters((_, _) => true).Except(before).Single();
        }

        private Entity Person(int person)
        {
            var life = new AbilityComponentEntry { Current = 100, Max = 100 };

            return _world.Create(
                new ActorComponent(person, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new LevelComponent(20, 0),
                new PersonInfoComponent { Name = "Member" + person, Hero = Hero.Haru },
                new AbilityComponent { Health = life, SoulGain = life, SoulVapor = life, Stamina = life, SuperArmor = life, Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f } });
        }

        private static MonsterRow Monster(int id, byte side) => TestRows.Build<MonsterRow>(("Id", id), ("Faction", side), ("Level", (byte)10));

        private static FactionRow Peace(byte side, byte other) => TestRows.Build<FactionRow>(("LocalFaction", side), ("OtherFaction", other), ("Relation", (byte)2));
    }
}
