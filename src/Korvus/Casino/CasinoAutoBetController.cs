using InputLogic;
using Other;
using System.Runtime.InteropServices;

namespace Korvus.Casino
{
    internal sealed record CasinoBetExecution(
        bool Placed,
        bool ShouldDisarm,
        IReadOnlyDictionary<string, int> UnitsByTarget,
        string Status);

    /// <summary>Screen and mouse access used while betting; replaced in tests so no real click is ever sent.</summary>
    internal interface ICasinoBetEnvironment
    {
        CapturedWindowFrame? Capture(string windowTitle, string? windowClass);
        bool IsForeground(IntPtr hwnd);
        bool MoveCursor(int screenX, int screenY);
        (int X, int Y)? GetCursorPosition();
        Task<bool> ClickAsync();
        Task DelayAsync(int milliseconds, CancellationToken ct);
    }

    internal sealed class CasinoAutoBetController
    {
        // Result -> bets open takes ~11s; the whole spin cycle is ~43s.
        private const int TableOpenTimeoutMs = 25_000;
        private const int TablePollMs = 250;
        private const int TableRecheckMs = 700;
        private const int BetRegisterWaitMs = 500;

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private static readonly int InputSize = Marshal.SizeOf<INPUT>();
        private static int _activeBetCount;

        public static bool IsAutoBettingActive => Volatile.Read(ref _activeBetCount) > 0;

        private string _lastStatus = "Desativado";
        private int _autoBetsExecutedThisSession;
        private long _lastBetTimeTicks;

        public string LastStatus
        {
            get => Volatile.Read(ref _lastStatus);
            private set => Volatile.Write(ref _lastStatus, value);
        }

        public int AutoBetsExecutedThisSession => Volatile.Read(ref _autoBetsExecutedThisSession);

        public DateTime? LastBetTime
        {
            get
            {
                long ticks = Volatile.Read(ref _lastBetTimeTicks);
                return ticks > 0 ? new DateTime(ticks) : null;
            }
        }

        public void ResetSessionCounter()
        {
            Interlocked.Exchange(ref _autoBetsExecutedThisSession, 0);
            Interlocked.Exchange(ref _lastBetTimeTicks, 0);
        }

        public void SetStatus(string status)
        {
            LastStatus = status;
        }

        private readonly ICasinoBetEnvironment _env;

        public CasinoAutoBetController(ICasinoBetEnvironment? environment = null)
        {
            _env = environment ?? new Win32BetEnvironment();
        }

