using Korvus.Casino;
using Xunit;

namespace Korvus.Tests;

public sealed class CasinoAntiAfkControllerTests
{
    private sealed class FakeAntiAfkEnv : ICasinoAntiAfkEnvironment
    {
        public bool Foreground = true;
        public double IdleSeconds = 120.0;
        public bool AutoBetting;
        public long TickMs = 1_000_000;
        public bool PulseResult = true;
        public int PulseCalls;

        public bool IsForeground(IntPtr hwnd) => Foreground;
        public double GetSystemIdleSeconds() => IdleSeconds;
        public bool IsAutoBettingActive() => AutoBetting;
        public long GetTickMs() => TickMs;

        public Task<bool> SendKeepAlivePulseAsync(CancellationToken ct)
        {
            PulseCalls++;
            return Task.FromResult(PulseResult);
        }
    }

    [Fact]
    public async Task DoesNotPulse_WhenDisabled_Unfocused_AutoBetting_OrNotIdle()
    {
        var env = new FakeAntiAfkEnv();
        var ctrl = new CasinoAntiAfkController(env);
        var settings = new CasinoSettings { AntiAfkEnabled = false, AntiAfkIntervalSeconds = 90 };

        Assert.False(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));

        settings.AntiAfkEnabled = true;
        env.Foreground = false;
        Assert.False(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));

        env.Foreground = true;
        env.AutoBetting = true;
        Assert.False(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));

        env.AutoBetting = false;
        env.IdleSeconds = 89.5;
        Assert.False(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));

        Assert.Equal(0, env.PulseCalls);
        Assert.Equal(0, ctrl.PulsesSent);
    }

    [Fact]
    public async Task PulsesOncePerInterval_WhenIdleAndFocused()
    {
        var env = new FakeAntiAfkEnv { IdleSeconds = 95.0, TickMs = 100_000 };
        var ctrl = new CasinoAntiAfkController(env);
        var settings = new CasinoSettings { AntiAfkEnabled = true, AntiAfkIntervalSeconds = 90 };

        Assert.True(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));
        Assert.Equal(1, env.PulseCalls);
        Assert.Equal(1, ctrl.PulsesSent);
        Assert.NotNull(ctrl.LastPulseAt);

        // Even if OS idle timer hasn't reset yet, cooldown blocks immediate re-pulse.
        env.TickMs += 10_000;
        Assert.False(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));
        Assert.Equal(1, env.PulseCalls);

        // After a full interval passes with the user still idle, pulses again.
        env.TickMs += 85_000;
        Assert.True(await ctrl.TryPulseIfIdleAsync(new IntPtr(10), settings, CancellationToken.None));
        Assert.Equal(2, env.PulseCalls);
        Assert.Equal(2, ctrl.PulsesSent);
    }

    [Fact]
    public void CasinoSettings_ClampsAndClonesAntiAfkInterval()
    {
        var s = new CasinoSettings { AntiAfkEnabled = true, AntiAfkIntervalSeconds = 10 };
        s.Normalize();
        Assert.Equal(30, s.AntiAfkIntervalSeconds);

        s.AntiAfkIntervalSeconds = 999;
        s.Normalize();
        Assert.Equal(240, s.AntiAfkIntervalSeconds);

        var clone = s.Clone();
        Assert.True(clone.AntiAfkEnabled);
        Assert.Equal(240, clone.AntiAfkIntervalSeconds);
    }
}
