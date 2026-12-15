using System;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace KristalLauncher
{
    internal sealed class ProfilePanel
    {
        private readonly GameAccountSession session;
        private readonly GameNotifications service;
        private readonly Func<string> findGameDirectory;
        private readonly StackPanel signIn;
        private readonly StackPanel accountPanel;
        private readonly TextBox userName;
        private readonly PasswordBox password;
        private readonly CheckBox remember;
        private readonly TextBlock accountName;
        private readonly TextBlock status;
        private readonly TextBlock profileStatus;
        private readonly Button refresh;
        private readonly ItemsControl statistics;
        private readonly ItemsControl icons;
        private readonly StackPanel statisticsSection;
        private readonly StackPanel iconsSection;
        private readonly Image navigationCube;
        private readonly Image heroCube;
        private readonly ShapePath navigationGlyph;
        private readonly ShapePath heroGlyph;
        private CancellationTokenSource pending;
        private CancellationTokenSource profileRequest;
        private DateTime lastProfileRequest;
        private bool closed;

        internal ProfilePanel(Window window, GameAccountSession session, GameNotifications service, Func<string> findGameDirectory)
        {
            this.session = session;
            this.service = service;
            this.findGameDirectory = findGameDirectory;
            signIn = (StackPanel)window.FindName("ProfileSignIn");
            accountPanel = (StackPanel)window.FindName("ProfileAccount");
            userName = (TextBox)window.FindName("ProfileUser");
            password = (PasswordBox)window.FindName("ProfilePassword");
            remember = (CheckBox)window.FindName("ProfileRemember");
            accountName = (TextBlock)window.FindName("ProfileAccountName");
            status = (TextBlock)window.FindName("ProfileStatus");
            profileStatus = (TextBlock)window.FindName("ProfileLoadStatus");
            refresh = (Button)window.FindName("ProfileRefresh");
            statistics = (ItemsControl)window.FindName("ProfileStatItems");
            icons = (ItemsControl)window.FindName("ProfileIconItems");
            statisticsSection = (StackPanel)window.FindName("ProfileStatistics");
            iconsSection = (StackPanel)window.FindName("ProfileIcons");
            navigationCube = (Image)window.FindName("ProfileNavigationCube");
            heroCube = (Image)window.FindName("ProfileHeroCube");
            navigationGlyph = (ShapePath)window.FindName("ProfileNavigationGlyph");
            heroGlyph = (ShapePath)window.FindName("ProfileHeroGlyph");

            ((Button)window.FindName("ProfileConnect")).Click += delegate { Connect(); };
            ((Button)window.FindName("ProfileDisconnect")).Click += delegate { Disconnect(); };
            refresh.Click += delegate { LoadProfile(); };
            window.Loaded += delegate { LoadProfile(); };
            var profileTab = (TabItem)window.FindName("ProfileTab");
            var navigation = (TabControl)window.FindName("Navigation");
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && profileTab.IsSelected &&
                    DateTime.UtcNow - lastProfileRequest >= TimeSpan.FromMinutes(1))
                    LoadProfile();
            };
            signIn.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key != Key.Enter)
                    return;
                if (userName.IsKeyboardFocusWithin)
                    password.Focus();
                else if (password.IsKeyboardFocusWithin)
                    Connect();
                else
                    return;
                args.Handled = true;
            };
            signIn.IsVisibleChanged += delegate
            {
                if (!signIn.IsVisible)
                    password.Clear();
            };
            window.Closed += delegate
            {
                closed = true;
                if (pending != null)
                    pending.Cancel();
                CancelProfileRequest();
            };
            session.Changed += delegate
            {
                CancelProfileRequest();
                ShowSession();
                LoadProfile();
            };
            ShowSession();
        }

        private async void Connect()
        {
            if (closed || pending != null || session.Account != null)
                return;

            string name = userName.Text.Trim();
            bool keepSession = remember.IsChecked == true;
            using (SecureString input = password.SecurePassword)
            using (var request = new CancellationTokenSource())
            {
                pending = request;
                password.Clear();
                signIn.IsEnabled = false;
                SetStatus(UiLanguage.Text("Iniciando sesión en Geometry Dash…"));
                try { await session.SignInAsync(name, input, keepSession, request.Token); }
                catch (InvalidOperationException error)
                {
                    if (!closed) SetStatus(error.Message);
                }
                catch (Exception error)
                {
                    if (!(error is HttpRequestException || error is OperationCanceledException || error is IOException)) throw;
                    if (!closed) SetStatus(UiLanguage.Text("No se pudo conectar con Geometry Dash. Inténtalo de nuevo."));
                }
                finally
                {
                    pending = null;
                    if (!closed) signIn.IsEnabled = true;
                }
            }
        }

        private void Disconnect()
        {
            if (closed || pending != null || session.Account == null)
                return;

            try
            {
                session.SignOut();
                userName.Clear();
                remember.IsChecked = false;
                userName.Focus();
            }
            catch (InvalidOperationException error) { SetStatus(error.Message); }
        }

        private void ShowSession()
        {
            bool connected = session.Account != null;
            signIn.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            accountPanel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            accountName.Text = connected ? session.Account.UserName : string.Empty;
            statistics.ItemsSource = null;
            icons.ItemsSource = null;
            statisticsSection.Visibility = iconsSection.Visibility = Visibility.Collapsed;
            refresh.IsEnabled = true;
            lastProfileRequest = DateTime.MinValue;
            ShowCube(null);
            SetProfileStatus(null);
            SetStatus(session.StorageMessage);
        }

        private async void LoadProfile()
        {
            var account = session.Account;
            if (closed || profileRequest != null || account == null)
                return;

            using (var request = new CancellationTokenSource())
            {
                profileRequest = request;
                lastProfileRequest = DateTime.UtcNow;
                refresh.IsEnabled = false;
                SetProfileStatus(UiLanguage.Text("Cargando perfil…"));
                try
                {
                    var profile = await service.FetchProfileAsync(account.AccountId, request.Token);
                    var artwork = await Task.Run(
                        () => GameProfileArtwork.Load(profile, findGameDirectory(), request.Token), request.Token);
                    if (profileRequest != request)
                        return;

                    accountName.Text = profile.UserName;
                    statistics.ItemsSource = artwork.Statistics;
                    icons.ItemsSource = artwork.Icons;
                    statisticsSection.Visibility = artwork.Statistics.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    iconsSection.Visibility = artwork.Icons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    ShowCube(artwork.Cube);
                    SetProfileStatus(artwork.Cube == null && artwork.Icons.Count > 0 ?
                        UiLanguage.Text("No se pudo cargar el cubo desde los archivos de Geometry Dash.") : null);
                }
                catch (Exception error)
                {
                    if (!(error is HttpRequestException || error is OperationCanceledException || error is IOException ||
                        error is InvalidDataException || error is UnauthorizedAccessException)) throw;
                    if (profileRequest == request)
                        SetProfileStatus(UiLanguage.Text("No se pudo actualizar el perfil. Vuelve a intentarlo."));
                }
                finally
                {
                    if (profileRequest == request)
                    {
                        profileRequest = null;
                        refresh.IsEnabled = true;
                    }
                }
            }
        }

        private void CancelProfileRequest()
        {
            var request = profileRequest;
            profileRequest = null;
            if (request != null)
                request.Cancel();
        }

        private void ShowCube(ImageSource image)
        {
            navigationCube.Source = heroCube.Source = image;
            navigationCube.Visibility = heroCube.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
            navigationGlyph.Visibility = heroGlyph.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetProfileStatus(string message)
        {
            profileStatus.Text = message ?? string.Empty;
            profileStatus.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SetStatus(string message)
        {
            status.Text = message ?? string.Empty;
            status.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
