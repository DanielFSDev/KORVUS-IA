using Korvus.Other;
using Newtonsoft.Json;
using Other;
using System.Collections.Concurrent;
using System.IO;

namespace Class
{
    internal class SaveDictionary
    {
        private static readonly ConcurrentDictionary<string, byte> UnreadPaths = new(StringComparer.OrdinalIgnoreCase);

        private static string ResolveAppPath(string path) =>
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);

        public static void EnsureDirectoriesExist()
        {
            var requiredDirectories = new[]
            {
                "bin",
                "bin\\configs",
                "bin\\labels",
                "bin\\models",
                "bin\\models\\casino",
                "bin\\casino"
            };

            foreach (var dir in requiredDirectories)
            {
                string fullDir = ResolveAppPath(dir);
                if (!Directory.Exists(fullDir))
                {
                    try
                    {
                        Directory.CreateDirectory(fullDir);
                    }
                    catch (Exception ex)
                    {
                        LogManager.Log(LogManager.LogLevel.Error, $"Failed to create directory {fullDir}: {ex.Message}", true);
                    }
                }
            }
        }
        public static bool WriteJSON(IDictionary<string, dynamic> dictionary, string path = "bin\\configs\\Default.cfg", string SuggestedModel = "", string ExtraStrings = "")
        {
            try
            {
                string resolvedPath = ResolveAppPath(path);

                // Este arquivo não pôde ser lido antes: guarda uma cópia, porque a gravação vai substituí-lo.
                if (UnreadPaths.ContainsKey(resolvedPath) && File.Exists(resolvedPath))
                {
                    if (SafeJsonFile.Preserve(resolvedPath) == null)
                    {
                        LogManager.Log(LogManager.LogLevel.Warning, $"Skipped writing {path}: the existing file is still unreadable.");
                        return false;
                    }
                }

                var SavedJSONSettings = new Dictionary<string, dynamic>();
                foreach (var kvp in dictionary)
                {
                    SavedJSONSettings[kvp.Key] = kvp.Value;
                }
                if (!string.IsNullOrEmpty(SuggestedModel) && SavedJSONSettings.ContainsKey("Suggested Model"))
                {
                    SavedJSONSettings["Suggested Model"] = SuggestedModel + ".onnx" + ExtraStrings;
                }

                SafeJsonFile.WriteAtomic(resolvedPath, JsonConvert.SerializeObject(SavedJSONSettings, Formatting.Indented));
                UnreadPaths.TryRemove(resolvedPath, out _);
                return true;
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Error writing JSON ({path}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Carrega o arquivo no dicionário. Se ele estiver com erro ou em uso, mantém os valores atuais,
        /// não altera o arquivo e retorna false.
        /// </summary>
        public static bool LoadJSON(IDictionary<string, dynamic> dictionary, string path = "bin\\configs\\Default.cfg", bool strict = true)
        {
            string resolvedPath = ResolveAppPath(path);
            JsonReadStatus status = SafeJsonFile.TryRead(resolvedPath, out Dictionary<string, dynamic>? configuration, attempts: 4);

            switch (status)
            {
                case JsonReadStatus.Missing:
                    return WriteJSON(dictionary, resolvedPath);

                case JsonReadStatus.Corrupt:
                    LogManager.Log(LogManager.LogLevel.Error, $"Invalid JSON in {path}; keeping current values.");
                    return false;

                case JsonReadStatus.Unavailable:
                    UnreadPaths[resolvedPath] = 0;
                    LogManager.Log(LogManager.LogLevel.Error, $"Could not read {path}; keeping current values.");
                    return false;
            }

            UnreadPaths.TryRemove(resolvedPath, out _);

            foreach (var (key, value) in configuration!)
            {
                if (dictionary.ContainsKey(key) || !strict)
                {
                    dictionary[key] = value;
                }
            }

            return true;
        }

        private static readonly HashSet<string> ReservedFileNames = new(
            new[] { "CON", "PRN", "AUX", "NUL" }
                .Concat(Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })),
            StringComparer.OrdinalIgnoreCase);

        /// <summary>Indica se o texto pode ser usado como nome de um arquivo .cfg no Windows.</summary>
        internal static bool IsValidConfigName(string? name) =>
            !string.IsNullOrWhiteSpace(name) &&
            name.Length <= 100 &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !ReservedFileNames.Contains(name.Split('.')[0].Trim());
    }
}
