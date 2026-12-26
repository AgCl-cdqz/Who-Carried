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

    [Test]
    public static void AccelerantCreditsTeammateExtraPoisonTicksProportionally()
    {
        var accelerant = new SourceRef(SourceKind.Power, "ACCELERANT_POWER", "Accelerant");
        var pile = new SharedPile();
        pile.Add(1, 20, 20);
        pile.Add(2, 30, 50);
        var accelerants = new (ulong, int, SourceRef)[] { (1, 1, accelerant), (2, 2, accelerant) };

        int directA = 0, directB = 0, bonusA = 0, bonusB = 0;
        for (int tick = 0; tick < 4; tick++)
        {
            int dmg = 50 - tick;
            IReadOnlyDictionary<ulong, int> shares = pile.Credit(dmg, dmg);
            directA += shares[1];
            directB += shares[2];
            foreach (PoisonBonusEntry entry in PoisonBonus.Credits(tick, null, accelerants, shares))
            {
                if (entry.Giver == 1) bonusA += entry.Amount;
                if (entry.Giver == 2) bonusB += entry.Amount;
            }
        }
        Check.Equal(78, directA, "A direct poison across 4 ticks");
        Check.Equal(116, directB, "B direct poison across 4 ticks");
        Check.Equal(29, bonusA, "A Accelerant bonus across 4 ticks");
        Check.Equal(39, bonusB, "B Accelerant bonus across 4 ticks");
    }

    [Test]
    public static void OutbreakPlusAndAccelerantSplitEightPoisonTicksWithoutDoubleCounting()
    {
        var accelerant = new SourceRef(SourceKind.Power, "ACCELERANT_POWER", "Accelerant");
        var outbreak = new SourceRef(SourceKind.Card, "OUTBREAK", "Outbreak");
        var pile = new SharedPile();
        pile.Add(1, 20, 20);
        pile.Add(2, 30, 50);
        pile.Add(1, 12, 62);
        var accelerants = new (ulong, int, SourceRef)[] { (1, 1, accelerant), (2, 2, accelerant) };
        var trigger = new SourceCandidate(outbreak, 1);

        int directA = 0, directB = 0;
        int bonusAOutbreak = 0, bonusAAccel = 0, bonusBAccel = 0;
        int stacks = 62;

        for (int tick = 0; tick < 4; tick++, stacks--)
        {
            IReadOnlyDictionary<ulong, int> shares = pile.Credit(stacks, stacks);
            directA += shares[1];
            directB += shares[2];
            foreach (PoisonBonusEntry entry in PoisonBonus.Credits(tick, trigger, accelerants, shares))
            {
                if (entry.Giver == 1 && entry.Source == outbreak) bonusAOutbreak += entry.Amount;
                else if (entry.Giver == 1 && entry.Source == accelerant) bonusAAccel += entry.Amount;
                else if (entry.Giver == 2 && entry.Source == accelerant) bonusBAccel += entry.Amount;
            }
        }

        Check.Equal(124, directA, "Outbreak 4 ticks A direct");
        Check.Equal(118, directB, "Outbreak 4 ticks B direct");
        Check.Equal(88, bonusAOutbreak, "Outbreak 4 ticks A Outbreak bonus");
        Check.Equal(30, bonusAAccel, "Outbreak 4 ticks A Accelerant bonus");
        Check.Equal(62, bonusBAccel, "Outbreak 4 ticks B Accelerant bonus");

        for (int tick = 0; tick < 4; tick++, stacks--)
        {
            IReadOnlyDictionary<ulong, int> shares = pile.Credit(stacks, stacks);
            directA += shares[1];
            directB += shares[2];
            foreach (PoisonBonusEntry entry in PoisonBonus.Credits(tick, null, accelerants, shares))
            {
                if (entry.Giver == 1 && entry.Source == accelerant) bonusAAccel += entry.Amount;
                else if (entry.Giver == 2 && entry.Source == accelerant) bonusBAccel += entry.Amount;
            }
        }

        Check.Equal(240, directA, "Total 8 ticks A direct");
        Check.Equal(228, directB, "Total 8 ticks B direct");
        Check.Equal(88, bonusAOutbreak, "Total 8 ticks A Outbreak bonus");
        Check.Equal(57, bonusAAccel, "Total 8 ticks A Accelerant bonus");
        Check.Equal(119, bonusBAccel, "Total 8 ticks B Accelerant bonus");
    }

    [Test]
    public static void PoisonTriggerBonusHandlesThreePlayersAndSoloSelfTrigger()
    {
        var accelerant = new SourceRef(SourceKind.Power, "ACCELERANT_POWER", "Accelerant");
        var outbreak = new SourceRef(SourceKind.Card, "OUTBREAK", "Outbreak");
        var shares = new Dictionary<ulong, int> { [2] = 30 };
        var triggerA = new SourceCandidate(outbreak, 1);
        var accelC = new (ulong, int, SourceRef)[] { (3, 2, accelerant) };

        IReadOnlyList<PoisonBonusEntry> baseTick = PoisonBonus.Credits(0, triggerA, accelC, shares);
        Check.Equal(1, baseTick.Count, "base tick credits Outbreak player A");
        Check.Equal(1UL, baseTick[0].Giver, "A gets base tick");
        Check.Equal(30, baseTick[0].Amount, "full 30 on base tick");

        IReadOnlyList<PoisonBonusEntry> extraTick = PoisonBonus.Credits(1, triggerA, accelC, shares);
        Check.Equal(1, extraTick.Count, "extra tick credits Accelerant player C without double counting");
        Check.Equal(3UL, extraTick[0].Giver, "C gets extra tick");
        Check.Equal(30, extraTick[0].Amount, "full 30 on extra tick");

        var soloShares = new Dictionary<ulong, int> { [1] = 30 };
        var accelA = new (ulong, int, SourceRef)[] { (1, 1, accelerant) };
        Check.Equal(0, PoisonBonus.Credits(0, triggerA, accelA, soloShares).Count, "solo base tick gives 0 bonus");
        Check.Equal(0, PoisonBonus.Credits(1, triggerA, accelA, soloShares).Count, "solo extra tick gives 0 bonus");
    }

    [Test]
    public static void ExtraCostRespectsOtherMultipliersLikeWeak()
    {
        var (multWeakOnly, addWeakOnly) = DebuffBonus.ExtraCost(10.5m, Array.Empty<decimal>(), new[] { 4m },
            block: 0, hpCap: 50, otherMultiplier: 0.75m);
        Check.Equal(3, addWeakOnly[0], "(10+4)*0.75=10.5 vs 10*0.75=7.5 costs 3 HP not 4");

        var (multBoth, addBoth) = DebuffBonus.ExtraCost(15.75m, new[] { 1.5m }, new[] { 4m },
            block: 0, hpCap: 50, otherMultiplier: 0.75m);
        Check.Equal(5, multBoth[0], "Vulnerable marginal cost 15 - 10 = 5");
        Check.Equal(3, addBoth[0], "Tainted remaining joint cost 8 - 5 = 3");
        Check.Equal(8, multBoth[0] + addBoth[0], "total joint cost equals 15 - 7 = 8");
    }

    [Test]
    public static void WuppyPreBlockRedirectCarriesOverkillToOwnerBlockAndHp()
    {
        var tracker = new TurnKeptOff<int>();
        decimal?[] sizes = HitSizes.FromFigures(15m, new[] { 0.75m }, 0m, 0.75m, Array.Empty<decimal>());
        TurnKept kept = tracker.Hit(blocker: 1, victim: 1, block: 0, hp: 50, sizes,
            unblockable: false, hasPreVictim: true, preVictim: 99, preHp: 10);
        Check.Equal(5, kept.Weak, "Wuppy takes 10, Weak saves 5 overflow HP on owner");

        var blockedTracker = new TurnKeptOff<int>();
        TurnKept first = blockedTracker.Hit(blocker: 1, victim: 1, block: 10, hp: 50, sizes,
            unblockable: false, hasPreVictim: true, preVictim: 99, preHp: 10);
        Check.Equal(0, first.Weak, "owner block absorbs overflow in both real and what-if");
        decimal?[] secondSizes = HitSizes.FromFigures(10m, Array.Empty<decimal>(), 0m, 1m, Array.Empty<decimal>());
        TurnKept second = blockedTracker.Hit(blocker: 1, victim: 1, block: 5, hp: 50, secondSizes);
        Check.Equal(5, second.Weak, "5 saved owner block from Wuppy overflow carries into next hit");

        var (multPre, _) = DebuffBonus.ExtraCost(21m, new[] { 1.5m }, Array.Empty<decimal>(),
            block: 0, hpCap: 50, preHp: 10);
        Check.Equal(7, multPre[0], "ExtraCost with Wuppy preHp=10 accounts for full 21 - 14 = 7 HP");
    }

    [Test]
    public static void LogReplayPreservesCardSourceKindOnBuffBonusLines()
    {
        var outbreak = new SourceRef(SourceKind.Card, "OUTBREAK", "Outbreak");
        var accelerant = new SourceRef(SourceKind.Power, "ACCELERANT_POWER", "Accelerant");
        string[] lines =
        {
            "Who Carried v2.2.0 - run test-run started 2026-12-26 03:00",
            "player 1 = Alice (Silent) #33aa55",
            "player 2 = Bob (Silent) #3366cc",
            "[F1 A1] fight start: Jaw Worm [monster]",
            "[F1 A1] " + LogReplay.BuffBonusLine("Alice", outbreak, 88, "Bob", "poison tick #1, 62 hp"),
            "[F1 A1] " + LogReplay.BuffBonusLine("Alice", accelerant, 57, "Bob", "poison tick #2, 61 hp"),
            "[F1 A1] fight end",
        };
        LogReplay.Result parsed = LogReplay.Parse(lines);
        PlayerTotals alice = parsed.Stats.Players["1"];
        Check.Equal(88, alice.BuffBonus[outbreak.Key].Amount, "Card:OUTBREAK round-trips with SourceKind.Card");
        Check.Equal(SourceKind.Card, alice.BuffBonus[outbreak.Key].Kind, "Outbreak kind stays Card");
        Check.Equal(57, alice.BuffBonus[accelerant.Key].Amount, "Power:ACCELERANT_POWER round-trips cleanly");
        Check.Equal(SourceKind.Power, alice.BuffBonus[accelerant.Key].Kind, "Accelerant kind stays Power");
    }

    [Test]
    public static void CanonicalPoisonDirectCallerFallsBackToFallbackOwner()
    {
        AttributionResult r = Attribution.Resolve(Facts(
            dealer: null,
            directCaller: new(Poison, null),
            fallback: new(Poison, 2)));
        Check.Equal<ulong?>(2, r.PlayerId, "falls back to live Poison fallback owner");
        Check.Equal(Poison, r.Source, "keeps Poison source");
    }

    [Test]
    public static void EffectiveMultiplierPreservesCrossTermsForDebilitateKnockdownFlankingAndStrength()
    {
        decimal debilOnly = DebuffBonus.EffectiveMultiplier(2.0m, 0.5m);
        Check.Equal(2.0m / 1.5m, debilOnly, "self Vulnerable + teammate Debilitate leaves 1.5x self mult");

        int[] debilBonus = DebuffBonus.Bonuses(28m, new[] { debilOnly }, blocked: 0, hpRemoved: 28);
        Check.Equal(7, debilBonus[0], "teammate Debilitate gets 7 out of 28");
        int strengthBonus = StrengthGift.BonusBesideDebuffs(28m, 4m, 2.0m / debilOnly, debilOnly, debilBonus[0],
            blocked: 0, hpRemoved: 28);
        Check.Equal(6, strengthBonus, "teammate +4 Strength retains self-Vulnerable 1.5x cross-term = 6");

        decimal selfVulnAndDebil = DebuffBonus.EffectiveMultiplier(2.0m, 0m);
        Check.Equal(1m, selfVulnAndDebil, "100% self-applied Vulnerable+Debilitate has 1x teammate multiplier");
        int[] knockFlank = DebuffBonus.Bonuses(80m, new[] { selfVulnAndDebil, 2.0m, 2.0m }, blocked: 0, hpRemoved: 80);
        Check.Equal(0, knockFlank[0], "self Vulnerable+Debilitate claims 0");
        Check.Equal(30, knockFlank[1], "Knockdown gets full 30 out of 60 teammate bonus");
        Check.Equal(30, knockFlank[2], "Flanking gets full 30 out of 60 teammate bonus");

        decimal comboDebuffs = debilOnly * 2.0m;
        int[] comboBonuses = DebuffBonus.Bonuses(56m, new[] { debilOnly, 2.0m }, blocked: 0, hpRemoved: 56);
        int comboStrength = StrengthGift.BonusBesideDebuffs(56m, 4m, 4.0m / comboDebuffs, comboDebuffs,
            comboBonuses[0] + comboBonuses[1], blocked: 0, hpRemoved: 56);
        Check.Equal(10, comboBonuses[0], "Debilitate share in full combo");
        Check.Equal(25, comboBonuses[1], "Knockdown share in full combo");
        Check.Equal(6, comboStrength, "Strength share in full combo");
        Check.Equal(41, comboBonuses[0] + comboBonuses[1] + comboStrength, "exact 56 - 15 = 41 total teammate bonus");
    }

    [Test]
    public static void BlockGiftHandlesMultiHitCardsFrailAndNoBlock()
    {
        Check.Equal(6, BlockGift.Bonus(11m, 6m, 1m, 11), "plain Defend + Fade gives 6 extra block");
        Check.Equal(5, BlockGift.Bonus(8.25m, 6m, 0.75m, 8), "Frail Defend + Fade gives 8 - 3 = 5 extra block");
        Check.Equal(0, BlockGift.Bonus(0m, 6m, 0m, 0), "NoBlock gives 0 extra block");

        var ties = new TieTurnsByKey<(ulong, string)>();
        var gifts = new ((ulong, string), decimal)[] { ((1UL, "DEXTERITY_POWER"), 6m), ((3UL, "STRETCH_POWER"), 6m) };
        int totalA = 0, totalC = 0;
        for (int hit = 0; hit < 2; hit++)
        {
            int extra = BlockGift.Bonus(12m, 12m, 0.75m, 12);
            Check.Equal(9, extra, $"multi-hit block hit {hit + 1} extra under Frail");
            int[] split = ties.Split(extra, gifts);
            totalA += split[0];
            totalC += split[1];
        }
        Check.Equal(9, totalA, "Fade giver gets exact 9 across 2-hit Frail block card");
        Check.Equal(9, totalC, "Stretch giver gets exact 9 across 2-hit Frail block card");
    }

    [Test]
    public static void AssistPileTracksConcoctPoisonDilutionAndDecay()
    {
        var pile = new AssistPile();
        pile.Add(1UL, 3, 3);
        IReadOnlyDictionary<ulong, int> first = pile.Credit(3, 3);
        Check.Equal(3, first[1UL], "pure Concoct poison credits full 3");

        pile.Add(null, 5, 7);
        IReadOnlyDictionary<ulong, int> diluted = pile.Credit(7, 7);
        Check.Equal(2, diluted[1UL], "diluted 2/7 Concoct poison credits 2 not 7");

        IReadOnlyDictionary<ulong, int> decayed = pile.Credit(6, 6);
        Check.Equal(2, decayed[1UL], "decayed 6 * 2/7 = 1.71 rounds to 2");

        var twoGivers = new AssistPile();
        twoGivers.Add(new (ulong?, int)[] { (1UL, 3), (3UL, 3) }, 6);
        IReadOnlyDictionary<ulong, int> split = twoGivers.Credit(6, 6);
        Check.Equal(3, split[1UL], "first Concoct giver gets 3");
        Check.Equal(3, split[3UL], "second Concoct giver gets 3");
    }
}
