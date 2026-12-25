using WhoCarried.Core;

namespace WhoCarried.Tests;

public static class CustomAttributionTests
{
    private static readonly SourceRef Strike = new(SourceKind.Card, "STRIKE_IRONCLAD", "Strike");
    private static readonly SourceRef SleightOfFlesh = new(SourceKind.Power, "SLEIGHT_OF_FLESH_POWER", "Sleight of Flesh");
    private static readonly SourceRef Strangle = new(SourceKind.Power, "STRANGLE_POWER", "Strangle");
    private static readonly SourceRef Demise = new(SourceKind.Power, "DEMISE_POWER", "Demise");
    private static readonly SourceRef Poison = new(SourceKind.Power, "POISON_POWER", "Poison");
    private static readonly SourceRef LetterOpener = new(SourceKind.Relic, "LETTER_OPENER", "Letter Opener");

    private static DamageFacts Facts(ulong? dealer = null, SourceCandidate? card = null, SourceCandidate? stack = null,
                                     SourceCandidate? fallback = null, SourceCandidate? effect = null,
                                     SourceCandidate? directCaller = null) =>
        new(HpRemoved: 9, Blocked: 0, TargetIsEnemy: true, TargetPlayerId: null, DealerPlayerId: dealer,
            Pet: null, Card: card, StackTop: stack, Fallback: fallback, Effect: effect, DirectCaller: directCaller);

    [Test]
    public static void DirectCallerBeatsStackTopForReactivePowers()
    {
        AttributionResult sleight = Attribution.Resolve(Facts(
            dealer: 1,
            stack: new(Strike, 1),
            directCaller: new(SleightOfFlesh, 1)));
        Check.Equal<ulong?>(1, sleight.PlayerId, "Sleight of Flesh player");
        Check.Equal(SleightOfFlesh, sleight.Source, "Sleight of Flesh beats Strike on stack");

        AttributionResult strangle = Attribution.Resolve(Facts(
            dealer: null,
            stack: new(Strike, 1),
            directCaller: new(Strangle, 2)));
        Check.Equal<ulong?>(2, strangle.PlayerId, "Strangle credits applier not card player");
        Check.Equal(Strangle, strangle.Source, "Strangle beats triggering card");
    }

    [Test]
    public static void DirectCallerWithoutOwnerFallsBackToStackOrEffectOwner()
    {
        AttributionResult relic = Attribution.Resolve(Facts(
            dealer: null,
            stack: new(Strike, 3),
            directCaller: new(LetterOpener, null)));
        Check.Equal<ulong?>(3, relic.PlayerId, "falls back to stack owner");
        Check.Equal(LetterOpener, relic.Source, "keeps direct caller source");
    }

    [Test]
    public static void LiveEffectAttributesDemiseAndBlocksPoisonFallback()
    {
        AttributionResult demise = Attribution.Resolve(Facts(
            dealer: null,
            effect: new(Demise, 2),
            fallback: new(Poison, 1)));
        Check.Equal<ulong?>(2, demise.PlayerId, "Demise applier");
        Check.Equal(Demise, demise.Source, "Demise beats Poison fallback");

        AttributionResult enemyEffect = Attribution.Resolve(Facts(
            dealer: null,
            effect: new(Demise, null),
            fallback: new(Poison, 1)));
        Check.True(enemyEffect.PlayerId == null, "unowned effect credits nobody");
        Check.Equal(Demise, enemyEffect.Source, "keeps effect source");
    }

    [Test]
    public static void IntangibleCapPreventsFakeBonusAndKeptOff()
    {
        int[] vulnBonus = DebuffBonus.Bonuses(1m, new[] { 1.5m }, blocked: 0, hpRemoved: 1, uncappedAmount: 15m, cap: 1m);
        Check.Equal(0, vulnBonus[0], "Intangible caps without-vuln damage to 1 so vuln adds 0");

        int[] partialCap = DebuffBonus.Bonuses(5m, new[] { 1.5m }, blocked: 0, hpRemoved: 5, uncappedAmount: 6m, cap: 5m);
        Check.Equal(1, partialCap[0], "cap still credits real difference when without-debuff drops below cap");

        int gift = StrengthGift.Bonus(1m, gifted: 5m, multiplier: 1m, blocked: 0, hpRemoved: 1, uncappedAmount: 15m, cap: 1m);
        Check.Equal(0, gift, "Intangible suppresses fake strength gift bonus");

        int giftBeside = StrengthGift.BonusBesideDebuffs(1m, gifted: 5m, multiplier: 1m, debuffs: 1.5m, debuffClaimed: 0,
            blocked: 0, hpRemoved: 1, uncappedAmount: 15m, cap: 1m);
        Check.Equal(0, giftBeside, "Intangible suppresses fake strength gift beside debuffs");

        decimal?[] sizes = HitSizes.FromFigures(1m, new[] { 0.75m }, removed: 4m, multiplier: 0.75m,
            new[] { 0.5m }, cap: 1m);
        for (int i = 0; i < sizes.Length; i++)
            Check.Equal(1m, sizes[i]!.Value, $"capped version {i}");

        var tracker = new TurnKeptOff<int>();
        TurnKept kept = tracker.Hit(blocker: 1, victim: 1, block: 0, hp: 50, sizes);
        Check.Equal(0, kept.Weak, "capped Weak kept-off is 0");
        Check.Equal(0, kept.StrengthLoss, "capped StrengthLoss kept-off is 0");
        Check.Equal(0, kept.Protection, "capped Protection kept-off is 0");
    }

