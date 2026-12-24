using System.Text.Json;

namespace RobRunHelper;

public sealed record ActiveSession(string RoomId, string Endpoint, string NodeName);

public sealed class SessionFileWatcher
{
    public string? FilePath { get; }

    public SessionFileWatcher(string? explicitPath)
    {
        FilePath = string.IsNullOrWhiteSpace(explicitPath) ? FindDefaultPath() : Path.GetFullPath(explicitPath);
    }

    public bool HasFile => !string.IsNullOrEmpty(FilePath) && File.Exists(FilePath);

    public ActiveSession? ReadCurrent()
    {
        if (!HasFile)
            return null;

        try
        {
            using var stream = new FileStream(FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                if (element.TryGetProperty("LeftAt", out JsonElement leftAt) && leftAt.ValueKind == JsonValueKind.String)
                    continue;

                string roomId = ReadString(element, "RoomId");
                string endpoint = ReadString(element, "Endpoint");
                string nodeName = ReadString(element, "NodeName");
                if (string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(endpoint))
                    continue;

                return new ActiveSession(roomId, endpoint, nodeName);
            }
        }
        catch
        {
            // Korvus can rewrite the file at any moment; retry on next tick.
        }

        return null;
    }

    private static string ReadString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string? FindDefaultPath()
    {
        var roots = new List<string>
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory
        };

        foreach (string root in roots)
        {
            string? directory = root;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(directory); depth++)
            {
                string[] candidates =
                {
                    Path.Combine(directory, "src", "Korvus", "bin", "Release", "net8.0-windows", "bin", "robrun_sessions.json"),
                    Path.Combine(directory, "src", "Korvus", "bin", "Release", "net8.0-windows", "robrun_sessions.json"),
                    Path.Combine(directory, "robrun_sessions.json"),
                    Path.Combine(directory, "bin", "robrun_sessions.json")
                };

                foreach (string candidate in candidates)
                {
                    if (File.Exists(candidate))
                        return candidate;
                }

                DirectoryInfo? parent = Directory.GetParent(directory);
                directory = parent?.FullName;
            }
        }

        return null;
    }
}
