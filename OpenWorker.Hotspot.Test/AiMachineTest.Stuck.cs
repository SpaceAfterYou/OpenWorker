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
    /// How long a runaway lasts, in seconds, or the whole time when it does not end.
    /// </summary>
    private static float RunawayLasted(int limit, float seconds)
    {
        var host = new Host { Player = Player(Vector3.Zero), Position = new Vector3(900, 0, 0) };
        var machine = Create(Runner(limit), host);

        machine.Start();
        Run(machine, host, 0.5f);

        Assert.AreNotEqual(AiMachine.NoTarget, machine.TargetId);

        machine.Force(AiState.Runaway);

        var began = host.Age;

        while (host.Age - began < seconds && machine.State == AiState.Runaway)
        {
            Run(machine, host, Step);
        }

        return host.Age - began;
    }

    /// <summary>
    /// A runaway whose time is over ends when its moves have added up to the limit of the state; short of that it runs on while
    /// the target is near.
    /// </summary>
    [TestMethod]
    public void ARunawayEndsWhenItsMovesAddUpToTheLimit()
    {
        var limited = RunawayLasted(limit: 600, seconds: 5f);

        Assert.IsGreaterThan(2f, limited);
        Assert.IsLessThan(3f, limited);
        Assert.IsGreaterThanOrEqualTo(5f, RunawayLasted(limit: 5000, seconds: 5f));
    }
}
