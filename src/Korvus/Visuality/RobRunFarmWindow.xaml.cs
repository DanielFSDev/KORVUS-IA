using Korvus.Other;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Korvus.Visuality
{
    public partial class RobRunFarmWindow : Window
    {
        private static readonly Brush GreenBrush = Freeze(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly Brush AmberBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
        private static readonly Brush CyanBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush PurpleBrush = Freeze(Color.FromRgb(0xC0, 0x84, 0xFC));
        private static readonly Brush MutedBrush = Freeze(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        private static readonly Brush RowBg = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        private static readonly Brush TimerDoneBg = Freeze(Color.FromArgb(0x30, 0x22, 0xC5, 0x5E));
        private static readonly Brush TimerBarTrack = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

        private readonly RobRunFarmTracker _tracker;
        private readonly Action _onChanged;
        private string _currentRoomId = "";

        internal RobRunFarmWindow(RobRunFarmTracker tracker, Action onChanged)
        {
            InitializeComponent();
            _tracker = tracker;
            _onChanged = onChanged;
        }

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        internal void UpdateSnapshot(RobRunFarmSnapshot snap, string currentRoomId = "")
        {
            _currentRoomId = currentRoomId ?? "";
            DateTime now = DateTime.Now;

            RoomLootsText.Text = snap.CurrentRoomLoots.ToString(CultureInfo.InvariantCulture);
            TotalFarmText.Text = snap.TotalFarmActions.ToString(CultureInfo.InvariantCulture);
            FarmBreakdownText.Text = $"L:{snap.TotalLoots} • Cofre:{snap.TotalSafes} • Carga:{snap.TotalCargos}";
            LootsPerHourText.Text = string.Create(CultureInfo.InvariantCulture, $"{snap.LootsPerHour:F1}/h");
            TotalInteractionsText.Text = $"{snap.TotalInteractions} interações";

            LastLootAgoText.Text = snap.LastLootAt.HasValue
                ? $"há {RobRunSessionFormat.FormatRelativeAgo(now - snap.LastLootAt.Value)}"
                : "—";
            LastTargetText.Text = string.IsNullOrEmpty(snap.LastTargetRaw)
                ? "aguardando"
                : snap.LastTargetRaw;

            FooterSummaryText.Text = $"Base: {snap.TotalStorageUses} • Veículos: {snap.TotalVehicleUses} • Total log: {snap.TotalInteractions}";

            TimeSpan elapsed = snap.GetSessionElapsed(now);
            SessionElapsedText.Text = $" • {RobRunSessionFormat.FormatDuration(elapsed)} ({snap.SessionProfitCount} reg.)";
            SessionProfitText.Text = RobRunFarmTracker.FormatMoney(snap.SessionProfit);
            ProfitPerHourText.Text = $"{RobRunFarmTracker.FormatMoney(snap.ProfitPerHour)}/h";
            TodayProfitText.Text = RobRunFarmTracker.FormatMoney(snap.TodayProfit);

            RenderTimers(snap.ActiveTimers, now);
            RenderTopTargets(snap.TopTargets);
            RenderRecentEvents(snap.RecentEvents);
        }

        private void RenderTimers(IReadOnlyList<RobRunFarmTimer> timers, DateTime now)
        {
            TimersListPanel.Children.Clear();
            NoTimersText.Visibility = timers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var t in timers)
            {
                bool finished = t.IsFinished(now);
                TimeSpan rem = t.GetRemaining(now);
                double prog = t.GetProgress(now);

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var leftStack = new StackPanel();
                leftStack.Children.Add(new TextBlock
                {
                    Text = finished ? $"⏰ {t.Name} — PRONTO!" : t.Name,
                    Foreground = finished ? GreenBrush : Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold
                });

                var progressTrack = new Border
                {
                    Height = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = TimerBarTrack,
                    Margin = new Thickness(0, 3, 8, 0),
                    Child = new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Width = Math.Max(4, prog * 260),
                        CornerRadius = new CornerRadius(1.5),
                        Background = finished ? GreenBrush : CyanBrush
                    }
                };
                leftStack.Children.Add(progressTrack);
                Grid.SetColumn(leftStack, 0);

                var remTxt = new TextBlock
                {
                    Text = finished ? "00:00" : RobRunSessionFormat.FormatDuration(rem),
                    Foreground = finished ? GreenBrush : AmberBrush,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 8, 0)
                };
                Grid.SetColumn(remTxt, 1);

                string timerId = t.Id;
                var delBtn = new Button
                {
                    Content = "×",
                    Width = 20,
                    Height = 20,
                    Foreground = MutedBrush,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Remover timer"
                };
                delBtn.Click += (_, _) =>
                {
                    _tracker.RemoveTimer(timerId);
                    _onChanged();
                };
                Grid.SetColumn(delBtn, 2);

                row.Children.Add(leftStack);
                row.Children.Add(remTxt);
                row.Children.Add(delBtn);

                TimersListPanel.Children.Add(new Border
                {
                    Background = finished ? TimerDoneBg : RowBg,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 5, 6, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Child = row
                });
            }
        }

        private void RenderTopTargets(IReadOnlyList<RobRunTargetCount> targets)
        {
            TopTargetsPanel.Children.Clear();
            if (targets.Count == 0)
            {
                TopTargetsPanel.Children.Add(new TextBlock
                {
                    Text = "Nenhuma interação detectada ainda.",
                    Foreground = MutedBrush,
                    FontSize = 10
                });
                return;
            }

            foreach (var t in targets)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTxt = new TextBlock
                {
                    Text = t.FriendlyName,
                    Foreground = GetCategoryBrush(t.Category),
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = t.RawTarget
                };
                Grid.SetColumn(nameTxt, 0);

                var cntTxt = new TextBlock
                {
                    Text = $"{t.Count}x",
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                Grid.SetColumn(cntTxt, 1);

                g.Children.Add(nameTxt);
                g.Children.Add(cntTxt);
                TopTargetsPanel.Children.Add(g);
            }
        }

        private void RenderRecentEvents(IReadOnlyList<RobRunInteractionEvent> events)
        {
            RecentEventsPanel.Children.Clear();
            if (events.Count == 0)
            {
                RecentEventsPanel.Children.Add(new TextBlock
                {
                    Text = "Sem interações registradas.",
                    Foreground = MutedBrush,
                    FontSize = 10
                });
                return;
            }

            int limit = Math.Min(events.Count, 30);
            for (int i = 0; i < limit; i++)
            {
                var ev = events[i];
                var tb = new TextBlock
                {
                    Text = $"[{ev.Timestamp:HH:mm:ss}] {ev.CategoryLabel}: {ev.FriendlyName}",
                    Foreground = GetCategoryBrush(ev.Category),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 3),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = $"Target: {ev.RawTarget}\nSala: {(string.IsNullOrEmpty(ev.RoomId) ? "—" : ev.RoomId)}"
                };
                RecentEventsPanel.Children.Add(tb);
            }
        }

        private static Brush GetCategoryBrush(RobRunInteractionCategory cat) => cat switch
        {
            RobRunInteractionCategory.Loot => GreenBrush,
            RobRunInteractionCategory.Safe => AmberBrush,
            RobRunInteractionCategory.Cargo => CyanBrush,
            RobRunInteractionCategory.Storage => PurpleBrush,
            RobRunInteractionCategory.Vehicle => Brushes.White,
            _ => MutedBrush
        };

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();
        private void AddTimer15_Click(object sender, RoutedEventArgs e) { _tracker.AddTimer("Timer 15m", TimeSpan.FromMinutes(15)); _onChanged(); }
        private void AddTimer30_Click(object sender, RoutedEventArgs e) { _tracker.AddTimer("Estufa UV (30m)", TimeSpan.FromMinutes(30)); _onChanged(); }
        private void AddTimer40_Click(object sender, RoutedEventArgs e) { _tracker.AddTimer("Lab Químico (40m)", TimeSpan.FromMinutes(40)); _onChanged(); }
        private void AddTimer60_Click(object sender, RoutedEventArgs e) { _tracker.AddTimer("Estufa s/ UV (60m)", TimeSpan.FromMinutes(60)); _onChanged(); }
        private void ClearFinishedTimers_Click(object sender, RoutedEventArgs e) { _tracker.ClearFinishedTimers(); _onChanged(); }
        private void ResetCounters_Click(object sender, RoutedEventArgs e) { _tracker.ResetCounters(); _onChanged(); }

        private void AddProfit50k_Click(object sender, RoutedEventArgs e) { _tracker.AddProfit(50_000, "+$50k", _currentRoomId); _onChanged(); }
        private void AddProfit100k_Click(object sender, RoutedEventArgs e) { _tracker.AddProfit(100_000, "+$100k", _currentRoomId); _onChanged(); }
        private void AddProfit250k_Click(object sender, RoutedEventArgs e) { _tracker.AddProfit(250_000, "+$250k", _currentRoomId); _onChanged(); }
        private void AddProfit500k_Click(object sender, RoutedEventArgs e) { _tracker.AddProfit(500_000, "+$500k", _currentRoomId); _onChanged(); }

        private void AddCustomProfit_Click(object sender, RoutedEventArgs e)
        {
            if (RobRunFarmTracker.TryParseProfitAmount(CustomProfitBox.Text, out long amount))
            {
                _tracker.AddProfit(amount, CustomProfitBox.Text.Trim(), _currentRoomId);
                CustomProfitBox.Clear();
                _onChanged();
            }
            else if (!string.IsNullOrWhiteSpace(CustomProfitBox.Text))
            {
                global::Other.LogManager.Log(
                    global::Other.LogManager.LogLevel.Warning,
                    $"Valor não reconhecido: \"{CustomProfitBox.Text.Trim()}\". Exemplos: 500k, 1.5m, 1.250.000",
                    true);
            }
        }

        private void CustomProfitBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                AddCustomProfit_Click(sender, e);
                e.Handled = true;
            }
        }

        private void UndoProfit_Click(object sender, RoutedEventArgs e)
        {
            if (_tracker.UndoLastProfit())
                _onChanged();
        }

        private void ResetProfitSession_Click(object sender, RoutedEventArgs e)
        {
            _tracker.ResetProfitSession();
            _onChanged();
        }
    }
}
