using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Types;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// A monster that has gone from sight.
/// </summary>
[TestClass]
public sealed class MonsterHidingTest
{
    private static readonly ActorValue Monster = new(0x1234, ActorType.Monster);

    /// <summary>
    /// Gone, a monster is out of reach, stands and does not think, except for what its event leaves it.
    /// </summary>
    [TestMethod]
    public void AHiddenMonsterKeepsOnlyWhatItsEventLeavesIt()
    {
        var hiding = new MonsterHiding();

        Assert.IsTrue(hiding.CanBeHit && hiding.CanMove && hiding.CanThink);

        hiding.Begin(new InvisibleEvent(0f, InvisibleEvent.KeepsMind, InvisibleEvent.ForTime, 2000), 10.0);

        Assert.IsFalse(hiding.CanBeHit);
        Assert.IsFalse(hiding.CanMove);
        Assert.IsTrue(hiding.CanThink);

        hiding.Begin(new InvisibleEvent(0f, MonsterHiding.KeepsCollision | MonsterHiding.KeepsMovement, InvisibleEvent.ForTime, 2000), 10.0);

        Assert.IsTrue(hiding.CanBeHit);
        Assert.IsTrue(hiding.CanMove);
        Assert.IsFalse(hiding.CanThink);
    }

    /// <summary>
    /// One who comes in while a monster is gone for a time is told the time that is left; other kinds are told as they were.
    /// </summary>
    [TestMethod]
    public void OneWhoComesInLaterIsToldTheTimeThatIsLeft()
    {
        var hiding = new MonsterHiding();

        hiding.Begin(new InvisibleEvent(0f, 8, InvisibleEvent.ForTime, 2500), 10.0);

        hiding.CountDown(1.0);

        var notice = hiding.Notice(Monster);

        Assert.IsTrue(notice.Invisible);
        Assert.AreEqual((8, InvisibleEvent.ForTime, 1500), (notice.Flags, notice.Type, notice.Value));

        hiding.Begin(new InvisibleEvent(0f, 0, InvisibleEvent.UntilHurt, 300), 10.0);

        Assert.AreEqual(300, hiding.Notice(Monster).Value);
    }

    /// <summary>
    /// A hiding for a time runs out by the animation of the monster, not by the clock: a second of it that begins in a stretch
    /// played at half speed lasts two seconds.
    /// </summary>
    [TestMethod]
    public void AHidingForATimeRunsOutByTheSpeedOfTheAnimation()
    {
        var hide = new InvisibleEvent(0f, 0, InvisibleEvent.ForTime, 1000);

        using var stage = new Stage(new ActionAnimation("B_Skill_01", 3f, [], Hides: [hide], Speeds: [new SpeedEvent(0f, 2f, 0.5f, false)]));

        stage.UseSkill();
        stage.Advance(1.5f);
        Assert.IsTrue(stage.Body.IsOutOfReach, "Half a second of the animation has played.");

        stage.Advance(1f);
        Assert.IsFalse(stage.Body.IsOutOfReach, "The second of the animation has played.");
    }

    /// <summary>
    /// A monster that hides until some of the monsters it brought in have died stays gone until that many have.
    /// </summary>
    [TestMethod]
    public void AHidingThatWaitsForItsSummonsEndsWhenEnoughOfThemHaveDied()
    {
        using var stage = new Stage(new ActionAnimation("B_Skill_01", 3f, [Summon(Imp, 0.5f), Summon(Wisp, 0.5f)], Hides: [new InvisibleEvent(0.5f, 0, InvisibleEvent.UntilSummonsDie, 2)]));

        stage.UseSkill();
        stage.Advance(1f);

        Assert.IsTrue(stage.Body.IsOutOfReach);
        Assert.HasCount(2, stage.Others());

        stage.Advance(5f);
        Assert.IsTrue(stage.Body.IsOutOfReach, "Nothing has died.");

        stage.Kill(Imp);
        stage.Advance(0.2f);
        Assert.IsTrue(stage.Body.IsOutOfReach, "One of the two is dead.");

        stage.Kill(Wisp);
        stage.Advance(0.2f);
        Assert.IsFalse(stage.Body.IsOutOfReach, "Both are dead.");
        Assert.IsNull(stage.Body.HidingNotice());
    }

