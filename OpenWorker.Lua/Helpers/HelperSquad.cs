using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Mapping;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.Helpers.Responses;
using OpenWorker.Hotspot.Modules.Helpers.Types;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua.Helpers;

/// <summary>
/// The helpers the players of a maze have called. A helper is a monster of its own table row that follows the person who
/// called it: the monsters may fight it, it fights the monsters, and everything it does is shown to every player of the
/// maze. It never dies of a blow; it goes when its owner sends it away, falls, or leaves the maze.
/// </summary>
public sealed class HelperSquad
{
    private static ComponentType[] Archetype { get; } = [
        ComponentRegistry.Add<ActorComponent>(),
        ComponentRegistry.Add<CreatureComponent>(),
        ComponentRegistry.Add<NonPlayableCreatureComponent>(),
        ComponentRegistry.Add<WorldComponent>(),
        ComponentRegistry.Add<MonsterCombatComponent>(),
    ];

    /// <summary>
    /// How far from its owner, along the way the owner looks, a helper appears.
    /// </summary>
    private const float SpawnDistance = 100f;

    /// <summary>
    /// How far above or below the place the ground may be for the helper to appear there.
    /// </summary>
    private const float GroundReach = 200f;

    private const float AggroPerDamage = 0.0004f;

    private readonly World _ecs;
    private readonly LuaCreatureManager _manager;
    private readonly CombatTables _tables;
    private readonly List<SummonedHelper> _helpers = [];
    private readonly Dictionary<Entity, double> _lastSummon = [];
    private readonly List<HelperStrike> _strikes = [];

    // Kept between the steps so that a step makes no lists of its own.
    private readonly List<SummonedHelper> _thinking = [];
    private readonly List<HelperStrike> _dealing = [];

    internal HelperSquad(World ecs, LuaCreatureManager manager, CombatTables tables)
    {
        _ecs = ecs;
        _manager = manager;
        _tables = tables;

        Defended = new DefendedTargets(ecs, manager, tables);

        // A person who falls takes its helpers with it.
        manager.Vitals.HealthChanged += OnHealthChanged;
    }

    /// <summary>
    /// How many helpers stand in the maze, of all its players.
    /// </summary>
    public int Count => _helpers.Count;

    public IReadOnlyList<SummonedHelper> All => _helpers;

    /// <summary>
    /// The monsters a mode of the maze asks the players to defend, which the monsters go for as they go for a helper.
    /// </summary>
    public DefendedTargets Defended { get; }

    /// <summary>
    /// Whether the monsters have anything to fight besides the players: a helper, or a monster to defend.
    /// </summary>
    public bool HasTargets => _helpers.Count > 0 || Defended.Any;

    /// <summary>
    /// Where the blows of the helpers go: the maze deals them as it deals those of a player.
    /// </summary>
    internal Action<HelperStrike>? Strikes { get; set; }

    /// <summary>
    /// A helper has used a skill that is not meant for an enemy on its owner: the helper and the skill.
    /// </summary>
    public event Action<SummonedHelper, int>? OwnerSkillUsed;

    /// <summary>
    /// A helper has been sent away, whatever the reason.
    /// </summary>
    public event Action<SummonedHelper>? Released;

    public IEnumerable<SummonedHelper> Of(Entity owner) => _helpers.Where(e => e.Owner == owner);

    public SummonedHelper? Find(Entity owner, int helper) => _helpers.Find(e => e.Owner == owner && e.Helper == helper);

    /// <summary>
    /// The mind of a helper by its entity, or null for one that is not a helper.
    /// </summary>
    internal MonsterBody? BodyOf(Entity entity)
    {
        foreach (var helper in _helpers)
        {
            if (helper.Entity == entity)
            {
                return helper.Body;
            }
        }

        return null;
    }

    /// <summary>
    /// How long ago the person last called a helper into this maze.
    /// </summary>
    public TimeSpan SinceLastSummon(Entity owner)
    {
        return _lastSummon.TryGetValue(owner, out var at) ? TimeSpan.FromSeconds(Math.Max(0d, _manager.Now - at)) : TimeSpan.MaxValue;
    }

    // ---- Calling and sending away -------------------------------------------------------------

