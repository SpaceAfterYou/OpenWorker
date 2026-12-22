using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Types;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Hotspot.Modules.Monster.Responses;
using OpenWorker.Hotspot.Modules.Persons.Responses;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.Skill.Responses;
using OpenWorker.Hotspot.Modules.Skill.Types;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua.Ai;

/// <summary>
/// A monster as its mind sees it. The mind decides, the body walks, turns, attacks, and tells the clients about it.
/// </summary>
internal partial class MonsterBody : IAiHost
{
    /// <summary>
    /// How often a client hears about a monster that keeps walking, in seconds.
    /// </summary>
    private const double MoveResend = 0.6;

    private const float TurnToReport = 1f;

    /// <summary>
    /// How wide a way a monster needs at most: the body of a monster that fills a room does not make it walk round the walls.
    /// </summary>
    private const float MaxWayRadius = 100f;
    private const float Arrived = 3f;
    private const float AttackDefaultLength = 1f;
    private const short NoMotion = -1;

    private readonly World _ecs;
    private readonly LuaCreatureManager _manager;
    private readonly SkillActionProvider _actions;
    private readonly List<PendingHit> _pending = [];

    private readonly List<Vector3> _route = [];
    private readonly List<Vector3> _found = [];

    private Vector3 _home;

    private Vector3? _destination;
    private bool _run;
    private bool _battlePose;
    private bool _gazing;
    private double _attackEnd;
    private double _staggerEnd;
    private double _forcedDefenseEnd;
    private string _spawnAction = string.Empty;
    private int _idleAnimation;
    private double _idleEnd;
    private readonly List<(double Start, double End, ActionAnimation Clip)> _clips = [];

    /// <summary>
    /// The skill that plays is held for a moment by each blow that lands.
    /// </summary>
    private bool _freezes;
    private double _lastMoveSent;
    private float _lastYawSent = float.NaN;
    private Vector3? _stoppedAt;
    private double _born;

    public MonsterBody(World ecs, LuaCreatureManager manager, SkillActionProvider actions, Entity entity, MonsterBehavior behavior, AiProfile profile, Vector3 home)
    {
        _ecs = ecs;
        _manager = manager;
        _actions = actions;

        Entity = entity;
        Behavior = behavior;
        _home = home;
        _born = manager.Now;

        Machine = CreateMind(profile);
    }

    protected World Ecs => _ecs;

    protected LuaCreatureManager Manager => _manager;

    public Entity Entity { get; private set; }
    public MonsterBehavior Behavior { get; private set; }
    public AiMachine Machine { get; private set; }

    private AiMachine CreateMind(AiProfile profile)
    {
        var machine = new AiMachine(profile, this, _manager.Random);

        machine.StateChanged += OnStateChanged;

        return machine;
    }

    private void OnStateChanged(AiState old, AiState state)
    {
        _manager.Logger.MonsterChangedState(Behavior.Id, Entity.Id, old, state);
    }

    /// <summary>
    /// The body of a monster that is gone takes a new monster of the same script: its lists and its mind are kept, and everything
    /// they knew is forgotten.
    /// </summary>
    public MonsterBody Revive(Entity entity, MonsterBehavior behavior, Vector3 home)
    {
        Entity = entity;
        Behavior = behavior;
        _home = home;
        IsRevealed = false;

        _pending.Clear();
        _route.Clear();
        _found.Clear();
        _flights.Clear();
        _grab.Release();
        _detaches.Clear();
        _clips.Clear();
        _speeds.Clear();
        _moves.Clear();
        _reactionPlays.Clear();
        ForgetMotions();
        DropCombo();
        _carried = false;
        _lastChange = 0;
        _holdUntil = 0;
        _moveAfterHold = false;
        _destination = null;
        _run = false;
        _battlePose = false;
        _gazing = false;
        _attackEnd = 0;
        _staggerEnd = 0;
        _reaction = null;
        _forcedDefenseEnd = 0;
        _spawnAction = string.Empty;
        _idleEnd = 0;
        _hiding.Clear();
        _hidings.Clear();
        Group = default;
        Route = null;
        IsStatic = false;
        SightRatio = 1f;
        SightFloor = 0f;
        _lastMoveSent = 0;
        _lastYawSent = float.NaN;
        _stoppedAt = null;
        _born = _manager.Now;
        _shotSession = 0;
        _traps.Clear();
        _trapRuns.Clear();
        _trapMark = null;

        Machine.Reset();

        return this;
    }

    /// <summary>
    /// The clients know the monster and can be told what it does.
    /// </summary>
    public bool IsRevealed { get; private set; }

    private ActorComponent Actor => _ecs.Get<ActorComponent>(Entity);

