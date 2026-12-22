using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// The mind of one monster: a machine of states that a script describes. It thinks every <see cref="AiProfile.CheckTime"/>
/// seconds, looks at the transitions of its state and takes the first one whose conditions hold.
/// </summary>
public sealed partial class AiMachine
{
    public const int NoTarget = -1;

    private const int HistorySize = 16;
    private const int MaxNesting = 8;
    private const float SkillGiveUpTime = 30f;
    private const float RootedGiveUpTime = 5f;
    private const float ReturnGiveUpTime = 30f;
    private const float RangeSlack = 30f;
    private const float DefaultSkillAngle = 45f;

    /// <summary>
    /// A target this much beyond the monster's own body is close against it: any way it looks, it may start a skill on it.
    /// </summary>
    private const float LookSlack = 10f;
    private const float RetargetPause = 0.2f;
    private const float ApproachLook = 0.1f;

    /// <summary>
    /// A monster this near its place around the target does not walk to it.
    /// </summary>
    private const float PlaceReached = 30f;

    /// <summary>
    /// A place around the target is not nearer the target than this, unless both bodies need more.
    /// </summary>
    private const float PlaceNearest = 100f;

    /// <summary>
    /// A place of the approach that has moved less than this is the same place: the way to it is not looked for again.
    /// </summary>
    private const float PlaceMoved = 1f;

    /// <summary>
    /// A way not found this many times in a row puts the monster where it can fight, or home.
    /// </summary>
    private const int FailedWaysBeforeWarp = 3;

    /// <summary>
    /// How long a monster that waits or wanders may stand where there is no floor before it is put home, in seconds.
    /// </summary>
    private const float NoFloorWarp = 5f;
    private const float ReturnArrival = 50f;
    private const int RandomRange = 10000;
    private const float AggroPerSighting = 1f;

    private readonly AiProfile _profile;
    private readonly IAiHost _host;
    private readonly Random _random;
    private readonly List<AiState> _history = [];
    private readonly Dictionary<AiTransition, TransitionTimers> _timers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<AiCondition, double> _rolled = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, Aggro> _aggro = [];
    private readonly Dictionary<AiState, double> _stateEnded = [];
    private readonly Dictionary<int, double> _cooldowns = [];
    private readonly int[] _skillOrder = new int[AiProfile.SkillSlots];
    private readonly Dictionary<AiState, List<AiTransition>> _ordered = [];

    private double _now;
    private double _globalCooldownEnd;
    private AiState _state;
    private float _sinceCheck;
    private float _stateTime;
    private float _lifeTime = -1f;
    private float _activeTime;
    private float _searchTime;
    private float _retargetTime;
    private float _repathTime;
    private float _aggroTime;
    private float _lastSkillTime = -1f;
    private float _lastDamageTime = -1f;
    private int _statePreviousHealth;
    private int _preSkillDamageCount;
    private int _hitCount;
    private int _previousRandom = 1;
    private int _targetId = NoTarget;
    private int _nesting;
    private int _runawayCount;
    private static readonly AiStateSettings NoSettings = new();

    private AiStateSettings _settings = NoSettings;
    private Vector3 _moveStart;
    private float _actionEnd;

    private AiSkill? _skill;
    private int _skillSlot = -1;
    private int _skillGroup = -1;
    private bool _skillStarted;
    private bool _aggroChanged;
    private bool _gazing;

    public AiMachine(AiProfile profile, IAiHost host, Random? random = null)
    {
        _profile = profile;
        _host = host;
        _random = random ?? Random.Shared;
    }

    public AiState State => _state;

    /// <summary>
    /// The monster has left a state for another: the old state and the new one.
    /// </summary>
    public event Action<AiState, AiState>? StateChanged;

    public int TargetId => _targetId;

    public AiProfile Profile => _profile;

    /// <summary>
    /// How far the monster sights an enemy: what its script says, widened by the spawn box, and never less than the sight of
    /// the monster it replaces. A box only widens: a ratio of one or less changes nothing.
    /// </summary>
    public float SightDistance => Math.Max(_profile.SightDistance * (_host.SightRatio > 1f ? _host.SightRatio : 1f), _host.SightFloor);

