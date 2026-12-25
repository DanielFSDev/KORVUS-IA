using System.Globalization;
using System.IO;
using System.Reflection;

namespace Korvus.Casino
{
    public sealed record RouletteDetectionResult(
        int Number,
        double Confidence,
        string Color,
        string SourceLabel);

    internal sealed class RouletteVisionEngine
    {
        private const int TemplateH = 36;
        private const int TemplateW = 24;
        private const int TemplateSize = TemplateH * TemplateW;
        private const double MinNccScore = 0.70;

        private readonly float[][] _templates = new float[10][];
        private readonly double[] _templateMeans = new double[10];
        private readonly double[] _templateNorms = new double[10];
        private readonly float[] _shiftScratch = new float[TemplateSize];
        private readonly bool _templatesLoaded;

        public bool IsReady => _templatesLoaded;

        public RouletteVisionEngine()
        {
            _templatesLoaded = LoadEmbeddedTemplates();
        }

        private bool LoadEmbeddedTemplates()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("roleta_digit_templates.bin", StringComparison.OrdinalIgnoreCase));
                if (resName == null)
                    return false;

                using Stream? stream = asm.GetManifestResourceStream(resName);
                if (stream == null)
                    return false;

                byte[] raw = new byte[10 * TemplateSize * sizeof(float)];
                int totalRead = 0;
                while (totalRead < raw.Length)
                {
                    int n = stream.Read(raw, totalRead, raw.Length - totalRead);
                    if (n <= 0) break;
                    totalRead += n;
                }
                if (totalRead != raw.Length)
                    return false;

