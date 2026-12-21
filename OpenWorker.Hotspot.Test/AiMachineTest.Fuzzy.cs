using System.Numerics;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    /// <summary>
    /// How often, in a number of fights, a monster whose select-action state has two ways out chooses to run away; it leans
    /// towards running away when its health is low.
    /// </summary>
    private static int RunawaysChosen(int health, bool leans)
    {
        var runaways = 0;

        for (var seed = 0; seed < 400; seed++)
        {
            var host = new Host { Player = Player(new Vector3(100, 0, 0)), Health = health };
            var builder = Fighter();

            builder.SetRunawayInfo(100, 5, 1f, 1f);
            builder.RegisterStateVars(AiState.SelectAction, AiStateVariable.NextState, (int)AiState.Runaway, 50);
            builder.RegisterStateVars(AiState.Runaway, AiStateVariable.TargetDistance, 500, 500);
            builder.RegisterStateVars(AiState.Runaway, AiStateVariable.MoveDistance, 0, 100);

            if (leans)
            {
                builder.RegisterFuzzyConditions(2, AiVariable.Health, 10, 30, 5);
            }

            var machine = Create(builder, host, seed);

            machine.Start(AiState.SelectAction);
            machine.OnDamaged(1000, 1f);
            Run(machine, host, 0.5f);

            if (host.Visited.Contains(AiState.Runaway))
            {
                runaways++;
            }
        }

        return runaways;
    }

    [TestMethod]
    public void AMonsterLeansTowardsAnActionThatItsConditionsFavour()
    {
        var calm = RunawaysChosen(100, true);
        var plain = RunawaysChosen(1, false);
        var afraid = RunawaysChosen(1, true);

        // The weights of the script (attack 100, run away 50) make a third of the choices runs; wholly afraid, a half.
        Assert.IsLessThan(plain + 30, calm, $"Nothing favours it while the health is high: {calm} against {plain}.");
        Assert.IsGreaterThan(plain + 30, afraid, $"Low health favours it: {afraid} against {plain}.");
    }
}
