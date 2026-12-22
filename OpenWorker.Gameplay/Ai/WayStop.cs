using System.Numerics;
using OpenWorker.Domain.Batch.Enums;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// One point of the way a spawn box gives its monsters, as the map keeps it.
/// </summary>
/// <param name="Id">The number the box and the other points name it by.</param>
/// <param name="Centre">Where the monster stands when it is at the point.</param>
/// <param name="Type">What the point does to the way: an end where it turns, a place to wait, the place the monster is removed.</param>
/// <param name="Battle">Whether the monster arrives with its weapon drawn: it runs there.</param>
/// <param name="Before">The point it comes from when the way is walked backwards, or zero.</param>
/// <param name="Next">The points it may go on to. Zero is none.</param>
/// <param name="IdleAction">The animation it may play while it waits, or nothing.</param>
/// <param name="IdleRatio">The chance, out of a hundred, that it plays the animation.</param>
/// <param name="Delay">How many seconds it waits at the point.</param>
/// <param name="Repeat">How many times it walks back to the start of the way before it stays there, or zero for no end.</param>
public sealed record WayStop(
    int Id,
    Vector3 Centre,
    PointType Type,
    bool Battle,
    int Before,
    IReadOnlyList<int> Next,
    string IdleAction,
    int IdleRatio,
    float Delay,
    int Repeat);
