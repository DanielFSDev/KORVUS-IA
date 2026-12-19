using System.Globalization;
using System.IO;

namespace Korvus.Casino
{
    public sealed record RouletteSpinRow(
        int Round,
        DateTime Timestamp,
        int Number,
        string Color,
        string Parity,
        string Size,
        string Dozen,
        string Column,
        bool InArc1114,
        double Confidence,
        string SessionId,
        int? IntervalSeconds);

    public sealed class RoulettePrediction
    {
        public string Color { get; init; } = "Vermelho";
        public string RandomColor { get; init; } = "Preto";
        public string Parity { get; init; } = "Par";
        public string Size { get; init; } = "Baixo";
        public List<string> Dozens { get; init; } = new() { "1a", "2a" };
        public string ColdDozen20 { get; init; } = "1a";
        public string Column { get; init; } = "1a";
        public List<int> Numbers3 { get; init; } = new() { 5, 10, 16 };
        public List<int> Rand12 { get; init; } = new();
        public List<int> Hot12 { get; init; } = new();
        public List<int> Cold12 { get; init; } = new();
        public List<int> Neighbors9 { get; init; } = new();
        public List<int> Neighbors11 { get; init; } = new();
        public string? ReversalColor { get; init; }
        public int WindowSize { get; init; } = 50;
    }

    public sealed class StrategyState
    {
        public string Key { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public string ShortName => Label.Split(" (")[0];
        public int Balance { get; set; } = RouletteCore.InitialBankroll;
        public int Peak { get; set; } = RouletteCore.InitialBankroll;
        public int MaxDrawdown { get; set; }
        public int Bets { get; set; }
        public int Hits { get; set; }
        public int Volume { get; set; }
        public int? BustedAtRound { get; set; }
        public bool? LastHit { get; set; }
        public int LastDelta { get; set; }

        public StrategyState Clone() => new()
        {
            Key = Key,
            Label = Label,
            Balance = Balance,
            Peak = Peak,
            MaxDrawdown = MaxDrawdown,
            Bets = Bets,
            Hits = Hits,
            Volume = Volume,
            BustedAtRound = BustedAtRound,
            LastHit = LastHit,
            LastDelta = LastDelta
        };
    }

    public sealed record StrategyRecommendation(
        string Key,
        string Name,
        string TargetDescription,
        IReadOnlyList<string> TableTargets,
        bool IsActionable);

    public static class RouletteCore
    {
        public const int InitialBankroll = 100_000;
        public const int DefaultWarmupSpins = 15;
        public const double MinStableHitRate = 0.30;

        public static readonly HashSet<int> RedNumbers = new()
        {
            1, 3, 5, 7, 9, 12, 14, 16, 18, 19, 21, 23, 25, 27, 30, 32, 34, 36
        };

        public static readonly HashSet<int> Arc1114 = new()
        {
            11, 30, 8, 23, 10, 5, 24, 16, 33, 1, 20, 14
        };

        public static readonly int[] EuropeanWheel =
        {
            0, 32, 15, 19, 4, 21, 2, 25, 17, 34, 6, 27, 13, 36, 11, 30, 8, 23, 10,
            5, 24, 16, 33, 1, 20, 14, 31, 9, 22, 18, 29, 7, 28, 12, 35, 3, 26
        };

        private static readonly Dictionary<int, int> WheelPosition = EuropeanWheel
            .Select((num, idx) => (num, idx))
            .ToDictionary(x => x.num, x => x.idx);

        public static readonly IReadOnlyDictionary<string, (double X, double Y)> TableCoordsNorm;

        private static readonly Dictionary<string, string> DozenRanges = new()
        {
            ["1a"] = "1–12",
            ["2a"] = "13–24",
            ["3a"] = "25–36"
        };

        private static readonly Dictionary<string, int[]> ColumnNumbers = new()
        {
            ["1a"] = Enumerable.Range(1, 36).Where(n => (n - 1) % 3 == 0).ToArray(),
            ["2a"] = Enumerable.Range(1, 36).Where(n => (n - 1) % 3 == 1).ToArray(),
            ["3a"] = Enumerable.Range(1, 36).Where(n => (n - 1) % 3 == 2).ToArray()
        };

