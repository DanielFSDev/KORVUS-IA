using Korvus.Other;
using Newtonsoft.Json;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace Korvus.AILogic
{
    /// <summary>
    /// Perceptual 64-bit difference hash (dHash 9x8) + FIFO disk quota manager for dataset collection (#57, #58).
    /// </summary>
    internal static class TrainingCaptureHelper
    {
        private const int HashWidth = 9;
        private const int HashHeight = 8;

        public static unsafe ulong ComputeDHash64(Bitmap bitmap)
        {
            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
                return 0UL;

            int w = bitmap.Width;
            int h = bitmap.Height;
            var rect = new Rectangle(0, 0, w, h);
            BitmapData? bd = null;
            try
            {
                bd = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                byte* scan = (byte*)bd.Scan0;
                int stride = bd.Stride;

                Span<int> luma = stackalloc int[HashWidth * HashHeight];
                for (int gy = 0; gy < HashHeight; gy++)
                {
                    int sy = Math.Clamp((int)((gy + 0.5) * h / HashHeight), 0, h - 1);
                    byte* row = scan + (long)sy * stride;
                    int rowOffset = gy * HashWidth;
                    for (int gx = 0; gx < HashWidth; gx++)
                    {
                        int sx = Math.Clamp((int)((gx + 0.5) * w / HashWidth), 0, w - 1);
                        byte* p = row + sx * 3;
                        // Rec. 601 integer luma (BGR order in Format24bppRgb)
                        luma[rowOffset + gx] = (p[2] * 77 + p[1] * 150 + p[0] * 29) >> 8;
                    }
                }

                return BuildHashFromGrid(luma);
            }
            catch
            {
                return 0UL;
            }
            finally
            {
                if (bd != null)
                {
                    try { bitmap.UnlockBits(bd); } catch { }
                }
            }
        }

        public static ulong ComputeDHash64FromChw(float[]? chwRgb, int imageSize)
        {
            if (chwRgb == null || imageSize < HashWidth)
                return 0UL;

            int plane = imageSize * imageSize;
            if (chwRgb.Length < plane * 3)
                return 0UL;

            Span<int> luma = stackalloc int[HashWidth * HashHeight];
            for (int gy = 0; gy < HashHeight; gy++)
            {
                int sy = Math.Clamp((int)((gy + 0.5) * imageSize / HashHeight), 0, imageSize - 1);
                int srcRow = sy * imageSize;
                int dstRow = gy * HashWidth;
                for (int gx = 0; gx < HashWidth; gx++)
                {
                    int sx = Math.Clamp((int)((gx + 0.5) * imageSize / HashWidth), 0, imageSize - 1);
                    int idx = srcRow + sx;
                    float y = (chwRgb[idx] * 0.299f) + (chwRgb[plane + idx] * 0.587f) + (chwRgb[plane * 2 + idx] * 0.114f);
                    luma[dstRow + gx] = Math.Clamp((int)MathF.Round(y * 255f), 0, 255);
                }
            }

            return BuildHashFromGrid(luma);
        }

        private static ulong BuildHashFromGrid(ReadOnlySpan<int> luma)
        {
            ulong hash = 0UL;
            int bit = 0;
            for (int y = 0; y < HashHeight; y++)
            {
                int row = y * HashWidth;
                for (int x = 0; x < HashHeight; x++)
                {
                    if (luma[row + x] > luma[row + x + 1])
                    {
                        hash |= 1UL << bit;
                    }
                    bit++;
                }
            }
            return hash;
        }

        public static int HammingDistance(ulong a, ulong b) =>
            BitOperations.PopCount(a ^ b);

        public static bool IsNearDuplicate(ulong candidateHash, IEnumerable<ulong> recentHashes, int maxHammingDistance = 6)
        {
            if (maxHammingDistance < 0)
                return false;

            foreach (ulong existing in recentHashes)
            {
                if (HammingDistance(candidateHash, existing) <= maxHammingDistance)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Enforces a FIFO disk quota across capture directories, deleting the oldest images (and their paired .txt labels)
        /// until total size is at or below maxMegabytes. Returns the number of image files removed.
        /// </summary>
        public static int EnforceDiskQuota(IReadOnlyList<(string ImageDir, string? LabelDir)> folders, double maxMegabytes)
        {
            if (maxMegabytes <= 0.0 || folders == null || folders.Count == 0)
                return 0;

            long maxBytes = (long)(maxMegabytes * 1024.0 * 1024.0);
            var entries = new List<(FileInfo Image, string? PairedTxt, long TotalBytes)>();
            long totalBytes = 0;

            foreach (var (imageDir, labelDir) in folders)
            {
                if (string.IsNullOrWhiteSpace(imageDir) || !Directory.Exists(imageDir))
                    continue;

                try
                {
                    foreach (string path in Directory.EnumerateFiles(imageDir))
                    {
                        string ext = Path.GetExtension(path);
                        if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                            !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                            !ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var fi = new FileInfo(path);
                        long size = fi.Length;
                        string? pairedTxt = null;
                        string stem = Path.GetFileNameWithoutExtension(path);

                        string candidateSameDir = Path.Combine(imageDir, stem + ".txt");
                        if (File.Exists(candidateSameDir))
                        {
                            pairedTxt = candidateSameDir;
                            size += new FileInfo(candidateSameDir).Length;
                        }
                        else if (!string.IsNullOrWhiteSpace(labelDir))
                        {
                            string candidateLabelDir = Path.Combine(labelDir, stem + ".txt");
                            if (File.Exists(candidateLabelDir))
                            {
                                pairedTxt = candidateLabelDir;
                                size += new FileInfo(candidateLabelDir).Length;
                            }
                        }

                        totalBytes += size;
                        entries.Add((fi, pairedTxt, size));
                    }
                }
                catch
                {
                }
            }

            if (totalBytes <= maxBytes)
                return 0;

            entries.Sort((a, b) => a.Image.LastWriteTimeUtc.CompareTo(b.Image.LastWriteTimeUtc));

            int removed = 0;
            for (int i = 0; i < entries.Count && totalBytes > maxBytes; i++)
            {
                var (img, txt, entryBytes) = entries[i];
                try
                {
                    if (img.Exists)
                        img.Delete();
                    if (txt != null && File.Exists(txt))
                        File.Delete(txt);

                    totalBytes -= entryBytes;
                    removed++;
                }
                catch
                {
                }
            }

            return removed;
        }
    }

    internal sealed class ModelRedReticleMissStats
    {
        public string ModelName { get; set; } = "";
        public long RedReticleFrames { get; set; }
        public long RedReticleWithYoloBox { get; set; }
        public long RedReticleMissFrames { get; set; }
        public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;

        [JsonIgnore]
        public double MissRatePercent =>
            RedReticleFrames > 0 ? (RedReticleMissFrames * 100.0) / RedReticleFrames : 0.0;

        [JsonIgnore]
        public double DetectionRateOnRedPercent =>
            RedReticleFrames > 0 ? (RedReticleWithYoloBox * 100.0) / RedReticleFrames : 0.0;
    }

    /// <summary>
    /// Tracks real-world "Red Reticle without YOLO box" miss rate per ONNX model (#54).
    /// </summary>
    internal sealed class RedReticleMissTracker
    {
        private readonly object _lock = new();
        private readonly string _filePath;
        private readonly Dictionary<string, ModelRedReticleMissStats> _stats = new(StringComparer.OrdinalIgnoreCase);
        private bool _loaded;
        private bool _dirty;
        private DateTime _lastFlushUtc = DateTime.MinValue;

        public static RedReticleMissTracker Shared { get; } = new(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "robrun_model_miss_stats.json"));

        internal RedReticleMissTracker(string filePath)
        {
            _filePath = filePath;
        }

        public void RecordRedReticleFrame(string modelName, bool hadYoloDetection)
        {
            if (string.IsNullOrWhiteSpace(modelName))
                return;

            lock (_lock)
            {
                EnsureLoadedLocked();
                if (!_stats.TryGetValue(modelName, out var entry))
                {
                    entry = new ModelRedReticleMissStats { ModelName = modelName };
                    _stats[modelName] = entry;
                }

                entry.RedReticleFrames++;
                if (hadYoloDetection)
                    entry.RedReticleWithYoloBox++;
                else
                    entry.RedReticleMissFrames++;

                entry.LastUpdatedUtc = DateTime.UtcNow;
                _dirty = true;

                if ((DateTime.UtcNow - _lastFlushUtc).TotalSeconds >= 15.0)
                {
                    FlushLocked();
                }
            }
        }

        public ModelRedReticleMissStats? GetStats(string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName))
                return null;

            lock (_lock)
            {
                EnsureLoadedLocked();
                if (!_stats.TryGetValue(modelName, out var entry))
                    return null;

                return new ModelRedReticleMissStats
                {
                    ModelName = entry.ModelName,
                    RedReticleFrames = entry.RedReticleFrames,
                    RedReticleWithYoloBox = entry.RedReticleWithYoloBox,
                    RedReticleMissFrames = entry.RedReticleMissFrames,
                    LastUpdatedUtc = entry.LastUpdatedUtc
                };
            }
        }

        public IReadOnlyList<ModelRedReticleMissStats> GetAllStats()
        {
            lock (_lock)
            {
                EnsureLoadedLocked();
                return _stats.Values
                    .OrderByDescending(s => s.RedReticleFrames)
                    .Select(s => new ModelRedReticleMissStats
                    {
                        ModelName = s.ModelName,
                        RedReticleFrames = s.RedReticleFrames,
                        RedReticleWithYoloBox = s.RedReticleWithYoloBox,
                        RedReticleMissFrames = s.RedReticleMissFrames,
                        LastUpdatedUtc = s.LastUpdatedUtc
                    })
                    .ToList();
            }
        }

        public string FormatReport()
        {
            var all = GetAllStats();
            if (all.Count == 0)
                return "Nenhum frame com mira vermelha registrado ainda. Jogue com um modelo ONNX carregado para coletar estatísticas reais.";

            var sb = new StringBuilder();
            sb.AppendLine("Taxa de Falha na Mira Vermelha (sem caixa YOLO) por Modelo");
            sb.AppendLine(new string('─', 56));
            foreach (var s in all)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"• {s.ModelName}: {s.MissRatePercent:F1}% falha ({s.RedReticleMissFrames}/{s.RedReticleFrames} frames) | Acerto YOLO: {s.DetectionRateOnRedPercent:F1}%"));
            }
            return sb.ToString().TrimEnd();
        }

        public void ResetAll()
        {
            lock (_lock)
            {
                _loaded = true;
                _stats.Clear();
                _dirty = true;
                FlushLocked();
            }
        }

        public void Flush()
        {
            lock (_lock)
            {
                if (_dirty)
                    FlushLocked();
            }
        }

        private void EnsureLoadedLocked()
        {
            if (_loaded) return;
            JsonReadStatus status = SafeJsonFile.TryRead(_filePath, out List<ModelRedReticleMissStats>? loaded);
            if (status == JsonReadStatus.Unavailable)
                return;

            _loaded = true;
            if (loaded != null)
            {
                foreach (var item in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(item?.ModelName))
                        _stats[item.ModelName] = item;
                }
            }
        }

        private void FlushLocked()
        {
            if (!_loaded || !_dirty) return;
            try
            {
                SafeJsonFile.WriteAtomic(_filePath, JsonConvert.SerializeObject(_stats.Values.ToList(), Formatting.Indented));
                _dirty = false;
                _lastFlushUtc = DateTime.UtcNow;
            }
            catch
            {
            }
        }
    }
}
