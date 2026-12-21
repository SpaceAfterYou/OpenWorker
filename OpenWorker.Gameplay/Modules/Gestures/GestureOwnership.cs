using System.Collections.ObjectModel;
using OpenWorker.Domain.Enums;
using OpenWorker.Res;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Gestures;

/// <summary>
/// Which gestures a hero owns. The client's table lists the gestures it can play and the class each is for; the server's
/// table says how each is come by. A gesture no costume is needed for is owned by every hero. One a costume set gives
/// belongs to a hero who wears the set, and no item of this client belongs to a set, so such a gesture is owned by nobody.
/// A gesture the server's table does not list is not owned. The server's table being missing altogether counts as every
/// gesture of the client's table being one nobody needs a costume for.
/// </summary>
public sealed class GestureOwnership
{
    private readonly RowIndex<int, GestureRow> _shown;
    private readonly RowIndex<int, GestureGainRow> _gain;

    public GestureOwnership(ReadOnlyCollection<GestureRow> shown, ReadOnlyCollection<GestureGainRow> gains)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(gains);

        _shown = shown.IndexBy(e => (int)e.Id);
        _gain = gains.IndexBy(e => (int)e.Id);
    }

    /// <summary>
    /// A gesture may be played when it is in the client's table and is owned. A free gesture is played by a hero of any
    /// class: the client sends only the ones of its own, and the gestures of the classes look alike.
    /// </summary>
    public bool CanPlay(int gesture)
    {
        return _shown.TryGet(gesture, out _) && IsFree(gesture);
    }

    /// <summary>
    /// A gesture may be kept in a slot when it is one the hero may play and is of the hero's class.
    /// </summary>
    public bool CanKeep(int gesture, Hero hero)
    {
        return _shown.TryGet(gesture, out var row) && row.Class == (byte)hero && IsFree(gesture);
    }

    private bool IsFree(int gesture)
    {
        return _gain.Count == 0 || (_gain.TryGet(gesture, out var row) && row.Gain == GestureGainRow.Free);
    }
}