        static RouletteCore()
        {
            var coords = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase)
            {
                ["0"] = (236.89 / 1920.0, 367.11 / 1080.0),
                ["duzia_1a"] = (440.0 / 1920.0, 672.0 / 1080.0),
                ["duzia_2a"] = (960.0 / 1920.0, 672.0 / 1080.0),
                ["duzia_3a"] = (1480.0 / 1920.0, 672.0 / 1080.0),
                ["baixo"] = (275.0 / 1920.0, 778.0 / 1080.0),
                ["par"] = (545.0 / 1920.0, 778.0 / 1080.0),
                ["preto"] = (820.0 / 1920.0, 778.0 / 1080.0),
                ["vermelho"] = (1100.0 / 1920.0, 778.0 / 1080.0),
                ["impar"] = (1380.0 / 1920.0, 778.0 / 1080.0),
                ["alto"] = (1650.0 / 1920.0, 778.0 / 1080.0),
                ["col_3a"] = (1648.0 / 1920.0, 252.0 / 1080.0),
                ["col_2a"] = (1692.0 / 1920.0, 370.0 / 1080.0),
                ["col_1a"] = (1748.0 / 1920.0, 527.0 / 1080.0),
            };

            (double x0, double dx, double ym)[] rowFits =
            {
                (376.98 / 1920.0, 105.65 / 1920.0, 252.16 / 1080.0),
                (340.79 / 1920.0, 112.50 / 1920.0, 370.40 / 1080.0),
                (289.20 / 1920.0, 121.72 / 1920.0, 527.30 / 1080.0),
            };

            for (int n = 1; n <= 36; n++)
            {
                int col = (n - 1) / 3;
                int row = 2 - ((n - 1) % 3);
                var (x0, dx, ym) = rowFits[row];
                coords[n.ToString(CultureInfo.InvariantCulture)] = (x0 + dx * col, ym);
            }

            TableCoordsNorm = coords;
        }

        public static string GetColor(int n) =>
            n == 0 ? "Verde" : (RedNumbers.Contains(n) ? "Vermelho" : "Preto");

        public static RouletteSpinRow CreateRow(int round, DateTime ts, int num, double confidence, string sessionId, int? intervalSec)
        {
            string color = GetColor(num);
            string parity = num == 0 ? "Zero" : (num % 2 == 0 ? "Par" : "Impar");
            string size = num == 0 ? "Zero" : (num <= 18 ? "Baixo" : "Alto");
            string dozen = num == 0 ? "Zero" : (num <= 12 ? "1a" : (num <= 24 ? "2a" : "3a"));
            string column = num == 0 ? "Zero" : $"{((num - 1) % 3) + 1}a";
            return new RouletteSpinRow(round, ts, num, color, parity, size, dozen, column, Arc1114.Contains(num), confidence, sessionId, intervalSec);
        }

        public static List<int> WheelNeighbors(int centerNum, int radius = 5)
        {
            int idx = WheelPosition.GetValueOrDefault(centerNum, 0);
            int total = EuropeanWheel.Length;
            var result = new List<int>(radius * 2 + 1);
            for (int d = -radius; d <= radius; d++)
            {
                int pos = ((idx + d) % total + total) % total;
                result.Add(EuropeanWheel[pos]);
            }
            return result;
        }

        private static string PickLarger(string a, int na, string b, int nb, Random rng)
        {
            if (na == nb) return rng.Next(2) == 0 ? a : b;
            return na > nb ? a : b;
        }

        private static List<string> SortUnbiased(IEnumerable<(string Key, int Count)> items, bool descending, Random rng)
        {
            var list = items.OrderBy(_ => rng.Next()).ToList();
            return (descending
                ? list.OrderByDescending(x => x.Count)
                : list.OrderBy(x => x.Count))
                .Select(x => x.Key)
                .ToList();
        }