    /// <summary>
    /// The helper appears ahead of its owner (on the owner's own place when there is no ground there), with the stats it
    /// has at the owner's level, its owner as its parent, and is shown to every player of the maze; then everybody hears
    /// whose helper it is. Nothing when the tables do not know the helper.
    /// </summary>
    internal SummonedHelper? Summon(Entity owner, CombatStats stats, HelperValue record)
    {
        if (!_ecs.IsAlive(owner) || !_ecs.Has<WorldComponent>(owner) || _manager.Services is not { } services
            || services.Behaviors.Get(record.Helper) is not { } behavior)
        {
            return null;
        }

        var place = _ecs.Get<WorldComponent>(owner);
        var ownerActor = _ecs.Get<ActorComponent>(owner);
        var actor = new ActorComponent(_manager.NextActor(), ActorType.Monster);
        var entity = _ecs.Create(Archetype);

        _ecs.Set(entity, actor);
        _ecs.Set(entity, new CreatureComponent { Identifier = record.Helper, Level = stats.Level, Health = (int)Math.Max(1f, stats.MaxHealth) });
        _ecs.Set(entity, new NonPlayableCreatureComponent());
        _ecs.Set(entity, place with { Position = SpawnPlace(place), Jump = 0 });
        _ecs.Set(entity, _tables.GetMonster(record.Helper) with
        {
            Stats = stats,
            SuperArmor = 0f,
            MaxSuperArmor = 0f,
            HoldsSector = false
        });

        var helper = new SummonedHelper(entity, actor, owner, ownerActor, record, behavior.Faction);

        helper.Body = new HelperBody(_ecs, _manager, services.Actions, helper, behavior, services.Scripts.Get(behavior.AiScript), this);

        _helpers.Add(helper);
        _lastSummon[owner] = _manager.Now;

        _manager.Broadcast(new WorldInInfoMonsterResponse { Monsters = [Describe(helper)] });

        helper.Body.Reveal();

        _manager.Broadcast(Announcement(helper, true));

        return helper;
    }

    private Vector3 SpawnPlace(in WorldComponent owner)
    {
        var ahead = AiMath.Direction(owner.Rotation) * SpawnDistance;
        var place = owner.Position + new Vector3(ahead, 0f);

        return _manager.Navigation.TryGetFloor(place, out var height) && MathF.Abs(height - place.Z) <= GroundReach
            ? place with { Z = height }
            : owner.Position;
    }

    private STMonsterInfo Describe(SummonedHelper helper)
    {
        return MonsterSnapshotMapper.ToStMonsterInfo(_ecs, helper.Entity, helper.Body?.IsBattlePose ?? false) with { uxParentActorID = helper.OwnerActor };
    }

    private static HelperSummonResponse Announcement(SummonedHelper helper, bool summoned)
    {
        return new HelperSummonResponse
        {
            Person = helper.OwnerActor,
            Actor = helper.Actor,
            Summon = summoned ? (byte)1 : (byte)0,
            Helper = helper.Record with { Summoned = summoned }
        };
    }

    /// <summary>
    /// What the helper wears has changed: it fights from now on with these stats, and those who come later hear of it as it
    /// is now. Its life stays what it was, within its maximum. Nobody is told: items and orbs change only the attacks and the
    /// defense, which the players do not see of a monster.
    /// </summary>
    internal void Refit(SummonedHelper helper, CombatStats stats, HelperValue record)
    {
        if (!_helpers.Contains(helper) || !_ecs.IsAlive(helper.Entity))
        {
            return;
        }

        var creature = _ecs.Get<CreatureComponent>(helper.Entity);

        _ecs.Set(helper.Entity, _ecs.Get<MonsterCombatComponent>(helper.Entity) with { Stats = stats });
        _ecs.Set(helper.Entity, creature with { Health = Math.Min(creature.Health, (int)Math.Max(1f, stats.MaxHealth)) });

        helper.Record = record with { Summoned = true };
    }

