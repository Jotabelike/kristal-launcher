using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal sealed class TexturePacksPanel
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            SslProtocols = SslProtocols.Tls12
        }) { Timeout = TimeSpan.FromSeconds(30) };
        private readonly Window window;
        private readonly Func<string> findGame;
        private readonly Func<bool> canChange;
        private readonly string savePath;
        private readonly DownloadCapsule downloads;
        private readonly TabControl navigation;
        private readonly TabItem tab;
        private readonly ItemsControl active, available;
        private readonly Button importFile, importFolder, openFolder, reload, installLoader, download, checkUpdates, updateAll;
        private readonly TextBlock loaderStatus, status, updateStatus, activeCount, availableCount, activeEmpty, availableEmpty;
        private readonly TextBox search, address;
        private readonly ProgressBar progress;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private TexturePackLibrary library;
        private TexturePackLibrary presentedLibrary;
        private string presentedQuery;
        private List<WorkshopPack> workshopCatalog;
        private DateTime catalogChecked;
        private bool closed, loading, checkingUpdates;
        private int revision;
        internal bool IsBusy { get; private set; }
        internal bool HasInstallation { get { return library != null && library.HasGeode; } }
        internal bool HasLoadedLibrary { get { return library != null; } }
        internal string OperationMessage { get { return status.Text; } }
        internal event Action LibraryChanged;

        static TexturePacksPanel()
        {
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("KristalLauncher/" +
                typeof(TexturePacksPanel).Assembly.GetName().Version.ToString(3));
        }

        internal TexturePacksPanel(Window window, Func<string> findGame, Func<bool> canChange, string savePath = null, DownloadCapsule downloads = null)
        {
            this.window = window;
            this.findGame = findGame;
            this.canChange = canChange;
            this.savePath = savePath;
            this.downloads = downloads ?? new DownloadCapsule(window, new ActivityCapsuleGroup());
            navigation = Find<TabControl>("Navigation");
            tab = Find<TabItem>("TexturePacksTab");
            active = Find<ItemsControl>("ActiveTexturePacks");
            available = Find<ItemsControl>("AvailableTexturePacks");
            activeCount = Find<TextBlock>("ActiveTextureCount");
            availableCount = Find<TextBlock>("AvailableTextureCount");
            activeEmpty = Find<TextBlock>("ActiveTexturesEmpty");
            availableEmpty = Find<TextBlock>("AvailableTexturesEmpty");
            importFile = Find<Button>("ImportTextureFile");
            importFolder = Find<Button>("ImportTextureFolder");
            openFolder = Find<Button>("OpenTextureFolder");
            reload = Find<Button>("ReloadTextures");
            installLoader = Find<Button>("InstallTextureLoader");
            download = Find<Button>("DownloadTexturePack");
            checkUpdates = Find<Button>("CheckTextureUpdates");
            updateAll = Find<Button>("UpdateAllTextures");
            status = Find<TextBlock>("TexturePackStatus");
            updateStatus = Find<TextBlock>("TextureUpdateStatus");
            loaderStatus = Find<TextBlock>("TextureLoaderStatus");
            search = Find<TextBox>("SearchTexturePacks");
            address = Find<TextBox>("TextureDownloadAddress");
            progress = Find<ProgressBar>("TexturePackProgress");
            this.downloads.Changed += delegate { Present(); NotifyLibraryChanged(); };

            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>("ActiveTextureScroll"));
            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>("AvailableTextureScroll"));
            active.AddHandler(Button.ClickEvent, new RoutedEventHandler(PackClicked));
            available.AddHandler(Button.ClickEvent, new RoutedEventHandler(PackClicked));
            importFile.Click += ImportFiles;
            importFolder.Click += ImportFolder;
            download.Click += DownloadClicked;
            installLoader.Click += InstallLoader;
            reload.Click += async delegate { await Refresh(); await CheckUpdates(false); };
            checkUpdates.Click += async delegate { await Refresh(); await CheckUpdates(true); };
            updateAll.Click += async delegate { await QueueAllUpdates(); };
            search.TextChanged += delegate { Present(); };
            openFolder.Click += delegate
            {
                try
                {
                    var store = new TexturePackLibrary(findGame(), savePath);
                    store.EnsureFolder();
                    DiagnosticsPanel.OpenPath(store.Folder);
                }
                catch (Exception error) { if (!Expected(error)) throw; status.Text = error.Message; }
            };
            navigation.SelectionChanged += async delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && tab.IsSelected && !IsBusy) { await Refresh(); await CheckUpdates(false); }
            };
            window.Activated += async delegate { if (tab.IsSelected && !IsBusy) { await Refresh(); await CheckUpdates(false); } };
            window.Closed += delegate { closed = true; lifetime.Cancel(); revision++; };
            Present();
        }

        private T Find<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }

        private async Task Refresh(string message = "")
        {
            if (closed) return;
            int current = ++revision;
            loading = true;
            Present();
            if (message.Length == 0) status.Text = UiLanguage.Text("Cargando texturas…");
            try
            {
                string game = findGame();
                var loaded = await Task.Run(() =>
                {
                    var store = new TexturePackLibrary(game, savePath);
                    store.Read(lifetime.Token);
                    return store;
                }, lifetime.Token);
                if (closed || current != revision) return;
                library = loaded;
                ApplyWorkshopCatalog();
                status.Text = message;
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                if (!closed && current == revision) { library = null; status.Text = error.Message; }
            }
            finally
            {
                if (current == revision)
                {
                    loading = false;
                    Present();
                    NotifyLibraryChanged();
                }
            }
        }

        private void NotifyLibraryChanged()
        {
            var changed = LibraryChanged;
            if (changed != null) changed();
        }

        private async Task CheckUpdates(bool force)
        {
            if (closed || IsBusy || checkingUpdates || library == null || library.Packs.Count == 0) return;
            if (!force && DateTime.UtcNow - catalogChecked < TimeSpan.FromMinutes(5)) return;
            checkingUpdates = true;
            catalogChecked = DateTime.UtcNow;
            updateStatus.Text = UiLanguage.Text("Buscando actualizaciones de texturas…");
            Present();
            try
            {
                workshopCatalog = await TextureWorkshop.ReadCatalog(lifetime.Token);
                if (closed) return;
                ApplyWorkshopCatalog();
                NotifyLibraryChanged();
            }
            catch (Exception error)
            {
                if (!TextureWorkshop.Expected(error)) throw;
                if (!closed) updateStatus.Text = UiLanguage.Text("No se pudieron comprobar las actualizaciones de Workshop.");
            }
            finally { checkingUpdates = false; Present(); }
        }

        private void ApplyWorkshopCatalog()
        {
            if (workshopCatalog == null || library == null) return;
            var matches = workshopCatalog.Select(workshop => new { Workshop = workshop, Pack = library.FindWorkshopPack(workshop) })
                .Where(match => match.Pack != null).GroupBy(match => match.Pack)
                .ToDictionary(group => group.Key, group => group.Count() == 1 ? group.First().Workshop : null);
            foreach (var pack in library.Packs)
            {
                WorkshopPack workshop;
                matches.TryGetValue(pack, out workshop);
                pack.ShowUpdate(workshop);
            }
            int count = library.Packs.Count(pack => pack.HasUpdate);
            updateStatus.Text = count == 0 ? UiLanguage.Text("No hay actualizaciones de texturas disponibles.") :
                UiLanguage.Format("Actualizaciones de texturas disponibles: {0}", count);
        }

        private void Present()
        {
            if (closed) return;
            bool ready = library != null && library.HasGeode;
            bool enabled = !IsBusy && !loading;
            bool mutable = enabled && !downloads.IsBusy;
            importFile.IsEnabled = importFolder.IsEnabled = ready && mutable;
            download.IsEnabled = openFolder.IsEnabled = ready && enabled;
            reload.IsEnabled = enabled;
            installLoader.Visibility = ready && !library.LoaderEnabled ? Visibility.Visible : Visibility.Collapsed;
            bool loaderQueued = ready && downloads.IsPending(DownloadCapsule.Key(DownloadCapsule.DownloadKind.Mod, library.GameDirectory, TexturePackLibrary.LoaderId));
            installLoader.IsEnabled = ready && enabled && !loaderQueued && (!library.LoaderInstalled || mutable);
            if (library != null)
            {
                installLoader.Content = UiLanguage.Text(loaderQueued ? "En cola" : library.LoaderInstalled ? "Activar Texture Loader" : "Instalar Texture Loader");
                loaderStatus.Text = !library.HasGeode ? UiLanguage.Text("Instala Geode para administrar las texturas.") :
                    library.LoaderEnabled ? "Texture Loader " + library.LoaderVersion + "  ·  " + UiLanguage.Text("Activo") :
                    UiLanguage.Text("Texture Loader debe estar activo para aplicar los paquetes.");
            }
            else loaderStatus.Text = UiLanguage.Text("Conectando con Texture Loader…");
            var all = library == null ? new TexturePack[0] : library.Packs.ToArray();
            foreach (var pack in all) pack.ShowDownloadState(!mutable, pack.Update != null && IsWorkshopPending(pack.Update));
            checkUpdates.IsEnabled = ready && enabled && !checkingUpdates && all.Length > 0;
            int updateCount = UnqueuedUpdates().Length;
            updateAll.Content = updateCount > 0 ? UiLanguage.Format("Actualizar todo ({0})", updateCount) : UiLanguage.Text("Actualizar todo");
            updateAll.IsEnabled = ready && enabled && !checkingUpdates && updateCount > 0;
            string query = search.Text.Trim();
            if (!ReferenceEquals(presentedLibrary, library) || presentedQuery != query)
            {
                presentedLibrary = library;
                presentedQuery = query;
                var filtered = all.Where(pack => query.Length == 0 || pack.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                    pack.Details.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
                active.ItemsSource = filtered.Where(pack => pack.IsActive).ToList();
                available.ItemsSource = filtered.Where(pack => !pack.IsActive).ToList();
            }
            activeCount.Text = all.Count(pack => pack.IsActive).ToString(UiLanguage.Culture);
            availableCount.Text = all.Count(pack => !pack.IsActive).ToString(UiLanguage.Culture);
            activeEmpty.Visibility = active.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            availableEmpty.Visibility = available.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            active.IsEnabled = available.IsEnabled = enabled;
        }

        private WorkshopPack[] UnqueuedUpdates()
        {
            if (library == null) return new WorkshopPack[0];
            return library.Packs.Where(pack => pack.HasUpdate && !IsWorkshopPending(pack.Update)).Select(pack => pack.Update).ToArray();
        }

        private async Task QueueAllUpdates()
        {
            if (closed || IsBusy || loading || checkingUpdates) return;
            var updates = UnqueuedUpdates();
            if (updates.Length == 0) return;
            var queued = updates.Select(InstallWorkshop).ToArray();
            status.Text = UiLanguage.Format("Actualizaciones de texturas añadidas a la cola: {0}", queued.Length);
            await Task.WhenAll(queued);
        }

        private async void ImportFiles(object sender, RoutedEventArgs args)
        {
            var picker = new OpenFileDialog { Title = UiLanguage.Text("Seleccionar paquete de texturas"),
                Filter = "Texture packs (*.zip;*.apk)|*.zip;*.apk", Multiselect = true, CheckFileExists = true };
            if (picker.ShowDialog(window) != true) return;
            await Change(UiLanguage.Text("Importando texturas…"), async store =>
            {
                foreach (string file in picker.FileNames)
                    await Task.Run(() => store.Import(file, Path.GetFileName(file), lifetime.Token), lifetime.Token);
            }, UiLanguage.Text("Paquetes de texturas instalados."));
        }

        private async void ImportFolder(object sender, RoutedEventArgs args)
        {
            string folder;
            using (var picker = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = UiLanguage.Text("Seleccionar carpeta de texturas"), ShowNewFolderButton = false
            })
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                folder = picker.SelectedPath;
            }
            await Change(UiLanguage.Text("Importando texturas…"), store =>
                Task.Run(() => store.Import(folder, Path.GetFileName(folder.TrimEnd('\\', '/')), lifetime.Token), lifetime.Token),
                UiLanguage.Text("Paquetes de texturas instalados."));
        }

        private async void PackClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var pack = button == null ? null : button.DataContext as TexturePack;
            if (pack == null) return;
            string action = button.Tag as string;
            if (string.IsNullOrEmpty(action)) return;
            args.Handled = true;
            if (action == "update") { await InstallWorkshop(pack.Update); return; }
            if (action == "remove" && MessageBox.Show(window,
                UiLanguage.Format("¿Quitar «{0}» de la lista? Se conservará en la carpeta de paquetes retirados.", pack.Name),
                TaskbarIdentity.DisplayName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            await Change(UiLanguage.Text("Guardando selección…"), store => Task.Run(() =>
            {
                if (action == "remove") store.Remove(pack.Path, lifetime.Token);
                else store.Change(pack.Path, action, lifetime.Token);
            }, lifetime.Token), UiLanguage.Text("Los cambios se aplicarán al iniciar Geometry Dash."));
        }

        private async void InstallLoader(object sender, RoutedEventArgs args)
        {
            string game = findGame();
            if (library != null && !library.LoaderInstalled)
            {
                await downloads.Enqueue(DownloadCapsule.Key(DownloadCapsule.DownloadKind.Mod, game, TexturePackLibrary.LoaderId), "Texture Loader",
                    DownloadCapsule.DownloadKind.Mod, async (operation, cancel) =>
                    {
                        if (!string.Equals(findGame(), game, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(UiLanguage.Text("El perfil de juego cambió. Vuelve a añadir la descarga."));
                        Installation.RequireGameClosed();
                        var catalog = await Task.Run(() => GeodeCatalog.Read(game, readIcons: false), cancel);
                        if (catalog.Error != null || catalog.SettingsError != null) throw new IOException(catalog.Error ?? catalog.SettingsError);
                        await GeodeDownloadIndex.EnsureDependency(catalog, TexturePackLibrary.LoaderId, ">=v1.5.0", cancel, operation.Progress);
                        if (!closed) await Refresh(UiLanguage.Text("Texture Loader está listo."));
                    });
                return;
            }
            await Change(UiLanguage.Text("Preparando Texture Loader…"), async store =>
            {
                var catalog = await Task.Run(() => GeodeCatalog.Read(game, readIcons: false), lifetime.Token);
                if (catalog.Error != null || catalog.SettingsError != null) throw new IOException(catalog.Error ?? catalog.SettingsError);
                var loader = catalog.Mods.Find(mod => mod.Id == TexturePackLibrary.LoaderId);
                if (loader != null)
                {
                    if (loader.IsDisabled) await Task.Run(() => catalog.ToggleEnabled(loader), lifetime.Token);
                }
                else throw new InvalidOperationException(UiLanguage.Text("El mod ya no está instalado."));
            }, UiLanguage.Text("Texture Loader está listo."));
        }

        private async Task<bool> Change(string working, Func<TexturePackLibrary, Task> apply, string complete)
        {
            if (closed || IsBusy) return false;
            if (!canChange()) { status.Text = UiLanguage.Text("Termina las operaciones activas antes de cambiar las texturas."); return false; }
            try { Installation.RequireGameClosed(); }
            catch (Exception error) { if (!Expected(error)) throw; status.Text = error.Message; return false; }
            IsBusy = true;
            revision++;
            loading = false;
            bool locked = navigation.IsEnabled;
            if (locked) navigation.IsEnabled = false;
            Present();
            NotifyLibraryChanged();
            progress.Value = 0;
            progress.IsIndeterminate = true;
            progress.Visibility = Visibility.Visible;
            status.Text = working;
            try
            {
                string message = complete;
                bool success = true;
                try { await apply(new TexturePackLibrary(findGame(), savePath)); }
                catch (Exception error)
                {
                    if (!Expected(error)) throw;
                    message = error.Message;
                    success = false;
                }
                if (!closed) await Refresh(message);
                return success;
            }
            finally
            {
                IsBusy = false;
                if (!closed)
                {
                    if (locked) navigation.IsEnabled = true;
                    progress.IsIndeterminate = false;
                    progress.Visibility = Visibility.Collapsed;
                    Present();
                    NotifyLibraryChanged();
                }
            }
        }

        private async void DownloadClicked(object sender, RoutedEventArgs args)
        {
            string input = address.Text.Trim();
            Uri uri;
            if (!Uri.TryCreate(input, UriKind.Absolute, out uri) || !IsHttps(uri))
            {
                status.Text = UiLanguage.Text("Introduce un enlace HTTPS de descarga directa.");
                return;
            }
            if (await DownloadPack(uri, null, UiLanguage.Text("Paquete de texturas")) && !closed && address.Text.Trim() == input) address.Clear();
        }

        internal TexturePack GetWorkshopInstalled(WorkshopPack pack)
        {
            return library == null ? null : library.FindWorkshopPack(pack);
        }

        private static string WorkshopKey(string game, WorkshopPack pack)
        {
            return DownloadCapsule.Key(DownloadCapsule.DownloadKind.Texture, game, "workshop:" + pack.Id);
        }

        internal bool IsWorkshopPending(WorkshopPack pack)
        {
            return pack != null && library != null && downloads.IsPending(WorkshopKey(library.GameDirectory, pack));
        }

        internal Task<bool> InstallWorkshop(WorkshopPack pack)
        {
            if (pack == null || pack.DownloadAddress == null) return Task.FromResult(false);
            var installed = GetWorkshopInstalled(pack);
            if (installed != null && !installed.CanUpdateFrom(pack)) return Task.FromResult(false);
            return DownloadPack(pack.DownloadAddress, pack.FileName, pack.Name, pack, installed == null ? null : installed.Path);
        }

        private async Task<bool> DownloadPack(Uri uri, string preferredName, string title, WorkshopPack workshop = null, string installedPath = null)
        {
            if (closed || IsBusy) return false;
            string game = findGame();
            string key = workshop == null ? DownloadCapsule.Key(DownloadCapsule.DownloadKind.Texture, game, "url:" + uri.AbsoluteUri) : WorkshopKey(game, workshop);
            if (downloads.IsPending(key)) return false;
            status.Text = UiLanguage.Text("Descarga añadida a la cola.");
            return await downloads.Enqueue(key, title, DownloadCapsule.DownloadKind.Texture, async (operation, token) =>
            {
                if (!string.Equals(findGame(), game, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiLanguage.Text("El perfil de juego cambió. Vuelve a añadir la descarga."));
                Installation.RequireGameClosed();
                string temporary = Path.Combine(Path.GetTempPath(), "KristalTexture-" + Guid.NewGuid().ToString("N") + ".tmp");
                var store = new TexturePackLibrary(game, savePath);
                status.Text = UiLanguage.Text(installedPath == null ? "Descargando paquete de texturas…" : "Actualizando paquete de texturas…");
                try
                {
                    using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token))
                    {
                        cancel.CancelAfter(TimeSpan.FromMinutes(5));
                        string name = await Download(uri, temporary, operation.Progress, cancel.Token);
                        cancel.Token.ThrowIfCancellationRequested();
                        if (!closed) status.Text = UiLanguage.Text("Verificando e instalando…");
                        operation.Progress.Report(new GeodeTransfer(1, 1, 0, null, applying: true));
                        await Task.Run(() => workshop == null ? store.Import(temporary, preferredName ?? name, cancel.Token) :
                            store.InstallWorkshop(temporary, workshop, installedPath, cancel.Token), cancel.Token);
                    }
                    if (!closed) await Refresh(UiLanguage.Text(installedPath == null ? "Paquetes de texturas instalados." : "Paquete de texturas actualizado."));
                }
                catch (Exception error)
                {
                    if (!closed) status.Text = token.IsCancellationRequested ? UiLanguage.Text("Descarga cancelada") : error.Message;
                    throw;
                }
                finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            });
        }

        private static async Task<string> Download(Uri uri, string destination, IProgress<GeodeTransfer> report, CancellationToken cancel)
        {
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                if (!IsHttps(uri)) throw new InvalidDataException(UiLanguage.Text("El enlace de descarga no es válido."));
                using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        Uri location = response.Headers.Location;
                        if (location == null) break;
                        uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    string name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                    var disposition = response.Content.Headers.ContentDisposition;
                    if (disposition != null) name = (disposition.FileNameStar ?? disposition.FileName ?? name).Trim('"');
                    if (!TexturePackLibrary.ArchiveExtension(name)) name = "Texture-Pack.zip";
                    name = TexturePackLibrary.SafeName(name);
                    long? size = response.Content.Headers.ContentLength;
                    if (size.HasValue && size.Value > TexturePackLibrary.DownloadLimit) throw new InvalidDataException(UiLanguage.Text("El paquete de texturas es demasiado grande."));
                    report.Report(new GeodeTransfer(1, 1, 0, size));
                    using (cancel.Register(() => response.Dispose()))
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        var buffer = new byte[65536];
                        long received = 0;
                        int read;
                        var interval = Stopwatch.StartNew();
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false)) != 0)
                        {
                            if ((received += read) > TexturePackLibrary.DownloadLimit) throw new InvalidDataException(UiLanguage.Text("El paquete de texturas es demasiado grande."));
                            await output.WriteAsync(buffer, 0, read, cancel).ConfigureAwait(false);
                            if (interval.ElapsedMilliseconds >= 100)
                            {
                                report.Report(new GeodeTransfer(1, 1, received, size));
                                interval.Restart();
                            }
                        }
                        if (size.HasValue && size.Value != received) throw new InvalidDataException(UiLanguage.Text("La descarga del paquete está incompleta."));
                        report.Report(new GeodeTransfer(1, 1, received, size));
                    }
                    return name;
                }
            }
            throw new InvalidDataException(UiLanguage.Text("El enlace de descarga no es válido."));
        }

        private static bool IsHttps(Uri address)
        {
            return address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0;
        }
        private static bool Expected(Exception error)
        {
            return TexturePackLibrary.Expected(error) || error is HttpRequestException || error is OperationCanceledException || error is Win32Exception;
        }
    }
}
