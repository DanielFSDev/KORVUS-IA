using Korvus.Other;

namespace InputLogic
{
    internal readonly record struct RecoilWeaponProfile(
        string Name,
        double PullDownPxPerSec,
        double PullXPerSec,
        double StartDelayMs,
        double RampMs);

    internal sealed class RecoilControlManager
    {
        private static readonly RecoilWeaponProfile DisabledProfile = new("Sem RCS", 0.0, 0.0, 0.0, 1.0);
        private static readonly RecoilWeaponProfile DefaultAutoProfile = new("Padrão Auto", 115.0, 0.0, 45.0, 120.0);
        private static readonly RecoilWeaponProfile Kl545Profile = new("KL545", 135.0, 0.0, 40.0, 120.0);
        private static readonly RecoilWeaponProfile SmgProfile = new("SMG", 95.0, 0.0, 35.0, 100.0);
        private static readonly RecoilWeaponProfile HeavyRifleProfile = new("Rifle", 145.0, 0.0, 45.0, 130.0);

        private double _firingMs;
        private double _residualX;
        private double _residualY;

        private static string _currentWeaponKey = "";
        public static string CurrentWeaponKey
        {
            get => Volatile.Read(ref _currentWeaponKey);
            set => Volatile.Write(ref _currentWeaponKey, value ?? "");
        }

        public double FiringDurationMs => _firingMs;

        public static RecoilWeaponProfile ResolveProfile(string? rawItemInHands)
        {
            if (string.IsNullOrWhiteSpace(rawItemInHands))
                return DefaultAutoProfile;

            string low = rawItemInHands.Trim().ToLowerInvariant();
            var (kind, _) = RobRunSessionInfo.ClassifyHeldItem(low);

            if (kind is RobRunHeldItemKind.SemiAutoWeapon or RobRunHeldItemKind.Consumable or RobRunHeldItemKind.Utility)
                return DisabledProfile;

            if (low.StartsWith("kl545", StringComparison.Ordinal) ||
                low.StartsWith("rc556", StringComparison.Ordinal))
                return Kl545Profile;

            if (low.StartsWith("cb45", StringComparison.Ordinal) ||
                low.StartsWith("mp5", StringComparison.Ordinal) ||
                low.StartsWith("mp7", StringComparison.Ordinal) ||
                low.StartsWith("ump", StringComparison.Ordinal) ||
                low.StartsWith("p90", StringComparison.Ordinal) ||
                low.StartsWith("uzi", StringComparison.Ordinal) ||
                low.StartsWith("mac", StringComparison.Ordinal) ||
                low.StartsWith("vector", StringComparison.Ordinal) ||
                low.StartsWith("bizon", StringComparison.Ordinal) ||
                low.StartsWith("pp19", StringComparison.Ordinal) ||
                low.Contains("smg", StringComparison.Ordinal))
                return SmgProfile;

            if (kind == RobRunHeldItemKind.AutomaticWeapon)
                return HeavyRifleProfile;

            return DefaultAutoProfile;
        }

        public (int MoveX, int MoveY) ComputeStep(
            bool isFiring,
            bool rcsEnabled,
            double strengthPercent,
            string? weaponKey,
            double dtSeconds)
        {
            if (!isFiring || !rcsEnabled || strengthPercent <= 0.0 || dtSeconds <= 0.0)
            {
                Reset();
                return (0, 0);
            }

            var profile = ResolveProfile(weaponKey);
            if (profile.PullDownPxPerSec <= 0.0 && Math.Abs(profile.PullXPerSec) <= 0.0)
            {
                _firingMs += dtSeconds * 1000.0;
                return (0, 0);
            }

            double clampedDt = Math.Clamp(dtSeconds, 0.001, 0.05);
            _firingMs += clampedDt * 1000.0;

            if (_firingMs < profile.StartDelayMs)
                return (0, 0);

            double ramp = profile.RampMs > 0.0
                ? Math.Clamp((_firingMs - profile.StartDelayMs) / profile.RampMs, 0.0, 1.0)
                : 1.0;

            double scale = Math.Clamp(strengthPercent / 100.0, 0.0, 2.5);
            double dx = profile.PullXPerSec * clampedDt * ramp * scale + _residualX;
            double dy = profile.PullDownPxPerSec * clampedDt * ramp * scale + _residualY;

            int moveX = (int)Math.Truncate(dx);
            int moveY = (int)Math.Truncate(dy);
            _residualX = dx - moveX;
            _residualY = dy - moveY;

            return (moveX, moveY);
        }

        public void Reset()
        {
            _firingMs = 0.0;
            _residualX = 0.0;
            _residualY = 0.0;
        }
    }
}
