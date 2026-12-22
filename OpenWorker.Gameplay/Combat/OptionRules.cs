using OpenWorker.Domain.Enums;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Combat;

/// <summary>
/// What makes an option of gear work, by the condition column of the option table.
/// </summary>
public enum OptionCondition : byte
{
    Worn = 1,
    AttackLands = 2,
    CriticalAttackLands = 3,
    AttackMissed = 4,
    DamageMissed = 5,
    Damaged = 6,
    DamagedCritically = 7,
    SkillUsed = 8,
    Died = 9,
    Killed = 10,
    BreaksSuperArmor = 11,
    JumpAttackLands = 12,
    DamagedByJumpAttack = 13,
    GainsExperience = 14,
    GainsEther = 15,
    GainsGold = 16,
    UsesConsumable = 17,
    Jumps = 18,
    Dashes = 19,
    KnockedBack = 20,
    KnockedDown = 21,
    Evades = 22,
    PartyChanges = 23,
    Revives = 24,
    UsesAkashic = 25,
    DashAttackLands = 26,
    DashSpecialAttackLands = 27,
    Heals = 28,
    AerialAttackLands = 29,
    SoulVaporFalls = 30,
    SoulVaporRises = 31,
    ComboHundred = 32,
    ComboFifty = 33,
    AttackHitsFive = 34
}

/// <summary>
/// What an option changes, by the status column of the option table.
/// </summary>
public enum OptionStatus : byte
{
    Attack = 1,
    Defense = 2,
    MaxHealth = 3,
    MaxSoulGauge = 4,
    MaxStamina = 5,
    StaminaRegen = 6,
    MaxSoulVapor = 7,
    MoveSpeed = 8,
    AttackSpeed = 9,
    Accuracy = 10,
    GrazeDamage = 11,
    CriticalChance = 12,
    CriticalResist = 13,
    DamageRate = 14,
    DamageReduction = 15,
    SuperArmorDefense = 16,
    SuperArmorAttackDecrease = 17,
    Reflection = 18,
    Cooldown = 19,
    Evasion = 20,
    Health = 21,
    SoulGauge = 22,
    Invincible = 23,
    Experience = 24,
    Gold = 25,
    Ether = 26,
    Fatigue = 27,
    SoulVapor = 28,
    ClassDamageReduction = 29,
    Revival = 30,
    CriticalDamage = 31,
    EnduranceKept = 32,
    Stamina = 33,
    RemoveDebuff = 34,
    SuperArmorAttackIncrease = 35
}

/// <summary>
/// Where a player is, as an option of gear tells places apart.
/// </summary>
public enum OptionPlace : byte
{
    /// <summary>A district.</summary>
    District = 0,

    /// <summary>A maze or the battle zone of the world.</summary>
    Battle = 1,

    /// <summary>A my room.</summary>
    Home = 3
}

public enum OptionOpponentKind : byte
{
    None = 0,
    Player = 1,
    Monster = 2
}

/// <summary>
/// Who an option works against: the one a blow hits or comes from. The owner itself counts as a player.
/// </summary>
public readonly record struct OptionOpponent(OptionOpponentKind Kind, byte Rank = 0, byte Faction = 0, byte Type = 0, Hero Hero = 0)
{
    public static OptionOpponent OfPlayer(Hero hero) => new(OptionOpponentKind.Player, Hero: hero);

    public static OptionOpponent OfMonster(byte rank, byte faction, byte type) => new(OptionOpponentKind.Monster, rank, faction, type);
}

/// <summary>
/// The life, soul gauge, stamina and super armor of one side, as an option's situation reads them.
/// </summary>
public readonly record struct OptionVitals(float Health, float MaxHealth, float SoulGauge, float MaxSoulGauge, float Stamina, float MaxStamina, float SuperArmor, float MaxSuperArmor);

/// <summary>
/// What a situation of an option is asked about: the owner and the other side, the size of the owner's party, and the states
/// (buff effect numbers) the owner is in.
/// </summary>
public readonly record struct OptionScene(OptionVitals Owner, OptionVitals Other, int PartySize = 0, Func<int, bool>? OwnerHasState = null);

/// <summary>
/// The rules of an option of gear as the original server keeps them: where it works, against whom, in which situation, with
/// which chance, what it is worth and how long it lasts.
/// </summary>
public static class OptionRules
{
    /// <summary>The class of an option of an item that names a row of the option table instead of a stat.</summary>
    public const byte FunctionClass = 1;

    private const byte AnyPlace = 1;
    private const byte BattlePlace = 2;
    private const byte QuietPlace = 3;
    private const byte HomePlace = 90;