        public static RoulettePrediction GeneratePrediction(IReadOnlyList<RouletteSpinRow> rows, int windowSize, Random? rng = null)
        {
            rng ??= Random.Shared;
            int win = windowSize > 0 ? windowSize : 0;
            var rand12 = Enumerable.Range(0, 37).OrderBy(_ => rng.Next()).Take(12).OrderBy(x => x).ToList();
            string randColor = rng.Next(2) == 0 ? "Vermelho" : "Preto";

            if (rows.Count == 0)
            {
                var dozInit = new[] { "1a", "2a", "3a" }.OrderBy(_ => rng.Next()).Take(2).ToList();
                return new RoulettePrediction
                {
                    Color = rng.Next(2) == 0 ? "Vermelho" : "Preto",
                    RandomColor = randColor,
                    Parity = rng.Next(2) == 0 ? "Par" : "Impar",
                    Size = rng.Next(2) == 0 ? "Baixo" : "Alto",
                    Dozens = dozInit,
                    ColdDozen20 = new[] { "1a", "2a", "3a" }[rng.Next(3)],
                    Column = new[] { "1a", "2a", "3a" }[rng.Next(3)],
                    Numbers3 = new List<int> { 5, 10, 16 },
                    Rand12 = rand12,
                    Hot12 = new List<int> { 5, 10, 11, 14, 16, 17, 20, 23, 25, 29, 30, 36 },
                    Cold12 = new List<int> { 1, 2, 4, 6, 7, 8, 9, 12, 13, 15, 18, 21 },
                    Neighbors9 = WheelNeighbors(0, 4).OrderBy(x => x).ToList(),
                    Neighbors11 = WheelNeighbors(0, 5).OrderBy(x => x).ToList(),
                    ReversalColor = null,
                    WindowSize = win
                };
            }

            IReadOnlyList<RouletteSpinRow> winRows = win > 0 && rows.Count > win
                ? rows.Skip(rows.Count - win).ToList()
                : rows;

            int red = winRows.Count(r => r.Color == "Vermelho");
            int black = winRows.Count(r => r.Color == "Preto");
            int even = winRows.Count(r => r.Parity == "Par");
            int odd = winRows.Count(r => r.Parity == "Impar");
            int low = winRows.Count(r => r.Size == "Baixo");
            int high = winRows.Count(r => r.Size == "Alto");

            var dozenCounts = new[] { "1a", "2a", "3a" }
                .Select(d => (d, winRows.Count(r => r.Dozen == d)));
            var topDozens = SortUnbiased(dozenCounts, descending: true, rng).Take(2).ToList();

            var recent20 = rows.Count > 20 ? rows.Skip(rows.Count - 20).ToList() : rows;
            var doz20Counts = new[] { "1a", "2a", "3a" }
                .Select(d => (d, recent20.Count(r => r.Dozen == d)));
            string coldDozen20 = SortUnbiased(doz20Counts, descending: false, rng)[0];

            var colCounts = new[] { "1a", "2a", "3a" }
                .Select(c => (c, winRows.Count(r => r.Column == c)));
            string topCol = SortUnbiased(colCounts, descending: true, rng)[0];

            int[] countsWin = new int[37];
            int[] lastIdxWin = Enumerable.Repeat(-1, 37).ToArray();
            for (int i = 0; i < winRows.Count; i++)
            {
                int n = winRows[i].Number;
                if (n is >= 0 and <= 36)
                {
                    countsWin[n]++;
                    lastIdxWin[n] = i;
                }
            }

            int[] lastIdxAll = Enumerable.Repeat(-1, 37).ToArray();
            for (int i = 0; i < rows.Count; i++)
            {
                int n = rows[i].Number;
                if (n is >= 0 and <= 36)
                    lastIdxAll[n] = i;
            }

            var hotSorted = Enumerable.Range(0, 37)
                .OrderByDescending(n => countsWin[n])
                .ThenByDescending(n => lastIdxWin[n])
                .ToList();

            var coldSorted = Enumerable.Range(0, 37)
                .OrderBy(n => lastIdxAll[n])
                .ThenBy(n => countsWin[n])
                .ToList();

            string? reversalColor = null;
            if (rows.Count >= 4)
            {
                var last4 = rows.Skip(rows.Count - 4).ToList();
                bool sameSession = !string.IsNullOrEmpty(last4[0].SessionId) &&
                                   last4.All(r => r.SessionId == last4[0].SessionId);
                bool consecutiveIntervals = last4.Skip(1).All(r => r.IntervalSeconds is >= 0 and < 70);
                if (sameSession && consecutiveIntervals &&
                    (last4[0].Color == "Vermelho" || last4[0].Color == "Preto") &&
                    last4.All(r => r.Color == last4[0].Color))
                {
                    reversalColor = last4[0].Color == "Vermelho" ? "Preto" : "Vermelho";
                }
            }

            return new RoulettePrediction
            {
                Color = PickLarger("Vermelho", red, "Preto", black, rng),
                RandomColor = randColor,
                Parity = PickLarger("Par", even, "Impar", odd, rng),
                Size = PickLarger("Baixo", low, "Alto", high, rng),
                Dozens = topDozens,
                ColdDozen20 = coldDozen20,
                Column = topCol,
                Numbers3 = hotSorted.Take(3).ToList(),
                Rand12 = rand12,
                Hot12 = hotSorted.Take(12).OrderBy(x => x).ToList(),
                Cold12 = coldSorted.Take(12).OrderBy(x => x).ToList(),
                Neighbors9 = WheelNeighbors(rows[^1].Number, 4).OrderBy(x => x).ToList(),
                Neighbors11 = WheelNeighbors(rows[^1].Number, 5).OrderBy(x => x).ToList(),
                ReversalColor = reversalColor,
                WindowSize = win
            };
        }

