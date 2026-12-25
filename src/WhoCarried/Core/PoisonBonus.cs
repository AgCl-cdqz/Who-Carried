namespace WhoCarried.Core;

public readonly record struct PoisonBonusEntry(ulong Giver, SourceRef Source, int Amount, ulong PoisonOwner);

public static class PoisonBonus
{
    public static IReadOnlyList<PoisonBonusEntry> Credits(
        int tickIndex,
        SourceCandidate? triggerSource,
        IReadOnlyList<(ulong Player, int Stacks, SourceRef Source)> accelerants,
        IReadOnlyDictionary<ulong, int> poisonShares)
    {
        var entries = new List<PoisonBonusEntry>();
        foreach ((ulong poisonOwner, int hp) in poisonShares)
        {
            if (hp <= 0) continue;
            if (tickIndex <= 0)
            {
                if (triggerSource is { OwnerId: ulong triggerPlayer } && triggerPlayer != poisonOwner)
                    entries.Add(new PoisonBonusEntry(triggerPlayer, triggerSource.Source, hp, poisonOwner));
                continue;
            }
            if (accelerants.Count == 0)
            {
                if (triggerSource is { OwnerId: ulong triggerPlayer } && triggerPlayer != poisonOwner)
                    entries.Add(new PoisonBonusEntry(triggerPlayer, triggerSource.Source, hp, poisonOwner));
                continue;
            }
            int[] shares = DebuffBonus.SplitIndexed(hp, accelerants.Select(a => (decimal)Math.Max(0, a.Stacks)).ToList());
            for (int i = 0; i < accelerants.Count; i++)
            {
                int share = shares[i];
                if (share <= 0) continue;
                (ulong player, _, SourceRef source) = accelerants[i];
                if (player != poisonOwner)
                    entries.Add(new PoisonBonusEntry(player, source, share, poisonOwner));
                else if (triggerSource is { OwnerId: ulong triggerPlayer } && triggerPlayer != poisonOwner)
                    entries.Add(new PoisonBonusEntry(triggerPlayer, triggerSource.Source, share, poisonOwner));
            }
        }
        return entries;
    }
}