    /// <param name="Mark">The moment the monster marks where its target stands, for the traps that go there.</param>
    private readonly record struct PendingHit(double Time, SkillHit Hit, int Skill, bool Shot = false, bool Mark = false);

    private sealed class Flight(ProjectileFlight projectile, AttackTrigger trigger, int skill)
    {
        public ProjectileFlight Projectile { get; } = projectile;
        public AttackTrigger Trigger { get; } = trigger;
        public int Skill { get; } = skill;
    }

    private readonly List<Flight> _flights = [];
    private readonly List<FlightTarget> _flightTargets = [];
    private readonly List<Explosion> _explosions = [];
    private uint _shotSession;

    // ---- The body in the world ----------------------------------------------------------------

    public Vector3 Position => _ecs.Get<WorldComponent>(Entity).Position;

    public virtual Vector3 HomePosition => _home;

    public void MoveHome(Vector3 point) => _home = point;

    /// <summary>
    /// The way of points the spawn box gives the monster to patrol.
    /// </summary>
    public WayRoute? Route { get; private set; }

    public void SetRoute(WayRoute? route) => Route = route;

    public float Yaw => _ecs.Get<WorldComponent>(Entity).Rotation;

    public float Radius => _ecs.Get<MonsterCombatComponent>(Entity).BodyRadius;

    public int Health => _ecs.Get<CreatureComponent>(Entity).Health;

    public int MaxHealth => (int)_ecs.Get<MonsterCombatComponent>(Entity).Stats.MaxHealth;

    public bool IsDead => !_ecs.IsAlive(Entity) || Health <= 0;

    public bool IsAttacking => _manager.Now < _attackEnd;

    public bool CanMove => !IsHeld && !IsAttacking && !IsStaggered && !_carried && !IsReactionBlockingMove && !Behavior.IsRooted && _hiding.CanMove && (_battlePose || !Behavior.WalksOnlyInBattle);

    private bool IsStaggered => _manager.Now < _staggerEnd;

    /// <summary>
    /// A stun, a paralysis, a sleep or a freeze holds the monster: whatever asks, it neither walks nor attacks.
    /// </summary>
    private bool IsHeld => _manager.Buffs?.IsHeld(Entity) == true;

    public bool IsRooted => Behavior.IsRooted;

    public bool CanAttack => !IsHeld && !IsAttacking && !IsStaggered && !_carried && !IsReactionBlockingAttack;

    public bool IsMoving => _destination is not null;

    public bool IsBattlePose => _battlePose;

    public float Age => (float)(_manager.Now - _born);

    private float Speed => (_run ? Behavior.RunSpeed : Behavior.WalkSpeed) is > 0f and var speed ? speed : DefaultSpeed(_run);

    private static float DefaultSpeed(bool run) => run ? 300f : 100f;

    /// <summary>
    /// The monster has appeared on the screens: from now on it is told to the clients when something happens to it.
    /// </summary>
    public void Reveal()
    {
        if (IsRevealed)
        {
            return;
        }

        IsRevealed = true;

        Machine.Start();
    }

    /// <summary>
    /// The animation a spawn box has the monster play as it appears. The monster does nothing else until it is over, unless it
    /// is one that starts over by itself. Null when the box asks for none or the file has no such animation.
    /// </summary>
    public MovementIdleEntry? StartSpawnAction()
    {
        var length = string.IsNullOrEmpty(_spawnAction) ? 0f : _actions.GetAnimationLength(Behavior.ActionFile, _spawnAction);

        if (length <= 0f)
        {
            return null;
        }

        _idleAnimation = _actions.GetAnimationIndex(Behavior.ActionFile, _spawnAction);

        PlayMoves(_spawnAction);

        if (!_actions.IsLooping(Behavior.ActionFile, _spawnAction))
        {
            _idleEnd = _manager.Now + length;
            _attackEnd = Math.Max(_attackEnd, _idleEnd);
        }

        return IdleEntry();
    }

    /// <summary>
    /// What the monster plays now if it is in the middle of an animation of its own, for a client that comes into the maze late.
    /// </summary>
    public MovementIdleEntry? CurrentAction()
    {
        return _manager.Now < _idleEnd ? IdleEntry() : null;
    }

    private MovementIdleEntry IdleEntry()
    {
        return new MovementIdleEntry(Actor, Position, Yaw, _idleAnimation, 0f);
    }

    public void SetSpawnAction(string action)
    {
        _spawnAction = action;
    }

    /// <summary>
    /// A hit has thrown the monster off balance: whatever it was doing is over and it can do nothing for a while.
    /// </summary>
    public void Stagger(float seconds)
    {
        if (!IsRevealed)
        {
            return;
        }

        _staggerEnd = _manager.Now + seconds;
        _attackEnd = 0;
        _pending.Clear();
        _clips.Clear();
        _speeds.Clear();
        _moves.Clear();
        DropCombo();
        ReleaseGrab(true);

        if (IsMoving)
        {
            StopMoving(true);
        }
    }

