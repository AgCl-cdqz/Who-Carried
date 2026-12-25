using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal sealed class Fight
{
    public static Fight Now { get; private set; } = new();

    public static void Reset() => Now = new Fight();

    public Dictionary<Creature, DebuffBonusTracker.PendingHit> BoostedHits { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, Dictionary<ulong, int>> StrengthGiven { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<PowerModel, Dictionary<ulong, int>> TemporaryStrength { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, GiftedHit> GiftedHits { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<CardModel, ExtraPlayCredit> ExtraPlays { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, DebuffBonusTracker.Calc> Calcs { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnKeptOff<Creature> KeptOff { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, IReadOnlyList<DebuffBonusTracker.Amplifier>> WeakSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, Tracker.StrengthSplit> StrengthSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, IReadOnlyList<(PowerModel Power, ulong Giver, decimal Multiplier)>> ProtectionSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public AbsorbLedger Absorbed { get; } = new();

    public Dictionary<Creature, AbstractModel> DirectCallers { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, PoisonTriggerState> PoisonTriggers { get; } = new(ReferenceEqualityComparer.Instance);

    public HashSet<Creature> DoomKilled { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<ulong, (int Hp, int Max)> Lows { get; } = new();

    public HashSet<ulong> Fallen { get; } = new();
}

internal sealed class PoisonTriggerState
{
    public SourceCandidate? TriggerSource { get; }
    public IReadOnlyList<(ulong Player, int Stacks, SourceRef Source)> Accelerants { get; }
    public int TickIndex { get; set; }

    public PoisonTriggerState(SourceCandidate? triggerSource,
                              IReadOnlyList<(ulong Player, int Stacks, SourceRef Source)> accelerants)
    {
        TriggerSource = triggerSource;
        Accelerants = accelerants;
    }
}