        public static double GetRoi(StrategyState st, int initialBankroll = InitialBankroll) =>
            st.Volume <= 0 ? 0.0 : (st.Balance - initialBankroll) / (double)st.Volume;

        public static double GetHitRate(StrategyState st) =>
            st.Bets <= 0 ? 0.0 : st.Hits / (double)st.Bets;

        public static double GetStableScore(StrategyState st, int initialBankroll = InitialBankroll)
        {
            if (st.Volume <= 0) return 0.0;
            int profit = st.Balance - initialBankroll;
            double roi = profit / (double)st.Volume;
            double ddFrac = Math.Max(0.0, st.MaxDrawdown) / Math.Max(1.0, initialBankroll);
            double ddPenalty = 1.0 + 4.0 * ddFrac;
            double hitFactor = profit > 0 ? Math.Min(1.0, GetHitRate(st) / MinStableHitRate) : 1.0;
            return (roi / ddPenalty) * hitFactor;
        }

        public static (int Active, double Primary, double Secondary, int Balance, int Hits) GetRankingKey(
            StrategyState st, string mode, int initialBankroll = InitialBankroll)
        {
            int active = st.BustedAtRound == null ? 1 : 0;
            return mode switch
            {
                "estavel" => (active, GetStableScore(st, initialBankroll), GetRoi(st, initialBankroll), st.Balance, st.Hits),
                "roi" => (active, GetRoi(st, initialBankroll), st.Balance, st.Balance, st.Hits),
                _ => (active, st.Balance, st.Hits, st.Balance, st.Hits)
            };
        }

        public static List<string> GetTableTargets(string key, RoulettePrediction? p)
        {
            if (p == null) return new List<string>();
            return key switch
            {
                "arco" => Arc1114.OrderBy(x => x).Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "hot12" => p.Hot12.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "cold12" => p.Cold12.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "rand12" => p.Rand12.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "vizinhos9" => p.Neighbors9.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "vizinhos11" => p.Neighbors11.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "numeros3" => p.Numbers3.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToList(),
                "coluna" => p.Column is "1a" or "2a" or "3a" ? new List<string> { $"col_{p.Column}" } : new List<string>(),
                "duzia_fria20" => p.ColdDozen20 is "1a" or "2a" or "3a" ? new List<string> { $"duzia_{p.ColdDozen20}" } : new List<string>(),
                "duzias2" => p.Dozens.Where(d => d is "1a" or "2a" or "3a").Select(d => $"duzia_{d}").ToList(),
                "james_bond" => new List<string> { "alto", "0", "13", "14", "15", "16", "17", "18" },
                "cor_col_cruz" => new List<string> { "preto", "col_3a" },
                "cor" or "paroli" or "dalembert" => p.Color == "Vermelho" ? new List<string> { "vermelho" } : new List<string> { "preto" },
                "cor_rand" => p.RandomColor == "Vermelho" ? new List<string> { "vermelho" } : new List<string> { "preto" },
                "paridade" => p.Parity == "Par" ? new List<string> { "par" } : new List<string> { "impar" },
                "grandeza" => p.Size == "Baixo" ? new List<string> { "baixo" } : new List<string> { "alto" },
                "reversao4" => p.ReversalColor == "Vermelho"
                    ? new List<string> { "vermelho" }
                    : (p.ReversalColor == "Preto" ? new List<string> { "preto" } : new List<string>()),
                _ => new List<string>()
            };
        }

