using OpenWorker.Batch.Actions;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Npcs;
using OpenWorker.Hotspot;
using OpenWorker.Navigation;

namespace OpenWorker.Lua.Ai;

/// <summary>
/// What every maze needs to give its monsters a mind. Everything in it is shared and does not change.
/// </summary>
public sealed class CreatureServices(AiScriptLoader scripts, MonsterBehaviorTables behaviors, SkillActionProvider actions, SimulationClock clock, NavMeshProvider meshes,
    PlayerGauges? gauges = null, PlayerStatsService? stats = null, EnduranceWear? wear = null, PartyRevision? revision = null, SkillAggro? aggro = null, GameModes? modes = null,
    AkashicCalls? akashic = null, SkillChains? chains = null, MonsterPartRules? parts = null, NpcCatalog? npcs = null, OptionEffects? options = null,
    MazeRevival? revival = null)
{
    /// <summary>
    /// Which mazes let the fallen get up. A maze without it lets everybody.
    /// </summary>
    public MazeRevival? Revival { get; } = revival;

    /// <summary>
    /// What the options of the gear of the players do: the effects they put on a player end with the clock or with the maze. A maze
    /// without it leaves them as they are.
    /// </summary>
    public OptionEffects? Options { get; } = options;

    /// <summary>
    /// The cards the players have called from their akashic records, which their akashic skill brings into the fight. A maze
    /// without it brings no card in.
    /// </summary>
    public AkashicCalls? Akashic { get; } = akashic;

    /// <summary>
    /// Steps every maze of the server, its monsters with it, and runs what the mazes wait for.
    /// </summary>
    public SimulationClock Clock { get; } = clock;

    public AiScriptLoader Scripts { get; } = scripts;
    public MonsterBehaviorTables Behaviors { get; } = behaviors;
    public SkillActionProvider Actions { get; } = actions;
    public NavMeshProvider Meshes { get; } = meshes;

    /// <summary>
    /// The soul gauge and the stamina of the players: they fill as the maze steps, hits fill the soul gauge, a revival fills
    /// both. A maze without it keeps no gauges.
    /// </summary>
    public PlayerGauges? Gauges { get; } = gauges;

    /// <summary>
    /// Tells a player its stats when its buffs change them, and keeps its life and gauges to their sizes. A maze without it
    /// tells the player the stats its buffs change by itself.
    /// </summary>
    public PlayerStatsService? Stats { get; } = stats;

    /// <summary>
    /// Wears the gear of the players as they hit, are hit and fall. A maze without it wears nothing.
    /// </summary>
    public EnduranceWear? Wear { get; } = wear;

    /// <summary>
    /// How much stronger the monsters are for a party. A maze without it leaves them as their own tables make them.
    /// </summary>
    public PartyRevision? Revision { get; } = revision;

    /// <summary>
    /// How much a blow angers a monster. A maze without it counts the damage alone.
    /// </summary>
    public SkillAggro? Aggro { get; } = aggro;

    /// <summary>
    /// The combos of the monsters. A maze without it has the monsters make none.
    /// </summary>
    public SkillChains? Chains { get; } = chains;

    /// <summary>
    /// The game modes a script can start. A maze without it starts none.
    /// </summary>
    public GameModes? Modes { get; } = modes;

    /// <summary>
    /// The parts of the monsters that blows break off. A maze without it gives no monster a part.
    /// </summary>
    public MonsterPartRules? Parts { get; } = parts;

    /// <summary>
    /// The rows of the townsfolk, which name the action file each plays its animations from. A maze without it plays none.
    /// </summary>
    public NpcCatalog? Npcs { get; } = npcs;
}
