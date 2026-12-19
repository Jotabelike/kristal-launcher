using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace KristalLauncher
{
    internal sealed class GeodePanel
    {
        private readonly Window window;
        private readonly Func<string> findGameDirectory;
        private readonly string savePath;
        private readonly Button refresh;
        private readonly Button checkUpdates;
        private readonly TextBox search;
        private readonly TextBlock state;
        private readonly TextBlock warning;
        private readonly TextBlock empty;
        private readonly TextBlock result;
        private readonly ItemsControl items;
        private readonly GeodeLaunchIndicator launchIndicator;
        private readonly GeodeDetails details;
        private readonly GeodeBrowser browser;
        private readonly DownloadCapsule downloads;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Dictionary<string, string> available = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private GeodeCatalog catalog;
        private GeodeMod translationCard;
        private bool loading;
        private bool closed;
        internal bool IsInstalling { get { return browser.IsInstalling; } }
        internal bool IsBusy { get { return loading || browser.IsInstalling; } }

        internal GeodePanel(Window window, Func<string> findGameDirectory, string savePath = null, DownloadCapsule downloads = null)
        {
            this.window = window;
            this.findGameDirectory = findGameDirectory;
            this.savePath = savePath;
            this.downloads = downloads ?? new DownloadCapsule(window, new ActivityCapsuleGroup());
            var tab = (TabItem)window.FindName("GeodeTab");
            var game = (TabItem)window.FindName("GameTab");
            var navigation = (TabControl)window.FindName("Navigation");
            launchIndicator = new GeodeLaunchIndicator(window);
            refresh = (Button)window.FindName("RefreshMods");
            checkUpdates = (Button)window.FindName("CheckModUpdates");
            search = (TextBox)window.FindName("SearchMods");
            state = (TextBlock)window.FindName("GeodeState");
            warning = (TextBlock)window.FindName("GeodeWarning");
            empty = (TextBlock)window.FindName("GeodeEmpty");
            result = (TextBlock)window.FindName("GeodeResult");
            items = (ItemsControl)window.FindName("GeodeMods");
            details = new GeodeDetails(window, () => catalog);
            browser = new GeodeBrowser(window, findGameDirectory, () => catalog, Reload, savePath, details, this.downloads);

            items.Tag = 180.0;
            items.SizeChanged += delegate (object sender, SizeChangedEventArgs args)
            {
                double width = args.NewSize.Width;
                if (args.WidthChanged && width >= 1)
                {
                    int columns = width >= 960 ? 3 : width >= 620 ? 2 : 1;
                    items.Tag = Math.Floor(width / columns);
                }
            };
            checkUpdates.IsEnabled = false;
            refresh.Click += delegate { Reload(); };
            checkUpdates.Click += delegate { CheckUpdates(); };
            items.AddHandler(Button.ClickEvent, new RoutedEventHandler(ModActionClicked));
            search.TextChanged += delegate { Present(); };
            navigation.SelectionChanged += delegate (object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && window.IsLoaded && (tab.IsSelected || game.IsSelected))
                    Reload();
            };
            window.Loaded += delegate { Reload(); };
            window.Activated += delegate
            {
                if (window.IsLoaded && (game.IsSelected || tab.IsSelected))
                    Reload();
            };
            window.IsVisibleChanged += delegate
            {
                if (window.IsLoaded && window.IsVisible && (game.IsSelected || tab.IsSelected))
                    Reload();
            };
            window.Closed += delegate
            {
                closed = true;
                lifetime.Cancel();
            };
        }

        private async void Reload()
        {
            if (loading || closed)
                return;

            SetBusy(true);
            state.Text = UiLanguage.Text("Leyendo mods instalados…");
            SetMessage(result, null);
            try
            {
                await ReadCatalog();
            }
            finally { SetBusy(false); }
        }

        private async Task ReadCatalog()
        {
            var loaded = await Task.Run(() =>
            {
                string directory = findGameDirectory();
                return Tuple.Create(GeodeCatalog.Read(directory, savePath), GameTranslation.ReadCard(directory, savePath));
            });
            if (closed)
                return;

            GeodeCatalog updated = loaded.Item1;
            GeodeMod bundled = loaded.Item2;
            if (catalog == null || !string.Equals(catalog.GameDirectory, updated.GameDirectory, StringComparison.OrdinalIgnoreCase))
                available.Clear();
            else
            {
                var expanded = new HashSet<string>(catalog.Mods.Where(mod => mod.Expanded).Select(mod => mod.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var mod in updated.Mods)
                    mod.Expanded = expanded.Contains(mod.Id);
                if (bundled != null && translationCard != null)
                    bundled.Expanded = translationCard.Expanded;
            }
            catalog = updated;
            translationCard = bundled;
            launchIndicator.Show(catalog);
            DisplayAvailableUpdates();
            browser.SyncInstalled();
        }

        private async void CheckUpdates()
        {
            if (loading || closed || catalog == null || !catalog.Mods.Any(mod => !GameTranslation.IsManaged(mod.Id)))
                return;

            SetBusy(true);
            SetMessage(result, UiLanguage.Text("Buscando actualizaciones en Geode…"));
            try
            {
                var updates = await GeodeUpdates.CheckAsync(catalog, lifetime.Token);
                if (closed)
                    return;

                available.Clear();
                foreach (var update in updates)
                    available.Add(update.Key, update.Value);
                DisplayAvailableUpdates();
                string message = updates.Count == 0 ? UiLanguage.Text("El índice de Geode no encontró versiones nuevas compatibles.") :
                    updates.Count == 1 ? UiLanguage.Text("1 mod tiene una actualización disponible.") :
                    UiLanguage.Format("{0} mods tienen actualizaciones disponibles.", updates.Count);
                SetMessage(result, message);
            }
            catch (Exception error)
            {
                if (!(error is HttpRequestException || error is OperationCanceledException || error is InvalidDataException ||
                    error is InvalidOperationException)) throw;

                if (closed)
                    return;

                string message = error is InvalidOperationException ? error.Message : UiLanguage.Text("No se pudo consultar el índice de Geode. Inténtalo de nuevo.");
                SetMessage(result, message);
            }
            finally { SetBusy(false); }
        }

        private void DisplayAvailableUpdates()
        {
            foreach (GeodeMod mod in catalog.Mods)
            {
                string version;
                mod.UpdateVersion = available.TryGetValue(mod.Id, out version) && GeodeUpdates.IsNewer(version, mod.Version) ? version : null;
            }
            items.Items.Refresh();
        }

        private async void ModActionClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            if (loading || closed || button == null)
                return;

            var mod = button.DataContext as GeodeMod;
            if (catalog == null || mod == null)
                return;

            switch (button.Name)
            {
                case "ViewInstalledMod":
                    args.Handled = true;
                    details.Show(button);
                    break;
                case "ConfigureTranslation":
                    args.Handled = true;
                    ((TabItem)window.FindName("SettingsTab")).IsSelected = true;
                    var translation = (FrameworkElement)window.FindName("SpanishGameEnabled");
                    await translation.Dispatcher.InvokeAsync(() => translation.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
                    break;
                case "RemoveMod":
                    args.Handled = true;
                    await ConfirmRemove(mod);
                    break;
                case "ToggleMod":
                    args.Handled = true;
                    bool activate = mod.IsDisabled;
                    await ChangeMod(activate ? UiLanguage.Text("Reactivando el mod…") : UiLanguage.Text("Desactivando el mod…"),
                        () => Task.Run(() => catalog.ToggleEnabled(mod)),
                        () => UiLanguage.Format(activate ? "«{0}» se activará al iniciar el juego." : "«{0}» quedó desactivado.", mod.Name));
                    break;
                case "UpdateMod":
                    if (mod.UpdateVersion == null)
                        return;
                    args.Handled = true;
                    string version = mod.UpdateVersion;
                    var operation = downloads.Begin(mod.Name);
                    await ChangeMod(UiLanguage.Format("Descargando y verificando «{0}»…", mod.Name),
                        () => GeodeUpdates.InstallAsync(catalog, mod, version, lifetime.Token, operation.Progress),
                        () => UiLanguage.Format("«{0}» se actualizó a {1}.", mod.Name, version), operation);
                    break;
            }
        }

        private async Task ConfirmRemove(GeodeMod mod)
        {
            string prompt = UiLanguage.Format("¿Desinstalar «{0}»?\n\nKristal guardará una copia recuperable en geode\\mods-desinstalados. Si el juego está abierto, el cambio se aplicará cuando lo reinicies.", mod.Name);
            if (MessageBox.Show(window, prompt, UiLanguage.Text("Desinstalar mod"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            await ChangeMod(UiLanguage.Format("Desinstalando «{0}»…", mod.Name), () => Task.Run(() => catalog.Uninstall(mod)), () =>
            {
                bool another = catalog.Mods.Any(entry => string.Equals(entry.Id, mod.Id, StringComparison.OrdinalIgnoreCase));
                return UiLanguage.Format(another ? "Se quitó un paquete de «{0}». Otra copia sigue en la lista." :
                    "«{0}» se guardó en geode\\mods-desinstalados.", mod.Name);
            });
        }

        private async Task ChangeMod(string progress, Func<Task> apply, Func<string> completed, DownloadCapsule.Operation operation = null)
        {
            SetBusy(true);
            SetMessage(result, progress);
            bool success = false;
            try
            {
                await apply();
                success = true;
                if (closed)
                    return;

                await ReadCatalog();
                if (!closed)
                    SetMessage(result, completed());
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is SecurityException ||
                    error is InvalidOperationException || error is HttpRequestException || error is OperationCanceledException)) throw;
                if (!closed)
                {
                    string reason = error is HttpRequestException || error is OperationCanceledException ?
                        UiLanguage.Text("No se pudo descargar la actualización de Geode. Inténtalo de nuevo.") : error.Message;
                    SetMessage(result, reason);
                    MessageBox.Show(window, reason, UiLanguage.Text("No se pudo modificar el mod"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                if (operation != null) downloads.Finish(operation, success);
                SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            loading = busy;
            if (closed)
                return;

            refresh.IsEnabled = !busy;
            checkUpdates.IsEnabled = !busy && catalog != null && catalog.Mods.Any(mod => !GameTranslation.IsManaged(mod.Id));
            items.IsEnabled = !busy;
            if (!busy)
                Present();
        }

        private void Present()
        {
            if (catalog == null)
                return;

            string query = search.Text.Trim();
            var listed = catalog.Mods.Where(mod => !GameTranslation.IsManaged(mod.Id)).ToList();
            if (translationCard != null)
            {
                listed.Add(translationCard);
                listed.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            }
            List<GeodeMod> shown = query.Length == 0 ? listed : listed.Where(mod =>
                Contains(mod.Name, query) || Contains(mod.Id, query) || Contains(mod.Developers, query) ||
                (mod.IsKristalExclusive && Contains(UiLanguage.Text("Español en Geometry Dash"), query))).ToList();
            items.ItemsSource = shown;
            if (!loading)
            {
                state.Text = catalog.Error == null ? FormatCount(shown.Count, listed.Count) : string.Empty;
                string problem = catalog.Error ?? catalog.SettingsError;
                if (catalog.Skipped > 0)
                    problem = catalog.Skipped == 1 ? UiLanguage.Text("No se pudo leer un paquete de mod.") :
                        UiLanguage.Format("No se pudieron leer {0} paquetes de mods.", catalog.Skipped);
                SetMessage(warning, problem);
            }

            string emptyMessage = null;
            if (catalog.Error == null && shown.Count == 0)
            {
                if (listed.Count > 0)
                    emptyMessage = UiLanguage.Text("No hay mods que coincidan con la búsqueda.");
                else if (catalog.Skipped == 0)
                    emptyMessage = UiLanguage.Text("Aún no hay mods instalados.");
            }
            SetMessage(empty, emptyMessage);
        }

        private static bool Contains(string text, string query)
        {
            return text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private static string FormatCount(int shown, int installed)
        {
            if (shown != installed)
                return UiLanguage.Format(installed == 1 ? "{0} de 1 mod instalado" : "{0} de {1} mods instalados", shown, installed);
            return installed == 1 ? UiLanguage.Text("1 mod instalado") : UiLanguage.Format("{0} mods instalados", installed);
        }

        private static void SetMessage(TextBlock text, string message)
        {
            text.Text = message ?? string.Empty;
            text.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