    public void Update(double now, float elapsed, bool think = true)
    {
        if (!IsRevealed || IsDead)
        {
            return;
        }

        StepReaction(elapsed);
        if (_forcedDefenseEnd > 0 && now >= _forcedDefenseEnd)
        {
            _forcedDefenseEnd = 0;
            _manager.RestoreDefense(Entity);
        }

        Advance(now, elapsed);

        // What the skill had still to do after a combo cuts it is not done.
        var until = Math.Min(now, _comboAt);

        Look(until);
        ResolveHits(until);
        MoveWithSkill(until);
        GoOnWithCombo(now);
        ResolveGrab(now);
        ResolveHidings(now, elapsed);
        CheckIdleTime(now);
        Fly(elapsed);
        TickTraps(elapsed);

        // A monster that has hidden thinks no more, unless its animation leaves the mind on.
        if (think && !_carried && _hiding.CanThink)
        {
            Machine.Update(elapsed);
        }
    }

    // ---- Movement -----------------------------------------------------------------------------

    private void Advance(double now, float elapsed)
    {
        if (_destination is null || IsHeldBeforeWalk(now))
        {
            return;
        }

        var left = Speed * elapsed;
        var turned = false;

        while (_route.Count > 0)
        {
            var position = Position;
            var waypoint = _route[0];
            var offset = new Vector2(waypoint.X - position.X, waypoint.Y - position.Y);
            var distance = offset.Length();

            if (distance <= Math.Max(left, Arrived))
            {
                Place(OnFloor(new Vector3(waypoint.X, waypoint.Y, position.Z)), Yaw);

                left = Math.Max(0f, left - distance);

                _route.RemoveAt(0);

                turned = turned || _route.Count > 0;

                continue;
            }

            var direction = offset / distance;

            Place(OnFloor(new Vector3(position.X + direction.X * left, position.Y + direction.Y * left, position.Z)), AiMath.YawOf(direction.X, direction.Y));

            if (turned || now - _lastMoveSent >= MoveResend)
            {
                SendMove(now);
            }

            return;
        }

        _destination = null;

        SendStop();
    }

    private Vector3 OnFloor(Vector3 position)
    {
        return _manager.Navigation.TryGetFloor(position, out var height) ? position with { Z = height } : position;
    }

    private void Place(Vector3 position, float yaw)
    {
        _ecs.Set(Entity, _ecs.Get<WorldComponent>(Entity) with { Position = position, Rotation = yaw });

        _manager.Moved(Entity);
    }

    public void StopMoving(bool send)
    {
        var moved = _destination is not null;

        _destination = null;
        _route.Clear();
        _holdUntil = 0;
        _moveAfterHold = false;

        // The clients already told it stands here are not told again.
        if (moved || send && _stoppedAt != Position)
        {
            SendStop();
        }
    }

    public bool MoveTo(Vector3 destination, bool run)
    {
        if (!CanMove || !float.IsFinite(destination.X) || !float.IsFinite(destination.Y))
        {
            return false;
        }

        var position = Position;

        if (!_manager.Navigation.TryFindPath(position, destination, Math.Min(Radius, MaxWayRadius), _found))
        {
            return false;
        }

        var wasStanding = _destination is null;
        Vector3? leg = _route.Count > 0 ? _route[0] : null;
        var wasRunning = _run;

        _route.Clear();

        // The first point of the way is the place the monster stands at.
        for (var index = 1; index < _found.Count; index++)
        {
            _route.Add(_found[index]);
        }

        // A walk ends whatever animation carried the monster.
        if (_route.Count > 0)
        {
            _moves.Clear();
        }

        _run = run;
        _destination = _route.Count > 0 ? _route[^1] : position;

        if (_route.Count == 0)
        {
            return true;
        }

        var wanted = AiMath.YawTo(position, _route[0]);
        var sendNow = BeginWalk(wanted, wasStanding);

        Place(position, wanted);

        // A way found again that goes on to the same point is not news to the clients.
        if (sendNow && (wasStanding || leg is not { } previous || wasRunning != run || AiMath.Distance2D(previous, _route[0]) >= Arrived))
        {
            SendMove(_manager.Now);
        }

        return true;
    }

    public void FaceTo(Vector3 point)
    {
        var position = Position;

        if (AiMath.Distance2D(position, point) < 1f)
        {
            return;
        }

        var yaw = AiMath.YawTo(position, point);

        Place(position, yaw);

        if (IsMoving || !float.IsNaN(_lastYawSent) && AiMath.AngleBetween(_lastYawSent, yaw) < TurnToReport)
        {
            return;
        }

        _lastYawSent = yaw;

        Broadcast(new MovementUpdateDirResponse { Actor = Actor, Yaw = yaw, Pitch = 0f, Direct = false });
    }

