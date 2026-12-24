namespace RobRunHelper;

public sealed record RosterState(
    string RoomId,
    string Endpoint,
    int Players,
    int SnapshotPlayers,
    int JoinedSinceSnapshot,
    int UniquePlayersSeen,
    bool HasSnapshot,
    DateTime UpdatedAt);

public sealed record RosterEvent(string Kind, int Players, int SnapshotPlayers, int JoinedSinceSnapshot, string PlayerId, string Detail);

public sealed class PlayerRoster
{
    private readonly object _sync = new();
    private readonly HashSet<string> _snapshotIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _joinedSet = new(StringComparer.Ordinal);
    private readonly List<string> _joined = new();
    private readonly HashSet<string> _allSeen = new(StringComparer.Ordinal);
    private string _roomId = "";
    private string _endpoint = "";
    private DateTime _updatedAt = DateTime.MinValue;
    private bool _hasSnapshot;

    public bool SetIdentity(string roomId, string endpoint)
    {
        lock (_sync)
        {
            if (_roomId == roomId && _endpoint == endpoint)
                return false;

            _roomId = roomId;
            _endpoint = endpoint;
            ClearUnlocked();
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            ClearUnlocked();
            _updatedAt = DateTime.MinValue;
        }
    }

    public RosterState GetState()
    {
        lock (_sync)
        {
            int players = _hasSnapshot ? _snapshotIds.Count + _joined.Count : _allSeen.Count;
            return new RosterState(
                _roomId,
                _endpoint,
                players,
                _snapshotIds.Count,
                _joined.Count,
                _allSeen.Count,
                _hasSnapshot,
                _updatedAt);
        }
    }

    public RosterEvent? ApplySnapshot(IEnumerable<string> ids, DateTime timestamp)
    {
        lock (_sync)
        {
            List<string> distinct = ids
                .Where(static id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (distinct.Count == 0)
                return null;

            _snapshotIds.Clear();
            _joined.Clear();
            _joinedSet.Clear();

            foreach (string id in distinct)
            {
                _snapshotIds.Add(id);
                _allSeen.Add(id);
            }

            _hasSnapshot = true;
            _updatedAt = timestamp;
            int players = _snapshotIds.Count + _joined.Count;
            return new RosterEvent("snapshot", players, _snapshotIds.Count, _joined.Count, "", $"{distinct.Count} jogadores no snapshot");
        }
    }

    public RosterEvent? ApplyJoin(IEnumerable<string> ids, DateTime timestamp)
    {
        lock (_sync)
        {
            List<string> distinct = ids
                .Where(static id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (distinct.Count == 0)
                return null;

            var added = new List<string>();
            foreach (string id in distinct)
            {
                bool wasSeen = _allSeen.Contains(id);
                _allSeen.Add(id);

                if (_hasSnapshot)
                {
                    if (!_snapshotIds.Contains(id) && _joinedSet.Add(id))
                    {
                        _joined.Add(id);
                        added.Add(id);
                    }
                }
                else if (!wasSeen)
                {
                    added.Add(id);
                }
            }

            if (added.Count == 0)
                return null;

            _updatedAt = timestamp;
            int players = _hasSnapshot ? _snapshotIds.Count + _joined.Count : _allSeen.Count;
            string playerId = added.Count == 1 ? added[0] : "";
            string detail = added.Count == 1
                ? $"entrou {ShortId(added[0])}"
                : $"entraram {added.Count}: {string.Join(", ", added.Select(ShortId))}";
            return new RosterEvent("join", players, _snapshotIds.Count, _joined.Count, playerId, detail);
        }
    }

    private void ClearUnlocked()
    {
        _snapshotIds.Clear();
        _joined.Clear();
        _joinedSet.Clear();
        _allSeen.Clear();
        _hasSnapshot = false;
    }

    private static string ShortId(string id) => id.Length <= 8 ? id : id[^8..];
}
