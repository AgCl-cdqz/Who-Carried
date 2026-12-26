using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal static class Tracker
{
    private static RunStats _stats = new();
    private static readonly RunOrigin _origin = new();
    private static IRunState? _run;
    private static EventLog? _log;
    private static EventLog? _modLog;
    private static RunFolders _runs = new("");
    private static string? _runDir;
    private static string _dataDir = "";
    private static Dictionary<ulong, string> _names = new();

    public static RunStats Stats => _stats;

    public static event Action? Changed;

    private static void Touch()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) { LogError("Changed", e); }
    }

    public static IRunState? CurrentRun => _run;
    public static string? RunDir => _runDir;
    public static RunFolders? Runs => _runs;

    public static string DataDir => _dataDir;

    public static void Note(string line) => _log?.Write(line);

    private static string? StatsPath => _runDir == null ? null : Path.Combine(_runDir, RunFolders.StatsFile);

    private static string Where => _run == null ? "[--]" : $"[F{_run.TotalFloor} A{_run.CurrentActIndex + 1}]";

    public static void Init(string modDir)
    {
        _dataDir = Path.GetFullPath(Godot.ProjectSettings.GlobalizePath("user://WhoCarried"));
        string oldDir = Path.Combine(modDir, "data");
        (int moved, string? error) = DataFolderMove.Run(oldDir, _dataDir);
        try { Directory.CreateDirectory(_dataDir); }
        catch (Exception e) { Log.Error($"[WhoCarried] can't make {_dataDir}: {e.Message}"); }
        _runs = new RunFolders(Path.Combine(_dataDir, "runs"));
        (int runFiles, string? runError) = OldRunFiles.Move(_dataDir, _runs);

        _modLog = new EventLog(Path.Combine(_dataDir, "mod.log"));
        string started = DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        try { _modLog.Reset($"Who Carried v{ModEntry.Version} - game started {started}"); }
        catch (Exception e) { Log.Warn($"[WhoCarried] can't start mod.log: {e.Message}"); }
        _log = _modLog;
        if (moved > 0) _modLog.Write($"moved {moved} files here from {oldDir}");
        if (error != null) Log.Warn($"[WhoCarried] moving files from {oldDir}: {error}");
        if (runFiles > 0) _modLog.Write($"moved {runFiles} run files into {_runs.Root}");
        if (runError != null) _modLog.Write($"moving run files into {_runs.Root}: {runError}");
    }

    public static void OnRunSetUp(bool saved)
    {
        if (saved) _origin.SetUpSaved();
        else _origin.SetUpNew();
    }

    public static void OnRunStarted(IRunState run)
    {
        CardCreationSources.NewFight();
        SupportSources.NewFight();
        PotionUse.NewFight();
        ResetScopes();
        _run = run;
        string key = GameReader.RunKey(run);
        bool loaded = _origin.TakeLoadedFromSave(GameReader.ReloadCount());
        _log = _modLog;
        RunFolders.Resumable? resumed = _runs.FindResumable(key, loaded);
        if (resumed != null)
        {
            _stats = resumed.Stats;
            _runDir = resumed.Folder;
        }
        else
        {
            _stats = new RunStats { RunKey = key };
            try { _runDir = _runs.Create(key, DateTime.Now); }
            catch (Exception e)
            {
                _runDir = null;
                LogError("making the run's folder", e);
            }
        }
        _log = _runDir != null ? new EventLog(Path.Combine(_runDir, RunFolders.LogFile)) : _modLog;
        Save();
        _log?.Write(resumed == null
            ? LogReplay.HeaderLine(ModEntry.Version, key, DateTime.Now)
            : LogReplay.ResumedLine(key, _stats.Fights.Count));

        IReadOnlyList<PlayerInfo> players = GameReader.Players(run);
        _names = players.ToDictionary(p => p.NetId, p => p.Name);
        foreach (PlayerInfo p in players)
            _log?.Write($"player {p.NetId} = {p.Name} ({p.Character}) #{p.ColorHex}");

        WriteRunInfo(run, key);
        int pruned = _runs.Prune(RunFolders.Keep, _runDir, problem => _log?.Write($"can't delete an old run: {problem}"));
        if (pruned > 0) _log?.Write($"deleted {pruned} old runs, keeping the last {RunFolders.Keep}");
    }

    private static void WriteRunInfo(IRunState run, string key)
    {
        RunInfo info = GameReader.ReadRunInfo(run, key, ModEntry.Version);
        _log?.Write(RunInfo.ModsLine(info.Mods));
        if (_runDir == null) return;
        try { RunInfo.Save(info, Path.Combine(_runDir, RunFolders.InfoFile)); }
        catch (Exception e) { LogError("run.json", e); }
    }

    public static void OnCombatStart(IRunState run, ICombatState? combat)
    {
        _run ??= run;
        Fight.Reset();
        EffectSources.NewFight();
        CardCreationSources.NewFight();
        SupportSources.NewFight();
        PotionUse.NewFight();
        ResetScopes();
        string label = GameReader.EncounterLabel(combat);
        string room = GameReader.RoomType(run);
        _stats.BeginFight(run.CurrentActIndex + 1, run.TotalFloor, label, room);
        _log?.Write(room.Length > 0 ? $"{Where} fight start: {label} [{room}]" : $"{Where} fight start: {label}");
        Touch();
    }

    public static void OnDamage(PlayerChoiceContext? context, Creature? dealer, DamageResult result, Creature target,
                                CardModel? cardSource)
    {
        AbstractModel? effect = EffectSources.DamageSource ?? EffectSources.Running;
        AbstractModel? directCaller = SelfFire.Take(target);
        DamageFacts facts = FactsExtractor.Extract(context, dealer, result, target, cardSource, effect, directCaller);
        DebuffBonusTracker.PendingHit? boosted = DebuffBonusTracker.Take(target);
        Fight.Now.GiftedHits.Remove(target, out GiftedHit? gifted);
        (int absorbed, IReadOnlyList<string> layers) = AbsorbLayers.Take(target);
        if (!Attribution.Counts(facts))
        {
            AttributionResult hitter = Attribution.Resolve(facts);
            _log?.Write($"{Where} " + LogReplay.NotCountedLine(NameOf(hitter.PlayerId), hitter.Source, facts.HpRemoved,
                facts.Blocked + absorbed, Describe(target)));
            return;
        }
        if (absorbed > 0)
            _log?.Write($"{Where} armour on {Describe(target)} ate {absorbed} hp" +
                        (layers.Count > 0 ? $" ({string.Join(", ", layers)})" : ""));
        if (facts.TargetIsEnemy)
        {
            AttributionResult who = Attribution.Resolve(facts);
            if (effect != null && facts.Effect != null && facts.Card == null && facts.StackTop == null)
                _log?.Write($"{Where} effect source {EffectSources.InstanceId(effect)}{PowerSides(effect)} -> {NameOf(who.PlayerId)}");
            PoisonPower? poisonTick = FactsExtractor.PoisonTick(facts, dealer, target, effect, directCaller);
            int poisonTickIndex = AdvancePoisonTrigger(target, poisonTick, out PoisonTriggerState? poisonTrigger);
            if (poisonTick != null && facts.HpRemoved > 0 && SplitPoison(poisonTick, facts.HpRemoved) is { } shares)
            {
                foreach ((ulong player, int hp) in shares) RecordHit(player, who.Source, hp, 0, target, dealer, context);
                if (absorbed > 0) _stats.RecordDamage(who.PlayerId, who.Source, 0, absorbed);
                int triggerClaimed = poisonTrigger != null ? CreditPoisonTrigger(poisonTrigger, poisonTickIndex, shares, facts.HpRemoved) : 0;
                CreditConcoctPoison(poisonTick, facts.HpRemoved, triggerClaimed, who.PlayerId);
            }
            else
            {
                RecordHit(who.PlayerId, who.Source, facts.HpRemoved, facts.Blocked + absorbed, target, dealer, context);
            }
            (int debuffClaimed, decimal creditedDebuffMult) = boosted != null ? CreditDebuffBonus(boosted, facts, who.PlayerId) : (0, 1m);
            int strengthClaimed = gifted != null && ReferenceEquals(gifted.Dealer, dealer)
                ? CreditStrengthGift(gifted, creditedDebuffMult, debuffClaimed, facts, who.PlayerId)
                : 0;
            CreditExtraPlay(cardSource, facts, debuffClaimed + strengthClaimed, who.PlayerId);
        }
        else if (facts.TargetPlayerId is ulong targetPlayer)
        {
            _stats.RecordBlocked(targetPlayer, facts.Blocked + absorbed);
            if (target.Player == null && dealer is { IsEnemy: true } && facts.HpRemoved > 0)
            {
                _stats.RecordPetTanked(targetPlayer, facts.HpRemoved);
                _log?.Write($"{Where} " + LogReplay.PetTookLine(NameOf(targetPlayer), target.Monster?.Id.Entry ?? "?",
                    facts.HpRemoved, Describe(dealer)));
            }
        }
        if (target.Player is Player hurt) NoteHp(hurt.NetId, target.CurrentHp, target.MaxHp);
        Touch();
    }

    private static void RecordHit(ulong? player, SourceRef source, int hp, int blocked, Creature target, Creature? dealer,
                                  PlayerChoiceContext? context)
    {
        _stats.RecordDamage(player, source, hp, blocked);
        _log?.Write($"{Where} {NameOf(player)} <- {source.Kind}:{source.Id} ({source.Label}) " +
                    $"{hp} hp | target {Describe(target)}, blocked {blocked}, " +
                    $"dealer {Describe(dealer)}, stack [{StackIds(context)}]");
    }

    private static IReadOnlyDictionary<ulong, int>? SplitPoison(PoisonPower poison, int hpRemoved)
    {
        try
        {
            return DebuffBonusTracker.SplitPile(poison, hpRemoved);
        }
        catch (Exception e)
        {
            LogError("poison split", e);
            return null;
        }
    }

    private static readonly EffectScopes ActiveCards = new();
    private static readonly EffectScopes PoisonTriggerScopes = new();

    private static void ResetScopes()
    {
        ActiveCards.NewFight();
        PoisonTriggerScopes.NewFight();
    }

    public static EffectScopes.Frame BeginCardPlay(CardModel card) => ActiveCards.EnterEffect(card);

    public static void EndCardPlay(EffectScopes.Frame frame, Task? result) => ActiveCards.LeaveEffect(frame, result);

    private static SourceCandidate? ActiveCardMatching(CardModel callerCard)
    {
        if (ActiveCards.Effect is CardModel active && active.Id.Entry == callerCard.Id.Entry &&
            FactsExtractor.Candidate(active) is { OwnerId: not null } liveCard)
            return liveCard;
        if (GameCompat.RunningCardContext() is PlayerChoiceContext cardContext &&
            FactsExtractor.StackTop(cardContext) is { OwnerId: not null } playing &&
            playing.Source.Id == callerCard.Id.Entry)
            return playing;
        return null;
    }

    public static EffectScopes.Frame? BeginPoisonTrigger(PoisonPower poison)
    {
        if (poison.Owner is not { IsEnemy: true } target) return null;
        SourceCandidate? triggerSource = null;
        AbstractModel? caller = SelfFire.Caller(typeof(PoisonPower));
        if (caller is CardModel callerCard)
        {
            triggerSource = ActiveCardMatching(callerCard);
        }
        else if (caller != null)
        {
            AbstractModel? running = SupportSources.Running ?? EffectSources.Running;
            if (running != null && running.Id.Entry == caller.Id.Entry &&
                FactsExtractor.Candidate(running) is { OwnerId: not null } candidate)
                triggerSource = candidate;
            else if (caller is RelicModel kind && _run != null)
            {
                List<RelicModel> held = _run.Players.SelectMany(p => p.Relics).Where(r => r.GetType() == kind.GetType()).ToList();
                if (held.Count == 1) triggerSource = FactsExtractor.Candidate(held[0]);
            }
        }
        var accelerants = new List<(ulong Player, int Stacks, SourceRef Source)>();
        if (target.CombatState != null)
        {
            foreach (Creature opponent in target.CombatState.GetOpponentsOf(target))
            {
                if (!opponent.IsAlive) continue;
                if (opponent.GetPower<AccelerantPower>() is { Amount: > 0 } acc &&
                    FactsExtractor.PlayerIdOf(opponent) is ulong playerId)
                    accelerants.Add((playerId, acc.Amount, FactsExtractor.Candidate(acc).Source));
            }
        }
        if (triggerSource == null && accelerants.Count == 0) return null;
        var state = new PoisonTriggerState(target, triggerSource, accelerants);
        return PoisonTriggerScopes.EnterEffect(state);
    }

    public static void EndPoisonTrigger(EffectScopes.Frame frame, Task? result) =>
        PoisonTriggerScopes.LeaveEffect(frame, result);

    private static int AdvancePoisonTrigger(Creature target, PoisonPower? poisonTick, out PoisonTriggerState? state)
    {
        state = null;
        if (poisonTick == null || PoisonTriggerScopes.Effect is not PoisonTriggerState active ||
            !ReferenceEquals(active.Target, target)) return 0;
        state = active;
        return state.TickIndex++;
    }

    private static int CreditPoisonTrigger(PoisonTriggerState state, int tickIndex,
                                           IReadOnlyDictionary<ulong, int> poisonShares, int totalHp)
    {
        IReadOnlyList<PoisonBonusEntry> credits = PoisonBonus.Credits(tickIndex, state.TriggerSource, state.Accelerants, poisonShares);
        int claimed = 0;
        foreach (PoisonBonusEntry entry in credits)
        {
            _stats.RecordBuffBonus(entry.Giver, entry.Source, entry.Amount);
            claimed += entry.Amount;
            _log?.Write($"{Where} " + LogReplay.BuffBonusLine(NameOf(entry.Giver), entry.Source, entry.Amount,
                NameOf(entry.PoisonOwner), $"poison tick #{tickIndex + 1}, {totalHp} hp"));
        }
        return claimed;
    }

    private static SourceRef ConcoctSource => new(SourceKind.Power, "CONCOCT_POWER",
        GameText.Native("powers", "CONCOCT_POWER.title", "Concoct"));

    private static void CreditConcoctPoison(PoisonPower poison, int totalHp, int alreadyClaimed, ulong? primaryOwner)
    {
        int available = Math.Max(0, totalHp - alreadyClaimed);
        if (available <= 0 || DebuffBonusTracker.CreditConcoctPoison(poison, available) is not { Count: > 0 } credits) return;
        SourceRef source = ConcoctSource;
        foreach ((ulong giver, int amount) in credits)
        {
            if (amount <= 0) continue;
            _stats.RecordBuffBonus(giver, source, amount);
            _log?.Write($"{Where} " + LogReplay.BuffBonusLine(NameOf(giver), source, amount,
                NameOf(primaryOwner), $"concoct poison, {totalHp} hp"));
        }
    }

    private static void RecordConcoctOnPoison(PoisonPower poison, int stacks, ulong? applierPlayer)
    {
        if (SupportSources.Running is ConcoctPower concoct)
        {
            ulong? holder = FactsExtractor.PlayerIdOf(concoct.Owner) ?? applierPlayer;
            var parts = new List<(ulong? Giver, int Stacks)>();
            if (DebuffBonusTracker.BuffStacksOn(concoct) is var (players, total) && total > 0 && players.Count > 0)
            {
                var weights = new List<(ulong? Giver, decimal Weight)>();
                int known = 0;
                foreach ((ulong player, int weight) in players)
                {
                    if (weight <= 0) continue;
                    known += weight;
                    weights.Add((player == holder ? null : player, weight));
                }
                if (total > known) weights.Add((null, total - known));
                int[] split = DebuffBonus.SplitIndexed(stacks, weights.Select(w => w.Weight).ToList());
                for (int i = 0; i < weights.Count; i++)
                    if (split[i] > 0) parts.Add((weights[i].Giver, split[i]));
            }
            else if (FactsExtractor.PlayerIdOf(concoct.Applier) is ulong giver && giver != holder)
            {
                parts.Add((giver, stacks));
            }
            else
            {
                parts.Add((null, stacks));
            }
            DebuffBonusTracker.RecordConcoctPoison(poison, parts);
        }
        else
        {
            DebuffBonusTracker.RecordNonConcoctPoison(poison, stacks);
        }
    }

    public static void OnSideTurnStart()
    {
        Fight.Now.KeptOff.TurnStarted();
        Fight.Now.WeakSplit.TurnStarted();
        Fight.Now.StrengthSplit.TurnStarted();
        Fight.Now.ProtectionSplit.TurnStarted();
    }

    private static SourceRef StrengthLoss => new(SourceKind.Power, "STRENGTH_LOSS", WhoCarried.Localization.Loc.Text("WHO_CARRIED.debuffs.strength_loss", GameText.Native("powers", "STRENGTH_POWER.title", "Strength")));

    public static void OnBeforeDamage(Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        DebuffBonusTracker.Calc? calc = DebuffBonusTracker.TakeCalc(target, dealer, amount, props);
        decimal? baseDamage = calc?.Damage;
        MegaCrit.Sts2.Core.Entities.Cards.CardPlay? cardPlay = calc?.CardPlay;
        bool hasAdd = calc == null || calc.HookType.HasFlag(ModifyDamageHookType.Additive);
        bool hasMult = calc == null || calc.HookType.HasFlag(ModifyDamageHookType.Multiplicative);
        decimal? cap = _run != null && amount > 0m
            ? DebuffBonusTracker.DamageCap(_run, target, dealer, amount, props, cardSource, cardPlay)
            : null;
        decimal? uncapped = cap != null && _run != null && (hasAdd || hasMult) && baseDamage is decimal start
            ? DebuffBonusTracker.UncappedDamage(_run, target, dealer, start, props, cardSource, cardPlay)
            : null;
        if (hasMult) DebuffBonusTracker.BeforeDamage(target, amount, props, dealer, cardSource, cardPlay, uncapped, cap);
        else DebuffBonusTracker.Clear(target);
        if (hasAdd) NoteGiftedHit(target, amount, props, dealer, cardSource, cardPlay, uncapped, cap);
        else Fight.Now.GiftedHits.Remove(target);
        AbsorbLayers.Starting(target);
        if (dealer == null) return;

        if (target.IsEnemy && FactsExtractor.PlayerIdOf(dealer) is ulong attacker)
        {
            if (!hasMult || amount <= 0m || FactsExtractor.HpInfinite(target)) return;
            IReadOnlyList<DebuffBonusTracker.Amplifier> weaks = DebuffBonusTracker.DamageMultipliers(dealer, target, amount, props, dealer, cardSource, m => m > 0m && m < 1m);
            if (weaks.Count > 0)
            {
                int enemyBlock = props.HasFlag(ValueProp.Unblockable) ? 0 : target.Block;
                int[] losses = DebuffBonus.ReducedCost(amount, weaks.Select(w => w.Multiplier).ToList(), enemyBlock, target.CurrentHp, uncapped, cap);
                for (int i = 0; i < weaks.Count; i++)
                    _stats.RecordDebuffCost(attacker, DebuffRef(weaks[i].Power), RunStats.CostDealt, losses[i]);
            }
            Touch();
            return;
        }

        if (!dealer.IsEnemy || FactsExtractor.PlayerIdOf(target) is not ulong victim) return;
        bool unblockable = props.HasFlag(ValueProp.Unblockable);
        Creature blocker = target.PetOwner?.Creature ?? target;
        int block = blocker.Block;
        Creature? preBlockRedirect = null;
        Creature? unblockedRedirect = null;
        try
        {
            preBlockRedirect = Hook.ModifyPreBlockDamageTarget(target.CombatState, target, amount, props, dealer);
            if (ReferenceEquals(preBlockRedirect, target)) preBlockRedirect = null;
            decimal afterPre = preBlockRedirect != null ? Math.Max(0m, amount - preBlockRedirect.CurrentHp) : amount;
            decimal afterBlock = unblockable ? afterPre : Math.Max(0m, afterPre - block);
            unblockedRedirect = Hook.ModifyUnblockedDamageTarget(target.CombatState, target, afterBlock, props, dealer);
        }
        catch (Exception) { }
        Creature receiver = unblockedRedirect != null && !ReferenceEquals(unblockedRedirect, target) ? unblockedRedirect : target;
        int hp = receiver.CurrentHp;
        int preHp = preBlockRedirect?.CurrentHp ?? 0;

        CreditKeptOff(target, receiver, blocker, amount, baseDamage, props, dealer, cardSource, victim, block, hp, cap,
            unblockable, preBlockRedirect, preHp, hasAdd, hasMult);

        IReadOnlyList<DebuffBonusTracker.Amplifier> multDebuffs = hasMult
            ? DebuffBonusTracker.DamageMultipliers(target, target, amount, props, dealer, cardSource, m => m > 1m)
            : Array.Empty<DebuffBonusTracker.Amplifier>();
        var addDebuffs = new List<(PowerModel Power, decimal Amount)>();
        if (hasAdd)
        {
            foreach (PowerModel power in target.Powers.ToList())
            {
                if (power.Type != PowerType.Debuff) continue;
                decimal added;
                try { added = GameCompat.DamageAdditive(power, target, amount, props, dealer, cardSource, cardPlay); }
                catch (Exception) { continue; }
                if (added > 0m) addDebuffs.Add((power, added));
            }
        }
        if (multDebuffs.Count > 0 || addDebuffs.Count > 0)
        {
            decimal otherMult = 1m;
            if (addDebuffs.Count > 0 && _run != null)
            {
                decimal multProd = 1m;
                foreach (DebuffBonusTracker.Amplifier a in multDebuffs)
                    if (a.Multiplier > 1m) multProd *= a.Multiplier;
                decimal totalMult = DebuffBonusTracker.DamageMultiplier(_run, target, dealer, props, cardSource, cardPlay);
                otherMult = multProd > 0m ? totalMult / multProd : totalMult;
            }
            int costBlock = unblockable ? 0 : block;
            (int[] multExtras, int[] addExtras) = DebuffBonus.ExtraCost(amount,
                multDebuffs.Select(v => v.Multiplier).ToList(),
                addDebuffs.Select(a => a.Amount).ToList(),
                costBlock, hp, uncapped, cap, otherMult, preHp);
            for (int i = 0; i < multDebuffs.Count; i++)
                _stats.RecordDebuffCost(victim, DebuffRef(multDebuffs[i].Power), RunStats.CostTaken, multExtras[i]);
            for (int i = 0; i < addDebuffs.Count; i++)
                _stats.RecordDebuffCost(victim, DebuffRef(addDebuffs[i].Power), RunStats.CostTaken, addExtras[i]);
        }
        Touch();
    }

    private static string BlockNote(int block, int whatIf) => whatIf < block ? $"{block}, {whatIf} left at full size" : $"{block}";

    private static void CreditKeptOff(Creature target, Creature receiver, Creature blocker, decimal amount, decimal? baseDamage, ValueProp props,
                                      Creature dealer, CardModel? cardSource, ulong victim, int block, int hp, decimal? cap = null,
                                      bool unblockable = false, Creature? preVictim = null, int preHp = 0,
                                      bool hasAdd = true, bool hasMult = true)
    {
        IReadOnlyList<DebuffBonusTracker.Amplifier> reducers = hasMult
            ? DebuffBonusTracker.Reducers(dealer, target, amount, props, cardSource)
            : Array.Empty<DebuffBonusTracker.Amplifier>();
        List<(ulong Player, SourceRef Debuff, decimal Strength)> parts =
            hasAdd && props.IsPoweredAttack() && _run != null ? StrengthLossParts(dealer) : new();
        decimal removed = parts.Sum(p => p.Strength);
        IReadOnlyList<(PowerModel Power, ulong Giver, decimal Multiplier)> protectors = hasMult && _run != null
            ? DebuffBonusTracker.Protectors(target, dealer, amount, props, cardSource, victim)
            : Array.Empty<(PowerModel, ulong, decimal)>();
        decimal multiplier = removed > 0m ? DebuffBonusTracker.DamageMultiplier(_run!, target, dealer, props, cardSource) : 1m;

        decimal?[] sizes = HitSizes.FromFigures(amount, reducers.Select(r => r.Multiplier).ToList(), removed, multiplier,
            protectors.Select(p => p.Multiplier).ToList(), cap);
        for (int m = 0; m < sizes.Length; m++)
        {
            // Arithmetic can't undo a hit taken to 0 or a ×0 buff: the game works it out again from where it started.
            if (sizes[m] != null || baseDamage is not decimal start) continue;
            var without = (KeptKinds)m;
            var leaveOut = new List<AbstractModel>();
            if (without.HasFlag(KeptKinds.Weak)) leaveOut.AddRange(reducers.Select(r => r.Power));
            if (without.HasFlag(KeptKinds.Protection)) leaveOut.AddRange(protectors.Select(p => p.Power));
            sizes[m] = DebuffBonusTracker.DamageWithout(_run!, target, dealer,
                start + (without.HasFlag(KeptKinds.StrengthLoss) ? removed : 0m), props, cardSource, leaveOut);
        }

        TurnKept kept = Fight.Now.KeptOff.Hit(blocker, receiver, block, hp, sizes, unblockable,
            hasPreVictim: preVictim != null, preVictim: preVictim, preHp: preHp);
        if (!kept.Counted && (reducers.Count > 0 || removed > 0m || protectors.Count > 0))
        {
            IEnumerable<string> kinds = reducers.Select(r => r.Power.Id.Entry)
                .Concat(parts.Select(p => p.Debuff.Id))
                .Concat(protectors.Select(p => p.Power.Id.Entry))
                .Distinct();
            _log?.Write($"{Where} kept-off not counted | {Describe(dealer)} hit {NameOf(victim)} for {amount}: " +
                        $"{string.Join(", ", kinds)} took it to nothing, and where it started wasn't seen");
        }

        Fight fight = Fight.Now;
        IReadOnlyList<DebuffBonusTracker.Amplifier> weakSplit =
            fight.WeakSplit.For(blocker, reducers.Count > 0 ? reducers : null, out bool weakEarlier) ?? Array.Empty<DebuffBonusTracker.Amplifier>();
        StrengthSplit strengthSplit = fight.StrengthSplit.For(blocker, parts.Count > 0 ? new StrengthSplit(dealer, parts) : null,
            out bool strengthEarlier) ?? new StrengthSplit(dealer, parts);
        IReadOnlyList<(PowerModel Power, ulong Giver, decimal Multiplier)> protectionSplit =
            fight.ProtectionSplit.For(blocker, protectors.Count > 0 ? protectors : null, out bool protectionEarlier) ?? protectors;
        foreach ((KeptKinds kind, int count) in new[] { (KeptKinds.Weak, weakSplit.Count), (KeptKinds.StrengthLoss, strengthSplit.Parts.Count), (KeptKinds.Protection, protectionSplit.Count) })
            if (count == 0 && kept.Of(kind) != 0)
                _log?.Write($"{Where} kept-off unassigned {kept.Of(kind)} {kind} | {Describe(dealer)} hit {NameOf(victim)} for {amount}: not on this hit or an earlier one this turn");

        int[] weakShares = Signed(kept.Weak, n => DebuffBonus.SplitIndexed(n,
            weakSplit.Select(r => (decimal)-Math.Log((double)r.Multiplier)).ToList()), weakSplit.Count);
        string weakNote = weakEarlier ? EarlierSplit : "";
        for (int i = 0; i < weakSplit.Count; i++)
        {
            DebuffBonusTracker.Amplifier weak = weakSplit[i];
            int sign = Math.Sign(weakShares[i]);
            foreach ((PowerModel power, ulong player, int share) in PartShares(weak, Math.Abs(weakShares[i])))
            {
                if (share <= 0) continue;
                SourceRef debuff = DebuffRef(power);
                if (sign > 0)
                {
                    _stats.RecordDebuffPrevented(player, debuff, share);
                    _log?.Write($"{Where} {NameOf(player)} prevented {share} via {debuff.Id} ({debuff.Label}) | " +
                                $"{Describe(dealer)} hit {NameOf(victim)} for {amount} (x{weak.Multiplier}, block {BlockNote(block, kept.WeakBlock)}){weakNote}");
                }
                else TakeBackPrevented(player, debuff, share, dealer, victim, amount, weakNote);
            }
        }

        IReadOnlyList<(ulong Player, SourceRef Debuff, decimal Strength)> strengthParts = strengthSplit.Parts;
        int[] strengthShares = Signed(kept.StrengthLoss, n => DebuffBonusTracker.ShareStrengthLoss(strengthSplit.Dealer, n,
            strengthParts.Select(p => ((p.Player, p.Debuff.Id), p.Strength)).ToList()), strengthParts.Count);
        string restored = amount <= 0m && sizes[(int)KeptKinds.StrengthLoss] is decimal full ? $", {full} without it" : "";
        string strengthDetail = strengthEarlier
            ? $"(block {BlockNote(block, kept.StrengthBlock)}){EarlierSplit}"
            : $", {removed} Strength removed{restored} (x{multiplier}, block {BlockNote(block, kept.StrengthBlock)})";
        for (int i = 0; i < strengthParts.Count; i++)
        {
            int share = strengthShares[i];
            if (share > 0)
            {
                _stats.RecordDebuffPrevented(strengthParts[i].Player, strengthParts[i].Debuff, share);
                _log?.Write($"{Where} {NameOf(strengthParts[i].Player)} prevented {share} via {strengthParts[i].Debuff.Id} ({strengthParts[i].Debuff.Label}) | " +
                            $"{Describe(dealer)} hit {NameOf(victim)} for {amount}{(strengthEarlier ? " " : "")}{strengthDetail}");
            }
            else if (share < 0)
                TakeBackPrevented(strengthParts[i].Player, strengthParts[i].Debuff, -share, dealer, victim, amount, strengthEarlier ? EarlierSplit : "");
        }

        bool anyZero = protectionSplit.Any(p => p.Multiplier <= 0m);
        List<decimal> weights = protectionSplit
            .Select(p => anyZero ? (p.Multiplier <= 0m ? 1m : 0m) : p.Multiplier > 0m ? (decimal)-Math.Log((double)p.Multiplier) : 0m)
            .ToList();
        int[] protectionShares = Signed(kept.Protection, n => DebuffBonus.SplitIndexed(n, weights), protectionSplit.Count);
        string protectionNote = protectionEarlier ? EarlierSplit : "";
        for (int i = 0; i < protectionSplit.Count; i++)
        {
            int share = protectionShares[i];
            string source = protectionSplit[i].Power.Id.Entry + protectionNote;
            if (share > 0) Support(protectionSplit[i].Giver, victim, SupportKind.Protection, share, source);
            else if (share < 0) TakeBackSupport(protectionSplit[i].Giver, victim, SupportKind.Protection, -share, source);
        }
    }

    internal sealed record StrengthSplit(Creature Dealer, IReadOnlyList<(ulong Player, SourceRef Debuff, decimal Strength)> Parts);

    private const string EarlierSplit = ", split as an earlier hit this turn";

    private static int[] Signed(int credit, Func<int, int[]> split, int count)
    {
        if (count == 0 || credit == 0) return new int[count];
        int[] shares = split(Math.Abs(credit));
        return credit > 0 ? shares : shares.Select(s => -s).ToArray();
    }

    private static void TakeBackPrevented(ulong player, SourceRef debuff, int hp, Creature dealer, ulong victim, decimal amount, string note)
    {
        _stats.TakeBackDebuffPrevented(player, debuff, hp);
        _log?.Write($"{Where} {NameOf(player)} took back {hp} via {debuff.Id} ({debuff.Label}) | " +
                    $"{Describe(dealer)} hit {NameOf(victim)} for {amount}, credited earlier this turn{note}");
    }

    private static List<(ulong Player, SourceRef Debuff, decimal Strength)> StrengthLossParts(Creature dealer)
    {
        var parts = new List<(ulong Player, SourceRef Debuff, decimal Strength)>();
        foreach ((PowerModel power, int strength) in DebuffBonusTracker.TemporaryStrengthLoss(dealer))
        {
            IReadOnlyList<(ulong Player, int Weight)> weights = DebuffBonusTracker.Weights(power);
            int total = weights.Sum(w => w.Weight);
            if (total <= 0) continue;
            SourceRef debuff = DebuffRef(power);
            foreach ((ulong player, int weight) in weights) parts.Add((player, debuff, (decimal)strength * weight / total));
        }
        foreach ((ulong player, int strength) in DebuffBonusTracker.LastingStrengthLoss(dealer))
            parts.Add((player, StrengthLoss, strength));
        return parts;
    }

    [ThreadStatic]
    private static bool _probingBlock;

    public static void OnBeforeBlock(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (amount <= 0m || FactsExtractor.PlayerIdOf(creature) is not ulong player) return;
        IReadOnlyList<DebuffBonusTracker.Amplifier> reducers = DebuffBonusTracker.BlockReducers(creature, amount, props, cardSource);
        if (reducers.Count > 0)
        {
            decimal final;
            _probingBlock = true;
            try { final = Hook.ModifyBlock(creature.CombatState!, creature, amount, props, cardSource, null, out _); }
            catch (Exception) { final = -1m; }
            finally { _probingBlock = false; }
            if (final >= 0m)
            {
                foreach (DebuffBonusTracker.Amplifier frail in reducers)
                    _stats.RecordDebuffCost(player, DebuffRef(frail.Power), RunStats.CostBlock, (int)(final / frail.Multiplier) - (int)final);
                Touch();
            }
        }
        Fight.Now.PendingBlocks.Add(creature);
    }

    public static void OnBlockModified(Creature target, decimal block, ValueProp props, CardModel? cardSource,
                                       MegaCrit.Sts2.Core.Entities.Cards.CardPlay? cardPlay,
                                       IEnumerable<AbstractModel>? modifiers, decimal modifiedAmount)
    {
        if (_probingBlock || !Fight.Now.PendingBlocks.Remove(target)) return;
        Fight.Now.GiftedBlocks.Remove(target);
        if (modifiedAmount <= 0m || modifiers == null || FactsExtractor.PlayerIdOf(target) is not ulong recipient) return;

        decimal mult = 1m;
        var gifts = new List<AdditiveGift>();
        var seen = new HashSet<AbstractModel>(ReferenceEqualityComparer.Instance);
        foreach (AbstractModel model in modifiers)
        {
            if (model == null || !seen.Add(model)) continue;
            decimal m;
            try { m = model.ModifyBlockMultiplicative(target, modifiedAmount, props, cardSource, cardPlay); }
            catch (Exception) { m = 1m; }
            if (m != 1m) mult *= m;

            if (model is not PowerModel power || power.Type != PowerType.Buff) continue;
            if (power is DexterityPower)
            {
                if (power.Owner == null) continue;
                SourceRef dexRef = DebuffRef(power);
                foreach ((ulong giver, decimal dex) in DexterityGifts.At(power.Owner))
                    if (dex > 0m && giver != recipient)
                        gifts.Add(new AdditiveGift(giver, dexRef, dex));
                continue;
            }
            decimal added;
            try { added = power.ModifyBlockAdditive(target, block, props, cardSource, cardPlay); }
            catch (Exception) { continue; }
            if (added <= 0m) continue;
            SourceRef source = DebuffRef(power);
            if (DebuffBonusTracker.BuffStacksOn(power) is var (players, total) && total > 0)
            {
                foreach ((ulong giver, int weight) in players)
                    if (weight > 0 && giver != recipient)
                        gifts.Add(new AdditiveGift(giver, source, added * weight / total));
            }
            else if (FactsExtractor.PlayerIdOf(power.Applier) is ulong applier && applier != recipient)
            {
                gifts.Add(new AdditiveGift(applier, source, added));
            }
        }
        if (gifts.Count > 0)
            Fight.Now.GiftedBlocks[target] = new GiftedBlock(target, modifiedAmount, mult, gifts);
    }

    public static void OnCardCreated(CardModel card, Player? creator)
    {
        AbstractModel? effect = CardCreationSources.Running;
        ulong? recipient = card.Owner?.NetId;
        ulong? contributor = CardCreationCredit.Resolve(creator?.NetId, recipient,
            effect != null, effect == null ? null : CardCreationSources.ContributorOf(effect));
        if (contributor is not ulong player)
        {
            _log?.Write($"{Where} card-generation-unresolved creator={creator?.NetId} recipient={recipient} " +
                $"card={card.Id.Entry} effect={effect?.Id.Entry ?? "?"}");
            return;
        }
        string id = card.Id.Entry;
        string label = GameText.Title(card.TitleLocString, id);
        _stats.RecordCardGeneration(player, recipient, new SourceRef(SourceKind.Card, id, label));
        _log?.Write($"{Where} " + LogReplay.CardGenerationLine(new CardGenerationEvent
        {
            Version = 1, Contributor = player, Recipient = recipient, Id = id, Label = label,
            Count = 1, Effect = effect?.Id.Entry,
        }));
        Touch();
    }

    private static void Support(ulong? giver, ulong recipient, SupportKind kind, int amount, string source)
    {
        if (amount <= 0) return;
        if (giver is not ulong from)
        {
            _log?.Write($"{Where} support: no giver for {amount} {LogReplay.SupportWord(kind)} to {NameOf(recipient)} | {source}");
            return;
        }
        if (from == recipient) return;
        _stats.RecordSupport(from, recipient, kind, amount);
        _log?.Write($"{Where} " + LogReplay.SupportLine(NameOf(from), NameOf(recipient), kind, amount, source));
        Touch();
    }

    private static void TakeBackSupport(ulong giver, ulong recipient, SupportKind kind, int amount, string source)
    {
        if (amount <= 0 || giver == recipient) return;
        _stats.TakeBackSupport(giver, recipient, kind, amount);
        _log?.Write($"{Where} " + LogReplay.TakeBackLine(NameOf(giver), NameOf(recipient), kind, amount, source));
        Touch();
    }

    public static void OnEnergyGained(Player recipient, decimal amount) =>
        Support(SupportGiver.Find(_run), recipient.NetId, SupportKind.Energy, (int)amount, SupportGiver.Running());

    public static void OnHealed(Creature creature, decimal amount)
    {
        if (FactsExtractor.PlayerIdOf(creature) is not ulong recipient) return;
        if (!Healing.Lands(creature.IsPlayer, CombatManager.Instance.IsEnding)) return;
        int restored = Healing.Restored(amount, creature.CurrentHp, creature.MaxHp);
        if (restored <= 0) return;

        if (PotionUse.Owner == null && EffectSources.Running is PowerModel buff && buff.Owner == creature &&
            DebuffBonusTracker.BuffStacksOn(buff) is var (players, total))
        {
            int[] shares = Healing.Split(restored, players.Select(p => p.Weight).ToList(), total);
            for (int i = 0; i < players.Count; i++)
                Support(players[i].Player, recipient, SupportKind.Healing, shares[i], buff.Id.Entry);
            return;
        }

        bool revive = creature.IsDead || creature.CurrentHp <= 0;
        if (SupportGiver.Find(_run, PotionUse.Owner, cardsCount: !revive) is not ulong giver) return;
        Support(giver, recipient, SupportKind.Healing, restored, PotionUse.Id ?? SupportGiver.Running());
    }

    public static void OnBlockGained(Creature creature, decimal amount, CardModel? cardSource)
    {
        GiftedBlock? gifted = Fight.Now.GiftedBlocks.Remove(creature, out GiftedBlock? gb) ? gb : null;
        if (FactsExtractor.PlayerIdOf(creature) is not ulong recipient) return;
        int actual = (int)amount;
        int giftClaimed = 0;
        if (gifted != null && actual > 0)
        {
            decimal totalGifted = gifted.Gifts.Sum(g => g.Amount);
            int extra = BlockGift.Bonus(gifted.ModifiedAmount, totalGifted, gifted.Multiplier, actual);
            if (extra > 0)
            {
                int[] shares = Fight.Now.BlockGiftTies.Split(extra,
                    gifted.Gifts.Select(g => ((g.Giver, g.Source.Id), g.Amount)).ToList());
                for (int i = 0; i < gifted.Gifts.Count; i++)
                {
                    if (shares[i] <= 0 || gifted.Gifts[i].Giver == recipient) continue;
                    Support(gifted.Gifts[i].Giver, recipient, SupportKind.Block, shares[i], gifted.Gifts[i].Source.Id);
                    giftClaimed += shares[i];
                }
            }
        }
        ulong? owner = cardSource == null ? null : GameCompat.CardOwner(cardSource)?.NetId;
        int direct = Math.Max(0, actual - giftClaimed);
        if (direct > 0)
            Support(SupportGiver.Find(_run, owner), recipient, SupportKind.Block, direct,
                cardSource?.Id.Entry ?? SupportGiver.Running());
    }

    public static void OnCardDrawn(PlayerChoiceContext? context, CardModel card, bool fromHandDraw)
    {
        if (fromHandDraw || card.Owner is not Player recipient) return;
        SourceCandidate? by = FactsExtractor.StackTop(context);
        Support(SupportGiver.Find(_run, by?.OwnerId), recipient.NetId, SupportKind.Draws, 1,
            by?.Source.Id ?? SupportGiver.Running());
    }

    private static (int Claimed, decimal Multiplier) CreditDebuffBonus(DebuffBonusTracker.PendingHit hit, DamageFacts facts, ulong? hitter)
    {
        var teamEntries = new List<(PowerModel Power, ulong Player, decimal Weight)>[hit.Amplifiers.Count];
        var teamShares = new decimal[hit.Amplifiers.Count];
        var effectiveMults = new decimal[hit.Amplifiers.Count];
        for (int i = 0; i < hit.Amplifiers.Count; i++)
        {
            DebuffBonusTracker.Amplifier amp = hit.Amplifiers[i];
            (List<(PowerModel Power, ulong Player, decimal Weight)> entries, decimal share) = TeammatePartWeights(amp, hitter);
            teamEntries[i] = entries;
            teamShares[i] = share;
            effectiveMults[i] = DebuffBonus.EffectiveMultiplier(amp.Multiplier, share);
        }
        int[] bonuses = DebuffBonus.Bonuses(hit.Amount, effectiveMults, facts.Blocked, facts.HpRemoved,
            hit.UncappedAmount, hit.Cap);
        int claimed = 0;
        decimal claimedMultiplier = 1m;
        for (int i = 0; i < hit.Amplifiers.Count; i++)
        {
            DebuffBonusTracker.Amplifier amp = hit.Amplifiers[i];
            int bonus = bonuses[i];
            if (bonus <= 0 || teamEntries[i].Count == 0) continue;
            int ampClaimed = 0;
            IEnumerable<(PowerModel Power, ulong Player, int Share)> awards = amp.Parts == null && teamShares[i] >= 1m
                ? DebuffBonusTracker.Share(amp.Power, bonus).Select(kv => (amp.Power, kv.Key, kv.Value))
                : SplitTeammateEntries(teamEntries[i], bonus);
            foreach ((PowerModel power, ulong player, int share) in awards)
            {
                if (share <= 0 || player == hitter) continue;
                SourceRef debuff = DebuffRef(power);
                _stats.RecordDebuffBonus(player, debuff, share);
                ampClaimed += share;
                _log?.Write($"{Where} {NameOf(player)} +{share} bonus via {debuff.Id} ({debuff.Label}) " +
                            $"on {NameOf(hitter)}'s hit (x{amp.Multiplier}, {facts.HpRemoved} hp)");
            }
            if (ampClaimed > 0)
            {
                claimed += ampClaimed;
                claimedMultiplier *= effectiveMults[i];
            }
        }
        return (claimed, claimedMultiplier);
    }

    private static (List<(PowerModel Power, ulong Player, decimal Weight)> Entries, decimal TeammateShare) TeammatePartWeights(
        DebuffBonusTracker.Amplifier amp, ulong? hitter)
    {
        var entries = new List<(PowerModel, ulong, decimal)>();
        if (amp.Parts == null)
        {
            IReadOnlyList<(ulong Player, int Weight)> weights = DebuffBonusTracker.Weights(amp.Power);
            decimal total = weights.Sum(w => Math.Max(0, w.Weight));
            if (total <= 0m) return (entries, 0m);
            decimal team = 0m;
            foreach ((ulong player, int weight) in weights)
            {
                if (weight <= 0 || player == hitter) continue;
                entries.Add((amp.Power, player, weight));
                team += weight;
            }
            return (entries, team / total);
        }
        decimal totalParts = amp.Parts.Sum(p => Math.Max(0m, p.Weight));
        if (totalParts <= 0m) return (entries, 0m);
        decimal teamParts = 0m;
        foreach ((PowerModel? power, decimal partWeight) in amp.Parts)
        {
            if (power == null || partWeight <= 0m) continue;
            IReadOnlyList<(ulong Player, int Weight)> weights = DebuffBonusTracker.Weights(power);
            decimal total = weights.Sum(w => Math.Max(0, w.Weight));
            if (total <= 0m) continue;
            foreach ((ulong player, int weight) in weights)
            {
                if (weight <= 0 || player == hitter) continue;
                decimal w = partWeight * weight / total;
                entries.Add((power, player, w));
                teamParts += w;
            }
        }
        return (entries, teamParts / totalParts);
    }

    private static IEnumerable<(PowerModel Power, ulong Player, int Share)> SplitTeammateEntries(
        IReadOnlyList<(PowerModel Power, ulong Player, decimal Weight)> entries, int bonus)
    {
        int[] shares = DebuffBonus.SplitIndexed(bonus, entries.Select(e => e.Weight).ToList());
        for (int i = 0; i < entries.Count; i++)
            if (shares[i] > 0) yield return (entries[i].Power, entries[i].Player, shares[i]);
    }

    private static SourceRef StrengthGiven => new(SourceKind.Power, "STRENGTH_POWER",
        GameText.Native("powers", "STRENGTH_POWER.title", "Strength"));

    private static void NoteGiftedHit(Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource,
                                      MegaCrit.Sts2.Core.Entities.Cards.CardPlay? cardPlay = null, decimal? uncappedAmount = null,
                                      decimal? cap = null)
    {
        Fight.Now.GiftedHits.Remove(target);
        if (!target.IsEnemy || dealer == null || amount <= 0m || !props.IsPoweredAttack() || _run == null) return;
        ulong? hitter = FactsExtractor.PlayerIdOf(dealer);
        var gifts = new List<AdditiveGift>();
        foreach ((ulong giver, decimal strength) in StrengthGifts.At(dealer))
            if (strength > 0m && giver != hitter)
                gifts.Add(new AdditiveGift(giver, StrengthGiven, strength));
        foreach (PowerModel power in dealer.Powers.ToList())
        {
            if (power.Type != PowerType.Buff || power is StrengthPower or TemporaryStrengthPower) continue;
            decimal added;
            try { added = GameCompat.DamageAdditive(power, target, amount, props, dealer, cardSource, cardPlay); }
            catch (Exception) { continue; }
            if (added <= 0m) continue;
            SourceRef source = DebuffRef(power);
            if (DebuffBonusTracker.BuffStacksOn(power) is var (players, total) && total > 0)
            {
                foreach ((ulong giver, int weight) in players)
                    if (weight > 0 && giver != hitter)
                        gifts.Add(new AdditiveGift(giver, source, added * weight / total));
            }
            else if (FactsExtractor.PlayerIdOf(power.Applier) is ulong applier && applier != hitter)
            {
                gifts.Add(new AdditiveGift(applier, source, added));
            }
        }
        if (gifts.Count == 0) return;
        // The card's enchantment (Instinct x2) multiplies the damage before Strength is added, so it isn't Strength's.
        decimal multiplier = DebuffBonusTracker.DamageMultiplier(_run, target, dealer, props, cardSource, cardPlay);
        decimal enchant = EnchantMultiplier(cardSource, props);
        if (enchant > 0m) multiplier /= enchant;
        Fight.Now.GiftedHits[target] = new GiftedHit(dealer, amount, gifts, multiplier, uncappedAmount, cap);
    }

    private static decimal EnchantMultiplier(CardModel? card, ValueProp props)
    {
        try { return card?.Enchantment?.EnchantDamageMultiplicative(1m, props) ?? 1m; }
        catch (Exception) { return 1m; }
    }

    private static int CreditStrengthGift(GiftedHit hit, decimal debuffs, int debuffClaimed, DamageFacts facts,
                                          ulong? hitter)
    {
        decimal multiplier = debuffs > 0m ? hit.Multiplier / debuffs : hit.Multiplier;
        decimal total = hit.Gifts.Sum(g => g.Amount);
        int bonus = StrengthGift.BonusBesideDebuffs(hit.Amount, total, multiplier, debuffs, debuffClaimed, facts.Blocked,
            facts.HpRemoved, hit.UncappedAmount, hit.Cap);
        int[] shares = DebuffBonus.SplitIndexed(bonus, hit.Gifts.Select(g => g.Amount).ToList());
        int claimed = 0;
        for (int i = 0; i < hit.Gifts.Count; i++)
        {
            ulong giver = hit.Gifts[i].Giver;
            if (shares[i] <= 0 || giver == hitter) continue;
            SourceRef source = hit.Gifts[i].Source;
            _stats.RecordBuffBonus(giver, source, shares[i]);
            claimed += shares[i];
            _log?.Write($"{Where} " + LogReplay.BuffBonusLine(NameOf(giver), source, shares[i], NameOf(hitter),
                $"+{hit.Gifts[i].Amount:0.##} {source.Label}, x{multiplier:0.##}, {facts.HpRemoved} hp"));
        }
        return claimed;
    }

    public static void OnCardPlayCountModified(CardModel card, Creature? target, int originalPlayCount, int finalPlayCount,
                                               List<AbstractModel>? modifyingModels)
    {
        Fight.Now.ExtraPlays.Remove(card);
        if (finalPlayCount <= originalPlayCount || modifyingModels == null || modifyingModels.Count == 0) return;
        ulong? cardOwner = GameCompat.CardOwner(card)?.NetId;
        var givers = new List<ExtraPlayGiver>();
        int teammatePlays = 0;
        foreach (AbstractModel model in modifyingModels)
        {
            if (model is not PowerModel power) continue;
            ulong? giver = FactsExtractor.PlayerIdOf(power.Applier) ?? FactsExtractor.PlayerIdOf(power.Owner);
            if (giver is not ulong id || id == cardOwner) continue;
            int added;
            try { added = power.ModifyCardPlayCount(card, target, 1) - 1; }
            catch (Exception) { continue; }
            if (added <= 0) continue;
            teammatePlays += added;
            givers.Add(new ExtraPlayGiver(id, DebuffRef(power), power.Type == PowerType.Debuff, added));
        }
        if (givers.Count == 0) return;
        int basePlays = Math.Max(1, finalPlayCount - teammatePlays);
        Fight.Now.ExtraPlays[card] = new ExtraPlayCredit(basePlays, givers);
    }

    private static void CreditExtraPlay(CardModel? cardSource, DamageFacts facts, int alreadyClaimed, ulong? hitter)
    {
        if (cardSource == null || facts.HpRemoved <= 0) return;
        if (!Fight.Now.ExtraPlays.TryGetValue(cardSource, out ExtraPlayCredit? credit)) return;
        if (cardSource.CurrentPlayIndex < credit.BasePlays) return;
        int remaining = Math.Max(0, facts.HpRemoved - alreadyClaimed);
        if (remaining <= 0) return;
        int[] shares = DebuffBonus.SplitIndexed(remaining, credit.Givers.Select(g => g.Weight).ToList());
        for (int i = 0; i < credit.Givers.Count; i++)
        {
            ExtraPlayGiver entry = credit.Givers[i];
            if (shares[i] <= 0 || entry.Giver == hitter) continue;
            if (entry.IsDebuff)
            {
                _stats.RecordDebuffBonus(entry.Giver, entry.Source, shares[i]);
                _log?.Write($"{Where} {NameOf(entry.Giver)} +{shares[i]} bonus via {entry.Source.Id} ({entry.Source.Label}) " +
                            $"on {NameOf(hitter)}'s hit (extra play, {facts.HpRemoved} hp)");
            }
            else
            {
                _stats.RecordBuffBonus(entry.Giver, entry.Source, shares[i]);
                _log?.Write($"{Where} " + LogReplay.BuffBonusLine(NameOf(entry.Giver), entry.Source, shares[i], NameOf(hitter),
                    $"extra play, {facts.HpRemoved} hp"));
            }
        }
    }

    private static SourceRef DebuffRef(PowerModel power)
    {
        string id = power.Id.Entry;
        string label;
        try { label = GameText.Title(power.Title, id); }
        catch (Exception) { label = id; }
        return new SourceRef(SourceKind.Power, id, label);
    }

    public static void OnDoomKill(IReadOnlyList<Creature> creatures)
    {
        foreach (Creature creature in creatures)
        {
            if (creature == null || !creature.IsEnemy || FactsExtractor.HpInfinite(creature)) continue;
            int hp = creature.CurrentHp;
            if (hp <= 0) continue;
            DoomPower? doom = creature.GetPower<DoomPower>();
            SourceCandidate source = doom != null
                ? FactsExtractor.Candidate(doom)
                : new SourceCandidate(new SourceRef(SourceKind.Power, "DOOM_POWER", GameText.Native("powers", "DOOM_POWER.title", "Doom")), null);
            IReadOnlyDictionary<ulong, int>? shares = null;
            try
            {
                if (doom != null) shares = DebuffBonusTracker.SplitPile(doom, hp);
            }
            catch (Exception e)
            {
                LogError("doom split", e);
            }
            if (shares != null)
            {
                foreach ((ulong player, int part) in shares) RecordKill(player, source.Source, part, creature, "doom kill");
            }
            else
            {
                RecordKill(source.OwnerId, source.Source, hp, creature, "doom kill");
            }
            Fight.Now.DoomKilled.Add(creature);
        }
        Touch();
    }

    public static void OnDirectKill(IReadOnlyCollection<Creature> creatures, AbstractModel? effect)
    {
        foreach (Creature creature in creatures)
        {
            if (creature == null) continue;
            bool countedAsDoom = Fight.Now.DoomKilled.Remove(creature);
            PowerModel? own = effect is PowerModel power ? creature.Powers.FirstOrDefault(p => p.GetType() == power.GetType()) : null;
            SourceCandidate? source = effect != null ? FactsExtractor.Candidate(own ?? effect) : null;
            var kill = new EffectCredit.Kill(effect != null, creature.IsEnemy, creature.IsAlive, creature.CurrentHp,
                countedAsDoom, source?.OwnerId, FactsExtractor.HpInfinite(creature));
            IReadOnlyDictionary<ulong, int>? credits =
                EffectCredit.ForKill(kill, own != null ? hp => DebuffBonusTracker.ShareKill(own, hp) : null);
            if (credits == null || source == null) continue;
            if (credits.Count == 0)
                _log?.Write($"{Where} direct kill of {Describe(creature)} by {source.Source.Id}: no player behind it");
            foreach ((ulong player, int part) in credits) RecordKill(player, source.Source, part, creature, "direct kill");
        }
        Touch();
    }

    private static void RecordKill(ulong? player, SourceRef source, int hp, Creature creature, string kind)
    {
        _stats.RecordDamage(player, source, hp);
        _log?.Write($"{Where} {NameOf(player)} <- {source.Kind}:{source.Id} ({source.Label}) " +
                    $"{hp} hp | target {Describe(creature)}, {kind}");
    }

    public static void OnPowerChanged(PlayerChoiceContext? context, PowerModel power, decimal amount, Creature? applier,
                                      CardModel? cardSource)
    {
        TrackStrengthLoss(power, amount, applier);
        StrengthGifts.OnPowerChanged(power, amount, applier);
        DexterityGifts.OnPowerChanged(power, amount, applier);
        if (amount > 0 && power.Type == PowerType.Buff && power is not ITemporaryPower and not InterceptPower &&
            FactsExtractor.PlayerIdOf(power.Owner) is ulong buffed &&
            FactsExtractor.PlayerIdOf(applier) is ulong buffer)
            Support(buffer, buffed, SupportKind.Buffs, (int)Math.Round(amount), power.Id.Entry);
        if (amount > 0 && power.Type == PowerType.Buff && FactsExtractor.PlayerIdOf(power.Owner) != null)
            DebuffBonusTracker.AddBuffStacks(power, FactsExtractor.PlayerIdOf(applier), (int)Math.Round(amount));
        if (amount <= 0 || power.Type != PowerType.Debuff) return;
        Creature? target = power.Owner;
        int stacks = (int)Math.Round(amount);
        if (target == null || stacks <= 0) return;

        SourceRef debuff = DebuffRef(power);
        ulong? applierPlayer = FactsExtractor.PlayerIdOf(applier);

        if (target.IsEnemy && PassedOn(power, applier, applierPlayer, cardSource, stacks) is var (from, parts))
        {
            DebuffBonusTracker.AddStacks(power, parts);
            _log?.Write($"{Where} enemy applied {stacks} {debuff.Id} ({debuff.Label}) | target {Describe(target)}, " +
                        $"applier {Describe(applier)}, stack [{StackIds(context)}], passed on from {from.Id.Entry}: " +
                        string.Join(", ", parts.Select(p => $"{NameOf(p.Key)} {p.Value}")));
        }
        else if (target.IsEnemy)
        {
            ulong? who = Attribution.ResolveApplier(applierPlayer, applier != null && applierPlayer == null,
                cardSource != null ? FactsExtractor.Candidate(cardSource) : null, FactsExtractor.StackTop(context));
            if (who is ulong player) _stats.RecordDebuffApplied(player, debuff, stacks);
            DebuffBonusTracker.AddStacks(power, who, stacks);
            if (power is PoisonPower poison) RecordConcoctOnPoison(poison, stacks, applierPlayer);
            string by = who != null ? NameOf(who) : applier != null ? "enemy" : "UNATTRIBUTED";
            _log?.Write($"{Where} {by} applied {stacks} {debuff.Id} ({debuff.Label}) | target {Describe(target)}, " +
                        $"applier {Describe(applier)}, stack [{StackIds(context)}]");
        }
        else if (target.Player is { } victim && applierPlayer == null)
        {
            _stats.RecordDebuffReceived(victim.NetId, debuff, stacks);
            _log?.Write($"{Where} {NameOf(victim.NetId)} received {stacks} {debuff.Id} ({debuff.Label}) | " +
                        $"applier {Describe(applier)}");
        }
        Touch();
    }

    private static (PowerModel From, IReadOnlyDictionary<ulong, int> Parts)? PassedOn(PowerModel power, Creature? applier,
        ulong? applierPlayer, CardModel? cardSource, int stacks)
    {
        PowerModel? from = EffectSources.Running as PowerModel;
        bool otherDebuffActing = from != null && !ReferenceEquals(from, power) && from.Owner == power.Owner &&
                                 from.Type == PowerType.Debuff;
        var landing = new EffectCredit.NewStacks(applierPlayer != null, cardSource != null,
            applier != null && applier != power.Owner, otherDebuffActing);
        IReadOnlyDictionary<ulong, int>? parts = EffectCredit.ForHandedOn(landing, stacks, n => DebuffBonusTracker.PassOn(from!, n));
        return parts != null ? (from!, parts) : null;
    }

    private static void TrackStrengthLoss(PowerModel power, decimal amount, Creature? applier)
    {
        Creature? enemy = power.Owner;
        if (enemy == null || !enemy.IsEnemy || FactsExtractor.PlayerIdOf(applier) is not ulong player) return;
        int change = (int)Math.Round(amount);
        if (power is StrengthPower && change < 0)
        {
            DebuffBonusTracker.AdjustStrengthLoss(enemy, player, -change);
            _stats.AdjustDebuffApplied(player, StrengthLoss, -change);
        }
        else if (power is TemporaryStrengthPower && power.Type == PowerType.Debuff && change > 0)
        {
            DebuffBonusTracker.AdjustStrengthLoss(enemy, player, -change);
            _stats.AdjustDebuffApplied(player, StrengthLoss, -change);
        }
    }

    private static void NoteHp(ulong player, int hp, int max)
    {
        if (hp <= 0)
        {
            Fight.Now.Fallen.Add(player);
            return;
        }
        if (max <= 0) return;
        Dictionary<ulong, (int Hp, int Max)> lows = Fight.Now.Lows;
        if (!lows.TryGetValue(player, out (int Hp, int Max) low) || (long)hp * low.Max < (long)low.Hp * max)
            lows[player] = (hp, max);
    }

    public static void OnPlayerDied(Player player)
    {
        if (_stats.Finished || RunManager.Instance.IsAbandoned)
        {
            _log?.Write($"{Where} {NameOf(player.NetId)} killed as the run ends, not counted");
            return;
        }
        _stats.RecordDeath(player.NetId);
        _log?.Write($"{Where} {NameOf(player.NetId)} {LogReplay.Died}");
        Touch();
    }

    private static void CommitFightLows()
    {
        Fight fight = Fight.Now;
        foreach ((ulong player, (int hp, int max)) in fight.Lows)
            if (!fight.Fallen.Contains(player) && _stats.RecordHp(player, hp, max))
                _log?.Write($"{Where} {NameOf(player)} hp low {hp}/{max}");
        fight.Lows.Clear();
        fight.Fallen.Clear();
    }

    public static void OnCombatEnd(IRunState run)
    {
        CardCreationSources.NewFight();
        SupportSources.NewFight();
        PotionUse.NewFight();
        ResetScopes();
        CommitFightLows();
        Fight.Reset();
        _stats.EndFight();
        Save();
        _log?.Write($"{Where} fight end, saved");
        Touch();
    }

    public static void OnRunEnded(bool isVictory, SerializableRun? saved)
    {
        CardCreationSources.NewFight();
        SupportSources.NewFight();
        PotionUse.NewFight();
        ResetScopes();
        // The Heart of the Spire mod ends a won run a second time as a defeat; the game's own history keeps the win.
        if (_stats.Finished && _stats.Victory == true && !isVictory)
        {
            _log?.Write($"{Where} ignored a later \"defeat\" for a run already won");
            return;
        }
        if (isVictory) CommitFightLows();
        _stats.EndFight();
        _stats.Finished = true;
        _stats.Victory = isVictory;
        _log?.Write($"{Where} run ended: {(isVictory ? "victory" : "defeat")}");
        RecordBadges(isVictory, saved);
        Save();
        Touch();
    }

    private static void RecordBadges(bool isVictory, SerializableRun? saved)
    {
        if (saved == null || RunManager.Instance.IsAbandoned) return;
        foreach (SerializablePlayer player in saved.Players)
        {
            try
            {
                List<EarnedBadge> badges = ScoreUtility.GetBadges(saved, player.NetId, isVictory)
                    .Select(b => new EarnedBadge { Id = b.Id, Rarity = b.Rarity.ToString().ToLowerInvariant() })
                    .ToList();
                _stats.SetBadges(player.NetId, badges);
                foreach (EarnedBadge b in badges) _log?.Write($"{Where} {NameOf(player.NetId)} badge {b.Id} ({b.Rarity})");
            }
            catch (Exception e)
            {
                LogError($"badges for {NameOf(player.NetId)}", e);
            }
        }
    }

    public static void LogError(string where, Exception e)
    {
        _log?.Write($"ERROR in {where}: {e}");
        Log.Error($"[WhoCarried] {where}: {e.Message}");
    }

    private static void Save()
    {
        string? path = StatsPath;
        if (path == null) return;
        try { RunStatsStore.Save(_stats, path); }
        catch (Exception e) { LogError("save", e); }
        SaveSummary();
    }

    private static void SaveSummary()
    {
        if (_runDir == null || _run == null) return;
        try
        {
            IRunState run = _run;
            RunFacts? facts = null;
            try { facts = GameReader.Facts(run); }
            catch (Exception e) { LogError("summary facts", e); }
            IReadOnlyDictionary<ulong, DefenseTotals> defense = new Dictionary<ulong, DefenseTotals>();
            try { defense = GameReader.Defense(run); }
            catch (Exception e) { LogError("summary defense", e); }
            IReadOnlyDictionary<ulong, IReadOnlyList<DeckCard>> decks = new Dictionary<ulong, IReadOnlyList<DeckCard>>();
            try { decks = GameReader.Decks(run); }
            catch (Exception e) { LogError("summary decks", e); }
            RunSummary.Save(RunSummary.From(_stats, facts, defense, decks), Path.Combine(_runDir, RunFolders.SummaryFile));
        }
        catch (Exception e) { LogError("summary.json", e); }
    }

    private static string NameOf(ulong? playerId) =>
        playerId is ulong id ? _names.GetValueOrDefault(id, id.ToString()) : "UNATTRIBUTED";

    private static string Describe(Creature? c)
    {
        if (c == null) return "null";
        if (c.Player != null) return $"player {NameOf(c.Player.NetId)}";
        if (c.PetOwner != null) return $"pet {c.Monster?.Id.Entry ?? "?"} of {NameOf(c.PetOwner.NetId)}";
        return c.Monster?.Id.Entry ?? "?";
    }

    private static string PowerSides(AbstractModel effect) =>
        effect is PowerModel power ? $", on {Describe(power.Owner)}, applied by {Describe(power.Applier)}" : "";

    private static string StackIds(PlayerChoiceContext? context) =>
        string.Join(",", GameCompat.ModelStack(context).Select(m => m.Id.Entry));

    private static IEnumerable<(PowerModel Power, ulong Player, int Share)> PartShares(DebuffBonusTracker.Amplifier amp, int hp)
    {
        if (amp.Parts == null)
        {
            foreach ((ulong player, int share) in DebuffBonusTracker.Share(amp.Power, hp)) yield return (amp.Power, player, share);
            yield break;
        }
        int[] byPart = DebuffBonus.SplitIndexed(hp, amp.Parts.Select(p => p.Weight).ToList());
        for (int i = 0; i < amp.Parts.Count; i++)
        {
            if (amp.Parts[i].Power is not PowerModel power || byPart[i] <= 0) continue;
            foreach ((ulong player, int share) in DebuffBonusTracker.Share(power, byPart[i])) yield return (power, player, share);
        }
    }

    public static void OnBlockStripped(PlayerChoiceContext? context, Creature target, decimal amount, Creature? remover) =>
        RecordBlockStrip(context, target, amount,
            new SourceCandidate(FactsExtractor.StackTop(context)?.Source ?? SourceRef.Unknown, FactsExtractor.PlayerIdOf(remover)), remover);

    public static void OnLegacyBlockStripped(Creature target, decimal amount)
    {
        if (!target.IsEnemy || target.Block <= 0 || amount <= 0m) return;
        AbstractModel? caller = SelfFire.Caller();
        if (caller == null) return;
        PlayerChoiceContext? context = GameCompat.RunningCardContext();
        SourceCandidate? effect = EffectSources.Running is AbstractModel running ? FactsExtractor.Candidate(running) : null;
        SourceCandidate? card = context?.LastInvolvedModel is CardModel playing ? FactsExtractor.Candidate(playing) : null;
        SourceCandidate? source = BlockStrip.LegacySource(FactsExtractor.Candidate(caller).Source, effect, card);
        RecordBlockStrip(context, target, amount, source, null);
    }

    private static void RecordBlockStrip(PlayerChoiceContext? context, Creature target, decimal amount, SourceCandidate? source,
                                          Creature? remover)
    {
        if (CombatManager.Instance.IsOverOrEnding || !target.IsEnemy || target.IsDead || FactsExtractor.HpInfinite(target) ||
            source?.OwnerId is not ulong player) return;
        int removed = BlockStrip.Removed(amount, target.Block);
        if (removed <= 0) return;
        RecordHit(player, source.Source, 0, removed, target, remover, context);
        Touch();
    }

    public static void OnHpSet(Creature creature, decimal amount)
    {
        if (!creature.IsEnemy || creature.IsDead || FactsExtractor.HpInfinite(creature)) return;
        int cut = HpCut.Amount(creature.CurrentHp, amount);
        if (cut <= 0) return;
        SourceCandidate? by = SelfFire.Caller() is CardModel callerCard ? ActiveCardMatching(callerCard) : null;
        if (by?.OwnerId == null)
            by = EffectSources.Running is AbstractModel running ? FactsExtractor.Candidate(running) : null;
        if (by?.OwnerId == null && SelfFire.Caller() is RelicModel kind && _run != null)
        {
            List<RelicModel> held = _run.Players.SelectMany(p => p.Relics).Where(r => r.GetType() == kind.GetType()).ToList();
            if (held.Count == 1) by = FactsExtractor.Candidate(held[0]);
        }
        if (by?.OwnerId is not ulong player)
        {
            _log?.Write($"{Where} {Describe(creature)} hp set {creature.CurrentHp} -> {amount}, no player behind it");
            return;
        }
        if (amount <= 0m)
        {
            RecordKill(player, by.Source, cut, creature, "direct kill");
            Touch();
            return;
        }
        _stats.RecordHpCut(player, by.Source, cut);
        _log?.Write($"{Where} " + LogReplay.HpCutLine(NameOf(player), by.Source, cut, Describe(creature)));
        Touch();
    }
}
