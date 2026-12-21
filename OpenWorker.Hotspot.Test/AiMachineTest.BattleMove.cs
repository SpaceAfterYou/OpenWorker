using System.Numerics;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    /// <summary>
    /// A monster that comes at its target only by battle moves, one way round it.
    /// </summary>
    private static AiProfileBuilder BattleMover()
    {
        var builder = Fighter();

        builder.RegisterStateVars(AiState.SelectAction, AiStateVariable.NextState, (int)AiState.BattleMove, 100);
        builder.RegisterStateVars(AiState.SelectAction, AiStateVariable.NextState, (int)AiState.Attack, 0);
        builder.RegisterStateVars(AiState.BattleMove, AiStateVariable.TargetDistance, 300, 300);
        builder.RegisterStateVars(AiState.BattleMove, AiStateVariable.Angle, 0, 0);
        builder.RegisterStateFunctions(AiState.BattleMove);

        return builder;
    }

    /// <summary>
    /// How long the first battle move of a monster lasts, in seconds, or the whole time when it does not end.
    /// </summary>
    private static float FirstBattleMoveLasted(float speed, float seconds)
    {
        var host = new Host { Player = Player(new Vector3(1000, 0, 0)), Speed = speed };
        var machine = Create(BattleMover(), host);
        var entered = new List<(AiState State, float Age)>();

        machine.StateChanged += (_, state) => entered.Add((state, host.Age));
        machine.Start();
        Run(machine, host, seconds);

        var begin = entered.FindIndex(e => e.State == AiState.BattleMove);

        Assert.IsGreaterThanOrEqualTo(0, begin);

        var end = entered.FindIndex(begin, e => e.State != AiState.BattleMove);

        return (end < 0 ? host.Age : entered[end].Age) - entered[begin].Age;
    }

    /// <summary>
    /// A battle move that has come no farther than ten in half a second stands blocked and ends, and one that goes on does not.
    /// </summary>
    [TestMethod]
    public void BattleMoveThatGetsNowhereEndsInHalfASecond()
    {
        var blocked = FirstBattleMoveLasted(speed: 0f, seconds: 3f);

        Assert.IsGreaterThan(0.5f, blocked);
        Assert.IsLessThan(0.8f, blocked);
        Assert.IsGreaterThan(2.5f, FirstBattleMoveLasted(speed: 100f, seconds: 3f));
    }
}