    /// <summary>
    /// The helper goes: it falls with nothing to give (no drop, no experience), then everybody hears it was sent away.
    /// </summary>
    public void Release(SummonedHelper helper)
    {
        if (!_helpers.Remove(helper))
        {
            return;
        }

        _manager.Broadcast(new MonsterDieResponse { Actor = helper.Actor });
        _manager.Broadcast(Announcement(helper, false));

        _manager.Buffs?.Forget(helper.Entity);

        if (_ecs.IsAlive(helper.Entity))
        {
            _ecs.Destroy(helper.Entity);
        }

        Released?.Invoke(helper);
    }

    /// <summary>
    /// Every helper of the person goes.
    /// </summary>
    public void ReleaseAll(Entity owner)
    {
        foreach (var helper in Of(owner).ToArray())
        {
            Release(helper);
        }
    }

    /// <summary>
    /// The person leaves the maze: its helpers go, and its client forgets the helpers of the others.
    /// </summary>
    internal void OnLeaving(Entity owner)
    {
        ReleaseAll(owner);

        _lastSummon.Remove(owner);

        if (_helpers.Count == 0 || !_ecs.IsAlive(owner) || !_ecs.Has<ServerSessionComponent>(owner))
        {
            return;
        }

        var session = _ecs.Get<ServerSessionComponent>(owner);

        foreach (var helper in _helpers)
        {
            session.Send(Announcement(helper, false));
        }
    }

    /// <summary>
    /// The person calls its helpers back: each of them stands where the person stands at once.
    /// </summary>
    public void Recall(Entity owner)
    {
        foreach (var helper in Of(owner).ToArray())
        {
            helper.Body?.Machine.Recall();
        }
    }

    /// <summary>
    /// A player who comes into the maze sees the helpers that are in it and hears whose they are.
    /// </summary>
    public void ShowTo(ServerSessionComponent session)
    {
        if (_helpers.Count == 0)
        {
            return;
        }

        session.Send(new WorldOtherInfosMonsterResponse { Monsters = _helpers.Select(Describe).ToArray() });

        foreach (var helper in _helpers)
        {
            session.Send(Announcement(helper, true));
        }
    }

    private void OnHealthChanged(Entity player)
    {
        if (_helpers.Count > 0 && !_manager.Vitals.IsAlive(player))
        {
            ReleaseAll(player);
        }
    }

    internal void OnOwnerSkill(SummonedHelper helper, int skill) => OwnerSkillUsed?.Invoke(helper, skill);

    // ---- Thinking -----------------------------------------------------------------------------

    /// <summary>
    /// The helpers think after the monsters, and their blows land when all of them have thought.
    /// </summary>
    internal void Step(double now, float seconds)
    {
        if (_helpers.Count == 0)
        {
            return;
        }

        // A helper may leave while the others think: they think from a copy.
        _thinking.AddRange(_helpers);

        try
        {
            foreach (var helper in _thinking)
            {
                // A helper that is stunned, asleep, paralysed or frozen stands still until it is over, as a monster does.
                if (helper.Body is not { } body || !_ecs.IsAlive(helper.Entity) || _manager.Buffs?.IsHeld(helper.Entity) == true)
                {
                    continue;
                }

                try
                {
                    body.Update(now, seconds);
                }

                catch (Exception e)
                {
                    _manager.Logger.MonsterFailedToThink(e, helper.Helper);
                }
            }
        }

        finally
        {
            _thinking.Clear();
        }

        if (_strikes.Count == 0)
        {
            return;
        }

        _dealing.AddRange(_strikes);
        _strikes.Clear();

        try
        {
            foreach (var strike in _dealing)
            {
                if (_helpers.Contains(strike.Helper))
                {
                    Strikes?.Invoke(strike);
                }
            }
        }

        finally
        {
            _dealing.Clear();
        }
    }

    internal void Queue(HelperStrike strike) => _strikes.Add(strike);

    /// <summary>
    /// A buff holds a helper: it stops where it stands and drops the attack it was making.
    /// </summary>
    internal void Hold(Entity helper)
    {
        _helpers.Find(e => e.Entity == helper)?.Body?.Stagger(0f);
    }

