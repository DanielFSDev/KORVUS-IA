using System.Text;

namespace RobRunHelper;

public sealed class GameProtocolParser
{
    private readonly object _sync = new();
    private readonly PlayerRoster _roster = new();
    private readonly Dictionary<FragmentKey, FragmentAssembly> _assemblies = new();
    private DateTime _lastCleanup = DateTime.MinValue;

    public event Action<RosterEvent>? RosterChanged;

    public RosterState GetRosterState() => _roster.GetState();

    public void SetSession(string roomId, string serverIp)
    {
        lock (_sync)
        {
            if (_roster.SetIdentity(roomId, serverIp))
                _assemblies.Clear();
        }
    }

    public void ResetSession()
    {
        lock (_sync)
        {
            _roster.Clear();
            _assemblies.Clear();
        }
    }

    public void FeedPacket(DateTime timestamp, string sourceIp, int sourcePort, string destinationIp, int destinationPort, ReadOnlySpan<byte> payload)
    {
        RosterEvent? rosterEvent = null;

        lock (_sync)
        {
            CleanupExpired(timestamp);

            if (TryReadFragmentHeader(payload, out FragmentHeader header))
            {
                EnsureEndpoint(sourceIp);

                var key = new FragmentKey(
                    sourceIp,
                    sourcePort,
                    destinationIp,
                    destinationPort,
                    header.Type,
                    header.Ack,
                    header.Channel,
                    header.Total);

                if (!_assemblies.TryGetValue(key, out FragmentAssembly? assembly))
                {
                    assembly = new FragmentAssembly(header.Total, header.Index);
                    _assemblies.Add(key, assembly);
                }

                assembly.LastUpdate = timestamp;
                assembly.Add(header.Offset, payload.Slice(32, header.PayloadLength));

                if (assembly.Complete)
                {
                    byte[] message = assembly.Data;
                    _assemblies.Remove(key);
                    List<string> ids = ExtractEosIds(message);
                    Program.LogLine($"frag completa type={header.Type:X4} total={header.Total} ids={ids.Count}");
                    // Only full roster messages (>=2 IDs) count as the room population.
                    // Single-ID / name records are per-player updates and are not joins.
                    if (ids.Count >= 2)
                        rosterEvent = _roster.ApplySnapshot(ids, timestamp);
                }
            }
            else
            {
                if (!LooksLikeMessageHeader(payload) || payload[1] != 0x00)
                    return;

                List<string> ids = ExtractEosIds(payload);
                if (ids.Count == 0)
                    return;

                // Single-ID messages are per-player presence updates, not joins.
                // Counting them inflated the roster (e.g. 31 instead of 20).
                Program.LogLine($"msg unica ids={ids.Count} (presenca - ignorado)");
                return;
            }
        }

        if (rosterEvent != null)
            RosterChanged?.Invoke(rosterEvent);
    }

    public static bool LooksLikeServerGamePayload(ReadOnlySpan<byte> payload)
    {
        if (TryReadFragmentHeader(payload, out _))
            return true;

        if (payload.Length < 34 || !LooksLikeMessageHeader(payload) || payload[1] != 0x00)
            return false;

        return ExtractEosIds(payload).Count > 0;
    }

    private void EnsureEndpoint(string sourceIp)
    {
        RosterState state = _roster.GetState();
        if (state.Endpoint == sourceIp)
            return;

        _roster.SetIdentity(state.RoomId, sourceIp);
        _assemblies.Clear();
    }

    private void CleanupExpired(DateTime timestamp)
    {
        if ((timestamp - _lastCleanup).TotalSeconds < 1)
            return;

        _lastCleanup = timestamp;
        List<FragmentKey>? expired = null;

        foreach (KeyValuePair<FragmentKey, FragmentAssembly> pair in _assemblies)
        {
            if ((timestamp - pair.Value.LastUpdate).TotalSeconds > 15)
            {
                expired ??= new List<FragmentKey>();
                expired.Add(pair.Key);
            }
        }

        if (expired == null)
            return;

        foreach (FragmentKey key in expired)
            _assemblies.Remove(key);
    }

