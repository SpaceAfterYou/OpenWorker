using System.Collections.ObjectModel;
using Arch.Core;
using Lua;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Batch;
using OpenWorker.Batch.Actions;
using OpenWorker.Batch.Extensions;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Ai;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Helpers;
using OpenWorker.Hotspot.Modules.Helpers.Types;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot;
using OpenWorker.Lua;
using OpenWorker.Lua.Ai;
using OpenWorker.Lua.Managers;
using OpenWorker.Navigation;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Benchmarks;

/// <summary>
/// One step of the simulation of a maze with <see cref="Monsters"/> monsters that think, <see cref="Timers"/> timers
/// of its script counting and as many actions waiting on the clock: what the world loop does every 50 ms for one maze. The monsters stand round a player who
/// cannot die, so they see him, walk and fight. It reads the client data: OPENWORKER_TEST_RES (tables),
/// OPENWORKER_TEST_AI (monster scripts) and OPENWORKER_BENCH_BATCH (a map, M04_RSQUARE_EP_01.vbatch by default from the
/// stand data).
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1001 // BenchmarkDotNet derives from the class and calls the cleanup, which disposes the clock.
public class MazeStepBenchmark
#pragma warning restore CA1001
{
    [Params(10, 100)]
    public int Monsters { get; set; }

    [Params(0, 100)]
    public int Timers { get; set; }

    /// <summary>
    /// Whether every monster and the player carry a buff that ticks (the tutorial's, which lasts and acts every half second).
    /// </summary>
    [Params(false, true)]
    public bool Buffs { get; set; }

    private const int TickingBuff = 10000;

    /// <summary>
    /// Helpers the player has called into the maze: none, or as many as a player alone may have.
    /// </summary>
    [Params(0, 3)]
    public int Helpers { get; set; }

    /// <summary>
    /// A clock that only moves when the benchmark moves it, so every tick is a whole period of game time.
    /// </summary>
    private sealed class SteppedTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return _ticks;
        }

        public void Advance(TimeSpan by)
        {
            _ticks += by.Ticks;
        }
    }

    private readonly SteppedTime _time = new();
    private World _world = null!;
    private SimulationClock _clock = null!;
    private LuaMaze _maze = null!;
    private ServerSessionComponent _session;

    [GlobalSetup]
    public void Setup()
    {
        var tables = Environment.GetEnvironmentVariable("OPENWORKER_TEST_RES") ?? throw new InvalidOperationException("OPENWORKER_TEST_RES is not set.");
        var scripts = Environment.GetEnvironmentVariable("OPENWORKER_TEST_AI") ?? throw new InvalidOperationException("OPENWORKER_TEST_AI is not set.");
        var map = Environment.GetEnvironmentVariable("OPENWORKER_BENCH_BATCH")
            ?? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache/openworker/stand/client_batch/M04_RSQUARE_EP_01.vbatch");

        var monsters = Load<MonsterRow>(tables, "tb_Monster");
        var skills = Load<SkillRow>(tables, "tb_Skill");
        var statuses = Load<StatusRow>(tables, "tb_Status");
        var combat = new CombatTables(monsters, statuses, skills, Load<CharacterInfoRow>(tables, "tb_Character_Info"));
        var behaviors = new MonsterBehaviorTables(monsters, skills, Load<FactionRow>(tables, "tb_Faction"));
        var loader = new AiScriptLoader(NullLogger<AiScriptLoader>.Instance, scripts);
        var batch = VBatchFile.CreateFromPath(map);

        _world = World.Create();
        _clock = new SimulationClock(new WorldLoop(NullLogger<WorldLoop>.Instance), NullLogger<SimulationClock>.Instance, time: _time);

        // The gauges of the player fill with the steps, as on the server.
        var services = new CreatureServices(loader, behaviors, new SkillActionProvider(skills, NullLogger<SkillActionProvider>.Instance), _clock, new NavMeshProvider(),
            new PlayerGauges(_world, combat));

        // A box that shows its monsters at once, all of which think.
        var box = batch.EventBox.MonsterSpawns.First(e =>
            e.CreationCondition == CreationConditionType.Immediate &&
            e.MonsterList.Any(m => m.Id != 0) &&
            e.MonsterList.Where(m => m.Id != 0).All(m => m.Type == MonsterSpawnType.Monster && Thinks(services, m.Id)));

        _session = new ServerSessionComponent(Stream.Null);
        var creatures = new LuaCreatureManager(_world, batch, combat, services, NullLogger.Instance);
        var player = Player(box.GetPosition());

        _maze = new LuaMaze(
            LuaState.Create(),
            _world,
            player,
            creatures,
            new BuffManager(Buffs ? Load<BuffRow>(tables, "tb_Buff") : new ReadOnlyCollection<BuffRow>([])),
            null!,
            batch,
            new ReadOnlyCollection<InteractionObjectRow>([]).IndexBy(e => e.Id),
            services.Actions,
            combat,
            default,
            null!,
            _clock,
            NullLogger<LuaMaze>.Instance);

        creatures.Attach(player);

        _maze.TryStart();
        _maze.MarkLoaded(player);
        services.Gauges!.Fill(player);

        while (creatures.FindMonsters((_, _) => true).Length < Monsters)
        {
            creatures.Create(box.Id);
        }

        if (Buffs)
        {
            _maze.Buffs.Give(player, TickingBuff, player);

            foreach (var monster in creatures.FindMonsters((_, _) => true))
            {
                _maze.Buffs.Give(monster, TickingBuff, player);
            }
        }

        // The helpers of the player fight beside it, at its level.
        int[] called = [10105166, 10105162, 10105221];
        var stats = new HelperStats(HelperCatalog.From(called), monsters, statuses);

        foreach (var helper in called.Take(Helpers))
        {
            _maze.SummonHelper(player, stats.Combat(helper, 30, []), new HelperValue { Helper = helper, Summoned = true });
        }

        for (var timer = 0; timer < Timers; timer++)
        {
            // Long enough that none runs out while it is measured: a timer of the script, and an action of the maze.
            _maze.AddTimer(timer, 1_000_000f);
            _maze.SetNpcRotation(timer, 0f, 0);
        }

        // The monsters come to life and the timers start before the measured steps.
        for (var step = 0; step < 20; step++)
        {
            Step();
        }
    }

    private static bool Thinks(CreatureServices services, int monster)
    {
        return services.Behaviors.Get(monster) is { } behavior && !ReferenceEquals(services.Scripts.Get(behavior.AiScript), AiProfile.Empty);
    }

    private Entity Player(System.Numerics.Vector3 position)
    {
        var player = _world.Create();
        var life = new AbilityComponentEntry { Current = int.MaxValue / 2, Max = int.MaxValue / 2 };

        _world.Add(player, new ActorComponent { Identifier = 1_000_000, Type = ActorType.User });
        _world.Add(player, new WorldComponent { Location = 0, Position = position, Rotation = 0f, Jump = 0 });
        _world.Add(player, new PersonInfoComponent { Name = "bench", Hero = Hero.Haru });
        _world.Add(player, new AbilityComponent
        {
            Health = life,
            SoulGain = life,
            SoulVapor = life,
            Stamina = life,
            SuperArmor = life,
            Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f }
        });
        _world.Add(player, _session);
        _world.Add(player, new GaugeComponent());

        return player;
    }

    /// <summary>
    /// What the maze server does in 50 ms for this maze: the clock moves one period and ticks, which runs what is due
    /// (nothing here) and steps the maze: its timers, then its monsters.
    /// </summary>
    [Benchmark]
    public void Step()
    {
        _time.Advance(SimulationClock.Period);
        _clock.Tick();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _maze.Close();
        _session.Disconnect();

        World.Destroy(_world);

        _clock.Dispose();
    }

    private static ReadOnlyCollection<T> Load<T>(string folder, string table) where T : struct
    {
        using var reader = new BinaryReader(File.OpenRead(Path.Join(folder, $"{table}.res")));

        var rows = new T[reader.ReadInt32()];

        for (var index = 0; index < rows.Length; index++)
        {
            rows[index] = (T)Activator.CreateInstance(typeof(T), reader)!;
        }

        return new ReadOnlyCollection<T>(rows);
    }
}