    /// <summary>
    /// A blow of a helper for its own side: the buff goes to the helper itself, or to the players and helpers of the maze
    /// its area reaches, by the body of each (the helper among them when the blow says so). Nobody is hurt.
    /// </summary>
    internal void GiveToAllies(SummonedHelper helper, in AttackTrigger trigger, int skill = 0)
    {
        if (_manager.Buffs is not { } buffs || trigger.Buff <= 0 || !_ecs.IsAlive(helper.Entity))
        {
            return;
        }

        var owner = (int)helper.Actor;

        if (trigger.TargetType == AttackTrigger.Self)
        {
            buffs.Give(helper.Entity, trigger.Buff, owner);

            return;
        }

        var place = _ecs.Get<WorldComponent>(helper.Entity);
        var area = new AttackArea(trigger, place.Position, place.Rotation);
        var itself = trigger.IncludesAttacker;
        var side = _manager.Members
            .Where(e => _ecs.IsAlive(e) && area.Touches(_manager.Vitals.PositionOf(e), PlayerVitals.BodyRadius, PlayerVitals.BodyHeight))
            .Concat(_helpers
                .Where(e => _ecs.IsAlive(e.Entity) && (e != helper || itself))
                .Where(e => _manager.Strikes(e.Entity, area, out _))
                .Select(e => e.Entity))
            .ToArray();

        foreach (var target in _manager.Nearest(side, skill, place.Position))
        {
            buffs.Give(target, trigger.Buff, owner);
        }
    }

    /// <summary>
    /// The helpers an area reaches, by the body of each, with the person each follows.
    /// </summary>
    internal IEnumerable<(Entity Helper, Entity Owner)> Reached(AttackArea area)
    {
        return _helpers
            .Where(e => _ecs.IsAlive(e.Entity) && _manager.Strikes(e.Entity, area, out _))
            .Select(e => (e.Entity, e.Owner));
    }

    internal void Clear()
    {
        foreach (var helper in _helpers)
        {
            _manager.Buffs?.Forget(helper.Entity);

            if (_ecs.IsAlive(helper.Entity))
            {
                _ecs.Destroy(helper.Entity);
            }
        }

        _helpers.Clear();
        _strikes.Clear();
        _lastSummon.Clear();
        Defended.Clear();
    }

    // ---- The helpers as the monsters see them ------------------------------------------------

    /// <summary>
    /// The person a helper follows, as its mind sees it.
    /// </summary>
    internal AiTarget? Describe(Entity owner)
    {
        if (!_ecs.IsAlive(owner) || !_ecs.Has<AbilityComponent>(owner) || !_ecs.Has<WorldComponent>(owner))
        {
            return null;
        }

        var place = _ecs.Get<WorldComponent>(owner);

        return new AiTarget(_ecs.Get<ActorComponent>(owner), place.Position, PlayerVitals.BodyRadius, place.Rotation, _manager.Vitals.Health(owner), _manager.Vitals.MaxHealth(owner), false);
    }

    private AiTarget Target(SummonedHelper helper)
    {
        var place = _ecs.Get<WorldComponent>(helper.Entity);
        var combat = _ecs.Get<MonsterCombatComponent>(helper.Entity);

        return new AiTarget(helper.Actor, place.Position, combat.BodyRadius, place.Rotation, _ecs.Get<CreatureComponent>(helper.Entity).Health, (int)combat.Stats.MaxHealth, helper.Body?.IsMoving == true);
    }

    /// <summary>
    /// Whether a monster may fight a helper: their sides are at war.
    /// </summary>
    private bool IsFoe(MonsterBody monster, SummonedHelper helper)
    {
        return _ecs.IsAlive(helper.Entity) && (_manager.Services is not { } services || services.Behaviors.AreEnemies(monster.Behavior.Faction, helper.Faction));
    }

    /// <summary>
    /// Whether the helper of an actor lies on the ground.
    /// </summary>
    internal bool IsLying(int actor)
    {
        foreach (var helper in _helpers)
        {
            if ((int)helper.Actor == actor)
            {
                return helper.Body?.IsLying == true;
            }
        }

        return false;
    }

    /// <summary>
    /// A helper a monster is angry with, by its actor.
    /// </summary>
    internal AiTarget? FindTarget(int id)
    {
        foreach (var helper in _helpers)
        {
            if ((int)helper.Actor == id && _ecs.IsAlive(helper.Entity))
            {
                return Target(helper);
            }
        }

        return Defended.Find(id);
    }

