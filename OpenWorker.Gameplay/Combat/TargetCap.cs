using System.Numerics;

namespace OpenWorker.Gameplay.Combat;

/// <summary>
/// How many of those an attack reaches it lands on: the skill names the most, a hundred at the very most. A blow, a shot and a
/// buff take the nearest to the attacker, a trap takes any.
/// </summary>
public static class TargetCap
{
    public const int Most = 100;

    /// <summary>
    /// The places in the list of the nearest to the attacker, in the order of the list; the one named first of two as near. Null
    /// when all of them are taken.
    /// </summary>
    /// <param name="from">Where the attacker stands, wherever the attack lands.</param>
    public static int[]? Nearest(IReadOnlyList<Vector3> places, Vector3 from, int cap)
    {
        return places.Count <= cap ? null : [.. Enumerable.Range(0, places.Count).OrderBy(i => Vector3.DistanceSquared(places[i], from)).Take(cap).Order()];
    }

    /// <summary>
    /// The places in a list of a length that a trap takes, in the order of the list. Null when it takes all of them.
    /// </summary>
    public static int[]? AtRandom(int count, int cap, Random random)
    {
        if (count <= cap)
        {
            return null;
        }

        var places = Enumerable.Range(0, count).ToArray();

        random.Shuffle(places);

        return [.. places.Take(cap).Order()];
    }
}
