using OpenWorker.Domain.Batch.Enums;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// What the way did when the monster stood at its point for a moment.
/// </summary>
public enum WayStep
{
    /// <summary>
    /// The monster has to stay at the point longer.
    /// </summary>
    Waiting,

    /// <summary>
    /// The monster is given another point to go to.
    /// </summary>
    Moved,

    /// <summary>
    /// The way is over: there is no point to go on to.
    /// </summary>
    Ended
}

/// <summary>
/// The way a monster walks from point to point: where it is, which way it goes, and how long it has waited. Whoever walks
/// the monster asks for the next step when the monster stands at its point.
/// </summary>
public sealed class WayRoute
{
    private readonly IReadOnlyDictionary<int, WayStop> _stops;
    private readonly Random _random;

    private int _id;
    private bool _forward = true;
    private int _repeat;
    private bool _started;

    /// <param name="stops">The points of the map.</param>
    /// <param name="start">The point the monster is at when it appears.</param>
    /// <param name="random">Chooses among the points a point leads to.</param>
    public WayRoute(IReadOnlyDictionary<int, WayStop> stops, int start, Random random)
    {
        _stops = stops;
        _random = random;

        Go(start);
    }

    /// <summary>
    /// The way a monster walks from the point its spawn box names, or nothing when the monster is kept in place or the box
    /// names no point of the map.
    /// </summary>
    public static WayRoute? From(IReadOnlyDictionary<int, WayStop> stops, int start, bool kept, Random random)
    {
        return kept || start <= 0 || !stops.ContainsKey(start) ? null : new WayRoute(stops, start, random);
    }

    /// <summary>
    /// The point the monster is at or on its way to, or nothing once the way is over.
    /// </summary>
    public WayStop? Stop => _stops.GetValueOrDefault(_id);

    /// <summary>
    /// How long the monster has stood at the point.
    /// </summary>
    public float Waited { get; private set; }

    /// <summary>
    /// The monster has not yet taken the stance the point asks for.
    /// </summary>
    public bool PoseDue { get; set; }

    /// <summary>
    /// The monster has reached a point where it is removed, and goes at the next chance.
    /// </summary>
    public bool DeleteReserved { get; private set; }

    /// <summary>
    /// How many times the monster has set out for the point and not got there.
    /// </summary>
    public int Tries { get; set; }

    /// <summary>
    /// The monster stands at its point: the time goes on, and the way says what is next.
    /// </summary>
    public WayStep Advance(float elapsed)
    {
        if (Stop is not { } stop)
        {
            return WayStep.Ended;
        }

        if (stop.Delay > 0f)
        {
            Waited += elapsed;

            if (stop.Delay > Waited)
            {
                return WayStep.Waiting;
            }
        }

        var next = NextOf(stop);

        if (next == _id || !_stops.ContainsKey(next))
        {
            _id = 0;

            return WayStep.Ended;
        }

        Go(next);

        Waited = 0f;

        return WayStep.Moved;
    }

    private void Go(int id)
    {
        _id = id;
        Tries = 0;

        if (Stop is not { } stop)
        {
            return;
        }

        PoseDue = true;

        // The number of rounds a way makes is the one of the first point the monster ever stood at.
        if (!_started)
        {
            _repeat = stop.Repeat;
            _started = true;
        }

        if (stop.Type == PointType.Delete)
        {
            DeleteReserved = true;
        }
    }

    private int NextOf(WayStop stop)
    {
        var next = 0;

        switch (stop.Type)
        {
            case PointType.None or PointType.Wait or PointType.Delete:
                next = _forward ? RandomNext(stop) : stop.Before;
                break;

            // A way that goes to its end and stops.
            case PointType.StartReturnWait:
                if (_forward)
                {
                    next = First(stop);
                }

                break;

            // A way that goes to its end and back to its start, as many times as it is told to, then stops.
            case PointType.StartReturnGo:
                if (!_forward && stop.Before == 0)
                {
                    if (_repeat <= 0 || --_repeat != 0)
                    {
                        _forward = true;
                        next = First(stop);
                    }
                }
                else
                {
                    next = _forward ? First(stop) : stop.Before;
                }

                break;

            // The end of a way: it turns round.
            case PointType.Return:
                _forward = !_forward;
                next = _forward ? First(stop) : stop.Before;
                break;
        }

        return next;
    }

    private static int First(WayStop stop) => stop.Next.Count > 0 ? stop.Next[0] : 0;

    /// <summary>
    /// A point that leads to several gives each of the first links the same chance, however many of them are set.
    /// </summary>
    private int RandomNext(WayStop stop)
    {
        var count = 0;

        foreach (var link in stop.Next)
        {
            if (link > 0)
            {
                count++;
            }
        }

        return count == 0 ? First(stop) : stop.Next[_random.Next(count)];
    }
}
