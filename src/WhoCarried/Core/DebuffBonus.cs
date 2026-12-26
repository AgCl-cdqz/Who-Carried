namespace WhoCarried.Core;

public static class DebuffBonus
{
    public static int HpLoss(decimal amount, int block, int hpCap) =>
        hpCap <= 0 ? 0 : Math.Min((int)Math.Max(amount - block, 0m), hpCap);

    public static int HpLossWithPre(decimal amount, int preHp, int block, int hpCap)
    {
        if (amount <= 0m) return 0;
        if (preHp <= 0) return HpLoss(amount, block, hpCap);
        int preLoss = Math.Min(preHp, (int)amount);
        return preLoss + HpLoss(Math.Max(0m, amount - preLoss), block, hpCap);
    }

    public static int HpDifference(decimal more, decimal less, int block, int hpCap) =>
        Math.Max(0, HpLoss(more, block, hpCap) - HpLoss(less, block, hpCap));

    public static int HpDifferenceWithPre(decimal more, decimal less, int preHp, int block, int hpCap) =>
        Math.Max(0, HpLossWithPre(more, preHp, block, hpCap) - HpLossWithPre(less, preHp, block, hpCap));

    public static decimal EffectiveMultiplier(decimal multiplier, decimal teammateShare)
    {
        if (multiplier <= 1m || teammateShare <= 0m) return 1m;
        if (teammateShare >= 1m) return multiplier;
        decimal selfMult = 1m + (multiplier - 1m) * (1m - teammateShare);
        return selfMult > 0m ? multiplier / selfMult : multiplier;
    }

    public static int Bonus(decimal modifiedAmount, decimal multiplier, int blocked, int hpRemoved) =>
        Bonuses(modifiedAmount, new[] { multiplier }, blocked, hpRemoved)[0];

    public static int[] Bonuses(decimal modifiedAmount, IReadOnlyList<decimal> multipliers, int blocked, int hpRemoved,
                                decimal? uncappedAmount = null, decimal? cap = null)
    {
        var none = new int[multipliers.Count];
        if (modifiedAmount <= 0m || hpRemoved <= 0) return none;
        decimal product = 1m;
        foreach (decimal m in multipliers)
            if (m > 1m) product *= m;
        if (product <= 1m) return none;
        decimal without = (uncappedAmount ?? modifiedAmount) / product;
        if (cap is decimal limit) without = Math.Min(without, limit);
        int hpWithout = Math.Min((int)Math.Max(without - blocked, 0m), hpRemoved);
        int extra = Math.Max(0, hpRemoved - hpWithout);
        return SplitIndexed(extra, multipliers.Select(m => m > 1m ? (decimal)Math.Log((double)m) : 0m).ToList());
    }

    public static int[] ReducedCost(decimal modifiedAmount, IReadOnlyList<decimal> multipliers, int block, int hpCap,
                                    decimal? uncappedAmount = null, decimal? cap = null)
    {
        var none = new int[multipliers.Count];
        if (modifiedAmount <= 0m || hpCap <= 0) return none;
        decimal product = 1m;
        foreach (decimal m in multipliers)
            if (m > 0m && m < 1m) product *= m;
        if (product >= 1m) return none;
        decimal full = (uncappedAmount ?? modifiedAmount) / product;
        if (cap is decimal limit) full = Math.Min(full, limit);
        int lost = HpDifference(full, modifiedAmount, block, hpCap);
        return SplitIndexed(lost, multipliers.Select(m => m > 0m && m < 1m ? (decimal)-Math.Log((double)m) : 0m).ToList());
    }

    public static (int[] Multiplicative, int[] Additive) ExtraCost(decimal modifiedAmount, IReadOnlyList<decimal> multipliers,
                                                                   IReadOnlyList<decimal> additives, int block, int hpCap,
                                                                   decimal? uncappedAmount = null, decimal? cap = null,
                                                                   decimal otherMultiplier = 1m, int preHp = 0)
    {
        var noMult = new int[multipliers.Count];
        var noAdd = new int[additives.Count];
        if (modifiedAmount <= 0m || (hpCap <= 0 && preHp <= 0)) return (noMult, noAdd);
        decimal product = 1m;
        foreach (decimal m in multipliers)
            if (m > 1m) product *= m;
        decimal addSum = additives.Sum(a => Math.Max(0m, a));
        if (product <= 1m && addSum <= 0m) return (noMult, noAdd);
        decimal preCap = uncappedAmount ?? modifiedAmount;
        decimal withoutMult = product > 1m ? preCap / product : preCap;
        decimal withoutAll = Math.Max(0m, withoutMult - addSum * Math.Max(0m, otherMultiplier));
        if (cap is decimal limit)
        {
            withoutMult = Math.Min(withoutMult, limit);
            withoutAll = Math.Min(withoutAll, limit);
        }
        int totalExtra = HpDifferenceWithPre(modifiedAmount, withoutAll, preHp, block, hpCap);
        int multExtra = Math.Min(totalExtra, HpDifferenceWithPre(modifiedAmount, withoutMult, preHp, block, hpCap));
        int addExtra = Math.Max(0, totalExtra - multExtra);
        int[] multShares = SplitIndexed(multExtra, multipliers.Select(m => m > 1m ? (decimal)Math.Log((double)m) : 0m).ToList());
        int[] addShares = SplitIndexed(addExtra, additives.Select(a => Math.Max(0m, a)).ToList());
        return (multShares, addShares);
    }

    public static IReadOnlyDictionary<ulong, int> Split(int amount, IReadOnlyList<(ulong Player, int Weight)> weights)
    {
        int[] shares = SplitIndexed(amount, weights.Select(w => (decimal)w.Weight).ToList());
        var result = new Dictionary<ulong, int>();
        for (int i = 0; i < weights.Count; i++)
            if (shares[i] > 0) result[weights[i].Player] = result.GetValueOrDefault(weights[i].Player) + shares[i];
        return result;
    }

    public static int[] SplitIndexed(int amount, IReadOnlyList<decimal> weights)
    {
        var shares = new int[weights.Count];
        decimal total = weights.Sum(w => Math.Max(0m, w));
        if (amount <= 0 || total <= 0m) return shares;
        var exact = weights.Select(w => Math.Max(0m, w) * amount / total).ToArray();
        for (int i = 0; i < shares.Length; i++) shares[i] = (int)Math.Floor(exact[i]);
        int left = amount - shares.Sum();
        foreach (int i in Enumerable.Range(0, shares.Length)
                     .Where(i => weights[i] > 0m)
                     .OrderByDescending(i => exact[i] - Math.Floor(exact[i]))
                     .ThenBy(i => i)
                     .Take(left))
            shares[i] += 1;
        return shares;
    }
}