    private const byte AnyTarget = 1;
    private const byte EveryoneTarget = 2;
    private const byte MonsterTarget = 3;
    private const byte PlainMonsterTarget = 4;
    private const byte BossTarget = 5;
    private const byte RaidBossTarget = 6;
    private const byte FirstFactionTarget = 7;
    private const byte LastFactionTarget = 14;
    private const byte PlayerTarget = 50;
    private const byte HelperTarget = 99;
    private const byte HelperType = 10;

    private const byte PlainRankMost = 2;
    private const byte BossRankLeast = 3;
    private const byte RaidBossRank = 5;

    private const int PercentRange = 100;
    private const int PercentScale = 100;

    /// <summary>The factions the faction targets name, in the order of the targets.</summary>
    private static readonly byte[] Factions = [6, 7, 8, 9, 16, 17, 18, 19];

    // The numbers of the stat effects the constants of the stat effects do not name.
    private const int MaxSoulGaugeNumber = 19;
    private const int MaxStaminaNumber = 23;
    private const int StaminaRegenNumber = 25;
    private const int MaxSoulVaporNumber = 29;
    private const int ClassDamageReductionNumber = 64;

    // The situations of the option table.
    private const byte OwnerHealth = 1;
    private const byte OtherHealth = 2;
    private const byte OwnerSoulGauge = 3;
    private const byte OtherSoulGauge = 4;
    private const byte OwnerStamina = 5;
    private const byte OtherStamina = 6;
    private const byte OtherSuperArmor = 7;
    private const byte PartyCount = 8;
    private const byte SuperArmorBroken = 50;
    private const byte FirstDebuff = 80;
    private const byte AnyDebuff = 99;

    /// <summary>The buff effect numbers of the debuffs the situations 80 to 91 name, in that order.</summary>
    private static readonly int[] Debuffs = [111, 112, 113, 114, 121, 122, 123, 124, 131, 132, 125, 126];

    // The ways a situation compares (the compare column).
    private const byte NotEmpty = 0;
    private const byte NumberBelow = 1;
    private const byte NumberReaches = 2;
    private const byte PercentBelow = 3;
    private const byte PercentReaches = 4;

    // What a value is (the value column).
    private const byte ValueOfItem = 1;
    private const byte ValueShareOfReference = 2;
    private const byte ValueByItemChance = 3;

    /// <summary>The longest an effect that lasts by the clock may be told apart from one that waits for an event, in milliseconds.</summary>
    public const int ClockLifeFrom = 1000;

    private static readonly OptionCondition[] DealtMissed = [OptionCondition.AttackMissed];
    private static readonly OptionCondition[] DealtLanded = [OptionCondition.AttackLands];
    private static readonly OptionCondition[] DealtCritical = [OptionCondition.AttackLands, OptionCondition.CriticalAttackLands];
    private static readonly OptionCondition[] TakenMissed = [OptionCondition.DamageMissed, OptionCondition.Damaged];
    private static readonly OptionCondition[] TakenLanded = [OptionCondition.Damaged];
    private static readonly OptionCondition[] TakenCritical = [OptionCondition.Damaged, OptionCondition.DamagedCritically];

    /// <summary>
    /// The events a blow of a fight is for the player's gear, in the order they work. A blow the player deals is a landed blow, and
    /// also a critical one when it is, or a missed blow. A blow the player takes is always a hurting one that reaches it, and
    /// also a missed one on the dodge, or a critical one when it is.
    /// </summary>
    /// <param name="taken">Whether the player takes the blow instead of dealing it.</param>
    public static IReadOnlyList<OptionCondition> ConditionsOfBlow(HitResults flags, bool taken)
    {
        if (flags.HasFlag(HitResults.Miss))
        {
            return taken ? TakenMissed : DealtMissed;
        }

        if (flags.HasFlag(HitResults.Critical))
        {
            return taken ? TakenCritical : DealtCritical;
        }

        return taken ? TakenLanded : DealtLanded;
    }

    /// <summary>
    /// Whether the place of the player is one the option works in. The rows that name one maze or raid are in no row of this
    /// client's table, so they never work.
    /// </summary>
    public static bool WorksIn(in CreateOptionRow row, OptionPlace place)
    {
        return row.Area switch
        {
            AnyPlace => true,
            BattlePlace => place == OptionPlace.Battle,
            QuietPlace => place is OptionPlace.District or OptionPlace.Home,
            HomePlace => place == OptionPlace.Home,
            _ => false
        };
    }