    /// <summary>
    /// The number the state has been told to take: the skill slot or the group the monster uses right now.
    /// </summary>
    public int SelectedSkillSlot => _skillSlot;

    /// <summary>
    /// How much each enemy has done to anger the monster.
    /// </summary>
    public IEnumerable<KeyValuePair<int, float>> AggroList => _aggro.Select(e => new KeyValuePair<int, float>(e.Key, e.Value.Value));

    private sealed class TransitionTimers
    {
        public float Timer;
        public float Attack;
        public float Move;
    }

    private sealed class Aggro
    {
        public float Value;
        public double Time;
    }

    /// <summary>
    /// The machine takes a new monster of the same script: it forgets everything it knew of the one before, as a new machine
    /// would, and keeps only what it has made for the script.
    /// </summary>
    public void Reset()
    {
        _history.Clear();

        foreach (var timers in _timers.Values)
        {
            timers.Timer = 0f;
            timers.Attack = 0f;
            timers.Move = 0f;
        }

        _rolled.Clear();
        _aggro.Clear();
        _stateEnded.Clear();
        _cooldowns.Clear();
        Array.Clear(_skillOrder);
        _ordered.Clear();

        _now = 0;
        _globalCooldownEnd = 0;
        _state = AiState.None;
        _sinceCheck = 0f;
        _stateTime = 0f;
        _lifeTime = -1f;
        _activeTime = 0f;
        _searchTime = 0f;
        _retargetTime = 0f;
        _repathTime = 0f;
        _aggroTime = 0f;
        _lastSkillTime = -1f;
        _lastDamageTime = -1f;
        _statePreviousHealth = 0;
        _preSkillDamageCount = 0;
        _hitCount = 0;
        _previousRandom = 1;
        _targetId = NoTarget;
        _nesting = 0;
        _runawayCount = 0;
        _settings = NoSettings;
        _moveStart = default;
        _actionEnd = 0f;
        _skill = null;
        _skillSlot = -1;
        _skillGroup = -1;
        _skillStarted = false;
        _aggroChanged = false;
        _gazing = false;

        ResetApproach();
        ResetRunaway();
        ResetDamage();
        ResetFollower();
        ResetFuzzy();
        ResetPatrol();
    }

    /// <summary>
    /// The monster has just come to life.
    /// </summary>
    public void Start(AiState initial = AiState.Wait)
    {
        _state = initial;
        _history.Clear();
        _history.Add(initial);
        _statePreviousHealth = _host.Health;

        if (_profile.States.Contains(initial))
        {
            BeginState();
            Enter(initial);
        }
        else
        {
            BeginState();
        }
    }

    /// <summary>
    /// Moves the monster on by a time.
    /// </summary>
    public void Update(float elapsed)
    {
        if (_host.IsDead)
        {
            LeavePlace();
        }

        if (_state == AiState.None || _host.IsDead || elapsed <= 0f)
        {
            return;
        }

        _now += elapsed;
        _sinceCheck += elapsed;
        _stateTime += elapsed;
        _activeTime += elapsed;
        _fuzzyTime += elapsed;

        if (_host.CanAttack || _host.CanMove)
        {
            var transitions = _profile.GetTransitions(_state);

            for (var index = 0; index < transitions.Count; index++)
            {
                var timers = TimersOf(transitions[index]);

                if (_host.CanAttack)
                {
                    timers.Attack += elapsed;
                }

                if (_host.CanMove)
                {
                    timers.Move += elapsed;
                }
            }
        }

        if (_lastSkillTime >= 0f)
        {
            _lastSkillTime += elapsed;
        }

        if (_lastDamageTime >= 0f)
        {
            _lastDamageTime += elapsed;
        }

        _aggroTime += elapsed;
        _retargetTime += elapsed;
        _repathTime += elapsed;

        TrackTravel();
        StepEscape(elapsed);

        if (_aggroChanged && _aggroTime >= _profile.AggroCheckTime)
        {
            _aggroTime = 0f;
            ChooseEnemyByHate();
        }

        if (_sinceCheck > _profile.CheckTime)
        {
            var elapsedSinceCheck = _sinceCheck;
            var changed = Evaluate(elapsedSinceCheck);

            _sinceCheck = 0f;

            if (changed)
            {
                BeginState();
            }
            else
            {
                CheckLifeTime();
            }
        }
        else
        {
            CheckLifeTime();
        }
    }

