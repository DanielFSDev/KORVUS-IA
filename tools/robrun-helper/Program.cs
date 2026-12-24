using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace RobRunHelper;

public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "robrun_helper.log");
    private static int _logLines;

    internal static void LogLine(string message)
    {
        if (_logLines > 5000)
            return;
        _logLines++;
        try
        {
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // logging best-effort
        }
    }

    private static readonly DateTime StartAssemblyTime = File.GetLastWriteTimeUtc(typeof(Program).Assembly.Location);

    /// <summary>
    /// Detecta quando a DLL foi substituída (renome + cópia de build novo) para que o helper
    /// saia sozinho e o monitor o reative com o código novo, sem UAC extra.
    /// </summary>
    private static bool SelfUpdateDetected()
    {
        try
        {
            return File.GetLastWriteTimeUtc(typeof(Program).Assembly.Location) > StartAssemblyTime.AddSeconds(1);
        }
        catch
        {
            return false;
        }
    }

    public static int Main(string[] args)
    {
        LogLine($"inicio args=[{string.Join(" | ", args)}] elevado={Environment.IsPrivilegedProcess}");
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            LogLine($"[erro] {ex}");
            Console.Error.WriteLine($"[erro] {ex.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string? pcapPath = null;
        string? sessionFile = null;
        string? bindInterface = null;
        string? outputPath = null;
        string? roomFilter = null;
        string? dumpPath = null;
        double? durationSeconds = null;
        bool json = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"Falta valor para {arg}");

            switch (arg)
            {
                case "--pcap":
                    pcapPath = Next();
                    break;
                case "--session-file":
                    sessionFile = Next();
                    break;
                case "--interface":
                    bindInterface = Next();
                    break;
                case "--out":
                    outputPath = Next();
                    break;
                case "--dump":
                    dumpPath = Next();
                    break;
                case "--room":
                    roomFilter = Next();
                    break;
                case "--duration":
                    durationSeconds = double.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--json":
                    json = true;
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
                default:
                    throw new ArgumentException($"Argumento desconhecido: {arg}");
            }
        }

        if (!string.IsNullOrEmpty(pcapPath))
            return ReplayPcap(pcapPath, roomFilter, json, outputPath);

        return RunLive(sessionFile, bindInterface, durationSeconds, json, outputPath, dumpPath);
    }

    private static int ReplayPcap(string pcapPath, string? roomFilter, bool json, string? outputPath)
    {
        IReadOnlyList<CapturedUdpPacket> packets = PcapNgReader.ReadUdpPackets(pcapPath);
        var parsers = new Dictionary<string, GameProtocolParser>(StringComparer.Ordinal); // server ip -> parser
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<ReplayRow>();

        foreach (CapturedUdpPacket packet in packets)
        {
            // Only server->client: game servers bind low ports (36xxx), clients use ephemeral 5xxxx.
            if (packet.SourcePort < 1024 || packet.SourcePort > 40000)
                continue;

            string key = $"{packet.Source}:{packet.SourcePort}>{packet.Destination}:{packet.DestinationPort}:{Convert.ToHexString(packet.Payload)}";
            if (!seen.Add(key))
                continue;

            string serverIp = packet.Source.ToString();
            if (!string.IsNullOrEmpty(roomFilter) && roomFilter != serverIp && roomFilter != $"udp-{serverIp}")
                continue;

            if (!parsers.TryGetValue(serverIp, out GameProtocolParser? parser))
            {
                parser = new GameProtocolParser();
                parser.SetSession($"udp-{serverIp}", serverIp);
                parsers.Add(serverIp, parser);
            }

            parser.FeedPacket(packet.Timestamp, serverIp, packet.SourcePort, packet.Destination.ToString(), packet.DestinationPort, packet.Payload);

            RosterState state = parser.GetRosterState();
            if (state.HasSnapshot || state.Players > 0)
                rows.Add(new ReplayRow(packet.Timestamp, serverIp, state.Players, state.SnapshotPlayers, state.JoinedSinceSnapshot, state.UniquePlayersSeen));
        }

        var perServer = new List<object>();
        foreach ((string serverIp, GameProtocolParser parser) in parsers.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            RosterState state = parser.GetRosterState();
            perServer.Add(new
            {
                server = serverIp,
                players = state.Players,
                snapshotPlayers = state.SnapshotPlayers,
                joinedSinceSnapshot = state.JoinedSinceSnapshot,
                uniquePlayersSeen = state.UniquePlayersSeen,
                hasSnapshot = state.HasSnapshot,
                updatedAt = state.UpdatedAt.ToLocalTime()
            });
        }

        var summary = new
        {
            pcap = pcapPath,
            packets = packets.Count,
            uniquePackets = seen.Count,
            servers = perServer
        };

        if (!string.IsNullOrEmpty(outputPath))
            File.WriteAllText(outputPath, JsonSerializer.Serialize(summary, JsonOptions));

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(summary, JsonOptions));
            return 0;
        }

        int lastPlayers = -1;
        string? lastServer = null;
        foreach (ReplayRow row in rows)
        {
            bool changed = row.ServerIp != lastServer || row.Players != lastPlayers;
            lastServer = row.ServerIp;
            lastPlayers = row.Players;
            if (!changed)
                continue;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{row.Timestamp.ToLocalTime():HH:mm:ss.fff} {row.ServerIp} players={row.Players} snapshot={row.SnapshotPlayers} +{row.JoinedSinceSnapshot} seen={row.UniquePlayersSeen}"));
        }
        foreach ((string serverIp, GameProtocolParser parser) in parsers.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            RosterState state = parser.GetRosterState();
            Console.WriteLine($"total {serverIp}: players={state.Players} snapshot={state.SnapshotPlayers} joined={state.JoinedSinceSnapshot} uniqueSeen={state.UniquePlayersSeen}");
        }
        return 0;
    }

    private static int RunLive(string? sessionFile, string? bindInterface, double? durationSeconds, bool json, string? outputPath, string? dumpPath = null)
    {
        var watcher = new SessionFileWatcher(sessionFile);
        if (!watcher.HasFile)
            throw new InvalidOperationException($"robrun_sessions.json nao encontrado em {watcher.FilePath}. Use --session-file <caminho>.");
        LogLine($"session-file ok: {watcher.FilePath}");

        var parser = new GameProtocolParser();
        var outputLock = new object();
        ActiveSession? active = null;
        var startedAt = DateTime.Now;

        void Print(RosterEvent ev)
        {
            string line = string.Create(CultureInfo.InvariantCulture,
                $"{ev.Kind} sala={parser.GetRosterState().RoomId} players={ev.Players} snapshot={ev.SnapshotPlayers} +{ev.JoinedSinceSnapshot} {ev.Detail}");
            if (json)
                Console.WriteLine(JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToLocalTime(), kind = ev.Kind, ev.Players, ev.SnapshotPlayers, ev.JoinedSinceSnapshot, ev.PlayerId, ev.Detail }));
            else
                Console.WriteLine($"{DateTime.UtcNow.ToLocalTime():HH:mm:ss} {line}");
            LogLine($"evento {line}");
            WriteState(outputPath, parser, outputLock);
        }

        parser.RosterChanged += ev =>
        {
            lock (outputLock)
                Print(ev);
        };

        using var sniffer = new RawPacketSniffer(bindInterface, packet =>
        {
            ActiveSession? session = Volatile.Read(ref active);
            if (session == null)
                return;

            string serverIp = session.Endpoint.Contains(':')
                ? session.Endpoint[..session.Endpoint.LastIndexOf(':')]
                : session.Endpoint;
            if (!string.Equals(packet.Source.ToString(), serverIp, StringComparison.Ordinal))
                return;

            DumpPacket(packet, dumpPath);
            parser.FeedPacket(packet.Timestamp, packet.Source.ToString(), packet.SourcePort, packet.Destination.ToString(), packet.DestinationPort, packet.Payload);
        });

        sniffer.Start();
        LogLine($"sniffer ok: {string.Join(", ", sniffer.LocalAddresses)}");
        Console.Error.WriteLine($"Capturando em: {string.Join(", ", sniffer.LocalAddresses)}");

        bool first = true;
        while (true)
        {
            try
            {
                ActiveSession? session = watcher.ReadCurrent();
                if (session == null)
                {
                    if (active != null)
                    {
                        active = null;
                        parser.ResetSession();
                        LogLine("sessao encerrada");
                        if (!json)
                            Console.WriteLine($"{DateTime.UtcNow.ToLocalTime():HH:mm:ss} sessao encerrada");
                    }
                }
                else if (first || active == null || active.RoomId != session.RoomId || active.Endpoint != session.Endpoint)
                {
                    first = false;
                    active = session;
                    string serverIp = session.Endpoint.Contains(':')
                        ? session.Endpoint[..session.Endpoint.LastIndexOf(':')]
                        : session.Endpoint;
                    parser.SetSession(session.RoomId, serverIp);
                    LogLine($"sala={session.RoomId} endpoint={session.Endpoint}");
                    if (!json)
                        Console.WriteLine($"{DateTime.UtcNow.ToLocalTime():HH:mm:ss} sala={session.RoomId} endpoint={session.Endpoint} nodo={session.NodeName}");
                    WriteState(outputPath, parser, outputLock);
                }

                WriteState(outputPath, parser, outputLock);

                if (SelfUpdateDetected())
                {
                    LogLine("update detectado; saindo para respawn");
                    break;
                }

                if (durationSeconds.HasValue && (DateTime.Now - startedAt).TotalSeconds >= durationSeconds.Value)
                    break;

                Thread.Sleep(500);
            }
            catch (Exception ex)
            {
                LogLine($"[loop erro] {ex}");
                Thread.Sleep(1000);
            }
        }

        return 0;
    }

    private static FileStream? _dumpStream;
    private static string? _dumpPath;
    private static readonly object DumpLock = new();

    private static void DumpPacket(CapturedUdpPacket packet, string? dumpPath)
    {
        if (string.IsNullOrEmpty(dumpPath))
            return;

        lock (DumpLock)
        {
            try
            {
                if (_dumpStream == null || _dumpPath != dumpPath)
                {
                    _dumpStream?.Dispose();
                    _dumpStream = new FileStream(dumpPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    _dumpPath = dumpPath;
                }

                Span<byte> header = stackalloc byte[16];
                long ticks = packet.Timestamp.Ticks;
                BitConverter.TryWriteBytes(header.Slice(0, 8), ticks);
                BitConverter.TryWriteBytes(header.Slice(8, 4), packet.SourcePort);
                BitConverter.TryWriteBytes(header.Slice(12, 4), packet.Payload.Length);
                _dumpStream.Write(header);
                _dumpStream.Write(packet.Payload);
                _dumpStream.Flush(flushToDisk: false);
            }
            catch
            {
                // dump best-effort
            }
        }
    }

    private static void WriteState(string? outputPath, GameProtocolParser parser, object outputLock)
    {
        if (string.IsNullOrEmpty(outputPath))
            return;

        RosterState state = parser.GetRosterState();
        lock (outputLock)
        {
            try
            {
                File.WriteAllText(outputPath, JsonSerializer.Serialize(state, JsonOptions));
            }
            catch (IOException)
            {
                // Best effort: another process may be reading the file.
            }
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Uso:
              RobRunHelper [--session-file <robrun_sessions.json>] [--interface <ip-local>] [--out <estado.json>] [--json]
              RobRunHelper --pcap <captura.pcapng> [--room <roomId>] [--out <resumo.json>] [--json]

            Modo padrao: le a sala ativa do robrun_sessions.json, captura pacotes UDP
            servidor->cliente com socket bruto (exige elevacao/admin) e imprime a
            contagem de jogadores quando o snapshot inicial ou um join chega.

            Modo --pcap: remonta os pacotes de uma captura pktmon salva e resume a
            contagem de jogadores.
            """);
    }

    private sealed record ReplayRow(DateTime Timestamp, string ServerIp, int Players, int SnapshotPlayers, int JoinedSinceSnapshot, int UniquePlayersSeen);
}

