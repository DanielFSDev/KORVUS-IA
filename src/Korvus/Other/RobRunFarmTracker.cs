using Newtonsoft.Json;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Korvus.Other
{
    public enum RobRunInteractionCategory
    {
        Loot,
        Safe,
        Cargo,
        Storage,
        Vehicle,
        Casino,
        Other
    }

    public sealed record RobRunInteractionEvent(
        DateTime Timestamp,
        string RawTarget,
        string FriendlyName,
        RobRunInteractionCategory Category,
        string RoomId)
    {
        public bool IsFarmLoot =>
            Category is RobRunInteractionCategory.Loot
                or RobRunInteractionCategory.Safe
                or RobRunInteractionCategory.Cargo;

        public string CategoryLabel => Category switch
        {
            RobRunInteractionCategory.Loot => "Saque",
            RobRunInteractionCategory.Safe => "Cofre",
            RobRunInteractionCategory.Cargo => "Carga",
            RobRunInteractionCategory.Storage => "Base",
            RobRunInteractionCategory.Vehicle => "Veículo",
            RobRunInteractionCategory.Casino => "Cassino",
            _ => "Outro"
        };
    }

    public sealed record RobRunFarmTimer(
        string Id,
        string Name,
        DateTime StartedAt,
        DateTime EndsAt,
        bool Notified)
    {
        public TimeSpan GetRemaining(DateTime now)
        {
            TimeSpan rem = EndsAt - now;
            return rem < TimeSpan.Zero ? TimeSpan.Zero : rem;
        }

        public bool IsFinished(DateTime now) => now >= EndsAt;

        public double GetProgress(DateTime now)
        {
            double total = (EndsAt - StartedAt).TotalSeconds;
            if (total <= 0) return 1.0;
            double elapsed = (now - StartedAt).TotalSeconds;
            return Math.Clamp(elapsed / total, 0.0, 1.0);
        }
    }

    public sealed record RobRunTargetCount(
        string RawTarget,
        string FriendlyName,
        RobRunInteractionCategory Category,
        int Count);

    public sealed record RobRunProfitEntry(
        string Id,
        DateTime Timestamp,
        long Amount,
        string Note,
        string RoomId);

    public sealed record RobRunProfitStore(
        DateTime SessionStartedAt,
        List<RobRunProfitEntry> Entries);

    public sealed record RobRunFarmSnapshot(
        int CurrentRoomLoots,
        int TotalLoots,
        int TotalSafes,
        int TotalCargos,
        int TotalStorageUses,
        int TotalVehicleUses,
        int TotalInteractions,
        double LootsPerHour,
        DateTime? LastLootAt,
        string LastTargetRaw,
        IReadOnlyList<RobRunTargetCount> TopTargets,
        IReadOnlyList<RobRunInteractionEvent> RecentEvents,
        IReadOnlyList<RobRunFarmTimer> ActiveTimers,
        IReadOnlyList<RobRunFarmTimer> NewlyCompletedTimers,
        DateTime SessionStartedAt = default,
        long SessionProfit = 0,
        long TodayProfit = 0,
        double ProfitPerHour = 0.0,
        int SessionProfitCount = 0)
    {
        public int TotalFarmActions => TotalLoots + TotalSafes + TotalCargos;

        public TimeSpan GetSessionElapsed(DateTime now)
        {
            if (SessionStartedAt == default) return TimeSpan.Zero;
            TimeSpan span = now - SessionStartedAt;
            return span < TimeSpan.Zero ? TimeSpan.Zero : span;
        }

        public RobRunFarmTimer? NextUrgentTimer(DateTime now)
        {
            if (ActiveTimers.Count == 0)
                return null;

            return ActiveTimers
                .OrderBy(t => t.EndsAt)
                .FirstOrDefault();
        }
    }

    internal sealed class RobRunFarmTracker
    {
        private const int MaxRecentEvents = 60;

        private static readonly Regex TimestampRegex = new(
            @"^\[(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})(?:\.\d+)?\]",
            RegexOptions.Compiled);

        private static readonly Regex UseTargetRegex = new(
            @"^\[Info\]\s+Use target:\s*(?<target>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex AuthorizeRegex = new(
            @"PeerAuthorize started id=battle destination=(?<dest>[0-9a-fA-F]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex JoinRoomRegex = new(
            @"\[EOS\]\s+(?<room>battle-[0-9a-fA-F]+)\s+-\s+Successfully joined room\.",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private const double MaxProfitAmount = 1_000_000_000_000.0;

        private static readonly Regex PlainNumberRegex = new(@"^[0-9]+$", RegexOptions.Compiled);
        private static readonly Regex DecimalNumberRegex = new(@"^[0-9]*[.,][0-9]+$", RegexOptions.Compiled);

        // Grupos de três dígitos com o mesmo separador e, opcionalmente, centavos com o outro separador.
        private static readonly Regex GroupedNumberRegex = new(
            @"^(?<int>[0-9]{1,3}(?<sep>[.,])[0-9]{3}(?:\k<sep>[0-9]{3})*)(?:(?!\k<sep>)[.,](?<cents>[0-9]{1,2}))?$",
            RegexOptions.Compiled);

        private readonly object _sync = new();
        private readonly string? _customLogFilePath;
        private readonly string? _customTimersFilePath;
        private readonly string? _customProfitFilePath;
        private readonly Func<DateTime> _clock;
        private readonly List<RobRunFarmTimer> _timers = new();
        private readonly List<RobRunProfitEntry> _profitEntries = new();

        private bool _timersLoaded;
        private bool _timersDirty;
        private bool _profitLoaded;
        private bool _profitDirty;
        private DateTime _sessionStartedAt;
        private long _lastFileLength = -1;
        private DateTime _lastWriteUtc = DateTime.MinValue;
        private DateTime _resetCutoff = DateTime.MinValue;
        private readonly IncrementalLogReader _logReader = new();
        private readonly List<RobRunInteractionEvent> _completeEvents = new();
        private IReadOnlyList<RobRunInteractionEvent> _parsedEvents = Array.Empty<RobRunInteractionEvent>();
        private DateTime _logTime;
        private string _logRoomId = "";
        private string _lastCurrentRoomId = "";

        public RobRunFarmTracker()
            : this(null, null, null, () => DateTime.Now)
        {
        }

        internal RobRunFarmTracker(string? logFilePath, string? timersFilePath, Func<DateTime>? clock = null)
            : this(logFilePath, timersFilePath, null, clock)
        {
        }

        internal RobRunFarmTracker(string? logFilePath, string? timersFilePath, string? profitFilePath, Func<DateTime>? clock = null)
        {
            _customLogFilePath = logFilePath;
            _customTimersFilePath = timersFilePath;
            _customProfitFilePath = profitFilePath;
            _clock = clock ?? (() => DateTime.Now);
        }

        public static string TimersFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "robrun_timers.json");

        public static string ProfitFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "robrun_profit.json");

        private string EffectiveLogFilePath => _customLogFilePath ?? RobRunSessionMonitor.LogFilePath;
        private string EffectiveTimersFilePath => _customTimersFilePath ?? TimersFilePath;
        private string EffectiveProfitFilePath => _customProfitFilePath ?? ProfitFilePath;

        public static bool TryParseProfitAmount(string? raw, out long amount)
        {
            amount = 0;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string cleaned = raw.Trim()
                .Replace("R$", "", StringComparison.OrdinalIgnoreCase)
                .Replace("$", "", StringComparison.Ordinal)
                .Replace("\u00A0", "", StringComparison.Ordinal)
                .Replace(" ", "", StringComparison.Ordinal);

            bool hasSuffix = false;
            double multiplier = 1.0;
            if (cleaned.EndsWith("k", StringComparison.OrdinalIgnoreCase))
            {
                multiplier = 1_000.0;
                cleaned = cleaned[..^1];
                hasSuffix = true;
            }
            else if (cleaned.EndsWith("m", StringComparison.OrdinalIgnoreCase))
            {
                multiplier = 1_000_000.0;
                cleaned = cleaned[..^1];
                hasSuffix = true;
            }

            if (!TryNormalizeSeparators(cleaned, hasSuffix, out string normalized) ||
                !double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double val) ||
                val <= 0 ||
                val * multiplier > MaxProfitAmount)
            {
                return false;
            }

            amount = (long)Math.Round(val * multiplier);
            return amount > 0;
        }

        /// <summary>
        /// Aceita ponto ou vírgula como separador. "1.500" e "1,500" são milhares; "1.500,50" e "1,500.50" têm centavos.
        /// Com sufixo (k/m), um único separador é decimal: "1.250m" = 1,25 milhão.
        /// </summary>
        private static bool TryNormalizeSeparators(string text, bool hasSuffix, out string normalized)
        {
            normalized = text;
            if (PlainNumberRegex.IsMatch(text))
                return true;

            var grouped = GroupedNumberRegex.Match(text);
            if (grouped.Success)
            {
                bool singleSeparator = text.Count(c => c is '.' or ',') == 1;
                if (!(hasSuffix && singleSeparator))
                {
                    string cents = grouped.Groups["cents"].Value;
                    normalized = Regex.Replace(grouped.Groups["int"].Value, "[.,]", "") + (cents.Length > 0 ? "." + cents : "");
                    return true;
                }
            }

            if (!DecimalNumberRegex.IsMatch(text))
                return false;

            normalized = text.Replace(',', '.');
            return true;
        }

        public static string FormatMoney(double amount)
        {
            double abs = Math.Abs(amount);
            string sign = amount < 0 ? "-" : "";
            if (abs >= 1_000_000.0)
                return string.Create(CultureInfo.InvariantCulture, $"{sign}${abs / 1_000_000.0:F2}M");
            if (abs >= 1_000.0)
                return string.Create(CultureInfo.InvariantCulture, $"{sign}${abs / 1_000.0:F0}k");
            return string.Create(CultureInfo.InvariantCulture, $"{sign}${abs:F0}");
        }

        public RobRunProfitEntry AddProfit(long amount, string note = "", string roomId = "")
        {
            lock (_sync)
            {
                EnsureProfitLoaded();
                DateTime now = _clock();
                if (_sessionStartedAt == default)
                    _sessionStartedAt = now;

                var entry = new RobRunProfitEntry(
                    Id: Guid.NewGuid().ToString("N")[..8],
                    Timestamp: now,
                    Amount: Math.Max(0, amount),
                    Note: string.IsNullOrWhiteSpace(note) ? "Extração" : note.Trim(),
                    RoomId: roomId ?? "");

                _profitEntries.Add(entry);
                SaveProfitSafe();
                return entry;
            }
        }

        /// <summary>Remove o último lucro da sessão atual. Nunca mexe em registros de sessões anteriores.</summary>
        public bool UndoLastProfit()
        {
            lock (_sync)
            {
                EnsureProfitLoaded();
                int last = _profitEntries.FindLastIndex(e => e.Timestamp >= _sessionStartedAt);
                if (last < 0)
                    return false;

                _profitEntries.RemoveAt(last);
                SaveProfitSafe();
                return true;
            }
        }

        public void ResetProfitSession()
        {
            lock (_sync)
            {
                EnsureProfitLoaded();
                _sessionStartedAt = _clock();
                SaveProfitSafe();
            }
        }

        public RobRunFarmTimer AddTimer(string name, TimeSpan duration)
        {
            lock (_sync)
            {
                EnsureTimersLoaded();
                DateTime now = _clock();
                if (duration < TimeSpan.FromSeconds(5))
                    duration = TimeSpan.FromSeconds(5);

                var timer = new RobRunFarmTimer(
                    Id: Guid.NewGuid().ToString("N")[..8],
                    Name: string.IsNullOrWhiteSpace(name) ? "Timer" : name.Trim(),
                    StartedAt: now,
                    EndsAt: now.Add(duration),
                    Notified: false);

                _timers.Add(timer);
                SaveTimersSafe();
                return timer;
            }
        }

        public void RemoveTimer(string id)
        {
            lock (_sync)
            {
                EnsureTimersLoaded();
                if (_timers.RemoveAll(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) > 0)
                    SaveTimersSafe();
            }
        }

        public void ClearFinishedTimers()
        {
            lock (_sync)
            {
                EnsureTimersLoaded();
                DateTime now = _clock();
                if (_timers.RemoveAll(t => t.IsFinished(now)) > 0)
                    SaveTimersSafe();
            }
        }

        public void ResetCounters()
        {
            lock (_sync)
            {
                _resetCutoff = _clock();
                _completeEvents.RemoveAll(e => e.Timestamp < _resetCutoff);
                _parsedEvents = _completeEvents;
                _lastFileLength = -1;
                _lastWriteUtc = DateTime.MinValue;
            }
        }

        public RobRunFarmSnapshot Poll(string? activeRoomId = null)
        {
            lock (_sync)
            {
                return PollLocked(activeRoomId);
            }
        }

        private RobRunFarmSnapshot PollLocked(string? activeRoomId)
        {
            EnsureTimersLoaded();
            EnsureProfitLoaded();
            if (_timersDirty) SaveTimersSafe();
            if (_profitDirty) SaveProfitSafe();
            DateTime now = _clock();

            string logPath = EffectiveLogFilePath;
            if (File.Exists(logPath))
            {
                try
                {
                    var fi = new FileInfo(logPath);
                    if (fi.Length != _lastFileLength || fi.LastWriteTimeUtc != _lastWriteUtc)
                    {
                        ReadNewInteractions(logPath);
                        _lastFileLength = fi.Length;
                        _lastWriteUtc = fi.LastWriteTimeUtc;
                    }
                }
                catch
                {
                }
            }
            else
            {
                _logReader.Reset();
                ClearParsedLog();
                _lastFileLength = -1;
            }

            string effectiveRoom = !string.IsNullOrEmpty(activeRoomId) ? activeRoomId : _lastCurrentRoomId;

            int currentRoomLoots = 0;
            int totalLoots = 0;
            int totalSafes = 0;
            int totalCargos = 0;
            int totalStorage = 0;
            int totalVehicles = 0;
            DateTime? firstFarmAt = null;
            DateTime? lastLootAt = null;
            var countsByTarget = new Dictionary<string, (string Friendly, RobRunInteractionCategory Cat, int Count)>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < _parsedEvents.Count; i++)
            {
                var ev = _parsedEvents[i];

                switch (ev.Category)
                {
                    case RobRunInteractionCategory.Loot:
                        totalLoots++;
                        break;
                    case RobRunInteractionCategory.Safe:
                        totalSafes++;
                        break;
                    case RobRunInteractionCategory.Cargo:
                        totalCargos++;
                        break;
                    case RobRunInteractionCategory.Storage:
                        totalStorage++;
                        break;
                    case RobRunInteractionCategory.Vehicle:
                        totalVehicles++;
                        break;
                }

                if (ev.IsFarmLoot)
                {
                    if (!firstFarmAt.HasValue || ev.Timestamp < firstFarmAt.Value)
                        firstFarmAt = ev.Timestamp;
                    if (!lastLootAt.HasValue || ev.Timestamp > lastLootAt.Value)
                        lastLootAt = ev.Timestamp;

                    if (!string.IsNullOrEmpty(effectiveRoom) &&
                        string.Equals(ev.RoomId, effectiveRoom, StringComparison.OrdinalIgnoreCase))
                    {
                        currentRoomLoots++;
                    }
                }

                if (countsByTarget.TryGetValue(ev.RawTarget, out var prev))
                    countsByTarget[ev.RawTarget] = (prev.Friendly, prev.Cat, prev.Count + 1);
                else
                    countsByTarget[ev.RawTarget] = (ev.FriendlyName, ev.Category, 1);
            }

            int totalFarm = totalLoots + totalSafes + totalCargos;
            double lootsPerHour = 0.0;
            if (totalFarm > 0 && firstFarmAt.HasValue)
            {
                DateTime refEnd = lastLootAt.HasValue && lastLootAt.Value > now ? lastLootAt.Value : now;
                double elapsedHours = Math.Max(5.0 / 60.0, (refEnd - firstFarmAt.Value).TotalHours);
                lootsPerHour = totalFarm / elapsedHours;
            }

            var topTargets = countsByTarget
                .Select(kvp => new RobRunTargetCount(kvp.Key, kvp.Value.Friendly, kvp.Value.Cat, kvp.Value.Count))
                .OrderByDescending(x => x.Count)
                .Take(12)
                .ToList();

            var recent = _parsedEvents.Count > MaxRecentEvents
                ? _parsedEvents.Skip(_parsedEvents.Count - MaxRecentEvents).Reverse().ToList()
                : _parsedEvents.AsEnumerable().Reverse().ToList();

            string lastTargetRaw = _parsedEvents.Count > 0 ? _parsedEvents[^1].RawTarget : string.Empty;

            var newlyCompleted = new List<RobRunFarmTimer>();
            bool timersChanged = false;
            for (int i = 0; i < _timers.Count; i++)
            {
                var t = _timers[i];
                if (t.IsFinished(now) && !t.Notified)
                {
                    var updated = t with { Notified = true };
                    _timers[i] = updated;
                    newlyCompleted.Add(updated);
                    timersChanged = true;
                }
            }
            if (timersChanged)
                SaveTimersSafe();

            var orderedTimers = _timers
                .OrderBy(t => t.EndsAt)
                .ToList();

            long sessionProfit = 0;
            long todayProfit = 0;
            int sessionProfitCount = 0;
            DateTime todayDate = now.Date;
            for (int i = 0; i < _profitEntries.Count; i++)
            {
                var pe = _profitEntries[i];
                if (pe.Timestamp >= _sessionStartedAt)
                {
                    sessionProfit += pe.Amount;
                    sessionProfitCount++;
                }
                if (pe.Timestamp.Date == todayDate)
                {
                    todayProfit += pe.Amount;
                }
            }

            double profitPerHour = 0.0;
            if (sessionProfit > 0)
            {
                double elapsedHours = Math.Max(5.0 / 60.0, (now - _sessionStartedAt).TotalHours);
                profitPerHour = sessionProfit / elapsedHours;
            }

            return new RobRunFarmSnapshot(
                CurrentRoomLoots: currentRoomLoots,
                TotalLoots: totalLoots,
                TotalSafes: totalSafes,
                TotalCargos: totalCargos,
                TotalStorageUses: totalStorage,
                TotalVehicleUses: totalVehicles,
                TotalInteractions: _parsedEvents.Count,
                LootsPerHour: lootsPerHour,
                LastLootAt: lastLootAt,
                LastTargetRaw: lastTargetRaw,
                TopTargets: topTargets,
                RecentEvents: recent,
                ActiveTimers: orderedTimers,
                NewlyCompletedTimers: newlyCompleted,
                SessionStartedAt: _sessionStartedAt,
                SessionProfit: sessionProfit,
                TodayProfit: todayProfit,
                ProfitPerHour: profitPerHour,
                SessionProfitCount: sessionProfitCount);
        }

        internal static (RobRunInteractionCategory Category, string FriendlyName) ClassifyTarget(string rawTarget)
        {
            string trimmed = (rawTarget ?? string.Empty).Trim();
            string lower = trimmed.ToLowerInvariant();

            if (lower.StartsWith("safe_close_panel", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Other, "Painel de Cofre");

            if (lower.Contains("safe_bank_deposit", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Safe, "Cofre de Banco");

            if (lower.Contains("safe", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Safe, "Cofre");

            if (lower.Contains("exchange_cargo", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Troca de Carga");

            if (lower.Contains("skill_cargo_open_workbench", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Bancada de Carga");

            if (lower.Contains("cargo_alcohol", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Carga de Álcool");

            if (lower.Contains("cargo_drugbag", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Carga de Drogas");

            if (lower.Contains("cargo_minimarket", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Carga Minimarket");

            if (lower.Contains("cargo", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Cargo, "Carga");

            if (lower.Contains("vehicle_loot", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Loot, "Loot de Veículo");

            if (lower.Contains("cash_loot", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Loot, "Dinheiro (Cash)");

            if (lower.Contains("loot", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Loot, "Loot / Saque");

            if (lower.Contains("plot_container_big", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Storage, "Baú Grande (Base)");

            if (lower.Contains("plot_container_small", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Storage, "Baú Pequeno (Base)");

            if (lower.Contains("storage_", StringComparison.Ordinal) || lower.Contains("shelving_", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Storage, "Armário / Estante");

            if (lower.Contains("laptop", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Storage, "Laptop da Base");

            if (lower.Contains("builder_", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Storage, "Construção da Base");

            if (lower.Contains("trunk", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Vehicle, "Porta-Malas");

            if (lower.Contains("hood", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Vehicle, "Capô do Carro");

            if (lower.Contains("parking", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Vehicle, "Estacionamento");

            if (lower.StartsWith("car_", StringComparison.Ordinal))
            {
                string model = trimmed[4..].Replace('_', ' ');
                return (RobRunInteractionCategory.Vehicle, $"Carro ({model})");
            }

            if (lower.Contains("roulette", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Casino, "Roleta do Cassino");

            if (lower.StartsWith("character ", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Other, "NPC / Personagem");

            if (lower.Contains("building_gate", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Other, "Portão");

            if (lower.Contains("door", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Other, "Porta");

            if (lower.Contains("cupboard_hide", StringComparison.Ordinal))
                return (RobRunInteractionCategory.Other, "Esconderijo");

            return (RobRunInteractionCategory.Other, trimmed);
        }

        private void ClearParsedLog()
        {
            _completeEvents.Clear();
            _parsedEvents = _completeEvents;
            _logTime = _clock();
            _logRoomId = "";
            _lastCurrentRoomId = "";
        }

        /// <summary>
        /// Acumula as interações do log inteiro, lendo só o que foi escrito desde a última vez.
        /// </summary>
        private void ReadNewInteractions(string logPath)
        {
            if (_logTime == default)
                _logTime = _clock();

            string unfinishedLine = _logReader.Read(
                logPath,
                onRestart: ClearParsedLog,
                onLine: line => ParseLine(line, _resetCutoff, _completeEvents, ref _logTime, ref _logRoomId));

            _parsedEvents = _completeEvents;
            _lastCurrentRoomId = _logRoomId;

            if (unfinishedLine.Length > 0)
            {
                // Mostra a última linha mesmo sem quebra, mas só a contabiliza de vez quando ela terminar.
                var preview = new List<RobRunInteractionEvent>();
                DateTime previewTime = _logTime;
                ParseLine(unfinishedLine, _resetCutoff, preview, ref previewTime, ref _lastCurrentRoomId);
                if (preview.Count > 0)
                    _parsedEvents = _completeEvents.Concat(preview).ToList();
            }
        }

        private static void ParseLine(
            string line,
            DateTime cutoff,
            List<RobRunInteractionEvent> events,
            ref DateTime currentDt,
            ref string currentRoomId)
        {
            if (line.Length == 0 || line[0] != '[')
                return;

            var tsMatch = TimestampRegex.Match(line);
            if (tsMatch.Success)
            {
                if (DateTime.TryParseExact(
                    tsMatch.Groups["ts"].Value,
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out DateTime parsedDt))
                {
                    currentDt = parsedDt;
                }
                return;
            }

            if (line.StartsWith("[Info] Use target:", StringComparison.OrdinalIgnoreCase))
            {
                if (currentDt < cutoff)
                    return;

                var m = UseTargetRegex.Match(line);
                string raw = m.Success ? m.Groups["target"].Value.Trim() : "";
                if (raw.Length > 0)
                {
                    var (cat, friendly) = ClassifyTarget(raw);
                    events.Add(new RobRunInteractionEvent(currentDt, raw, friendly, cat, currentRoomId));
                }
                return;
            }

            if (line.Contains("PeerAuthorize started id=battle", StringComparison.Ordinal))
            {
                var m = AuthorizeRegex.Match(line);
                if (m.Success)
                    currentRoomId = "battle-" + m.Groups["dest"].Value.ToLowerInvariant();
                return;
            }

            if (line.Contains("Successfully joined room.", StringComparison.Ordinal))
            {
                var m = JoinRoomRegex.Match(line);
                if (m.Success)
                    currentRoomId = m.Groups["room"].Value.ToLowerInvariant();
                return;
            }

            if (line.Contains("DisconnectedNetworkPeerPacket battle", StringComparison.Ordinal) ||
                line.Contains("Successfully left room.", StringComparison.Ordinal))
            {
                currentRoomId = "";
            }
        }

        private void EnsureTimersLoaded()
        {
            if (_timersLoaded) return;

            JsonReadStatus status = SafeJsonFile.TryRead(EffectiveTimersFilePath, out List<RobRunFarmTimer>? loaded);
            if (status == JsonReadStatus.Unavailable)
                return; // tenta de novo na próxima chamada; até lá, nada é gravado por cima

            _timersLoaded = true;
            bool hasUnsaved = _timers.Count > 0;
            if (loaded != null)
                _timers.InsertRange(0, loaded.Where(t => t != null && !string.IsNullOrWhiteSpace(t.Id)));
            if (hasUnsaved)
                SaveTimersSafe();
        }

        private void SaveTimersSafe()
        {
            _timersDirty = true;
            if (!_timersLoaded) return;
            if (SaveSafe(EffectiveTimersFilePath, _timers))
                _timersDirty = false;
        }

        private void EnsureProfitLoaded()
        {
            if (_profitLoaded) return;
            if (_sessionStartedAt == default)
                _sessionStartedAt = _clock();

            JsonReadStatus status = SafeJsonFile.TryRead(EffectiveProfitFilePath, out RobRunProfitStore? store);
            if (status == JsonReadStatus.Unavailable)
                return; // tenta de novo na próxima chamada; até lá, nada é gravado por cima

            _profitLoaded = true;
            bool hasUnsaved = _profitEntries.Count > 0;
            if (store != null)
            {
                if (store.SessionStartedAt != default && store.SessionStartedAt.Date == _clock().Date)
                    _sessionStartedAt = store.SessionStartedAt;
                if (store.Entries != null)
                    _profitEntries.InsertRange(0, store.Entries.Where(e => e != null).TakeLast(200));
            }
            if (hasUnsaved)
                SaveProfitSafe();
        }

        private void SaveProfitSafe()
        {
            _profitDirty = true;
            if (!_profitLoaded) return;
            if (SaveSafe(EffectiveProfitFilePath, new RobRunProfitStore(_sessionStartedAt, _profitEntries.TakeLast(200).ToList())))
                _profitDirty = false;
        }

        private static bool SaveSafe(string path, object content)
        {
            try
            {
                SafeJsonFile.WriteAtomic(path, JsonConvert.SerializeObject(content, Formatting.Indented), flushToDisk: true);
                return true;
            }
            catch (Exception ex)
            {
                global::Other.LogManager.Log(
                    global::Other.LogManager.LogLevel.Warning,
                    $"Error writing {Path.GetFileName(path)}: {ex.Message}");
                return false;
            }
        }    }
}
