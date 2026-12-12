using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class GameSession : IDisposable
    {
        private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan RestartGrace = TimeSpan.FromSeconds(7);

        private readonly Window launcher;
        private readonly Action<bool> setWaiting;
        private readonly Action<string> showError;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch launchTime = new Stopwatch();
        private readonly Stopwatch handoffTime = new Stopwatch();
        private readonly Stopwatch restartGap = new Stopwatch();
        private readonly int sessionId;
        private Process game;
        private NativeGameWindow gameWindow;
        private bool launcherReturned;

        internal GameSession(Window launcher, Action<bool> setWaiting, Action<string> showError)
        {
            this.launcher = launcher;
            this.setWaiting = setWaiting;
            this.showError = showError;
            using (Process current = Process.GetCurrentProcess())
                sessionId = current.SessionId;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate { CheckGame(); };
        }

        internal void Start(string steam, Action<ProcessStartInfo> open)
        {
            if (timer.IsEnabled && !launcherReturned)
                return;

            if (launcherReturned)
                Dispose();

            showError(string.Empty);
            setWaiting(true);
            launchTime.Restart();

            bool gameStarting;
            if (!AttachRunningGame(out gameStarting) && !gameStarting)
            {
                try
                {
                    open(new ProcessStartInfo(steam, "-applaunch " + Installation.AppId)
                    {
                        WorkingDirectory = Path.GetDirectoryName(steam),
                        UseShellExecute = false
                    });
                }
                catch (Win32Exception)
                {
                    End("No se pudo abrir Steam. Inténtalo de nuevo.");
                    return;
                }
            }

            timer.Start();
        }

        private void CheckGame()
        {
            bool gameStarting;
            if (game == null)
            {
                if (!AttachRunningGame(out gameStarting) && launchTime.Elapsed >= LaunchTimeout)
                    End("No se pudo abrir la ventana del juego. Revisa Geometry Dash en Steam.");
                return;
            }

            if (gameWindow.IsVisible)
            {
                HideLauncherAfterReturn();
                handoffTime.Reset();
                restartGap.Reset();
                gameWindow.KeepTitle();
                return;
            }

            handoffTime.Start();
            if (TryAttachWindow(game) || AttachRunningGame(out gameStarting))
                return;

            if (gameStarting)
                restartGap.Reset();
            else
                restartGap.Start();

            if (handoffTime.Elapsed >= LaunchTimeout)
                End(string.Empty);
            else if (!launcherReturned && restartGap.Elapsed >= RestartGrace)
            {
                launcherReturned = true;
                setWaiting(false);
                ShowLauncher();
            }
        }

        private bool AttachRunningGame(out bool gameStarting)
        {
            gameStarting = false;
            Process[] processes = Process.GetProcessesByName(Installation.GameProcessName);
            try
            {
                foreach (Process process in processes)
                {
                    if ((game != null && process.Id == game.Id) || !IsRunningInSession(process))
                        continue;

                    gameStarting = true;
                    if (TryAttachWindow(process))
                        return true;
                }

                return false;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    if (process != game)
                        process.Dispose();
                }
            }
        }

        private bool TryAttachWindow(Process process)
        {
            IntPtr handle = FindWindow(process);
            if (handle == IntPtr.Zero)
                return false;

            if (gameWindow != null && gameWindow.Matches(handle, process.Id))
            {
                gameWindow.KeepTitle();
            }
            else
            {
                var branded = NativeGameWindow.TryBrand(handle, process.Id);
                if (branded == null)
                    return false;

                bool firstWindow = game == null;
                if (gameWindow != null) gameWindow.Dispose();
                if (game != null && game != process) game.Dispose();
                game = process;
                gameWindow = branded;

                if (firstWindow)
                {
                    gameWindow.AlignWith(launcher);
                    launcher.Hide();
                    gameWindow.Activate();
                }
            }

            HideLauncherAfterReturn();
            handoffTime.Reset();
            restartGap.Reset();
            return true;
        }

        private bool IsRunningInSession(Process process)
        {
            try { return process.SessionId == sessionId && !process.HasExited; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        private IntPtr FindWindow(Process process)
        {
            try
            {
                process.Refresh();
                if (process.HasExited)
                    return IntPtr.Zero;
                IntPtr handle = process.MainWindowHandle;
                return NativeGameWindow.IsReady(handle, process.Id) ? handle :
                    NativeGameWindow.FindVisible(process.Id, gameWindow == null ? null : gameWindow.WindowClass);
            }
            catch (InvalidOperationException) { return IntPtr.Zero; }
            catch (Win32Exception) { return IntPtr.Zero; }
        }

        private void End(string error)
        {
            bool returnToLauncher = game != null && !launcherReturned;
            Dispose();
            setWaiting(false);
            showError(error);

            if (returnToLauncher)
                ShowLauncher();
        }

        private void ShowLauncher()
        {
            launcher.Show();
            launcher.Activate();
        }

        private void HideLauncherAfterReturn()
        {
            if (!launcherReturned)
                return;

            launcherReturned = false;
            setWaiting(true);
            launcher.Hide();
        }

        public void Dispose()
        {
            timer.Stop();
            launchTime.Reset();
            handoffTime.Reset();
            restartGap.Reset();
            if (gameWindow != null) gameWindow.Dispose();
            if (game != null) game.Dispose();
            gameWindow = null;
            game = null;
            launcherReturned = false;
        }
    }
}