    /// <summary>
    /// Only the monsters the hider brought in count, and only their deaths after it has gone.
    /// </summary>
    [TestMethod]
    public void OnlyTheDeathsOfItsOwnSummonsWhileItIsGoneCount()
    {
        using var stage = new Stage(new ActionAnimation("B_Skill_01", 3f, [Summon(Imp, 0.2f), Summon(Bat, 1.2f)], Hides: [new InvisibleEvent(1f, 0, InvisibleEvent.UntilSummonsDie, 1)]));

        stage.UseSkill();
        stage.Advance(0.5f);
        stage.Kill(Imp);
        stage.Advance(0.6f);

        Assert.IsTrue(stage.Body.IsOutOfReach, "It has gone, and the summon that died before it went does not count.");

        stage.Bring(Wisp);
        stage.Kill(Wisp);
        stage.Advance(0.5f);

        Assert.HasCount(1, stage.Others(), "The bat is here.");
        Assert.IsTrue(stage.Body.IsOutOfReach, "A monster it did not bring in has died.");

        stage.Kill(Bat);
        stage.Advance(0.2f);

        Assert.IsFalse(stage.Body.IsOutOfReach, "A summon has died while it was gone.");
    }

    /// <summary>
    /// A monster that hides a second time counts from zero again: the death that ended its first hiding is not held to the second.
    /// </summary>
    [TestMethod]
    public void AHidingThatBeginsAgainWaitsForTheDeathOfItsNewSummon()
    {
        using var stage = new Stage(new ActionAnimation("B_Skill_01", 2f, [Summon(Imp, 0.5f)], Hides: [new InvisibleEvent(0.5f, 0, InvisibleEvent.UntilSummonsDie, 1)]));

        stage.UseSkill();
        stage.Advance(1f);
        Assert.IsTrue(stage.Body.IsOutOfReach);

        stage.Kill(Imp);
        stage.Advance(0.2f);
        Assert.IsFalse(stage.Body.IsOutOfReach, "The first summon has died.");

        stage.Advance(2f);
        stage.UseSkill();
        stage.Advance(1f);

        Assert.HasCount(1, stage.Others(), "The new summon is here.");
        Assert.IsTrue(stage.Body.IsOutOfReach, "It has gone again, and the first death is not counted.");

        stage.Advance(2f);
        Assert.IsTrue(stage.Body.IsOutOfReach, "The new summon lives.");

        stage.Kill(Imp);
        stage.Advance(0.2f);
        Assert.IsFalse(stage.Body.IsOutOfReach, "The new summon has died.");
    }

    /// <summary>
    /// The death of a summon is told to the monster that brought it in, not to another that came in with the number of that
    /// monster after it had left the maze.
    /// </summary>
    [TestMethod]
    public void TheDeathOfASummonIsNotToldToWhoTookTheNumberOfItsGoneSummoner()
    {
        using var stage = new Stage(
            new ActionAnimation("B_Skill_01", 2f, [Summon(Imp, 0.2f)]),
            new ActionAnimation("B_Skill_02", 2f, [], Hides: [new InvisibleEvent(0.2f, 0, InvisibleEvent.UntilSummonsDie, 1)]));

        var summoner = stage.Body.Entity;

        stage.UseSkill();
        stage.Advance(0.5f);
        Assert.HasCount(1, stage.Others(), "The summon is here.");

        stage.RemoveBody();

        var other = stage.BringOther();

        Assert.AreEqual(summoner.Id, other.Entity.Id, "The new monster has the number the summoner had.");

        stage.UseSkill(other);
        stage.Advance(0.5f);
        Assert.IsTrue(other.IsOutOfReach);

        stage.Kill(Imp);
        stage.Advance(0.2f);

        Assert.IsTrue(other.IsOutOfReach, "The summon of another monster has died.");
    }

    private const int Imp = 1001;
    private const int Wisp = 1002;
    private const int Bat = 1003;
    private const short SummonAttack = 3;

    private static AttackTrigger Summon(int monster, float start)
    {
        return new AttackTrigger(1, AttackTrigger.BoxRange, SummonAttack, monster, start, 0f, Vector3.Zero, 0f, 0f, 100f, 0f, 0f);
    }

    /// <summary>
    /// A maze with a monster that plays one animation as its skill, three other kinds of monster to bring in or to die, and a
    /// kind that plays an animation of its own.
    /// </summary>
    private sealed class Stage : IDisposable
    {
        private const int Skill = 1300000001;
        private const int OtherSkill = 1300000002;
        private const int Hider = 1000;
        private const int OtherHider = 1004;
        private const string ActionName = "MOB_Hider";
        private const string OtherActionName = "MOB_OtherHider";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
        private readonly FakeTimeProvider _time = new();
        private readonly SimulationClock _clock;
        private readonly World _world = World.Create();
        private readonly LuaMaze _maze;
        private readonly Vector3 _place;

