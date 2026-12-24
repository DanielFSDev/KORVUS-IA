using System.Drawing;

namespace Korvus.AILogic
{
    internal enum ReticleState
    {
        Neutral = 0,
        EnemyRed = 1,
        AllyGreen = 2
    }

    internal enum NameplateState
    {
        None = 0,
        EnemyRed = 1,
        AllyBlue = 2
    }

    internal readonly record struct ReticleDetectionResult(
        ReticleState State,
        bool IsFirstPersonHalo,
        int CoreColorPixels,
        float RingColorRatio);

    internal static class EnemyReticleDetector
    {
        // ROB RUN's 3rd-person reticle dot sits ~2px below exact center (y = cy + 2),
        // while 1st-person holosights center closer to (cx, cy) with a slightly wider glowing halo.
        // Outer ring contrast rejects solid red cars/walls and green bushes/foliage.
        // Geometry is tuned for a 320px model input and scaled linearly for other input sizes.
        private const int ThirdPersonOffsetY = 2;
        private const int CoreHalfSize = 4;       // 9x9 scan covering both 1st-person (cy) & 3rd-person (cy+2)
        private const int RingInnerRadius = 7;
        private const int RingOuterRadius = 11;
        private const int MinCorePixels3P = 3;
        private const int MinCorePixels1P = 4;
        private const float MaxRingRedRatio = 0.24f;
        private const float MaxRingGreenRatio = 0.22f;
        private const int TuningImageSize = 320;

        internal static bool IsEnemyReticleActive(float[]? chwRgb, int imageSize) =>
            DetectReticle(chwRgb, imageSize).State == ReticleState.EnemyRed;

        /// <summary>
        /// Scans a narrow text strip directly above a candidate bounding box for ROB RUN's
        /// cyan/blue ally nameplate (police/teammate: mean RGB ~0.26,0.50,0.78) or red enemy nameplate
        /// (mean RGB ~0.81,0.29,0.34). Rejects ROB RUN's bright blue sky (R >= 0.60) and solid walls/cars.
        /// </summary>
        internal static NameplateState DetectAboveBoxNameplate(
            float[]? chwRgb,
            int imageSize,
            RectangleF box,
            float horizontalStretchFactor = 1.0f)
        {
            if (chwRgb == null || imageSize < 32 || box.Width < 6f || box.Height < 10f)
                return NameplateState.None;

            int plane = imageSize * imageSize;
            if (chwRgb.Length < plane * 3)
                return NameplateState.None;

            int stripHeight = (int)Math.Clamp(box.Height * 0.35f, 16f, 44f);
            int yStart = Math.Clamp((int)MathF.Floor(box.Y - stripHeight), 0, imageSize - 1);
            int yEnd = Math.Clamp((int)MathF.Floor(box.Y), 0, imageSize - 1);
            int xStart = Math.Clamp((int)MathF.Floor(box.X - 10f), 0, imageSize - 1);
            int xEnd = Math.Clamp((int)MathF.Ceiling(box.Right + 10f), 0, imageSize - 1);

            int stripW = xEnd - xStart + 1;
            int stripH = yEnd - yStart + 1;
            if (stripW < 10 || stripH < 6)
                return NameplateState.None;

            int totalPx = stripW * stripH;
            int bluePx = 0;
            int redPx = 0;
            int blueCols = 0;
            int redCols = 0;

            for (int x = xStart; x <= xEnd; x++)
            {
                bool colHasBlue = false;
                bool colHasRed = false;
                for (int y = yStart; y <= yEnd; y++)
                {
                    int idx = (y * imageSize) + x;
                    float r = chwRgb[idx];
                    float g = chwRgb[plane + idx];
                    float b = chwRgb[plane * 2 + idx];

                    if (IsAllyBlueNameplate(r, g, b))
                    {
                        bluePx++;
                        colHasBlue = true;
                    }
                    else if (IsEnemyRedNameplate(r, g, b))
                    {
                        redPx++;
                        colHasRed = true;
                    }
                }
                if (colHasBlue) blueCols++;
                if (colHasRed) redCols++;
            }

            float blueRatio = (float)bluePx / totalPx;
            float redRatio = (float)redPx / totalPx;

            // Localized text density only (<= 38% of strip) so solid blue/red objects or cars never trigger.
            // On stretched resolutions (e.g. 1080x1080 or 4:3), horizontal HUD glyphs occupy fewer pixel columns.
            float stretch = Math.Clamp(horizontalStretchFactor, 1.0f, 2.0f);
            int minPx = stretch > 1.35f ? 6 : (stretch > 1.15f ? 8 : 10);
            int minCols = stretch > 1.35f ? 4 : (stretch > 1.15f ? 5 : 7);

            bool isAllyBlue = bluePx >= minPx && blueCols >= minCols && blueRatio <= 0.38f;
            bool isEnemyRed = redPx >= minPx && redCols >= minCols && redRatio <= 0.38f;

            // Err on safety: if clearly blue ally nameplate above head, never aim at teammate/cop.
            if (isAllyBlue && (!isEnemyRed || bluePx >= redPx))
                return NameplateState.AllyBlue;

            if (isEnemyRed)
                return NameplateState.EnemyRed;

            return NameplateState.None;
        }

