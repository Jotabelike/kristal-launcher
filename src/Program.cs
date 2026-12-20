using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("Kristal Launcher")]
[assembly: AssemblyProduct("Kristal Launcher")]
[assembly: AssemblyVersion("0.46.0.0")]

namespace KristalLauncher
{
    internal static class Program
    {
        internal const string InstanceName = @"Local\KristalLauncher-05380CB9-E8B8-4BA7-A362-F1760E71D6D0";

        [STAThread]
        private static void Main(string[] args)
        {
            if (TranslationSession.TryRunCleanup(args) || LauncherUpdateInstaller.TryRun(args))
                return;
            try
            {
                bool firstInstance;
                using (var instance = new Mutex(false, InstanceName, out firstInstance))
                {
                    if (!firstInstance)
                        return;

                    TaskbarIdentity.IdentifyProcess();
                    LauncherLog.Write("Kristal started " + Assembly.GetExecutingAssembly().GetName().Version);
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs error)
                    {
                        LauncherLog.Error("Unhandled UI error", error.Exception);
                    };
                    app.Run(new Launcher(Installation.FindSteam, Process.Start).Window);
                }
            }
            catch (Exception error)
            {
                LauncherLog.Error("Launcher", error);
                MessageBox.Show(UiLanguage.Text("No se pudo abrir el launcher.\n\n") + error.Message,
                    "Kristal Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal sealed class Launcher
    {
        private readonly Func<string> findSteam;
        private readonly Func<ProcessStartInfo, Process> open;
        private readonly LaunchSettings launchSettings;
        private readonly GameTranslation gameTranslation;
        private readonly GdpsPanel gdps;
        private readonly GeodePanel geode;
        private readonly GameSession gameSession;
        private readonly LauncherUpdatePanel launcherUpdates;
        private readonly BackupPanel backups;
        private readonly TexturePacksPanel textures;
        private readonly DownloadCapsule downloads;
        private bool closed;

        internal Window Window { get; private set; }

        internal Launcher(Func<string> findSteam, Func<ProcessStartInfo, Process> open, NewsFeed newsFeed = null)
        {
            this.findSteam = findSteam;
            this.open = open;

            var resources = Assembly.GetExecutingAssembly();
            using (Stream layout = resources.GetManifestResourceStream("Launcher.xaml"))
                Window = UiLanguage.LoadWindow(layout);
            SmoothScroll.Enable(Window);
            ButtonPressSound.Enable(resources);

            Version version = resources.GetName().Version;
            string versionLabel = "v" + version.ToString(version.Revision == 0 ? 3 : 4) + " Beta";
            ((TextBlock)Window.FindName("LauncherVersion")).Text = versionLabel;
            Window.Title = TaskbarIdentity.DisplayName + " " + versionLabel;

            TaskbarIdentity taskbar = null;
            Window.SourceInitialized += delegate
            {
                IntPtr handle = new WindowInteropHelper(Window).Handle;
                WindowSizing.Apply(handle);
                taskbar = TaskbarIdentity.TryApply(handle);
            };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (backups != null && backups.IsRestoring) { args.Cancel = true; return; }
                if (taskbar != null) taskbar.Restore();
            };
            new NavigationCapsule((TabControl)Window.FindName("Navigation"));
            var themes = new ThemePanel(Window);
            launchSettings = new LaunchSettings(Window, findSteam);
            gameTranslation = new GameTranslation(Window, launchSettings.FindGameDirectory);
            launchSettings.ProfileChanged += gameTranslation.Refresh;
            ConnectGameVersions();
            var capsuleGroup = new ActivityCapsuleGroup();
            var music = new MusicPanel(Window, launchSettings.FindGameDirectory, capsuleGroup: capsuleGroup);
            downloads = new DownloadCapsule(Window, capsuleGroup);
            geode = new GeodePanel(Window, launchSettings.FindGameDirectory, downloads: downloads);
            var notifications = new GameNotifications();
            var accountSession = new GameAccountSession(notifications, new NotificationAccountStore());
            new ProfilePanel(Window, accountSession, notifications, launchSettings.FindGameDirectory);
            new NotificationPanel(Window, notifications, accountSession);

            BitmapSource brand = ReadImage(resources, "kristal.png");
            ((Image)Window.FindName("BrandLogo")).Source = brand;
            Window.Icon = brand;
            BitmapSource brandMask = BrandHeading.CreateLogoMask(brand);
            new StartupIntro(Window, brandMask);

            var gameContent = (FrameworkElement)Window.FindName("GameContent");
            var gameLayout = (Grid)Window.FindName("GameLayout");
            var newsSlot = (Grid)Window.FindName("NewsSlot");
            var launchActions = (FrameworkElement)Window.FindName("LaunchActions");
            var launchMods = (FrameworkElement)Window.FindName("LaunchModIndicator");
            var play = Button("Play");
            gdps = new GdpsPanel(Window, launchSettings.FindGameDirectory, () => !play.IsEnabled);
            Func<bool> canChange = () => play.IsEnabled && !downloads.IsBusy && !gameTranslation.IsBusy && !gdps.IsBusy && !geode.IsBusy &&
                (backups == null || !backups.IsBusy) && (textures == null || !textures.IsBusy) &&
                (launcherUpdates == null || !launcherUpdates.IsInstalling);
            backups = new BackupPanel(Window, canChange);
            textures = new TexturePacksPanel(Window, launchSettings.FindGameDirectory, canChange, downloads: downloads);
            downloads.CanRun = () => play.IsEnabled && !gameTranslation.IsBusy && !gdps.IsBusy && !geode.IsChanging &&
                !backups.IsBusy && !textures.IsBusy && (launcherUpdates == null || !launcherUpdates.IsInstalling);
            gameTranslation.CanChange = () => !downloads.IsBusy;
            gdps.CanChange = () => !downloads.IsBusy;
            new TextureWorkshopPanel(Window, textures, launchSettings.FindGameDirectory);
            new DiagnosticsPanel(Window, launchSettings.FindGameDirectory, findSteam, canChange);
            launchSettings.CanChangeProfile = canChange;
            launchSettings.ProfileChanged += delegate { if (play.IsEnabled) SetGameStarting(false); };
            SetGameStarting(false);
            double fullPlayWidth = play.Width;
            Func<double> contentWidth = () => gameContent.ActualWidth - gameLayout.Margin.Left - gameLayout.Margin.Right;
            Action fitLaunch = delegate
            {
                double width = contentWidth();
                if (width <= 0)
                    return;

                double modsWidth = launchMods.Visibility == Visibility.Visible ?
                    launchMods.ActualWidth + launchMods.Margin.Left + launchMods.Margin.Right : 0;
                double available = width - modsWidth - launchActions.Margin.Left;
                play.Width = Math.Min(fullPlayWidth, Math.Max(0, available));
            };
            gameContent.SizeChanged += delegate (object sender, SizeChangedEventArgs args)
            {
                if (!args.WidthChanged)
                    return;

                double width = contentWidth();
                gameLayout.MaxWidth = Math.Max(0, width);
                bool compact = width < 600;
                Grid.SetColumnSpan(newsSlot, compact ? 2 : 1);
                Grid.SetRowSpan(newsSlot, compact ? 1 : 2);
                launchActions.Margin = new Thickness(compact ? 0 : 19, 13, 0, 0);
                fitLaunch();
            };
            launchMods.SizeChanged += delegate { fitLaunch(); };
            launchMods.IsVisibleChanged += delegate { fitLaunch(); };
            BitmapSource geodeLogo = ReadImage(resources, "geode-outline.png");
            Window.Resources["GeodeMark"] = geodeLogo;
            ((Image)Window.FindName("GeodeIcon")).Source = geodeLogo;

            gameSession = new GameSession(Window, SetGameStarting, ShowLaunchError, music.StopPlayback, gameTranslation.EndSession, backups.AfterGame);
            Window.Closed += delegate { closed = true; gameSession.Dispose(); };
            launcherUpdates = new LauncherUpdatePanel(Window, version,
                () => play.IsEnabled && !downloads.IsBusy && !gameTranslation.IsBusy && !gdps.IsBusy && !geode.IsBusy && !backups.IsBusy && !textures.IsBusy, capsuleGroup);
            var lighting = new GameAmbientLight((Canvas)Window.FindName("GameGlows"), (FrameworkElement)Window.FindName("HomeBrand"),
                (Border)Window.FindName("NewsSection"), play);
            new NewsPanel(Window, newsFeed ?? new NewsFeed(), lighting.SetNewsImage);
            new BrandHeading(Window, brandMask, lighting.BrandColor, themes);
            new StartButtonAnimation(play, lighting.StartColor, themes);
            play.Click += delegate { Play(); };
            Button("Minimize").Click += delegate { SystemCommands.MinimizeWindow(Window); };
            Button("Maximize").Click += delegate
            {
                if (Window.WindowState == WindowState.Maximized)
                    SystemCommands.RestoreWindow(Window);
                else
                    SystemCommands.MaximizeWindow(Window);
            };
            Button("Close").Click += delegate { SystemCommands.CloseWindow(Window); };
            Window.StateChanged += delegate
            {
                bool maximized = Window.WindowState == WindowState.Maximized;
                ((FrameworkElement)Window.FindName("MaximizeIcon")).Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
                ((FrameworkElement)Window.FindName("RestoreIcon")).Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
                Button maximize = Button("Maximize");
                maximize.ToolTip = maximized ? UiLanguage.Text("Restaurar") : UiLanguage.Text("Maximizar");
                AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
            };
        }

        private void ConnectGameVersions()
        {
            var label = (TextBlock)Window.FindName("GameVersions");
            var navigation = (TabControl)Window.FindName("Navigation");
            var home = (TabItem)Window.FindName("GameTab");
            int revision = 0;
            Action refresh = async delegate
            {
                int current = ++revision;
                string text = await Task.Run(() =>
                {
                    string game, geode;
                    GeodeUpdates.ReadInstalledVersions(launchSettings.FindGameDirectory(), out game, out geode);
                    return "Geometry Dash " + (game ?? "—") + "  ·  Geode " + (geode ?? "—");
                });
                if (current == revision)
                    label.Text = text;
            };

            Window.Loaded += delegate { if (home.IsSelected) refresh(); };
            Window.Activated += delegate { if (Window.IsLoaded && home.IsSelected) refresh(); };
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && Window.IsLoaded && home.IsSelected)
                    refresh();
            };
            Window.Closed += delegate { revision++; };
        }

