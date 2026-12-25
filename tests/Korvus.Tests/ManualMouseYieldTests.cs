using InputLogic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit;

namespace Korvus.Tests;

public sealed class ManualMouseYieldTests
{
    private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;
    private static long Ms(double ms) => (long)Math.Round(ms * TicksPerMs);

    [Fact]
    public void SmallHandJitter_DoesNotTriggerYield()
    {
        var tracker = new ManualMouseYieldTracker();
        long t = Ms(1_000);

        tracker.RecordPhysicalMoveAt(1, 0, 150.0, t);
        tracker.RecordPhysicalMoveAt(0, -2, 150.0, t + Ms(10));
        tracker.RecordPhysicalMoveAt(-1, 1, 150.0, t + Ms(20));

        Assert.False(tracker.IsYieldingAt(t + Ms(25), out double rem));
        Assert.Equal(0.0, rem);
    }

    [Fact]
    public void SingleFastFlick_TriggersYieldAndExpiresAfterDuration()
    {
        var tracker = new ManualMouseYieldTracker();
        long t = Ms(10_000);

        tracker.RecordPhysicalMoveAt(10, 0, 150.0, t);

        Assert.True(tracker.IsYieldingAt(t + Ms(50), out double rem));
        Assert.InRange(rem, 95.0, 105.0);

        Assert.False(tracker.IsYieldingAt(t + Ms(155), out double expiredRem));
        Assert.Equal(0.0, expiredRem);
    }

    [Fact]
    public void AccumulatedBurstWithinWindow_TriggersAndExtendsWhileMoving()
    {
        var tracker = new ManualMouseYieldTracker();
        long t = Ms(20_000);

        // 3 moves of 5px each within 30ms -> 15px >= 12px triggers 150ms yield
        tracker.RecordPhysicalMoveAt(5, 0, 150.0, t);
        tracker.RecordPhysicalMoveAt(5, 0, 150.0, t + Ms(10));
        Assert.False(tracker.IsYieldingAt(t + Ms(12), out _));

        tracker.RecordPhysicalMoveAt(5, 0, 150.0, t + Ms(20));
        Assert.True(tracker.IsYieldingAt(t + Ms(25), out _));

        // Continued deliberate movement at +100ms extends yield smoothly
        tracker.RecordPhysicalMoveAt(5, 0, 150.0, t + Ms(100));
        Assert.True(tracker.IsYieldingAt(t + Ms(200), out double rem));
        Assert.InRange(rem, 45.0, 55.0);

        Assert.False(tracker.IsYieldingAt(t + Ms(260), out _));
    }

    [Fact]
    public void Reset_ClearsActiveYield()
    {
        var tracker = new ManualMouseYieldTracker();
        long t = Ms(30_000);

        tracker.RecordPhysicalMoveAt(20, 0, 150.0, t);
        Assert.True(tracker.IsYieldingAt(t + Ms(10), out _));

        tracker.Reset();
        Assert.False(tracker.IsYieldingAt(t + Ms(10), out _));
    }

    [Fact]
    public void Win32RawInputStructs_HaveExactExpectedFieldOffsets()
    {
        if (IntPtr.Size == 8)
        {
            Assert.Equal(24, Marshal.SizeOf<RawMouseInputListener.RAWINPUTHEADER>());
            Assert.Equal(24, Marshal.SizeOf<RawMouseInputListener.RAWMOUSE>());
            Assert.Equal(48, Marshal.SizeOf<RawMouseInputListener.RAWINPUT_MOUSE>());
        }

        Assert.Equal(12, Marshal.OffsetOf<RawMouseInputListener.RAWMOUSE>("lLastX").ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<RawMouseInputListener.RAWMOUSE>("lLastY").ToInt32());
    }
}
