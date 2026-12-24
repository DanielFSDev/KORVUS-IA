using System.Globalization;

namespace Korvus.Casino
{
    public enum CasinoSummarySource
    {
        VirtualLive = 0,
        CsvLastSession = 1,
        CsvAllHistory = 2
    }

    public sealed record CasinoSpinOutcome(
        int Round,
        bool? Hit,
        int NetUnits,
        string StrategyName,
        string TargetDescription);

    public sealed record CasinoSessionSummary(
        string SourceLabel,
        int SpinsAnalyzed,
        int BetsSettled,
        int Hits,
        int NetUnits,
        int TotalWageredUnits,
        int MaxWinStreak,
        int MaxLossStreak,
        int CurrentStreak,
        int MaxDrawdownUnits,
        int CurrentParoliMultiplier,
        bool HasPendingBet,
        string? StopReason,
        IReadOnlyList<int> EquityCurve)
    {
        public double HitRatePct => BetsSettled > 0 ? (100.0 * Hits / BetsSettled) : 0.0;
        public double RoiPct => TotalWageredUnits > 0 ? (100.0 * NetUnits / TotalWageredUnits) : 0.0;
    }

    public sealed class CasinoBetSessionTracker
    {
        private sealed record PendingBet(
            IReadOnlyList<string> Targets,
            int ClicksPerTarget,
            string StrategyKey,
            IReadOnlyDictionary<string, int>? TargetWeights);

        // The table spins every ~43s: a longer gap means at least one result was not read.
        private const int MaxSecondsToNextSpin = 70;

        private PendingBet? _pendingBet;
        private readonly List<int> _equityCurve = new() { 0 };
        private string _lastParoliStrategyKey = string.Empty;

        public int BetsSettled { get; private set; }
        public int Hits { get; private set; }
        public int NetUnits { get; private set; }
        public int TotalWageredUnits { get; private set; }
        public int ConsecutiveLosses { get; private set; }
        public int CurrentWinStreak { get; private set; }
        public int MaxWinStreak { get; private set; }
        public int MaxLossStreak { get; private set; }
        public int PeakUnits { get; private set; }
        public int MaxDrawdownUnits { get; private set; }
        public int ParoliStep { get; private set; }
        public bool HasPendingBet => _pendingBet != null;
        public string? LastStopReason { get; private set; }
        public bool LastBetWasVoided { get; private set; }
        public IReadOnlyList<int> EquityCurve => _equityCurve;

        public void Reset()
        {
            _pendingBet = null;
            _equityCurve.Clear();
            _equityCurve.Add(0);
            BetsSettled = 0;
            Hits = 0;
            NetUnits = 0;
            TotalWageredUnits = 0;
            ConsecutiveLosses = 0;
            CurrentWinStreak = 0;
            MaxWinStreak = 0;
            MaxLossStreak = 0;
            PeakUnits = 0;
            MaxDrawdownUnits = 0;
            ParoliStep = 0;
            _lastParoliStrategyKey = string.Empty;
            LastStopReason = null;
            LastBetWasVoided = false;
        }

        /// <summary>Lets the user re-arm after a losing-streak stop without wiping the score or the warmup.</summary>
        public void AcknowledgeLossStreak() => ConsecutiveLosses = 0;

