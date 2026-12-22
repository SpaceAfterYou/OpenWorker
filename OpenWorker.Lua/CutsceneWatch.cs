using Arch.Core;

namespace OpenWorker.Lua;

/// <summary>
/// Who in a maze is watching a cutscene, and what the maze does while they do. The client of a player plays a cutscene by
/// itself and says when it starts and when it ends; the maze waits for the watchers: a watcher cannot be hurt, the monsters and
/// the boss hold, and the rest of the party is told to wait. A cutscene the client never ends is ended by the maze after a
/// minute, and a player who leaves the maze in the middle of one ends it for the others. When the last one is over the maze
/// goes on and its script hears the name of the cutscene, once for each name.
/// </summary>
public sealed class CutsceneWatch(Func<TimeSpan> time, CutsceneWatch.IHost host)
{
    /// <summary>
    /// How long a cutscene lasts at the longest.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How many cutscene names the script hears of: the names come from the clients, so their number is bounded.
    /// </summary>
    public const int MostNames = 64;

    /// <summary>
    /// What the maze does for a cutscene.
    /// </summary>
    public interface IHost
    {
        /// <summary>
        /// Whether the maze is held for a cutscene now.
        /// </summary>
        bool IsHeld { get; }

        /// <summary>
        /// The maze holds: its monsters stop.
        /// </summary>
        void Hold();

        /// <summary>
        /// Every cutscene is over: the maze goes on.
        /// </summary>
        void Release();

        /// <summary>
        /// The script hears that the cutscene of this name is over.
        /// </summary>
        void Over(string name);

        /// <summary>
        /// A watcher cannot be hurt, or can be hurt again.
        /// </summary>
        void Shield(Entity player, bool shielded);

        /// <summary>
        /// The whole maze is told that a cutscene has started.
        /// </summary>
        void TellStarted();

        /// <summary>
        /// The whole maze is told that every cutscene is over.
        /// </summary>
        void TellEnded();

        /// <summary>
        /// The player who skipped a cutscene is told that it is over.
        /// </summary>
        void TellSkipped(Entity player);
    }

    private sealed class Watcher
    {
        public string Name { get; set; } = string.Empty;
        public TimeSpan End { get; set; }

        /// <summary>
        /// The cutscene has started or ended since the maze last looked at the watchers.
        /// </summary>
        public bool Changed { get; set; }

        public bool Shielded { get; set; }
    }

    private readonly Dictionary<Entity, Watcher> _watchers = [];
    private readonly HashSet<string> _told = [];
    private string _last = string.Empty;
    private bool _held;
    private bool _playing;

    /// <summary>
    /// The client of the player plays the cutscene of this name. One who plays another already is watching this one now; one who
    /// asks again for the cutscene it is watching does not get another minute.
    /// </summary>
    public void Start(Entity player, string name)
    {
        if (name.Length == 0)
        {
            return;
        }

        if (!_watchers.TryGetValue(player, out var watcher))
        {
            watcher = new Watcher();
            _watchers.Add(player, watcher);
        }
        else if (watcher.Name == name && watcher.End > TimeSpan.Zero)
        {
            return;
        }

        watcher.Name = name;
        watcher.End = time() + Limit;
        watcher.Changed = true;

        Change();
    }

    /// <summary>
    /// The client of the player has ended or skipped its cutscene: the player is told at once, the maze goes on at its next step.
    /// </summary>
    public void Skip(Entity player)
    {
        if (_watchers.TryGetValue(player, out var watcher))
        {
            watcher.End = TimeSpan.Zero;
        }

        host.TellSkipped(player);
    }

    /// <summary>
    /// The player has left the maze: the others do not wait for their cutscene. One who watched none changes nothing, so a maze
    /// its script holds is not let go.
    /// </summary>
    public void Remove(Entity player)
    {
        if (_watchers.Remove(player, out var watcher) && (watcher.Name.Length > 0 || watcher.Changed))
        {
            Change();
        }
    }

    /// <summary>
    /// One step of the maze: the cutscenes whose time is up end.
    /// </summary>
    public void Update()
    {
        if (_watchers.Count == 0)
        {
            return;
        }

        var now = time();
        var changed = false;

        foreach (var watcher in _watchers.Values)
        {
            if (watcher.Name.Length > 0 && watcher.End <= now)
            {
                _last = watcher.Name;
                watcher.Name = string.Empty;
                watcher.End = TimeSpan.Zero;
                watcher.Changed = true;
                changed = true;
            }
        }

        if (changed)
        {
            Change();
        }
    }

    /// <summary>
    /// Looks at the watchers again after a change: a new watcher is shielded and a gone one is not, the maze holds while anyone
    /// watches and goes on when nobody does, and the maze is told when the first cutscene starts and when the last one is over.
    /// </summary>
    private void Change()
    {
        var watching = false;
        var started = false;

        foreach (var (player, watcher) in _watchers)
        {
            if (watcher.Name.Length > 0)
            {
                if (watcher.Changed)
                {
                    watcher.Changed = false;
                    started = true;

                    if (!watcher.Shielded)
                    {
                        watcher.Shielded = true;
                        host.Shield(player, true);
                    }
                }

                watching = true;
            }
            else if (watcher.Changed)
            {
                watcher.Changed = false;

                if (watcher.Shielded)
                {
                    watcher.Shielded = false;
                    host.Shield(player, false);
                }
            }
        }

        if (watching)
        {
            host.Hold();
        }
        else if (host.IsHeld)
        {
            host.Release();

            if (_last.Length > 0 && _told.Count < MostNames && _told.Add(_last))
            {
                host.Over(_last);
            }

            _last = string.Empty;
        }

        if (_held != watching)
        {
            _held = watching;

            if (!watching)
            {
                host.TellEnded();
                _playing = false;
            }
        }

        if (_playing != started)
        {
            _playing = started;

            if (started)
            {
                host.TellStarted();
            }
        }
    }
}
