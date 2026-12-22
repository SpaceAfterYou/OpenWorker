using Arch.Core;
using Lua;
using OpenWorker.Domain.Components;
using OpenWorker.Hotspot.Modules.Movement.Responses;
using OpenWorker.Hotspot.Modules.Persons.Responses;

namespace OpenWorker.Lua;

public partial class LuaMaze
{
    private const byte CutsceneStopped = 0;
    private const byte CutscenePlaying = 2;

    /// <summary>
    /// The switch of a mover the client reads as "cannot be hurt".
    /// </summary>
    private const int InvincibleSwitch = 0;

    /// <summary>
    /// What the maze does for the cutscenes its players watch.
    /// </summary>
    private sealed class CutsceneHost(LuaMaze maze) : CutsceneWatch.IHost
    {
        public bool IsHeld => maze.MazeState == MazeState.StartBoss;

        public void Hold()
        {
            if (!IsHeld)
            {
                maze.SetMazeState(MazeState.StartBoss);
            }
        }

        public void Release() => maze.SetMazeState(MazeState.WaitToDie);

        public void Over(string name) => maze._cutscenesOver.Add(name);

        public void Shield(Entity player, bool shielded)
        {
            if (!maze.Ecs.IsAlive(player))
            {
                return;
            }

            maze.Creatures.Vitals.SetInvincible(player, shielded);
            maze.Creatures.Broadcast(new MovementInfoBtResponse { Actor = maze.Ecs.Get<ActorComponent>(player), Type = InvincibleSwitch, Value = shielded ? 1 : 0 });
        }

        public void TellStarted() => maze.Creatures.Broadcast(new PersonPlayCutsceneResponse { State = CutscenePlaying });

        // The client hides the notice that asks the party to wait only for a zero, so the end of the last cutscene is told with a zero.
        public void TellEnded() => maze.Creatures.Broadcast(new PersonPlayCutsceneResponse { State = CutsceneStopped });

        public void TellSkipped(Entity player)
        {
            if (maze.TrySession(player, out var session))
            {
                session.Send(new PersonPlayCutsceneResponse { State = CutsceneStopped });
            }
        }
    }

    private CutsceneWatch? _cutscenes;

    /// <summary>
    /// The cutscenes that are over and whose script has not heard of it yet.
    /// </summary>
    private readonly List<string> _cutscenesOver = [];

    private CutsceneWatch Cutscenes => _cutscenes ??= new CutsceneWatch(() => Clock.Time, new CutsceneHost(this));

    /// <summary>
    /// A cutscene starts or is skipped on the client. While a player watches one nothing hurts them, the monsters hold, and the
    /// party is told to wait; when the last cutscene is over the maze goes on and its script hears it. The open maze of the world
    /// is shared by a whole channel and waits for no cutscene.
    /// </summary>
    [LuaIgnoreMember]
    public async ValueTask UpdateCutsceneAsync(Entity player, bool play, string name)
    {
        if (IsWorld || !Started || Closed || Find(player) is null || !TrySession(player, out _))
        {
            return;
        }

        if (play)
        {
            Cutscenes.Start(player, name);
        }
        else
        {
            Cutscenes.Skip(player);
        }

        await TellScriptCutscenesOverAsync();
    }

    /// <summary>
    /// A step of the maze: the cutscenes whose time is up end.
    /// </summary>
    private void StepCutscenes()
    {
        if (_cutscenes is null)
        {
            return;
        }

        _cutscenes.Update();

        if (_cutscenesOver.Count > 0)
        {
            Run(TellScriptCutscenesOverAsync());
        }
    }

    private async ValueTask TellScriptCutscenesOverAsync()
    {
        while (_cutscenesOver.Count > 0 && !Closed)
        {
            var name = _cutscenesOver[0];

            _cutscenesOver.RemoveAt(0);

            await State.OnCutsceneOff(name, this);
        }
    }
}