        public int GetParoliMultiplier(bool useParoliProgression, string strategyKey)
        {
            bool useParoli = useParoliProgression ||
                             string.Equals(strategyKey, "paroli", StringComparison.OrdinalIgnoreCase);
            if (!useParoli)
                return 1;
            if (!string.IsNullOrEmpty(_lastParoliStrategyKey) &&
                !string.Equals(_lastParoliStrategyKey, strategyKey ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                return 1;
            return 1 << Math.Clamp(ParoliStep, 0, 2);
        }

        public bool PlaceBet(
            IReadOnlyList<string> targets,
            int clicksPerTarget,
            string strategyKey,
            IReadOnlyDictionary<string, int>? targetWeights = null)
        {
            if (targets == null || targets.Count == 0 || clicksPerTarget <= 0)
                return false;

            _pendingBet = new PendingBet(targets.ToList(), clicksPerTarget, strategyKey ?? string.Empty, targetWeights);
            LastStopReason = null;
            return true;
        }

        public string? Settle(RouletteSpinRow row, CasinoSettings settings, bool enforceStops, string modeLabel = "Auto-Aposta")
        {
            LastBetWasVoided = false;
            if (_pendingBet == null)
                return null;

            var bet = _pendingBet;
            _pendingBet = null;

            if (row.IntervalSeconds is not (>= 0 and < MaxSecondsToNextSpin))
            {
                // This row is not the spin the bet was placed on, so its real outcome is unknown.
                LastBetWasVoided = true;
                ParoliStep = 0;
                _lastParoliStrategyKey = string.Empty;
                return null;
            }

            var (hit, netUnits, wagered) = RouletteCore.EvaluateRealTargetsBet(
                bet.Targets,
                bet.ClicksPerTarget,
                row,
                bet.TargetWeights);
            BetsSettled++;
            NetUnits += netUnits;
            TotalWageredUnits += wagered;
            _equityCurve.Add(NetUnits);

            if (NetUnits > PeakUnits)
                PeakUnits = NetUnits;
            int dd = PeakUnits - NetUnits;
            if (dd > MaxDrawdownUnits)
                MaxDrawdownUnits = dd;

            bool useParoli = settings.AutoBetUseParoliProgression ||
                             string.Equals(bet.StrategyKey, "paroli", StringComparison.OrdinalIgnoreCase);
            if (!useParoli)
            {
                ParoliStep = 0;
                _lastParoliStrategyKey = string.Empty;
            }
            else if (!string.Equals(_lastParoliStrategyKey, bet.StrategyKey, StringComparison.OrdinalIgnoreCase))
            {
                ParoliStep = 0;
                _lastParoliStrategyKey = bet.StrategyKey;
            }

            if (hit)
            {
                Hits++;
                CurrentWinStreak++;
                if (CurrentWinStreak > MaxWinStreak)
                    MaxWinStreak = CurrentWinStreak;
                ConsecutiveLosses = 0;
                if (useParoli)
                    ParoliStep = (ParoliStep + 1) % 3;
            }
            else if (netUnits < 0)
            {
                CurrentWinStreak = 0;
                ConsecutiveLosses++;
                if (ConsecutiveLosses > MaxLossStreak)
                    MaxLossStreak = ConsecutiveLosses;
                ParoliStep = 0;
            }

            if (enforceStops)
                LastStopReason = GetStopReason(settings, modeLabel);

            return enforceStops ? LastStopReason : null;
        }

        public string? GetStopReason(CasinoSettings settings, string modeLabel)
        {
            if (settings.AutoBetStopWinUnits > 0 && NetUnits >= settings.AutoBetStopWinUnits)
                return $"Stop-Win atingido (+{NetUnits} un.) — {modeLabel} pausado!";

            if (settings.AutoBetStopLossUnits > 0 && NetUnits <= -settings.AutoBetStopLossUnits)
                return $"Stop-Loss atingido ({NetUnits} un.) — {modeLabel} pausado!";

            if (settings.AutoBetMaxConsecutiveLosses > 0 && ConsecutiveLosses >= settings.AutoBetMaxConsecutiveLosses)
                return $"Stop: {ConsecutiveLosses} erros seguidos — {modeLabel} pausado!";

            if (settings.AutoBetMaxBetsPerSession > 0 && BetsSettled >= settings.AutoBetMaxBetsPerSession)
                return $"Limite de {settings.AutoBetMaxBetsPerSession} apostas atingido — {modeLabel} pausado!";

            return null;
        }

        public RealAutoBetStats ToRealAutoBetStats(bool useParoliProgression, string activeStrategyKey) =>
            new(
                BetsSettled,
                Hits,
                NetUnits,
                ConsecutiveLosses,
                ParoliStep,
                GetParoliMultiplier(useParoliProgression, activeStrategyKey),
                HasPendingBet);

        public CasinoSessionSummary ToSummary(
            string sourceLabel,
            int spinsAnalyzed,
            bool useParoliProgression,
            string activeStrategyKey)
        {
            int currentStreak = CurrentWinStreak > 0 ? CurrentWinStreak : -ConsecutiveLosses;
            return new CasinoSessionSummary(
                SourceLabel: sourceLabel,
                SpinsAnalyzed: spinsAnalyzed,
                BetsSettled: BetsSettled,
                Hits: Hits,
                NetUnits: NetUnits,
                TotalWageredUnits: TotalWageredUnits,
                MaxWinStreak: MaxWinStreak,
                MaxLossStreak: MaxLossStreak,
                CurrentStreak: currentStreak,
                MaxDrawdownUnits: MaxDrawdownUnits,
                CurrentParoliMultiplier: GetParoliMultiplier(useParoliProgression, activeStrategyKey),
                HasPendingBet: HasPendingBet,
                StopReason: LastStopReason,
                EquityCurve: _equityCurve.ToArray());
        }
    }

    public static class CasinoCsvAnalytics
    {
        public static CasinoSessionSummary ReplayHistory(
            IReadOnlyList<RouletteSpinRow> allRows,
            CasinoSettings settings,
            bool onlyLastSession) =>
            ReplayHistoryCore(allRows, settings, onlyLastSession, outcomesOut: null);

        public static Dictionary<int, CasinoSpinOutcome> ComputeSpinOutcomes(
            IReadOnlyList<RouletteSpinRow> allRows,
            CasinoSettings settings)
        {
            var outcomes = new Dictionary<int, CasinoSpinOutcome>(allRows?.Count ?? 0);
            ReplayHistoryCore(allRows ?? Array.Empty<RouletteSpinRow>(), settings, onlyLastSession: false, outcomesOut: outcomes);
            return outcomes;
        }

        private static CasinoSessionSummary ReplayHistoryCore(
            IReadOnlyList<RouletteSpinRow> allRows,
            CasinoSettings settings,
            bool onlyLastSession,
            Dictionary<int, CasinoSpinOutcome>? outcomesOut)
        {
            if (allRows == null || allRows.Count == 0)
            {
                return new CasinoSessionSummary(
                    SourceLabel: onlyLastSession ? "CSV • Última Sessão (0 giros)" : "CSV • Histórico Completo (0 giros)",
                    SpinsAnalyzed: 0,
                    BetsSettled: 0,
                    Hits: 0,
                    NetUnits: 0,
                    TotalWageredUnits: 0,
                    MaxWinStreak: 0,
                    MaxLossStreak: 0,
                    CurrentStreak: 0,
                    MaxDrawdownUnits: 0,
                    CurrentParoliMultiplier: 1,
                    HasPendingBet: false,
                    StopReason: null,
                    EquityCurve: new[] { 0 });
            }

            IReadOnlyList<RouletteSpinRow> targetRows = allRows;
            var priorContextRows = new List<RouletteSpinRow>();
            string sessionTag = "";
            if (onlyLastSession)
            {
                string lastSessionId = allRows[^1].SessionId;
                if (!string.IsNullOrWhiteSpace(lastSessionId))
                {
                    var selected = new List<RouletteSpinRow>();
                    bool inLastSession = false;
                    foreach (var r in allRows)
                    {
                        if (string.Equals(r.SessionId, lastSessionId, StringComparison.OrdinalIgnoreCase))
                        {
                            inLastSession = true;
                            selected.Add(r);
                        }
                        else if (!inLastSession)
                        {
                            priorContextRows.Add(r);
                        }
                    }
                    targetRows = selected;
                    sessionTag = $" ({lastSessionId})";
                }
            }

            var simulator = new RoulettePaperSimulator();
            var tracker = new CasinoBetSessionTracker();
            var seenRows = new List<RouletteSpinRow>(priorContextRows.Count + targetRows.Count);
            seenRows.AddRange(priorContextRows);
            var deterministicRng = new Random(1337);

            string? stickyLeader = null;
            string? challengerKey = null;
            int challengerStreak = 0;
            const int hysteresisSpins = 3;
            string? currentSessionId = targetRows.Count > 0 && !string.IsNullOrWhiteSpace(targetRows[0].SessionId)
                ? targetRows[0].SessionId
                : null;

            int baseClicks = Math.Clamp(settings.AutoBetClicksPerTarget, 1, 5);
            RoulettePrediction prediction = RouletteCore.GeneratePrediction(seenRows, settings.MovingWindow, deterministicRng);
            StrategyRecommendation activeRec = RouletteCore.ResolveRecommendation(
                simulator.Strategies,
                prediction,
                settings.PinnedStrategyKey,
                simulator.SessionSpins,
                settings.WarmupSpins,
                settings.RequireProfit,
                settings.RankingMode,
                stickyLeader,
                settings.AutoBetMaxChipsPerSpin);

            for (int i = 0; i < targetRows.Count; i++)
            {
                var row = targetRows[i];

                if (!onlyLastSession &&
                    !string.IsNullOrWhiteSpace(row.SessionId) &&
                    !string.IsNullOrWhiteSpace(currentSessionId) &&
                    !string.Equals(row.SessionId, currentSessionId, StringComparison.OrdinalIgnoreCase))
                {
                    // New recorded session boundary: reset session simulator & leader hysteresis
                    simulator.Reset();
                    stickyLeader = null;
                    challengerKey = null;
                    challengerStreak = 0;
                    currentSessionId = row.SessionId;
                    activeRec = RouletteCore.ResolveRecommendation(
                        simulator.Strategies,
                        prediction,
                        settings.PinnedStrategyKey,
                        simulator.SessionSpins,
                        settings.WarmupSpins,
                        settings.RequireProfit,
                        settings.RankingMode,
                        stickyLeader,
                        settings.AutoBetMaxChipsPerSpin);
                }
                else if (string.IsNullOrWhiteSpace(currentSessionId) && !string.IsNullOrWhiteSpace(row.SessionId))
                {
                    currentSessionId = row.SessionId;
                }

                if (outcomesOut != null)
                {
                    if (activeRec.IsActionable && (row.IntervalSeconds == null || row.IntervalSeconds is >= 0 and < 70))
                    {
                        var (hit, netUnits, _) = RouletteCore.EvaluateRealTargetsBet(
                            activeRec.TableTargets,
                            1,
                            row,
                            activeRec.TargetWeights);
                        outcomesOut[row.Round] = new CasinoSpinOutcome(
                            row.Round,
                            hit,
                            netUnits,
                            activeRec.Name,
                            activeRec.TargetDescription);
                    }
                    else
                    {
                        outcomesOut[row.Round] = new CasinoSpinOutcome(
                            row.Round,
                            null,
                            0,
                            activeRec.Name,
                            activeRec.TargetDescription);
                    }
                }

                if (tracker.HasPendingBet)
                {
                    tracker.Settle(row, settings, enforceStops: false);
                }

                simulator.Settle(row, prediction);
                seenRows.Add(row);
                prediction = RouletteCore.GeneratePrediction(seenRows, settings.MovingWindow, deterministicRng);

                if (string.IsNullOrWhiteSpace(settings.PinnedStrategyKey))
                {
                    var rawTop = RouletteCore.ResolveRecommendation(
                        simulator.Strategies,
                        prediction,
                        string.Empty,
                        simulator.SessionSpins,
                        settings.WarmupSpins,
                        settings.RequireProfit,
                        settings.RankingMode,
                        stickyLeaderKey: null,
                        settings.AutoBetMaxChipsPerSpin);

                    if (!rawTop.IsActionable || string.IsNullOrEmpty(rawTop.Key))
                    {
                        if (!string.IsNullOrEmpty(stickyLeader))
                        {
                            var stickyStillValid = RouletteCore.ResolveRecommendation(
                                simulator.Strategies,
                                prediction,
                                string.Empty,
                                simulator.SessionSpins,
                                settings.WarmupSpins,
                                settings.RequireProfit,
                                settings.RankingMode,
                                stickyLeaderKey: stickyLeader,
                                settings.AutoBetMaxChipsPerSpin);

                            if (!stickyStillValid.IsActionable ||
                                !string.Equals(stickyStillValid.Key, stickyLeader, StringComparison.OrdinalIgnoreCase))
                            {
                                stickyLeader = null;
                            }
                        }
                        challengerKey = null;
                        challengerStreak = 0;
                    }
                    else if (string.IsNullOrEmpty(stickyLeader))
                    {
                        stickyLeader = rawTop.Key;
                    }
                    else
                    {
                        var stickyCheck = RouletteCore.ResolveRecommendation(
                            simulator.Strategies,
                            prediction,
                            string.Empty,
                            simulator.SessionSpins,
                            settings.WarmupSpins,
                            settings.RequireProfit,
                            settings.RankingMode,
                            stickyLeaderKey: stickyLeader,
                            settings.AutoBetMaxChipsPerSpin);

                        if (!stickyCheck.IsActionable ||
                            !string.Equals(stickyCheck.Key, stickyLeader, StringComparison.OrdinalIgnoreCase))
                        {
                            stickyLeader = rawTop.Key;
                            challengerKey = null;
                            challengerStreak = 0;
                        }
                        else if (string.Equals(rawTop.Key, stickyLeader, StringComparison.OrdinalIgnoreCase))
                        {
                            challengerKey = null;
                            challengerStreak = 0;
                        }
                        else if (string.Equals(challengerKey, rawTop.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            challengerStreak++;
                            if (challengerStreak >= hysteresisSpins)
                            {
                                stickyLeader = rawTop.Key;
                                challengerKey = null;
                                challengerStreak = 0;
                            }
                        }
                        else
                        {
                            challengerKey = rawTop.Key;
                            challengerStreak = 1;
                        }
                    }
                }

                activeRec = RouletteCore.ResolveRecommendation(
                    simulator.Strategies,
                    prediction,
                    settings.PinnedStrategyKey,
                    simulator.SessionSpins,
                    settings.WarmupSpins,
                    settings.RequireProfit,
                    settings.RankingMode,
                    stickyLeader,
                    settings.AutoBetMaxChipsPerSpin);

                if (activeRec.IsActionable && i < targetRows.Count - 1)
                {
                    int mult = tracker.GetParoliMultiplier(settings.AutoBetUseParoliProgression, activeRec.Key);
                    int effClicks = RouletteCore.ComputeClicksPerTarget(
                        activeRec.TableTargets,
                        activeRec.TargetWeights,
                        baseClicks,
                        mult,
                        settings.AutoBetClickIntervalMs,
                        settings.AutoBetMaxChipsPerSpin);
                    tracker.PlaceBet(activeRec.TableTargets, effClicks, activeRec.Key, activeRec.TargetWeights);
                }
            }

            string label = onlyLastSession
                ? $"CSV • Última Sessão{sessionTag} ({targetRows.Count} giros)"
                : $"CSV • Histórico Completo ({targetRows.Count} giros)";

            return tracker.ToSummary(
                label,
                targetRows.Count,
                settings.AutoBetUseParoliProgression,
                activeRec.Key);
        }
    }
}
