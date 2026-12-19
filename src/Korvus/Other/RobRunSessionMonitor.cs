using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Korvus.Other
{
    public sealed record RobRunSessionInfo(
        bool GameRunning,
        bool InRoom,
        string RoomId,
        string Region,
        string NodeName,
        string Host,
        string Endpoint,
        int? PingMs,
        string LastUpdatedTime)
    {
        public string DisplayText
        {
            get
            {
                if (!GameRunning)
                    return "ROB RUN • Jogo fechado";

                if (!InRoom || string.IsNullOrEmpty(RoomId))
                    return string.IsNullOrEmpty(Region)
                        ? "ROB RUN • No menu / fora de sala"
                        : $"ROB RUN • Fora de sala ({Region})";

                var parts = new List<string> { $"Sala: {RoomId}" };
                if (!string.IsNullOrEmpty(Region)) parts.Add(Region);
                if (!string.IsNullOrEmpty(NodeName)) parts.Add(NodeName);
                if (PingMs.HasValue) parts.Add($"{PingMs.Value}ms");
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
                return string.Join(" | ", parts);
            }
        }
    }

    internal sealed class RobRunSessionMonitor
    {
        private const int TailReadBytes = 256 * 1024;

        private static readonly Regex HostRegex = new(
            @"GetAddress completed id=battle host=(?<host>[^\s]+?)\.?\s",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex HostPartsRegex = new(
            @"^prod-game-(?<region>[a-z]+-\d+)-battle-(?<node>.+?)\.rob-run\.kefir\.games$",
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

        private static readonly Regex TimestampRegex = new(
            @"^\[(?<ts>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2})",
            RegexOptions.Compiled);

        private long _lastFileLength = -1;
        private DateTime _lastWriteUtc = DateTime.MinValue;
        private RobRunSessionInfo _cached = new(false, false, "", "", "", "", "", null, "");

        public static string LogFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Kefir", "ROB RUN", "Player.log");

        public RobRunSessionInfo Poll()
        {
            bool running = IsRobRunRunning();
            string logPath = LogFilePath;

            if (!File.Exists(logPath))
            {
                _cached = new RobRunSessionInfo(running, false, "", "", "", "", "", null, "");
                return _cached;
            }

            try
            {
                var fi = new FileInfo(logPath);
                if (fi.Length == _lastFileLength && fi.LastWriteTimeUtc == _lastWriteUtc)
                {
                    if (_cached.GameRunning != running)
                        _cached = _cached with { GameRunning = running, InRoom = running && _cached.InRoom };
                    return _cached;
                }

                string tailText = ReadTailSafe(logPath, TailReadBytes);
                _lastFileLength = fi.Length;
                _lastWriteUtc = fi.LastWriteTimeUtc;

                _cached = ParseTail(tailText, running);
                return _cached;
            }
            catch
            {
                return _cached with { GameRunning = running };
            }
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

        private static RobRunSessionInfo ParseTail(string tailText, bool gameRunning)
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

            using var reader = new StringReader(tailText);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;

                if (line[0] == '[')
                {
                    var tsMatch = TimestampRegex.Match(line);
                    if (tsMatch.Success)
                    {
                        currentTs = tsMatch.Groups["ts"].Value;
                        continue;
                    }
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
                        lastTs = currentTs;
                    }
                    continue;
                }

                if (line.Contains("Successfully joined room.", StringComparison.Ordinal))
                {
                    var m = JoinRoomRegex.Match(line);
                    if (m.Success)
                    {
                        roomId = m.Groups["room"].Value;
                        inRoom = true;
                        lastTs = currentTs;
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
                    }
                }
            }

            if (!gameRunning)
                inRoom = false;

            return new RobRunSessionInfo(gameRunning, inRoom, roomId, region, node, host, endpoint, pingMs, lastTs);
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
