using Korvus.Casino;
using Microsoft.Win32;
using Other;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Korvus.Controls
{
    public partial class CasinoMenuControl : UserControl, IDisposable
    {
        private static readonly Brush GreenOnBrush = CreateFrozenBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        private static readonly Brush GreenBorderBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush RedStopBrush = CreateFrozenBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        private static readonly Brush RedBorderBrush = CreateFrozenBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush AmberOffBg = CreateFrozenBrush(Color.FromArgb(0x33, 0xF5, 0x9E, 0x0B));
        private static readonly Brush AmberBorder = CreateFrozenBrush(Color.FromArgb(0x88, 0xF5, 0x9E, 0x0B));
        private static readonly Brush AmberOnBg = CreateFrozenBrush(Color.FromRgb(0xD9, 0x77, 0x06));

        private static readonly Brush BallRed = CreateFrozenBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
        private static readonly Brush BallBlack = CreateFrozenBrush(Color.FromRgb(0x22, 0x28, 0x34));
        private static readonly Brush BallGreen = CreateFrozenBrush(Color.FromRgb(0x30, 0xA4, 0x6C));
        private static readonly Brush DotConnected = CreateFrozenBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush DotWaiting = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush DotOffline = CreateFrozenBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush RowBgNormal = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        private static readonly Brush RowBgPinned = CreateFrozenBrush(Color.FromArgb(0x2E, 0x00, 0xF5, 0xB8));
        private static readonly Brush RowBorderPinned = CreateFrozenBrush(Color.FromArgb(0x88, 0x00, 0xF5, 0xB8));
        private static readonly Brush RowBorderNormal = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        private static readonly Brush PositiveBrush = CreateFrozenBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly Brush NegativeBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        private static readonly Brush MutedBrush = CreateFrozenBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF));

        private MainWindow? _mainWindow;
        private CasinoManager? _manager;
        private bool _isInitialized;
        private bool _suppressUiEvents;

        public ScrollViewer CasinoMenuScrollViewer => CasinoMenu;

        internal CasinoManager? Manager => _manager;

        public CasinoMenuControl()
        {
            InitializeComponent();
        }

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public void Initialize(MainWindow mainWindow)
        {
            if (_isInitialized) return;
            _mainWindow = mainWindow;
            _isInitialized = true;

            _manager = new CasinoManager();
            _manager.StateUpdated += OnCasinoStateUpdated;

            PopulateStrategyDropdown();
            RefreshOnnxModelsDropdown();
            SyncControlsFromSettings(_manager.Settings);
            RenderSnapshot(_manager.GetSnapshot());
        }

        public void EmergencyDisableAutoBet()
        {
            _manager?.EmergencyDisableAutoBet("Emergency Stop");
        }

        private ComboBoxItem CreateDarkComboItem(string content, string tag) => new()
        {
            Content = content,
            Tag = tag,
            Foreground = Brushes.White,
            FontFamily = TryFindResource("Atkinson Hyperlegible") as FontFamily
        };

        private void PopulateStrategyDropdown()
        {
            _suppressUiEvents = true;
            try
            {
                StrategyComboBox.Items.Clear();
                StrategyComboBox.Items.Add(CreateDarkComboItem("Automática (#1 Ranking)", string.Empty));

                foreach (var (key, label) in RoulettePaperSimulator.StrategyCatalog)
                {
                    string shortName = label.Split(" (")[0];
                    StrategyComboBox.Items.Add(CreateDarkComboItem(shortName, key));
                }
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void RefreshOnnxModelsDropdown()
        {
            if (_manager == null) return;

            _suppressUiEvents = true;
            try
            {
                var models = _manager.GetAvailableOnnxModels();
                string selected = _manager.Settings.SelectedOnnxModel;

                CasinoOnnxModelComboBox.Items.Clear();
                if (models.Count == 0)
                {
                    CasinoOnnxModelComboBox.Items.Add(CreateDarkComboItem(
                        "(Nenhum .onnx em bin\\models\\casino)",
                        string.Empty));
                    CasinoOnnxModelComboBox.SelectedIndex = 0;
                    return;
                }

                int matchIdx = 0;
                for (int i = 0; i < models.Count; i++)
                {
                    CasinoOnnxModelComboBox.Items.Add(CreateDarkComboItem(models[i], models[i]));
                    if (string.Equals(models[i], selected, StringComparison.OrdinalIgnoreCase))
                        matchIdx = i;
                }
                CasinoOnnxModelComboBox.SelectedIndex = matchIdx;
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void SyncControlsFromSettings(CasinoSettings s)
        {
            _suppressUiEvents = true;
            try
            {
                OverlayCheckBox.IsChecked = s.OverlayEnabled;
                LivePreviewCheckBox.IsChecked = s.ShowLivePreview;
                RequireProfitCheckBox.IsChecked = s.RequireProfit;
                TargetWindowTextBox.Text = s.TargetWindowTitle;

                SelectByTag(StrategyComboBox, s.PinnedStrategyKey);
                SelectByTag(RankingComboBox, s.RankingMode);
                SelectByTag(WindowComboBox, s.MovingWindow.ToString(CultureInfo.InvariantCulture));
                SelectByTag(WarmupComboBox, s.WarmupSpins.ToString(CultureInfo.InvariantCulture));
                SelectByTag(EngineModeComboBox, s.EngineMode == CasinoEngineMode.CasinoOnnxModel ? "Onnx" : "Native");

                AutoDelaySlider.Value = s.AutoBetDelaySeconds;
                AutoIntervalSlider.Value = s.AutoBetClickIntervalMs;
                AutoClicksSlider.Value = s.AutoBetClicksPerTarget;
                AutoMaxSlider.Value = s.AutoBetMaxBetsPerSession;
                StopWinSlider.Value = s.AutoBetStopWinUnits;
                StopLossSlider.Value = s.AutoBetStopLossUnits;
                MaxLossesSlider.Value = s.AutoBetMaxConsecutiveLosses;
                ParoliProgressionCheckBox.IsChecked = s.AutoBetUseParoliProgression;
                RequireForegroundCheckBox.IsChecked = s.AutoBetRequireForeground;
                PauseOnMouseMoveCheckBox.IsChecked = s.AutoBetPauseOnMouseMove;

                UpdateAutoBetSliderLabels(s);
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private static void SelectByTag(ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString() ?? string.Empty, tag ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            if (combo.Items.Count > 0)
                combo.SelectedIndex = 0;
        }

        private void UpdateAutoBetSliderLabels(CasinoSettings s)
        {
            AutoDelayLabel.Text = string.Create(CultureInfo.InvariantCulture, $"Delay pós-giro: {s.AutoBetDelaySeconds:F1}s");
            AutoIntervalLabel.Text = $"Intervalo: {s.AutoBetClickIntervalMs}ms";
            AutoClicksLabel.Text = $"Cliques/casa: {s.AutoBetClicksPerTarget}";
            AutoMaxLabel.Text = s.AutoBetMaxBetsPerSession == 0
                ? "Limite giros: Ilim."
                : $"Limite giros: {s.AutoBetMaxBetsPerSession}";
            StopWinLabel.Text = s.AutoBetStopWinUnits == 0
                ? "Stop-Win: Off"
                : $"Stop-Win: +{s.AutoBetStopWinUnits} un.";
            StopLossLabel.Text = s.AutoBetStopLossUnits == 0
                ? "Stop-Loss: Off"
                : $"Stop-Loss: -{s.AutoBetStopLossUnits} un.";
            MaxLossesLabel.Text = s.AutoBetMaxConsecutiveLosses == 0
                ? "Stop erros seg.: Off"
                : $"Stop erros seg.: {s.AutoBetMaxConsecutiveLosses}";
        }

        private void OnCasinoStateUpdated(CasinoStateSnapshot snapshot)
        {
            Dispatcher.BeginInvoke(() => RenderSnapshot(snapshot));
        }

        private void RenderSnapshot(CasinoStateSnapshot snap)
        {
            // Reader toggle button & connection dot
            if (snap.IsRunning)
            {
                ToggleReaderButton.Content = "Desativar Leitor";
                ToggleReaderButton.Background = RedStopBrush;
                ToggleReaderButton.BorderBrush = RedBorderBrush;
                ConnectionDot.Fill = snap.IsWindowConnected ? DotConnected : DotWaiting;
            }
            else
            {
                ToggleReaderButton.Content = "Ativar Leitor";
                ToggleReaderButton.Background = GreenOnBrush;
                ToggleReaderButton.BorderBrush = GreenBorderBrush;
                ConnectionDot.Fill = DotOffline;
            }

            // Auto-bet button
            if (snap.AutoBetEnabled)
            {
                ToggleAutoBetButton.Content = "Auto-Aposta: ON";
                ToggleAutoBetButton.Background = AmberOnBg;
                ToggleAutoBetButton.BorderBrush = RedBorderBrush;
            }
            else
            {
                ToggleAutoBetButton.Content = "Auto-Aposta: OFF";
                ToggleAutoBetButton.Background = AmberOffBg;
                ToggleAutoBetButton.BorderBrush = AmberBorder;
            }

            WindowStatusText.Text = snap.WindowInfo;
            EngineStatusText.Text = snap.EngineStatus;
            AutoBetStatusText.Text = snap.AutoBetsExecuted > 0
                ? $"{snap.AutoBetStatus} • Total: {snap.AutoBetsExecuted}"
                : snap.AutoBetStatus;

            var rs = snap.RealBetStats;
            double realHitPct = rs.BetsSettled > 0 ? (100.0 * rs.Hits / rs.BetsSettled) : 0.0;
            string pendingTag = rs.HasPendingBet ? " (aposta ativa)" : "";
            RealAutoBetScoreText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"Placar Real: {rs.Hits}/{rs.BetsSettled} ({realHitPct:F1}%) • Saldo: {(rs.NetUnits >= 0 ? "+" : "")}{rs.NetUnits} un. • Erros seg.: {rs.ConsecutiveLosses} • Paroli: {rs.CurrentParoliMultiplier}x{pendingTag}");
            RealAutoBetScoreText.Foreground = rs.NetUnits > 0 ? PositiveBrush : (rs.NetUnits < 0 ? NegativeBrush : Brushes.White);

            // Live previews
            if (snap.WindowPreview != null)
            {
                GamePreviewImage.Source = snap.WindowPreview;
                GamePreviewPlaceholder.Visibility = Visibility.Collapsed;
            }
            else if (!snap.IsRunning || !snap.IsWindowConnected)
            {
                GamePreviewImage.Source = null;
                GamePreviewPlaceholder.Visibility = Visibility.Visible;
            }

            if (snap.RoiPreview != null)
                RoiPreviewImage.Source = snap.RoiPreview;
            else if (!snap.IsRunning)
                RoiPreviewImage.Source = null;

            // Last spin badge
            if (snap.LastSpin != null)
            {
                LastSpinNumberText.Text = snap.LastSpin.Number.ToString(CultureInfo.InvariantCulture);
                LastSpinBadge.Background = GetColorBrush(snap.LastSpin.Color);
                LastSpinDetailText.Text = $"{snap.LastSpin.Color} • {snap.LastSpin.Parity} • {snap.LastSpin.Dozen} dúzia";
                SpinCountersText.Text = $"Giros: {snap.TotalSpins} (Sessão: {snap.SessionSpins}) • Conf: {snap.LastSpin.Confidence:P0}";
            }
            else
            {
                LastSpinNumberText.Text = "—";
                LastSpinBadge.Background = BallBlack;
                LastSpinDetailText.Text = "Sem leitura ainda";
                SpinCountersText.Text = $"Giros: {snap.TotalSpins} (Sessão: {snap.SessionSpins})";
            }

            // Recent spins strip
            RecentSpinsPanel.Children.Clear();
            foreach (var r in snap.RecentSpins)
            {
                var pill = new Border
                {
                    Width = 24,
                    Height = 22,
                    CornerRadius = new CornerRadius(5),
                    Background = GetColorBrush(r.Color),
                    Margin = new Thickness(0, 0, 4, 4),
                    ToolTip = $"#{r.Round} • {r.Number} ({r.Color}) às {r.Timestamp:HH:mm:ss} • conf {r.Confidence:P0}",
                    Child = new TextBlock
                    {
                        Text = r.Number.ToString(CultureInfo.InvariantCulture),
                        Foreground = Brushes.White,
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                RecentSpinsPanel.Children.Add(pill);
            }

            // Active recommendation
            ActiveStrategyTitle.Text = snap.ActiveRecommendation.IsActionable
                ? $"Indicação: {snap.ActiveRecommendation.Name} ({snap.ActiveRecommendation.TableTargets.Count} alvos)"
                : $"Indicação: {snap.ActiveRecommendation.Name}";
            ActiveStrategyTargets.Text = snap.ActiveRecommendation.TargetDescription;

            // Top 6 strategies list
            TopStrategiesPanel.Children.Clear();
            string pinnedKey = _manager?.Settings.PinnedStrategyKey ?? string.Empty;
            int rank = 1;
            foreach (var st in snap.TopStrategies)
            {
                bool isPinned = string.Equals(pinnedKey, st.Key, StringComparison.OrdinalIgnoreCase);
                int profit = st.Balance - RouletteCore.InitialBankroll;
                double roiPct = RouletteCore.GetRoi(st) * 100.0;
                double hitPct = RouletteCore.GetHitRate(st) * 100.0;

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var rankTxt = new TextBlock
                {
                    Text = isPinned ? "★" : $"#{rank}",
                    Foreground = isPinned ? PositiveBrush : MutedBrush,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(rankTxt, 0);

                var nameTxt = new TextBlock
                {
                    Text = st.ShortName,
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = isPinned ? FontWeights.Bold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameTxt, 1);

                var roiTxt = new TextBlock
                {
                    Text = string.Create(CultureInfo.InvariantCulture, $"ROI {(roiPct >= 0 ? "+" : "")}{roiPct:F1}% • {hitPct:F0}% ({st.Hits}/{st.Bets})"),
                    Foreground = MutedBrush,
                    FontSize = 10.5,
                    Margin = new Thickness(8, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(roiTxt, 2);

                var profitTxt = new TextBlock
                {
                    Text = $"{(profit >= 0 ? "+" : "")}{profit:N0}",
                    Foreground = profit >= 0 ? PositiveBrush : NegativeBrush,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(profitTxt, 3);

                rowGrid.Children.Add(rankTxt);
                rowGrid.Children.Add(nameTxt);
                rowGrid.Children.Add(roiTxt);
                rowGrid.Children.Add(profitTxt);

                string capturedKey = st.Key;
                var rowBorder = new Border
                {
                    Background = isPinned ? RowBgPinned : RowBgNormal,
                    BorderBrush = isPinned ? RowBorderPinned : RowBorderNormal,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = isPinned ? "Clique para voltar ao modo Automático (#1)" : "Clique para fixar esta estratégia",
                    Child = rowGrid
                };
                rowBorder.MouseLeftButtonUp += (_, _) => TogglePinStrategy(capturedKey);

                TopStrategiesPanel.Children.Add(rowBorder);
                rank++;
            }
        }

        private static Brush GetColorBrush(string color) => color switch
        {
            "Vermelho" => BallRed,
            "Verde" => BallGreen,
            _ => BallBlack
        };

        private void TogglePinStrategy(string key)
        {
            if (_manager == null) return;
            string nextKey = string.Equals(_manager.Settings.PinnedStrategyKey, key, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : key;

            _manager.UpdateSettings(s => s.PinnedStrategyKey = nextKey);
            _suppressUiEvents = true;
            SelectByTag(StrategyComboBox, nextKey);
            _suppressUiEvents = false;
        }

        private void ToggleReaderButton_Click(object sender, RoutedEventArgs e)
        {
            if (_manager == null) return;
            if (_manager.IsRunning)
                _manager.Stop();
            else
                _manager.Start();
        }

        private void ToggleAutoBetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_manager == null) return;
            if (!_manager.IsRunning && !_manager.AutoBetEnabled)
            {
                LogManager.Log(LogManager.LogLevel.Warning, "Ative o Leitor de Cassino antes de ligar o Auto-Aposta.", true, 3000);
                return;
            }
            _manager.SetAutoBetEnabled(!_manager.AutoBetEnabled);
        }

        private void OverlayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            bool enabled = OverlayCheckBox.IsChecked == true;
            _manager.UpdateSettings(s => s.OverlayEnabled = enabled);
        }

        private void LivePreviewCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            bool enabled = LivePreviewCheckBox.IsChecked == true;
            _manager.UpdateSettings(s => s.ShowLivePreview = enabled);
        }

        private void StrategyFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            string pinned = (StrategyComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
            string ranking = (RankingComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "estavel";
            int window = int.TryParse((WindowComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int w) ? w : 50;
            int warmup = int.TryParse((WarmupComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int wm) ? wm : 15;
            bool requireProfit = RequireProfitCheckBox.IsChecked == true;

            bool windowChanged = _manager.Settings.MovingWindow != window;
            _manager.UpdateSettings(s =>
            {
                s.PinnedStrategyKey = pinned;
                s.RankingMode = ranking;
                s.MovingWindow = window;
                s.WarmupSpins = warmup;
                s.RequireProfit = requireProfit;
            }, regeneratePrediction: windowChanged);
        }

        private void EngineModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            string tag = (EngineModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Native";
            var mode = tag == "Onnx" ? CasinoEngineMode.CasinoOnnxModel : CasinoEngineMode.NativeRouletteTemplate;
            string selectedModel = (CasinoOnnxModelComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

            bool ok = _manager.SelectEngineMode(mode, selectedModel, out string status);
            if (!ok && mode == CasinoEngineMode.CasinoOnnxModel)
            {
                LogManager.Log(LogManager.LogLevel.Warning, status, true, 4000);
            }
        }

        private void CasinoOnnxModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            string selectedModel = (CasinoOnnxModelComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(selectedModel))
                return;

            if (_manager.Settings.EngineMode == CasinoEngineMode.CasinoOnnxModel)
            {
                _manager.SelectEngineMode(CasinoEngineMode.CasinoOnnxModel, selectedModel, out string status);
                LogManager.Log(LogManager.LogLevel.Info, $"[Cassino] {status}", true, 3000);
            }
            else
            {
                _manager.UpdateSettings(s => s.SelectedOnnxModel = selectedModel);
            }
        }

        private void ImportOnnxButton_Click(object sender, RoutedEventArgs e)
        {
            if (_manager == null) return;

            var dlg = new OpenFileDialog
            {
                Title = "Selecionar modelo ONNX exclusivo do Cassino",
                Filter = "Modelos ONNX (*.onnx;*.korvusmodel)|*.onnx;*.korvusmodel|Todos os arquivos (*.*)|*.*"
            };

            if (dlg.ShowDialog() == true)
            {
                bool ok = _manager.ImportOnnxModel(dlg.FileName, out _, out string status);
                RefreshOnnxModelsDropdown();
                SyncControlsFromSettings(_manager.Settings);
                LogManager.Log(
                    ok ? LogManager.LogLevel.Info : LogManager.LogLevel.Warning,
                    $"[Cassino] {status}",
                    true,
                    4000);
            }
        }

        private void RefreshOnnxModelsButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshOnnxModelsDropdown();
        }

        private void OpenCasinoModelsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CasinoSettings.EnsureDirectories();
                Process.Start(new ProcessStartInfo
                {
                    FileName = CasinoSettings.ModelsDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Não foi possível abrir a pasta: {ex.Message}", true, 3000);
            }
        }

        private void ApplyWindowButton_Click(object sender, RoutedEventArgs e)
        {
            if (_manager == null) return;
            string title = (TargetWindowTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(title))
                title = "ROB RUN";

            _manager.UpdateSettings(s =>
            {
                s.TargetWindowTitle = title;
                s.TargetWindowClass = string.Equals(title, "ROB RUN", StringComparison.OrdinalIgnoreCase)
                    ? "UnityWndClass"
                    : string.Empty;
            });
            LogManager.Log(LogManager.LogLevel.Info, $"[Cassino] Janela alvo atualizada para \"{title}\".", true, 2500);
        }

        private void ResetSessionButton_Click(object sender, RoutedEventArgs e)
        {
            _manager?.ResetSimulationSession();
        }

        private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "Limpar todo o histórico de giros do Cassino e resetar a banca simulada?",
                "KORVUS Cassino",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm == MessageBoxResult.Yes)
                _manager?.ClearHistory();
        }

        private void AutoBetSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            double delay = AutoDelaySlider.Value;
            int interval = (int)Math.Round(AutoIntervalSlider.Value);
            int clicks = (int)Math.Round(AutoClicksSlider.Value);
            int maxBets = (int)Math.Round(AutoMaxSlider.Value);
            int stopWin = (int)Math.Round(StopWinSlider.Value);
            int stopLoss = (int)Math.Round(StopLossSlider.Value);
            int maxLosses = (int)Math.Round(MaxLossesSlider.Value);
            bool useParoli = ParoliProgressionCheckBox.IsChecked == true;
            bool reqFg = RequireForegroundCheckBox.IsChecked == true;
            bool pauseMove = PauseOnMouseMoveCheckBox.IsChecked == true;

            _manager.UpdateSettings(s =>
            {
                s.AutoBetDelaySeconds = delay;
                s.AutoBetClickIntervalMs = interval;
                s.AutoBetClicksPerTarget = clicks;
                s.AutoBetMaxBetsPerSession = maxBets;
                s.AutoBetStopWinUnits = stopWin;
                s.AutoBetStopLossUnits = stopLoss;
                s.AutoBetMaxConsecutiveLosses = maxLosses;
                s.AutoBetUseParoliProgression = useParoli;
                s.AutoBetRequireForeground = reqFg;
                s.AutoBetPauseOnMouseMove = pauseMove;
            });

            UpdateAutoBetSliderLabels(_manager.Settings);
        }

        public void Dispose()
        {
            if (_manager != null)
            {
                _manager.StateUpdated -= OnCasinoStateUpdated;
                _manager.Dispose();
                _manager = null;
            }
        }
    }
}