    [Test]
    public static void SelfAppliedDebuffPreservesCrossTermForAdditiveGift()
    {
        int selfVulnGift = StrengthGift.BonusBesideDebuffs(
            amount: 15m, gifted: 4m, multiplier: 1.5m, debuffs: 1m, debuffClaimed: 0, blocked: 0, hpRemoved: 15);
        Check.Equal(6, selfVulnGift, "self Vulnerable lets additive giver keep the 4 * 1.5 = 6 bonus");

        int teammateVulnGift = StrengthGift.BonusBesideDebuffs(
            amount: 15m, gifted: 4m, multiplier: 1m, debuffs: 1.5m, debuffClaimed: 5, blocked: 0, hpRemoved: 15);
        Check.Equal(4, teammateVulnGift, "teammate Vulnerable claims 5 and additive giver claims remaining 4");
    }

    [Test]
    public static void UnblockableHitDoesNotConsumePlayerBlock()
    {
        var tracker = new TurnKeptOff<int>();
        decimal?[] firstSizes = HitSizes.FromFigures(6m, new[] { 0.75m }, 0m, 0.75m, Array.Empty<decimal>());
        TurnKept first = tracker.Hit(blocker: 1, victim: 1, block: 10, hp: 50, firstSizes, unblockable: true);
        Check.Equal(2, first.Weak, "unblockable hit bypasses block so Weak saves 2 HP");
        Check.Equal(0, first.WeakBlock, "unblockable hit reports 0 effective block");

        decimal?[] secondSizes = HitSizes.FromFigures(12m, new[] { 0.75m }, 0m, 0.75m, Array.Empty<decimal>());
        TurnKept second = tracker.Hit(blocker: 1, victim: 1, block: 10, hp: 44, secondSizes, unblockable: false);
        Check.Equal(4, second.Weak, "block remains intact for subsequent normal hit");
        Check.Equal(10, second.WeakBlock, "what-if version still has full 10 block");
    }

    [Test]
    public static void ReducedCostCapsByBlockAndHpAndSplitsJointly()
    {
        int[] blocked = DebuffBonus.ReducedCost(12m, new[] { 0.75m }, block: 14, hpCap: 50);
        Check.Equal(2, blocked[0], "only damage past enemy block counts as cost");

        int[] lowHp = DebuffBonus.ReducedCost(12m, new[] { 0.75m }, block: 0, hpCap: 1);
        Check.Equal(0, lowHp[0], "lethal hit regardless of Weak costs 0 extra HP");

        int[] joint = DebuffBonus.ReducedCost(9m, new[] { 0.75m, 0.75m }, block: 0, hpCap: 50);
        Check.Equal(7, joint[0] + joint[1], "two reductions split exact joint 7 HP loss without double counting");
        Check.Equal(4, joint[0], "first reduction share");
        Check.Equal(3, joint[1], "second reduction share");

        int[] capped = DebuffBonus.ReducedCost(1m, new[] { 0.75m }, block: 0, hpCap: 50, uncappedAmount: 9m, cap: 1m);
        Check.Equal(0, capped[0], "Intangible cap suppresses fake reduced cost");
    }

    [Test]
    public static void ExtraCostSplitsMultiplicativeAndAdditiveWithoutDoubleCounting()
    {
        var (mult, add) = DebuffBonus.ExtraCost(21m, new[] { 1.5m }, new[] { 4m }, block: 0, hpCap: 50);
        Check.Equal(7, mult[0], "Vulnerable adds 7 past additive (21 - 14)");
        Check.Equal(4, add[0], "Tainted adds 4 (14 - 10)");

        var (multBlocked, addBlocked) = DebuffBonus.ExtraCost(21m, new[] { 1.5m }, new[] { 4m }, block: 15, hpCap: 50);
        Check.Equal(6, multBlocked[0], "block caps total extra cost to actual 6 HP lost");
        Check.Equal(0, addBlocked[0], "additive portion fully absorbed by block");

        var (multHpCap, addHpCap) = DebuffBonus.ExtraCost(21m, new[] { 1.5m }, new[] { 4m }, block: 5, hpCap: 5);
        Check.Equal(0, multHpCap[0], "HP cap prevents claiming lethal overkill");
        Check.Equal(0, addHpCap[0], "HP cap prevents claiming additive lethal overkill");

        var (multCapped, addCapped) = DebuffBonus.ExtraCost(1m, new[] { 1.5m }, new[] { 4m }, block: 0, hpCap: 50,
            uncappedAmount: 21m, cap: 1m);
        Check.Equal(0, multCapped[0], "Intangible cap suppresses multiplicative extra cost");
        Check.Equal(0, addCapped[0], "Intangible cap suppresses additive extra cost");
    }
}