        public async Task<CasinoBetExecution> ExecuteBetAsync(
            IReadOnlyList<string> targets,
            CasinoSettings settings,
            int paroliMultiplier,
            CancellationToken ct,
            IReadOnlyDictionary<string, int>? targetWeights = null)
        {
            var units = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            CasinoBetExecution Finish(string status, bool disarm = false)
            {
                LastStatus = status;
                return new CasinoBetExecution(units.Count > 0, disarm, units, status);
            }

            if (targets is null)
                return Finish("Sem alvos ativos para apostar");

            var validTargets = targets.Where(t => RouletteCore.TableCoordsNorm.ContainsKey(t)).ToList();
            if (validTargets.Count == 0)
                return Finish("Sem alvos ativos para apostar");

            if (settings.AutoBetMaxBetsPerSession > 0 && AutoBetsExecutedThisSession >= settings.AutoBetMaxBetsPerSession)
                return Finish($"Limite de {settings.AutoBetMaxBetsPerSession} apostas atingido (pausado)", disarm: true);

            bool cursorPlaced = false;
            int cursorX = 0, cursorY = 0;
            try
            {
                LastStatus = "Aguardando a mesa abrir para apostas...";
                await _env.DelayAsync((int)Math.Round(settings.AutoBetDelaySeconds * 1000.0), ct);

                CapturedWindowFrame? frame = await WaitForOpenTableAsync(settings, ct);
                if (frame == null)
                    return Finish("Mesa não abriu para apostas a tempo — rodada ignorada");

                if (settings.AutoBetRequireForeground && !_env.IsForeground(frame.Hwnd))
                    return Finish("Ignorado: janela do jogo não está em foco");

                int minChips = RouletteCore.ComputeTargetTotalWeight(validTargets, targetWeights);
                if (settings.AutoBetMaxChipsPerSpin > 0 && minChips > settings.AutoBetMaxChipsPerSpin)
                    return Finish($"Ignorado: estratégia exige {minChips} fichas (limite: {settings.AutoBetMaxChipsPerSpin} por giro)");

                int mult = Math.Clamp(paroliMultiplier, 1, 4);
                int clicksPerTarget = RouletteCore.ComputeClicksPerTarget(
                    validTargets,
                    targetWeights,
                    settings.AutoBetClicksPerTarget,
                    mult,
                    settings.AutoBetClickIntervalMs,
                    settings.AutoBetMaxChipsPerSpin);
                int baseIntervalMs = Math.Clamp(settings.AutoBetClickIntervalMs, 50, 500);
                bool[] totalBefore = RouletteTableDetector.ReadTotalBetMask(frame);

                LastStatus = mult > 1
                    ? $"Apostando em {validTargets.Count} alvo(s) (Paroli {mult}x)..."
                    : $"Apostando em {validTargets.Count} alvo(s)...";

                string? interruption = null;
                bool pausedByUser = false;
                Interlocked.Increment(ref _activeBetCount);
                try
                {
                    int sinceTableCheckMs = 0;
                    foreach (string target in validTargets)
                    {
                        int weight = targetWeights != null && targetWeights.TryGetValue(target, out int w) && w > 0 ? w : 1;
                        bool moved = false;

                        for (int c = 0; c < clicksPerTarget * weight; c++)
                        {
                            ct.ThrowIfCancellationRequested();

                            // Checked before any recentering so a manual move between two targets also pauses the bet.
                            if (cursorPlaced && settings.AutoBetPauseOnMouseMove && _env.GetCursorPosition() is { } cur &&
                                Math.Abs(cur.X - cursorX) + Math.Abs(cur.Y - cursorY) > 35)
                            {
                                interruption = "Pausado: movimento manual do mouse detectado";
                                pausedByUser = true;
                                break;
                            }

                            if (sinceTableCheckMs >= TableRecheckMs)
                            {
                                sinceTableCheckMs = 0;
                                var current = _env.Capture(settings.TargetWindowTitle, settings.TargetWindowClass);
                                if (current == null || !RouletteTableDetector.IsBettingOpen(current))
                                {
                                    interruption = "Interrompido: a mesa fechou durante a aposta";
                                    break;
                                }
                                if (current.Left != frame.Left || current.Top != frame.Top ||
                                    current.Width != frame.Width || current.Height != frame.Height)
                                {
                                    moved = false;
                                }
                                frame = current;
                            }

                            if (settings.AutoBetRequireForeground && !_env.IsForeground(frame.Hwnd))
                            {
                                interruption = "Interrompido: foco saiu do jogo";
                                break;
                            }

                            if (!moved)
                            {
                                if (!RouletteCore.TryGetTableCoordNorm(target, frame.Width, frame.Height, out double normX, out double normY))
                                {
                                    interruption = $"Alvo inválido na mesa: {target}";
                                    break;
                                }
                                cursorX = frame.Left + (int)Math.Round(normX * frame.Width);
                                cursorY = frame.Top + (int)Math.Round(normY * frame.Height);
                                if (!_env.MoveCursor(cursorX, cursorY))
                                {
                                    interruption = "Falha ao mover cursor (SendInput)";
                                    break;
                                }
                                cursorPlaced = true;
                                moved = true;
                                await _env.DelayAsync(25, ct);
                                sinceTableCheckMs += 25;
                            }

                            if (!await _env.ClickAsync())
                            {
                                interruption = "Falha ao clicar (SendInput)";
                                break;
                            }
                            units[target] = units.GetValueOrDefault(target) + 1;

                            int waitMs = Math.Max(45, baseIntervalMs + Random.Shared.Next(-15, 22));
                            await _env.DelayAsync(waitMs, ct);
                            sinceTableCheckMs += waitMs + 24;
                        }

                        if (interruption != null)
                            break;
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _activeBetCount);
                }

                if (pausedByUser)
                    LogManager.Log(LogManager.LogLevel.Warning, "[Cassino Auto-Aposta] Pausado porque o mouse foi movido manualmente.", true, 3000);

                if (units.Count == 0)
                    return Finish(interruption ?? "Nenhum clique enviado", pausedByUser);

                // If the "Aposta total" panel did not change at all, the game took no chip (e.g. no chip selected).
                await _env.DelayAsync(BetRegisterWaitMs, ct);
                var after = _env.Capture(settings.TargetWindowTitle, settings.TargetWindowClass);
                if (after != null && RouletteTableDetector.IsBettingOpen(after) &&
                    !RouletteTableDetector.HasTotalBetChanged(totalBefore, RouletteTableDetector.ReadTotalBetMask(after)))
                {
                    units.Clear();
                    const string refused = "Pausado: o jogo não registrou a aposta — selecione uma ficha na mesa e religue";
                    LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino Auto-Aposta] {refused}", true, 5000);
                    return Finish(refused, disarm: true);
                }

                RegisterExecutedBet();
                int totalClicks = units.Values.Sum();
                if (interruption != null)
                    return Finish($"{interruption} ({totalClicks} cliques já enviados)", pausedByUser);

                string multTag = mult > 1 ? $" • Paroli {mult}x" : string.Empty;
                var result = Finish($"Aposta enviada ({units.Count} alvos, {totalClicks} cliques{multTag}) às {LastBetTime:HH:mm:ss}");
                LogManager.Log(LogManager.LogLevel.Info, $"[Cassino Auto-Aposta] {LastStatus}", false);
                return result;
            }
            catch (OperationCanceledException)
            {
                // Chips already clicked stay on the table: report them so the score and stops remain correct.
                if (units.Count == 0)
                    return new CasinoBetExecution(false, false, units, LastStatus); // Keep the reason set by whoever cancelled.

                RegisterExecutedBet();
                return Finish("Interrompido (aposta parcial na mesa)");
            }
        }

