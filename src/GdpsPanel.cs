using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace KristalLauncher
{
    internal sealed class GdpsPanel
    {
        private readonly string settingsPath;
        private readonly Func<string> findGame;
        private readonly Func<bool> gameIsStarting;
        private readonly TextBox name;
        private readonly TextBox address;
        private readonly Button add;
        private readonly Button cancelEdit;
        private readonly Button reload;
        private readonly ItemsControl list;
        private readonly TextBlock status;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool closed;
        private GdpsServer editing;

        internal bool IsBusy { get; private set; }
        internal Func<bool> CanChange { get; set; }

        internal GdpsPanel(Window window, Func<string> findGame, Func<bool> gameIsStarting, string settingsPath = null)
        {
            this.findGame = findGame;
            this.gameIsStarting = gameIsStarting;
            this.settingsPath = settingsPath ?? GdpsServers.DefaultPath();
            var tab = (TabItem)window.FindName("ServersTab");
            var navigation = (TabControl)window.FindName("Navigation");
            name = (TextBox)window.FindName("GdpsName");
            address = (TextBox)window.FindName("GdpsAddress");
            add = (Button)window.FindName("GdpsAdd");
            cancelEdit = (Button)window.FindName("GdpsCancelEdit");
            reload = (Button)window.FindName("GdpsReload");
            list = (ItemsControl)window.FindName("GdpsList");
            status = (TextBlock)window.FindName("GdpsStatus");
            PointerDrag.AttachVerticalScroll((ScrollViewer)window.FindName("GdpsScroll"));
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && tab.IsSelected && !IsBusy) Reload();
            };
            window.Activated += delegate { if (tab.IsSelected && !IsBusy) Reload(); };
            reload.Click += delegate { Reload(); };
            add.Click += AddClicked;
            cancelEdit.Click += delegate { ClearForm(); };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(ServerClicked));
            window.Closed += delegate { closed = true; lifetime.Cancel(); };
            if (tab.IsSelected) Reload();
        }

        internal void ValidateLaunch(string game)
        {
            if (IsBusy)
                throw new InvalidOperationException(UiLanguage.Text("Espera a que GDPS Switcher termine de aplicar el cambio."));
            GdpsGameSupport.ValidateLaunch(game, settingsPath);
        }

        private async void AddClicked(object sender, RoutedEventArgs args)
        {
            string label = name.Text;
            string url = address.Text;
            var server = editing;
            if (await Change(UiLanguage.Text("Guardando servidor…"), (servers, cancel) =>
                Task.Run(() =>
                {
                    if (server == null) servers.Add(label, url, cancel);
                    else servers.Edit(server.Id, label, url, cancel);
                }, cancel), UiLanguage.Text(server == null ? "Servidor añadido. Selecciónalo para usarlo." : "Servidor actualizado.")))
            {
                ClearForm();
            }
        }

        private void ClearForm()
        {
            editing = null;
            add.Content = UiLanguage.Text("Añadir servidor");
            cancelEdit.Visibility = Visibility.Collapsed;
            name.Clear();
            address.Clear();
        }

        private async void ServerClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var server = button == null ? null : button.DataContext as GdpsServer;
            if (server == null) return;

            args.Handled = true;
            switch (button.Name)
            {
                case "GdpsEdit":
                    editing = server;
                    name.Text = server.Name;
                    address.Text = server.Address;
                    add.Content = UiLanguage.Text("Guardar cambios");
                    cancelEdit.Visibility = Visibility.Visible;
                    address.Focus();
                    address.SelectAll();
                    break;
                case "GdpsSelect":
                    string game = findGame();
                    await Change(UiLanguage.Text("Preparando servidor…"), async (servers, cancel) =>
                    {
                        servers.ValidateSelection(server.Id);
                        if (!server.IsOfficial) await GdpsGameSupport.Prepare(game, cancel).ConfigureAwait(false);
                        if (!server.IsOfficial && !string.Equals(game, findGame(), StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(UiLanguage.Text("Cambió el perfil de inicio. Vuelve a seleccionar el servidor."));
                        servers.Select(server.Id, cancel);
                    }, UiLanguage.Format("Geometry Dash abrirá en «{0}» la próxima vez.", server.Name));
                    break;
                case "GdpsRemove":
                    await Change(UiLanguage.Text("Quitando servidor…"), (servers, cancel) =>
                        Task.Run(() => servers.Remove(server.Id, cancel), cancel), UiLanguage.Text("Servidor quitado. Su partida sigue guardada."));
                    break;
            }
        }

        private async Task<bool> Change(string progress, Func<GdpsServers, CancellationToken, Task> apply, string complete)
        {
            if (closed || IsBusy) return false;
            if (CanChange != null && !CanChange())
            {
                status.Text = UiLanguage.Text("Termina las descargas activas antes de cambiar la instalación.");
                return false;
            }
            if (gameIsStarting())
            {
                status.Text = UiLanguage.Text("Cierra Geometry Dash antes de aplicar este cambio.");
                return false;
            }

            SetBusy(true);
            status.Text = progress;
            try
            {
                await Task.Run(() => apply(GdpsServers.Read(settingsPath), lifetime.Token), lifetime.Token);
                if (closed) return false;
                Reload(complete);
                return true;
            }
            catch (Exception error)
            {
                if (!IsError(error)) throw;
                if (!closed)
                    Reload(error is HttpRequestException || error is OperationCanceledException ?
                        UiLanguage.Text("No se pudo instalar el componente desde Geode. Inténtalo de nuevo.") : error.Message);
                return false;
            }
            finally { SetBusy(false); }
        }

        private void Reload(string message = "")
        {
            try
            {
                var servers = GdpsServers.Read(settingsPath);
                var items = servers.List();
                list.ItemsSource = items;
                status.Text = message.Length == 0 && items.Find(server => server.IsSelected) == null
                    ? UiLanguage.Text("El servidor activo ya no está en la lista. Selecciona otro servidor.") : message;
            }
            catch (Exception error)
            {
                if (!IsError(error)) throw;
                list.ItemsSource = null;
                status.Text = error.Message;
            }
        }

        private void SetBusy(bool busy)
        {
            IsBusy = busy;
            if (closed) return;
            list.IsEnabled = reload.IsEnabled = name.IsEnabled = address.IsEnabled = add.IsEnabled = cancelEdit.IsEnabled = !busy;
        }

        internal static bool IsError(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is System.IO.InvalidDataException ||
                error is InvalidOperationException || error is HttpRequestException || error is OperationCanceledException;
        }
    }
}
