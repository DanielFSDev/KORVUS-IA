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

                    var classNames = ParseClassNames(result.Session.ModelMetadata.CustomMetadataMap);

                    _loaded = result;
                    _inputBuffer = new float[3 * inH * inW];
                    _info = new CasinoOnnxModelInfo(
                        Path.GetFileName(fullPath),
                        inputName,
                        inW,
                        inH,
                        isClassification,
                        classCount,
                        classNames,
                        usingAccel);

                    string kind = isClassification ? "Classificador" : "YOLOv8 Detector";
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

                // Resize BGRA window capture directly into NCHW RGB [0..1]
                int planeSize = inW * inH;
                double scaleX = frame.Width / (double)inW;
                double scaleY = frame.Height / (double)inH;
                int srcStride = frame.Width * 4;

                for (int y = 0; y < inH; y++)
                {
                    int sy = Math.Min(frame.Height - 1, (int)(y * scaleY));
                    int srcRow = sy * srcStride;
                    int dstRow = y * inW;
                    for (int x = 0; x < inW; x++)
                    {
                        int sx = Math.Min(frame.Width - 1, (int)(x * scaleX));
                        int si = srcRow + sx * 4;
                        int di = dstRow + x;
                        _inputBuffer[di] = frame.BgraPixels[si + 2] * (1f / 255f);                    // R
                        _inputBuffer[planeSize + di] = frame.BgraPixels[si + 1] * (1f / 255f);        // G
                        _inputBuffer[2 * planeSize + di] = frame.BgraPixels[si] * (1f / 255f);        // B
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

            return new List<CasinoOnnxDetection>
            {
                new(label, bestIdx, conf, 0.5, 0.162, 0.08, 0.06)
            };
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
