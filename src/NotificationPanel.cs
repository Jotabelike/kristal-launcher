using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class NotificationPanel
    {
        private readonly GameNotifications service;
        private readonly GameAccountSession session;
        private readonly Grid overlay;
        private readonly Button toggle;
        private readonly TextBlock status;
        private readonly Button refresh;
        private readonly Button openProfile;
        private readonly ScrollViewer scroll;
        private readonly ItemsControl rows;
        private readonly DockPanel pager;
        private readonly TextBlock range;
        private readonly Button previous;
        private readonly Button next;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        private CancellationTokenSource pending;
        private GameNotificationPage current;
        private DateTime lastRequest;
        private int page;
        private bool closed;

        internal NotificationPanel(Window window, GameNotifications service, GameAccountSession session)
        {
            this.service = service;
            this.session = session;
            overlay = (Grid)window.FindName("NotificationsOverlay");
            toggle = (Button)window.FindName("NotificationsToggle");
            status = (TextBlock)window.FindName("NotificationsStatus");
            refresh = (Button)window.FindName("NotificationsRefresh");
            openProfile = (Button)window.FindName("NotificationsOpenProfile");
            scroll = (ScrollViewer)window.FindName("NotificationsScroll");
            rows = (ItemsControl)window.FindName("NotificationRows");
            pager = (DockPanel)window.FindName("NotificationsPager");
            range = (TextBlock)window.FindName("NotificationsRange");
            previous = (Button)window.FindName("NotificationsPrevious");
            next = (Button)window.FindName("NotificationsNext");

            var tabs = (TabControl)window.FindName("Navigation");
            var game = (TabItem)window.FindName("GameTab");
            var profile = (TabItem)window.FindName("ProfileTab");
            toggle.Click += delegate
            {
                if (overlay.Visibility == Visibility.Visible)
                    Hide(false);
                else
                    Open();
            };
            ((Button)window.FindName("NotificationsClose")).Click += delegate { Hide(true); };
            refresh.Click += delegate { Fetch(0); };
            openProfile.Click += delegate { tabs.SelectedItem = profile; };
            previous.Click += delegate { if (page > 0) Fetch(page - 1); };
            next.Click += delegate { if (HasNext()) Fetch(page + 1); };
            timer.Tick += delegate { if (page == 0) Fetch(0); };
            overlay.IsVisibleChanged += delegate { UpdateControls(); };
            session.Changed += delegate { Reset(); };
            tabs.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == tabs && !game.IsSelected)
                    Hide(false);
            };
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Escape && overlay.IsVisible)
                {
                    Hide(true);
                    args.Handled = true;
                }
            };
            window.Closed += delegate
            {
                closed = true;
                timer.Stop();
                CancelRequest();
            };
            Reset();
        }

        private void Open()
        {
            overlay.Visibility = Visibility.Visible;
            if (session.Account == null)
                openProfile.Focus();
            else if (DateTime.UtcNow - lastRequest >= TimeSpan.FromSeconds(10))
                Fetch(page);
        }

        private void Hide(bool restoreFocus)
        {
            overlay.Visibility = Visibility.Collapsed;
            if (restoreFocus)
                toggle.Focus();
        }

        private void Reset()
        {
            CancelRequest();
            lastRequest = DateTime.MinValue;
            current = null;
            page = 0;
            rows.ItemsSource = null;
            SmoothScroll.ResetTop(scroll);
            SetStatus(session.Account == null ? UiLanguage.Text("Inicia sesión en Perfil para ver tus notificaciones.") : null);
            UpdateControls();
            if (overlay.IsVisible)
                Fetch(0);
        }

        private async void Fetch(int requestedPage)
        {
            var account = session.Account;
            if (closed || pending != null || account == null || !overlay.IsVisible)
                return;

            using (var request = new CancellationTokenSource())
            {
                pending = request;
                lastRequest = DateTime.UtcNow;
                SetStatus(UiLanguage.Text("Consultando notificaciones…"));
                UpdateControls();
                try
                {
                    GameNotificationPage fetched = await service.FetchAsync(account, requestedPage, request.Token);
                    if (pending != request)
                        return;

                    bool keepScroll = current != null && page == requestedPage;
                    page = requestedPage;
                    current = fetched;
                    rows.ItemsSource = fetched.Entries;
                    if (!keepScroll)
                        SmoothScroll.ResetTop(scroll);
                    SetStatus(fetched.Total == 0 ? UiLanguage.Text("Aún no tienes notificaciones.") : account.UserName);
                }
                catch (Exception error)
                {
                    if (!(error is HttpRequestException || error is OperationCanceledException ||
                        error is InvalidDataException || error is IOException || error is InvalidOperationException)) throw;
                    if (pending == request)
                        SetStatus(error is InvalidOperationException ? error.Message :
                            UiLanguage.Text("No se pudieron cargar las notificaciones. Inténtalo de nuevo."));
                }
                finally
                {
                    if (pending == request)
                    {
                        pending = null;
                        UpdateControls();
                    }
                }
            }
        }

        private void CancelRequest()
        {
            var request = pending;
            pending = null;
            if (request != null)
                request.Cancel();
        }

        private void UpdateControls()
        {
            bool ready = pending == null;
            bool connected = session.Account != null;
            refresh.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            openProfile.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            rows.Visibility = current != null ? Visibility.Visible : Visibility.Collapsed;
            refresh.IsEnabled = ready;
            pager.Visibility = current != null && current.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
            previous.IsEnabled = ready && current != null && page > 0;
            next.IsEnabled = ready && HasNext();
            if (current != null && current.Total > 0)
            {
                long last = Math.Min((long)current.Offset + current.Size, current.Total);
                range.Text = UiLanguage.Format("{0}–{1} de {2}", Math.Min((long)current.Offset + 1, last), last, current.Total);
            }

            if (!closed && connected && overlay.IsVisible)
            {
                if (!timer.IsEnabled) timer.Start();
            }
            else
                timer.Stop();
        }

        private bool HasNext()
        {
            return current != null && current.Offset + (long)current.Size < current.Total;
        }

        private void SetStatus(string message)
        {
            status.Text = message ?? string.Empty;
            status.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