        private static BitmapSource ReadImage(Assembly resources, string name)
        {
            using (Stream stream = resources.GetManifestResourceStream(name))
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        private async void Play()
        {
            if (!Button("Play").IsEnabled || closed) return;
            if (downloads.IsBusy)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que terminen las descargas antes de iniciar el juego."));
                return;
            }
            if (launcherUpdates.IsInstalling)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que Kristal termine de actualizarse."));
                return;
            }
            if (gameTranslation.IsBusy)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que termine la configuración de la traducción."));
                return;
            }

            if (geode.IsInstalling)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que termine la instalación de Geode antes de iniciar."));
                return;
            }
            if (backups.IsBusy)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que termine la copia de seguridad."));
                return;
            }
            if (textures.IsBusy)
            {
                ShowLaunchError(UiLanguage.Text("Espera a que termine la instalación de texturas."));
                return;
            }

            string local = launchSettings.LocalExecutable;
            string executable = local ?? findSteam();
            if (executable == null)
            {
                ShowLaunchError(UiLanguage.Text("Instala Steam o elige una instalación local en Ajustes."));
                return;
            }

            if (local != null && !File.Exists(local))
            {
                ShowLaunchError(UiLanguage.Text("GeometryDash.exe ya no está en la ruta guardada. Actualízala en Ajustes."));
                return;
            }

            string gameDirectory = launchSettings.FindGameDirectory();
            bool safeMode = launchSettings.SafeMode;
            bool started = false;
            try
            {
                launchSettings.EnsureProfileReady();
                bool running = Installation.IsGameRunning();
                if (safeMode && running)
                    throw new InvalidOperationException(UiLanguage.Text("Cierra Geometry Dash antes de iniciar en modo seguro."));
                if (!running && backups.Automatic)
                {
                    SetGameStarting(true);
                    bool backedUp = await backups.BeforeLaunch();
                    if (closed) return;
                    if (!backedUp && MessageBox.Show(Window, UiLanguage.Text("No se pudo crear una copia automática. ¿Iniciar el juego de todos modos?"),
                        TaskbarIdentity.DisplayName, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                }
                if (downloads.IsBusy || geode.IsInstalling || gameTranslation.IsBusy || textures.IsBusy)
                    throw new InvalidOperationException(UiLanguage.Text("Termina las operaciones activas antes de iniciar el juego."));
                if (safeMode) Installation.RequireGameClosed();
                else gdps.ValidateLaunch(gameDirectory);
                gameSession.Start(executable, local != null, open, safeMode ? (Action)null : () => gameTranslation.PrepareSession(gameDirectory), safeMode);
                started = true;
            }
            catch (Exception error)
            {
                if (!GdpsPanel.IsError(error) && !GameTranslation.ExpectedError(error)) throw;
                ShowLaunchError(error.Message);
            }
            finally { if (!started && !closed) SetGameStarting(false); }
        }

        private void SetGameStarting(bool starting)
        {
            Button("Play").IsEnabled = !starting;
            var label = (TextBlock)Window.FindName("PlayLabel");
            label.Text = UiLanguage.Text(starting ? "Abriendo…" : launchSettings.SafeMode ? "Iniciar en modo seguro" : "Iniciar");
            AutomationProperties.SetName(Button("Play"), label.Text);
        }

        private void ShowLaunchError(string message)
        {
            if (!string.IsNullOrEmpty(message)) LauncherLog.Write("Game launch: " + message);
            var error = (TextBlock)Window.FindName("LaunchError");
            error.Text = message;
            error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var peer = FrameworkElementAutomationPeer.FromElement(error);
            if (peer != null && message.Length > 0)
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private Button Button(string name)
        {
            return (Button)Window.FindName(name);
        }
    }
}
