using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("Kristal Launcher")]
[assembly: AssemblyProduct("Kristal Launcher")]
[assembly: AssemblyVersion("0.39.0.0")]

namespace KristalLauncher
{
    internal static class Program
    {
        private const string InstanceName = @"Local\KristalLauncher-05380CB9-E8B8-4BA7-A362-F1760E71D6D0";

        [STAThread]
        private static void Main()
        {
            try
            {
                bool firstInstance;
                using (var instance = new Mutex(false, InstanceName, out firstInstance))
                {
                    if (!firstInstance)
                        return;

                    TaskbarIdentity.IdentifyProcess();
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.Run(new Launcher(Installation.FindSteam, Open).Window);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show("No se pudo abrir el launcher.\n\n" + error.Message,
                    "Kristal Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void Open(ProcessStartInfo target)
        {
            using (Process.Start(target)) { }
        }
    }

    internal sealed class Launcher
    {
        private readonly Func<string> findSteam;
        private readonly Action<ProcessStartInfo> open;
        private readonly GameSession gameSession;

        internal Window Window { get; private set; }

        internal Launcher(Func<string> findSteam, Action<ProcessStartInfo> open, NewsFeed newsFeed = null)
        {
            this.findSteam = findSteam;
            this.open = open;

            var resources = Assembly.GetExecutingAssembly();
            using (Stream layout = resources.GetManifestResourceStream("Launcher.xaml"))
                Window = (Window)XamlReader.Load(layout);

            TaskbarIdentity taskbar = null;
            Window.SourceInitialized += delegate
            {
                IntPtr handle = new WindowInteropHelper(Window).Handle;
                WindowBackdrop.Apply(Window);
                WindowSizing.Apply(handle);
                taskbar = TaskbarIdentity.TryApply(handle);
            };
            Window.Closing += delegate { if (taskbar != null) taskbar.Restore(); };
            new NavigationCapsule((TabControl)Window.FindName("Navigation"));
            new ThemePanel(Window);
            new GeodePanel(Window, () => Installation.FindGameDirectory(findSteam()));
            var notifications = new GameNotifications();
            var accountSession = new GameAccountSession(notifications, new NotificationAccountStore());
            new ProfilePanel(Window, accountSession, notifications, () => Installation.FindGameDirectory(findSteam()));
            new NotificationPanel(Window, notifications, accountSession);

            BitmapSource brand = ReadImage(resources, "kristal.png");
            ((Image)Window.FindName("BrandLogo")).Source = brand;
            Window.Icon = brand;

            BitmapSource wordmark = ReadImage(resources, "geometry-dash-letters.png");
            var gameLogo = (Image)Window.FindName("GameWordmark");
            gameLogo.Source = new CroppedBitmap(wordmark, new Int32Rect(0, 104, wordmark.PixelWidth, 64));
            var gameContent = (FrameworkElement)Window.FindName("GameContent");
            var gameLayout = (Grid)Window.FindName("GameLayout");
            var newsSlot = (Grid)Window.FindName("NewsSlot");
            var launchActions = (FrameworkElement)Window.FindName("LaunchActions");
            var launchMods = (FrameworkElement)Window.FindName("LaunchModIndicator");
            var play = Button("Play");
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

            gameSession = new GameSession(Window, SetGameStarting, ShowLaunchError);
            Window.Closed += delegate { gameSession.Dispose(); };
            var lighting = new GameAmbientLight((Canvas)Window.FindName("GameGlows"), gameLogo,
                (Border)Window.FindName("NewsSection"), play);
            new NewsPanel(Window, newsFeed ?? new NewsFeed(), lighting.SetNewsImage);
            new StartButtonAnimation(play, lighting.StartColor);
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
                maximize.ToolTip = maximized ? "Restaurar" : "Maximizar";
                AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
            };
        }

        private static BitmapSource ReadImage(Assembly resources, string name)
        {
            using (Stream stream = resources.GetManifestResourceStream(name))
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        private void Play()
        {
            string steam = findSteam();
            if (steam == null)
            {
                ShowLaunchError("Instala Steam para jugar a Geometry Dash.");
                return;
            }

            gameSession.Start(steam, open);
        }

        private void SetGameStarting(bool starting)
        {
            Button("Play").IsEnabled = !starting;
            var label = (TextBlock)Window.FindName("PlayLabel");
            label.Text = starting ? "Abriendo…" : "Iniciar";
            AutomationProperties.SetName(Button("Play"), label.Text);
        }

        private void ShowLaunchError(string message)
        {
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