                for (int d = 0; d < 10; d++)
                {
                    var tpl = new float[TemplateSize];
                    Buffer.BlockCopy(raw, d * TemplateSize * sizeof(float), tpl, 0, TemplateSize * sizeof(float));
                    _templates[d] = tpl;

                    double mean = 0;
                    for (int i = 0; i < TemplateSize; i++) mean += tpl[i];
                    mean /= TemplateSize;
                    double normSq = 0;
                    for (int i = 0; i < TemplateSize; i++)
                    {
                        double diff = tpl[i] - mean;
                        normSq += diff * diff;
                    }
                    _templateMeans[d] = mean;
                    _templateNorms[d] = Math.Sqrt(normSq);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static (int X0, int Y0, int X1, int Y1) GetDiamondRoi(int width, int height)
        {
            double s = RouletteCore.GetUiScale(width, height);
            int cx = (int)Math.Round(width * 0.500);
            int cy = (int)Math.Round(175.0 * s);
            int halfW = Math.Max(8, (int)Math.Round(41.0 * s));
            int halfH = Math.Max(6, (int)Math.Round(28.0 * s));
            int x0 = Math.Clamp(cx - halfW, 0, Math.Max(0, width - 2));
            int y0 = Math.Clamp(cy - halfH, 0, Math.Max(0, height - 2));
            int x1 = Math.Clamp(cx + halfW, x0 + 1, width);
            int y1 = Math.Clamp(cy + halfH, y0 + 1, height);
            return (x0, y0, x1, y1);
        }

        public RouletteDetectionResult? DetectSpin(CapturedWindowFrame frame)
        {
            if (!_templatesLoaded || frame.Width < 200 || frame.Height < 200 ||
                frame.BgraPixels == null || frame.BgraPixels.Length < frame.Width * frame.Height * 4)
                return null;

            var (x0, y0, x1, y1) = GetDiamondRoi(frame.Width, frame.Height);
            int cw = x1 - x0;
            int ch = y1 - y0;
            if (cw < 8 || ch < 8)
                return null;

            bool[] whiteMask = new bool[cw * ch];
            int bgCount = 0;
            int redCount = 0;
            int greenCount = 0;
            int darkCount = 0;
            int stride = frame.Width * 4;

            for (int y = 0; y < ch; y++)
            {
                int srcRow = (y0 + y) * stride;
                int dstRow = y * cw;
                for (int x = 0; x < cw; x++)
                {
                    int idx = srcRow + (x0 + x) * 4;
                    int b = frame.BgraPixels[idx];
                    int g = frame.BgraPixels[idx + 1];
                    int r = frame.BgraPixels[idx + 2];

                    int minc = Math.Min(r, Math.Min(g, b));
                    int maxc = Math.Max(r, Math.Max(g, b));
                    int sat = maxc - minc;
                    bool isWhite = minc > 175 && sat < 60;
                    whiteMask[dstRow + x] = isWhite;

                    if (!isWhite)
                    {
                        bgCount++;
                        if (r > 150 && r > g + 45 && r > b + 45) redCount++;
                        if (g > 110 && g > r + 25 && g > b + 20) greenCount++;
                        if (r < 75 && g < 75 && b < 75) darkCount++;
                    }
                }
            }

            double denomBg = Math.Max(1, bgCount);
            double redRatio = redCount / denomBg;
            double greenRatio = greenCount / denomBg;
            double darkRatio = darkCount / denomBg;

            string color = redRatio > 0.30
                ? "Vermelho"
                : (greenRatio > 0.25 ? "Verde" : (darkRatio > 0.30 ? "Preto" : "Nenhum"));

            if (color == "Nenhum")
                return null;

            var components = ExtractDigitComponents(whiteMask, cw, ch);
            if (color == "Verde")
            {
                if (components.Count == 1)
                {
                    var glyph = NormalizeGlyph(components[0].Pixels, components[0].Width, components[0].Height);
                    double sc = NccShift(glyph, 0);
                    if (sc >= MinNccScore)
                        return new RouletteDetectionResult(0, Math.Round(sc, 3), color, "Nativo (NCC)");
                }
                return null;
            }

            if (components.Count < 1 || components.Count > 4)
                return null;

            var glyphs = components
                .Select(c => NormalizeGlyph(c.Pixels, c.Width, c.Height))
                .ToArray();

            // Memoize per-glyph digit NCC scores once per frame (<= 20 checks instead of ~420).
            var scoreCache = new double[glyphs.Length, 10];
            var scoreComputed = new bool[glyphs.Length, 10];

            int? bestNum = null;
            double bestScore = -1.0;

            for (int n = 1; n <= 36; n++)
            {
                if (RouletteCore.GetColor(n) != color)
                    continue;

                string s = n.ToString(CultureInfo.InvariantCulture);
                if (s.Length != glyphs.Length)
                    continue;

                double minSc = double.MaxValue;
                double sumSc = 0.0;
                for (int i = 0; i < s.Length; i++)
                {
                    int digit = s[i] - '0';
                    if (!scoreComputed[i, digit])
                    {
                        scoreCache[i, digit] = NccShift(glyphs[i], digit);
                        scoreComputed[i, digit] = true;
                    }
                    double sc = scoreCache[i, digit];
                    if (sc < minSc) minSc = sc;
                    sumSc += sc;
                }

                if (minSc < MinNccScore)
                    continue;

                double meanSc = sumSc / s.Length;
                if (meanSc > bestScore)
                {
                    bestScore = meanSc;
                    bestNum = n;
                }
            }

            return bestNum.HasValue
                ? new RouletteDetectionResult(bestNum.Value, Math.Round(bestScore, 3), color, "Nativo (NCC)")
                : null;
        }

        private sealed record DigitComponent(int MinX, int Width, int Height, byte[] Pixels);

        private static List<DigitComponent> ExtractDigitComponents(bool[] mask, int w, int h)
        {
            bool[] vis = new bool[w * h];
            var comps = new List<DigitComponent>();
            int minH = Math.Max(10, (int)(h * 0.45));
            int minW = Math.Max(3, (int)Math.Round(w * 0.06));
            int minPts = Math.Max(18, (int)Math.Round((w * h) / 115.0));
            var queue = new Queue<(int Y, int X)>();
            var pts = new List<(int Y, int X)>();

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int start = y * w + x;
                    if (!mask[start] || vis[start])
                        continue;

                    queue.Clear();
                    pts.Clear();
                    queue.Enqueue((y, x));
                    vis[start] = true;

                    int minX = x, maxX = x, minY = y, maxY = y;

                    while (queue.Count > 0)
                    {
                        var (cy, cx) = queue.Dequeue();
                        pts.Add((cy, cx));
                        if (cx < minX) minX = cx;
                        if (cx > maxX) maxX = cx;
                        if (cy < minY) minY = cy;
                        if (cy > maxY) maxY = cy;

                        CheckNeighbor(cy - 1, cx);
                        CheckNeighbor(cy + 1, cx);
                        CheckNeighbor(cy, cx - 1);
                        CheckNeighbor(cy, cx + 1);
                    }

                    int bw = maxX - minX + 1;
                    int bh = maxY - minY + 1;
                    if (pts.Count >= minPts && bh >= minH && bw >= minW)
                    {
                        byte[] sub = new byte[bw * bh];
                        foreach (var (py, px) in pts)
                            sub[(py - minY) * bw + (px - minX)] = 255;
                        comps.Add(new DigitComponent(minX, bw, bh, sub));
                    }
                }
            }

