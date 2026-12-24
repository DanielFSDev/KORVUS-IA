using AILogic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Newtonsoft.Json.Linq;

namespace Korvus.AILogic
{
    internal sealed record ModelAbResult(
        string ModelName,
        int InputSize,
        int FramesTested,
        int FramesWithDetection,
        int TotalDetections,
        double AverageTopConfidence,
        double AverageInferenceMs,
        string EngineUsed,
        string? Error = null)
    {
        public double DetectionRatePercent =>
            FramesTested > 0 ? (FramesWithDetection * 100.0) / FramesTested : 0.0;
    }

    internal static class ModelAbComparator
    {
        public static List<string> CollectBenchmarkImagePaths(string baseDirectory, int maxImages = 40)
        {
            var found = new List<FileInfo>();
            string[] dirs =
            {
                Path.Combine(baseDirectory, "bin", "diagnostics"),
                Path.Combine(baseDirectory, "bin", "images")
            };

            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string pattern in new[] { "*.png", "*.jpg", "*.jpeg" })
                {
                    try
                    {
                        foreach (string file in Directory.GetFiles(dir, pattern))
                            found.Add(new FileInfo(file));
                    }
                    catch
                    {
                    }
                }
            }

            return found
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(maxImages)
                .Select(f => f.FullName)
                .ToList();
        }

        public static List<string> CollectModelPaths(string baseDirectory)
        {
            string modelsDir = Path.Combine(baseDirectory, "bin", "models");
            if (!Directory.Exists(modelsDir))
                return new List<string>();

            return Directory.GetFiles(modelsDir, "*.onnx")
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static Task<List<ModelAbResult>> CompareModelsAsync(
            IReadOnlyList<string> modelPaths,
            IReadOnlyList<string> imagePaths,
            float minConfidence,
            bool smartFilter,
            int defaultDynamicSize = 320,
            CancellationToken ct = default)
        {
            return Task.Run(() => CompareModelsCore(modelPaths, imagePaths, minConfidence, smartFilter, defaultDynamicSize, ct), ct);
        }

        private static List<ModelAbResult> CompareModelsCore(
            IReadOnlyList<string> modelPaths,
            IReadOnlyList<string> imagePaths,
            float minConfidence,
            bool smartFilter,
            int defaultDynamicSize,
            CancellationToken ct)
        {
            var results = new List<ModelAbResult>(modelPaths.Count);
            var resizedCache = new Dictionary<int, List<float[]>>();

            foreach (string modelPath in modelPaths)
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(modelPath);

                try
                {
                    OnnxModelLoadResult? loaded = null;
                    string engineUsed = OnnxModelSessionFactory.BuildEngineDisplayName;
                    try
                    {
                        loaded = OnnxModelSessionFactory.Load(modelPath, useAccelerator: true);
                    }
                    catch
                    {
                        loaded = OnnxModelSessionFactory.Load(modelPath, useAccelerator: false);
                        engineUsed = "CPU";
                    }

                    using (loaded)
                    {
                        int fallbackSize = defaultDynamicSize > 0 ? defaultDynamicSize : 320;
                        int inputSize = ResolveInputSize(loaded.Session, defaultSize: fallbackSize);
                        int numDetections = MathUtil.CalculateNumDetections(inputSize);
                        var classes = ExtractClasses(loaded.Session);
                        int fallbackNumClasses = classes.Count > 0 ? classes.Keys.Max() + 1 : 1;

                        if (!resizedCache.TryGetValue(inputSize, out var tensors))
                        {
                            tensors = LoadImagesAsTensors(imagePaths, inputSize);
                            resizedCache[inputSize] = tensors;
                        }

                        if (tensors.Count == 0)
                        {
                            results.Add(new ModelAbResult(name, inputSize, 0, 0, 0, 0, 0, engineUsed, "Nenhuma imagem válida."));
                            continue;
                        }

                        using var runOptions = new RunOptions();
                        string inputName = loaded.Session.InputMetadata.Keys.FirstOrDefault() ?? "images";
                        var dims = new[] { 1, 3, inputSize, inputSize };
                        var dummyBox = new Rectangle(0, 0, inputSize, inputSize);

                        // Warmup (2 passes)
                        for (int w = 0; w < Math.Min(2, tensors.Count); w++)
                        {
                            var wt = new DenseTensor<float>(tensors[w], dims);
                            using var _ = loaded.Session.Run(
                                new[] { NamedOnnxValue.CreateFromTensor(inputName, wt) },
                                loaded.OutputNames,
                                runOptions);
                        }

                        int framesWithDet = 0;
                        int totalDets = 0;
                        double sumTopConf = 0.0;
                        double sumMs = 0.0;

                        var rawBuf = new List<Prediction>(32);
                        var outBuf = new List<Prediction>(24);

                        for (int i = 0; i < tensors.Count; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var dt = new DenseTensor<float>(tensors[i], dims);
                            var inputs = new[] { NamedOnnxValue.CreateFromTensor(inputName, dt) };

                            long t0 = Stopwatch.GetTimestamp();
                            using var outputs = loaded.Session.Run(inputs, loaded.OutputNames, runOptions);
                            sumMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

                            var outTensor = outputs[0].AsTensor<float>();
                            int tensorClasses = outTensor.Dimensions.Length >= 2 ? outTensor.Dimensions[1] - 4 : 0;
                            int numClasses = tensorClasses > 0 ? tensorClasses : fallbackNumClasses;
                            int tensorDets = outTensor.Dimensions.Length >= 3 && outTensor.Dimensions[2] > 0
                                ? outTensor.Dimensions[2]
                                : numDetections;
                            var preds = PredictionFilter.CreatePredictions(
                                outTensor,
                                dummyBox,
                                inputSize,
                                tensorDets,
                                numClasses,
                                classes,
                                minConfidence,
                                "Best Confidence",
                                0f,
                                inputSize,
                                0f,
                                inputSize,
                                applySmartFilter: smartFilter,
                                maskWeaponZone: false,
                                circularFov: false,
                                maskThirdPersonSelf: false,
                                reuseRawBuffer: rawBuf,
                                reuseOutputBuffer: outBuf,
                                horizontalStretchFactor: 1.0f);

                            if (preds.Count > 0)
                            {
                                framesWithDet++;
                                totalDets += preds.Count;
                                float topConf = 0f;
                                for (int k = 0; k < preds.Count; k++)
                                {
                                    if (preds[k].Confidence > topConf)
                                        topConf = preds[k].Confidence;
                                }
                                sumTopConf += topConf;
                            }
                        }

                        double avgConf = framesWithDet > 0 ? (sumTopConf / framesWithDet) * 100.0 : 0.0;
                        double avgMs = sumMs / tensors.Count;

                        results.Add(new ModelAbResult(
                            name,
                            inputSize,
                            tensors.Count,
                            framesWithDet,
                            totalDets,
                            avgConf,
                            avgMs,
                            engineUsed));
                    }
                }
                catch (Exception ex)
                {
                    results.Add(new ModelAbResult(name, 0, imagePaths.Count, 0, 0, 0, 0, "—", ex.Message));
                }
            }

            return results;
        }

        public static string FormatReport(IReadOnlyList<ModelAbResult> results, float minConfidence)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Comparação A/B de Modelos ONNX (Confiança mínima: {minConfidence * 100f:F0}%)");
            sb.AppendLine(new string('─', 58));

            ModelAbResult? best = results
                .Where(r => r.Error == null && r.FramesTested > 0)
                .OrderByDescending(r => r.DetectionRatePercent - (r.AverageInferenceMs * 0.8))
                .FirstOrDefault();

            foreach (var r in results)
            {
                if (r.Error != null)
                {
                    sb.AppendLine($"• {r.ModelName}: ERRO ({r.Error})");
                    continue;
                }

                string star = best != null && ReferenceEquals(best, r) ? " ★ RECOMENDADO" : "";
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"• {r.ModelName} ({r.InputSize}px | {r.EngineUsed}){star}"));
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"   Detecção: {r.FramesWithDetection}/{r.FramesTested} frames ({r.DetectionRatePercent:F1}%) | Total caixas: {r.TotalDetections}"));
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"   Confiança média: {r.AverageTopConfidence:F1}% | Latência média: {r.AverageInferenceMs:F2} ms"));
            }

            return sb.ToString().TrimEnd();
        }

        private static int ResolveInputSize(InferenceSession session, int defaultSize)
        {
            foreach (var kvp in session.InputMetadata)
            {
                var dims = kvp.Value.Dimensions;
                if (dims.Length == 4 && dims[2] > 0)
                    return dims[2];
            }
            return defaultSize;
        }

        private static Dictionary<int, string> ExtractClasses(InferenceSession session)
        {
            var dict = new Dictionary<int, string> { { 0, "Enemy" } };
            try
            {
                if (session.ModelMetadata?.CustomMetadataMap.TryGetValue("names", out string? raw) == true &&
                    !string.IsNullOrWhiteSpace(raw))
                {
                    var obj = JObject.Parse(raw);
                    dict.Clear();
                    foreach (var prop in obj)
                    {
                        if (int.TryParse(prop.Key, out int id) && prop.Value?.Type == JTokenType.String)
                            dict[id] = prop.Value.ToString();
                    }
                }
            }
            catch
            {
            }
            return dict;
        }

        private static unsafe List<float[]> LoadImagesAsTensors(IReadOnlyList<string> imagePaths, int targetSize)
        {
            var list = new List<float[]>(imagePaths.Count);
            int plane = targetSize * targetSize;

            foreach (string path in imagePaths)
            {
                try
                {
                    using var src = new Bitmap(path);
                    using var resized = new Bitmap(targetSize, targetSize, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(resized))
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(src, 0, 0, targetSize, targetSize);
                    }

                    var buf = new float[3 * plane];
                    var bd = resized.LockBits(new Rectangle(0, 0, targetSize, targetSize), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        byte* scan = (byte*)bd.Scan0;
                        int stride = bd.Stride;
                        for (int y = 0; y < targetSize; y++)
                        {
                            byte* row = scan + (long)y * stride;
                            int rowOffset = y * targetSize;
                            for (int x = 0; x < targetSize; x++)
                            {
                                int idx = rowOffset + x;
                                buf[plane * 2 + idx] = row[x * 3] / 255f;
                                buf[plane + idx] = row[x * 3 + 1] / 255f;
                                buf[idx] = row[x * 3 + 2] / 255f;
                            }
                        }
                    }
                    finally
                    {
                        resized.UnlockBits(bd);
                    }

                    list.Add(buf);
                }
                catch
                {
                }
            }

            return list;
        }
    }
}
