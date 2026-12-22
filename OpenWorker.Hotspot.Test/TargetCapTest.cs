using System.Numerics;
using OpenWorker.Gameplay.Combat;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Whom an attack lands on when it reaches more than its skill does.
/// </summary>
[TestClass]
public sealed class TargetCapTest
{
    /// <summary>
    /// The nearest to the attacker are taken, height counted, and the one named first of two as near.
    /// </summary>
    [TestMethod]
    public void ABlowTakesTheNearestToTheAttacker()
    {
        Vector3[] places = [new(300f, 0f, 0f), new(0f, 0f, 200f), new(100f, 0f, 0f), new(0f, 200f, 0f)];

        CollectionAssert.AreEqual(new[] { 1, 2 }, TargetCap.Nearest(places, Vector3.Zero, 2));
        Assert.IsNull(TargetCap.Nearest(places, Vector3.Zero, 4), "All of them are taken.");
        Assert.IsEmpty(TargetCap.Nearest(places, Vector3.Zero, 0)!, "A skill that reaches nobody.");
    }

    /// <summary>
    /// A trap takes as many as its skill reaches, others at another look.
    /// </summary>
    [TestMethod]
    public void ATrapTakesAnyOfThoseInIt()
    {
        var random = new Random(1);
        var looks = Enumerable.Range(0, 100).Select(_ => TargetCap.AtRandom(5, 2, random)!).ToArray();

        Assert.IsTrue(looks.All(e => e.Distinct().Count() == 2));
        Assert.AreEqual(5, looks.SelectMany(e => e).Distinct().Count(), "Everyone is taken at some look.");
    }
}