        public static string DescribeTargets(string key, RoulettePrediction? p)
        {
            if (p == null) return "—";
            return key switch
            {
                "arco" => string.Join(", ", Arc1114.OrderBy(x => x)),
                "hot12" => p.Hot12.Count > 0 ? string.Join(", ", p.Hot12) : "—",
                "cold12" => p.Cold12.Count > 0 ? string.Join(", ", p.Cold12) : "—",
                "rand12" => p.Rand12.Count > 0 ? string.Join(", ", p.Rand12) : "—",
                "vizinhos9" => p.Neighbors9.Count > 0 ? string.Join(", ", p.Neighbors9) : "—",
                "vizinhos11" => p.Neighbors11.Count > 0 ? string.Join(", ", p.Neighbors11) : "—",
                "numeros3" => p.Numbers3.Count > 0 ? string.Join(", ", p.Numbers3) : "—",
                "coluna" => ColumnNumbers.TryGetValue(p.Column, out var nums) ? $"{p.Column} col: {string.Join(", ", nums)}" : "—",
                "duzia_fria20" => $"{p.ColdDozen20} dúzia ({DozenRanges.GetValueOrDefault(p.ColdDozen20, "?")})",
                "duzias2" => string.Join(" + ", p.Dozens.Select(d => $"{d} ({DozenRanges.GetValueOrDefault(d, "?")})")),
                "james_bond" => "0, 13–18, 19–36 (25n)",
                "cor_col_cruz" => "Preto (18n) + 3a col",
                "cor" or "paroli" or "dalembert" => $"{p.Color} (18n)",
                "cor_rand" => $"{p.RandomColor} (18n)",
                "paridade" => p.Parity == "Par" ? "Par (2..36)" : "Ímpar (1..35)",
                "grandeza" => p.Size == "Baixo" ? "Baixo (1–18)" : "Alto (19–36)",
                "reversao4" => !string.IsNullOrEmpty(p.ReversalColor) ? $"{p.ReversalColor} (gatilho ativo)" : "Aguardando 4 cores iguais",
                _ => "—"
            };
        }

        /// <summary>
        /// Evaluates net profit/loss in unit chips (1 chip = 1 unit per click) for a real table bet on the given targets.
        /// </summary>
        public static (bool Hit, int NetUnits, int RiskUnits) EvaluateRealTargetsBet(
            IReadOnlyList<string> targets,
            int clicksPerTarget,
            RouletteSpinRow outcome)
        {
            if (targets.Count == 0 || clicksPerTarget <= 0)
                return (false, 0, 0);

            int risk = targets.Count * clicksPerTarget;
            int totalReturn = 0;

            foreach (string rawTarget in targets)
            {
                string t = rawTarget.Trim().ToLowerInvariant();
                if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                {
                    if (outcome.Number == num)
                        totalReturn += 36 * clicksPerTarget; // 35:1 + stake back
                }
                else if (t == "vermelho" && outcome.Color == "Vermelho") totalReturn += 2 * clicksPerTarget;
                else if (t == "preto" && outcome.Color == "Preto") totalReturn += 2 * clicksPerTarget;
                else if (t == "par" && outcome.Parity == "Par") totalReturn += 2 * clicksPerTarget;
                else if (t == "impar" && outcome.Parity == "Impar") totalReturn += 2 * clicksPerTarget;
                else if (t == "baixo" && outcome.Size == "Baixo") totalReturn += 2 * clicksPerTarget;
                else if (t == "alto" && outcome.Size == "Alto") totalReturn += 2 * clicksPerTarget;
                else if (t == "duzia_1a" && outcome.Dozen == "1a") totalReturn += 3 * clicksPerTarget;
                else if (t == "duzia_2a" && outcome.Dozen == "2a") totalReturn += 3 * clicksPerTarget;
                else if (t == "duzia_3a" && outcome.Dozen == "3a") totalReturn += 3 * clicksPerTarget;
                else if (t == "col_1a" && outcome.Column == "1a") totalReturn += 3 * clicksPerTarget;
                else if (t == "col_2a" && outcome.Column == "2a") totalReturn += 3 * clicksPerTarget;
                else if (t == "col_3a" && outcome.Column == "3a") totalReturn += 3 * clicksPerTarget;
            }

            int net = totalReturn - risk;
            return (net > 0, net, risk);
        }

