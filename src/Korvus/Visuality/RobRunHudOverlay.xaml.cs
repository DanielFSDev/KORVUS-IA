using Korvus.Class;
using Korvus.Other;
using Korvus.Theme;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Korvus.Visuality
{
    public partial class RobRunHudOverlay : Window
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private const double RightMarginDip = 12.0;
        private const double DefaultTopOffsetDip = 148.0;
        private const double MinCardOpacity = 0.22;
        private const double MaxCardOpacity = 0.92;

        private static readonly Brush DotOnline = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush DotWarn = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush DotRepeated = Freeze(Color.FromRgb(0xF9, 0x73, 0x16));
        private static readonly Brush DotDanger = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush DotOffline = Freeze(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

        private static readonly Brush CardBorderDefault = Freeze(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        private static readonly Brush CardBorderMoveMode = Freeze(Color.FromArgb(0xCC, 0x38, 0xBD, 0xF8));
        private static readonly Brush CardBorderRepeated = Freeze(Color.FromArgb(0x88, 0xF9, 0x73, 0x16));
        private static readonly Brush CardBorderDanger = Freeze(Color.FromArgb(0x99, 0xEF, 0x44, 0x44));
        private static readonly Brush CardBorderWarn = Freeze(Color.FromArgb(0x7A, 0xF5, 0x9E, 0x0B));

        private static readonly Brush BadgeRepeatedBg = Freeze(Color.FromArgb(0x38, 0xF9, 0x73, 0x16));
        private static readonly Brush BadgeRepeatedBorder = Freeze(Color.FromArgb(0xBB, 0xF9, 0x73, 0x16));
        private static readonly Brush BadgeRepeatedFg = Freeze(Color.FromRgb(0xFF, 0xD6, 0xA5));

        private static readonly Brush BadgeDangerBg = Freeze(Color.FromArgb(0x40, 0xEF, 0x44, 0x44));
        private static readonly Brush BadgeDangerBorder = Freeze(Color.FromArgb(0xCC, 0xEF, 0x44, 0x44));
        private static readonly Brush BadgeDangerFg = Freeze(Color.FromRgb(0xFE, 0xCA, 0xCA));

        private static readonly Brush BadgeWarnBg = Freeze(Color.FromArgb(0x36, 0xF5, 0x9E, 0x0B));
        private static readonly Brush BadgeWarnBorder = Freeze(Color.FromArgb(0xBB, 0xF5, 0x9E, 0x0B));
        private static readonly Brush BadgeWarnFg = Freeze(Color.FromRgb(0xFD, 0xE6, 0x8A));

        private static readonly Brush BadgePausedBg = Freeze(Color.FromArgb(0x38, 0x38, 0xBD, 0xF8));
        private static readonly Brush BadgePausedBorder = Freeze(Color.FromArgb(0xAA, 0x38, 0xBD, 0xF8));
        private static readonly Brush BadgePausedFg = Freeze(Color.FromRgb(0xBA, 0xE6, 0xFD));

        private static readonly Brush RoleCivilBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly Brush RoleRobberBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
        private static readonly Brush RoleCopBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush RoleSettlerBrush = Freeze(Color.FromRgb(0xC0, 0x84, 0xFC));
        private static readonly Brush MutedTextBrush = Freeze(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
        private static readonly Brush TimerReadyBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly Brush TimerActiveBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
        private static readonly Brush WeaponAutoBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly Brush WeaponSemiBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
        private static readonly Brush WeaponConsumableBrush = Freeze(Color.FromRgb(0xC0, 0x84, 0xFC));
        private static readonly Brush AiActiveBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush AiPausedBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));

        private bool _windowFlagsApplied;
        private bool _isMoveMode;
        private DateTime _flashNoticeUntilUtc = DateTime.MinValue;
        private string _flashNoticeMessage = "";

        public bool IsMoveMode => _isMoveMode;
        public event Action<bool>? MoveModeChanged;

        public RobRunHudOverlay()
        {
            InitializeComponent();
            ThemeManager.ExcludeWindowFromBackground(this);
            DisplayManager.DisplayChanged += OnDisplayChanged;
            SourceInitialized += (_, _) =>
            {
                ApplyWindowFlags();
                ApplySavedOpacity();
                ApplySavedOrDefaultPosition();
            };
        }

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void ApplyWindowFlags()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            ClickThroughOverlay.SetInteractiveOverlay(hwnd, interactive: _isMoveMode, excludeFromCapture: true);
            _windowFlagsApplied = true;
        }

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {
            if (Application.Current?.Dispatcher == null) return;
            Application.Current.Dispatcher.BeginInvoke(ApplySavedOrDefaultPosition);
        }

        public void SetMoveMode(bool enabled)
        {
            if (_isMoveMode == enabled) return;
            _isMoveMode = enabled;

            IsHitTestVisible = enabled;
            Cursor = enabled ? Cursors.SizeAll : Cursors.Arrow;
            MoveModeBanner.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ClickThroughOverlay.SetInteractiveOverlay(hwnd, interactive: enabled, excludeFromCapture: true);
            }

            if (enabled)
            {
                HudCard.BorderBrush = CardBorderMoveMode;
            }
            else
            {
                SaveCurrentPosition();
            }

            MoveModeChanged?.Invoke(enabled);
        }

        public void ResetPositionAndOpacity()
        {
            Dictionary.sliderSettings["RobRunHudX"] = -1.0;
            Dictionary.sliderSettings["RobRunHudY"] = DefaultTopOffsetDip;
            Dictionary.sliderSettings["RobRunHudOpacity"] = 0.45;
            ApplySavedOpacity();
            ApplySavedOrDefaultPosition();
            Korvus.MainWindow.RequestAutoSave();
        }

        public void ShowFlashNotice(string message, double durationSeconds = 3.0)
        {
            _flashNoticeMessage = message;
            _flashNoticeUntilUtc = DateTime.UtcNow.AddSeconds(Math.Max(1.0, durationSeconds));
            FlashNoticeText.Text = message;
            FlashNoticeBanner.Visibility = Visibility.Visible;
        }

        private void ApplySavedOpacity()
        {
            double op = 0.45;
            if (Dictionary.sliderSettings.TryGetValue("RobRunHudOpacity", out var rawOp))
            {
                try { op = Convert.ToDouble((object)rawOp, CultureInfo.InvariantCulture); } catch { }
            }
            op = Math.Clamp(op, MinCardOpacity, MaxCardOpacity);
            byte alpha = (byte)Math.Round(op * 255.0);
            HudCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0B, 0x0E, 0x16));
        }

        private (double leftDip, double topDip, double widthDip, double heightDip) GetActiveMonitorDipBounds()
        {
            double dpiScaleX = DisplayManager.CurrentDpiScaleX;
            double dpiScaleY = DisplayManager.CurrentDpiScaleY;

            if (dpiScaleX <= 0.1 || dpiScaleY <= 0.1)
            {
                dpiScaleX = 1.0;
                dpiScaleY = 1.0;
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    var m = source.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0.1) dpiScaleX = m.M11;
                    if (m.M22 > 0.1) dpiScaleY = m.M22;
                }
            }

            if (DisplayManager.ScreenWidth > 0 && DisplayManager.ScreenHeight > 0)
            {
                return DisplayScaleMath.PhysicalBoundsToDip(
                    DisplayManager.ScreenLeft,
                    DisplayManager.ScreenTop,
                    DisplayManager.ScreenWidth,
                    DisplayManager.ScreenHeight,
                    dpiScaleX,
                    dpiScaleY);
            }

            return (0.0, 0.0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplySavedOrDefaultPosition();
        }

        public void ApplySavedOrDefaultPosition()
        {
            if (_isMoveMode) return;
            try
            {
                var (monLeft, monTop, monW, monH) = GetActiveMonitorDipBounds();
                double cardWidth = ActualWidth > 0 ? ActualWidth : Width;
                double cardHeight = ActualHeight > 0 ? ActualHeight : 140.0;

                double savedX = -1.0;
                double savedY = DefaultTopOffsetDip;
                if (Dictionary.sliderSettings.TryGetValue("RobRunHudX", out var rawX))
                {
                    try { savedX = Convert.ToDouble((object)rawX, CultureInfo.InvariantCulture); } catch { }
                }
                if (Dictionary.sliderSettings.TryGetValue("RobRunHudY", out var rawY))
                {
                    try { savedY = Convert.ToDouble((object)rawY, CultureInfo.InvariantCulture); } catch { }
                }

                if (savedX >= 0)
                {
                    Left = Math.Clamp(savedX, monLeft, monLeft + Math.Max(0, monW - cardWidth));
                    Top = Math.Clamp(savedY, monTop, monTop + Math.Max(0, monH - cardHeight));
                }
                else
                {
                    Left = monLeft + Math.Max(0, monW - cardWidth - RightMarginDip);
                    Top = monTop + Math.Clamp(savedY, 0, Math.Max(0, monH - cardHeight));
                }
            }
            catch
            {
            }
        }

        private void SaveCurrentPosition()
        {
            try
            {
                Dictionary.sliderSettings["RobRunHudX"] = Math.Round(Left, 1);
                Dictionary.sliderSettings["RobRunHudY"] = Math.Round(Top, 1);
                Korvus.MainWindow.RequestAutoSave();
            }
            catch
            {
            }
        }

        public void EnsureTopmostNoActivate()
        {
            if (_isMoveMode) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }

        internal void UpdateHud(RobRunSessionInfo info, RobRunFarmSnapshot? farm, string aiStatusText, bool aiPaused, RobRunRosterSnapshot? roster = null, string? loadedModel = null)
        {
            if (!IsVisible)
                return;

            if (!_windowFlagsApplied)
                ApplyWindowFlags();

            ApplySavedOpacity();
            ApplySavedOrDefaultPosition();
            EnsureTopmostNoActivate();

            bool loadingAlert = info.GameRunning && info.GameState == RobRunGameState.Loading;
            bool disconnectAlert = info.GameRunning && info.HasDisconnectAlert && !info.InRoom && !loadingAlert;
            bool menuPausedAlert = info.GameRunning && info.GameState == RobRunGameState.InMenu && !info.InRoom && !disconnectAlert;
            bool repeatedAlert = info.GameRunning && info.InRoom && info.IsRepeatedRoom;
            bool policeFullAlert = info.GameRunning && info.InRoom && info.PoliceSlotsFull;
            bool highPingAlert = info.GameRunning && info.IsHighPing;

            StatusDot.Fill = disconnectAlert
                ? DotDanger
                : repeatedAlert
                    ? DotRepeated
                    : (policeFullAlert || highPingAlert)
                        ? DotWarn
                        : info.InRoom
                            ? DotOnline
                            : (info.GameRunning ? DotWarn : DotOffline);

            HudCard.BorderBrush = _isMoveMode
                ? CardBorderMoveMode
                : disconnectAlert
                    ? CardBorderDanger
                    : repeatedAlert
                        ? CardBorderRepeated
                        : (policeFullAlert || highPingAlert)
                            ? CardBorderWarn
                            : CardBorderDefault;

            DurationText.Text = info.SessionDuration.HasValue
                ? RobRunSessionFormat.FormatDuration(info.SessionDuration.Value)
                : "";

            string badge = info.AlertBadgeText;
            if (string.IsNullOrEmpty(badge))
            {
                AlertBadge.Visibility = Visibility.Collapsed;
            }
            else
            {
                AlertBadgeText.Text = badge;
                if (disconnectAlert)
                {
                    AlertBadge.Background = BadgeDangerBg;
                    AlertBadge.BorderBrush = BadgeDangerBorder;
                    AlertBadgeText.Foreground = BadgeDangerFg;
                }
                else if (loadingAlert || menuPausedAlert)
                {
                    AlertBadge.Background = BadgePausedBg;
                    AlertBadge.BorderBrush = BadgePausedBorder;
                    AlertBadgeText.Foreground = BadgePausedFg;
                }
                else if (repeatedAlert)
                {
                    AlertBadge.Background = BadgeRepeatedBg;
                    AlertBadge.BorderBrush = BadgeRepeatedBorder;
                    AlertBadgeText.Foreground = BadgeRepeatedFg;
                }
                else
                {
                    AlertBadge.Background = BadgeWarnBg;
                    AlertBadge.BorderBrush = BadgeWarnBorder;
                    AlertBadgeText.Foreground = BadgeWarnFg;
                }
                AlertBadge.Visibility = Visibility.Visible;
            }

            if (!info.GameRunning)
                RoomText.Text = "Jogo fechado";
            else if (loadingAlert)
                RoomText.Text = "Carregando mapa...";
            else if (info.InRoom && !string.IsNullOrEmpty(info.RoomId))
                RoomText.Text = info.RoomId;
            else if (disconnectAlert)
                RoomText.Text = string.IsNullOrEmpty(info.RoomId) ? "Desconectado" : $"Queda ({info.RoomId})";
            else if (menuPausedAlert)
                RoomText.Text = "No menu";
            else
                RoomText.Text = "Fora de sala";

            var netParts = new List<string>(3);
            if (!string.IsNullOrEmpty(info.Region)) netParts.Add(info.Region);
            if (info.PingMs.HasValue) netParts.Add($"{info.PingMs.Value}ms");
            if (info.LastMapLoadSeconds.HasValue)
                netParts.Add(string.Create(CultureInfo.InvariantCulture, $"Load {info.LastMapLoadSeconds.Value:F1}s"));
            NetworkText.Text = netParts.Count > 0 ? string.Join(" • ", netParts) : "—";

            string roleDisplay = info.CurrentRoleDisplay;
            if (!info.InRoom || string.IsNullOrEmpty(roleDisplay))
            {
                RoleText.Text = "—";
                RoleText.Foreground = MutedTextBrush;
            }
            else
            {
                RoleText.Text = roleDisplay;
                RoleText.Foreground = roleDisplay switch
                {
                    "Civil" => RoleCivilBrush,
                    "Criminoso" => RoleRobberBrush,
                    "Policial" => RoleCopBrush,
                    "Colono" => RoleSettlerBrush,
                    _ => Brushes.White
                };
            }

            if (!info.InRoom)
            {
                PoliceText.Text = "—";
                PoliceText.Foreground = MutedTextBrush;
            }
            else if (string.Equals(roleDisplay, "Policial", StringComparison.Ordinal))
            {
                PoliceText.Text = "Você é Policial";
                PoliceText.Foreground = RoleCopBrush;
            }
            else if (info.PoliceSlotsFull)
            {
                string when = info.PoliceLimitAt.HasValue
                    ? $" ({info.PoliceLimitAt.Value:HH:mm})"
                    : "";
                PoliceText.Text = $"LOTADA{when}";
                PoliceText.Foreground = DotDanger;
            }
            else
            {
                PoliceText.Text = "Não testada (Xerife)";
                PoliceText.Foreground = MutedTextBrush;
            }

            // Players roster row (RobRunHelper sniff)
            if (!info.InRoom || string.Equals(roleDisplay, "Lobby", StringComparison.Ordinal) || roster == null || !string.Equals(roster.RoomId, info.RoomId, StringComparison.Ordinal))
            {
                PlayersText.Text = "—";
                PlayersText.Foreground = MutedTextBrush;
            }
            else if (roster.HasSnapshot)
            {
                PlayersText.Text = $"{roster.Players} na sala";
                PlayersText.Foreground = Brushes.White;
            }
            else
            {
                PlayersText.Text = "—";
                PlayersText.Foreground = MutedTextBrush;
            }

            // Model status row: ONNX model loaded (active) or not.
            if (!string.IsNullOrEmpty(loadedModel) && !string.Equals(loadedModel, "N/A", StringComparison.OrdinalIgnoreCase))
            {
                string modelName = System.IO.Path.GetFileNameWithoutExtension(loadedModel);
                ModelStatusText.Text = string.IsNullOrEmpty(modelName) ? "Ativo" : $"Ativo ({modelName})";
                ModelStatusText.Foreground = DotOnline;
            }
            else
            {
                ModelStatusText.Text = "Inativo (sem modelo)";
                ModelStatusText.Foreground = DotDanger;
            }

            // Held weapon/item row
            string itemDisplay = info.CurrentItemDisplay;
            if (!info.InRoom || string.IsNullOrEmpty(itemDisplay))
            {
                WeaponText.Text = "—";
                WeaponText.Foreground = MutedTextBrush;
            }
            else
            {
                string kindTag = info.CurrentItemKind switch
                {
                    RobRunHeldItemKind.AutomaticWeapon => " (Auto)",
                    RobRunHeldItemKind.SemiAutoWeapon => " (Semi)",
                    RobRunHeldItemKind.Consumable => " (Cura)",
                    _ => ""
                };
                WeaponText.Text = itemDisplay + kindTag;
                WeaponText.Foreground = info.CurrentItemKind switch
                {
                    RobRunHeldItemKind.AutomaticWeapon => WeaponAutoBrush,
                    RobRunHeldItemKind.SemiAutoWeapon => WeaponSemiBrush,
                    RobRunHeldItemKind.Consumable => WeaponConsumableBrush,
                    _ => MutedTextBrush
                };
            }

            // AI status row
            AiStatusText.Text = string.IsNullOrEmpty(aiStatusText) ? "Inativa" : aiStatusText;
            AiStatusText.Foreground = aiPaused
                ? AiPausedBrush
                : (string.IsNullOrEmpty(aiStatusText) || aiStatusText == "Inativa" ? MutedTextBrush : AiActiveBrush);

            // Flash notice visibility
            if (DateTime.UtcNow <= _flashNoticeUntilUtc && !string.IsNullOrEmpty(_flashNoticeMessage))
            {
                FlashNoticeText.Text = _flashNoticeMessage;
                FlashNoticeBanner.Visibility = Visibility.Visible;
            }
            else
            {
                FlashNoticeBanner.Visibility = Visibility.Collapsed;
            }

            // Farm / Timer footer
            DateTime now = DateTime.Now;
            var nextTimer = farm?.NextUrgentTimer(now);
            bool hasFarm = farm != null && (farm.CurrentRoomLoots > 0 || farm.TotalFarmActions > 0);
            bool hasTimer = nextTimer != null;

            if (hasFarm || hasTimer)
            {
                FarmSection.Visibility = Visibility.Visible;
                if (hasFarm)
                {
                    FarmLineText.Text = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Farm sala: {farm!.CurrentRoomLoots} • Total: {farm.TotalFarmActions} ({farm.LootsPerHour:F1}/h)");
                    FarmLineText.Visibility = Visibility.Visible;
                }
                else
                {
                    FarmLineText.Visibility = Visibility.Collapsed;
                }

                if (hasTimer)
                {
                    bool finished = nextTimer!.IsFinished(now);
                    TimerLineText.Text = finished
                        ? $"⏰ {nextTimer.Name}: PRONTO!"
                        : $"⏰ {nextTimer.Name}: {RobRunSessionFormat.FormatDuration(nextTimer.GetRemaining(now))}";
                    TimerLineText.Foreground = finished ? TimerReadyBrush : TimerActiveBrush;
                    TimerLineText.Visibility = Visibility.Visible;
                }
                else
                {
                    TimerLineText.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                FarmSection.Visibility = Visibility.Collapsed;
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isMoveMode) return;
            try
            {
                DragMove();
                SaveCurrentPosition();
            }
            catch
            {
            }
        }

        private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isMoveMode) return;
            SetMoveMode(false);
            e.Handled = true;
        }

        private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_isMoveMode) return;
            double op = 0.45;
            if (Dictionary.sliderSettings.TryGetValue("RobRunHudOpacity", out var rawOp))
            {
                try { op = Convert.ToDouble((object)rawOp, CultureInfo.InvariantCulture); } catch { }
            }
            op = Math.Clamp(op + (e.Delta > 0 ? 0.05 : -0.05), MinCardOpacity, MaxCardOpacity);
            Dictionary.sliderSettings["RobRunHudOpacity"] = Math.Round(op, 2);
            ApplySavedOpacity();
            ShowFlashNotice($"Opacidade HUD: {Math.Round(op * 100):F0}%", 1.8);
            Korvus.MainWindow.RequestAutoSave();
            e.Handled = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            DisplayManager.DisplayChanged -= OnDisplayChanged;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                ClickThroughOverlay.UnregisterOverlay(hwnd);
            base.OnClosed(e);
        }
    }
}
