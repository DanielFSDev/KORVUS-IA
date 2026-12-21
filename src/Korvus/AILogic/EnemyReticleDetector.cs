namespace Korvus.AILogic
{
    internal enum ReticleState
    {
        Neutral = 0,
        EnemyRed = 1,
        AllyGreen = 2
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
        private const int ThirdPersonOffsetY = 2;
        private const int CoreHalfSize = 4;       // 9x9 scan covering both 1st-person (cy) & 3rd-person (cy+2)
        private const int RingInnerSq = 49;       // radius 7px
        private const int RingOuterSq = 121;      // radius 11px
        private const int MinCorePixels3P = 3;
        private const int MinCorePixels1P = 4;
        private const float MaxRingRedRatio = 0.24f;
        private const float MaxRingGreenRatio = 0.22f;

        internal static bool IsEnemyReticleActive(float[]? chwRgb, int imageSize) =>
            DetectReticle(chwRgb, imageSize).State == ReticleState.EnemyRed;

        internal static ReticleDetectionResult DetectReticle(float[]? chwRgb, int imageSize)
        {
            if (chwRgb == null || imageSize < 32)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int plane = imageSize * imageSize;
            if (chwRgb.Length < plane * 3)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int cx = imageSize / 2;
            int cy3P = (imageSize / 2) + ThirdPersonOffsetY;
            int cyMid = (imageSize / 2) + 1;

            if (cx < 14 || cyMid < 14 || cx + 14 >= imageSize || cyMid + 14 >= imageSize)
                return new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);

            int strictRed3P = 0;
            int strictGreen3P = 0;
            int haloRed1P = 0;
            int haloGreen1P = 0;
            int coreWhite = 0;

            for (int y = cyMid - CoreHalfSize; y <= cyMid + CoreHalfSize; y++)
            {
                int rowOffset = y * imageSize;
                bool in3PCoreY = y >= cy3P - 3 && y <= cy3P + 3;
                bool inWhiteY = y >= cy3P - 2 && y <= cy3P + 3;

                for (int x = cx - CoreHalfSize; x <= cx + CoreHalfSize; x++)
                {
                    int idx = rowOffset + x;
                    float r = chwRgb[idx];
                    float g = chwRgb[plane + idx];
                    float b = chwRgb[plane * 2 + idx];

                    bool in3PCore = in3PCoreY && x >= cx - 3 && x <= cx + 3;

                    if (IsNeonReticleRed(r, g, b))
                    {
                        if (in3PCore) strictRed3P++;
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
                    else if (inWhiteY && x >= cx - 2 && x <= cx + 2 && IsWhiteReticleDot(r, g, b))
                    {
                        coreWhite++;
                    }
                }
            }

            if (coreWhite > 0)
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

            for (int dy = -11; dy <= 11; dy++)
            {
                int y = cyMid + dy;
                int rowOffset = y * imageSize;
                int dy2 = dy * dy;

                for (int dx = -11; dx <= 11; dx++)
                {
                    int d2 = (dx * dx) + dy2;
                    if (d2 < RingInnerSq || d2 > RingOuterSq)
                        continue;

                    ringTotal++;
                    int idx = rowOffset + (cx + dx);
                    float r = chwRgb[idx];
                    float g = chwRgb[plane + idx];
                    float b = chwRgb[plane * 2 + idx];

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

            if ((candidateRed3P || candidateRed1P) && ringRedRatio < MaxRingRedRatio)
            {
                bool isHalo = !candidateRed3P || (haloRed1P >= strictRed3P + 4);
                return new ReticleDetectionResult(ReticleState.EnemyRed, isHalo, haloRed1P, ringRedRatio);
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
