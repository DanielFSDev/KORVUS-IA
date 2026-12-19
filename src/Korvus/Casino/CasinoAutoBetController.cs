using InputLogic;
using Other;
using System.Runtime.InteropServices;

namespace Korvus.Casino
{
    internal sealed class CasinoAutoBetController
    {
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

        public string LastStatus { get; private set; } = "Desativado";
        public int AutoBetsExecutedThisSession { get; private set; }
        public DateTime? LastBetTime { get; private set; }

        public void ResetSessionCounter()
        {
            AutoBetsExecutedThisSession = 0;
            LastBetTime = null;
        }

        public void SetStatus(string status)
        {
            LastStatus = status;
        }

        public async Task<(bool Placed, bool AbortedByUser, int EffectiveClicksPerTarget, string Status)> ExecuteBetAsync(
            IntPtr gameHwnd,
            int winLeft,
            int winTop,
            int winWidth,
            int winHeight,
            IReadOnlyList<string> targets,
            CasinoSettings settings,
            int paroliMultiplier,
            CancellationToken ct)
        {
            if (targets.Count == 0)
            {
                LastStatus = "Sem alvos ativos para apostar";
                return (false, false, 0, LastStatus);
            }

            if (settings.AutoBetMaxBetsPerSession > 0 && AutoBetsExecutedThisSession >= settings.AutoBetMaxBetsPerSession)
            {
                LastStatus = $"Limite de {settings.AutoBetMaxBetsPerSession} apostas atingido (pausado)";
                return (false, true, 0, LastStatus);
            }

            if (settings.AutoBetRequireForeground && !WindowCaptureHelper.IsWindowInForeground(gameHwnd))
            {
                LastStatus = "Ignorado: janela do jogo não está em foco";
                return (false, false, 0, LastStatus);
            }

            int delayMs = (int)Math.Round(settings.AutoBetDelaySeconds * 1000.0);
            if (delayMs > 0)
            {
                LastStatus = $"Aguardando {settings.AutoBetDelaySeconds:F1}s para apostar...";
                try
                {
                    await Task.Delay(delayMs, ct);
                }
                catch (OperationCanceledException)
                {
                    LastStatus = "Cancelado";
                    return (false, false, 0, LastStatus);
                }
            }

            if (ct.IsCancellationRequested)
            {
                LastStatus = "Cancelado";
                return (false, false, 0, LastStatus);
            }

            if (settings.AutoBetRequireForeground && !WindowCaptureHelper.IsWindowInForeground(gameHwnd))
            {
                LastStatus = "Ignorado: foco saiu do jogo antes do clique";
                return (false, false, 0, LastStatus);
            }

            int baseClicks = Math.Clamp(settings.AutoBetClicksPerTarget, 1, 5);
            int mult = Math.Clamp(paroliMultiplier, 1, 4);
            int clickCountPerTarget = Math.Clamp(baseClicks * mult, 1, 20);
            int baseIntervalMs = Math.Clamp(settings.AutoBetClickIntervalMs, 50, 500);
            int totalClicks = 0;

            LastStatus = mult > 1
                ? $"Apostando em {targets.Count} alvo(s) (Paroli {mult}x)..."
                : $"Apostando em {targets.Count} alvo(s)...";
            Interlocked.Increment(ref _activeBetCount);
            try
            {
            foreach (string target in targets)
            {
                if (ct.IsCancellationRequested)
                {
                    LastStatus = "Interrompido";
                    return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                }

                if (!RouletteCore.TableCoordsNorm.TryGetValue(target, out var norm))
                    continue;

                if (settings.AutoBetRequireForeground && !WindowCaptureHelper.IsWindowInForeground(gameHwnd))
                {
                    LastStatus = "Interrompido: foco saiu do jogo";
                    return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                }

                int screenX = winLeft + (int)Math.Round(norm.X * winWidth);
                int screenY = winTop + (int)Math.Round(norm.Y * winHeight);

                if (!MoveCursorAbsolute(screenX, screenY))
                {
                    LastStatus = "Falha ao mover cursor (SendInput)";
                    return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                }

                try
                {
                    await Task.Delay(25, ct);
                }
                catch (OperationCanceledException)
                {
                    LastStatus = "Interrompido";
                    return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                }

                for (int c = 0; c < clickCountPerTarget; c++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        LastStatus = "Interrompido";
                        return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                    }

                    if (settings.AutoBetPauseOnMouseMove && GetCursorPos(out POINT curPos))
                    {
                        int dist = Math.Abs(curPos.X - screenX) + Math.Abs(curPos.Y - screenY);
                        if (dist > 35)
                        {
                            LastStatus = "Pausado: movimento manual do mouse detectado";
                            LogManager.Log(LogManager.LogLevel.Warning, "[Cassino Auto-Aposta] Pausado porque o mouse foi movido manualmente.", true, 3000);
                            return (totalClicks > 0, true, clickCountPerTarget, LastStatus);
                        }
                    }

                    SendLeftClick();
                    totalClicks++;

                    int jitter = Random.Shared.Next(-15, 22);
                    int waitMs = Math.Max(45, baseIntervalMs + jitter);
                    try
                    {
                        await Task.Delay(waitMs, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        LastStatus = "Interrompido";
                        return (totalClicks > 0, false, clickCountPerTarget, LastStatus);
                    }
                }
            }
            }
            finally
            {
                Interlocked.Decrement(ref _activeBetCount);
            }

            if (totalClicks > 0)
            {
                AutoBetsExecutedThisSession++;
                LastBetTime = DateTime.Now;
                string multTag = mult > 1 ? $" • Paroli {mult}x" : string.Empty;
                LastStatus = $"Aposta enviada ({targets.Count} alvos, {totalClicks} cliques{multTag}) às {LastBetTime:HH:mm:ss}";
                LogManager.Log(LogManager.LogLevel.Info, $"[Cassino Auto-Aposta] {LastStatus}", false);
                return (true, false, clickCountPerTarget, LastStatus);
            }

            LastStatus = "Nenhum alvo válido encontrado na mesa";
            return (false, false, 0, LastStatus);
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

        private static void SendLeftClick()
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
                return;
            }

            Thread.Sleep(24);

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

            if (SendInput(1, up, InputSize) != 1)
            {
                InputBindingManager.CancelInjectedLeftClick(upId, isDown: false);
            }
        }
    }
}
