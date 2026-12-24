using Newtonsoft.Json;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Korvus.Other
{
    public enum RobRunGameState
    {
        Closed = 0,
        Unknown = 1,
        InMenu = 2,
        Loading = 3,
        InMap = 4
    }

    public enum RobRunHeldItemKind
    {
        None = 0,
        AutomaticWeapon = 1,
        SemiAutoWeapon = 2,
        Consumable = 3,
        Utility = 4
    }

    public enum RobRunCharacterState
    {
        Unknown = -1,
        OnFoot = 0,
        Dead = 1,
        InVehicle = 2,
        Hidden = 3,
        Arrested = 4,
        KnockedOut = 5,
        Swimming = 6
    }

    public sealed record RobRunSessionHistoryEntry(
        string RoomId,
        string Region,
        string NodeName,
        string Host,
        string Endpoint,
        int? PingMs,
        DateTime EnteredAt,
        DateTime? LeftAt,
        bool EndedByDisconnect,
        string DisconnectReason,
        bool PoliceSlotsFull = false,
        DateTime? PoliceLimitAt = null,
        int PoliceLimitHits = 0,
        DateTime? LastSeenAt = null)
    {
        public TimeSpan GetDuration(DateTime now)
        {
            DateTime end = LeftAt ?? now;
            TimeSpan span = end - EnteredAt;
            return span < TimeSpan.Zero ? TimeSpan.Zero : span;
        }

        public string FormatSummary(DateTime now)
        {
            string time = EnteredAt.ToString("HH:mm", CultureInfo.InvariantCulture);
            string dur = RobRunSessionFormat.FormatDuration(GetDuration(now));
            var parts = new List<string> { RoomId };
            if (!string.IsNullOrEmpty(Region)) parts.Add(Region);
            if (PingMs.HasValue) parts.Add($"{PingMs.Value}ms");
            parts.Add(time);
            parts.Add(dur);
            if (PoliceSlotsFull) parts.Add("polícia lotada");
            if (LeftAt == null)
                parts.Add("atual");
            else if (EndedByDisconnect)
                parts.Add(string.IsNullOrEmpty(DisconnectReason) ? "queda" : $"queda ({DisconnectReason})");
            return string.Join(" • ", parts);
        }

        public string CopyText
        {
            get
            {
                var parts = new List<string> { $"Sala: {RoomId}" };
                if (!string.IsNullOrEmpty(Region)) parts.Add($"Região: {Region}");
                if (!string.IsNullOrEmpty(NodeName)) parts.Add($"Nó: {NodeName}");
                if (!string.IsNullOrEmpty(Endpoint)) parts.Add($"IP: {Endpoint}");
                if (PingMs.HasValue) parts.Add($"Ping: {PingMs.Value}ms");
                if (PoliceSlotsFull) parts.Add("Polícia: lotada");
                parts.Add($"Entrada: {EnteredAt:HH:mm:ss}");
                if (LeftAt.HasValue)
                    parts.Add($"Duração: {RobRunSessionFormat.FormatDuration(GetDuration(LeftAt.Value))}");
                return string.Join(" | ", parts);
            }
        }
    }

    public sealed record RobRunSessionInfo(
        bool GameRunning,
        bool InRoom,
        string RoomId,
        string Region,
        string NodeName,
        string Host,
        string Endpoint,
        int? PingMs,
        string LastUpdatedTime,
        DateTime? EnteredAt,
        bool IsRepeatedRoom,
        int PreviousVisitCount,
        DateTime? PreviousVisitAt,
        bool HasDisconnectAlert,
        DateTime? DisconnectedAt,
        string DisconnectReason,
        IReadOnlyList<RobRunSessionHistoryEntry> History,
        RobRunGameState GameState = RobRunGameState.Unknown,
        double? LastMapLoadSeconds = null,
        double? AverageMapLoadSeconds = null,
        int MapLoadCount = 0,
        DateTime? CurrentLoadStartedAt = null,
        string CurrentRole = "",
        bool PoliceSlotsFull = false,
        DateTime? PoliceLimitAt = null,
        int PoliceLimitHits = 0,
        string CurrentItemInHands = "",
        RobRunHeldItemKind CurrentItemKind = RobRunHeldItemKind.None,
        RobRunCharacterState CharacterState = RobRunCharacterState.Unknown,
        DateTime? LastNonCombatInteractionAt = null)
    {
        public const int HighPingThresholdMs = 150;

        public bool IsHighPing => InRoom && PingMs.HasValue && PingMs.Value >= HighPingThresholdMs;

        public bool IsInVehicle => InRoom && CharacterState == RobRunCharacterState.InVehicle;

        public bool IsNonCombatState =>
            InRoom && CharacterState is RobRunCharacterState.InVehicle
                or RobRunCharacterState.Dead
                or RobRunCharacterState.Hidden
                or RobRunCharacterState.Arrested
                or RobRunCharacterState.KnockedOut;

        public bool IsRecentBaseInteraction =>
            InRoom && LastNonCombatInteractionAt.HasValue &&
            (DateTime.Now - LastNonCombatInteractionAt.Value).TotalSeconds is >= 0 and <= 2.5;

        public string CharacterStateDisplay => CharacterState switch
        {
            RobRunCharacterState.InVehicle => "No carro",
            RobRunCharacterState.Dead => "Morto",
            RobRunCharacterState.Hidden => "Escondido",
            RobRunCharacterState.Arrested => "Preso",
            RobRunCharacterState.KnockedOut => "Derrubado",
            RobRunCharacterState.Swimming => "Nadando",
            RobRunCharacterState.OnFoot => "A pé",
            _ => ""
        };

        public string CurrentRoleDisplay => FormatRole(CurrentRole);

        public string CurrentItemDisplay => FormatHeldItemDisplay(CurrentItemInHands);

        public static (RobRunHeldItemKind Kind, string DisplayName) ClassifyHeldItem(string? rawItem)
        {
            if (string.IsNullOrWhiteSpace(rawItem))
                return (RobRunHeldItemKind.None, "");

            string clean = rawItem.Trim();
            string low = clean.ToLowerInvariant();

            if (low.StartsWith("armor_plate", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Consumable, FormatVariant("Placa Colete", clean, "armor_plate"));
            if (low.StartsWith("painkiller", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Consumable, FormatVariant("Analgésico", clean, "painkiller"));
            if (low.StartsWith("injector", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Consumable, FormatVariant("Injetor", clean, "injector"));
            if (low.StartsWith("afak", StringComparison.Ordinal) || low.StartsWith("ifak", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Consumable, FormatVariant("Kit Médico", clean, low.StartsWith("afak", StringComparison.Ordinal) ? "afak" : "ifak"));
            if (low.Contains("medkit", StringComparison.Ordinal) ||
                low.Contains("bandage", StringComparison.Ordinal) ||
                low.Contains("syringe", StringComparison.Ordinal) ||
                low.Contains("heal", StringComparison.Ordinal) ||
                low.Contains("food", StringComparison.Ordinal) ||
                low.Contains("drink", StringComparison.Ordinal) ||
                low.Contains("water", StringComparison.Ordinal) ||
                low.Contains("cola", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Consumable, BeautifyToken(clean));

            if (low.Contains("drill", StringComparison.Ordinal) ||
                low.Contains("cutter", StringComparison.Ordinal) ||
                low.Contains("tablet", StringComparison.Ordinal) ||
                low.Contains("usb", StringComparison.Ordinal) ||
                low.Contains("camera", StringComparison.Ordinal) ||
                low.Contains("key", StringComparison.Ordinal) ||
                low.Contains("decoder", StringComparison.Ordinal) ||
                low.Contains("lockpick", StringComparison.Ordinal) ||
                low.Contains("crowbar", StringComparison.Ordinal) ||
                low.Contains("flashlight", StringComparison.Ordinal) ||
                low.Contains("c4", StringComparison.Ordinal) ||
                low.Contains("phone", StringComparison.Ordinal) ||
                low.Contains("bag", StringComparison.Ordinal))
                return (RobRunHeldItemKind.Utility, BeautifyToken(clean));

            if (low.StartsWith("lbr44", StringComparison.Ordinal) ||
                low.StartsWith("vulture50", StringComparison.Ordinal) ||
                low.StartsWith("dp9", StringComparison.Ordinal) ||
                low.StartsWith("harris500", StringComparison.Ordinal) ||
                low.StartsWith("srreaper", StringComparison.Ordinal) ||
                low.Contains("pistol", StringComparison.Ordinal) ||
                low.Contains("revolver", StringComparison.Ordinal) ||
                low.Contains("deagle", StringComparison.Ordinal) ||
                low.Contains("glock", StringComparison.Ordinal) ||
                low.Contains("shotgun", StringComparison.Ordinal) ||
                low.Contains("sniper", StringComparison.Ordinal) ||
                low.Contains("taser", StringComparison.Ordinal) ||
                low.Contains("dmr", StringComparison.Ordinal) ||
                low.Contains("svd", StringComparison.Ordinal) ||
                low.Contains("awp", StringComparison.Ordinal))
                return (RobRunHeldItemKind.SemiAutoWeapon, BeautifyToken(clean));

            if (low.StartsWith("kl545", StringComparison.Ordinal) ||
                low.StartsWith("cb45", StringComparison.Ordinal) ||
                low.StartsWith("rc556", StringComparison.Ordinal) ||
                low.StartsWith("ak", StringComparison.Ordinal) ||
                low.StartsWith("m4", StringComparison.Ordinal) ||
                low.StartsWith("ar", StringComparison.Ordinal) ||
                low.StartsWith("mp5", StringComparison.Ordinal) ||
                low.StartsWith("mp7", StringComparison.Ordinal) ||
                low.StartsWith("ump", StringComparison.Ordinal) ||
                low.StartsWith("p90", StringComparison.Ordinal) ||
                low.StartsWith("uzi", StringComparison.Ordinal) ||
                low.StartsWith("mac", StringComparison.Ordinal) ||
                low.StartsWith("scar", StringComparison.Ordinal) ||
                low.StartsWith("hk", StringComparison.Ordinal) ||
                low.StartsWith("g36", StringComparison.Ordinal) ||
                low.StartsWith("famas", StringComparison.Ordinal) ||
                low.StartsWith("aug", StringComparison.Ordinal) ||
                low.StartsWith("vector", StringComparison.Ordinal) ||
                low.StartsWith("bizon", StringComparison.Ordinal) ||
                low.StartsWith("pp19", StringComparison.Ordinal) ||
                low.StartsWith("m249", StringComparison.Ordinal) ||
                low.Contains("smg", StringComparison.Ordinal) ||
                low.Contains("lmg", StringComparison.Ordinal) ||
                low.Contains("rifle", StringComparison.Ordinal))
                return (RobRunHeldItemKind.AutomaticWeapon, BeautifyToken(clean));

            return (RobRunHeldItemKind.Utility, BeautifyToken(clean));
        }

        public static string FormatHeldItemDisplay(string? rawItem) =>
            ClassifyHeldItem(rawItem).DisplayName;

        private static string FormatVariant(string label, string raw, string prefix)
        {
            string suffix = raw.Length > prefix.Length ? raw[prefix.Length..].Trim('_') : "";
            return string.IsNullOrEmpty(suffix) ? label : $"{label} {suffix.ToUpperInvariant()}";
        }

        private static string BeautifyToken(string raw)
        {
            return raw.Replace('_', ' ').ToUpperInvariant();
        }

        public static string FormatRole(string? role)
        {
            if (string.IsNullOrWhiteSpace(role))
                return "";

            return role.Trim().ToLowerInvariant() switch
            {
                "citizen" => "Civil",
                "robber" => "Criminoso",
                "cop" or "police" or "officer" => "Policial",
                "settler" => "Colono",
                "hubber" => "Lobby",
                _ => role.Trim()
            };
        }

        public bool ShouldAutoPauseAim =>
            GameRunning && GameState is RobRunGameState.InMenu or RobRunGameState.Loading;

        public TimeSpan? SessionDuration =>
            InRoom && EnteredAt.HasValue
                ? (DateTime.Now - EnteredAt.Value < TimeSpan.Zero ? TimeSpan.Zero : DateTime.Now - EnteredAt.Value)
                : null;

        public string AlertBadgeText
        {
            get
            {
                if (!GameRunning)
                    return "";

                if (GameState == RobRunGameState.Loading)
                {
                    if (CurrentLoadStartedAt.HasValue)
                    {
                        double secs = Math.Max(0, (DateTime.Now - CurrentLoadStartedAt.Value).TotalSeconds);
                        return string.Create(CultureInfo.InvariantCulture, $"CARREGANDO {secs:F1}s");
                    }
                    return "CARREGANDO";
                }

                if (HasDisconnectAlert && !InRoom)
                {
                    return string.IsNullOrEmpty(DisconnectReason)
                        ? "QUEDA"
                        : $"QUEDA ({DisconnectReason})";
                }

                if (GameState == RobRunGameState.InMenu && !InRoom)
                    return "MENU • IA PAUSADA";

                if (InRoom && IsRepeatedRoom)
                {
                    string ago = PreviousVisitAt.HasValue
                        ? $" • há {RobRunSessionFormat.FormatRelativeAgo(DateTime.Now - PreviousVisitAt.Value)}"
                        : "";
                    string times = PreviousVisitCount > 1 ? $" {PreviousVisitCount + 1}x" : "";
                    string copTag = PoliceSlotsFull ? " • POLÍCIA LOTADA" : "";
                    return $"REPETIDA{times}{copTag}{ago}";
                }

                if (InRoom && PoliceSlotsFull)
                    return "POLÍCIA LOTADA";

                if (IsHighPing)
                    return "PING ALTO";

                return "";
            }
        }

        public string DisplayText
        {
            get
            {
                if (!GameRunning)
                    return "ROB RUN • Jogo fechado";

                if (GameState == RobRunGameState.Loading)
                {
                    var loadParts = new List<string> { "Carregando mapa..." };
                    if (!string.IsNullOrEmpty(Region)) loadParts.Add(Region);
                    if (PingMs.HasValue) loadParts.Add($"{PingMs.Value}ms");
                    return "ROB RUN • " + string.Join(" • ", loadParts);
                }

                if (!InRoom || string.IsNullOrEmpty(RoomId))
                {
                    if (HasDisconnectAlert)
                    {
                        var dropParts = new List<string> { "Desconectado" };
                        if (!string.IsNullOrEmpty(RoomId)) dropParts.Add(RoomId);
                        if (!string.IsNullOrEmpty(Region)) dropParts.Add(Region);
                        if (DisconnectedAt.HasValue)
                            dropParts.Add($"há {RobRunSessionFormat.FormatRelativeAgo(DateTime.Now - DisconnectedAt.Value)}");
                        return "ROB RUN • " + string.Join(" • ", dropParts);
                    }

                    if (GameState == RobRunGameState.InMenu)
                    {
                        return string.IsNullOrEmpty(Region)
                            ? "ROB RUN • No menu"
                            : $"ROB RUN • No menu ({Region})";
                    }

                    return string.IsNullOrEmpty(Region)
                        ? "ROB RUN • No menu / fora de sala"
                        : $"ROB RUN • Fora de sala ({Region})";
                }

                var parts = new List<string> { $"Sala: {RoomId}" };
                if (!string.IsNullOrEmpty(Region)) parts.Add(Region);
                if (!string.IsNullOrEmpty(NodeName)) parts.Add(NodeName);
                if (!string.IsNullOrEmpty(CurrentRoleDisplay) && !string.Equals(CurrentRoleDisplay, "Lobby", StringComparison.Ordinal))
                    parts.Add(CurrentRoleDisplay);
                if (PingMs.HasValue) parts.Add($"{PingMs.Value}ms");
                if (LastMapLoadSeconds.HasValue)
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"Load {LastMapLoadSeconds.Value:F1}s"));
                if (SessionDuration.HasValue) parts.Add(RobRunSessionFormat.FormatDuration(SessionDuration.Value));
                return "ROB RUN • " + string.Join(" • ", parts);
            }
        }

        public string CopyText
        {
            get
            {
                if (!InRoom || string.IsNullOrEmpty(RoomId))
                    return DisplayText;

                var parts = new List<string> { $"Sala: {RoomId}" };
                if (!string.IsNullOrEmpty(Region)) parts.Add($"Região: {Region}");
                if (!string.IsNullOrEmpty(NodeName)) parts.Add($"Nó: {NodeName}");
                if (!string.IsNullOrEmpty(Endpoint)) parts.Add($"IP: {Endpoint}");
                if (PingMs.HasValue) parts.Add($"Ping: {PingMs.Value}ms");
                if (SessionDuration.HasValue) parts.Add($"Tempo: {RobRunSessionFormat.FormatDuration(SessionDuration.Value)}");
                if (IsRepeatedRoom) parts.Add($"Repetida ({PreviousVisitCount + 1}x)");
                return string.Join(" | ", parts);
            }
        }

        public string TooltipText
        {
            get
            {
                var sb = new StringBuilder();
                if (InRoom)
                {
                    sb.AppendLine(CopyText);
                    if (!string.IsNullOrEmpty(CurrentRoleDisplay))
                        sb.AppendLine($"Papel atual: {CurrentRoleDisplay}");
                    if (!string.IsNullOrEmpty(Host))
                        sb.AppendLine($"Host: {Host}");
                    if (LastMapLoadSeconds.HasValue)
                    {
                        string avgText = AverageMapLoadSeconds.HasValue && MapLoadCount > 1
                            ? string.Create(CultureInfo.InvariantCulture, $" • Média: {AverageMapLoadSeconds.Value:F1}s ({MapLoadCount} loads)")
                            : "";
                        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Tempo de loading: {LastMapLoadSeconds.Value:F1}s{avgText}"));
                    }
                    if (PoliceSlotsFull)
                    {
                        string limitTime = PoliceLimitAt.HasValue ? $" (última checagem às {PoliceLimitAt.Value:HH:mm:ss})" : "";
                        sb.AppendLine($"⚠ Polícia lotada nesta sala{limitTime}");
                    }
                    if (IsRepeatedRoom && PreviousVisitAt.HasValue)
                        sb.AppendLine($"⚠ Sala repetida: visitada {PreviousVisitCount}x antes (última às {PreviousVisitAt.Value:HH:mm:ss})");
                    if (IsHighPing)
                        sb.AppendLine($"⚠ Ping alto (>= {HighPingThresholdMs}ms)");
                }
                else
                {
                    sb.AppendLine(DisplayText);
                    if (HasDisconnectAlert && !string.IsNullOrEmpty(Host))
                        sb.AppendLine($"Último host: {Host}");
                }

                if (History.Count > 0)
                {
                    DateTime now = DateTime.Now;
                    sb.AppendLine();
                    sb.AppendLine("Últimas salas:");
                    int limit = Math.Min(History.Count, 6);
                    for (int i = 0; i < limit; i++)
                    {
                        sb.AppendLine($"  • {History[i].FormatSummary(now)}");
                    }
                }

                return sb.ToString().TrimEnd();
            }
        }
    }

    internal static class RobRunSessionFormat
    {
        public static string FormatDuration(TimeSpan span)
        {
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;

            if (span.TotalHours >= 1.0)
                return $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";

            return $"{span.Minutes:D2}:{span.Seconds:D2}";
        }

        public static string FormatRelativeAgo(TimeSpan span)
        {
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;

            if (span.TotalSeconds < 60)
                return $"{Math.Max(1, (int)span.TotalSeconds)}s";

            if (span.TotalMinutes < 60)
                return $"{(int)span.TotalMinutes}m";

            int hours = (int)span.TotalHours;
            int mins = span.Minutes;
            return mins > 0 ? $"{hours}h{mins:D2}m" : $"{hours}h";
        }
    }

    internal sealed class RobRunSessionMonitor
    {
        private const int TailReadBytes = 1024 * 1024;
        private const int MaxHistoryEntries = 25;
        private const double DuplicateVisitMergeSeconds = 45.0;
        private const double LastSeenSaveSeconds = 60.0;

        // Código que o log traz em toda saída normal de sala: ida ao mapa ou morte.
        // Qualquer outro código, ou a falta dele, conta como queda.
        private const string NormalExitReason = "400";

        private static readonly Regex HostRegex = new(
            @"GetAddress completed id=battle host=(?<host>[^\s]+?)\.?\s",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex HostPartsRegex = new(
            @"^prod-game-(?<region>[a-z]+-\d+)-(?:battle|shooter|[a-z0-9]+)-(?<node>.+?)\.rob-run\.kefir\.games$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PingRegex = new(
            @"GetPing completed id=battle address=(?<ip>[^\s]+)\s+ping=(?<ping>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PeerConnectRegex = new(
            @"PeerConnect complete id=battle address=(?<endpoint>[0-9a-fA-F\.:]+:\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex AuthorizeRegex = new(
            @"PeerAuthorize started id=battle destination=(?<dest>[0-9a-fA-F]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex JoinRoomRegex = new(
            @"\[EOS\]\s+(?<room>battle-[0-9a-fA-F]+)\s+-\s+Successfully joined room\.",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex LeaveRoomRegex = new(
            @"\[EOS\]\s+(?<room>battle-[0-9a-fA-F]+)\s+-\s+Successfully left room\.",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DisconnectReasonRegex = new(
            @"Reason\s*=\s*(?<reason>[^\s,;]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StartLoadingRegex = new(
            @"LoadingScreenUpdater StartLoading\.\s*Current\s*=\s*(?<screen>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StartLoadContentRegex = new(
            @"LoadingScreenUpdater Start LoadContent\.\s*Screen\s*=\s*(?<screen>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex FinishLoadContentRegex = new(
            @"LoadingScreenUpdater Finish LoadContent\.\s*Count\s*=\s*(?<count>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DoneLoadingRegex = new(
            @"LoadingScreenUpdater Done\.\s*Current\s*=\s*(?<screen>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex TimestampRegex = new(
            @"^\[(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})(?:\.(?<ms>\d{1,3}))?\]",
            RegexOptions.Compiled);

        private static readonly Regex InitRoleRegex = new(
            @"^\[Info\]\s+Init role:\s*(?<role>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex RoleChangedRegex = new(
            @"^\[Info\]\s+Role changed:\s*[^\s]+\s*->\s*(?<role>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ItemTakenRegex = new(
            @"^\[Info\]\s+Item taken in hands:\s*(?<item>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ItemSwitchedRegex = new(
            @"^\[Info\]\s+Item switched:\s*[^\s]+\s*->\s*(?<item>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ItemRemovedRegex = new(
            @"^\[Info\]\s+Item removed from hands:\s*(?<item>[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex InitStateRegex = new(
            @"^\[Info\]\s+Init state:\s*(?<state>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ChangeStateRegex = new(
            @"^\[Info\]\s+Change state:\s*\d+\s*->\s*(?<state>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex UseTargetRegex = new(
            @"^\[Info\]\s+Use target:\s*(?<target>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly object _sync = new();
        private readonly List<RobRunSessionHistoryEntry> _history = new();
        private readonly string? _customLogFilePath;
        private readonly string? _customHistoryFilePath;
        private readonly Func<bool>? _gameRunningProvider;
        private long _lastFileLength = -1;
        private DateTime _lastWriteUtc = DateTime.MinValue;
        private bool _historyLoaded;
        private bool _historyDirty;
        private RobRunSessionInfo _cached = CreateEmpty(false, Array.Empty<RobRunSessionHistoryEntry>());

        public RobRunSessionMonitor()
        {
        }

        internal RobRunSessionMonitor(string logFilePath, string historyFilePath, Func<bool> gameRunningProvider)
        {
            _customLogFilePath = logFilePath;
            _customHistoryFilePath = historyFilePath;
            _gameRunningProvider = gameRunningProvider;
        }

        public static string LogFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Kefir", "ROB RUN", "Player.log");

        public static string HistoryFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "robrun_sessions.json");

        private string EffectiveLogFilePath => _customLogFilePath ?? LogFilePath;
        private string EffectiveHistoryFilePath => _customHistoryFilePath ?? HistoryFilePath;

        public void ClearHistory()
        {
            lock (_sync)
            {
                _history.Clear();
                _historyLoaded = true;
                _historyDirty = true;
                SaveHistoryIfChanged();

                _cached = _cached with
                {
                    IsRepeatedRoom = false,
                    PreviousVisitCount = 0,
                    PreviousVisitAt = null,
                    History = Array.Empty<RobRunSessionHistoryEntry>()
                };
            }
        }

        public RobRunSessionInfo Poll()
        {
            lock (_sync)
            {
                return PollLocked();
            }
        }

        private RobRunSessionInfo PollLocked()
        {
            EnsureHistoryLoaded();

            bool running = _gameRunningProvider != null ? _gameRunningProvider() : IsRobRunRunning();
            string logPath = EffectiveLogFilePath;

            if (!File.Exists(logPath))
            {
                _cached = CreateEmpty(running, GetHistorySnapshot());
                return _cached;
            }

            try
            {
                var fi = new FileInfo(logPath);

                // Jogo fechou ou caiu: relê o log mesmo sem linhas novas, para encerrar a sala no horário da última linha.
                bool gameJustClosed = _cached.GameRunning && !running;
                if (!gameJustClosed && fi.Length == _lastFileLength && fi.LastWriteTimeUtc == _lastWriteUtc)
                {
                    if (_cached.GameRunning != running)
                    {
                        _cached = _cached with
                        {
                            GameRunning = running,
                            InRoom = running && _cached.InRoom,
                            HasDisconnectAlert = running && _cached.HasDisconnectAlert,
                            GameState = running ? _cached.GameState : RobRunGameState.Closed
                        };
                    }
                    return _cached;
                }

                string tailText = ReadTailSafe(logPath, TailReadBytes);
                _lastFileLength = fi.Length;
                _lastWriteUtc = fi.LastWriteTimeUtc;

                _cached = ParseTailAndUpdateHistory(tailText, running);
                return _cached;
            }
            catch
            {
                return _cached with { GameRunning = running };
            }
        }

        private static RobRunSessionInfo CreateEmpty(bool gameRunning, IReadOnlyList<RobRunSessionHistoryEntry> history) =>
            new(
                GameRunning: gameRunning,
                InRoom: false,
                RoomId: "",
                Region: "",
                NodeName: "",
                Host: "",
                Endpoint: "",
                PingMs: null,
                LastUpdatedTime: "",
                EnteredAt: null,
                IsRepeatedRoom: false,
                PreviousVisitCount: 0,
                PreviousVisitAt: null,
                HasDisconnectAlert: false,
                DisconnectedAt: null,
                DisconnectReason: "",
                History: history,
                GameState: gameRunning ? RobRunGameState.Unknown : RobRunGameState.Closed);

        private void EnsureHistoryLoaded()
        {
            if (_historyLoaded)
                return;

            JsonReadStatus status = SafeJsonFile.TryRead(EffectiveHistoryFilePath, out List<RobRunSessionHistoryEntry>? loaded);
            if (status == JsonReadStatus.Unavailable)
                return; // tenta de novo na próxima chamada; até lá, nada é gravado por cima

            _historyLoaded = true;
            if (loaded == null)
                return;

            foreach (var entry in loaded)
            {
                if (!string.IsNullOrWhiteSpace(entry?.RoomId))
                    MergeHistoryEntry(entry);
            }

            TrimAndSortHistory();
        }

        private void SaveHistoryIfChanged()
        {
            if (!_historyDirty || !_historyLoaded)
                return;

            try
            {
                SafeJsonFile.WriteAtomic(EffectiveHistoryFilePath, JsonConvert.SerializeObject(_history, Formatting.Indented));
                _historyDirty = false;
            }
            catch
            {
                // Continua marcado como pendente e tenta de novo na próxima leitura do log.
            }
        }

        private IReadOnlyList<RobRunSessionHistoryEntry> GetHistorySnapshot() =>
            _history.ToArray();

        private void MergeHistoryEntry(RobRunSessionHistoryEntry candidate)
        {
            for (int i = 0; i < _history.Count; i++)
            {
                var existing = _history[i];
                if (!string.Equals(existing.RoomId, candidate.RoomId, StringComparison.OrdinalIgnoreCase))
                    continue;

                double deltaSec = Math.Abs((existing.EnteredAt - candidate.EnteredAt).TotalSeconds);
                if (deltaSec <= DuplicateVisitMergeSeconds)
                {
                    DateTime earliestStart = existing.EnteredAt <= candidate.EnteredAt ? existing.EnteredAt : candidate.EnteredAt;
                    DateTime? leftAt = candidate.LeftAt ?? existing.LeftAt;
                    if (existing.LeftAt.HasValue && candidate.LeftAt.HasValue)
                        leftAt = candidate.LeftAt.Value >= existing.LeftAt.Value ? candidate.LeftAt : existing.LeftAt;

                    DateTime? policeLimitAt = candidate.PoliceLimitAt ?? existing.PoliceLimitAt;
                    if (existing.PoliceLimitAt.HasValue && candidate.PoliceLimitAt.HasValue)
                        policeLimitAt = candidate.PoliceLimitAt.Value >= existing.PoliceLimitAt.Value
                            ? candidate.PoliceLimitAt
                            : existing.PoliceLimitAt;

                    _history[i] = new RobRunSessionHistoryEntry(
                        RoomId: candidate.RoomId,
                        Region: !string.IsNullOrEmpty(candidate.Region) ? candidate.Region : existing.Region,
                        NodeName: !string.IsNullOrEmpty(candidate.NodeName) ? candidate.NodeName : existing.NodeName,
                        Host: !string.IsNullOrEmpty(candidate.Host) ? candidate.Host : existing.Host,
                        Endpoint: !string.IsNullOrEmpty(candidate.Endpoint) ? candidate.Endpoint : existing.Endpoint,
                        PingMs: candidate.PingMs ?? existing.PingMs,
                        EnteredAt: earliestStart,
                        LeftAt: leftAt,
                        EndedByDisconnect: candidate.EndedByDisconnect || existing.EndedByDisconnect,
                        DisconnectReason: !string.IsNullOrEmpty(candidate.DisconnectReason) ? candidate.DisconnectReason : existing.DisconnectReason,
                        PoliceSlotsFull: candidate.PoliceSlotsFull || existing.PoliceSlotsFull,
                        PoliceLimitAt: policeLimitAt,
                        PoliceLimitHits: Math.Max(candidate.PoliceLimitHits, existing.PoliceLimitHits),
                        LastSeenAt: candidate.LastSeenAt ?? existing.LastSeenAt);
                    return;
                }
            }

            _history.Add(candidate);
        }

        private void TrimAndSortHistory()
        {
            _history.Sort((a, b) => b.EnteredAt.CompareTo(a.EnteredAt));
            if (_history.Count > MaxHistoryEntries)
                _history.RemoveRange(MaxHistoryEntries, _history.Count - MaxHistoryEntries);
        }

        private static bool IsRobRunRunning()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("ROB RUN"))
                {
                    p.Dispose();
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static string ReadTailSafe(string path, int maxBytes)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            byte[] buf = new byte[fs.Length - start];
            int offset = 0;
            while (offset < buf.Length)
            {
                int read = fs.Read(buf, offset, buf.Length - offset);
                if (read <= 0) break;
                offset += read;
            }
            return Encoding.UTF8.GetString(buf, 0, offset);
        }

        private sealed class MutableVisit
        {
            public string RoomId = "";
            public string Region = "";
            public string NodeName = "";
            public string Host = "";
            public string Endpoint = "";
            public int? PingMs;
            public DateTime EnteredAt;
            public DateTime? LeftAt;
            public bool EndedByDisconnect;
            public string DisconnectReason = "";
            public bool PoliceSlotsFull;
            public DateTime? PoliceLimitAt;
            public int PoliceLimitHits;

            public RobRunSessionHistoryEntry ToEntry() =>
                new(RoomId, Region, NodeName, Host, Endpoint, PingMs, EnteredAt, LeftAt, EndedByDisconnect, DisconnectReason, PoliceSlotsFull, PoliceLimitAt, PoliceLimitHits);
        }

        private RobRunSessionInfo ParseTailAndUpdateHistory(string tailText, bool gameRunning)
        {
            string host = "";
            string region = "";
            string node = "";
            string endpoint = "";
            int? pingMs = null;
            string roomId = "";
            bool inRoom = false;
            string lastTs = "";
            string currentTs = "";
            DateTime? currentDt = null;
            string currentRole = "";
            bool becameCopInCurrentVisit = false;
            string currentItemInHands = "";
            RobRunCharacterState characterState = RobRunCharacterState.Unknown;
            DateTime? lastNonCombatInteractionAt = null;

            bool hasDisconnectAlert = false;
            DateTime? disconnectedAt = null;
            string disconnectReason = "";
            bool expectDisconnectReason = false;
            DateTime? roomExitAt = null;

            RobRunGameState gameState = gameRunning ? RobRunGameState.Unknown : RobRunGameState.Closed;
            DateTime? currentLoadStartedAt = null;
            string loadingScreenId = "";
            int lastLoadContentCount = 0;
            double? lastMapLoadSeconds = null;
            double totalMapLoadSeconds = 0.0;
            int mapLoadCount = 0;

            var parsedVisits = new List<MutableVisit>();
            MutableVisit? activeVisit = null;

            void CloseActiveVisit(DateTime? leftAt, bool byDisconnect, string reason)
            {
                if (activeVisit == null)
                    return;

                activeVisit.LeftAt ??= leftAt ?? currentDt ?? DateTime.Now;
                if (byDisconnect)
                {
                    activeVisit.EndedByDisconnect = true;
                    if (!string.IsNullOrEmpty(reason))
                        activeVisit.DisconnectReason = reason;
                }
                activeVisit = null;
            }

            void StartOrUpdateVisit(string newRoomId, DateTime? ts)
            {
                DateTime effectiveTs = ts ?? DateTime.Now;

                if (activeVisit != null &&
                    string.Equals(activeVisit.RoomId, newRoomId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(region)) activeVisit.Region = region;
                    if (!string.IsNullOrEmpty(node)) activeVisit.NodeName = node;
                    if (!string.IsNullOrEmpty(host)) activeVisit.Host = host;
                    if (!string.IsNullOrEmpty(endpoint)) activeVisit.Endpoint = endpoint;
                    if (pingMs.HasValue) activeVisit.PingMs = pingMs;
                    return;
                }

                CloseActiveVisit(effectiveTs, byDisconnect: false, reason: "");
                becameCopInCurrentVisit = false;
                currentItemInHands = "";
                characterState = RobRunCharacterState.Unknown;
                lastNonCombatInteractionAt = null;

                activeVisit = new MutableVisit
                {
                    RoomId = newRoomId,
                    Region = region,
                    NodeName = node,
                    Host = host,
                    Endpoint = endpoint,
                    PingMs = pingMs,
                    EnteredAt = effectiveTs
                };
                parsedVisits.Add(activeVisit);
            }

            using var reader = new StringReader(tailText);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;

                if (expectDisconnectReason)
                {
                    expectDisconnectReason = false;
                    var rm = DisconnectReasonRegex.Match(line);
                    string reason = rm.Success ? rm.Groups["reason"].Value : "";
                    if (reason == NormalExitReason)
                    {
                        CloseActiveVisit(roomExitAt, byDisconnect: false, reason: "");
                    }
                    else
                    {
                        hasDisconnectAlert = true;
                        disconnectedAt = roomExitAt;
                        disconnectReason = reason;
                        CloseActiveVisit(roomExitAt, byDisconnect: true, reason: reason);
                    }

                    if (rm.Success)
                        continue;
                }

                if (line[0] == '[')
                {
                    var tsMatch = TimestampRegex.Match(line);
                    if (tsMatch.Success)
                    {
                        currentTs = tsMatch.Groups["ts"].Value;
                        if (DateTime.TryParseExact(
                            currentTs,
                            "yyyy-MM-dd HH:mm:ss",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal,
                            out DateTime parsedDt))
                        {
                            string msStr = tsMatch.Groups["ms"].Value;
                            if (!string.IsNullOrEmpty(msStr) &&
                                int.TryParse(msStr.PadRight(3, '0'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                            {
                                parsedDt = parsedDt.AddMilliseconds(ms);
                            }
                            currentDt = parsedDt;
                        }
                        continue;
                    }
                }

                if (line.Contains("LoadingScreenUpdater StartLoading.", StringComparison.Ordinal))
                {
                    var m = StartLoadingRegex.Match(line);
                    if (m.Success)
                    {
                        loadingScreenId = m.Groups["screen"].Value;
                        currentLoadStartedAt = currentDt;
                        lastLoadContentCount = 0;
                        gameState = RobRunGameState.Loading;
                    }
                    continue;
                }

                if (line.Contains("LoadingScreenUpdater Start LoadContent.", StringComparison.Ordinal))
                {
                    var m = StartLoadContentRegex.Match(line);
                    if (m.Success)
                    {
                        loadingScreenId = m.Groups["screen"].Value;
                        currentLoadStartedAt ??= currentDt;
                        gameState = RobRunGameState.Loading;
                    }
                    continue;
                }

                if (line.Contains("LoadingScreenUpdater Finish LoadContent.", StringComparison.Ordinal))
                {
                    var m = FinishLoadContentRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["count"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cnt))
                        lastLoadContentCount = cnt;
                    continue;
                }

                if (line.Contains("BattleReadyForUpdatesUpdater First update applied.", StringComparison.Ordinal))
                {
                    if (currentLoadStartedAt.HasValue && currentDt.HasValue)
                    {
                        double secs = (currentDt.Value - currentLoadStartedAt.Value).TotalSeconds;
                        if (secs >= 0.05 && secs <= 300.0)
                        {
                            lastMapLoadSeconds = secs;
                            totalMapLoadSeconds += secs;
                            mapLoadCount++;
                        }
                        currentLoadStartedAt = null;
                    }
                    gameState = RobRunGameState.InMap;
                    continue;
                }

                if (line.Contains("LoadingScreenUpdater Done.", StringComparison.Ordinal))
                {
                    var m = DoneLoadingRegex.Match(line);
                    string doneScreen = m.Success ? m.Groups["screen"].Value : loadingScreenId;
                    bool isMapScreen = doneScreen == "3" || lastLoadContentCount >= 100;

                    if (isMapScreen && currentLoadStartedAt.HasValue && currentDt.HasValue)
                    {
                        double secs = (currentDt.Value - currentLoadStartedAt.Value).TotalSeconds;
                        if (secs >= 0.05 && secs <= 300.0)
                        {
                            lastMapLoadSeconds = secs;
                            totalMapLoadSeconds += secs;
                            mapLoadCount++;
                        }
                    }

                    currentLoadStartedAt = null;
                    gameState = isMapScreen
                        ? RobRunGameState.InMap
                        : (doneScreen == "2" ? RobRunGameState.InMenu : gameState);
                    continue;
                }

                if (line.Contains("GetAddress completed id=battle", StringComparison.Ordinal))
                {
                    var m = HostRegex.Match(line);
                    if (m.Success)
                    {
                        host = m.Groups["host"].Value.TrimEnd('.');
                        var hp = HostPartsRegex.Match(host);
                        if (hp.Success)
                        {
                            string rawRegion = hp.Groups["region"].Value;
                            region = FormatRegion(rawRegion);
                            node = hp.Groups["node"].Value;
                        }
                        else
                        {
                            region = "";
                            node = host;
                        }
                        pingMs = null;
                        endpoint = "";
                    }
                    continue;
                }

                if (line.Contains("GetPing completed id=battle", StringComparison.Ordinal))
                {
                    var m = PingRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["ping"].Value, out int p))
                        pingMs = p;
                    continue;
                }

                if (line.Contains("PeerConnect complete id=battle", StringComparison.Ordinal))
                {
                    var m = PeerConnectRegex.Match(line);
                    if (m.Success)
                        endpoint = m.Groups["endpoint"].Value;
                    continue;
                }

                if (line.Contains("PeerAuthorize started id=battle", StringComparison.Ordinal))
                {
                    var m = AuthorizeRegex.Match(line);
                    if (m.Success)
                    {
                        roomId = "battle-" + m.Groups["dest"].Value.ToLowerInvariant();
                        inRoom = true;
                        hasDisconnectAlert = false;
                        disconnectedAt = null;
                        disconnectReason = "";
                        lastTs = currentTs;
                        StartOrUpdateVisit(roomId, currentDt);
                    }
                    continue;
                }

                if (line.Contains("Successfully joined room.", StringComparison.Ordinal))
                {
                    var m = JoinRoomRegex.Match(line);
                    if (m.Success)
                    {
                        roomId = m.Groups["room"].Value.ToLowerInvariant();
                        inRoom = true;
                        hasDisconnectAlert = false;
                        disconnectedAt = null;
                        disconnectReason = "";
                        lastTs = currentTs;
                        StartOrUpdateVisit(roomId, currentDt);
                    }
                    continue;
                }

                if (line.Contains("DisconnectedNetworkPeerPacket battle", StringComparison.Ordinal))
                {
                    inRoom = false;
                    lastTs = currentTs;
                    roomExitAt = currentDt ?? DateTime.Now;
                    expectDisconnectReason = true;
                    continue;
                }

                if (line.Contains("NotifyDisconnected UserKicked.", StringComparison.Ordinal))
                {
                    inRoom = false;
                    hasDisconnectAlert = true;
                    disconnectedAt = currentDt ?? DateTime.Now;
                    disconnectReason = "UserKicked";
                    lastTs = currentTs;
                    CloseActiveVisit(disconnectedAt, byDisconnect: true, reason: "UserKicked");
                    continue;
                }

                if (line.StartsWith("[Info] Init role:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = InitRoleRegex.Match(line);
                    if (m.Success)
                    {
                        currentRole = m.Groups["role"].Value.Trim();
                        if (IsCopRole(currentRole))
                        {
                            becameCopInCurrentVisit = true;
                            if (activeVisit != null)
                                activeVisit.PoliceSlotsFull = false;
                        }
                    }
                    continue;
                }

                if (line.StartsWith("[Info] Role changed:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = RoleChangedRegex.Match(line);
                    if (m.Success)
                    {
                        currentRole = m.Groups["role"].Value.Trim();
                        if (IsCopRole(currentRole))
                        {
                            becameCopInCurrentVisit = true;
                            if (activeVisit != null)
                                activeVisit.PoliceSlotsFull = false;
                        }
                    }
                    continue;
                }

                if (line.StartsWith("[Info] Init state:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = InitStateRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["state"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int st))
                        characterState = ParseCharacterState(st);
                    continue;
                }

                if (line.StartsWith("[Info] Change state:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ChangeStateRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["state"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int st))
                        characterState = ParseCharacterState(st);
                    continue;
                }

                if (line.StartsWith("[Info] Use target:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = UseTargetRegex.Match(line);
                    if (m.Success && IsNonCombatUseTarget(m.Groups["target"].Value))
                        lastNonCombatInteractionAt = currentDt ?? DateTime.Now;
                    continue;
                }

                if (line.StartsWith("[Info] Item taken in hands:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemTakenRegex.Match(line);
                    if (m.Success)
                        currentItemInHands = m.Groups["item"].Value.Trim();
                    continue;
                }

                if (line.StartsWith("[Info] Item switched:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemSwitchedRegex.Match(line);
                    if (m.Success)
                        currentItemInHands = m.Groups["item"].Value.Trim();
                    continue;
                }

                if (line.StartsWith("[Info] Item removed from hands:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemRemovedRegex.Match(line);
                    if (m.Success)
                    {
                        string removed = m.Groups["item"].Value.Trim();
                        if (string.IsNullOrEmpty(currentItemInHands) ||
                            string.Equals(currentItemInHands, removed, StringComparison.OrdinalIgnoreCase))
                        {
                            currentItemInHands = "";
                        }
                    }
                    continue;
                }

                if (line.Contains("check_limit_to_become_cop has \"limit\" response.", StringComparison.OrdinalIgnoreCase))
                {
                    if (activeVisit != null)
                    {
                        activeVisit.PoliceSlotsFull = true;
                        activeVisit.PoliceLimitAt = currentDt ?? DateTime.Now;
                        activeVisit.PoliceLimitHits++;
                    }
                    continue;
                }

                if (line.Contains("Successfully left room.", StringComparison.Ordinal))
                {
                    var m = LeaveRoomRegex.Match(line);
                    if (m.Success && (string.IsNullOrEmpty(roomId) || string.Equals(m.Groups["room"].Value, roomId, StringComparison.OrdinalIgnoreCase)))
                    {
                        inRoom = false;
                        lastTs = currentTs;
                        CloseActiveVisit(currentDt, byDisconnect: false, reason: "");
                    }
                }
            }

            // O log acabou antes da linha do motivo: encerra a visita sem acusar queda; a próxima leitura decide.
            if (expectDisconnectReason)
                CloseActiveVisit(roomExitAt, byDisconnect: false, reason: "");

            if (!gameRunning)
            {
                inRoom = false;
                hasDisconnectAlert = false;
                gameState = RobRunGameState.Closed;
                currentLoadStartedAt = null;
                CloseActiveVisit(currentDt ?? DateTime.Now, byDisconnect: false, reason: "");
            }
            else if (inRoom && gameState == RobRunGameState.Unknown)
            {
                gameState = RobRunGameState.InMap;
            }

            RobRunSessionHistoryEntry[] historyBefore = _history.ToArray();
            foreach (var visit in parsedVisits)
            {
                if (!string.IsNullOrEmpty(visit.RoomId))
                    MergeHistoryEntry(visit.ToEntry());
            }

            // Garante que visitas antigas no histórico persistido que não sejam a sala ativa atual
            // não fiquem presas como "atual" (LeftAt == null).
            DateTime now = DateTime.Now;
            for (int i = 0; i < _history.Count; i++)
            {
                var e = _history[i];
                bool isCurrentActive = inRoom
                    && activeVisit != null
                    && string.Equals(e.RoomId, activeVisit.RoomId, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs((e.EnteredAt - activeVisit.EnteredAt).TotalSeconds) <= DuplicateVisitMergeSeconds;

                if (isCurrentActive)
                {
                    // Guarda de tempos em tempos até quando a sala foi vista, para o caso de tudo fechar de repente.
                    DateTime seenAt = currentDt ?? now;
                    bool refreshLastSeen = (seenAt - (e.LastSeenAt ?? e.EnteredAt)).TotalSeconds >= LastSeenSaveSeconds;
                    if (e.LeftAt != null || refreshLastSeen)
                        _history[i] = e with { LeftAt = null, LastSeenAt = refreshLastSeen ? seenAt : e.LastSeenAt };
                }
                else if (e.LeftAt == null)
                {
                    _history[i] = e with { LeftAt = e.LastSeenAt ?? e.EnteredAt };
                }
            }

            TrimAndSortHistory();
            if (!historyBefore.AsSpan().SequenceEqual(_history.ToArray()))
                _historyDirty = true;
            SaveHistoryIfChanged();

            DateTime? currentEnteredAt = activeVisit?.EnteredAt;
            if (inRoom && currentEnteredAt.HasValue)
            {
                // Se o histórico mesclou o início real (antes do corte do tail), usa o início mais antigo.
                for (int i = 0; i < _history.Count; i++)
                {
                    var e = _history[i];
                    if (string.Equals(e.RoomId, roomId, StringComparison.OrdinalIgnoreCase) &&
                        e.LeftAt == null)
                    {
                        currentEnteredAt = e.EnteredAt;
                        break;
                    }
                }
            }

            int previousVisits = 0;
            DateTime? previousVisitAt = null;
            bool policeSlotsFull = activeVisit?.PoliceSlotsFull == true;
            DateTime? policeLimitAt = activeVisit?.PoliceLimitAt;
            int policeLimitHits = activeVisit?.PoliceLimitHits ?? 0;

            if (inRoom && !string.IsNullOrEmpty(roomId))
            {
                foreach (var e in _history)
                {
                    if (!string.Equals(e.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool isThisVisit = currentEnteredAt.HasValue &&
                        Math.Abs((e.EnteredAt - currentEnteredAt.Value).TotalSeconds) <= DuplicateVisitMergeSeconds;
                    if (isThisVisit)
                    {
                        if (!becameCopInCurrentVisit && e.PoliceSlotsFull)
                        {
                            policeSlotsFull = true;
                            if (e.PoliceLimitAt.HasValue && (!policeLimitAt.HasValue || e.PoliceLimitAt.Value > policeLimitAt.Value))
                                policeLimitAt = e.PoliceLimitAt;
                            policeLimitHits = Math.Max(policeLimitHits, e.PoliceLimitHits);
                        }
                        continue;
                    }

                    previousVisits++;
                    DateTime refTime = e.LeftAt ?? e.EnteredAt;
                    if (!previousVisitAt.HasValue || refTime > previousVisitAt.Value)
                        previousVisitAt = refTime;

                    if (!becameCopInCurrentVisit && e.PoliceSlotsFull)
                    {
                        policeSlotsFull = true;
                        if (e.PoliceLimitAt.HasValue && (!policeLimitAt.HasValue || e.PoliceLimitAt.Value > policeLimitAt.Value))
                            policeLimitAt = e.PoliceLimitAt;
                        policeLimitHits += e.PoliceLimitHits;
                    }
                }
            }

            double? avgMapLoadSeconds = mapLoadCount > 0 ? totalMapLoadSeconds / mapLoadCount : null;

            var (itemKind, _) = RobRunSessionInfo.ClassifyHeldItem(inRoom ? currentItemInHands : "");

            return new RobRunSessionInfo(
                GameRunning: gameRunning,
                InRoom: inRoom,
                RoomId: roomId,
                Region: region,
                NodeName: node,
                Host: host,
                Endpoint: endpoint,
                PingMs: pingMs,
                LastUpdatedTime: lastTs,
                EnteredAt: currentEnteredAt,
                IsRepeatedRoom: previousVisits > 0,
                PreviousVisitCount: previousVisits,
                PreviousVisitAt: previousVisitAt,
                HasDisconnectAlert: hasDisconnectAlert,
                DisconnectedAt: disconnectedAt,
                DisconnectReason: disconnectReason,
                History: GetHistorySnapshot(),
                GameState: gameState,
                LastMapLoadSeconds: lastMapLoadSeconds,
                AverageMapLoadSeconds: avgMapLoadSeconds,
                MapLoadCount: mapLoadCount,
                CurrentLoadStartedAt: gameState == RobRunGameState.Loading ? currentLoadStartedAt : null,
                CurrentRole: inRoom ? currentRole : "",
                PoliceSlotsFull: inRoom && !becameCopInCurrentVisit && policeSlotsFull,
                PoliceLimitAt: inRoom && !becameCopInCurrentVisit ? policeLimitAt : null,
                PoliceLimitHits: inRoom && !becameCopInCurrentVisit ? policeLimitHits : 0,
                CurrentItemInHands: inRoom ? currentItemInHands : "",
                CurrentItemKind: inRoom ? itemKind : RobRunHeldItemKind.None,
                CharacterState: inRoom ? characterState : RobRunCharacterState.Unknown,
                LastNonCombatInteractionAt: inRoom ? lastNonCombatInteractionAt : null);
        }

        private static RobRunCharacterState ParseCharacterState(int code) => code switch
        {
            0 => RobRunCharacterState.OnFoot,
            1 => RobRunCharacterState.Dead,
            2 => RobRunCharacterState.InVehicle,
            3 => RobRunCharacterState.Hidden,
            4 => RobRunCharacterState.Arrested,
            5 => RobRunCharacterState.KnockedOut,
            6 => RobRunCharacterState.Swimming,
            _ => RobRunCharacterState.Unknown
        };

        private static bool IsNonCombatUseTarget(string? rawTarget)
        {
            if (string.IsNullOrWhiteSpace(rawTarget))
                return false;
            string low = rawTarget.Trim().ToLowerInvariant();
            return low.Contains("plot_container", StringComparison.Ordinal) ||
                   low.Contains("storage_", StringComparison.Ordinal) ||
                   low.Contains("shelving_", StringComparison.Ordinal) ||
                   low.Contains("trunk", StringComparison.Ordinal) ||
                   low.Contains("laptop", StringComparison.Ordinal) ||
                   low.Contains("workbench", StringComparison.Ordinal) ||
                   low.Contains("banker_npc", StringComparison.Ordinal) ||
                   low.Contains("roulette", StringComparison.Ordinal) ||
                   low.Contains("customization_mirror", StringComparison.Ordinal);
        }

        private static bool IsCopRole(string? role)
        {
            if (string.IsNullOrWhiteSpace(role))
                return false;
            string low = role.Trim().ToLowerInvariant();
            return low is "cop" or "police" or "officer";
        }

        private static string FormatRegion(string raw)
        {
            string upper = raw.ToUpperInvariant();
            if (upper.StartsWith("US-", StringComparison.Ordinal)) return $"US ({raw})";
            if (upper.StartsWith("EU-", StringComparison.Ordinal)) return $"EU ({raw})";
            if (upper.StartsWith("SA-", StringComparison.Ordinal)) return $"SA ({raw})";
            if (upper.StartsWith("AS-", StringComparison.Ordinal)) return $"AS ({raw})";
            return raw;
        }
    }
}
