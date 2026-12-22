using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Combat;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The rules of the options of function of gear: where they work, against whom, in which situation, with which chance, what
/// they are worth and how long they last.
/// </summary>
[TestClass]
public sealed class OptionRulesTest
{
    private const byte AnyPlace = 1;
    private const byte BattlePlace = 2;
    private const byte QuietPlace = 3;

    /// <summary>A generator that answers every roll with the number it is given.</summary>
    private sealed class FixedRandom(int roll) : Random
    {
        public override int Next(int maxValue) => Math.Min(roll, maxValue - 1);
    }

    private static CreateOptionRow Row(params (string Column, object Value)[] values) => TestRows.Build<CreateOptionRow>(values);

    [TestMethod]
    public void ABlowIsSeveralEventsForTheGearOfThePlayer()
    {
        OptionCondition[] Of(HitResults flags, bool taken) => [.. OptionRules.ConditionsOfBlow(flags, taken)];

        CollectionAssert.AreEqual(new[] { OptionCondition.AttackLands }, Of(HitResults.None, false));
        CollectionAssert.AreEqual(new[] { OptionCondition.AttackLands, OptionCondition.CriticalAttackLands }, Of(HitResults.Critical, false), "A critical blow lands too.");
        CollectionAssert.AreEqual(new[] { OptionCondition.AttackMissed }, Of(HitResults.Miss, false));

        CollectionAssert.AreEqual(new[] { OptionCondition.Damaged }, Of(HitResults.None, true));
        CollectionAssert.AreEqual(new[] { OptionCondition.Damaged, OptionCondition.DamagedCritically }, Of(HitResults.Critical, true), "A critical blow hurts too.");
        CollectionAssert.AreEqual(new[] { OptionCondition.DamageMissed, OptionCondition.Damaged }, Of(HitResults.Miss, true), "A dodged blow still reaches the player.");
    }

    [TestMethod]
    public void AnOptionWorksOnlyInThePlacesItsRowNames()
    {
        var anywhere = Row(("Area", AnyPlace));
        var battle = Row(("Area", BattlePlace));
        var quiet = Row(("Area", QuietPlace));
        var room = Row(("Area", (byte)90));
        var oneMaze = Row(("Area", (byte)10));

        foreach (var place in Enum.GetValues<OptionPlace>())
        {
            Assert.IsTrue(OptionRules.WorksIn(anywhere, place));
            Assert.AreEqual(place == OptionPlace.Battle, OptionRules.WorksIn(battle, place), $"battle in {place}");
            Assert.AreEqual(place != OptionPlace.Battle, OptionRules.WorksIn(quiet, place), $"outside a battle in {place}");
            Assert.AreEqual(place == OptionPlace.Home, OptionRules.WorksIn(room, place), $"my room in {place}");
            Assert.IsFalse(OptionRules.WorksIn(oneMaze, place), "No row of the client names one maze, so none works.");
        }
    }

    [TestMethod]
    public void AnOptionWorksOnlyAgainstTheOpponentItsRowNames()
    {
        var plain = OptionOpponent.OfMonster(rank: 1, faction: 6, type: 0);
        var boss = OptionOpponent.OfMonster(rank: 4, faction: 8, type: 0);
        var raid = OptionOpponent.OfMonster(rank: 5, faction: 8, type: 0);
        var helper = OptionOpponent.OfMonster(rank: 1, faction: 0, type: 10);
        var player = OptionOpponent.OfPlayer(Hero.Lily);

        Assert.IsFalse(OptionRules.WorksAgainst(1, default), "Nobody on the other side, nothing works.");
        Assert.IsTrue(OptionRules.WorksAgainst(1, player) && OptionRules.WorksAgainst(2, plain));

        Assert.IsTrue(OptionRules.WorksAgainst(3, plain) && !OptionRules.WorksAgainst(3, player), "A monster.");
        Assert.IsTrue(OptionRules.WorksAgainst(4, plain) && !OptionRules.WorksAgainst(4, boss), "A plain monster.");
        Assert.IsTrue(OptionRules.WorksAgainst(5, boss) && OptionRules.WorksAgainst(5, raid) && !OptionRules.WorksAgainst(5, plain), "A boss is of rank three to five.");
        Assert.IsTrue(OptionRules.WorksAgainst(6, raid) && !OptionRules.WorksAgainst(6, boss), "A raid boss.");
        Assert.IsTrue(OptionRules.WorksAgainst(7, plain) && !OptionRules.WorksAgainst(7, boss), "The first faction is the monsters of faction six.");
        Assert.IsTrue(OptionRules.WorksAgainst(9, boss), "The third faction is the monsters of faction eight.");
        Assert.IsTrue(OptionRules.WorksAgainst(50, player) && !OptionRules.WorksAgainst(50, plain), "A player.");
        Assert.IsTrue(OptionRules.WorksAgainst(53, player) && !OptionRules.WorksAgainst(52, player), "A player of the third hero.");
        Assert.IsTrue(OptionRules.WorksAgainst(99, helper) && !OptionRules.WorksAgainst(99, plain), "A helper is a monster of type ten.");
    }