    public void Teleport(Vector3 position)
    {
        _destination = null;
        _route.Clear();
        _moves.Clear();

        Place(position, Yaw);

        Broadcast(new SkillWarpPositionBroadcastResponse
        {
            Actor = Actor,
            PosInfo = new SkillPositionValue { Position = position, Angle = Yaw, MotionClass = NoMotion }
        });
    }

    public void SetBattlePose(bool battle, bool playMotion)
    {
        if (_battlePose == battle)
        {
            return;
        }

        _battlePose = battle;

        if (IsMoving)
        {
            StopMoving(true);
        }

        Broadcast(new MovementBattleBtResponse
        {
            Actor = Actor,
            Pos = Position,
            Yaw = Yaw,
            BattlePose = (byte)(battle ? 1 : 0),
            PlayMotion = (byte)(playMotion ? 1 : 0)
        });
    }

    public void SetTarget(int id)
    {
        Broadcast(new MonsterTargetChangeResponse { Actor = Actor, Target = id });
    }

    public void SetGaze(bool gazing)
    {
        if (_gazing == gazing)
        {
            return;
        }

        _gazing = gazing;

        Broadcast(new MovementGazeBtResponse { Actor = Actor, Position = Position, Yaw = Yaw, Gazing = gazing });
    }

    public void SetInvincible(bool invincible)
    {
        // The clients are told by the defense type a monster carries in the next hit it takes.
        _manager.SetInvincible(Entity, invincible);
    }

    public void ClearBuffs()
    {
        _manager.Buffs?.ClearAll(Entity);
    }

    public void RestoreHealth()
    {
        _ecs.Set(Entity, _ecs.Get<CreatureComponent>(Entity) with { Health = MaxHealth });

        Broadcast(new MonsterUpdateStatListResponse
        {
            Actor = Actor,
            Stats = [new StatKeyValuePair { byIndex = STAT_TYPE.STAT_HP_CUR, statValue = MaxHealth }]
        });
    }

    public void Die()
    {
        _manager.Kill(Entity);
    }

    /// <summary>
    /// A monster of the maze has no owner; a helper has.
    /// </summary>
    public virtual AiTarget? Owner => null;

    /// <summary>
    /// How far above or below a place the ground may be for something to stand there.
    /// </summary>
    private const float GroundReach = 200f;

    public bool HasGround(Vector3 position)
    {
        return _manager.Navigation.TryGetFloor(position, out var height) && MathF.Abs(height - position.Z) <= GroundReach;
    }

    public virtual void WarpTo(Vector3 position) => Teleport(position);

    public INavigation Navigation => _manager.Navigation;

    public TargetPlaces Places => _manager.Places;

    public bool IsInOwnSector(Vector3 position)
    {
        return _manager.SectorAt(position) == _ecs.Get<NonPlayableCreatureComponent>(Entity).Sector;
    }

    public void Heal(int amount)
    {
        var health = Math.Min(MaxHealth, Health + Math.Max(0, amount));

        _ecs.Set(Entity, _ecs.Get<CreatureComponent>(Entity) with { Health = health });

        Broadcast(new MonsterUpdateStatListResponse
        {
            Actor = Actor,
            Stats = [new StatKeyValuePair { byIndex = STAT_TYPE.STAT_HP_CUR, statValue = health }]
        });
    }

    public AiSkill? FindSkill(int id) => _manager.Services?.Behaviors.GetSkill(id);

    // ---- Hate and escape ----------------------------------------------------------------------

    /// <summary>
    /// The monsters that come to help when this one fights, from the spawn box it came from.
    /// </summary>
    public AggroGroup Group { get; private set; }

    public void SetGroup(AggroGroup group)
    {
        Group = group;
        Machine.CallsGroup = group.Id != 0 && group.MaxCount != 0;
    }

    /// <summary>
    /// The spawn box keeps the monster where it stands while it does not fight.
    /// </summary>
    public bool IsStatic { get; private set; }

    public float SightRatio { get; private set; } = 1f;

    /// <summary>
    /// The sight the monster this one replaces had: this one sights at least as far, whatever its script says.
    /// </summary>
    public float SightFloor { get; private set; }

    public void RaiseSight(float distance)
    {
        if (distance > SightFloor)
        {
            SightFloor = distance;
        }
    }

    /// <summary>
    /// What the spawn box says of the monster: whether it stays where it is put, and how much farther than its script it sights.
    /// </summary>
    public void SetStance(bool isStatic, float lookRatio)
    {
        IsStatic = isStatic;
        SightRatio = lookRatio;
    }