    /// <summary>
    /// The nearest of a player, the helpers and the monsters to defend that the monster may go for.
    /// </summary>
    internal AiTarget? Nearest(MonsterBody monster, float distance, AiTarget? player)
    {
        var best = NearestHelper(monster, distance, player);

        return Defended.Any ? Defended.Nearest(monster, distance, best) : best;
    }

    /// <summary>
    /// The nearer of a player and the helpers the monster may go for. A monster of a high rank does not look for helpers.
    /// </summary>
    private AiTarget? NearestHelper(MonsterBody monster, float distance, AiTarget? player)
    {
        if (monster.Behavior.Rank >= MonsterBehavior.IgnoresFollowersFromRank)
        {
            return player;
        }

        var from = monster.Position;
        var best = player;
        var nearest = player is { } found ? Vector3.Distance(from, found.Position) - found.Radius : distance;

        foreach (var helper in _helpers)
        {
            if (!IsFoe(monster, helper))
            {
                continue;
            }

            var target = Target(helper);
            var between = Vector3.Distance(from, target.Position) - target.Radius;

            if (between <= nearest && _manager.Navigation.CanSee(from, target.Position))
            {
                nearest = between;
                best = target;
            }
        }

        return best;
    }

    internal int CountFoes(MonsterBody monster, float distance)
    {
        var from = monster.Position;
        var count = 0;

        foreach (var helper in _helpers)
        {
            if (IsFoe(monster, helper) && Vector3.Distance(from, _ecs.Get<WorldComponent>(helper.Entity).Position) <= distance)
            {
                count++;
            }
        }

        return count + Defended.CountFoes(monster, distance);
    }

    internal void AddFlightTargets(MonsterBody monster, List<FlightTarget> targets)
    {
        foreach (var helper in _helpers)
        {
            if (IsFoe(monster, helper))
            {
                targets.Add(_manager.FlightTargetOf(helper.Entity, helper.Actor));
            }
        }

        Defended.AddFlightTargets(monster, targets);
    }

    /// <summary>
    /// The helpers and the defended monsters a blow of a monster over an area reaches.
    /// </summary>
    internal Entity[] StruckBy(MonsterBody attacker, AttackTrigger trigger, AttackArea area)
    {
        return
        [
            .. _helpers.Where(e => IsFoe(attacker, e) && e.Body is { } body && trigger.Reaches(body.IsLying) && _manager.Strikes(e.Entity, area, out _)).Select(e => e.Entity),
            .. Defended.StruckBy(attacker, area)
        ];
    }

