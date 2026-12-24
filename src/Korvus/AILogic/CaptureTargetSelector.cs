using System.Drawing;

namespace Korvus.AILogic
{
    internal static class CaptureTargetSelector
    {
        internal static Rectangle SelectDetectionBox(
            string detectionAreaType,
            int imageSize,
            Rectangle displayBounds,
            Point mousePosition,
            bool mouseOnCurrentDisplay)
        {
            int centerX;
            int centerY;

            if (detectionAreaType == "Closest to Mouse" && mouseOnCurrentDisplay)
            {
                centerX = mousePosition.X;
                centerY = mousePosition.Y;
            }
            else
            {
                centerX = displayBounds.Left + (displayBounds.Width / 2);
                centerY = displayBounds.Top + (displayBounds.Height / 2);
            }

            int left = centerX - imageSize / 2;
            int top = centerY - imageSize / 2;

            if (displayBounds.Width >= imageSize)
            {
                int maxLeft = displayBounds.Left + displayBounds.Width - imageSize;
                left = Math.Clamp(left, displayBounds.Left, maxLeft);
            }
            else if (displayBounds.Width > 0)
            {
                // Display smaller than the capture box: keep the box centered on the display origin
                // instead of a negative-origin rect that reads outside the display.
                left = displayBounds.Left + (displayBounds.Width - imageSize) / 2;
            }

            if (displayBounds.Height >= imageSize)
            {
                int maxTop = displayBounds.Top + displayBounds.Height - imageSize;
                top = Math.Clamp(top, displayBounds.Top, maxTop);
            }
            else if (displayBounds.Height > 0)
            {
                top = displayBounds.Top + (displayBounds.Height - imageSize) / 2;
            }

            return new Rectangle(left, top, imageSize, imageSize);
        }
    }
}