    public void AlertGroup(int target)
    {
        _manager.AlertGroup(this, target);
    }

    /// <summary>
    /// Whether the monster lies on the ground or flies after a blow.
    /// </summary>
    /// <summary>
    /// Whether the monster lies on the ground after a fall.
    /// </summary>
    public bool IsLying => _reaction is { IsDown: true };

    /// <summary>
    /// The super armor of the monster is broken and has not mended yet.
    /// </summary>
    public bool IsArmorBroken => _ecs.Get<MonsterCombatComponent>(Entity).SuperArmorBrokenUntil is not null;

    /// <summary>
    /// Whether the monster is in the air after a throw.
    /// </summary>
    public bool IsAirborne => _reaction is { IsAirborne: true };

    public virtual bool IsDownOrFlying => _reaction is { IsAirborne: true } or { IsDown: true };

    /// <summary>
    /// How the monster takes a hit now: by its own defense, unless the animation of the skill it plays says another.
    /// </summary>
    /// <param name="armorBroken">The super armor of the monster is broken, so the stretches of the animation say nothing.</param>
    public DefenseType FrameDefense(DefenseType own, bool armorBroken)
    {
        var now = _manager.Now;

        foreach (var (start, end, clip) in _clips)
        {
            if (now >= start && now < end)
            {
                return DefenseFrames.Of(own, clip.Defense, clip.Defenses, (float)(now - start), armorBroken);
            }
        }

        return own;
    }

    public void ForceDefense(AiDefense defense, float seconds)
    {
        _forcedDefenseEnd = _manager.Now + seconds;
        _manager.ForceDefense(Entity, defense == AiDefense.Invincible ? DefenseType.Invincible : DefenseType.SuperArmor);
    }

    public void EndFlinch()
    {
        _staggerEnd = 0;
        _reaction?.EndFlinch();
    }

    public void NotifyEscape(float seconds)
    {
        Broadcast(new MonsterEscapeDamageResponse
        {
            Actor = Actor,
            DefenseType = (byte)_ecs.Get<MonsterCombatComponent>(Entity).Defense,
            Time = seconds
        });
    }

    // ---- Seeing -------------------------------------------------------------------------------

    public AiSkill? GetSkill(int slot)
    {
        if (slot is < 0 or >= AiProfile.SkillSlots || Behavior.Skills[slot] == 0)
        {
            return null;
        }

        return _manager.Services?.Behaviors.GetSkill(Behavior.Skills[slot]);
    }

    /// <summary>
    /// The enemies of a monster are the players and the helpers that fight beside them.
    /// </summary>
    public virtual AiTarget? GetTarget(int id)
    {
        return _manager.FindPlayer(id) ?? _manager.Helpers.FindTarget(id);
    }

    public virtual AiTarget? FindEnemy(float distance)
    {
        var player = _manager.NearestPlayer(Position, distance);

        return !_manager.Helpers.HasTargets ? player : _manager.Helpers.Nearest(this, distance, player);
    }

    /// <summary>
    /// The enemies a monster counts are the monsters of a side at war with its own: the helpers of the players.
    /// </summary>
    public virtual int CountEnemies(float distance)
    {
        return _manager.Helpers.CountFoes(this, distance);
    }

    public int CountUsers(float distance)
    {
        return _manager.CountPlayers(Position, distance);
    }

    public int CountSectorMonsters()
    {
        return _manager.CountMonsters(_ecs.Get<NonPlayableCreatureComponent>(Entity).Sector);
    }

    public int CountSpawnedMonsters() => 0;

    // ---- Attacking ----------------------------------------------------------------------------

    public float PlayAction(string name)
    {
        var length = _actions.GetAnimationLength(Behavior.ActionFile, name);

        if (length <= 0f)
        {
            return 0f;
        }

        _idleAnimation = _actions.GetAnimationIndex(Behavior.ActionFile, name);
        _idleEnd = _manager.Now + length;

        PlayMoves(name);

        Broadcast(new MovementIdleBtResponse
        {
            Actor = Actor,
            Position = Position,
            Yaw = Yaw,
            Animation = _idleAnimation,
            DefaultStep = 0,
            Delay = -1f
        });

        return length;
    }

    public virtual bool UseSkill(AiSkill skill, AiTarget target)
    {
        if (IsHeld)
        {
            return false;
        }

        // A target on the ground, a player or a helper, waits for a skill that is for it.
        if (!skill.ForLying && (_manager.IsLying(target.Id) || _manager.Helpers.IsLying(target.Id)))
        {
            return false;
        }

        StopMoving(true);

        FaceTo(target.Position);

        Play(skill);

        return true;
    }