    /// <summary>
    /// Whether the other side is one the option works against; a blow with nobody on the other side fits none.
    /// </summary>
    public static bool WorksAgainst(byte target, in OptionOpponent other)
    {
        if (other.Kind == OptionOpponentKind.None)
        {
            return false;
        }

        switch (target)
        {
            case AnyTarget or EveryoneTarget:
                return true;

            case MonsterTarget:
                return other.Kind == OptionOpponentKind.Monster;

            case PlainMonsterTarget:
                return other.Kind == OptionOpponentKind.Monster && other.Rank <= PlainRankMost;

            case BossTarget:
                return other.Kind == OptionOpponentKind.Monster && other.Rank is >= BossRankLeast and <= RaidBossRank;

            case RaidBossTarget:
                return other.Kind == OptionOpponentKind.Monster && other.Rank == RaidBossRank;

            case >= FirstFactionTarget and <= LastFactionTarget:
                return other.Kind == OptionOpponentKind.Monster && Factions[target - FirstFactionTarget] == other.Faction;

            case PlayerTarget:
                return other.Kind == OptionOpponentKind.Player;

            case > PlayerTarget and < HelperTarget:
                return other.Kind == OptionOpponentKind.Player && target - PlayerTarget == (int)other.Hero;

            case HelperTarget:
                return other.Kind == OptionOpponentKind.Monster && other.Type == HelperType;

            default:
                return false;
        }
    }

    /// <summary>
    /// Whether the situation the option asks for holds.
    /// </summary>
    public static bool SituationHolds(in CreateOptionRow row, in OptionScene scene)
    {
        float number;
        float percent;

        switch (row.Situation)
        {
            case 0:
                return true;

            case OwnerHealth:
                (number, percent) = Measured(scene.Owner.Health, scene.Owner.MaxHealth);
                break;

            case OtherHealth:
                (number, percent) = Measured(scene.Other.Health, scene.Other.MaxHealth);
                break;

            case OwnerSoulGauge:
                (number, percent) = Measured(scene.Owner.SoulGauge, scene.Owner.MaxSoulGauge);
                break;

            case OtherSoulGauge:
                (number, percent) = Measured(scene.Other.SoulGauge, scene.Other.MaxSoulGauge);
                break;

            case OwnerStamina:
                (number, percent) = Measured(scene.Owner.Stamina, scene.Owner.MaxStamina);
                break;

            case OtherStamina:
                (number, percent) = Measured(scene.Other.Stamina, scene.Other.MaxStamina);
                break;

            case OtherSuperArmor:
                (number, percent) = Measured(scene.Other.SuperArmor, scene.Other.MaxSuperArmor);
                break;

            case PartyCount:
                (number, percent) = (scene.PartySize, 0f);
                break;

            case SuperArmorBroken:
                return scene.Other.MaxSuperArmor > 0f && scene.Other.SuperArmor <= 0f;

            case AnyDebuff:
                return scene.OwnerHasState is { } any && Debuffs.Any(any);

            case >= FirstDebuff and < FirstDebuff + 12:
                return scene.OwnerHasState is { } has && has(Debuffs[row.Situation - FirstDebuff]);

            default:
                return false;
        }

        var value = (float)row.SituationValue;

        return row.SituationCompare switch
        {
            NotEmpty => number != 0f || percent != 0f,
            NumberBelow => value > number,
            NumberReaches => number >= value,
            PercentBelow => value > percent,
            PercentReaches => percent >= value,
            _ => false
        };
    }

    private static (float Number, float Percent) Measured(float current, float maximum)
    {
        return (current, maximum > 0f ? current / maximum * PercentScale : 0f);
    }

    /// <summary>
    /// Whether the chance of the option is met: its own chance in percent, and for an option whose value is a chance (a revival)
    /// the value of the item too.
    /// </summary>
    public static bool Rolls(in CreateOptionRow row, float itemValue, Random random)
    {
        if (row.Chance != 0 && random.Next(PercentRange) >= row.Chance)
        {
            return false;
        }

        return row.ValueKind != ValueByItemChance || itemValue > random.Next(PercentRange);
    }

    /// <summary>
    /// What the option is worth: one, the value of the item, or that value as a share of a reference (the value itself when
    /// the option names no reference).
    /// </summary>
    public static float ValueOf(in CreateOptionRow row, float itemValue, float reference)
    {
        return row.ValueKind switch
        {
            ValueOfItem => itemValue,
            ValueShareOfReference => row.Reference == 0 ? itemValue : itemValue / PercentScale * reference,
            _ => 1f
        };
    }

    /// <summary>
    /// Whether the value of the option is a share of a reference, so that the one who applies it must have the number.
    /// </summary>
    public static bool NeedsReference(in CreateOptionRow row) => row.ValueKind == ValueShareOfReference && row.Reference != 0;

