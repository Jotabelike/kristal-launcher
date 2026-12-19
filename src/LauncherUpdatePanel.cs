using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class LauncherUpdatePanel
    {
        private readonly Window window;
        private readonly Version current;
        private readonly Func<bool> canUpdate;
        private readonly Button notice;
        private readonly Button check;
        private readonly Button install;
        private readonly ProgressBar progress;
        private readonly TextBlock status;
        private readonly TabControl navigation;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        private LauncherUpdate offered;
        private bool checking;
        private bool closed;

        internal bool IsInstalling { get; private set; }

        internal LauncherUpdatePanel(Window window, Version current, Func<bool> canUpdate)
        {
            this.window = window;
            this.current = current;
            this.canUpdate = canUpdate;
            notice = (Button)window.FindName("LauncherUpdateNotice");
            check = (Button)window.FindName("LauncherUpdateCheck");
            install = (Button)window.FindName("LauncherUpdateInstall");
            progress = (ProgressBar)window.FindName("LauncherUpdateProgress");
            status = (TextBlock)window.FindName("LauncherUpdateStatus");
            navigation = (TabControl)window.FindName("Navigation");

            notice.Click += async delegate
            {
                ((TabItem)window.FindName("SettingsTab")).IsSelected = true;
                var section = (FrameworkElement)window.FindName("LauncherUpdateSection");
                await section.Dispatcher.InvokeAsync(() => section.BringIntoView(), DispatcherPriority.Loaded);
            };
            check.Click += delegate { Check(); };
            install.Click += delegate { Install(); };
            timer.Tick += delegate { Check(); };
            window.Loaded += delegate
            {
                Task.Run(() => LauncherUpdateInstaller.CollectOldJobs());
                Check();
                timer.Start();
            };
            window.Closed += delegate
            {
                closed = true;
                timer.Stop();
                lifetime.Cancel();
            };
        }

        private async void Check()
        {
            if (closed || checking || IsInstalling) return;
            checking = true;
            Present();
            status.Text = UiLanguage.Text("Buscando nuevas versiones…");
            try
            {
                bool installed = LauncherUpdateInstaller.IsInstalled(Assembly.GetExecutingAssembly().Location);
                offered = await LauncherUpdates.CheckAsync(current, installed, lifetime.Token);
                if (!closed)
                    status.Text = offered == null ? UiLanguage.Text("Tienes la versión más reciente.") :
                        UiLanguage.Format("Hay una nueva versión disponible ({0}).", offered.Tag);
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                if (!closed) status.Text = UiLanguage.Text("No se pudo consultar GitHub. Inténtalo de nuevo.");
            }
            finally
            {
                checking = false;
                Present();
            }
        }

        private async void Install()
        {
            if (closed || checking || IsInstalling || offered == null) return;
            IsInstalling = true;
            Present();
            LauncherUpdate update = offered;
            string job = null;
            bool handedOff = false;
            bool navigationLocked = false;
            try
            {
                if (!canUpdate() || Installation.IsGameRunning())
                {
                    status.Text = UiLanguage.Text("Cierra Geometry Dash y termina las descargas de mods antes de actualizar Kristal.");
                    return;
                }
                job = LauncherUpdateInstaller.CreateJob();
                progress.Value = 0;
                progress.Visibility = Visibility.Visible;
                status.Text = UiLanguage.Text("Descargando actualización…");
                var report = new Progress<double>(percent =>
                {
                    if (closed || !IsInstalling) return;
                    progress.Value = percent;
                    status.Text = UiLanguage.Format("Descargando actualización… {0:0}%", percent);
                });

                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(5));
                    await Task.Run(() => LauncherUpdates.DownloadAsync(update, LauncherUpdateInstaller.PayloadPath(job, update),
                        report, timeout.Token), timeout.Token);
                }
                if (closed) return;
                if (!navigation.IsEnabled || !canUpdate() || Installation.IsGameRunning())
                {
                    status.Text = UiLanguage.Text("Cierra Geometry Dash y termina las descargas de mods antes de actualizar Kristal.");
                    return;
                }
                status.Text = UiLanguage.Text("Reiniciando Kristal para actualizar…");
                navigation.IsEnabled = false;
                navigationLocked = true;
                await Task.Run(() => LauncherUpdateInstaller.Start(job, update));
                handedOff = true;
                if (!closed) window.Close();
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                if (!closed)
                    status.Text = error is HttpRequestException || error is OperationCanceledException ?
                        UiLanguage.Text("No se pudo descargar la actualización. Inténtalo de nuevo.") : error.Message;
            }
            finally
            {
                if (!handedOff && job != null) LauncherUpdateInstaller.DiscardJob(job);
                IsInstalling = false;
                if (!closed)
                {
                    if (navigationLocked) navigation.IsEnabled = true;
                    progress.Visibility = Visibility.Collapsed;
                    Present();
                }
            }
        }

        private void Present()
        {
            if (closed) return;
            bool busy = checking || IsInstalling;
            check.IsEnabled = !busy;
            install.IsEnabled = !busy;
            install.Visibility = offered != null ? Visibility.Visible : Visibility.Collapsed;
            notice.Visibility = offered != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool Expected(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is HttpRequestException || error is OperationCanceledException ||
                error is ArgumentException || error is InvalidDataException || error is InvalidOperationException ||
                error is BadImageFormatException || error is Win32Exception;
        }
    }
}