            comps.Sort((a, b) => a.MinX.CompareTo(b.MinX));
            return comps;

            void CheckNeighbor(int ny, int nx)
            {
                if (ny < 0 || ny >= h || nx < 0 || nx >= w) return;
                int ni = ny * w + nx;
                if (mask[ni] && !vis[ni])
                {
                    vis[ni] = true;
                    queue.Enqueue((ny, nx));
                }
            }
        }

        private static float[] NormalizeGlyph(byte[] sub, int srcW, int srcH)
        {
            const int targetH = 32;
            int targetW = Math.Clamp((int)Math.Round(srcW * (targetH / (double)srcH)), 4, 22);

            float[] canvas = new float[TemplateSize];
            int ox = (TemplateW - targetW) / 2;

            for (int y = 0; y < targetH; y++)
            {
                double sy = (y + 0.5) * srcH / targetH - 0.5;
                int y0 = Math.Clamp((int)Math.Floor(sy), 0, srcH - 1);
                int y1 = Math.Clamp(y0 + 1, 0, srcH - 1);
                double fy = Math.Clamp(sy - y0, 0.0, 1.0);

                for (int x = 0; x < targetW; x++)
                {
                    double sx = (x + 0.5) * srcW / targetW - 0.5;
                    int x0 = Math.Clamp((int)Math.Floor(sx), 0, srcW - 1);
                    int x1 = Math.Clamp(x0 + 1, 0, srcW - 1);
                    double fx = Math.Clamp(sx - x0, 0.0, 1.0);

                    double v00 = sub[y0 * srcW + x0];
                    double v01 = sub[y0 * srcW + x1];
                    double v10 = sub[y1 * srcW + x0];
                    double v11 = sub[y1 * srcW + x1];

                    double top = v00 + (v01 - v00) * fx;
                    double bot = v10 + (v11 - v10) * fx;
                    double val = top + (bot - top) * fy;

                    canvas[(2 + y) * TemplateW + (ox + x)] = (float)(val / 255.0);
                }
            }

            return canvas;
        }

        private double NccAgainstTemplate(float[] a, int digit)
        {
            float[] b = _templates[digit];
            double meanB = _templateMeans[digit];
            double normB = _templateNorms[digit];
            if (normB <= 1e-6)
                return -1.0;

            double meanA = 0;
            for (int i = 0; i < TemplateSize; i++)
                meanA += a[i];
            meanA /= TemplateSize;

            double dot = 0, normA = 0;
            for (int i = 0; i < TemplateSize; i++)
            {
                double da = a[i] - meanA;
                double db = b[i] - meanB;
                dot += da * db;
                normA += da * da;
            }

            double denom = Math.Sqrt(normA) * normB;
            return denom > 1e-6 ? dot / denom : -1.0;
        }

        private double NccShift(float[] a, int digit, int maxDx = 2, int maxDy = 1)
        {
            double best = NccAgainstTemplate(a, digit);
            float[] shifted = _shiftScratch;

            for (int dy = -maxDy; dy <= maxDy; dy++)
            {
                for (int dx = -maxDx; dx <= maxDx; dx++)
                {
                    if (dx == 0 && dy == 0)
                        continue;

                    Array.Clear(shifted, 0, shifted.Length);
                    int y0Src = Math.Max(0, -dy);
                    int y1Src = Math.Min(TemplateH, TemplateH - dy);
                    int x0Src = Math.Max(0, -dx);
                    int x1Src = Math.Min(TemplateW, TemplateW - dx);

                    for (int y = y0Src; y < y1Src; y++)
                    {
                        int srcRow = y * TemplateW;
                        int dstRow = (y + dy) * TemplateW;
                        for (int x = x0Src; x < x1Src; x++)
                        {
                            shifted[dstRow + x + dx] = a[srcRow + x];
                        }
                    }

                    double sc = NccAgainstTemplate(shifted, digit);
                    if (sc > best)
                        best = sc;
                }
            }

            return best;
        }
    }
}