        public static StrategyRecommendation ResolveRecommendation(
            IReadOnlyDictionary<string, StrategyState> strategies,
            RoulettePrediction? prediction,
            string pinnedKey,
            int sessionSpins,
            int warmupSpins,
            bool requireProfit,
            string rankingMode,
            string? stickyLeaderKey = null)
        {
            if (strategies.Count == 0 || prediction == null)
                return new StrategyRecommendation(string.Empty, "Aguardando", "—", Array.Empty<string>(), false);

            if (!string.IsNullOrWhiteSpace(pinnedKey) && strategies.TryGetValue(pinnedKey, out var pinned))
            {
                var targets = GetTableTargets(pinnedKey, prediction);
                return new StrategyRecommendation(
                    pinnedKey,
                    pinned.ShortName,
                    DescribeTargets(pinnedKey, prediction),
                    targets,
                    targets.Count > 0);
            }

            if (warmupSpins > 0 && sessionSpins < warmupSpins)
            {
                int remaining = warmupSpins - sessionSpins;
                string plural = remaining == 1 ? "giro" : "giros";
                return new StrategyRecommendation(
                    string.Empty,
                    $"Aquecendo ({sessionSpins}/{warmupSpins}g)",
                    $"Aguardando mais {remaining} {plural} para liberar indicação",
                    Array.Empty<string>(),
                    false);
            }

            var active = strategies.Values.Where(s => s.BustedAtRound == null).ToList();
            var eligible = warmupSpins > 0
                ? active.Where(s => s.Bets >= Math.Max(1, warmupSpins / 2)).ToList()
                : (active.Count > 0 ? active : strategies.Values.ToList());

            if (rankingMode == "estavel")
                eligible = eligible.Where(s => GetHitRate(s) >= MinStableHitRate).ToList();

            List<StrategyState> pool;
            if (requireProfit)
            {
                var profitable = eligible.Where(s => s.Balance > InitialBankroll).ToList();
                if (profitable.Count == 0)
                {
                    return new StrategyRecommendation(
                        string.Empty,
                        $"Sem líder no lucro ({sessionSpins}g)",
                        "Nenhuma estratégia elegível está positiva — aguarde",
                        Array.Empty<string>(),
                        false);
                }
                pool = profitable;
            }
            else
            {
                if (eligible.Count == 0 && rankingMode == "estavel")
                {
                    return new StrategyRecommendation(
                        string.Empty,
                        $"Sem líder estável ({sessionSpins}g)",
                        "Nenhuma estratégia atingiu ≥30% de acerto ainda",
                        Array.Empty<string>(),
                        false);
                }
                pool = eligible.Count > 0 ? eligible : (active.Count > 0 ? active : strategies.Values.ToList());
            }

            StrategyState chosen;
            if (!string.IsNullOrWhiteSpace(stickyLeaderKey))
            {
                var sticky = pool.FirstOrDefault(s => string.Equals(s.Key, stickyLeaderKey, StringComparison.OrdinalIgnoreCase));
                chosen = sticky ?? pool.OrderByDescending(s => GetRankingKey(s, rankingMode)).First();
            }
            else
            {
                chosen = pool.OrderByDescending(s => GetRankingKey(s, rankingMode)).First();
            }

            var bestTargets = GetTableTargets(chosen.Key, prediction);
            return new StrategyRecommendation(
                chosen.Key,
                chosen.ShortName,
                DescribeTargets(chosen.Key, prediction),
                bestTargets,
                bestTargets.Count > 0);
        }
    }

