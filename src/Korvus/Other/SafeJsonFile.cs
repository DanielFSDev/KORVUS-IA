using Newtonsoft.Json;
using System.Collections.Concurrent;
using System.IO;
using System.Text;

namespace Korvus.Other
{
    internal enum JsonReadStatus
    {
        /// <summary>O arquivo não existe ou está vazio.</summary>
        Missing,
        Loaded,
        /// <summary>O conteúdo não é JSON válido; o original foi copiado para um .bak.</summary>
        Corrupt,
        /// <summary>O arquivo existe, mas não pôde ser lido agora (em uso ou sem permissão).</summary>
        Unavailable
    }

    /// <summary>
    /// Leitura e gravação de JSON sem perda de dados: grava em arquivo temporário e troca no final,
    /// e nunca descarta um arquivo ilegível sem antes guardar uma cópia.
    /// </summary>
    internal static class SafeJsonFile
    {
        private const int RetryDelayMs = 40;
        internal const int MaxPreserveAttempts = 50;
        private static readonly ConcurrentQueue<string> PendingWarnings = new();
        private static readonly ConcurrentDictionary<string, object> PathWriteLocks = new(StringComparer.OrdinalIgnoreCase);

        public static JsonReadStatus TryRead<T>(string path, out T? value, int attempts = 1) where T : class
        {
            JsonReadStatus status = ReadOnce(path, out value);

            // Outro programa pode estar no meio da gravação: tenta de novo antes de concluir que há erro.
            for (int attempt = 1; attempt < attempts && status is JsonReadStatus.Corrupt or JsonReadStatus.Unavailable; attempt++)
            {
                Thread.Sleep(RetryDelayMs);
                status = ReadOnce(path, out value);
            }

            if (status == JsonReadStatus.Corrupt)
            {
                string? backup = Preserve(path);
                PendingWarnings.Enqueue(backup == null
                    ? $"O arquivo {Path.GetFileName(path)} está com erro e não foi carregado."
                    : $"O arquivo {Path.GetFileName(path)} está com erro e não foi carregado. Cópia guardada em {Path.GetFileName(backup)}.");
            }

            return status;
        }

        private static JsonReadStatus ReadOnce<T>(string path, out T? value) where T : class
        {
            value = null;
            try
            {
                if (!File.Exists(path))
                    return JsonReadStatus.Missing;

                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return JsonReadStatus.Missing;

                value = JsonConvert.DeserializeObject<T>(json);
                return value == null ? JsonReadStatus.Missing : JsonReadStatus.Loaded;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return JsonReadStatus.Missing;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return JsonReadStatus.Unavailable;
            }
            catch
            {
                return JsonReadStatus.Corrupt;
            }
        }

        /// <summary>Copia o arquivo para o primeiro .bak livre. Reaproveita um .bak com o mesmo conteúdo.</summary>
        public static string? Preserve(string path)
        {
            try
            {
                byte[] original = File.ReadAllBytes(path);
                for (int i = 1; i <= MaxPreserveAttempts; i++)
                {
                    string candidate = i == 1 ? path + ".bak" : $"{path}.{i}.bak";
                    if (!File.Exists(candidate))
                    {
                        try
                        {
                            File.WriteAllBytes(candidate, original);
                            return candidate;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }
                    }

                    try
                    {
                        if (File.ReadAllBytes(candidate).AsSpan().SequenceEqual(original))
                            return candidate;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Grava em um temporário e troca pelo definitivo, para nunca deixar o arquivo pela metade.
        /// Lança exceção se não conseguir gravar.
        /// </summary>
        public static void WriteAtomic(string path, string json, bool flushToDisk = false)
        {
            string fullPath = Path.GetFullPath(path);
            object gate = PathWriteLocks.GetOrAdd(fullPath, static _ => new object());

            lock (gate)
            {
                string? directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(Encoding.UTF8.GetBytes(json));
                        stream.Flush(flushToDisk);
                    }

                    File.Move(tempPath, fullPath, overwrite: true);
                }
                catch
                {
                    try { File.Delete(tempPath); } catch { }
                    throw;
                }
            }
        }

        /// <summary>Avisos de arquivos com erro, para mostrar quando a janela principal já estiver pronta.</summary>
        public static IReadOnlyList<string> TakePendingWarnings()
        {
            var warnings = new List<string>();
            while (PendingWarnings.TryDequeue(out string? warning))
            {
                if (!warnings.Contains(warning))
                    warnings.Add(warning);
            }
            return warnings;
        }
    }
}
