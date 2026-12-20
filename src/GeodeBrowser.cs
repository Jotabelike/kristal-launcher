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
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class GeodeBrowser
    {
        private readonly Func<string> findGame;
        private readonly Func<GeodeCatalog> installed;
        private readonly Action reloadInstalled;
        private readonly Func<Task> refreshInstalled;
        private readonly GeodeDetails details;
        private readonly DownloadCapsule downloads;
        private readonly string savePath;
        private readonly TabControl categories;
        private readonly FrameworkElement local;
        private readonly FrameworkElement remote;
        private readonly TextBox search;
        private readonly TextBlock status;
        private readonly TextBlock hint;
        private readonly TextBlock pageNumber;
        private readonly ItemsControl installedResults;
        private readonly ItemsControl results;
        private readonly ScrollViewer indexScroll;
        private readonly Button previous;
        private readonly Button next;
        private readonly Button refresh;
        private readonly DispatcherTimer typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SemaphoreSlim iconSlots = new SemaphoreSlim(4);
        private readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource query;
        private GeodeSection section;
        private GeodeIndexPage visible;
        private string pageGame;
        private int page = 1;
        private bool closed;

        internal bool IsInstalling { get { return downloads.HasPending(DownloadCapsule.DownloadKind.Mod); } }

        internal GeodeBrowser(Window window, Func<string> findGame, Func<GeodeCatalog> installed, Action reloadInstalled, string savePath,
            GeodeDetails details, DownloadCapsule downloads, Func<Task> refreshInstalled)
        {
            this.findGame = findGame;
            this.installed = installed;
            this.reloadInstalled = reloadInstalled;
            this.savePath = savePath;
            this.details = details;
            this.downloads = downloads;
            this.refreshInstalled = refreshInstalled;
            categories = Find<TabControl>(window, "GeodeCategories");
            local = Find<FrameworkElement>(window, "GeodeInstalledPanel");
            remote = Find<FrameworkElement>(window, "GeodeBrowsePanel");
            search = Find<TextBox>(window, "SearchGeodeIndex");
            status = Find<TextBlock>(window, "GeodeBrowseStatus");
            hint = Find<TextBlock>(window, "GeodeBrowseHint");
            pageNumber = Find<TextBlock>(window, "GeodePageNumber");
            installedResults = Find<ItemsControl>(window, "GeodeMods");
            results = Find<ItemsControl>(window, "GeodeIndexMods");
            indexScroll = Find<ScrollViewer>(window, "GeodeIndexScroll");
            previous = Find<Button>(window, "GeodePreviousPage");
            next = Find<Button>(window, "GeodeNextPage");
            refresh = Find<Button>(window, "ReloadGeodeIndex");

            new NavigationCapsule(categories);
            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>(window, "GeodeScroll"));
            PointerDrag.AttachVerticalScroll(indexScroll);
            categories.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == categories && categories.SelectedIndex >= 0)
                    Select((GeodeSection)categories.SelectedIndex);
            };
            refresh.Click += delegate { Load(); };
            previous.Click += delegate { if (page > 1) { page--; Load(); } };
            next.Click += delegate { if (NextPage()) { page++; Load(); } };
            search.TextChanged += delegate { typing.Stop(); typing.Start(); };
            typing.Tick += delegate { typing.Stop(); page = 1; Load(); };
            results.AddHandler(Button.ClickEvent, new RoutedEventHandler(ModActionClicked));
            downloads.Changed += SyncInstalled;
            var navigation = Find<TabControl>(window, "Navigation");
            var tab = Find<TabItem>(window, "GeodeTab");
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && tab.IsSelected && section != GeodeSection.Installed &&
                    !string.Equals(pageGame, findGame(), StringComparison.OrdinalIgnoreCase))
                {
                    page = 1;
                    Load();
                }
            };
            window.Closed += delegate
            {
                closed = true;
                typing.Stop();
                CancelQuery();
                lifetime.Cancel();
            };
            UpdateControls();
        }

        internal void SyncInstalled()
        {
            if (closed || visible == null)
                return;

            var state = installed();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (state != null && string.Equals(state.GameDirectory, pageGame, StringComparison.OrdinalIgnoreCase))
                foreach (GeodeMod mod in state.Mods) ids.Add(mod.Id);
            foreach (GeodeIndexMod mod in visible.Mods)
            {
                if (downloads.IsPending(DownloadCapsule.Key(DownloadCapsule.DownloadKind.Mod, pageGame, mod.Id))) mod.ShowInstalling();
                else mod.ShowState(ids.Contains(mod.Id), visible.HasTarget);
            }
        }

        private void Select(GeodeSection choice)
        {
            typing.Stop();
            CancelQuery();
            section = choice;
            page = 1;
            bool useIndex = section != GeodeSection.Installed;
            pageNumber.Text = string.Empty;
            local.Visibility = useIndex ? Visibility.Collapsed : Visibility.Visible;
            remote.Visibility = useIndex ? Visibility.Visible : Visibility.Collapsed;
            if (useIndex)
                Load();
            else
            {
                reloadInstalled();
                Fade(installedResults, 0.65, 1, 170);
            }
        }

        private async void Load()
        {
            if (closed || section == GeodeSection.Installed)
                return;

            CancelQuery();
            typing.Stop();
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            query = request;
            visible = null;
            pageGame = findGame();
            Fade(results, results.Opacity, 0.45, 120);
            status.Text = UiLanguage.Text("Consultando el índice de Geode…");
            UpdateControls();
            try
            {
                GeodeIndexPage found = await GeodeDownloadIndex.Browse(section, page, search.Text.Trim(), pageGame, request.Token);
                if (query != request)
                    return;

                visible = found;
                SyncInstalled();
                results.ItemsSource = found.Mods;
                SmoothScroll.ResetTop(indexScroll);
                Fade(results, 0.45, 1, 170);
                status.Text = found.Mods.Count == 0 ? UiLanguage.Text("No hay mods que coincidan con esta búsqueda.") : UiLanguage.Format("{0} mods en el catálogo", found.Total);
                hint.Visibility = found.HasTarget ? Visibility.Collapsed : Visibility.Visible;
                UpdateControls();
                await Task.WhenAll(found.Mods.Select(mod => LoadIcon(mod, request.Token)));
            }
            catch (Exception error)
            {
                if (!ExpectedError(error)) throw;
                if (!closed && query == request)
                {
                    results.ItemsSource = null;
                    hint.Visibility = Visibility.Collapsed;
                    SmoothScroll.ResetTop(indexScroll);
                    pageNumber.Text = string.Empty;
                    status.Text = UiLanguage.Text("No se pudo consultar el índice de Geode. Puedes reintentar con Recargar catálogo.");
                }
            }
            finally
            {
                if (query == request)
                    query = null;
                request.Dispose();
                if (!closed)
                    UpdateControls();
            }
        }

        private async Task LoadIcon(GeodeIndexMod mod, CancellationToken cancel)
        {
            BitmapSource icon;
            if (icons.TryGetValue(mod.Id, out icon))
            {
                mod.AssignIcon(icon);
                return;
            }
            try
            {
                await iconSlots.WaitAsync(cancel);
                try
                {
                    using (var within = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        within.CancelAfter(TimeSpan.FromSeconds(8));
                        icon = await GeodeDownloadIndex.LoadIcon(mod.Id, within.Token);
                    }
                }
                finally { iconSlots.Release(); }
                if (icon != null && !cancel.IsCancellationRequested)
                {
                    if (icons.Count >= 72) icons.Clear();
                    icons[mod.Id] = icon;
                    mod.AssignIcon(icon);
                }
            }
            catch (Exception error)
            {
                if (!(ExpectedError(error) || error is FormatException || error is ArgumentException || error is NotSupportedException))
                    throw;
            }
        }

        private async void ModActionClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var mod = button == null ? null : button.DataContext as GeodeIndexMod;
            if (mod == null || closed || visible == null || !visible.Mods.Contains(mod))
                return;
            if (button.Name == "ViewIndexMod")
            {
                args.Handled = true;
                details.Show(button);
                return;
            }
            if (!mod.CanInstall)
                return;

            args.Handled = true;
            if (!string.Equals(findGame(), pageGame, StringComparison.OrdinalIgnoreCase))
            {
                page = 1;
                Load();
                return;
            }
            string target = pageGame;
            string key = DownloadCapsule.Key(DownloadCapsule.DownloadKind.Mod, target, mod.Id);
            await downloads.Enqueue(key, mod.Name, DownloadCapsule.DownloadKind.Mod, async (operation, cancel) =>
            {
                if (!string.Equals(findGame(), target, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiLanguage.Text("El perfil de juego cambió. Vuelve a añadir la descarga."));
                var catalog = await Task.Run(() => GeodeCatalog.Read(target, savePath, readIcons: false), cancel);
                int count = catalog.Mods.Any(existing => string.Equals(existing.Id, mod.Id, StringComparison.OrdinalIgnoreCase)) ? 0 :
                    await GeodeDownloadIndex.Install(target, mod, savePath, cancel, operation.Progress);
                if (!closed)
                {
                    await refreshInstalled();
                    if (visible != null && visible.Mods.Contains(mod))
                    {
                        string message = count <= 1 ? "«{0}» quedó instalado." : count == 2 ? "«{0}» quedó instalado junto con una dependencia." :
                            "«{0}» quedó instalado junto con {1} dependencias.";
                        status.Text = UiLanguage.Format(message, mod.Name, count - 1);
                    }
                }
            });
        }

        private bool NextPage()
        {
            return visible != null && (long)page * GeodeDownloadIndex.PageSize < visible.Total;
        }

        private void UpdateControls()
        {
            categories.IsEnabled = true;
            search.IsEnabled = true;
            refresh.IsEnabled = true;
            results.IsEnabled = visible != null;
            previous.IsEnabled = visible != null && page > 1;
            next.IsEnabled = NextPage();
            if (visible != null)
                pageNumber.Text = UiLanguage.Format("Página {0} de {1}", page,
                    Math.Max(1, (visible.Total + GeodeDownloadIndex.PageSize - 1L) / GeodeDownloadIndex.PageSize));
        }

        private static void Fade(UIElement element, double from, double to, int milliseconds)
        {
            if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = 1;
                return;
            }
            element.Opacity = to;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private void CancelQuery()
        {
            var previous = query;
            query = null;
            if (previous != null) previous.Cancel();
        }

        private static bool ExpectedError(Exception error)
        {
            return error is HttpRequestException || error is OperationCanceledException || error is IOException ||
                error is InvalidDataException || error is InvalidOperationException || error is UnauthorizedAccessException || error is SecurityException;
        }

        private static T Find<T>(Window window, string name) where T : class
        {
            return (T)window.FindName(name);
        }
    }
}
