using System.Numerics;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    private static AiProfileBuilder Watcher(bool seeks, float delay = 0.1f)
    {
        var builder = new AiProfileBuilder();

        builder.SetAiCheckTime(0.1f);
        builder.SetFindEnemyInfo(seeks, delay, 1000f);
        builder.RegisterStateVars(AiState.Patrol, AiStateVariable.MoveDistance, 100, 500);
        builder.RegisterStateFunctions(AiState.Wait);
        builder.RegisterStateFunctions(AiState.Patrol);
        builder.RegisterStateFunctions(AiState.SelectAction);

        return builder;
    }

    /// <summary>
    /// A spawn box that says "static" keeps the monster where it stands in its patrol, and the monster keeps looking around.
    /// </summary>
    [TestMethod]
    public void AStaticMonsterInItsPatrolStaysAndLooksAround()
    {
        var wandering = new Host { Player = Player(new Vector3(5000, 0, 0)) };
        var standing = new Host { Player = Player(new Vector3(5000, 0, 0)), IsStatic = true };
        var free = Create(Watcher(false), wandering);
        var fixedOne = Create(Watcher(false), standing);

        free.Start(AiState.Patrol);
        fixedOne.Start(AiState.Patrol);
        Run(free, wandering, 2f);
        Run(fixedOne, standing, 2f);

        Assert.IsGreaterThan(0, wandering.Searches, "A free monster sets off on its patrol.");
        Assert.AreEqual(0, standing.Searches, "A static monster does not.");
        Assert.AreEqual(AiState.Patrol, fixedOne.State, "It stays in its patrol, nothing ends it.");

        standing.Player = Player(new Vector3(600, 0, 0));
        Run(fixedOne, standing, 1f);

        Assert.AreEqual(AiState.SelectAction, fixedOne.State, "Somebody who comes into its sight is fought, whoever seeks enemies.");
    }

    /// <summary>
    /// Somebody who stands where he is looks around at once when he starts to wait, the others only after their delay.
    /// </summary>
    [TestMethod]
    public void AStaticMonsterLooksAroundAtOnceWhenItWaits()
    {
        var wandering = new Host { Player = Player(new Vector3(500, 0, 0)) };
        var standing = new Host { Player = Player(new Vector3(500, 0, 0)), IsStatic = true };
        var free = Create(Watcher(true, 1f), wandering);
        var fixedOne = Create(Watcher(true, 1f), standing);

        free.Start();
        fixedOne.Start();
        Run(free, wandering, 0.5f);
        Run(fixedOne, standing, 0.5f);

        Assert.AreEqual(AiState.Wait, free.State, "A free monster looks around after its delay.");
        Assert.AreEqual(AiState.SelectAction, fixedOne.State);

        Run(free, wandering, 1f);

        Assert.AreEqual(AiState.SelectAction, free.State);
    }

    /// <summary>
    /// A spawn box widens the sight of its monster and never narrows it.
    /// </summary>
    [TestMethod]
    public void ASpawnBoxWidensTheSightAndNeverNarrowsIt()
    {
        var wide = new Host { Player = Player(new Vector3(1500, 0, 0)), SightRatio = 2f };
        var scripted = new Host { Player = Player(new Vector3(1500, 0, 0)) };
        var narrow = new Host { Player = Player(new Vector3(500, 0, 0)), SightRatio = 0f };
        var (first, second, third) = (Create(Fighter(), wide), Create(Fighter(), scripted), Create(Fighter(), narrow));

        first.Start();
        second.Start();
        third.Start();
        Run(first, wide, 1f);
        Run(second, scripted, 1f);
        Run(third, narrow, 1f);

        Assert.AreNotEqual(AiMachine.NoTarget, first.TargetId, "Twice the sight reaches a player twice as far.");
        Assert.AreEqual(AiMachine.NoTarget, second.TargetId, "The script's own sight does not.");
        Assert.AreNotEqual(AiMachine.NoTarget, third.TargetId, "A ratio below one leaves the script's sight as it is.");
    }

    /// <summary>
    /// A monster that replaces another sights at least as far as that one did, in distance and whatever its own ratio, and a
    /// floor below its script's sight changes nothing.
    /// </summary>
    [TestMethod]
    public void ASightFloorWidensTheSightAndNeverNarrowsIt()
    {
        var raised = new Host { Player = Player(new Vector3(1500, 0, 0)), SightFloor = 1600f };
        var lowered = new Host { Player = Player(new Vector3(500, 0, 0)), SightFloor = 100f };
        var (first, second) = (Create(Fighter(), raised), Create(Fighter(), lowered));

        first.Start();
        second.Start();
        Run(first, raised, 1f);
        Run(second, lowered, 1f);

        Assert.AreNotEqual(AiMachine.NoTarget, first.TargetId, "The sight of the monster it replaces reaches farther than its own script.");
        Assert.AreNotEqual(AiMachine.NoTarget, second.TargetId, "A floor under the script's sight leaves it as it is.");
        Assert.AreEqual(1600f, first.SightDistance);
        Assert.AreEqual(1000f, second.SightDistance);
    }
}
