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

    public Dictionary<Creature, Dictionary<ulong, int>> DexterityGiven { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<PowerModel, Dictionary<ulong, int>> TemporaryDexterity { get; } = new(ReferenceEqualityComparer.Instance);

    public HashSet<Creature> PendingBlocks { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, GiftedBlock> GiftedBlocks { get; } = new(ReferenceEqualityComparer.Instance);

    public TieTurnsByKey<(ulong Giver, string Source)> BlockGiftTies { get; } = new();

    public Dictionary<Creature, GiftedHit> GiftedHits { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<CardModel, ExtraPlayCredit> ExtraPlays { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<Creature, DebuffBonusTracker.Calc> Calcs { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnKeptOff<Creature> KeptOff { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, IReadOnlyList<DebuffBonusTracker.Amplifier>> WeakSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, Tracker.StrengthSplit> StrengthSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public TurnSplit<Creature, IReadOnlyList<(PowerModel Power, ulong Giver, decimal Multiplier)>> ProtectionSplit { get; } = new(ReferenceEqualityComparer.Instance);

    public AbsorbLedger Absorbed { get; } = new();

    public Dictionary<Creature, List<DirectCallerEntry>> DirectCallers { get; } = new(ReferenceEqualityComparer.Instance);

    public HashSet<Creature> DoomKilled { get; } = new(ReferenceEqualityComparer.Instance);

    public Dictionary<ulong, (int Hp, int Max)> Lows { get; } = new();

    public HashSet<ulong> Fallen { get; } = new();
}

internal sealed class DirectCallerEntry
{
    public AbstractModel? Source { get; }
    public bool Consumed { get; set; }

    public DirectCallerEntry(AbstractModel? source) => Source = source;
}

internal sealed class PoisonTriggerState
{
    public Creature Target { get; }
    public SourceCandidate? TriggerSource { get; }
    public IReadOnlyList<(ulong Player, int Stacks, SourceRef Source)> Accelerants { get; }
    public int TickIndex { get; set; }

    public PoisonTriggerState(Creature target, SourceCandidate? triggerSource,
                              IReadOnlyList<(ulong Player, int Stacks, SourceRef Source)> accelerants)
    {
        Target = target;
        TriggerSource = triggerSource;
        Accelerants = accelerants;
    }
}
