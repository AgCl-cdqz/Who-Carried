using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal static class DexterityGifts
{
    public static void OnPowerChanged(PowerModel power, decimal amount, Creature? applier)
    {
        Creature? owner = power.Owner;
        if (owner == null || owner.IsEnemy || FactsExtractor.PlayerIdOf(owner) is not ulong recipient) return;
        int change = (int)Math.Round(amount);
        if (change == 0) return;
        if (power is TemporaryDexterityPower && power.Type == PowerType.Buff)
        {
            if (change < 0) return;
            ulong from = Giver(applier, recipient, owner, change) ?? recipient;
            Dictionary<ulong, int> parts = Parts(power);
            parts[from] = parts.GetValueOrDefault(from) + change;
            if (from != recipient) Adjust(owner, from, -change);
        }
        else if (power is DexterityPower && Giver(applier, recipient, owner, change) is ulong giver)
            Adjust(owner, giver, change);
    }

    private static Dictionary<ulong, int> Parts(PowerModel power)
    {
        Dictionary<PowerModel, Dictionary<ulong, int>> all = Fight.Now.TemporaryDexterity;
        if (!all.TryGetValue(power, out Dictionary<ulong, int>? parts)) all[power] = parts = new();
        return parts;
    }

    private static ulong? Giver(Creature? applier, ulong recipient, Creature owner, int change)
    {
        if (FactsExtractor.PlayerIdOf(applier) is ulong named && named != recipient) return named;
        if (change <= 0) return null;
        return EffectSources.Running is PowerModel acting && acting.Owner == owner &&
               FactsExtractor.PlayerIdOf(acting.Applier) is ulong teammate && teammate != recipient
            ? teammate
            : null;
    }

    private static void Adjust(Creature owner, ulong giver, int delta)
    {
        Dictionary<Creature, Dictionary<ulong, int>> ledger = Fight.Now.DexterityGiven;
        if (!ledger.TryGetValue(owner, out Dictionary<ulong, int>? byGiver)) ledger[owner] = byGiver = new();
        byGiver[giver] = byGiver.GetValueOrDefault(giver) + delta;
    }

    public static IReadOnlyList<(ulong Giver, decimal Dexterity)> At(Creature holder)
    {
        if (FactsExtractor.PlayerIdOf(holder) is not ulong self) return Array.Empty<(ulong, decimal)>();
        var gifts = new Dictionary<ulong, int>();
        if (Fight.Now.DexterityGiven.TryGetValue(holder, out Dictionary<ulong, int>? lasting))
            foreach ((ulong giver, int n) in lasting) gifts[giver] = gifts.GetValueOrDefault(giver) + n;
        foreach (PowerModel p in holder.Powers.Where(p => p is TemporaryDexterityPower && p.Type == PowerType.Buff && p.Amount > 0))
        {
            int recorded = Fight.Now.TemporaryDexterity.TryGetValue(p, out Dictionary<ulong, int>? parts) ? parts.Values.Sum() : 0;
            if (recorded > 0)
            {
                foreach ((ulong giver, int n) in parts!)
                    if (giver != self && n > 0)
                        gifts[giver] = gifts.GetValueOrDefault(giver) + (int)Math.Round((decimal)n * p.Amount / recorded);
            }
            else if (FactsExtractor.PlayerIdOf(p.Applier) is ulong giver && giver != self)
                gifts[giver] = gifts.GetValueOrDefault(giver) + p.Amount;
        }
        return StrengthGift.Scale(gifts.Select(kv => (kv.Key, kv.Value)).ToList(), holder.GetPowerAmount<DexterityPower>());
    }
}

internal sealed record GiftedBlock(Creature Target, decimal ModifiedAmount, decimal Multiplier,
                                   IReadOnlyList<AdditiveGift> Gifts);