        private static bool IsAllyBlueNameplate(float r, float g, float b) =>
            r <= 0.44f &&
            g >= 0.34f &&
            g <= 0.78f &&
            b >= 0.60f &&
            (b - r) >= 0.34f;

        private static bool IsEnemyRedNameplate(float r, float g, float b) =>
            r >= 0.66f &&
            g <= 0.44f &&
            b <= 0.48f &&
            (r - g) >= 0.34f &&
            (r - b) >= 0.30f;

        internal static ReticleDetectionResult DetectReticle(float[]? chwRgb, int imageSize)
        {
            if (chwRgb == null || imageSize < 32)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int plane = imageSize * imageSize;
            if (chwRgb.Length < plane * 3)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            // Scale the 320px-tuned geometry to the actual input size (identity when imageSize == 320).
            float scale = imageSize / (float)TuningImageSize;
            int offsetY = Math.Max(1, (int)MathF.Round(ThirdPersonOffsetY * scale));
            int coreHalf = Math.Max(3, (int)MathF.Round(CoreHalfSize * scale));
            int strictHalf = Math.Max(2, (int)MathF.Round(3 * scale));
            int whiteHalf = Math.Max(1, (int)MathF.Round(2 * scale));
            int ringInner = Math.Max(5, (int)MathF.Round(RingInnerRadius * scale));
            int ringOuter = Math.Max(8, (int)MathF.Round(RingOuterRadius * scale));
            int ringInnerSq = ringInner * ringInner;
            int ringOuterSq = ringOuter * ringOuter;

            int cx = imageSize / 2;
            int cy3P = (imageSize / 2) + offsetY;
            int cyMid = (imageSize / 2) + 1;

            if (cx < ringOuter + 1 || cyMid < ringOuter + 1 || cx + ringOuter + 1 >= imageSize || cyMid + ringOuter + 1 >= imageSize)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int strictRed3P = 0;
            int strictGreen3P = 0;
            int haloRed1P = 0;
            int haloGreen1P = 0;
            int coreWhite = 0;
            int brightRed3P = 0;
            float brightRedSumR = 0f;
            float brightRedSumRG = 0f;

            for (int y = cyMid - coreHalf; y <= cyMid + coreHalf; y++)
            {
                int rowOffset = y * imageSize;
                bool in3PCoreY = y >= cy3P - strictHalf && y <= cy3P + strictHalf;
                bool inWhiteY = y >= cy3P - whiteHalf && y <= cy3P + strictHalf;

                for (int x = cx - coreHalf; x <= cx + coreHalf; x++)
                {
                    int idx = rowOffset + x;
                    float r = chwRgb[idx];
                    float g = chwRgb[plane + idx];
                    float b = chwRgb[plane * 2 + idx];

                    bool in3PCore = in3PCoreY && x >= cx - strictHalf && x <= cx + strictHalf;

                    if (IsNeonReticleRed(r, g, b))
                    {
                        if (in3PCore)
                        {
                            strictRed3P++;
                            if (r >= 0.84f)
                            {
                                brightRed3P++;
                                brightRedSumR += r;
                                brightRedSumRG += (r - g);
                            }
                        }
                        haloRed1P++;
                    }
                    else if (IsHaloReticleRed(r, g, b))
                    {
                        haloRed1P++;
                    }
                    else if (IsNeonReticleGreen(r, g, b))
                    {
                        if (in3PCore) strictGreen3P++;
                        haloGreen1P++;
                    }
                    else if (IsHaloReticleGreen(r, g, b))
                    {
                        haloGreen1P++;
                    }
                    else if (inWhiteY && x >= cx - whiteHalf && x <= cx + whiteHalf && IsWhiteReticleDot(r, g, b))
                    {
                        coreWhite++;
                    }
                }
            }

            // Only treat a neutral white center dot as blocking when there isn't already a clear
            // neon red/green reticle core (prevents close-range muzzle flash / white smoke from cancelling EnemyRed).
            // Requiring 2+ white pixels avoids a single glare/anti-aliased pixel vetoing the whole gate.
            if (coreWhite >= 2 && strictRed3P < MinCorePixels3P && strictGreen3P < MinCorePixels3P)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            bool candidateGreen3P = strictGreen3P >= MinCorePixels3P;
            bool candidateGreen1P = !candidateGreen3P && strictGreen3P >= 2 && haloGreen1P >= MinCorePixels1P;
            bool candidateRed3P = strictRed3P >= MinCorePixels3P;
            bool candidateRed1P = !candidateRed3P && strictRed3P >= 2 && haloRed1P >= MinCorePixels1P;

            if (!candidateGreen3P && !candidateGreen1P && !candidateRed3P && !candidateRed1P)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int ringTotal = 0;
            int ringRed = 0;
            int ringGreen = 0;
            float ringSumR = 0f;
            float ringSumRG = 0f;

            for (int dy = -ringOuter; dy <= ringOuter; dy++)
            {
                int y = cyMid + dy;
                int rowOffset = y * imageSize;
                int dy2 = dy * dy;

                for (int dx = -ringOuter; dx <= ringOuter; dx++)
                {
                    int d2 = (dx * dx) + dy2;
                    if (d2 < ringInnerSq || d2 > ringOuterSq)
                        continue;

                    ringTotal++;
                    int idx = rowOffset + (cx + dx);
                    float r = chwRgb[idx];
                    float g = chwRgb[plane + idx];
                    float b = chwRgb[plane * 2 + idx];

                    ringSumR += r;
                    ringSumRG += (r - g);

                    if (IsHaloReticleRed(r, g, b))
                        ringRed++;
                    else if (IsHaloReticleGreen(r, g, b))
                        ringGreen++;
                }
            }

            if (ringTotal == 0)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            float ringRedRatio = (float)ringRed / ringTotal;
            float ringGreenRatio = (float)ringGreen / ringTotal;

            // Prioritize AllyGreen if clearly green and localized (err on safety: never shoot an ally).
            if ((candidateGreen3P || candidateGreen1P) &&
                ringGreenRatio < MaxRingGreenRatio &&
                haloGreen1P >= haloRed1P)
            {
                bool isHalo = !candidateGreen3P || (haloGreen1P >= strictGreen3P + 4);
                return new ReticleDetectionResult(ReticleState.AllyGreen, isHalo, haloGreen1P, ringGreenRatio);
            }

            if (candidateRed3P || candidateRed1P)
            {
                bool localizedContrast = ringRedRatio < MaxRingRedRatio;

                // Close-range enemies wearing orange/red outfits (e.g., prison jumpsuit or red jacket) or blood tint
                // can push ringRedRatio above 0.24; accept if a localized bright neon-red reticle core (3..16 px)
                // clearly stands out in redness/brightness compared to the surrounding ring (unlike a flat red car/wall).
                bool standsOutOverRedOutfit = false;
                if (!localizedContrast && brightRed3P >= MinCorePixels3P && brightRed3P <= 16)
                {
                    float coreMeanR = brightRedSumR / brightRed3P;
                    float coreMeanRG = brightRedSumRG / brightRed3P;
                    float ringMeanR = ringSumR / ringTotal;
                    float ringMeanRG = ringSumRG / ringTotal;
                    standsOutOverRedOutfit = coreMeanR >= 0.84f &&
                                             ((coreMeanRG - ringMeanRG) >= 0.14f || (coreMeanR - ringMeanR) >= 0.14f);
                }

                if (localizedContrast || standsOutOverRedOutfit)
                {
                    bool isHalo = !candidateRed3P || (haloRed1P >= strictRed3P + 4);
                    return new ReticleDetectionResult(ReticleState.EnemyRed, isHalo, haloRed1P, ringRedRatio);
                }
            }

            return new ReticleDetectionResult(ReticleState.Neutral, false, 0, MathF.Max(ringRedRatio, ringGreenRatio));
        }

        private static bool IsNeonReticleRed(float r, float g, float b) =>
            r >= 0.74f &&
            (r - g) >= 0.42f &&
            (r - b) >= 0.34f &&
            g <= 0.48f &&
            b <= 0.54f;

        private static bool IsHaloReticleRed(float r, float g, float b) =>
            r >= 0.64f &&
            (r - g) >= 0.32f &&
            (r - b) >= 0.25f &&
            g <= 0.52f &&
            b <= 0.56f;

        private static bool IsNeonReticleGreen(float r, float g, float b) =>
            g >= 0.62f &&
            (g - r) >= 0.22f &&
            (g - b) >= 0.18f &&
            r <= 0.52f &&
            b <= 0.56f;

        private static bool IsHaloReticleGreen(float r, float g, float b) =>
            g >= 0.52f &&
            (g - r) >= 0.16f &&
            (g - b) >= 0.14f &&
            r <= 0.54f &&
            b <= 0.58f;

        private static bool IsWhiteReticleDot(float r, float g, float b) =>
            r >= 0.82f &&
            g >= 0.78f &&
            b >= 0.78f &&
            MathF.Abs(r - g) < 0.14f &&
            MathF.Abs(r - b) < 0.14f;
    }
}