    /// <summary>
    /// The monster plays a skill where it stands and the way it looks, and the clients are told.
    /// </summary>
    private void Play(AiSkill skill)
    {
        var now = _manager.Now;

        // A skill that grabs plays its start, and what follows depends on whether the start took somebody.
        var grabbing = _actions.IsGrabSkill(skill.Id);
        var start = grabbing ? _actions.GetStage(skill.Id, Behavior.ActionFile, GrabStage.Start) : null;
        var timeline = start is null ? _actions.GetTimeline(skill.Id, Behavior.ActionFile) : SkillTimeline.Empty;
        var duration = start?.Length ?? timeline.Length;

        if (duration <= 0f)
        {
            duration = _manager.Services?.Behaviors.GetSkillDuration(skill.Id) ?? 0f;
        }

        if (duration <= 0f)
        {
            duration = AttackDefaultLength;
        }

        _attackEnd = now + duration;
        _pending.Clear();
        _hidings.Clear();
        _detaches.Clear();
        _clips.Clear();
        _speeds.Clear();
        _moves.Clear();
        _motions.Clear();
        _looks.Clear();
        _lookSpeed = 0f;
        _staged = false;
        _freezes = start is null;

        if (start is not null)
        {
            _grabSkill = skill.Id;
            _staged = true;
            _stageEnd = _attackEnd;

            AddStage(skill.Id, start, now);
        }
        else
        {
            for (var index = 0; index < timeline.Clips.Count; index++)
            {
                var clip = timeline.Clips[index];

                _clips.Add((now + clip.Began, now + clip.Began + clip.Length, clip.Animation));
            }

            for (var index = 0; index < timeline.Hits.Count; index++)
            {
                _pending.Add(new PendingHit(now + timeline.Hits[index].Time, timeline.Hits[index], skill.Id));
            }

            for (var index = 0; index < timeline.Shots.Count; index++)
            {
                _pending.Add(new PendingHit(now + timeline.Shots[index].Time, timeline.Shots[index], skill.Id, true));
            }

            for (var index = 0; index < timeline.TrapMarks.Count; index++)
            {
                _pending.Add(new PendingHit(now + timeline.TrapMarks[index], default, skill.Id, Mark: true));
            }

            for (var index = 0; index < timeline.Summons.Count; index++)
            {
                _pending.Add(new PendingHit(now + timeline.Summons[index].Time, timeline.Summons[index], skill.Id));
            }

            _pending.Sort(static (first, second) => first.Time.CompareTo(second.Time));

            AddMoves(timeline.Moves, now, timeline.Clips.Count);
            AddLooks(timeline.Looks, now);

            for (var index = 0; index < timeline.Speeds.Count; index++)
            {
                var speed = timeline.Speeds[index];

                _speeds.Add((now + speed.From, now + speed.To, speed.Speed));
            }

            for (var index = 0; index < timeline.Hidings.Count; index++)
            {
                if (IsFollowed(timeline.Hidings[index].Event))
                {
                    _hidings.Add((now + timeline.Hidings[index].Time, timeline.Hidings[index].Event));
                }
            }
        }

        RollCombo(skill.Id, start is null ? timeline.ComboAt : null, now);

        Broadcast(new SkillActiveBroadcastResponse
        {
            Skill = default(ActiveSkillValue) with
            {
                Actor = Actor,
                Skill = skill.Id,
                Position = new SkillPositionValue { Position = Position, Angle = Yaw, MotionClass = NoMotion },
                RandomTrapIndex = _trapKey = _manager.Random.Next(0, TrapLayout.Keys)
            }
        });
    }

    private void ResolveHits(double now)
    {
        while (_pending.Count > 0 && _pending[0].Time <= now)
        {
            var pending = _pending[0];

            // The blow is dealt from where the skill has carried the monster by its moment.
            MoveWithSkill(pending.Time);

            _pending.RemoveAt(0);

            if (pending.Shot)
            {
                Fire(pending.Skill, pending.Hit.Trigger);

                continue;
            }

            if (pending.Mark)
            {
                MarkTrapPlace();

                continue;
            }

            // What a monster does while it holds a player is the hold's: its other blows do not land.
            if (_grab.IsHolding)
            {
                continue;
            }

            if (pending.Hit.Trigger.IsTrap)
            {
                SetTraps(pending.Skill, pending.Hit.Trigger);

                continue;
            }

            if (pending.Hit.Trigger.IsSummon)
            {
                Summon(pending.Hit.Trigger);

                continue;
            }

            if (Strike(pending.Skill, pending.Hit.Trigger, new AttackArea(pending.Hit.Trigger, Position, Yaw), null, colliderOnly: false) && _freezes)
            {
                Freeze(now, pending.Hit.Trigger.Reaction.HitFreeze);
            }
        }
    }