        private async Task<CapturedWindowFrame?> WaitForOpenTableAsync(CasinoSettings settings, CancellationToken ct)
        {
            int openReads = 0;
            for (int waited = 0; waited < TableOpenTimeoutMs; waited += TablePollMs)
            {
                var frame = _env.Capture(settings.TargetWindowTitle, settings.TargetWindowClass);
                openReads = frame != null && RouletteTableDetector.IsBettingOpen(frame) ? openReads + 1 : 0;
                if (openReads >= 2)
                    return frame;

                await _env.DelayAsync(TablePollMs, ct);
            }
            return null;
        }

        private void RegisterExecutedBet()
        {
            Interlocked.Increment(ref _autoBetsExecutedThisSession);
            Interlocked.Exchange(ref _lastBetTimeTicks, DateTime.Now.Ticks);
        }

        private sealed class Win32BetEnvironment : ICasinoBetEnvironment
        {
            private byte[]? _buffer;

            public CapturedWindowFrame? Capture(string windowTitle, string? windowClass) =>
                WindowCaptureHelper.CaptureWindow(windowTitle, windowClass, ref _buffer);

            public bool IsForeground(IntPtr hwnd) => WindowCaptureHelper.IsWindowInForeground(hwnd);

            public bool MoveCursor(int screenX, int screenY) => MoveCursorAbsolute(screenX, screenY);

            public (int X, int Y)? GetCursorPosition() => GetCursorPos(out POINT p) ? (p.X, p.Y) : null;

            public Task<bool> ClickAsync() => SendLeftClickAsync();

            public Task DelayAsync(int milliseconds, CancellationToken ct) => Task.Delay(Math.Max(0, milliseconds), ct);
        }

        private static bool MoveCursorAbsolute(int screenX, int screenY)
        {
            int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vWidth = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            int vHeight = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

            int absX = (int)Math.Round(((screenX - vLeft) * 65535.0) / Math.Max(1, vWidth - 1));
            int absY = (int)Math.Round(((screenY - vTop) * 65535.0) / Math.Max(1, vHeight - 1));
            absX = Math.Clamp(absX, 0, 65535);
            absY = Math.Clamp(absY, 0, 65535);

            var inputs = new[]
            {
                new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new INPUTUNION
                    {
                        mi = new MOUSEINPUT
                        {
                            dx = absX,
                            dy = absY,
                            dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
                        }
                    }
                }
            };

            return SendInput(1, inputs, InputSize) == 1;
        }

        private static async Task<bool> SendLeftClickAsync()
        {
            long downId = InputBindingManager.RegisterInjectedLeftClick(isDown: true);
            var down = new[]
            {
                new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new INPUTUNION
                    {
                        mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN }
                    }
                }
            };

            if (SendInput(1, down, InputSize) != 1)
            {
                InputBindingManager.CancelInjectedLeftClick(downId, isDown: true);
                return false;
            }

            // Once the button is down the click always completes, so it is always counted.
            await Task.Delay(24);

            long upId = InputBindingManager.RegisterInjectedLeftClick(isDown: false);
            var up = new[]
            {
                new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new INPUTUNION
                    {
                        mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP }
                    }
                }
            };

            bool upOk = false;
            for (int attempt = 0; attempt < 3 && !upOk; attempt++)
            {
                if (SendInput(1, up, InputSize) == 1)
                {
                    upOk = true;
                }
                else
                {
                    await Task.Delay(10);
                }
            }
            if (!upOk)
            {
                InputBindingManager.CancelInjectedLeftClick(upId, isDown: false);
                // best-effort: try once more without await
                SendInput(1, up, InputSize);
            }

            return true;
        }
    }
}