    /// <summary>
    /// A blow of a monster lands on the helpers in its area, by the cylinder and the hit bones of each, or on the one its
    /// projectile ran into. A helper that is getting up takes nothing; one whose life would reach zero keeps one point and
    /// starts to get up. Everybody sees the blow.
    /// </summary>
    /// <param name="trap">The blow is a trap's: one with a reaction and no damage throws the helpers it reaches, as it does the
    /// players.</param>
    /// <param name="from">Where the blow comes from when it is not the monster: its trap, or where its shot burst.</param>
    /// <param name="among">Those the blow may land on, when its skill reaches fewer than are in the area; the one its shot ran into
    /// is hit without. Null for everyone in the area.</param>
    internal void HitBy(MonsterBody attacker, int skillId, AttackTrigger trigger, AttackArea area, int? collider, bool colliderOnly, bool trap = false, Vector3? from = null,
        IReadOnlyList<Entity>? among = null)
    {
        Defended.HitBy(attacker, skillId, trigger, area, collider, colliderOnly, from, among);

        // A blow for the side of the monster was dealt with already, with whoever of that side it reached.
        if (!trigger.AffectsTargets || !_ecs.IsAlive(attacker.Entity) || trigger.ForAllies)
        {
            return;
        }

        // As for the players: a blow with no damage hurts nobody and only its buff lands, unless it is a trap's with a reaction,
        // which throws the helpers and deals them nothing.
        var hurts = trigger.DamageRate > 0f || trap && trigger.ReactionType != 0;
        var buffs = _manager.Buffs;
        var stats = buffs?.StatsOf(attacker.Entity, _ecs.Get<MonsterCombatComponent>(attacker.Entity).Stats) ?? _ecs.Get<MonsterCombatComponent>(attacker.Entity).Stats;
        var struck = new List<Entity>();
        var skill = _tables.GetSkill(skillId);
        var attackerActor = _ecs.Get<ActorComponent>(attacker.Entity);
        var hits = new List<SkillDmgValue>();
        var beaten = new List<SummonedHelper>();
        var origin = _ecs.Get<WorldComponent>(attacker.Entity);
        var weight = _ecs.Get<MonsterCombatComponent>(attacker.Entity).WeightRank;
        var blow = new Blow(trigger.Reaction, (ReactionKind)(byte)Math.Clamp(trigger.ReactionType, 0, byte.MaxValue), trigger.DamageRate, trigger.Angle, from ?? origin.Position, from ?? origin.Position, origin.Rotation, true, weight, IsMelee: trigger.HitsArea);

        foreach (var helper in _helpers)
        {
            // A helper on the ground is reached only by what is for one.
            if (!IsFoe(attacker, helper) || helper.Body is not { } body || !trigger.Reaches(body.IsLying))
            {
                continue;
            }

            var combat = _ecs.Get<MonsterCombatComponent>(helper.Entity);

            if (!(collider == (int)helper.Actor || !colliderOnly && among?.Contains(helper.Entity) != false && _manager.Strikes(helper.Entity, area, out _)))
            {
                continue;
            }

            if (!hurts)
            {
                struck.Add(helper.Entity);

                continue;
            }

            var creature = _ecs.Get<CreatureComponent>(helper.Entity);
            var defense = buffs?.DefenseOf(helper.Entity, combat.Defense) ?? combat.Defense;
            var shielded = helper.IsRecovering || defense == DefenseType.Invincible;
            var result = shielded || trigger.DamageRate <= 0f
                ? new DamageResult(0, HitResults.None)
                : DamageCalculator.Calculate(stats, buffs?.StatsOf(helper.Entity, combat.Stats) ?? combat.Stats, skill, defense, trigger.DamageRate, _manager.Random);
            var left = creature.Health - result.Damage;

            if (left <= 0)
            {
                left = 1;
                beaten.Add(helper);
            }

            _ecs.Set(helper.Entity, creature with { Health = left });

            // The blow throws the helper like any monster: the body of the helper takes it, and everyone is told how far.
            var thrown = shielded ? default : body.ReceiveBlow(blow, defense, true, BlowRolls.Roll(_manager.Random));

            hits.Add(default(SkillDmgValue) with
            {
                UxActorId = helper.Actor,
                ReactionType = shielded ? (byte)0 : (byte)trigger.ReactionType,
                DamageFlags = (byte)result.Flags,
                Damage = result.Damage,
                Health = left,
                ExtraMove = thrown.ExtraMove,
                FlySpeed = thrown.FlySpeed,
                DefenseType = (byte)(shielded ? DefenseType.Invincible : defense)
            });

            if (!shielded)
            {
                struck.Add(helper.Entity);
                body.Machine.OnDamaged(new AiHit(attackerActor, result.Damage * AggroPerDamage, result.Damage, collider is null ? AiHitKind.Skill : AiHitKind.Projectile));
            }
        }

        if (hits.Count == 0)
        {
            buffs?.GiveFromHit(attacker.Entity, trigger, struck);

            return;
        }

        var position = _ecs.Get<WorldComponent>(attacker.Entity);

        _manager.Broadcast(new SkillActionBroadcastResponse
        {
            SkillDmgValueList = hits.ToArray(),
            SkillAction = default(SkillActionValue) with
            {
                SkillActorInfo = default(SkillActorInfoValue) with
                {
                    UxActorId = attackerActor,
                    SkillPosInfo = default(SkillActionPosInfoValue) with
                    {
                        Position = from ?? position.Position,
                        Angle = position.Rotation,
                        MotionClass = -1
                    }
                },
                Skill = skillId,
                TriggerIndex = (short)trigger.Id,
                ContinuousHit = 1
            }
        });

        // The buff of the blow reaches the helpers it hurt.
        buffs?.GiveFromHit(attacker.Entity, trigger, struck);

        // Beaten down, a helper gets up instead of dying.
        foreach (var helper in beaten)
        {
            helper.Body?.Machine.Recover();
        }
    }

