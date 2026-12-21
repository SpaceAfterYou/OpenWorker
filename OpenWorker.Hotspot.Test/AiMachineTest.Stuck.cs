using System.Numerics;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    /// <summary>
    /// A monster that runs from its target, through to the far side of it, for a second at a time, and stops once its moves add up
    /// to the limit.
    /// </summary>
    private static AiProfileBuilder Runner(int limit)
    {
        var builder = Fighter();

        builder.SetRunawayInfo(100, 999, 1f, 1f);
        builder.RegisterStateVars(AiState.Runaway, AiStateVariable.TargetDistance, 1500, 1500);
        builder.RegisterStateVars(AiState.Runaway, AiStateVariable.MoveDistance, 0, limit);
        builder.RegisterStateVars(AiState.Runaway, AiStateVariable.Angle, 0, 0);
        builder.RegisterStateFunctions(AiState.Runaway);

        return builder;
    }

    /// <summary>
    /// How long a runaway lasts, in seconds, or the whole time when it does not end, and how many runs the host was given.
    /// </summary>
    private static (float Lasted, int Runs) RunawayLasted(int limit, float seconds)
    {
        var host = new Host { Player = Player(Vector3.Zero), Position = new Vector3(900, 0, 0) };
        var machine = Create(Runner(limit), host);

        machine.Start();
        Run(machine, host, 0.5f);

        Assert.AreNotEqual(AiMachine.NoTarget, machine.TargetId);

        var runs = host.Log.Count(e => e == "run");
        var began = host.Age;

        machine.Force(AiState.Runaway);

        while (host.Age - began < seconds && machine.State == AiState.Runaway)
        {
            Run(machine, host, Step);
        }

        return (host.Age - began, host.Log.Count(e => e == "run") - runs);
    }

    /// <summary>
    /// A runaway whose time is over ends when its moves have added up to the limit of the state; short of that it runs again
    /// while the target is near, once for each second.
    /// </summary>
    [TestMethod]
    public void ARunawayEndsWhenItsMovesAddUpToTheLimit()
    {
        var (lasted, runs) = RunawayLasted(limit: 600, seconds: 5f);

        Assert.IsGreaterThan(2f, lasted);
        Assert.IsLessThan(3f, lasted);
        Assert.IsGreaterThanOrEqualTo(2, runs);
        Assert.IsLessThanOrEqualTo(3, runs);
        Assert.IsGreaterThanOrEqualTo(5f, RunawayLasted(limit: 5000, seconds: 5f).Lasted);
    }

    /// <summary>
    /// A monster that goes to its place round the target and has begun to move, and then stands blocked, uses its skill from
    /// where it stands. One that has not begun to move is held by its body for a turn or a pause, and does not.
    /// </summary>
    [TestMethod]
    public void AnApproachThatGetsNowhereUsesTheSkillWhereTheMonsterStands()
    {
        var blocked = new Host { Player = Player(Vector3.Zero), Position = new Vector3(3000, 0, 0) };
        var held = new Host { Player = Player(Vector3.Zero), Position = new Vector3(3000, 0, 0), Speed = 0f };
        var blockedMachine = Create(Fighter(), blocked);
        var heldMachine = Create(Fighter(), held);

        foreach (var (machine, host) in new[] { (blockedMachine, blocked), (heldMachine, held) })
        {
            host.Skills[0] = Skill(11, max: 150);

            machine.Start();
            machine.OnDamaged(new AiHit(1000, 50f, 30));
            Run(machine, host, 2f);
        }

        Assert.IsGreaterThan(1500f, Vector3.Distance(blocked.Position, Vector3.Zero));
        Assert.IsEmpty(blocked.Used);

        blocked.Speed = 0f;

        for (var elapsed = 0f; elapsed < 2f && blocked.Used.Count == 0; elapsed += Step)
        {
            Run(blockedMachine, blocked, Step);
        }

        Assert.IsNotEmpty(blocked.Used);
        Assert.IsNull(blocked.Destination, "The walk stopped when the skill began.");
        Assert.IsGreaterThan(1500f, Vector3.Distance(blocked.Position, Vector3.Zero));

        Run(heldMachine, held, 2f);

        Assert.IsEmpty(held.Used);
    }
}
