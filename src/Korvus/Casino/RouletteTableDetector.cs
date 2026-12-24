namespace Korvus.Casino
{
    /// <summary>
    /// Reads the roulette table state straight from the captured frame, so clicks are only sent while the game accepts bets.
    /// After a result the camera stays on the wheel, then shows the old chips and winners; bets only open ~11s later,
    /// when the "20S" countdown appears above the table.
    /// </summary>
    internal static class RouletteTableDetector
    {
        // Measured on 477 real 1920x1080 frames: countdown white ratio >= 0.126 with bets open and <= 0.013 otherwise.
        // Chips and the winners banner may cover many cells, so only a few of each color are required. Asking for both
        // colors also rejects dark scenes that happen to have white text at the top.
        private const int MinAlignedCellsPerColor = 5;
        private const double MinCountdownWhiteRatio = 0.05;
        private const int MinTotalBetChangedSamples = 6;

        public static bool IsBettingOpen(CapturedWindowFrame frame) =>
            GetCountdownWhiteRatio(frame) >= MinCountdownWhiteRatio &&
            CountAlignedNumberCells(frame) is { Red: >= MinAlignedCellsPerColor, Black: >= MinAlignedCellsPerColor };

        /// <summary>How many red and black number cells show their expected color at the exact spot where clicks would land.</summary>
        public static (int Red, int Black) CountAlignedNumberCells(CapturedWindowFrame frame)
        {
            if (!HasUsablePixels(frame))
                return (0, 0);

            int halfW = Math.Max(4, (int)(frame.Width * 0.0156));
            int halfH = Math.Max(4, (int)(frame.Height * 0.0245));
            int stepX = Math.Max(1, halfW / 8);
            int stepY = Math.Max(1, halfH / 7);
            int alignedRed = 0, alignedBlack = 0;

            for (int n = 1; n <= 36; n++)
            {
                var (nx, ny) = RouletteCore.TableCoordsNorm[n.ToString(System.Globalization.CultureInfo.InvariantCulture)];
                int cx = (int)(nx * frame.Width);
                int cy = (int)(ny * frame.Height);
                int red = 0, dark = 0, total = 0;

                for (int y = Math.Max(0, cy - halfH); y <= Math.Min(frame.Height - 1, cy + halfH); y += stepY)
                {
                    for (int x = Math.Max(0, cx - halfW); x <= Math.Min(frame.Width - 1, cx + halfW); x += stepX)
                    {
                        var (r, g, b) = GetRgb(frame, x, y);
                        total++;
                        if (r > 110 && r > g + 60 && r > b + 50) red++;
                        else if (r < 75 && g < 75 && b < 75) dark++;
                    }
                }

                bool expectRed = RouletteCore.RedNumbers.Contains(n);
                int expected = expectRed ? red : dark;
                int opposite = expectRed ? dark : red;
                if (expected > total * 0.30 && expected > opposite)
                {
                    if (expectRed) alignedRed++;
                    else alignedBlack++;
                }
            }

            return (alignedRed, alignedBlack);
        }

        public static double GetCountdownWhiteRatio(CapturedWindowFrame frame)
        {
            if (!HasUsablePixels(frame))
                return 0.0;

            int x0 = (int)(frame.Width * 0.469), x1 = (int)(frame.Width * 0.531);
            int y0 = (int)(frame.Height * 0.0463), y1 = (int)(frame.Height * 0.100);
            int white = 0, total = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    var (r, g, b) = GetRgb(frame, x, y);
                    total++;
                    if (r > 200 && g > 200 && b > 200) white++;
                }
            }
            return total > 0 ? white / (double)total : 0.0;
        }

        /// <summary>Yellow-text mask of the "Aposta total" panel. It must change when the game registers a new chip.</summary>
        public static bool[] ReadTotalBetMask(CapturedWindowFrame frame)
        {
            if (!HasUsablePixels(frame))
                return Array.Empty<bool>();

            int x0 = (int)(frame.Width * 0.840), x1 = (int)(frame.Width * 0.978);
            int y0 = (int)(frame.Height * 0.138), y1 = (int)(frame.Height * 0.172);
            var mask = new bool[(x1 - x0) * (y1 - y0)];
            int i = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    var (r, g, b) = GetRgb(frame, x, y);
                    mask[i++] = r > 190 && g > 130 && b < 110;
                }
            }
            return mask;
        }

        public static bool HasTotalBetChanged(bool[] before, bool[] after)
        {
            if (before.Length == 0 || before.Length != after.Length)
                return true; // Cannot compare (window resized): never claim that the bet was refused.

            int changed = 0;
            for (int i = 0; i < before.Length; i++)
            {
                if (before[i] != after[i] && ++changed >= MinTotalBetChangedSamples)
                    return true;
            }
            return false;
        }

        private static bool HasUsablePixels(CapturedWindowFrame frame) =>
            frame.Width >= 200 && frame.Height >= 200 && frame.BgraPixels.Length >= frame.Width * frame.Height * 4;

        private static (int R, int G, int B) GetRgb(CapturedWindowFrame frame, int x, int y)
        {
            int i = (y * frame.Width + x) * 4;
            if (i + 3 >= frame.BgraPixels.Length)
                return (0, 0, 0);
            return (frame.BgraPixels[i + 2], frame.BgraPixels[i + 1], frame.BgraPixels[i]);
        }
    }
}