        public Stage(ActionAnimation animation, ActionAnimation? other = null)
        {
            File.WriteAllText(Path.Join(_folder.FullName, "Ai_Still.lua"), "function Initial_Normal(self, monster)\n  local ai = monster:GetAi()\n  ai:SetAiCheckTime(0.1)\nend\n");

            var skills = new ReadOnlyCollection<SkillRow>([
                TestRows.Build<SkillRow>(("Id", Skill), ("AnimationStart", animation.Name)),
                TestRows.Build<SkillRow>(("Id", OtherSkill), ("AnimationStart", other?.Name ?? string.Empty))
            ]);
            var monsters = new ReadOnlyCollection<MonsterRow>([
                TestRows.Build<MonsterRow>(("Id", Hider), ("AiScript", "Ai_Still"), ("ActionFile", ActionName), ("Skill1", Skill)),
                TestRows.Build<MonsterRow>(("Id", OtherHider), ("AiScript", "Ai_Still"), ("ActionFile", OtherActionName), ("Skill1", OtherSkill)),
                TestRows.Build<MonsterRow>(("Id", Imp), ("AiScript", "Ai_Still")),
                TestRows.Build<MonsterRow>(("Id", Wisp), ("AiScript", "Ai_Still")),
                TestRows.Build<MonsterRow>(("Id", Bat), ("AiScript", "Ai_Still"))
            ]);
            var actions = new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance) { Folder = _folder.FullName };

            actions.Add(ActionName, ActionFile.Of(animation));

            if (other is not null)
            {
                actions.Add(OtherActionName, ActionFile.Of(other));
            }

            _clock = TestMazes.Clock(_time);

            var combat = new CombatTables(monsters, TestMazes.None<StatusRow>(), skills, TestMazes.None<CharacterInfoRow>());
            var services = new CreatureServices(new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, _folder.FullName), new MonsterBehaviorTables(monsters, skills), actions, _clock,
                new NavMeshProvider());
            var batch = TestMazes.Map(PartyMazeTest.MapWithMonster(Hider));
            var player = _world.Create(
                new ActorComponent(100, ActorType.User),
                new ServerSessionComponent(new RecordingConnection()),
                new WorldComponent { Location = 0, Position = new Vector3(0f, 0f, -10000f), Rotation = 0f, Jump = 0 },
                new LevelComponent(10, 0),
                new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
                new AbilityComponent
                {
                    Health = new AbilityComponentEntry { Current = 100000, Max = 100000 },
                    SoulGain = default,
                    SoulVapor = default,
                    Stamina = default,
                    SuperArmor = default,
                    Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f }
                });

            _maze = TestMazes.Create(_world, player, batch: batch, creatures: new LuaCreatureManager(_world, batch, combat, services), tables: combat, clock: _clock);
            _maze.SpawnSector(1);

            Body = _maze.Creatures.BodyOf(_maze.Creatures.FindMonsters((_, _) => true).Single())!;
            _place = Body.Position;
        }

        public MonsterBody Body { get; }

        /// <summary>
        /// The monster plays its skill at the player; the hider, unless another is given.
        /// </summary>
        public void UseSkill(MonsterBody? monster = null)
        {
            monster ??= Body;

            Assert.IsTrue(monster.UseSkill(monster.GetSkill(0)!, new AiTarget(100, monster.Position + new Vector3(0f, -300f, 0f), 50f, 0f, 1, 1, false)));
        }

        public void Advance(float seconds)
        {
            for (var step = 0; step < seconds / SimulationClock.Period.TotalSeconds; step++)
            {
                _time.Advance(SimulationClock.Period);
                _clock.Tick();
                _maze.Creatures.Step(SimulationClock.Period);
            }
        }

        /// <summary>
        /// The monsters of the maze other than the hider.
        /// </summary>
        public Entity[] Others()
        {
            return _maze.Creatures.FindMonsters((_, _) => true).Where(e => e != Body.Entity).ToArray();
        }

        /// <summary>
        /// A monster of its own, which the hider did not bring in.
        /// </summary>
        public void Bring(int monster)
        {
            _maze.Creatures.CreateMonstersAt(monster, [Body.Position], 0f, 1);
        }

        /// <summary>
        /// The hider leaves the maze without dying, as when a script takes it away.
        /// </summary>
        public void RemoveBody()
        {
            _maze.Creatures.Remove(Body.Entity);
        }

        /// <summary>
        /// A monster of the kind that plays the other animation comes in where the hider stood.
        /// </summary>
        public MonsterBody BringOther()
        {
            return _maze.Creatures.BodyOf(_maze.Creatures.CreateMonstersAt(OtherHider, [_place], 0f, 1).Single())!;
        }

        /// <summary>
        /// Every monster of the kind dies, as when a script destroys them.
        /// </summary>
        public void Kill(int monster)
        {
            _maze.ExecuteDestroy(2, monster.ToString(CultureInfo.InvariantCulture), string.Empty, false);
            Advance(0.1f);
        }

        public void Dispose()
        {
            World.Destroy(_world);
            _folder.Delete(true);
        }
    }
}