    public sealed class RoulettePaperSimulator
    {
        private readonly Dictionary<string, StrategyState> _strategies = new();
        private int _paroliStep;
        private int _dalembertStake = 1000;

        public int SessionSpins { get; private set; }
        public IReadOnlyDictionary<string, StrategyState> Strategies => _strategies;

        public RoulettePaperSimulator()
        {
            Reset();
        }

        public static readonly IReadOnlyList<(string Key, string Label)> StrategyCatalog = new (string Key, string Label)[]
        {
            ("duzias2", "2 Duzias (2k -> +1k)"),
            ("james_bond", "James Bond 25n (20k -> +8k/+10k/+16k)"),
            ("cor_col_cruz", "Preto + 3a Col 26n (3k -> +0/+1k/+4k)"),
            ("rand12", "12 Aleatorios 35:1 (12k -> +24k)"),
            ("hot12", "12 Mais Quentes 35:1 (12k -> +24k)"),
            ("cold12", "12 Mais Atrasados 35:1 (12k -> +24k)"),
            ("arco", "12 Arco 11-14 35:1 (12k -> +24k)"),
            ("vizinhos9", "Vizinhos Dinamicos 9n (9k -> +27k)"),
            ("vizinhos11", "Vizinhos Dinamicos 11n (11k -> +25k)"),
            ("paroli", "Paroli Cor (1k->2k->4k)"),
            ("dalembert", "D'Alembert Cor (1k +/-500)"),
            ("reversao4", "Gatilho Reversao pos-4 iguais (2k)"),
            ("duzia_fria20", "Duzia Fria Janela 20 (1k -> +2k)"),
            ("cor", "Cor Empirica (1k -> 1:1)"),
            ("cor_rand", "Cor Aleatoria (1k -> 1:1)"),
            ("paridade", "Paridade (1k -> 1:1)"),
            ("grandeza", "Baixo/Alto (1k -> 1:1)"),
            ("coluna", "Coluna (1k -> +2k)"),
            ("numeros3", "3 Numeros Quentes (3k -> +33k)")
        };

        public void Reset()
        {
            _strategies.Clear();
            foreach (var (key, label) in StrategyCatalog)
                _strategies[key] = new StrategyState { Key = key, Label = label };

            _paroliStep = 0;
            _dalembertStake = 1000;
            SessionSpins = 0;
        }

        public Dictionary<string, StrategyState> Snapshot() =>
            _strategies.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Clone());

