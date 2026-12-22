using Arch.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Modules.World.Responses;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Buffs;
using OpenWorker.Lua.Helpers;
using OpenWorker.Navigation;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    private readonly World ecs;
    private readonly VBatchFile batch;
    private readonly CombatTables tables;

    public LuaCreatureManager(World ecs, VBatchFile batch, CombatTables tables, CreatureServices? services = null, ILogger? logger = null, NavMesh? mesh = null)
    {
        this.ecs = ecs;
        this.batch = batch;
        this.tables = tables;

        Services = services;
        Navigation = mesh is null ? OpenNavigation.Instance : new NavMeshNavigation(mesh, batch);
        Vitals = new PlayerVitals(ecs, tables, () => Time);
        Logger = logger ?? NullLogger.Instance;
        Helpers = new HelperSquad(ecs, this, tables);
    }

    /// <summary>
    /// The helpers the players have called into the maze.
    /// </summary>
    public HelperSquad Helpers { get; }

    /// <summary>
    /// A new actor of the maze: a helper is one too.
    /// </summary>
    internal int NextActor() => Offset++;

    /// <summary>
    /// Every creature of the maze, the townsfolk with the monsters.
    /// </summary>
    internal IReadOnlyList<Entity> Living => Creatures;

    /// <summary>
    /// The clients have been shown the creature: it is not waiting for its delay.
    /// </summary>
    internal bool IsSeen(Entity creature) => !Unseen.Contains(creature);

    internal CreatureServices? Services { get; }

    /// <summary>
    /// Where the creatures that appear later wait, the group of the maze that owns them. Without one they appear at once.
    /// </summary>
    public ScheduleGroup? Schedule { get; set; }

    /// <summary>
    /// The clock that steps the maze; the game time of the monsters is read from it.
    /// </summary>
    public SimulationClock? Clock { get; set; }

    internal ILogger Logger { get; }

    /// <summary>
    /// How much life the players of the maze have and who can be hurt.
    /// </summary>
    public PlayerVitals Vitals { get; }

    /// <summary>
    /// The buffs of the players and monsters of the maze; none in a maze made without them.
    /// </summary>
    public MazeBuffs? Buffs { get; internal set; }

    /// <summary>
    /// Where a monster can walk.
    /// </summary>
    public INavigation Navigation { get; set; }

    /// <summary>
    /// A gate has been opened or closed, which opens or closes the way for the monsters.
    /// </summary>
    public void SetGate(int gate, bool open)
    {
        (Navigation as NavMeshNavigation)?.SetGate(gate, open);
    }

    /// <summary>
    /// The dice of the maze's monsters: their minds, blows and reactions.
    /// </summary>
    internal Random Random { get; init; } = new();

    /// <summary>
    /// The game time: the time of the maze's clock, or the steps added up for a manager no clock steps.
    /// </summary>
    internal TimeSpan Time => Clock?.Time ?? _stepped;

    /// <summary>
    /// <see cref="Time"/> in seconds.
    /// </summary>
    internal double Now => Time.TotalSeconds;

    private TimeSpan _stepped;
    private int Offset { get; set; } = 1;
    private HashSet<int> SpawnedBoxes { get; } = [];
    private HashSet<Entity> Scenery { get; } = [];
    private bool Closed { get; set; }

    private List<Entity> Creatures { get; } = [];
    private List<Entity> Players { get; } = [];

    /// <summary>
    /// The players a monster holds in a grab: no other monster takes them.
    /// </summary>
    private HashSet<Entity> Grabbed { get; } = [];

    /// <summary>
    /// Creatures that wait for their delay before the clients see them.
    /// </summary>
    private HashSet<Entity> Unseen { get; } = [];

    /// <summary>
    /// Monsters a command keeps where they were brought in: their armor comes back, but they never walk or attack.
    /// </summary>
    private HashSet<Entity> Still { get; } = [];

    /// <summary>
    /// Monsters a command told to play a skill: their bodies go on (the skill, its traps, their reactions), their minds no more.
    /// </summary>
    private HashSet<Entity> Puppets { get; } = [];
    private Dictionary<Entity, MonsterBody> Bodies { get; } = [];

    /// <summary>
    /// The bodies in the order they think, walked in place by <see cref="Step"/>.
    /// </summary>
    private StepList<MonsterBody> Minds { get; } = new();

    /// <summary>
    /// Bodies of monsters that are gone, kept to give a mind to the next monster of the same script.
    /// </summary>
    private Dictionary<AiProfile, Stack<MonsterBody>> SpareBodies { get; } = new(ReferenceEqualityComparer.Instance);

    private Dictionary<Entity, DefenseType> Defenses { get; } = [];

    /// <summary>
    /// The places around their targets the monsters of the maze have taken.
    /// </summary>
    public TargetPlaces Places { get; } = new();

    private Dictionary<int, SectorKillProgress> KillProgress { get; } = [];

    /// <summary>
    /// How many members the party of the maze has, which decides how strong its monsters are. A maze of one player counts one.
    /// </summary>
    public int PartyCount { get; private set; } = 1;

    /// <summary>
    /// The kinds of monster that take their level, status row and life from the server's own monster table when the server has
    /// it: the townsman a maze escorts.
    /// </summary>
    private readonly HashSet<int> _serverStats = [];

    /// <summary>
    /// What the animation of its skill makes of the defense of a player at this moment; the maze, which plays the skills, says.
    /// </summary>
    public Func<Entity, DefenseType>? PlayerFrames { get; set; }

    /// <summary>
    /// Whether the monsters are held where they are: the maze plays a cutscene, and they do nothing until it is over.
    /// </summary>
    public Func<bool>? MonstersHeld { get; set; }

    public void Remove(Entity creature)
    {
        if (ecs.Get<ActorComponent>(creature).Type == ActorType.Monster && ecs.Get<MonsterCombatComponent>(creature).HoldsSector)
        {
            GetKillProgress(ecs.Get<NonPlayableCreatureComponent>(creature).Sector).Removed();
        }

        if (Bodies.Remove(creature, out var body))
        {
            body.Machine.LeavePlace();
            Retire(body);
        }

        Defenses.Remove(creature);
        Traces.Remove(creature);
        ForgetParts(creature);
        Summoners.Remove(creature);
        Creatures.Remove(creature);
        Sight?.Remove(creature);
        Crossed.Remove(creature);
        Scenery.Remove(creature);
        Unseen.Remove(creature);
        Still.Remove(creature);
        Puppets.Remove(creature);
        Buffs?.Forget(creature);

        ecs.Destroy(creature);
    }

    public void Close()
    {
        Closed = true;

        foreach (var creature in Creatures)
        {
            if (ecs.IsAlive(creature))
            {
                ecs.Destroy(creature);
            }
        }

        Creatures.Clear();
        Scenery.Clear();
        Bodies.Clear();
        Minds.Clear();
        SpareBodies.Clear();
        Defenses.Clear();
        Summoners.Clear();
        Traces.Clear();
        Players.Clear();
        AllyStrikes.Clear();
        Sight?.Clear();
        Crossed.Clear();
        Unseen.Clear();
        Still.Clear();
        Puppets.Clear();
        Helpers.Clear();
    }
}
