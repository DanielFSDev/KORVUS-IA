using Korvus.AILogic;
using Xunit;

namespace Korvus.Tests;

public sealed class EnemyReticleDetectorTests
{
    private static float[] MakeSolidRgb(int size, float r, float g, float b)
    {
        int plane = size * size;
        var buf = new float[plane * 3];
        for (int i = 0; i < plane; i++)
        {
            buf[i] = r;
            buf[plane + i] = g;
            buf[plane * 2 + i] = b;
        }
        return buf;
    }

    private static void SetPixel(float[] buf, int size, int x, int y, float r, float g, float b)
    {
        int plane = size * size;
        int idx = y * size + x;
        buf[idx] = r;
        buf[plane + idx] = g;
        buf[plane * 2 + idx] = b;
    }

    [Fact]
    public void DetectsNeonRedReticleDot_OnDarkOrNeutralBackground()
    {
        const int size = 320;
        var buf = MakeSolidRgb(size, 0.25f, 0.25f, 0.28f);

        // ROB RUN 2x2 red enemy reticle dot at (160..161, 162..163) with RGB (232, 75, 96)
        for (int y = 162; y <= 163; y++)
            for (int x = 160; x <= 161; x++)
                SetPixel(buf, size, x, y, 232f / 255f, 75f / 255f, 96f / 255f);

        Assert.True(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void RejectsWhiteReticleDot_WhenOffEnemy()
    {
        const int size = 320;
        var buf = MakeSolidRgb(size, 0.30f, 0.28f, 0.28f);

        // White reticle dot RGB (250, 232, 228)
        for (int y = 163; y <= 164; y++)
            for (int x = 159; x <= 160; x++)
                SetPixel(buf, size, x, y, 250f / 255f, 232f / 255f, 228f / 255f);

        Assert.False(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void RejectsSolidRedSurface_LikeRedCarHoodOrRedWall()
    {
        const int size = 320;
        // Entire region is neon red -> ring red ratio = 1.0 -> must be rejected!
        var buf = MakeSolidRgb(size, 230f / 255f, 75f / 255f, 95f / 255f);

        Assert.False(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void DetectsNeonRedReticleDot_OverCloseRangeOrangeJumpsuit()
    {
        const int size = 320;
        // Close-range orange prison jumpsuit fills the entire ring around the reticle
        var buf = MakeSolidRgb(size, 0.78f, 0.38f, 0.22f);

        // Localized 2x2 neon red reticle dot at (160..161, 162..163)
        for (int y = 162; y <= 163; y++)
            for (int x = 160; x <= 161; x++)
                SetPixel(buf, size, x, y, 232f / 255f, 75f / 255f, 96f / 255f);

        Assert.True(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void DetectsNeonRedReticleDot_OverCloseRangeRedJacket()
    {
        const int size = 320;
        // Close-range medium red jacket that itself passes IsNeonReticleRed
        var buf = MakeSolidRgb(size, 0.76f, 0.26f, 0.26f);

        // Localized 2x2 bright neon red reticle dot stands out in brightness above the jacket
        for (int y = 162; y <= 163; y++)
            for (int x = 160; x <= 161; x++)
                SetPixel(buf, size, x, y, 232f / 255f, 75f / 255f, 96f / 255f);

        Assert.True(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void DetectsNeonRedReticleDot_DespiteStrayMuzzleFlashWhitePixels()
    {
        const int size = 320;
        var buf = MakeSolidRgb(size, 0.25f, 0.25f, 0.28f);

        // 2x2 neon red reticle dot
        for (int y = 162; y <= 163; y++)
            for (int x = 160; x <= 161; x++)
                SetPixel(buf, size, x, y, 232f / 255f, 75f / 255f, 96f / 255f);

        // Stray white muzzle flash pixels adjacent inside core
        SetPixel(buf, size, 158, 162, 0.96f, 0.94f, 0.92f);
        SetPixel(buf, size, 159, 162, 0.95f, 0.93f, 0.91f);

        Assert.True(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }

    [Fact]
    public void RejectsUniformOrangeWall_WithoutRedReticleDot()
    {
        const int size = 320;
        var buf = MakeSolidRgb(size, 0.80f, 0.38f, 0.22f);

        Assert.False(EnemyReticleDetector.IsEnemyReticleActive(buf, size));
    }
}