    [TestMethod]
    public void AnOptionNeedsItsSituationAndItsChance()
    {
        // The owner's life is under half: the number must be above the percent the owner has.
        var underHalf = Row(("Situation", (byte)1), ("SituationValue", 50), ("SituationCompare", (byte)3));
        var vitals = new OptionVitals(40, 100, 0, 0, 0, 0, 0, 0);
        var scene = new OptionScene(vitals, default);

        Assert.IsTrue(OptionRules.SituationHolds(underHalf, scene));
        Assert.IsFalse(OptionRules.SituationHolds(underHalf, scene with { Owner = vitals with { Health = 50 } }), "Half is not under half.");
        Assert.IsTrue(OptionRules.SituationHolds(Row(), scene), "No situation asks nothing.");

        var poisoned = Row(("Situation", (byte)81));
        var debuffs = new OptionScene(default, default, OwnerHasState: effect => effect == 112);

        Assert.IsTrue(OptionRules.SituationHolds(poisoned, debuffs), "The second debuff is poison, which is buff effect 112.");
        Assert.IsFalse(OptionRules.SituationHolds(Row(("Situation", (byte)80)), debuffs));

        // A chance of five percent works on the rolls under five only; no chance always works.
        var rare = Row(("Chance", (byte)5));

        Assert.IsTrue(OptionRules.Rolls(rare, 1f, new FixedRandom(4)));
        Assert.IsFalse(OptionRules.Rolls(rare, 1f, new FixedRandom(5)));
        Assert.IsTrue(OptionRules.Rolls(Row(), 1f, new FixedRandom(99)));

        // An option whose value is a chance works when the value of the item is above the roll.
        var revival = Row(("ValueKind", (byte)3));

        Assert.IsTrue(OptionRules.Rolls(revival, 30f, new FixedRandom(29)));
        Assert.IsFalse(OptionRules.Rolls(revival, 30f, new FixedRandom(30)));
    }

    [TestMethod]
    public void AnOptionIsWorthWhatItsRowSaysAndLastsAsLongAsItsRowSays()
    {
        Assert.AreEqual(1f, OptionRules.ValueOf(Row(("ValueKind", (byte)0)), 7f, 500f), "The value is one.");
        Assert.AreEqual(7f, OptionRules.ValueOf(Row(("ValueKind", (byte)1)), 7f, 500f), "The value of the item.");
        Assert.AreEqual(35f, OptionRules.ValueOf(Row(("ValueKind", (byte)2), ("Reference", (byte)1)), 7f, 500f), "A share of the reference.");
        Assert.AreEqual(7f, OptionRules.ValueOf(Row(("ValueKind", (byte)2)), 7f, 500f), "A share of nothing is the value itself.");

        Assert.IsTrue(OptionRules.NeedsReference(Row(("ValueKind", (byte)2), ("Reference", (byte)8))));
        Assert.IsFalse(OptionRules.NeedsReference(Row(("ValueKind", (byte)1), ("Reference", (byte)8))));

        Assert.IsTrue(OptionRules.EndsByClock(Row(("Life", 1000))) && !OptionRules.EndsByClock(Row(("Life", 999))), "From a thousand it is milliseconds.");
        Assert.IsNull(OptionRules.ReleasedBy(Row(("Life", 0))), "Zero lasts while the gear is worn.");
        Assert.AreEqual(OptionCondition.SkillUsed, OptionRules.ReleasedBy(Row(("Condition", (byte)8), ("Life", 1))), "One ends with the option's own condition.");
        Assert.AreEqual(OptionCondition.Killed, OptionRules.ReleasedBy(Row(("Life", 5))));
        Assert.AreEqual(OptionCondition.AttackMissed, OptionRules.ReleasedBy(Row(("Life", 11))));
    }
}