    /// <summary>
    /// Whether the effect ends by the clock (milliseconds), at an event, or lasts while the gear is worn.
    /// </summary>
    public static bool EndsByClock(in CreateOptionRow row) => row.Life >= ClockLifeFrom;

    /// <summary>
    /// The condition whose release ends an effect that waits for an event: the life column counts them (1 is the option's own
    /// condition), and none for a life that is not one of them.
    /// </summary>
    public static OptionCondition? ReleasedBy(in CreateOptionRow row)
    {
        return row.Life switch
        {
            1 => (OptionCondition)row.Condition,
            2 => OptionCondition.AttackLands,
            3 => OptionCondition.Damaged,
            4 => OptionCondition.Died,
            5 => OptionCondition.Killed,
            6 => OptionCondition.KnockedDown,
            7 => OptionCondition.KnockedBack,
            8 => OptionCondition.CriticalAttackLands,
            9 => OptionCondition.DamagedCritically,
            10 => OptionCondition.DamageMissed,
            11 => OptionCondition.AttackMissed,
            _ => null
        };
    }

    /// <summary>
    /// Whether the status is one of those the original counts as changing a stat: an event asks for these before the damage of a
    /// blow is worked out and for the others after it.
    /// </summary>
    public static bool IsStatKind(OptionStatus status)
    {
        return status is OptionStatus.Attack or OptionStatus.Defense or OptionStatus.MaxHealth or OptionStatus.MaxSoulGauge or OptionStatus.MaxStamina
            or OptionStatus.StaminaRegen or OptionStatus.MaxSoulVapor or OptionStatus.MoveSpeed or OptionStatus.AttackSpeed or OptionStatus.Accuracy
            or OptionStatus.GrazeDamage or OptionStatus.CriticalChance or OptionStatus.CriticalResist or OptionStatus.DamageReduction or OptionStatus.Evasion
            or OptionStatus.ClassDamageReduction or OptionStatus.CriticalDamage or OptionStatus.Stamina;
    }

    /// <summary>
    /// Whether the status is something that happens once, when the option works.
    /// </summary>
    public static bool IsInstant(OptionStatus status) => status is OptionStatus.Health or OptionStatus.Stamina or OptionStatus.SoulVapor or OptionStatus.Revival or OptionStatus.Reflection or OptionStatus.Gold;

    /// <summary>
    /// Whether the client is told of the effect when it starts and when its time starts again.
    /// </summary>
    public static bool IsTold(OptionStatus status) => status == OptionStatus.SuperArmorDefense;

    /// <summary>
    /// Whether the effect is held on the player for what deals with its blows to read.
    /// </summary>
    public static bool IsHeld(OptionStatus status) => status is OptionStatus.DamageRate or OptionStatus.SuperArmorAttackDecrease;

    /// <summary>
    /// Whether the server does what the status says.
    /// </summary>
    public static bool IsBuilt(OptionStatus status) => StatEffect(status) != 0 || status == OptionStatus.Cooldown || IsInstant(status) || IsTold(status) || IsHeld(status);

    /// <summary>
    /// The statuses that change a stat of the player, as the table of stat effects numbers them, or zero for a status that is not
    /// a stat (a current value, gold, a revival, ...).
    /// </summary>
    public static int StatEffect(OptionStatus status)
    {
        return status switch
        {
            OptionStatus.Attack => StatEffects.PhysicalAttackNumber,
            OptionStatus.Defense => StatEffects.PhysicalDefenseNumber,
            OptionStatus.MaxHealth => StatEffects.HealthNumber,
            OptionStatus.MaxSoulGauge => MaxSoulGaugeNumber,
            OptionStatus.MaxStamina => MaxStaminaNumber,
            OptionStatus.StaminaRegen => StaminaRegenNumber,
            OptionStatus.MaxSoulVapor => MaxSoulVaporNumber,
            OptionStatus.MoveSpeed => StatEffects.MoveSpeedShare,
            OptionStatus.AttackSpeed => StatEffects.AttackSpeedShare,
            OptionStatus.Accuracy => StatEffects.PhysicalAccuracyNumber,
            OptionStatus.GrazeDamage => StatEffects.GrazeDamageNumber,
            OptionStatus.CriticalChance => StatEffects.PhysicalCriticalChanceNumber,
            OptionStatus.CriticalResist => StatEffects.PhysicalCriticalResistNumber,
            OptionStatus.DamageReduction => StatEffects.PhysicalDamageReductionNumber,
            OptionStatus.Evasion => StatEffects.PhysicalEvasionNumber,
            OptionStatus.ClassDamageReduction => ClassDamageReductionNumber,
            OptionStatus.CriticalDamage => StatEffects.PhysicalCriticalDamageNumber,
            _ => 0
        };
    }
}