    /// <summary>
    /// The monster is made to take a state, as a script does it.
    /// </summary>
    public void Force(AiState state)
    {
        ChangeState(state);
    }

    public void ForgetTarget()
    {
        ClearTarget();
    }

    // ---- States -------------------------------------------------------------------------------

    private void OnEntered(AiState state)
    {
        switch (state)
        {
            case AiState.Wait:
                StartWait();
                break;

            case AiState.Patrol:
                StartPatrol();
                break;

            case AiState.SelectAction:
                StartSelectAction();
                break;

            case AiState.BattleMove:
                StartBattleMove();
                break;

            case AiState.Gaze:
                StartGaze();
                break;

            case AiState.Move:
                StartMove();
                break;

            case AiState.Attack:
                if (!IsFarFromOwner(true, false))
                {
                    OrderAttacks();
                }

                break;

            case >= AiState.AttackSkill1 and <= AiState.AttackSkill10:
                StartAttackSkill(state - AiState.AttackSkill1);
                break;

            case >= AiState.CommonAction1 and <= AiState.CommonAction10:
                StartCommonAction(state - AiState.CommonAction1);
                break;

            case AiState.Return:
                StartReturn();
                break;

            case AiState.Suicide:
                _host.Die();
                break;

            case AiState.Runaway:
                StartRunaway();
                break;

            case AiState.Recovery:
                StartRecovery();
                break;

            case AiState.TraceMove:
                StartTraceMove();
                break;
        }
    }

    private void Tick(AiState state, float elapsed)
    {
        switch (state)
        {
            case AiState.Wait:
                CheckFloor(elapsed);
                UpdateWait(elapsed);
                break;

            case AiState.Patrol when FiresPatrolSkill():
                break;

            case AiState.Patrol when _host.IsStatic:
                CheckFloor(elapsed);
                LookAround(elapsed);
                break;

            case AiState.Patrol when _host.Route is { Stop: not null } route:
                CheckFloor(elapsed);
                UpdateRoute(route, elapsed);
                break;

            case AiState.Patrol when _host.WayPoint is { } point:
                CheckFloor(elapsed);
                UpdateWay(point, elapsed);
                break;

            case AiState.Patrol:
                CheckFloor(elapsed);
                UpdateWalk(elapsed);
                break;

            case AiState.BattleMove:
                UpdateBattleMove(elapsed);
                break;

            case AiState.Gaze:
                UpdateGaze();
                break;

            case AiState.Runaway:
                UpdateRunaway(elapsed);
                break;

            case AiState.SelectAction:
                UpdateSelectAction(elapsed);
                break;

            case AiState.Move:
                UpdateMove();
                break;

            case >= AiState.AttackSkill1 and <= AiState.AttackSkill10:
                UpdateAttackSkill(elapsed);
                break;

            case >= AiState.CommonAction1 and <= AiState.CommonAction10:
                UpdateCommonAction();
                break;

            case AiState.Return:
                UpdateReturn();
                break;

            case AiState.Recovery:
                UpdateRecovery(elapsed);
                break;

            case AiState.TraceMove:
                UpdateFollowing();
                break;
        }
    }

    private int RandomBetween(int low, int high)
    {
        return low >= high ? low : _random.Next(low, high + 1);
    }

    private float RandomBetween(float low, float high)
    {
        return low >= high ? low : low + (float)_random.NextDouble() * (high - low);
    }
}
