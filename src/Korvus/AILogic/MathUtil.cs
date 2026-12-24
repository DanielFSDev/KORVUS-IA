using Korvus.AILogic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;

namespace AILogic
{
    public static class MathUtil
    {
        public static Func<double[], double[], double> L2Norm_Squared_Double = (x, y) =>
        {
            if (x.Length != y.Length)
                throw new ArgumentException("x and y must have the same length");

            double dist = 0.0;
            for (int i = 0; i < x.Length; i++)
            {
                dist += (x[i] - y[i]) * (x[i] - y[i]);
            }

            return dist;
        };

        public static int CalculateNumDetections(int imageSize)
        {

            int stride8 = imageSize / 8;
            int stride16 = imageSize / 16;
            int stride32 = imageSize / 32;

            return (stride8 * stride8) + (stride16 * stride16) + (stride32 * stride32);
        }

        private static readonly float[] _byteToFloatLut = CreateByteToFloatLut();
        private static float[] CreateByteToFloatLut()
        {
            var lut = new float[256];
            for (int i = 0; i < 256; i++)
                lut[i] = i / 255f;
            return lut;
        }

        public static unsafe void BitmapToFloatArrayInPlace(Bitmap image, float[] result, int IMAGE_SIZE)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            if (result == null) throw new ArgumentNullException(nameof(result));

            int width = IMAGE_SIZE;
            int height = IMAGE_SIZE;
            int totalPixels = width * height;

            if (result.Length != 3 * totalPixels)
                throw new ArgumentException($"result must be length {3 * totalPixels}", nameof(result));

            var rect = new Rectangle(0, 0, width, height);

            // Force 32bpp so the 4-bytes-per-pixel scan below is always valid (24bpp sources would misread rows).
            var bmpData = image.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* basePtr = (byte*)bmpData.Scan0;
                int stride = bmpData.Stride;

                // Bottom-up bitmaps (negative stride) would otherwise be read flipped vertically.
                if (stride < 0)
                {
                    basePtr += (long)(height - 1) * stride;
                    stride = -stride;
                }

                const int bytesPerPixel = 4;
                const int pixelsPerIteration = 4;

                int rOffset = 0;
                int gOffset = totalPixels;
                int bOffset = totalPixels * 2;

                fixed (float* dest = result)
                {
                    float* rPtr = dest + rOffset;
                    float* gPtr = dest + gOffset;
                    float* bPtr = dest + bOffset;

                    Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (y) =>
                    {
                        byte* row = basePtr + (long)y * stride;
                        int rowStart = y * width;
                        int x = 0;

                        int widthLimit = width - pixelsPerIteration + 1;

                        for (; x < widthLimit; x += pixelsPerIteration)
                        {
                            int baseIdx = rowStart + x;
                            byte* p = row + (x * bytesPerPixel);

                            bPtr[baseIdx] = _byteToFloatLut[p[0]];
                            gPtr[baseIdx] = _byteToFloatLut[p[1]];
                            rPtr[baseIdx] = _byteToFloatLut[p[2]];

                            bPtr[baseIdx + 1] = _byteToFloatLut[p[4]];
                            gPtr[baseIdx + 1] = _byteToFloatLut[p[5]];
                            rPtr[baseIdx + 1] = _byteToFloatLut[p[6]];

                            bPtr[baseIdx + 2] = _byteToFloatLut[p[8]];
                            gPtr[baseIdx + 2] = _byteToFloatLut[p[9]];
                            rPtr[baseIdx + 2] = _byteToFloatLut[p[10]];

                            bPtr[baseIdx + 3] = _byteToFloatLut[p[12]];
                            gPtr[baseIdx + 3] = _byteToFloatLut[p[13]];
                            rPtr[baseIdx + 3] = _byteToFloatLut[p[14]];

                            p += 16;
                        }

                        for (; x < width; x++)
                        {
                            int idx = rowStart + x;
                            byte* p = row + (x * bytesPerPixel);

                            bPtr[idx] = _byteToFloatLut[p[0]];
                            gPtr[idx] = _byteToFloatLut[p[1]];
                            rPtr[idx] = _byteToFloatLut[p[2]];
                        }
                    });
                }
            }
            finally
            {
                image.UnlockBits(bmpData);
            }
        }
    }
}
