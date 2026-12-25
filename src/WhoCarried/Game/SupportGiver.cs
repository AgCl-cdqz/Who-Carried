using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal static class SupportGiver
{
    public static ulong? Find(IRunState? run, ulong? named = null, bool cardsCount = true)
    {
        AbstractModel? activeEffect = SupportSources.Running ?? EffectSources.Running;
        ulong? turnEffect = activeEffect != null ? FactsExtractor.Candidate(activeEffect).OwnerId : null;
        IReadOnlyCollection<ulong>? midEffect = MidEffect(run);
        ulong? actionOwner = null;
        // Only asked on a game without the card-effect check; a missing member there shouldn't lose the gift.
        if (midEffect == null)
        {
            try { actionOwner = GameCompat.RunningActionOwner(); }
            catch (Exception) { }
        }
        else if (midEffect.Count > 1 && cardsCount)
        {
            actionOwner = VerifiedActionOwner();
            if (actionOwner != null) midEffect = null;
        }
        return SupportCredit.Giver(named, turnEffect, midEffect, actionOwner, cardsCount);
    }

    public static string Running()
    {
        if ((SupportSources.Running ?? EffectSources.Running) is AbstractModel effect) return effect.Id.Entry;
        try { return GameCompat.RunningActionSource() ?? "?"; }
        catch (Exception) { return "?"; }
    }

    private static ulong? VerifiedActionOwner()
    {
        try
        {
            if (SelfFire.Caller() is not AbstractModel caller) return null;
            string? actionSource = GameCompat.RunningActionSource();
            return actionSource != null && string.Equals(actionSource, caller.Id.Entry, StringComparison.Ordinal)
                ? GameCompat.RunningActionOwner()
                : null;
        }
        catch (Exception) { return null; }
    }

    private static IReadOnlyCollection<ulong>? MidEffect(IRunState? run)
    {
        if (run == null || GameCompat.ExecutingCardOrPotion is not { } executing) return null;
        return run.Players.Where(p => executing(p)).Select(p => p.NetId).ToList();
    }
}
