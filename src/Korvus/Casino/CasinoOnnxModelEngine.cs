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
        private static readonly float[] ByteToFloatLut = CreateByteToFloatLut();

        private readonly object _sync = new();
        private OnnxModelLoadResult? _loaded;
        private CasinoOnnxModelInfo? _info;
        private float[]? _inputBuffer;
        private DenseTensor<float>? _inputTensor;
        private NamedOnnxValue[]? _reusableInputs;

        private static float[] CreateByteToFloatLut()
        {
            var lut = new float[256];
            for (int i = 0; i < 256; i++)
                lut[i] = i / 255f;
            return lut;
        }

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
                    int inW = inDims.Length >= 4 && inDims[3] > 0 ? inDims[3] : 640;

                    var outEntry = result.Session.OutputMetadata.First();
                    int[] outDims = outEntry.Value.Dimensions;
                    bool isClassification = outDims.Length == 2;
                    int classCount;
                    if (isClassification)
                    {
                        classCount = outDims[1] > 0 ? outDims[1] : 37;
                    }
                    else if (outDims.Length >= 3)
                    {
                        int dim1 = outDims[1];
                        int dim2 = outDims[2];
                        int channels = (dim1 > 0 && dim2 > 0) ? Math.Min(dim1, dim2) : Math.Max(dim1, dim2);
                        classCount = channels > 4 ? channels - 4 : 37;
                    }
                    else
                    {
                        classCount = 37;
                    }

                    var customMeta = result.Session.ModelMetadata.CustomMetadataMap;
                    var classNames = ParseClassNames(customMeta);
                    bool useDiamondRoi =
                        (customMeta != null && customMeta.TryGetValue("input_region", out string? region) &&
                         string.Equals(region, "roi_diamond", StringComparison.OrdinalIgnoreCase)) ||
                        (isClassification && inW <= 160 && inH <= 160);

                    _loaded = result;
                    _inputBuffer = new float[3 * inH * inW];
                    _inputTensor = new DenseTensor<float>(_inputBuffer, new[] { 1, 3, inH, inW });
                    _reusableInputs = new[] { NamedOnnxValue.CreateFromTensor(inputName, _inputTensor) };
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
            _inputTensor = null;
            _reusableInputs = null;
        }

        public (RouletteDetectionResult? RouletteSpin, List<CasinoOnnxDetection> Detections) RunInference(
            CapturedWindowFrame frame,
            double minConfidence)
        {
            lock (_sync)
            {
                if (_loaded == null || _info == null || _inputBuffer == null || _reusableInputs == null)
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

                if (!ResizeBgraRegionToChwFloat(
                    frame.BgraPixels,
                    frame.Width,
                    frame.Height,
                    srcX0,
                    srcY0,
                    srcW,
                    srcH,
                    _inputBuffer,
                    inW,
                    inH))
                {
                    return (null, new List<CasinoOnnxDetection>());
                }

                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs = _loaded.Session.Run(_reusableInputs);
                var firstOut = outputs.FirstOrDefault();
                if (firstOut == null)
                    return (null, new List<CasinoOnnxDetection>());

                Tensor<float> outTensor = firstOut.AsTensor<float>();
                var detections = info.IsClassification
                    ? DecodeClassification(outTensor, info, minConfidence)
                    : DecodeYoloV8(outTensor, info, minConfidence);

                if (info.UseDiamondRoi && detections.Count > 0 && frame.Width > 0 && frame.Height > 0)
                {
                    double invW = 1.0 / frame.Width;
                    double invH = 1.0 / frame.Height;
                    for (int i = 0; i < detections.Count; i++)
                    {
                        var d = detections[i];
                        detections[i] = d with
                        {
                            NormX = (srcX0 + d.NormX * srcW) * invW,
                            NormY = (srcY0 + d.NormY * srcH) * invH,
                            NormW = (d.NormW * srcW) * invW,
                            NormH = (d.NormH * srcH) * invH
                        };
                    }
                }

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

        internal static unsafe bool ResizeBgraRegionToChwFloat(
            byte[] srcBgra,
            int srcFrameWidth,
            int srcFrameHeight,
            int srcX0,
            int srcY0,
            int srcW,
            int srcH,
            float[] dst,
            int dstW,
            int dstH)
        {
            if (srcFrameWidth <= 0 || srcFrameHeight <= 0 || srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0)
                return false;

            int srcStride = srcFrameWidth * 4;
            int requiredSrcBytes = srcFrameHeight * srcStride;
            int planeSize = dstW * dstH;
            if (srcBgra.Length < requiredSrcBytes || dst.Length < planeSize * 3)
                return false;

            int clampedX0 = Math.Clamp(srcX0, 0, srcFrameWidth - 1);
            int clampedY0 = Math.Clamp(srcY0, 0, srcFrameHeight - 1);
            int effW = Math.Clamp(srcW, 1, srcFrameWidth - clampedX0);
            int effH = Math.Clamp(srcH, 1, srcFrameHeight - clampedY0);

            float scaleX = (float)effW / dstW;
            float scaleY = (float)effH / dstH;
            int maxLocalX = effW - 1;
            int maxLocalY = effH - 1;

            Span<int> x0s = dstW <= 640 ? stackalloc int[dstW] : new int[dstW];
            Span<int> x1s = dstW <= 640 ? stackalloc int[dstW] : new int[dstW];
            Span<float> wxs = dstW <= 640 ? stackalloc float[dstW] : new float[dstW];

            for (int x = 0; x < dstW; x++)
            {
                float fx = Math.Clamp(((x + 0.5f) * scaleX) - 0.5f, 0f, maxLocalX);
                int lx0 = (int)fx;
                int lx1 = Math.Min(lx0 + 1, maxLocalX);
                x0s[x] = (clampedX0 + lx0) * 4;
                x1s[x] = (clampedX0 + lx1) * 4;
                wxs[x] = fx - lx0;
            }

            fixed (byte* srcPtr = srcBgra)
            fixed (float* dstPtr = dst)
            fixed (float* lut = ByteToFloatLut)
            {
                float* rPtr = dstPtr;
                float* gPtr = dstPtr + planeSize;
                float* bPtr = dstPtr + (planeSize * 2);

                for (int y = 0; y < dstH; y++)
                {
                    float fy = Math.Clamp(((y + 0.5f) * scaleY) - 0.5f, 0f, maxLocalY);
                    int ly0 = (int)fy;
                    int ly1 = Math.Min(ly0 + 1, maxLocalY);
                    float wy = fy - ly0;
                    float iwy = 1f - wy;

                    byte* row0 = srcPtr + (long)(clampedY0 + ly0) * srcStride;
                    byte* row1 = srcPtr + (long)(clampedY0 + ly1) * srcStride;
                    int dstRow = y * dstW;

                    for (int x = 0; x < dstW; x++)
                    {
                        int ox0 = x0s[x];
                        int ox1 = x1s[x];
                        float wx = wxs[x];
                        float iwx = 1f - wx;

                        float w00 = iwx * iwy;
                        float w01 = wx * iwy;
                        float w10 = iwx * wy;
                        float w11 = wx * wy;

                        byte* p00 = row0 + ox0;
                        byte* p01 = row0 + ox1;
                        byte* p10 = row1 + ox0;
                        byte* p11 = row1 + ox1;

                        int di = dstRow + x;
                        bPtr[di] = (lut[p00[0]] * w00) + (lut[p01[0]] * w01) + (lut[p10[0]] * w10) + (lut[p11[0]] * w11);
                        gPtr[di] = (lut[p00[1]] * w00) + (lut[p01[1]] * w01) + (lut[p10[1]] * w10) + (lut[p11[1]] * w11);
                        rPtr[di] = (lut[p00[2]] * w00) + (lut[p01[2]] * w01) + (lut[p10[2]] * w10) + (lut[p11[2]] * w11);
                    }
                }
            }

            return true;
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
                if (float.IsNaN(v) || float.IsInfinity(v))
                    return new List<CasinoOnnxDetection>();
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

            if (double.IsNaN(conf) || double.IsInfinity(conf) || conf < minConfidence)
                return new List<CasinoOnnxDetection>();

            string label = info.ClassNames.TryGetValue(bestIdx, out string? name)
                ? name
                : bestIdx.ToString(CultureInfo.InvariantCulture);

            if (IsBackgroundClass(label))
                return new List<CasinoOnnxDetection>();

            return info.UseDiamondRoi
                ? new List<CasinoOnnxDetection> { new(label, bestIdx, conf, 0.5, 0.5, 1.0, 1.0) }
                : new List<CasinoOnnxDetection> { new(label, bestIdx, conf, 0.5, 0.162, 0.08, 0.06) };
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
