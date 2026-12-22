using System.Numerics;
using OpenWorker.Domain.Batch.Enums;
using OpenWorker.Gameplay.Ai;

namespace OpenWorker.Hotspot.Test;

public sealed partial class AiMachineTest
{
    private static AiProfileBuilder Patroller(bool seeks = false)
    {
        var builder = Watcher(seeks);

        builder.SetPatrolMonster();
        builder.SetSkillGroupInfo(0, 0, 1, 2, 0);
        builder.RegisterSkillConditions(1, AiVariable.MoveDistanceAfterSkill, ">", 600, 700, 0);

        return builder;
    }

    /// <summary>
    /// A monster that patrols and whose script puts no skill in a group.
    /// </summary>
    private static AiProfileBuilder Ungrouped()
    {
        var builder = Watcher(false);

        builder.SetPatrolMonster();

        return builder;
    }

    /// <summary>
    /// A monster that patrols with its weapon drawn is drawn to nobody it sees; the same monster of another kind goes to fight.
    /// </summary>
    [TestMethod]
    public void APatrollingMonsterDoesNotSightAnEnemy()
    {
        var patrolling = new Host { Player = Player(new Vector3(500, 0, 0)) };
        var ordinary = new Host { Player = Player(new Vector3(500, 0, 0)) };
        var armed = Create(Patroller(true), patrolling);
        var calm = Create(Watcher(true), ordinary);

        armed.Start();
        calm.Start();
        Run(armed, patrolling, 2f);
        Run(calm, ordinary, 2f);

        Assert.AreEqual(AiState.Wait, armed.State);
        Assert.AreEqual(AiMachine.NoTarget, armed.TargetId);
        Assert.AreEqual(AiState.SelectAction, calm.State);
    }

    /// <summary>
    /// A monster that patrols sets out running with its weapon drawn, on a way and without one.
    /// </summary>
    [TestMethod]
    public void APatrollingMonsterRunsWithItsWeaponDrawn()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 600f, PointType.None));
        var (machine, host) = Walker(route, Patroller());
        var free = new Host { Player = Player(new Vector3(9000, 0, 0)) };
        var roaming = Create(Patroller(), free);

        roaming.Start(AiState.Patrol);
        Run(roaming, free, 1f);
        Points(machine, host, route, 1f);

        Assert.Contains("run", host.Log);
        Assert.Contains("run", free.Log);
    }

    /// <summary>
    /// A monster that patrols uses a skill on its way, in front of itself with nobody there, as soon as its script lets it:
    /// it uses none until it has walked as far as the script asks, and walks that far again before the next.
    /// </summary>
    [TestMethod]
    public void APatrollingMonsterUsesItsSkillsAfterWalkingFarEnough()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 5000f, PointType.None));
        var (machine, host) = Walker(route, Patroller());
        var uses = new List<float>();

        host.Skills[0] = Skill(11);

        for (var elapsed = 0f; elapsed < 8f; elapsed += Step)
        {
            var used = host.Used.Count;

            host.Advance(Step);
            machine.Update(Step);

            if (host.Used.Count > used)
            {
                uses.Add(host.Position.X);
            }
        }

        Assert.IsGreaterThanOrEqualTo(2, uses.Count);
        Assert.IsGreaterThanOrEqualTo(600f, uses[0], "It has not walked far enough before.");
        Assert.IsGreaterThanOrEqualTo(600f, uses[1] - uses[0], "It walks far enough again before the next.");
        Assert.AreEqual(AiMachine.NoTarget, host.Target);
        Assert.AreEqual(AiState.Patrol, machine.State);
    }

    /// <summary>
    /// A monster that patrols and is kept in place by its box uses no skill, and one whose skill is cooling waits for it.
    /// </summary>
    [TestMethod]
    public void APatrollingMonsterUsesNoSkillWhileKeptInPlaceOrCooling()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 5000f, PointType.None));
        var kept = new Host { Player = Player(new Vector3(9000, 0, 0)), IsStatic = true };
        var keptMachine = Create(Ungrouped(), kept);
        var (coolingMachine, cooling) = Walker(route, Ungrouped());

        kept.Skills[0] = Skill(11);
        cooling.Skills[0] = Skill(11, cooldown: 100f);

        keptMachine.Start(AiState.Patrol);
        Run(keptMachine, kept, 5f);
        Run(coolingMachine, cooling, 5f);

        Assert.IsEmpty(kept.Used);
        Assert.HasCount(1, cooling.Used);
    }

    /// <summary>
    /// A monster that its own skills stop again and again on its way still goes on to the point it is walking to, and does
    /// not take it for reached.
    /// </summary>
    [TestMethod]
    public void APatrollingMonsterStoppedBySkillsKeepsWalkingToItsPoint()
    {
        var route = Way(Stop(1, 0f, PointType.None, next: [2, 0, 0, 0]), Stop(2, 5000f, PointType.None));
        var (machine, host) = Walker(route, Patroller());

        host.AttackStops = true;
        host.Skills[0] = Skill(11);

        Points(machine, host, route, 15f);

        Assert.IsGreaterThanOrEqualTo(4, host.Used.Count);
        Assert.AreEqual(2, route.Stop?.Id);
    }
}
