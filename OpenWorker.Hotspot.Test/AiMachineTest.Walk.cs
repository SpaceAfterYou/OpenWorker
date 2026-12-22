using System.Numerics;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    /// <summary>
    /// A free monster that seeks enemies looks for them while it walks its random patrol, and goes to fight the one it finds.
    /// One that does not seek them walks on, and waits when it has arrived.
    /// </summary>
    [TestMethod]
    public void AFreeMonsterThatSeeksEnemiesLooksForThemWhileItWalks()
    {
        var seeking = new Host { Player = Player(new Vector3(5000, 0, 0)), Speed = 50f };
        var calm = new Host { Player = Player(new Vector3(5000, 0, 0)), Speed = 50f };
        var (first, second) = (Create(Watcher(true), seeking), Create(Watcher(false), calm));

        first.Start(AiState.Patrol);
        second.Start(AiState.Patrol);
        Run(first, seeking, 0.5f);
        Run(second, calm, 0.5f);

        Assert.IsTrue(seeking.IsMoving, "Both are on their way.");
        Assert.IsTrue(calm.IsMoving);

        seeking.Player = Player(new Vector3(600, 0, 0));
        calm.Player = Player(new Vector3(600, 0, 0));
        Run(first, seeking, 0.5f);
        Run(second, calm, 0.5f);

        Assert.AreEqual(AiState.SelectAction, first.State, "The one that seeks enemies has sighted the player on its way.");
        Assert.IsFalse(seeking.IsMoving, "It has stopped to fight.");
        Assert.AreEqual(AiState.Patrol, second.State, "The one that does not goes on walking.");
        Assert.IsTrue(calm.IsMoving);

        Run(second, calm, 12f);

        Assert.AreEqual(AiState.Wait, second.State, "Once it has arrived, it waits.");
    }
}