    private static bool LooksLikeMessageHeader(ReadOnlySpan<byte> payload)
        => HasPlayerRecordMarker(payload);

    /// <summary>
    /// Small per-player messages carry the marker 0x49 0x01 at offset 6 (ex.: "20 00 .. .. .. .. 49 01 00 00 ..").
    /// The roster snapshot itself is fragmented and identified by 0x88 0x00 0x00 at offset 8.
    /// </summary>
    private static bool HasPlayerRecordMarker(ReadOnlySpan<byte> payload)
        => payload.Length >= 8 && payload[6] == 0x49 && payload[7] == 0x01;

    private static bool TryReadFragmentHeader(ReadOnlySpan<byte> payload, out FragmentHeader header)
    {
        header = default;

        // First byte varies by message flags (0x80/0x90/0xA0/0xB0 observed); the reliable
        // signature is byte1 == 0x00 plus 0x88 0x00 0x00 at offset 8.
        if (payload.Length < 32 || payload[1] != 0x00)
            return false;

        if (payload[8] != 0x88 || payload[9] != 0x00 || payload[10] != 0x00)
            return false;

        int payloadLength = ReadUInt16BigEndian(payload, 14);
        int total = ReadInt32BigEndian(payload, 24);
        int index = ReadInt32BigEndian(payload, 20);
        int offset = ReadInt32BigEndian(payload, 28);

        if (payloadLength <= 0 || total <= 0 || total > 1_000_000)
            return false;
        if (offset < 0 || offset > total || payloadLength > total - offset)
            return false;
        if (32 + payloadLength > payload.Length)
            return false;

        int type = ReadUInt16BigEndian(payload, 2);
        int ack = ReadUInt16BigEndian(payload, 12);
        int channel = ReadInt32BigEndian(payload, 16);

        header = new FragmentHeader(type, ack, channel, index, total, offset, payloadLength);
        return true;
    }

    private static List<string> ExtractEosIds(ReadOnlySpan<byte> payload)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i <= payload.Length - 32; i++)
        {
            if (payload[i] != (byte)'0' ||
                payload[i + 1] != (byte)'0' ||
                payload[i + 2] != (byte)'0' ||
                payload[i + 3] != (byte)'2')
                continue;

            bool valid = true;
            for (int j = 4; j < 32; j++)
            {
                byte c = payload[i + j];
                if (!((c >= (byte)'0' && c <= (byte)'9') || (c >= (byte)'a' && c <= (byte)'f')))
                {
                    valid = false;
                    break;
                }
            }

            if (!valid)
                continue;

            string id = Encoding.ASCII.GetString(payload.Slice(i, 32));
            if (seen.Add(id))
                ids.Add(id);
            i += 31;
        }

        return ids;
    }

    private static int ReadUInt16BigEndian(ReadOnlySpan<byte> data, int offset)
        => (data[offset] << 8) | data[offset + 1];

    private static int ReadInt32BigEndian(ReadOnlySpan<byte> data, int offset)
        => (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private readonly record struct FragmentHeader(
        int Type,
        int Ack,
        int Channel,
        int Index,
        int Total,
        int Offset,
        int PayloadLength);

    private readonly record struct FragmentKey(
        string SourceIp,
        int SourcePort,
        string DestinationIp,
        int DestinationPort,
        int Type,
        int Ack,
        int Channel,
        int Total);

    private sealed class FragmentAssembly
    {
        private readonly bool[] _filled;

        public FragmentAssembly(int total, int index)
        {
            Data = new byte[total];
            _filled = new bool[total];
            LastIndex = index;
        }

        public byte[] Data { get; }
        public int FilledCount { get; private set; }
        public int LastIndex { get; set; }
        public DateTime LastUpdate { get; set; }
        public bool Complete => FilledCount >= Data.Length;

        public void Add(int offset, ReadOnlySpan<byte> chunk)
        {
            for (int i = 0; i < chunk.Length; i++)
            {
                int position = offset + i;
                if (position < 0 || position >= Data.Length)
                    break;

                Data[position] = chunk[i];
                if (!_filled[position])
                {
                    _filled[position] = true;
                    FilledCount++;
                }
            }
        }
    }
}