    // ---- The monsters as the helpers see them -------------------------------------------------

    /// <summary>
    /// Whether a creature is a monster the helper fights: shown to the players, alive, and of a side at war with the helper's.
    /// </summary>
    private bool IsEnemy(HelperBody helper, Entity creature)
    {
        if (!_ecs.IsAlive(creature) || _ecs.Get<ActorComponent>(creature).Type != ActorType.Monster || !_manager.IsSeen(creature) || Defended.Contains(creature))
        {
            return false;
        }

        var monster = _ecs.Get<CreatureComponent>(creature);

        return monster.Health > 0
            && (_manager.Services is not { } services || services.Behaviors.Get(monster.Identifier) is not { } row || services.Behaviors.AreEnemies(helper.Helper.Faction, row.Faction));
    }

    private AiTarget Target(Entity monster)
    {
        var place = _ecs.Get<WorldComponent>(monster);
        var combat = _ecs.Get<MonsterCombatComponent>(monster);

        return new AiTarget(_ecs.Get<ActorComponent>(monster), place.Position, combat.BodyRadius, place.Rotation, _ecs.Get<CreatureComponent>(monster).Health, (int)combat.Stats.MaxHealth, false);
    }

    internal Entity? FindEnemyEntity(HelperBody helper, int id)
    {
        foreach (var creature in _manager.Living)
        {
            if ((int)_ecs.Get<ActorComponent>(creature) == id)
            {
                return IsEnemy(helper, creature) ? creature : null;
            }
        }

        return null;
    }

    internal AiTarget? FindEnemy(HelperBody helper, int id)
    {
        return FindEnemyEntity(helper, id) is { } monster ? Target(monster) : null;
    }

    internal AiTarget? NearestEnemy(HelperBody helper, float distance)
    {
        var from = helper.Position;
        AiTarget? best = null;
        var nearest = distance;

        foreach (var creature in _manager.Living)
        {
            if (!IsEnemy(helper, creature))
            {
                continue;
            }

            var target = Target(creature);
            var between = Vector3.Distance(from, target.Position) - target.Radius;

            if (between <= nearest && _manager.Navigation.CanSee(from, target.Position))
            {
                nearest = between;
                best = target;
            }
        }

        return best;
    }

    internal int CountEnemies(HelperBody helper, float distance)
    {
        var from = helper.Position;

        var living = _manager.Living;
        var count = 0;

        for (var index = 0; index < living.Count; index++)
        {
            if (IsEnemy(helper, living[index]) && Vector3.Distance(from, _ecs.Get<WorldComponent>(living[index]).Position) <= distance)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// The enemies of a helper a blow over an area lands on, by the cylinder and the hit bones of each, as a blow of a player.
    /// </summary>
    internal Entity[] EnemiesTouching(HelperBody helper, AttackArea area) => EnemiesStruck(helper, area, null);

    /// <param name="parts">Where the part each enemy is struck on is added, in the order of the enemies.</param>
    internal Entity[] EnemiesStruck(HelperBody helper, AttackArea area, List<byte>? parts)
    {
        var living = _manager.Living;
        List<Entity>? touched = null;

        for (var index = 0; index < living.Count; index++)
        {
            var creature = living[index];

            if (IsEnemy(helper, creature) && _manager.Strikes(creature, area, out var part))
            {
                (touched ??= []).Add(creature);
                parts?.Add(part);
            }
        }

        return touched is null ? [] : [.. touched];
    }

    internal void AddEnemyFlightTargets(HelperBody helper, List<FlightTarget> targets)
    {
        var living = _manager.Living;

        for (var index = 0; index < living.Count; index++)
        {
            var creature = living[index];

            if (IsEnemy(helper, creature))
            {
                targets.Add(_manager.FlightTargetOf(creature, _ecs.Get<ActorComponent>(creature)));
            }
        }
    }
}
