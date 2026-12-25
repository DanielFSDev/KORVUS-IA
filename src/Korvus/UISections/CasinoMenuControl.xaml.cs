using Korvus.Casino;
using Microsoft.Win32;
using Other;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Korvus.Controls
{
    public partial class CasinoMenuControl : UserControl, IDisposable
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        private static readonly Brush TextStrong = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF5, 0xF8));
        private static readonly Brush TextSoft = CreateFrozenBrush(Color.FromRgb(0xA6, 0xAC, 0xBD));
        private static readonly Brush TextFaint = CreateFrozenBrush(Color.FromRgb(0x7F, 0x87, 0x9B));
        private static readonly Brush CrimsonBrush = CreateFrozenBrush(Color.FromRgb(0xEC, 0x26, 0x67));
        private static readonly Brush MintBrush = CreateFrozenBrush(Color.FromRgb(0x2E, 0xE6, 0xB6));
        private static readonly Brush PositiveBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));
        private static readonly Brush NegativeBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0x71, 0x85));
        private static readonly Brush WarningBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0xA5, 0x24));
        private static readonly Brush InfoBrush = CreateFrozenBrush(Color.FromRgb(0x7D, 0xB7, 0xFF));

        private static readonly Brush BallRed = CreateFrozenBrush(Color.FromRgb(0xD1, 0x1F, 0x4A));
        private static readonly Brush BallBlack = CreateFrozenBrush(Color.FromRgb(0x26, 0x2B, 0x3A));
        private static readonly Brush BallGreen = CreateFrozenBrush(Color.FromRgb(0x15, 0x80, 0x3D));
        private static readonly Brush BoardOutside = CreateFrozenBrush(Color.FromRgb(0x19, 0x1C, 0x26));
        private static readonly Brush RowPinned = CreateFrozenBrush(Color.FromArgb(0x26, 0xEC, 0x26, 0x67));

        private static readonly Brush ChartZeroLineBrush = CreateFrozenBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
        private static readonly Brush ChartGainFill = CreateFadeBrush(Color.FromRgb(0x34, 0xD3, 0x99), strongAtTop: true);
        private static readonly Brush ChartLossFill = CreateFadeBrush(Color.FromRgb(0xFB, 0x71, 0x85), strongAtTop: false);

        private static readonly FontFamily ConsoleFont = new("Consolas");

        private MainWindow? _mainWindow;
        private CasinoManager? _manager;
        private readonly DispatcherTimer _sliderDebounceTimer;
        private readonly DispatcherTimer _antiAfkDebounceTimer;

        private CasinoStateSnapshot? _pendingSnapshot;
        private int _renderScheduled;
        private IReadOnlyList<CasinoActivityEntry> _lastActivityLog = Array.Empty<CasinoActivityEntry>();
        private string _lastRecentSpinsKey = string.Empty;
        private string _lastTopStrategiesKey = string.Empty;
        private string _lastActivityKey = string.Empty;
        private string _lastBoardKey = string.Empty;
        private readonly Dictionary<string, Border> _boardCells = new(StringComparer.OrdinalIgnoreCase);

        private IReadOnlyList<int> _lastEquityCurve = Array.Empty<int>();
        private double _lastChartWidth = -1;
        private double _lastChartHeight = -1;
        private int _lastChartChipValue = 1_000;
        private bool _hasRenderedChart;
        private bool _isInitialized;
        private bool _suppressUiEvents;
        private bool _showingConsole;

        public ScrollViewer CasinoMenuScrollViewer => CasinoMenu;

        internal CasinoManager? Manager => _manager;

        public CasinoMenuControl()
        {
            InitializeComponent();
            BuildBoard();
            _sliderDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _sliderDebounceTimer.Tick += (_, _) =>
            {
                _sliderDebounceTimer.Stop();
                CommitAutoBetSettings();
            };
            _antiAfkDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _antiAfkDebounceTimer.Tick += (_, _) =>
            {
                _antiAfkDebounceTimer.Stop();
                CommitAntiAfkSettings();
            };
        }

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush CreateFadeBrush(Color c, bool strongAtTop)
        {
            var strong = Color.FromArgb(0x4D, c.R, c.G, c.B);
            var clear = Color.FromArgb(0x05, c.R, c.G, c.B);
            var b = new LinearGradientBrush(strongAtTop ? strong : clear, strongAtTop ? clear : strong, 90);
            b.Freeze();
            return b;
        }

        // Mesa em miniatura com as mesmas chaves de aposta de RouletteCore.TableCoordsNorm.
        private void BuildBoard()
        {
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
            for (int c = 0; c < 12; c++)
                BoardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            foreach (double h in new[] { 30.0, 30.0, 30.0, 26.0, 26.0 })
                BoardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(h) });

            AddBoardCell("0", "0", BallGreen, 0, 0, rowSpan: 3);
            for (int n = 1; n <= 36; n++)
            {
                AddBoardCell(
                    n.ToString(CultureInfo.InvariantCulture),
                    n.ToString(CultureInfo.InvariantCulture),
                    GetColorBrush(RouletteCore.GetColor(n)),
                    2 - ((n - 1) % 3),
                    1 + ((n - 1) / 3));
            }

            AddBoardCell("col_3a", "2:1", BoardOutside, 0, 13);
            AddBoardCell("col_2a", "2:1", BoardOutside, 1, 13);
            AddBoardCell("col_1a", "2:1", BoardOutside, 2, 13);
            AddBoardCell("duzia_1a", "1ª dúzia", BoardOutside, 3, 1, columnSpan: 4);
            AddBoardCell("duzia_2a", "2ª dúzia", BoardOutside, 3, 5, columnSpan: 4);
            AddBoardCell("duzia_3a", "3ª dúzia", BoardOutside, 3, 9, columnSpan: 4);
            AddBoardCell("baixo", "1 a 18", BoardOutside, 4, 1, columnSpan: 2);
            AddBoardCell("par", "Par", BoardOutside, 4, 3, columnSpan: 2);
            AddBoardCell("preto", "Preto", BallBlack, 4, 5, columnSpan: 2);
            AddBoardCell("vermelho", "Vermelho", BallRed, 4, 7, columnSpan: 2);
            AddBoardCell("impar", "Ímpar", BoardOutside, 4, 9, columnSpan: 2);
            AddBoardCell("alto", "19 a 36", BoardOutside, 4, 11, columnSpan: 2);
        }

        private void AddBoardCell(string key, string text, Brush background, int row, int column, int rowSpan = 1, int columnSpan = 1)
        {
            var cell = new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Margin = new Thickness(1.5),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontSize = rowSpan > 1 ? 14 : (columnSpan > 1 ? 10.5 : 11.5),
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            Grid.SetRowSpan(cell, rowSpan);
            Grid.SetColumnSpan(cell, columnSpan);
            BoardGrid.Children.Add(cell);
            _boardCells[key] = cell;
        }

        private void RenderBoard(StrategyRecommendation rec)
        {
            string key = rec.IsActionable ? string.Join(',', rec.TableTargets) : string.Empty;
            if (string.Equals(key, _lastBoardKey, StringComparison.Ordinal)) return;
            _lastBoardKey = key;

            var targets = new HashSet<string>(rec.IsActionable ? rec.TableTargets : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var (cellKey, cell) in _boardCells)
            {
                bool isTarget = targets.Contains(cellKey);
                cell.BorderBrush = isTarget ? MintBrush : Brushes.Transparent;
                cell.Opacity = isTarget || targets.Count == 0 ? 1.0 : 0.38;
            }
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
            // Não inicia o leitor automaticamente ao abrir a aba para não pausar a assistência de mira FPS sem querer.
            RenderSnapshot(_manager.GetSnapshot());
        }

        public void EmergencyDisableAutoBet()
        {
            _manager?.EmergencyDisableAutoBet("Emergency Stop");
        }

        public void StopAutoBetByHotkey()
        {
            if (_manager == null) return;
            string key = _manager.Settings.AutoBetStopKey;
            _manager.EmergencyDisableAutoBet($"Tecla {key}", notifyUser: true);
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
                StrategyComboBox.Items.Add(CreateDarkComboItem("Automática (melhor do ranking)", string.Empty));

                foreach (var (key, label) in RoulettePaperSimulator.StrategyCatalog)
                {
                    string shortName = CasinoDisplayText.Pretty(label.Split(" (")[0]);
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
                AntiAfkCheckBox.IsChecked = s.AntiAfkEnabled;
                AntiAfkIntervalSlider.Value = Math.Clamp(s.AntiAfkIntervalSeconds, 30, 240);
                UpdateAntiAfkUiState();
                RequireProfitCheckBox.IsChecked = s.RequireProfit;
                TargetWindowTextBox.Text = s.TargetWindowTitle;

                SelectByTag(StrategyComboBox, s.PinnedStrategyKey);
                SelectByTag(RankingComboBox, s.RankingMode);
                SelectByTag(WindowComboBox, s.MovingWindow.ToString(CultureInfo.InvariantCulture));
                SelectByTag(WarmupComboBox, s.WarmupSpins.ToString(CultureInfo.InvariantCulture));
                SyncSimulationChipControls(s.SimulationChipValue);
                string engineTag = s.EngineMode switch
                {
                    CasinoEngineMode.EnsembleNativePlusOnnx => "Ensemble",
                    CasinoEngineMode.CasinoOnnxModel => "Onnx",
                    _ => "Native"
                };
                SelectByTag(EngineModeComboBox, engineTag);

                AutoDelaySlider.Value = s.AutoBetDelaySeconds;
                AutoIntervalSlider.Value = s.AutoBetClickIntervalMs;
                AutoClicksSlider.Value = s.AutoBetClicksPerTarget;
                AutoMaxChipsSlider.Value = Math.Clamp(s.AutoBetMaxChipsPerSpin, 0, 20);
                AutoMaxSlider.Value = s.AutoBetMaxBetsPerSession;
                StopWinSlider.Value = s.AutoBetStopWinUnits;
                StopLossSlider.Value = s.AutoBetStopLossUnits;
                MaxLossesSlider.Value = s.AutoBetMaxConsecutiveLosses;
                ParoliProgressionCheckBox.IsChecked = s.AutoBetUseParoliProgression;
                RequireForegroundCheckBox.IsChecked = s.AutoBetRequireForeground;
                SelectByTag(AutoBetStopKeyComboBox, s.AutoBetStopKey);
                _mainWindow?.UpdateCasinoAutoBetStopKey(s.AutoBetStopKey);

                UpdateAutoBetSliderLabelsFromSliders();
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

        private void SyncSimulationChipControls(int chipValue)
        {
            int normalized = CasinoSettings.NormalizeSimulationChipValue(chipValue);
            string tag = normalized.ToString(CultureInfo.InvariantCulture);
            SelectByTag(SimulationChipComboBox, tag);

            Chip1kButton.IsChecked = normalized == 1_000;
            Chip5kButton.IsChecked = normalized == 5_000;
            Chip25kButton.IsChecked = normalized == 25_000;
            Chip50kButton.IsChecked = normalized == 50_000;
            Chip100kButton.IsChecked = normalized == 100_000;
        }

        private int ActiveSimulationChipValue =>
            CasinoSettings.NormalizeSimulationChipValue(_manager?.Settings.SimulationChipValue ?? 1_000);

        private void UpdateAutoBetSliderLabelsFromSliders()
        {
            double delay = AutoDelaySlider.Value;
            int interval = (int)Math.Round(AutoIntervalSlider.Value);
            int clicks = (int)Math.Round(AutoClicksSlider.Value);
            int maxChips = (int)Math.Round(AutoMaxChipsSlider.Value);
            int maxBets = (int)Math.Round(AutoMaxSlider.Value);
            int stopWin = (int)Math.Round(StopWinSlider.Value);
            int stopLoss = (int)Math.Round(StopLossSlider.Value);
            int maxLosses = (int)Math.Round(MaxLossesSlider.Value);

            AutoDelayLabel.Text = $"{delay.ToString("0.0", PtBr)} s";
            AutoIntervalLabel.Text = $"{interval} ms";
            AutoClicksLabel.Text = clicks.ToString(PtBr);
            AutoMaxChipsLabel.Text = maxChips == 0 ? "Sem limite" : $"{maxChips} fichas";
            AutoMaxLabel.Text = maxBets == 0 ? "Sem limite" : maxBets.ToString(PtBr);
            StopWinLabel.Text = stopWin == 0 ? "Não parar" : $"+{stopWin} un.";
            StopLossLabel.Text = stopLoss == 0 ? "Não parar" : $"-{stopLoss} un.";
            MaxLossesLabel.Text = maxLosses == 0 ? "Não parar" : maxLosses.ToString(PtBr);
        }

        private void OnCasinoStateUpdated(CasinoStateSnapshot snapshot)
        {
            // Coalesce rapid snapshots so the UI thread always renders the latest state without backlogging.
            Interlocked.Exchange(ref _pendingSnapshot, snapshot);
            if (Interlocked.CompareExchange(ref _renderScheduled, 1, 0) != 0)
                return;

            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _renderScheduled, 0);
                var latest = Interlocked.Exchange(ref _pendingSnapshot, null);
                if (latest != null)
                    RenderSnapshot(latest);
            }, DispatcherPriority.Background);
        }

        private void RenderSnapshot(CasinoStateSnapshot snap)
        {
            var settings = _manager?.Settings;

            // Barra fixa
            ToggleReaderButton.Tag = snap.IsRunning ? "on" : "off";
            ToggleReaderButton.Content = snap.IsRunning ? "Desligar" : "Ligar leitor";
            ConnectionDot.Fill = !snap.IsRunning ? TextFaint : (snap.IsWindowConnected ? PositiveBrush : WarningBrush);
            ReaderStateText.Text = !snap.IsRunning
                ? "Leitor desligado"
                : (snap.IsWindowConnected ? "Lendo a mesa" : "Procurando o jogo");
            AimStateText.Text = snap.IsRunning
                ? (settings?.AntiAfkEnabled == true ? "Mira pausada · Anti-AFK" : "Mira pausada")
                : "Mira livre";
            ReaderStatusPanel.ToolTip = snap.WindowInfo;

            // Modos
            ToggleSimulationButton.Tag = snap.SimulationModeEnabled ? "on" : "off";
            SimulationStatusLineText.Text = snap.SimulationModeEnabled || !snap.SimulationStatus.StartsWith("Desativado", StringComparison.Ordinal)
                ? CasinoDisplayText.ShortStatus(CasinoDisplayText.Pretty(snap.SimulationStatus))
                : "Banca virtual, sem cliques";
            SimulationStatusLineText.ToolTip = SimulationStatusLineText.Text;

            string autoTag = snap.AutoBetEnabled ? "on" : "off";
            ToggleAutoBetButton.Tag = autoTag;
            ToggleAutoBetPanelButton.Tag = autoTag;
            string autoStatus = string.Equals(snap.AutoBetStatus, "Desativado", StringComparison.Ordinal)
                ? "Desligada"
                : CasinoDisplayText.ShortStatus(snap.AutoBetStatus);
            AutoBetTileStatusText.Text = autoStatus;
            AutoBetTileStatusText.ToolTip = autoStatus;
            AutoBetHeadlineText.Text = snap.AutoBetEnabled ? "Ligada" : "Desligada";
            string autoDetail = string.Equals(autoStatus, "Desligada", StringComparison.Ordinal)
                ? "Clica na mesa de verdade quando ligada"
                : autoStatus;
            AutoBetStatusText.Text = snap.AutoBetsExecuted > 0
                ? $"{autoDetail} ({snap.AutoBetsExecuted} apostas na sessão)"
                : autoDetail;

            // Placar: virtual enquanto a simulação está ligada, real no resto do tempo
            var rs = snap.RealBetStats;
            RealNetText.Text = $"{FormatSigned(rs.NetUnits)} un.";
            RealNetText.Foreground = GetSignBrush(rs.NetUnits);
            RealHitsText.Text = $"{rs.Hits} de {rs.BetsSettled}";
            RealLossesText.Text = rs.ConsecutiveLosses.ToString(PtBr);
            RealParoliText.Text = $"{rs.CurrentParoliMultiplier}x";

            bool showVirtual = snap.SimulationModeEnabled && snap.SummarySource == CasinoSummarySource.VirtualLive;
            int chipValue = ActiveSimulationChipValue;
            string chipLabel = CasinoDisplayText.FormatChipLabel(chipValue);
            int liveNet = showVirtual ? snap.SessionSummary.NetUnits : rs.NetUnits;
            int liveHits = showVirtual ? snap.SessionSummary.Hits : rs.Hits;
            int liveBets = showVirtual ? snap.SessionSummary.BetsSettled : rs.BetsSettled;
            LiveScoreLabel.Text = showVirtual ? $"Saldo virtual ({chipLabel})" : "Saldo real";
            if (showVirtual)
            {
                LiveScoreHitsText.Text = liveBets == 0
                    ? "Nenhuma aposta"
                    : $"{liveHits}/{liveBets} acertos ({FormatSigned(liveNet)} un.)";
                LiveScoreValueText.Text = CasinoDisplayText.FormatChipMoney(liveNet, chipValue);
                LiveScoreValueText.ToolTip = $"{CasinoDisplayText.FormatChipMoneyExact(liveNet, chipValue)} ({FormatSigned(liveNet)} un. · ficha {chipLabel})";
            }
            else
            {
                LiveScoreHitsText.Text = liveBets == 0 ? "Nenhuma aposta" : $"{liveHits} de {liveBets} acertos";
                LiveScoreValueText.Text = FormatSigned(liveNet);
                LiveScoreValueText.ToolTip = $"{FormatSigned(liveNet)} un.";
            }
            LiveScoreValueText.Foreground = GetSignBrush(liveNet);

            SimulationChipBar.Visibility = snap.SimulationModeEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (snap.SimulationModeEnabled)
            {
                if (showVirtual)
                {
                    int virtualNet = snap.SessionSummary.NetUnits;
                    SimulationChipSummaryText.Text =
                        $"1 un. = ${chipLabel} · Lucro virtual: {CasinoDisplayText.FormatChipMoney(virtualNet, chipValue)} ({FormatSigned(virtualNet)} un.)";
                    SimulationChipSummaryText.ToolTip =
                        $"{CasinoDisplayText.FormatChipMoneyExact(virtualNet, chipValue)} com ficha de {chipLabel}";
                }
                else
                {
                    SimulationChipSummaryText.Text = $"1 un. = ${chipLabel}";
                    SimulationChipSummaryText.ToolTip = $"Cada unidade na simulação equivale a ${chipLabel}";
                }
            }

            EngineStatusText.Text = snap.EngineStatus;
            EngineStatusText.ToolTip = snap.EngineStatus;

            _lastActivityLog = snap.ActivityLog;
            RenderActivityConsole(snap.ActivityLog);

            RenderSessionSummary(snap);

            // Prévia da mesa
            bool previewWanted = settings?.ShowLivePreview != false;
            if (snap.WindowPreview != null && previewWanted)
            {
                GamePreviewBrush.ImageSource = snap.WindowPreview;
                GamePreviewPlaceholder.Visibility = Visibility.Collapsed;
            }
            else if (!snap.IsRunning || !snap.IsWindowConnected || !previewWanted)
            {
                GamePreviewBrush.ImageSource = null;
                GamePreviewPlaceholder.Text = !previewWanted
                    ? "Prévia desligada em Ajustes"
                    : (snap.IsRunning ? "Procurando a janela do jogo" : "Abra o ROB RUN e ligue o leitor para ver a mesa");
                GamePreviewPlaceholder.Visibility = Visibility.Visible;
            }

            if (snap.RoiPreview != null && previewWanted)
                RoiPreviewBrush.ImageSource = snap.RoiPreview;
            else if (!snap.IsRunning || !previewWanted)
                RoiPreviewBrush.ImageSource = null;
            RoiPreviewFrame.Visibility = RoiPreviewBrush.ImageSource != null && GamePreviewBrush.ImageSource != null
                ? Visibility.Visible
                : Visibility.Collapsed;

            // Último giro
            if (snap.LastSpin != null)
            {
                LastSpinNumberText.Text = snap.LastSpin.Number.ToString(CultureInfo.InvariantCulture);
                LastSpinBadge.Background = GetColorBrush(snap.LastSpin.Color);
                LastSpinTitleText.Text = snap.LastSpin.Color;
                LastSpinDetailText.Text = CasinoDisplayText.DescribeSpin(snap.LastSpin);
                LastSpinConfidenceText.Text = $"{snap.LastSpin.Timestamp:HH:mm:ss}, leitura {(snap.LastSpin.Confidence * 100).ToString("F0", PtBr)}%";
                LastSpinConfidenceText.ToolTip = $"Giro {snap.LastSpin.Round}. O percentual é a confiança da leitura.";
                snap.RecentSpinOutcomes.TryGetValue(snap.LastSpin.Round, out var lastOutcome);
                LastSpinOutcomeText.Text = lastOutcome?.Hit switch
                {
                    true => $"Acertou {FormatSigned(lastOutcome.NetUnits)}",
                    false => $"Errou {FormatSigned(lastOutcome.NetUnits)}",
                    _ => string.Empty
                };
                LastSpinOutcomeText.Foreground = GetOutcomeBrush(lastOutcome);
                LastSpinOutcomeText.ToolTip = DescribeOutcome(lastOutcome);
            }
            else
            {
                LastSpinNumberText.Text = "—";
                LastSpinBadge.Background = BallBlack;
                LastSpinTitleText.Text = "Sem leitura";
                LastSpinDetailText.Text = "Aguardando giro";
                LastSpinConfidenceText.Text = string.Empty;
                LastSpinOutcomeText.Text = string.Empty;
            }
            SpinCountersText.Text = $"{snap.SessionSpins} giros na sessão, {snap.TotalSpins} ao todo";

            // Últimos números (só redesenha quando muda, para não quebrar as dicas)
            string recentKey = BuildRecentSpinsKey(snap.RecentSpins, snap.RecentSpinOutcomes);
            if (!string.Equals(recentKey, _lastRecentSpinsKey, StringComparison.Ordinal))
            {
                _lastRecentSpinsKey = recentKey;
                RecentSpinsPanel.Children.Clear();
                int hits = 0;
                int judged = 0;
                foreach (var r in snap.RecentSpins)
                {
                    snap.RecentSpinOutcomes.TryGetValue(r.Round, out var outcome);
                    if (outcome?.Hit != null) judged++;
                    if (outcome?.Hit == true) hits++;
                    RecentSpinsPanel.Children.Add(BuildSpinTile(r, outcome, RecentSpinsPanel.Children.Count));
                }

                RecentOutcomesSummaryText.Text = judged > 0
                    ? $"{hits} de {judged} indicações certas"
                    : "Sem indicações ainda";
            }

            // Palpite
            var rec = snap.ActiveRecommendation;
            ActiveStrategyTitle.Text = CasinoDisplayText.Pretty(rec.Name);
            ActiveStrategyCount.Text = rec.IsActionable
                ? (rec.TableTargets.Count == 1 ? "1 casa" : $"{rec.TableTargets.Count} casas")
                : string.Empty;
            ActiveStrategyTargets.Text = CasinoDisplayText.Pretty(rec.TargetDescription);
            ActiveStrategyTargets.ToolTip = ActiveStrategyTargets.Text;
            RenderBoard(rec);

            // Ranking (só redesenha quando muda, para não quebrar cliques e dicas)
            string pinnedKey = settings?.PinnedStrategyKey ?? string.Empty;
            string topKey = BuildTopStrategiesKey(snap.TopStrategies, pinnedKey) + "|" + rec.Key + "|" + chipValue;
            if (!string.Equals(topKey, _lastTopStrategiesKey, StringComparison.Ordinal))
            {
                _lastTopStrategiesKey = topKey;
                TopStrategiesPanel.Children.Clear();
                int rank = 1;
                foreach (var st in snap.TopStrategies)
                {
                    bool isPinned = string.Equals(pinnedKey, st.Key, StringComparison.OrdinalIgnoreCase);
                    bool isActive = rec.IsActionable && string.Equals(rec.Key, st.Key, StringComparison.OrdinalIgnoreCase);
                    TopStrategiesPanel.Children.Add(BuildStrategyRow(st, rank++, isPinned, isActive, chipValue));
                }
            }
        }

        // Número lido com a marca de acerto ou erro da indicação embaixo.
        private StackPanel BuildSpinTile(RouletteSpinRow r, CasinoSpinOutcome? outcome, int age)
        {
            var tile = new StackPanel
            {
                Margin = new Thickness(0, 0, 4, 0),
                // Do mais novo para o mais antigo: os últimos vão apagando.
                Opacity = Math.Max(0.55, 1.0 - 0.03 * age),
                Background = Brushes.Transparent,
                ToolTip = $"Giro {r.Round}: {r.Number} {r.Color.ToLower(PtBr)}, às {r.Timestamp:HH:mm:ss}\n{DescribeOutcome(outcome)}"
            };
            tile.Children.Add(new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = GetColorBrush(r.Color),
                Child = new TextBlock
                {
                    Text = r.Number.ToString(CultureInfo.InvariantCulture),
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            tile.Children.Add(new TextBlock
            {
                Text = outcome?.Hit switch { true => "✓", false => "✕", _ => "·" },
                Foreground = GetOutcomeBrush(outcome),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return tile;
        }

        private static Brush GetOutcomeBrush(CasinoSpinOutcome? outcome) => outcome?.Hit switch
        {
            true => PositiveBrush,
            false => NegativeBrush,
            _ => TextFaint
        };

        private static string DescribeOutcome(CasinoSpinOutcome? outcome)
        {
            if (outcome?.Hit == null) return "Sem indicação neste giro";
            string result = outcome.Hit == true ? "Acertou" : "Errou";
            return $"{result} ({FormatSigned(outcome.NetUnits)} un.) com {CasinoDisplayText.Pretty(outcome.StrategyName)}\n{CasinoDisplayText.Pretty(outcome.TargetDescription)}";
        }

        private Button BuildStrategyRow(StrategyState st, int rank, bool isPinned, bool isActive, int chipValue)
        {
            int profitBase1k = st.Balance - RouletteCore.InitialBankroll;
            long scaledProfit = CasinoDisplayText.ScalePaperBase1kProfit(profitBase1k, chipValue);
            string chipLabel = CasinoDisplayText.FormatChipLabel(chipValue);
            double roiPct = RouletteCore.GetRoi(st) * 100.0;
            double hitPct = RouletteCore.GetHitRate(st) * 100.0;

            var grid = new Grid();
            foreach (var width in new[] { new GridLength(26), new GridLength(1, GridUnitType.Star), new GridLength(110), new GridLength(80), new GridLength(86) })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });

            void AddCell(int column, string text, Brush brush, bool bold = false, bool right = true)
            {
                var cell = new TextBlock
                {
                    Text = text,
                    Foreground = brush,
                    FontSize = 12,
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                    HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }

            string name = CasinoDisplayText.Pretty(st.ShortName);
            AddCell(0, isPinned ? "★" : rank.ToString(PtBr), isPinned ? CrimsonBrush : TextFaint, bold: true, right: false);
            AddCell(1, isActive ? $"{name} (em uso)" : name, isActive ? MintBrush : TextStrong, bold: isActive || isPinned, right: false);
            AddCell(2, $"{hitPct.ToString("F0", PtBr)}% ({st.Hits} de {st.Bets})", TextSoft);
            AddCell(3, $"{(roiPct > 0 ? "+" : "")}{roiPct.ToString("F1", PtBr)}%", GetSignBrush(roiPct));
            AddCell(4, CasinoDisplayText.FormatMoneyCompact(scaledProfit), GetSignBrush(scaledProfit), bold: true);

            string pinHint = isPinned ? "Clique para voltar à escolha automática" : "Clique para usar sempre esta estratégia";
            var row = new Button
            {
                Style = (Style)FindResource("RankRow"),
                Content = grid,
                ToolTip = $"Saldo com ficha {chipLabel}: {CasinoDisplayText.FormatMoneyExact(scaledProfit)}\n{pinHint}"
            };
            if (isPinned)
                row.Background = RowPinned;
            string capturedKey = st.Key;
            row.Click += (_, _) => TogglePinStrategy(capturedKey);
            return row;
        }

        private static string FormatSigned(int value) => value > 0 ? $"+{value.ToString("N0", PtBr)}" : value.ToString("N0", PtBr);

        private static Brush GetSignBrush(double value) =>
            value > 0 ? PositiveBrush : (value < 0 ? NegativeBrush : TextStrong);

        private void RenderActivityConsole(IReadOnlyList<CasinoActivityEntry> entries)
        {
            string key = entries.Count == 0
                ? "empty"
                : $"{entries.Count}|{entries[^1].Timestamp.Ticks}|{entries[^1].Tag}|{entries[^1].Message}";
            if (string.Equals(key, _lastActivityKey, StringComparison.Ordinal))
                return;
            _lastActivityKey = key;

            ActivityConsoleList.Children.Clear();
            foreach (var entry in entries)
            {
                Brush tagBrush = entry.Level switch
                {
                    "success" => PositiveBrush,
                    "warn" => WarningBrush,
                    "error" => NegativeBrush,
                    _ => entry.Tag == "GIRO" ? TextStrong : InfoBrush
                };

                var line = new TextBlock
                {
                    FontFamily = ConsoleFont,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 8, 5)
                };
                line.Inlines.Add(new System.Windows.Documents.Run($"{entry.Timestamp:HH:mm:ss}  ") { Foreground = TextFaint });
                line.Inlines.Add(new System.Windows.Documents.Run($"{entry.Tag,-8}") { Foreground = tagBrush, FontWeight = FontWeights.Bold });
                line.Inlines.Add(new System.Windows.Documents.Run(entry.Message) { Foreground = TextSoft });
                ActivityConsoleList.Children.Add(line);
            }

            ConsoleFooterText.Text = entries.Count == 1 ? "1 evento" : $"{entries.Count} eventos (guarda os últimos 150)";
            if (_showingConsole)
                ConsoleScrollViewer.ScrollToEnd();
        }

        private static string BuildRecentSpinsKey(
            IReadOnlyList<RouletteSpinRow> spins,
            IReadOnlyDictionary<int, CasinoSpinOutcome> outcomes)
        {
            if (spins.Count == 0) return string.Empty;
            var sb = new StringBuilder(spins.Count * 12);
            for (int i = 0; i < spins.Count; i++)
            {
                var s = spins[i];
                char o = outcomes.TryGetValue(s.Round, out var outc)
                    ? (outc.Hit == true ? 'H' : (outc.Hit == false ? 'M' : 'N'))
                    : '-';
                sb.Append(s.Round).Append(':').Append(s.Number).Append(':').Append(o).Append(';');
            }
            return sb.ToString();
        }

        private static string BuildTopStrategiesKey(IReadOnlyList<StrategyState> strategies, string pinnedKey)
        {
            var sb = new StringBuilder(192);
            sb.Append(pinnedKey).Append('|');
            for (int i = 0; i < strategies.Count; i++)
            {
                var s = strategies[i];
                sb.Append(s.Key).Append(':').Append(s.Balance).Append(':').Append(s.Hits).Append('/').Append(s.Bets).Append(';');
            }
            return sb.ToString();
        }

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            // Dispara também durante o InitializeComponent, antes de os painéis existirem.
            if (ConsolePanel == null) return;

            FrameworkElement active = TabPerformance.IsChecked == true ? PerformancePanel
                : TabAutoBet.IsChecked == true ? AutoBetPanel
                : TabSettings.IsChecked == true ? SettingsPanel
                : TabConsole.IsChecked == true ? ConsolePanel
                : LivePanel;

            foreach (var panel in new FrameworkElement[] { LivePanel, PerformancePanel, AutoBetPanel, SettingsPanel, ConsolePanel })
                panel.Visibility = ReferenceEquals(panel, active) ? Visibility.Visible : Visibility.Collapsed;

            _showingConsole = ReferenceEquals(active, ConsolePanel);
            CasinoMenu.ScrollToTop();
            if (_showingConsole)
                ConsoleScrollViewer.ScrollToEnd();

            if (SystemParameters.ClientAreaAnimation)
                active.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
        }

        // O console ocupa a altura livre, para rolar só a lista e não a página.
        private void CasinoMenu_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ConsoleBox != null)
                ConsoleBox.Height = Math.Max(180, e.NewSize.Height - 54);
        }

        private void CopyConsoleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastActivityLog.Count == 0) return;
            var sb = new StringBuilder();
            foreach (var entry in _lastActivityLog)
                sb.AppendLine($"[{entry.Timestamp:HH:mm:ss}] [{entry.Tag}] {entry.Message}");
            try
            {
                Clipboard.SetText(sb.ToString());
                LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Log do Console de Atividade copiado.", true, 2000);
            }
            catch { }
        }

        private void ClearConsoleButton_Click(object sender, RoutedEventArgs e)
        {
            _manager?.ClearActivityLog();
        }

        private void RenderSessionSummary(CasinoStateSnapshot snap)
        {
            int chipValue = ActiveSimulationChipValue;
            string chipLabel = CasinoDisplayText.FormatChipLabel(chipValue);

            _suppressUiEvents = true;
            try
            {
                SelectByTag(SummarySourceComboBox, snap.SummarySource.ToString());
                SyncSimulationChipControls(chipValue);
            }
            finally
            {
                _suppressUiEvents = false;
            }

            var sum = snap.SessionSummary;
            SummarySourceSubtitleText.Text = sum.SourceLabel.Replace("CSV • ", string.Empty, StringComparison.Ordinal);

            SummaryNetProfitText.Text = CasinoDisplayText.FormatChipMoney(sum.NetUnits, chipValue);
            SummaryNetProfitText.Foreground = GetSignBrush(sum.NetUnits);
            SummaryNetProfitText.ToolTip = $"{CasinoDisplayText.FormatChipMoneyExact(sum.NetUnits, chipValue)} ({FormatSigned(sum.NetUnits)} un. · ficha {chipLabel})";
            SummaryRoiText.Text = $"{FormatSigned(sum.NetUnits)} un. · Retorno {(sum.RoiPct > 0 ? "+" : "")}{sum.RoiPct.ToString("F1", PtBr)}%";

            SummaryHitRateText.Text = $"{sum.HitRatePct.ToString("F1", PtBr)}%";
            SummaryHitsRatioText.Text = $"{sum.Hits} de {sum.BetsSettled} apostas";

            SummaryStreaksText.Text = $"{sum.MaxWinStreak} V · {sum.MaxLossStreak} D";
            SummaryStreaksText.ToolTip = "Vitórias e derrotas seguidas";
            SummaryCurrentStreakText.Text = sum.CurrentStreak switch
            {
                > 0 => $"Atual: {sum.CurrentStreak} V",
                < 0 => $"Atual: {Math.Abs(sum.CurrentStreak)} D",
                _ => "Atual: nenhuma"
            };

            SummaryDrawdownText.Text = sum.MaxDrawdownUnits > 0
                ? CasinoDisplayText.FormatChipMoney(-sum.MaxDrawdownUnits, chipValue)
                : "$0";
            SummaryDrawdownText.ToolTip = sum.MaxDrawdownUnits > 0
                ? $"{CasinoDisplayText.FormatChipMoneyExact(-sum.MaxDrawdownUnits, chipValue)} (-{sum.MaxDrawdownUnits.ToString("N0", PtBr)} un. · ficha {chipLabel})"
                : "Sem queda registrada";
            string ddUnitsSuffix = sum.MaxDrawdownUnits > 0 ? $"-{sum.MaxDrawdownUnits.ToString("N0", PtBr)} un. · " : string.Empty;
            SummaryParoliText.Text = sum.HasPendingBet
                ? $"{ddUnitsSuffix}Paroli {sum.CurrentParoliMultiplier}x, aposta em curso"
                : $"{ddUnitsSuffix}Paroli {sum.CurrentParoliMultiplier}x";

            SummaryStopReasonText.Text = sum.StopReason ?? string.Empty;
            SummaryStopReasonText.Visibility = string.IsNullOrEmpty(sum.StopReason) ? Visibility.Collapsed : Visibility.Visible;

            bool curveChanged = !_hasRenderedChart || _lastChartChipValue != chipValue || !AreCurvesEqual(_lastEquityCurve, sum.EquityCurve);
            _lastEquityCurve = sum.EquityCurve;
            if (curveChanged)
                RenderEquityChart(_lastEquityCurve, forceRedraw: true);
        }

        private static bool AreCurvesEqual(IReadOnlyList<int>? a, IReadOnlyList<int>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private void RenderEquityChart(IReadOnlyList<int> curve, bool forceRedraw = false)
        {
            double w = EquityChartCanvas.ActualWidth;
            double h = EquityChartCanvas.ActualHeight;
            int chipValue = ActiveSimulationChipValue;
            if (!forceRedraw && _hasRenderedChart &&
                _lastChartChipValue == chipValue &&
                Math.Abs(w - _lastChartWidth) < 0.5 &&
                Math.Abs(h - _lastChartHeight) < 0.5)
            {
                return;
            }

            _lastChartWidth = w;
            _lastChartHeight = h;
            _lastChartChipValue = chipValue;
            _hasRenderedChart = true;

            EquityChartCanvas.Children.Clear();

            if (curve == null || curve.Count < 2)
            {
                EquityChartRangeText.Text = string.Empty;
                EquityChartEmptyText.Visibility = Visibility.Visible;
                return;
            }

            EquityChartEmptyText.Visibility = Visibility.Collapsed;

            int minVal = 0;
            int maxVal = 0;
            for (int i = 0; i < curve.Count; i++)
            {
                if (curve[i] < minVal) minVal = curve[i];
                if (curve[i] > maxVal) maxVal = curve[i];
            }

            string chipLabel = CasinoDisplayText.FormatChipLabel(chipValue);
            string minMoney = CasinoDisplayText.FormatChipMoney(minVal, chipValue);
            string maxMoney = CasinoDisplayText.FormatChipMoney(maxVal, chipValue);
            EquityChartRangeText.Text = $"Banca em {curve.Count - 1} apostas (ficha {chipLabel}): entre {minMoney} e {maxMoney} ({FormatSigned(minVal)} a {FormatSigned(maxVal)} un.)";

            if (w < 20 || h < 20)
                return;

            const double padX = 4;
            const double padY = 6;
            double plotW = Math.Max(1, w - padX * 2);
            double plotH = Math.Max(1, h - padY * 2);
            double range = Math.Max(1, maxVal - minVal);

            double MapY(double val) => padY + ((maxVal - val) / range) * plotH;
            double zeroY = MapY(0);

            var zeroLine = new System.Windows.Shapes.Line
            {
                X1 = padX,
                X2 = w - padX,
                Y1 = zeroY,
                Y2 = zeroY,
                Stroke = ChartZeroLineBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            EquityChartCanvas.Children.Add(zeroLine);

            var points = new PointCollection(curve.Count);
            var fillPoints = new PointCollection(curve.Count + 2);
            fillPoints.Add(new Point(padX, zeroY));

            for (int i = 0; i < curve.Count; i++)
            {
                double x = padX + (plotW * i / Math.Max(1, curve.Count - 1));
                double y = MapY(curve[i]);
                var pt = new Point(x, y);
                points.Add(pt);
                fillPoints.Add(pt);
            }

            fillPoints.Add(new Point(padX + plotW, zeroY));

            int lastVal = curve[^1];
            Brush strokeBrush = lastVal > 0 ? PositiveBrush : (lastVal < 0 ? NegativeBrush : TextSoft);
            Brush fillBrush = lastVal >= 0 ? ChartGainFill : ChartLossFill;

            var area = new System.Windows.Shapes.Polygon
            {
                Points = fillPoints,
                Fill = fillBrush,
                StrokeThickness = 0
            };
            EquityChartCanvas.Children.Add(area);

            var line = new System.Windows.Shapes.Polyline
            {
                Points = points,
                Stroke = strokeBrush,
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            };
            EquityChartCanvas.Children.Add(line);

            Point lastPt = points[^1];
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = strokeBrush
            };
            Canvas.SetLeft(dot, lastPt.X - 3);
            Canvas.SetTop(dot, lastPt.Y - 3);
            EquityChartCanvas.Children.Add(dot);
        }

        private void EquityChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RenderEquityChart(_lastEquityCurve);
        }

        private void ToggleSimulationButton_Click(object sender, RoutedEventArgs e)
        {
            if (_manager == null) return;
            if (!_manager.IsRunning && !_manager.SimulationModeEnabled)
            {
                LogManager.Log(LogManager.LogLevel.Warning, "Ative o Leitor de Cassino antes de ligar o Modo Simulação.", true, 3000);
                return;
            }
            _manager.SetSimulationModeEnabled(!_manager.SimulationModeEnabled);
        }

        private void SummarySourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            string tag = (SummarySourceComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "CsvAllHistory";
            if (Enum.TryParse<CasinoSummarySource>(tag, ignoreCase: true, out var source))
            {
                _manager.SetSummarySource(source);
            }
        }

        private void SimulationChipComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            string tag = (SimulationChipComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1000";
            if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int chipValue))
            {
                ApplySimulationChipValue(chipValue);
            }
        }

        private void LiveChipPill_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            if (sender is RadioButton rb &&
                int.TryParse(rb.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int chipValue))
            {
                ApplySimulationChipValue(chipValue);
            }
        }

        private void ApplySimulationChipValue(int chipValue)
        {
            if (_manager == null) return;
            int normalized = CasinoSettings.NormalizeSimulationChipValue(chipValue);
            if (_manager.Settings.SimulationChipValue == normalized)
                return;

            _manager.UpdateSettings(s => s.SimulationChipValue = normalized);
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

        private void UpdateAntiAfkUiState()
        {
            int intervalSec = (int)Math.Round(AntiAfkIntervalSlider.Value);
            AntiAfkIntervalLabel.Text = $"{intervalSec} s";
            AntiAfkIntervalPanel.Visibility = AntiAfkCheckBox.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void AntiAfkSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            UpdateAntiAfkUiState();
            if (sender is Slider)
            {
                _antiAfkDebounceTimer.Stop();
                _antiAfkDebounceTimer.Start();
            }
            else
            {
                _antiAfkDebounceTimer.Stop();
                CommitAntiAfkSettings();
            }
        }

        private void CommitAntiAfkSettings()
        {
            if (_manager == null) return;
            bool enabled = AntiAfkCheckBox.IsChecked == true;
            int intervalSec = Math.Clamp((int)Math.Round(AntiAfkIntervalSlider.Value), 30, 240);
            _manager.UpdateSettings(s =>
            {
                s.AntiAfkEnabled = enabled;
                s.AntiAfkIntervalSeconds = intervalSec;
            });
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
            var mode = tag switch
            {
                "Ensemble" => CasinoEngineMode.EnsembleNativePlusOnnx,
                "Onnx" => CasinoEngineMode.CasinoOnnxModel,
                _ => CasinoEngineMode.NativeRouletteTemplate
            };
            string selectedModel = (CasinoOnnxModelComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

            bool ok = _manager.SelectEngineMode(mode, selectedModel, out string status);
            if (!ok && mode is CasinoEngineMode.CasinoOnnxModel or CasinoEngineMode.EnsembleNativePlusOnnx)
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

            if (_manager.Settings.EngineMode is CasinoEngineMode.CasinoOnnxModel or CasinoEngineMode.EnsembleNativePlusOnnx)
            {
                _manager.SelectEngineMode(_manager.Settings.EngineMode, selectedModel, out string status);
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
                "Limpar todo o histórico de giros do Cassino e resetar a banca simulada?\n(Um backup automático .bak será salvo antes da limpeza.)",
                "ZYREX • KORVUS Cassino",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm == MessageBoxResult.Yes)
                _manager?.ClearHistory();
        }

        private void AutoBetSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;

            UpdateAutoBetSliderLabelsFromSliders();
            if (sender is Slider)
            {
                // Debounce rapid slider drags to avoid excessive JSON saves and CSV replays.
                _sliderDebounceTimer.Stop();
                _sliderDebounceTimer.Start();
            }
            else
            {
                _sliderDebounceTimer.Stop();
                CommitAutoBetSettings();
            }
        }

        private void AutoBetStopKeyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents || _manager == null) return;
            string key = (AutoBetStopKeyComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "F8";
            _manager.UpdateSettings(s => s.AutoBetStopKey = key);
            _mainWindow?.UpdateCasinoAutoBetStopKey(key);
            LogManager.Log(LogManager.LogLevel.Info, $"[Cassino] Tecla para desativar Auto-Aposta definida para {key}.", true, 2500);
        }

        private void CommitAutoBetSettings()
        {
            if (_manager == null) return;

            double delay = AutoDelaySlider.Value;
            int interval = (int)Math.Round(AutoIntervalSlider.Value);
            int clicks = (int)Math.Round(AutoClicksSlider.Value);
            int maxChips = (int)Math.Round(AutoMaxChipsSlider.Value);
            int maxBets = (int)Math.Round(AutoMaxSlider.Value);
            int stopWin = (int)Math.Round(StopWinSlider.Value);
            int stopLoss = (int)Math.Round(StopLossSlider.Value);
            int maxLosses = (int)Math.Round(MaxLossesSlider.Value);
            bool useParoli = ParoliProgressionCheckBox.IsChecked == true;
            bool reqFg = RequireForegroundCheckBox.IsChecked == true;
            string stopKey = (AutoBetStopKeyComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _manager.Settings.AutoBetStopKey;

            _manager.UpdateSettings(s =>
            {
                s.AutoBetDelaySeconds = delay;
                s.AutoBetClickIntervalMs = interval;
                s.AutoBetClicksPerTarget = clicks;
                s.AutoBetMaxChipsPerSpin = maxChips;
                s.AutoBetMaxBetsPerSession = maxBets;
                s.AutoBetStopWinUnits = stopWin;
                s.AutoBetStopLossUnits = stopLoss;
                s.AutoBetMaxConsecutiveLosses = maxLosses;
                s.AutoBetUseParoliProgression = useParoli;
                s.AutoBetRequireForeground = reqFg;
                s.AutoBetPauseOnMouseMove = false;
                s.AutoBetStopKey = stopKey;
            });
        }

        public void Dispose()
        {
            _sliderDebounceTimer.Stop();
            _antiAfkDebounceTimer.Stop();
            if (_manager != null)
            {
                _manager.StateUpdated -= OnCasinoStateUpdated;
                _manager.Dispose();
                _manager = null;
            }
        }
    }
}
