using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Korvus.Other
{
    public readonly record struct FastCombatStateSnapshot(
        bool InRoom,
        RobRunGameState GameState,
        RobRunCharacterState CharacterState,
        string CurrentItemInHands,
        RobRunHeldItemKind CurrentItemKind,
        DateTime? LastNonCombatInteractionAt)
    {
        public bool ShouldAutoPauseAim =>
            GameState is RobRunGameState.InMenu or RobRunGameState.Loading;

        public bool IsNonCombatState =>
            InRoom && CharacterState is RobRunCharacterState.InVehicle
                or RobRunCharacterState.Dead
                or RobRunCharacterState.Hidden
                or RobRunCharacterState.Arrested
                or RobRunCharacterState.KnockedOut;

        public bool IsRecentBaseInteraction(DateTime now) =>
            InRoom && LastNonCombatInteractionAt.HasValue &&
            (now - LastNonCombatInteractionAt.Value).TotalSeconds is >= 0 and <= 2.5;
    }

    /// <summary>
    /// Ultra-lightweight incremental Player.log watcher (~75ms poll) for instant combat state transitions:
    /// vehicle exit (Change state: 2 -> 0), weapon/item switch (armor_plate -> gun), and loading/menu.
    /// Reads only newly appended bytes via IncrementalLogReader (zero file I/O when length is unchanged).
    /// </summary>
    internal sealed class RobRunFastCombatTracker
    {
        private static readonly Regex TimestampRegex = new(
            @"^\[(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})(?:\.(?<ms>\d{1,3}))?\]",
            RegexOptions.Compiled);

        private static readonly Regex InitStateRegex = new(
            @"^\[Info\]\s+Init state:\s*(?<state>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ChangeStateRegex = new(
            @"^\[Info\]\s+Change state:\s*\d+\s*->\s*(?<state>\d+)",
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

        private static readonly Regex UseTargetRegex = new(
            @"^\[Info\]\s+Use target:\s*(?<target>.+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DoneLoadingRegex = new(
            @"LoadingScreenUpdater Done\.\s*Current\s*=\s*(?<screen>\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly string? _customLogPath;
        private readonly Func<DateTime> _clock;
        private readonly IncrementalLogReader _reader = new();
        private long _lastLength = -1;
        private DateTime _lastWriteUtc = DateTime.MinValue;
        private DateTime _currentDt;
        private bool _inRoom;
        private RobRunGameState _gameState = RobRunGameState.Unknown;
        private RobRunCharacterState _characterState = RobRunCharacterState.Unknown;
        private string _currentItem = "";
        private DateTime? _lastNonCombatInteractionAt;

        public RobRunFastCombatTracker()
            : this(null, () => DateTime.Now)
        {
        }

        internal RobRunFastCombatTracker(string? customLogPath, Func<DateTime>? clock = null)
        {
            _customLogPath = customLogPath;
            _clock = clock ?? (() => DateTime.Now);
        }

        private string EffectiveLogPath => _customLogPath ?? RobRunSessionMonitor.LogFilePath;

        internal static RobRunSessionInfo MergeIntoSessionInfo(
            RobRunSessionInfo sessionInfo,
            FastCombatStateSnapshot fast,
            bool hasFastState)
        {
            if (!sessionInfo.GameRunning || !hasFastState)
                return sessionInfo;

            return sessionInfo with
            {
                InRoom = fast.InRoom,
                GameState = fast.GameState,
                CharacterState = fast.CharacterState,
                CurrentItemInHands = fast.CurrentItemInHands,
                CurrentItemKind = fast.CurrentItemKind,
                LastNonCombatInteractionAt = fast.LastNonCombatInteractionAt
            };
        }

        public FastCombatStateSnapshot Poll(bool gameRunning)
        {
            if (!gameRunning)
            {
                return new FastCombatStateSnapshot(
                    InRoom: false,
                    GameState: RobRunGameState.Closed,
                    CharacterState: RobRunCharacterState.Unknown,
                    CurrentItemInHands: "",
                    CurrentItemKind: RobRunHeldItemKind.None,
                    LastNonCombatInteractionAt: null);
            }

            string logPath = EffectiveLogPath;
            if (!File.Exists(logPath))
            {
                ResetState();
                return BuildSnapshot();
            }

            try
            {
                var fi = new FileInfo(logPath);
                if (fi.Length != _lastLength || fi.LastWriteTimeUtc != _lastWriteUtc)
                {
                    if (_currentDt == default)
                        _currentDt = _clock();

                    string unfinished = _reader.Read(
                        logPath,
                        onRestart: ResetState,
                        onLine: ProcessLine);

                    if (unfinished.Length > 0)
                        ProcessLine(unfinished);

                    _lastLength = fi.Length;
                    _lastWriteUtc = fi.LastWriteTimeUtc;
                }
            }
            catch
            {
            }

            return BuildSnapshot();
        }

        private FastCombatStateSnapshot BuildSnapshot()
        {
            var (kind, _) = RobRunSessionInfo.ClassifyHeldItem(_inRoom ? _currentItem : "");
            return new FastCombatStateSnapshot(
                InRoom: _inRoom,
                GameState: _inRoom && _gameState == RobRunGameState.Unknown ? RobRunGameState.InMap : _gameState,
                CharacterState: _inRoom ? _characterState : RobRunCharacterState.Unknown,
                CurrentItemInHands: _inRoom ? _currentItem : "",
                CurrentItemKind: _inRoom ? kind : RobRunHeldItemKind.None,
                LastNonCombatInteractionAt: _inRoom ? _lastNonCombatInteractionAt : null);
        }

        private void ResetState()
        {
            _reader.Reset();
            _currentDt = _clock();
            _inRoom = false;
            _gameState = RobRunGameState.Unknown;
            _characterState = RobRunCharacterState.Unknown;
            _currentItem = "";
            _lastNonCombatInteractionAt = null;
        }

        private void ProcessLine(string line)
        {
            if (line.Length == 0) return;

            if (line[0] == '[')
            {
                var tsMatch = TimestampRegex.Match(line);
                if (tsMatch.Success)
                {
                    if (DateTime.TryParseExact(
                        tsMatch.Groups["ts"].Value,
                        "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal,
                        out DateTime parsed))
                    {
                        string msStr = tsMatch.Groups["ms"].Value;
                        if (!string.IsNullOrEmpty(msStr) &&
                            int.TryParse(msStr.PadRight(3, '0'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                        {
                            parsed = parsed.AddMilliseconds(ms);
                        }
                        _currentDt = parsed;
                    }
                    return;
                }

                if (line.StartsWith("[Info] Change state:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ChangeStateRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["state"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int st))
                        _characterState = ParseState(st);
                    return;
                }

                if (line.StartsWith("[Info] Init state:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = InitStateRegex.Match(line);
                    if (m.Success && int.TryParse(m.Groups["state"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int st))
                        _characterState = ParseState(st);
                    return;
                }

                if (line.StartsWith("[Info] Item taken in hands:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemTakenRegex.Match(line);
                    if (m.Success) _currentItem = m.Groups["item"].Value.Trim();
                    return;
                }

                if (line.StartsWith("[Info] Item switched:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemSwitchedRegex.Match(line);
                    if (m.Success) _currentItem = m.Groups["item"].Value.Trim();
                    return;
                }

                if (line.StartsWith("[Info] Item removed from hands:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = ItemRemovedRegex.Match(line);
                    if (m.Success)
                    {
                        string removed = m.Groups["item"].Value.Trim();
                        if (string.IsNullOrEmpty(_currentItem) ||
                            string.Equals(_currentItem, removed, StringComparison.OrdinalIgnoreCase))
                        {
                            _currentItem = "";
                        }
                    }
                    return;
                }

                if (line.StartsWith("[Info] Use target:", StringComparison.OrdinalIgnoreCase))
                {
                    var m = UseTargetRegex.Match(line);
                    if (m.Success && IsNonCombatTarget(m.Groups["target"].Value))
                        _lastNonCombatInteractionAt = _currentDt == default ? _clock() : _currentDt;
                    return;
                }

                if (line.Contains("Successfully joined room.", StringComparison.Ordinal) ||
                    line.Contains("PeerAuthorize started id=battle", StringComparison.Ordinal))
                {
                    if (!_inRoom)
                    {
                        _inRoom = true;
                        _characterState = RobRunCharacterState.Unknown;
                        _currentItem = "";
                        _lastNonCombatInteractionAt = null;
                    }
                    return;
                }

                if (line.Contains("DisconnectedNetworkPeerPacket battle", StringComparison.Ordinal) ||
                    line.Contains("Successfully left room.", StringComparison.Ordinal) ||
                    line.Contains("NotifyDisconnected UserKicked.", StringComparison.Ordinal))
                {
                    _inRoom = false;
                    return;
                }
            }

            if (line.Contains("LoadingScreenUpdater StartLoading.", StringComparison.Ordinal) ||
                line.Contains("LoadingScreenUpdater Start LoadContent.", StringComparison.Ordinal))
            {
                _gameState = RobRunGameState.Loading;
            }
            else if (line.Contains("BattleReadyForUpdatesUpdater First update applied.", StringComparison.Ordinal) ||
                     line.Contains("LoadingScreenUpdater Ready Confirmed. Current = 3", StringComparison.Ordinal))
            {
                _gameState = RobRunGameState.InMap;
            }
            else if (line.Contains("LoadingScreenUpdater Done.", StringComparison.Ordinal))
            {
                var m = DoneLoadingRegex.Match(line);
                if (m.Success)
                {
                    string scr = m.Groups["screen"].Value;
                    if (scr == "3")
                    {
                        _gameState = RobRunGameState.InMap;
                    }
                    else if (scr == "1" || scr == "2")
                    {
                        _gameState = RobRunGameState.InMenu;
                        _inRoom = false;
                    }
                }
            }
        }

        private static RobRunCharacterState ParseState(int code) => code switch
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

        private static bool IsNonCombatTarget(string? rawTarget)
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
    }
}