        public void Settle(RouletteSpinRow row, RoulettePrediction palpite)
        {
            SessionSpins++;
            int num = row.Number;

            bool Apply(string key, bool hit, int delta, int stake)
            {
                var st = _strategies[key];
                if (st.BustedAtRound != null) return false;
                if (st.Balance < stake)
                {
                    st.BustedAtRound = row.Round;
                    st.LastHit = false;
                    st.LastDelta = 0;
                    return false;
                }

                st.Balance += delta;
                if (st.Balance > st.Peak) st.Peak = st.Balance;
                int dd = st.Peak - st.Balance;
                if (dd > st.MaxDrawdown) st.MaxDrawdown = dd;
                st.Bets++;
                st.Volume += stake;
                if (hit) st.Hits++;
                st.LastHit = hit;
                st.LastDelta = delta;
                return true;
            }

            bool duz2Hit = palpite.Dozens.Contains(row.Dozen);
            Apply("duzias2", duz2Hit, duz2Hit ? 1000 : -2000, 2000);

            int jbDelta;
            bool jbHit;
            if (num >= 19) { jbDelta = 8000; jbHit = true; }
            else if (num is >= 13 and <= 18) { jbDelta = 10000; jbHit = true; }
            else if (num == 0) { jbDelta = 16000; jbHit = true; }
            else { jbDelta = -20000; jbHit = false; }
            Apply("james_bond", jbHit, jbDelta, 20000);

            int ccDelta = (row.Color == "Preto" ? 2000 : -2000) + (row.Column == "3a" ? 2000 : -1000);
            Apply("cor_col_cruz", ccDelta > 0, ccDelta, 3000);

            Apply("rand12", palpite.Rand12.Contains(num), palpite.Rand12.Contains(num) ? 24000 : -12000, 12000);
            Apply("hot12", palpite.Hot12.Contains(num), palpite.Hot12.Contains(num) ? 24000 : -12000, 12000);
            Apply("cold12", palpite.Cold12.Contains(num), palpite.Cold12.Contains(num) ? 24000 : -12000, 12000);
            Apply("arco", RouletteCore.Arc1114.Contains(num), RouletteCore.Arc1114.Contains(num) ? 24000 : -12000, 12000);
            Apply("vizinhos9", palpite.Neighbors9.Contains(num), palpite.Neighbors9.Contains(num) ? 27000 : -9000, 9000);
            Apply("vizinhos11", palpite.Neighbors11.Contains(num), palpite.Neighbors11.Contains(num) ? 25000 : -11000, 11000);

            bool corHit = row.Color == palpite.Color;
            int paroliStake = 1000 * (1 << _paroliStep);
            if (Apply("paroli", corHit, corHit ? paroliStake : -paroliStake, paroliStake))
                _paroliStep = corHit ? (_paroliStep + 1) % 3 : 0;

            int daStake = _dalembertStake;
            if (Apply("dalembert", corHit, corHit ? daStake : -daStake, daStake))
                _dalembertStake = corHit ? Math.Max(1000, daStake - 500) : Math.Min(5000, daStake + 500);

            if (!string.IsNullOrEmpty(palpite.ReversalColor))
            {
                bool revHit = row.Color == palpite.ReversalColor;
                Apply("reversao4", revHit, revHit ? 2000 : -2000, 2000);
            }

            Apply("duzia_fria20", row.Dozen == palpite.ColdDozen20, row.Dozen == palpite.ColdDozen20 ? 2000 : -1000, 1000);
            Apply("cor", corHit, corHit ? 1000 : -1000, 1000);
            Apply("cor_rand", row.Color == palpite.RandomColor, row.Color == palpite.RandomColor ? 1000 : -1000, 1000);
            Apply("paridade", row.Parity == palpite.Parity, row.Parity == palpite.Parity ? 1000 : -1000, 1000);
            Apply("grandeza", row.Size == palpite.Size, row.Size == palpite.Size ? 1000 : -1000, 1000);
            Apply("coluna", row.Column == palpite.Column, row.Column == palpite.Column ? 2000 : -1000, 1000);
            Apply("numeros3", palpite.Numbers3.Contains(num), palpite.Numbers3.Contains(num) ? 33000 : -3000, 3000);
        }

        public static List<RouletteSpinRow> LoadCsvHistory(string csvPath)
        {
            var rows = new List<RouletteSpinRow>();
            if (!File.Exists(csvPath))
                return rows;

            try
            {
                foreach (string line in File.ReadLines(csvPath).Skip(1))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = line.Split(';');
                    if (parts.Length < 4) continue;
                    if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int round)) continue;
                    if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) || num is < 0 or > 36) continue;
                    DateTime ts = DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
                        ? parsed
                        : DateTime.Now;
                    double conf = parts.Length > 4 && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 1.0;
                    string sessionId = parts.Length > 5 ? parts[5].Trim() : string.Empty;
                    int? interval = parts.Length > 6 && int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv) ? iv : null;
                    rows.Add(RouletteCore.CreateRow(round, ts, num, conf, sessionId, interval));
                }
            }
            catch
            {
            }

            return rows;
        }

        public static void AppendCsvRow(string csvPath, RouletteSpinRow row)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
                bool writeHeader = !File.Exists(csvPath);
                using var sw = new StreamWriter(csvPath, append: true);
                if (writeHeader)
                    sw.WriteLine("rodada;timestamp;numero;cor;confianca;sessao;intervalo_s");

                string iv = row.IntervalSeconds.HasValue ? row.IntervalSeconds.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                sw.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{row.Round};{row.Timestamp:yyyy-MM-dd HH:mm:ss};{row.Number};{row.Color};{row.Confidence:F3};{row.SessionId};{iv}"));
            }
            catch
            {
            }
        }
    }
}
