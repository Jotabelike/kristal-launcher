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
        private readonly Action onGameStart;
        private readonly Action releaseSession;
        private readonly Action onGameEnd;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch launchTime = new Stopwatch();
        private readonly Stopwatch handoffTime = new Stopwatch();
        private readonly Stopwatch restartGap = new Stopwatch();
        private readonly int sessionId;
        private Process game;
        private NativeGameWindow gameWindow;
        private Process localProcess;
        private string localExecutable;
        private bool launcherReturned;
        private bool sessionActive;

        internal GameSession(Window launcher, Action<bool> setWaiting, Action<string> showError, Action onGameStart, Action releaseSession = null,
            Action onGameEnd = null)
        {
            this.launcher = launcher;
            this.setWaiting = setWaiting;
            this.showError = showError;
            this.onGameStart = onGameStart;
            this.releaseSession = releaseSession;
            this.onGameEnd = onGameEnd;
            using (Process current = Process.GetCurrentProcess())
                sessionId = current.SessionId;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate { CheckGame(); };
        }

        internal void Start(string executable, bool useLocal, Func<ProcessStartInfo, Process> open, Action prepareSession = null,
            bool safeMode = false)
        {
            if (timer.IsEnabled && !launcherReturned)
                return;

            if (launcherReturned)
                Dispose();

            if (safeMode && Installation.IsGameRunning())
            {
                End(UiLanguage.Text("Cierra Geometry Dash antes de iniciar en modo seguro."));
                return;
            }

            localExecutable = useLocal ? executable : null;
            showError(string.Empty);
            setWaiting(true);
            launchTime.Restart();

            bool gameStarting;
            bool otherInstallation;
            bool attached = AttachRunningGame(out gameStarting, out otherInstallation);
            if (!attached && !gameStarting)
            {
                if (otherInstallation)
                {
                    End(UiLanguage.Text("Cierra la otra instalación de Geometry Dash antes de iniciar este perfil."));
                    return;
                }

                try { if (prepareSession != null) prepareSession(); }
                catch (Exception error)
                {
                    if (!GameTranslation.ExpectedError(error)) throw;
                    End(error.Message);
                    return;
                }

                try
                {
                    Process started = open(new ProcessStartInfo(executable, LaunchArguments(useLocal, safeMode))
                    {
                        WorkingDirectory = Path.GetDirectoryName(executable),
                        UseShellExecute = false
                    });
                    if (useLocal)
                        localProcess = started;
                    else if (started != null)
                        started.Dispose();
                }
                catch (Win32Exception)
                {
                    End(useLocal ? UiLanguage.Text("No se pudo abrir GeometryDash.exe. Revisa la instalación en Ajustes.") :
                        UiLanguage.Text("No se pudo abrir Steam. Inténtalo de nuevo."));
                    return;
                }
            }

            sessionActive = true;
            LauncherLog.Write("Game session started (" + (useLocal ? "local" : "Steam") + (safeMode ? ", Geode safe mode" : "") + ").");
            if (!attached)
                onGameStart();
            timer.Start();
        }

        private void CheckGame()
        {
            bool gameStarting;
            bool otherInstallation;
            if (game == null)
            {
                if (AttachRunningGame(out gameStarting, out otherInstallation))
                {
                    ReleaseLocalProcess();
                    return;
                }

                bool localExited = localProcess != null && localProcess.HasExited && !gameStarting && launchTime.Elapsed >= RestartGrace;
                if (localExited || launchTime.Elapsed >= LaunchTimeout)
                    End(localExecutable == null ? UiLanguage.Text("No se pudo abrir la ventana del juego. Revisa Geometry Dash en Steam.") :
                        UiLanguage.Text("La instalación local no abrió el juego. Si esa copia requiere Steam, elige Steam en Ajustes."));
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
            if (TryAttachWindow(game) || AttachRunningGame(out gameStarting, out otherInstallation))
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
                ReleaseSession();
                setWaiting(false);
                ShowLauncher();
            }
        }

        private bool AttachRunningGame(out bool gameStarting, out bool otherInstallation)
        {
            gameStarting = false;
            otherInstallation = false;
            Process[] processes = Process.GetProcessesByName(Installation.GameProcessName);
            try
            {
                foreach (Process process in processes)
                {
                    if ((game != null && process.Id == game.Id) || !IsRunningInSession(process))
                        continue;

                    if (localExecutable != null && !MatchesExecutable(process, localExecutable))
                    {
                        otherInstallation = true;
                        continue;
                    }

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

        private static bool MatchesExecutable(Process process, string executable)
        {
            try
            {
                ProcessModule module = process.MainModule;
                return module != null && string.Equals(module.FileName, executable, StringComparison.OrdinalIgnoreCase);
            }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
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
                    LauncherLog.Write("Game window detected.");
                    onGameStart();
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
            sessionActive = true;
            setWaiting(true);
            onGameStart();
            launcher.Hide();
        }

        private void ReleaseLocalProcess()
        {
            if (localProcess == null)
                return;

            localProcess.Dispose();
            localProcess = null;
        }

        public void Dispose()
        {
            timer.Stop();
            ReleaseSession();
            launchTime.Reset();
            handoffTime.Reset();
            restartGap.Reset();
            ReleaseLocalProcess();
            if (gameWindow != null) gameWindow.Dispose();
            if (game != null) game.Dispose();
            gameWindow = null;
            game = null;
            localExecutable = null;
            launcherReturned = false;
        }

        internal static string LaunchArguments(bool useLocal, bool safeMode)
        {
            string arguments = useLocal ? "" : "-silent -applaunch " + Installation.AppId;
            return safeMode ? (arguments + " --geode:safe-mode").TrimStart() : arguments;
        }

        private void ReleaseSession()
        {
            if (releaseSession != null) releaseSession();
            if (!sessionActive) return;
            sessionActive = false;
            try
            {
                var process = game ?? localProcess;
                if (process != null && process.HasExited)
                    LauncherLog.Write("Game process exited with code " + process.ExitCode + ".");
                else LauncherLog.Write("Game session ended.");
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            if (onGameEnd != null) onGameEnd();
        }
    }
}