    /// <summary>
    /// A blow that lands holds the animation of the monster for a moment, on the clients as here: whatever of the skill was still
    /// to come comes that much later.
    /// </summary>
    private void Freeze(double now, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds <= 0f)
        {
            return;
        }

        _attackEnd += seconds;

        for (var i = 0; i < _pending.Count; i++)
        {
            _pending[i] = _pending[i] with { Time = _pending[i].Time + seconds };
        }

        for (var i = 0; i < _clips.Count; i++)
        {
            if (_clips[i].End > now)
            {
                _clips[i] = (_clips[i].Start + seconds, _clips[i].End + seconds, _clips[i].Clip);
            }
        }

        for (var i = 0; i < _hidings.Count; i++)
        {
            _hidings[i] = (_hidings[i].Time + seconds, _hidings[i].Event);
        }

        HoldSpeeds(now, seconds);

        for (var i = 0; i < _moves.Count; i++)
        {
            _moves[i] = _moves[i] with { Time = _moves[i].Time + seconds };
        }

        _comboAt += seconds;
    }

    /// <summary>
    /// A blow of the monster lands on an area, and on what a projectile ran into: the players and the helpers in it are hit.
    /// </summary>
    /// <returns>Whether it struck a player, or hurt anybody of its own side when it is for that.</returns>
    protected virtual bool Strike(int skill, AttackTrigger trigger, AttackArea area, Explosion? collision, bool colliderOnly)
    {
        if (trigger.ForAllies)
        {
            // A shot that hits only what it runs into runs into enemies.
            return !colliderOnly && _manager.Buffs is { } buffs &&
                _manager.StrikeAllies(Entity, skill, trigger, area, _manager.Nearest(buffs.AlliesIn(Entity, trigger, area), skill, Position), collision?.Position);
        }

        var collider = collision?.Collider;

        IReadOnlyList<Entity> victims = [];
        IReadOnlyList<Entity>? among = null;

        if (!colliderOnly)
        {
            victims = Reachable(trigger, _manager.PlayersTouching(area));

            // The skill reaches so many of the players, the helpers and the defended together, the nearest to the monster.
            Entity[] everyone = [.. victims, .. OthersIn(trigger, area)];

            if (_manager.NearestPlaces(everyone, skill, Position) is { } places)
            {
                var players = victims.Count;

                among = [.. places.Select(i => everyone[i])];
                victims = [.. places.Where(i => i < players).Select(i => everyone[i])];
            }
        }

        // The one a shot ran into is hit whatever the skill reaches.

        if (collider is { } key && _manager.FindPlayerEntity(key) is { } hit && !victims.Contains(hit))
        {
            victims = [.. victims, hit];
        }

        victims = TakeGrabbed(trigger, Reachable(trigger, victims), skill);

        // A shot hits from where it burst, a blow of the body from where the monster stands.
        var burst = collision?.Position;
        var first = _manager.HitPlayers(this, skill, trigger, victims, burst);

        if (first != 0 && trigger.DamageRate > 0f)
        {
            Machine.OnStruck(first);
        }

        if (_manager.Helpers.HasTargets)
        {
            _manager.Helpers.HitBy(this, skill, trigger, area, collider, colliderOnly, from: burst, among: among);
        }

        return first != 0;
    }

    /// <summary>
    /// Whom besides the players a blow of the monster over an area reaches.
    /// </summary>
    protected virtual Entity[] OthersIn(AttackTrigger trigger, AttackArea area)
    {
        return _manager.Helpers.HasTargets && !trigger.ForAllies ? _manager.Helpers.StruckBy(this, trigger, area) : [];
    }

    /// <summary>
    /// Those of the monsters in its area a blow of a body that fights monsters lands on: the nearest to it, as many as the skill
    /// reaches, of those the skill can hurt. The parts follow the targets.
    /// </summary>
    protected Entity[] Taken(Entity[] targets, List<byte> parts, int skill)
    {
        targets = Pick(targets, parts, _manager.AllowedPlaces(targets, _actions.GetPassiveType(skill)));

        return Pick(targets, parts, _manager.NearestPlaces(targets, skill, Position));
    }

    private static Entity[] Pick(Entity[] targets, List<byte> parts, int[]? places)
    {
        if (places is null)
        {
            return targets;
        }

        byte[] kept = [.. places.Select(i => parts[i])];

        parts.Clear();
        parts.AddRange(kept);

        return [.. places.Select(i => targets[i])];
    }

    /// <summary>
    /// The players a blow reaches by the way they stand: one that lies on the ground only when the event of the blow says so.
    /// </summary>
    private IReadOnlyList<Entity> Reachable(AttackTrigger trigger, IReadOnlyList<Entity> players)
    {
        var count = 0;

        for (var index = 0; index < players.Count; index++)
        {
            count += trigger.Reaches(_manager.IsLying(players[index])) ? 1 : 0;
        }

        if (count == players.Count)
        {
            return players;
        }

        var reached = new Entity[count];

        count = 0;

        for (var index = 0; index < players.Count; index++)
        {
            if (trigger.Reaches(_manager.IsLying(players[index])))
            {
                reached[count++] = players[index];
            }
        }

        return reached;
    }

    /// <summary>
    /// What the projectiles of the monster can run into.
    /// </summary>
    protected virtual void CollectFlightTargets(List<FlightTarget> targets)
    {
        _manager.AddPlayerTargets(targets);

        if (_manager.Helpers.HasTargets)
        {
            _manager.Helpers.AddFlightTargets(this, targets);
        }
    }

    /// <summary>
    /// Sets a projectile off in the direction the monster looks. A monster has no camera: whatever the event says about one, the
    /// shot goes the way the monster faces, turned and lowered by the angles of the event.
    /// </summary>
    private void Fire(int skill, AttackTrigger trigger)
    {
        if (trigger.Projectile is null)
        {
            return;
        }

        var right = new Vector3(AiMath.Direction(Yaw - 90f), 0f);
        var flight = ProjectileFlight.LaunchByFacing(trigger, Position, right, Yaw);

        _flights.Add(new Flight(flight, trigger, skill));

        // The clients fly the shots of a monster themselves; only one that follows its target is told.
        if (trigger.Projectile.IsGuided)
        {
            Broadcast(new SkillProjectileBroadcastResponse
            {
                Owner = Actor,
                Projectile = default(ProjectileShotValue) with
                {
                    Skill = skill,
                    Attack = (short)trigger.Id,
                    Position = flight.Position,
                    Direction = flight.Direction,
                    Right = right,
                    Yaw = Yaw,
                    Session = ++_shotSession
                }
            });
        }
    }

    private void Fly(float elapsed)
    {
        if (_flights.Count == 0)
        {
            return;
        }

        _flightTargets.Clear();
        CollectFlightTargets(_flightTargets);

        // In place: a projectile that is over leaves the list after the round.
        for (var index = 0; index < _flights.Count; index++)
        {
            var flight = _flights[index];

            _explosions.Clear();
            flight.Projectile.Advance(elapsed, _flightTargets, _explosions);

            foreach (var explosion in _explosions)
            {
                var area = new AttackArea(flight.Trigger, explosion.Position, Yaw);

                Strike(flight.Skill, flight.Trigger, area, explosion, flight.Trigger.Projectile is { TargetOnly: true });
            }
        }

        _flights.RemoveAll(static e => e.Projectile.IsOver);
    }

    // ---- Telling the clients ------------------------------------------------------------------

    private void SendMove(double now)
    {
        if (_destination is null)
        {
            return;
        }

        _lastMoveSent = now;
        _lastYawSent = Yaw;
        _stoppedAt = null;

        ShowWalk(true);

        Broadcast(WalkMessage());
    }

    /// <summary>
    /// The walk the monster is on, for a client that comes in while it walks: nothing when it stands or waits to set off.
    /// </summary>
    public MovementMoveBtResponse? CurrentWalk()
    {
        return _destination is null || _manager.Now < _holdUntil || _moveAfterHold ? null : WalkMessage();
    }

    private MovementMoveBtResponse WalkMessage()
    {
        // The client walks to the next point of the way; it hears of the next one when it gets there.
        var destination = _route.Count > 0 ? _route[0] : _destination.GetValueOrDefault();

        return new MovementMoveBtResponse
        {
            Actor = Actor,
            Map = _ecs.Get<WorldComponent>(Entity).Map,
            Pos = Position,
            Yaw = Yaw,
            TargetPosX = destination.X,
            TargetPosY = destination.Y,
            RunBit = (byte)(_run ? 1 : 0),
            Pitch = 0f,
            MoveSpeed = Speed,
            ChangeMotion = 0
        };
    }

    private void SendStop()
    {
        _lastYawSent = Yaw;
        _stoppedAt = Position;

        ShowWalk(false);

        Broadcast(new MovementStopBtResponse
        {
            Actor = Actor,
            MapId = _ecs.Get<WorldComponent>(Entity).Map,
            PosX = Position.X,
            PosY = Position.Y,
            PosZ = Position.Z,
            Yaw = Yaw,
            Pitch = 0f
        });
    }

    protected void Broadcast<T>(in T message) where T : OpenWorker.Hotspot.Messages.Abstractions.IResponseHotspotMessage
    {
        if (IsRevealed && !IsSilencedByReaction(in message))
        {
            _manager.BroadcastAround(Entity, in message);
        }
    }
}
