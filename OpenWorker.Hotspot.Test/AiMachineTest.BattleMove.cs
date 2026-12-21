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

    /// <summary>
    /// A battle move that finds no way leaves the monster in the place it held round its target, and no other place held.
    /// </summary>
    [TestMethod]
    public void BattleMoveThatFindsNoWayKeepsTheOldPlace()
    {
        var places = new TargetPlaces();
        var host = new Host { Player = Player(new Vector3(1000, 0, 0)), Places = places };
        var machine = Create(BattleMover(), host);
        var target = host.Player!.Value.Id;

        machine.Start();

        for (var elapsed = 0f; elapsed < 2f && host.Destination is null; elapsed += Step)
        {
            Run(machine, host, Step);
        }

        var held = machine.Place;

        Assert.AreNotEqual(TargetPlaces.None, held);

        host.NoWay = true;
        machine.Force(AiState.BattleMove);

        Assert.AreEqual(held, machine.Place);
        Assert.AreEqual(1, places.Holders(target, held));
        Assert.AreEqual(1, Enumerable.Range(0, TargetPlaces.Count).Sum(place => places.Holders(target, place)));
    }

    /// <summary>
    /// A monster that cannot move has found no way to nowhere: the battle moves it was told to make do not put it where its
    /// target could go.
    /// </summary>
    [TestMethod]
    public void BattleMovesOfAMonsterThatCannotMoveAreNotCountedAsWaysNotFound()
    {
        var host = new Host { Player = Player(Vector3.Zero), Position = new Vector3(900, 0, 0), Navigation = new HalfwayWall(true) };
        var machine = Create(BattleMover(), host);

        machine.Start();
        Run(machine, host, 0.5f);

        Assert.AreNotEqual(AiMachine.NoTarget, machine.TargetId);

        host.NoWay = true;
        host.IsAttacking = true;

        for (var count = 0; count < 3; count++)
        {
            machine.Force(AiState.BattleMove);
        }

        Assert.DoesNotContain("teleport", host.Log);

        host.IsAttacking = false;

        for (var count = 0; count < 3; count++)
        {
            machine.Force(AiState.BattleMove);
        }

        Assert.Contains("teleport", host.Log);
    }
}
