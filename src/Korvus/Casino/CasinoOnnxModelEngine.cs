using Korvus.AILogic;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Other;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Korvus.Casino
{
    public sealed record CasinoOnnxDetection(
        string Label,
        int ClassId,
        double Confidence,
        double NormX,
        double NormY,
        double NormW,
        double NormH);

    public sealed record CasinoOnnxModelInfo(
        string FileName,
        string InputName,
        int InputWidth,
        int InputHeight,
        bool IsClassification,
        bool UseDiamondRoi,
        int ClassCount,
        IReadOnlyDictionary<int, string> ClassNames,
        bool UsingAccelerator);

    internal sealed class CasinoOnnxModelEngine : IDisposable
    {
        private readonly object _sync = new();
        private OnnxModelLoadResult? _loaded;
        private CasinoOnnxModelInfo? _info;
        private float[]? _inputBuffer;

        public CasinoOnnxModelInfo? CurrentModel
        {
            get { lock (_sync) return _info; }
        }

        public static List<string> ListAvailableModels()
        {
            CasinoSettings.EnsureDirectories();
            if (!Directory.Exists(CasinoSettings.ModelsDirectory))
                return new List<string>();

            return Directory.GetFiles(CasinoSettings.ModelsDirectory)
                .Where(f => f.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".korvusmodel", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        public bool LoadModel(string fileName, out string statusMessage)
        {
            lock (_sync)
            {
                UnloadInternal();

                if (string.IsNullOrWhiteSpace(fileName))
                {
                    statusMessage = "Nenhum modelo ONNX selecionado.";
                    return false;
                }

                string fullPath = Path.IsPathRooted(fileName)
                    ? fileName
                    : Path.Combine(CasinoSettings.ModelsDirectory, fileName);

                if (!File.Exists(fullPath))
                {
                    statusMessage = $"Arquivo não encontrado: {Path.GetFileName(fullPath)}";
                    return false;
                }

                bool usingAccel = true;
                OnnxModelLoadResult? result = null;
                try
                {
                    result = OnnxModelSessionFactory.Load(fullPath, useAccelerator: true);
                }
                catch
                {
                    usingAccel = false;
                    try
                    {
                        result = OnnxModelSessionFactory.Load(fullPath, useAccelerator: false);
                    }
                    catch (Exception ex)
                    {
                        statusMessage = $"Erro ao carregar ONNX do Cassino: {ex.Message}";
                        LogManager.Log(LogManager.LogLevel.Error, statusMessage, true, 5000);
                        return false;
                    }
                }

                try
                {
                    var inputEntry = result.Session.InputMetadata.First();
                    string inputName = inputEntry.Key;
                    int[] inDims = inputEntry.Value.Dimensions;
                    int inH = inDims.Length >= 4 && inDims[2] > 0 ? inDims[2] : 640;
                    int inW = inDims.Length >= 4 && inDims[3] > 0 ? inDims[3] : inH;

                    var outEntry = result.Session.OutputMetadata.First();
                    int[] outDims = outEntry.Value.Dimensions;
                    bool isClassification = outDims.Length == 2;
                    int classCount = isClassification
                        ? (outDims[1] > 0 ? outDims[1] : 37)
                        : (outDims.Length >= 3 && outDims[1] > 4 ? outDims[1] - 4 : 37);

                    var customMeta = result.Session.ModelMetadata.CustomMetadataMap;
                    var classNames = ParseClassNames(customMeta);
                    bool useDiamondRoi =
                        (customMeta != null && customMeta.TryGetValue("input_region", out string? region) &&
                         string.Equals(region, "roi_diamond", StringComparison.OrdinalIgnoreCase)) ||
                        (isClassification && inW <= 160 && inH <= 160);

                    _loaded = result;
                    _inputBuffer = new float[3 * inH * inW];
                    _info = new CasinoOnnxModelInfo(
                        Path.GetFileName(fullPath),
                        inputName,
                        inW,
                        inH,
                        isClassification,
                        useDiamondRoi,
                        classCount,
                        classNames,
                        usingAccel);

                    string kind = isClassification
                        ? (useDiamondRoi ? "Classificador ROI" : "Classificador")
                        : "YOLOv8 Detector";
                    string provider = usingAccel ? OnnxModelSessionFactory.BuildEngineDisplayName : "CPU";
                    statusMessage = $"{_info.FileName} ({kind} {inW}x{inH}, {classCount} classes, {provider})";
                    return true;
                }
                catch (Exception ex)
                {
                    result.Dispose();
                    statusMessage = $"Modelo ONNX incompatível: {ex.Message}";
                    return false;
                }
            }
        }

        public void Unload()
        {
            lock (_sync)
            {
                UnloadInternal();
            }
        }

        private void UnloadInternal()
        {
            _loaded?.Dispose();
            _loaded = null;
            _info = null;
            _inputBuffer = null;
        }

        public (RouletteDetectionResult? RouletteSpin, List<CasinoOnnxDetection> Detections) RunInference(
            CapturedWindowFrame frame,
            double minConfidence)
        {
            lock (_sync)
            {
                if (_loaded == null || _info == null || _inputBuffer == null)
                    return (null, new List<CasinoOnnxDetection>());

                var info = _info;
                int inW = info.InputWidth;
                int inH = info.InputHeight;

                int srcX0 = 0, srcY0 = 0, srcW = frame.Width, srcH = frame.Height;
                if (info.UseDiamondRoi)
                {
                    var (rx0, ry0, rx1, ry1) = RouletteVisionEngine.GetDiamondRoi(frame.Width, frame.Height);
                    srcX0 = rx0;
                    srcY0 = ry0;
                    srcW = Math.Max(1, rx1 - rx0);
                    srcH = Math.Max(1, ry1 - ry0);
                }

                // Bilinear resize BGRA source region into NCHW RGB [0..1]
                int planeSize = inW * inH;
                int srcStride = frame.Width * 4;

                for (int y = 0; y < inH; y++)
                {
                    double fy = (y + 0.5) * srcH / inH - 0.5;
                    int y0 = srcY0 + Math.Clamp((int)Math.Floor(fy), 0, srcH - 1);
                    int y1 = srcY0 + Math.Clamp(y0 - srcY0 + 1, 0, srcH - 1);
                    double wy = Math.Clamp(fy - Math.Floor(fy), 0.0, 1.0);
                    int row0 = y0 * srcStride;
                    int row1 = y1 * srcStride;
                    int dstRow = y * inW;

                    for (int x = 0; x < inW; x++)
                    {
                        double fx = (x + 0.5) * srcW / inW - 0.5;
                        int x0 = srcX0 + Math.Clamp((int)Math.Floor(fx), 0, srcW - 1);
                        int x1 = srcX0 + Math.Clamp(x0 - srcX0 + 1, 0, srcW - 1);
                        double wx = Math.Clamp(fx - Math.Floor(fx), 0.0, 1.0);

                        int i00 = row0 + x0 * 4;
                        int i01 = row0 + x1 * 4;
                        int i10 = row1 + x0 * 4;
                        int i11 = row1 + x1 * 4;

                        double w00 = (1.0 - wx) * (1.0 - wy);
                        double w01 = wx * (1.0 - wy);
                        double w10 = (1.0 - wx) * wy;
                        double w11 = wx * wy;

                        float b = (float)((frame.BgraPixels[i00] * w00 + frame.BgraPixels[i01] * w01 + frame.BgraPixels[i10] * w10 + frame.BgraPixels[i11] * w11) / 255.0);
                        float g = (float)((frame.BgraPixels[i00 + 1] * w00 + frame.BgraPixels[i01 + 1] * w01 + frame.BgraPixels[i10 + 1] * w10 + frame.BgraPixels[i11 + 1] * w11) / 255.0);
                        float r = (float)((frame.BgraPixels[i00 + 2] * w00 + frame.BgraPixels[i01 + 2] * w01 + frame.BgraPixels[i10 + 2] * w10 + frame.BgraPixels[i11 + 2] * w11) / 255.0);

                        int di = dstRow + x;
                        _inputBuffer[di] = r;
                        _inputBuffer[planeSize + di] = g;
                        _inputBuffer[2 * planeSize + di] = b;
                    }
                }

                var tensor = new DenseTensor<float>(_inputBuffer, new[] { 1, 3, inH, inW });
                var inputs = new[] { NamedOnnxValue.CreateFromTensor(info.InputName, tensor) };

                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs = _loaded.Session.Run(inputs);
                var firstOut = outputs.FirstOrDefault();
                if (firstOut == null)
                    return (null, new List<CasinoOnnxDetection>());

                Tensor<float> outTensor = firstOut.AsTensor<float>();
                var detections = info.IsClassification
                    ? DecodeClassification(outTensor, info, minConfidence)
                    : DecodeYoloV8(outTensor, info, minConfidence);

                RouletteDetectionResult? spin = null;
                var bestNumeric = detections
                    .Select(d => (Detection: d, Number: TryParseRouletteNumber(d.Label, d.ClassId, info.ClassCount)))
                    .Where(x => x.Number.HasValue)
                    .OrderByDescending(x => x.Detection.Confidence)
                    .FirstOrDefault();

                if (bestNumeric.Number.HasValue)
                {
                    int n = bestNumeric.Number.Value;
                    spin = new RouletteDetectionResult(
                        n,
                        Math.Round(bestNumeric.Detection.Confidence, 3),
                        RouletteCore.GetColor(n),
                        $"ONNX ({info.FileName})");
                }

                return (spin, detections);
            }
        }

        private static List<CasinoOnnxDetection> DecodeClassification(
            Tensor<float> output, CasinoOnnxModelInfo info, double minConfidence)
        {
            int count = output.Dimensions.Length >= 2 ? output.Dimensions[1] : (int)output.Length;
            int bestIdx = -1;
            float bestVal = float.NegativeInfinity;
            float sum = 0f;
            bool looksLikeLogits = false;

            for (int i = 0; i < count; i++)
            {
                float v = output.Dimensions.Length >= 2 ? output[0, i] : output.GetValue(i);
                if (v < 0f || v > 1.001f) looksLikeLogits = true;
                sum += v;
                if (v > bestVal)
                {
                    bestVal = v;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
                return new List<CasinoOnnxDetection>();

            double conf = bestVal;
            if (looksLikeLogits || sum > 1.05f || sum < 0.95f)
            {
                double expSum = 0;
                for (int i = 0; i < count; i++)
                {
                    float v = output.Dimensions.Length >= 2 ? output[0, i] : output.GetValue(i);
                    expSum += Math.Exp(v - bestVal);
                }
                conf = 1.0 / Math.Max(1e-9, expSum);
            }

            if (conf < minConfidence)
                return new List<CasinoOnnxDetection>();

            string label = info.ClassNames.TryGetValue(bestIdx, out string? name)
                ? name
                : bestIdx.ToString(CultureInfo.InvariantCulture);

            if (IsBackgroundClass(label))
                return new List<CasinoOnnxDetection>();

            return new List<CasinoOnnxDetection>
            {
                new(label, bestIdx, conf, 0.5, 0.162, 0.08, 0.06)
            };
        }

        private static bool IsBackgroundClass(string label)
        {
            string lower = label.Trim().ToLowerInvariant();
            return lower is "nenhum" or "none" or "empty" or "background" or "bg" or "no_result";
        }

        private static List<CasinoOnnxDetection> DecodeYoloV8(
            Tensor<float> output, CasinoOnnxModelInfo info, double minConfidence)
        {
            var results = new List<CasinoOnnxDetection>();
            if (output.Dimensions.Length < 3)
                return results;

            int dim1 = output.Dimensions[1];
            int dim2 = output.Dimensions[2];
            bool channelsFirst = dim1 < dim2;
            int channels = channelsFirst ? dim1 : dim2;
            int boxes = channelsFirst ? dim2 : dim1;
            int numClasses = channels - 4;
            if (numClasses <= 0)
                return results;

            for (int i = 0; i < boxes; i++)
            {
                float bestConf = 0f;
                int bestCls = -1;
                for (int c = 0; c < numClasses; c++)
                {
                    float score = channelsFirst ? output[0, 4 + c, i] : output[0, i, 4 + c];
                    if (score > bestConf)
                    {
                        bestConf = score;
                        bestCls = c;
                    }
                }

                if (bestCls < 0 || bestConf < minConfidence)
                    continue;

                float cx = channelsFirst ? output[0, 0, i] : output[0, i, 0];
                float cy = channelsFirst ? output[0, 1, i] : output[0, i, 1];
                float bw = channelsFirst ? output[0, 2, i] : output[0, i, 2];
                float bh = channelsFirst ? output[0, 3, i] : output[0, i, 3];

                double nx = cx > 1.5f ? cx / info.InputWidth : cx;
                double ny = cy > 1.5f ? cy / info.InputHeight : cy;
                double nw = bw > 1.5f ? bw / info.InputWidth : bw;
                double nh = bh > 1.5f ? bh / info.InputHeight : bh;

                string label = info.ClassNames.TryGetValue(bestCls, out string? name)
                    ? name
                    : bestCls.ToString(CultureInfo.InvariantCulture);

                results.Add(new CasinoOnnxDetection(label, bestCls, bestConf, nx, ny, nw, nh));
            }

            return ApplyNms(results, iouThreshold: 0.45, maxDetections: 12);
        }

        private static List<CasinoOnnxDetection> ApplyNms(List<CasinoOnnxDetection> candidates, double iouThreshold, int maxDetections)
        {
            if (candidates.Count <= 1)
                return candidates;

            candidates.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
            var kept = new List<CasinoOnnxDetection>(Math.Min(candidates.Count, maxDetections));

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                bool overlapped = false;
                for (int j = 0; j < kept.Count; j++)
                {
                    if (ComputeIoU(c, kept[j]) > iouThreshold)
                    {
                        overlapped = true;
                        break;
                    }
                }

                if (!overlapped)
                {
                    kept.Add(c);
                    if (kept.Count >= maxDetections)
                        break;
                }
            }

            return kept;
        }

        private static double ComputeIoU(CasinoOnnxDetection a, CasinoOnnxDetection b)
        {
            double aLeft = a.NormX - a.NormW * 0.5;
            double aRight = a.NormX + a.NormW * 0.5;
            double aTop = a.NormY - a.NormH * 0.5;
            double aBottom = a.NormY + a.NormH * 0.5;

            double bLeft = b.NormX - b.NormW * 0.5;
            double bRight = b.NormX + b.NormW * 0.5;
            double bTop = b.NormY - b.NormH * 0.5;
            double bBottom = b.NormY + b.NormH * 0.5;

            double interW = Math.Min(aRight, bRight) - Math.Max(aLeft, bLeft);
            double interH = Math.Min(aBottom, bBottom) - Math.Max(aTop, bTop);
            if (interW <= 0 || interH <= 0)
                return 0;

            double interArea = interW * interH;
            double unionArea = (a.NormW * a.NormH) + (b.NormW * b.NormH) - interArea;
            return unionArea > 0 ? interArea / unionArea : 0;
        }

        private static int? TryParseRouletteNumber(string label, int classId, int classCount)
        {
            if (int.TryParse(label.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int direct) && direct is >= 0 and <= 36)
                return direct;

            var match = Regex.Match(label, @"(?:^|[^0-9])([0-9]{1,2})(?:$|[^0-9])");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int extracted) && extracted is >= 0 and <= 36)
                return extracted;

            if (classCount == 37 && classId is >= 0 and <= 36)
                return classId;

            return null;
        }

        private static Dictionary<int, string> ParseClassNames(IReadOnlyDictionary<string, string>? metadata)
        {
            var map = new Dictionary<int, string>();
            if (metadata == null || !metadata.TryGetValue("names", out string? raw) || string.IsNullOrWhiteSpace(raw))
                return map;

            foreach (Match m in Regex.Matches(raw, @"(\d+)\s*:\s*['""]([^'""]+)['""]"))
            {
                if (int.TryParse(m.Groups[1].Value, out int id))
                    map[id] = m.Groups[2].Value.Trim();
            }

            return map;
        }

        public void Dispose()
        {
            Unload();
        }
    }
}
