using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class TextureWorkshopPanel
    {
        private readonly Window window;
        private readonly TexturePacksPanel library;
        private readonly Func<string> findGame;
        private readonly TabControl navigation, categories;
        private readonly TabItem mainTab, workshopTab;
        private readonly FrameworkElement libraryView, workshopView, previewOverlay, previewCard;
        private readonly TextBox search;
        private readonly ComboBox sort;
        private readonly CheckBox compatible;
        private readonly Button reload, previous, next, previewPrevious, previewNext, previewDownload;
        private readonly TextBlock status, pages, empty, installationStatus, previewName, previewDetails, previewDescription, previewPosition, previewEmpty;
        private readonly ItemsControl results;
        private readonly ScrollViewer scroll, descriptionScroll;
        private readonly Image previewImage;
        private readonly DispatcherTimer typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Dictionary<Uri, BitmapSource> covers = new Dictionary<Uri, BitmapSource>();
        private CancellationTokenSource request, previewRequest;
        private WorkshopPage currentPage;
        private string loadedGame;
        private WorkshopPack selected;
        private int current = 1, previewIndex;
        private bool loading, closed;

        internal TextureWorkshopPanel(Window window, TexturePacksPanel library, Func<string> findGame)
        {
            this.window = window;
            this.library = library;
            this.findGame = findGame;
            navigation = Find<TabControl>("Navigation");
            categories = Find<TabControl>("TextureSectionCategories");
            mainTab = Find<TabItem>("TexturePacksTab");
            workshopTab = Find<TabItem>("TextureWorkshopCategory");
            libraryView = Find<FrameworkElement>("TextureLibraryView");
            workshopView = Find<FrameworkElement>("TextureWorkshopView");
            search = Find<TextBox>("WorkshopSearch");
            sort = Find<ComboBox>("WorkshopSort");
            compatible = Find<CheckBox>("WorkshopCompatible");
            reload = Find<Button>("WorkshopReload");
            previous = Find<Button>("WorkshopPrevious");
            next = Find<Button>("WorkshopNext");
            pages = Find<TextBlock>("WorkshopPages");
            status = Find<TextBlock>("WorkshopStatus");
            empty = Find<TextBlock>("WorkshopEmpty");
            installationStatus = Find<TextBlock>("WorkshopInstallationStatus");
            results = Find<ItemsControl>("WorkshopResults");
            scroll = Find<ScrollViewer>("WorkshopScroll");
            previewOverlay = Find<FrameworkElement>("WorkshopPreviewOverlay");
            previewCard = Find<FrameworkElement>("WorkshopPreviewCard");
            previewImage = Find<Image>("WorkshopPreviewImage");
            previewEmpty = Find<TextBlock>("WorkshopPreviewEmpty");
            previewName = Find<TextBlock>("WorkshopPreviewName");
            previewDetails = Find<TextBlock>("WorkshopPreviewDetails");
            previewDescription = Find<TextBlock>("WorkshopPreviewDescription");
            previewPosition = Find<TextBlock>("WorkshopPreviewPosition");
            previewPrevious = Find<Button>("WorkshopPreviewPrevious");
            previewNext = Find<Button>("WorkshopPreviewNext");
            previewDownload = Find<Button>("WorkshopPreviewDownload");
            descriptionScroll = Find<ScrollViewer>("WorkshopDescriptionScroll");

            new NavigationCapsule(categories);
            PointerDrag.AttachVerticalScroll(scroll);
            PointerDrag.AttachVerticalScroll(descriptionScroll);
            categories.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == categories) SelectSection();
            };
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation)
                {
                    if (mainTab.IsSelected) SelectSection();
                    else { typing.Stop(); ClosePreview(); }
                }
            };
            library.LibraryChanged += UpdateInstalled;
            search.TextChanged += delegate
            {
                if (!IsSelected) return;
                typing.Stop();
                typing.Start();
            };
            typing.Tick += async delegate { typing.Stop(); await Load(1); };
            sort.SelectionChanged += async delegate { if (IsSelected) await Load(1); };
            compatible.Checked += async delegate { if (IsSelected) await Load(1); };
            compatible.Unchecked += async delegate { if (IsSelected) await Load(1); };
            reload.Click += async delegate { typing.Stop(); covers.Clear(); await Load(current); };
            previous.Click += async delegate { if (current > 1) await Load(current - 1); };
            next.Click += async delegate { if (HasNext()) await Load(current + 1); };
            results.AddHandler(Button.ClickEvent, new RoutedEventHandler(ResultClicked));
            results.Tag = 216.0;
            results.SizeChanged += delegate
            {
                double width = results.ActualWidth;
                if (width > 0)
                {
                    int columns = width >= 970 ? 4 : width >= 620 ? 3 : 2;
                    results.Tag = Math.Floor(width / columns);
                }
            };
            Find<Button>("WorkshopPreviewClose").Click += delegate { ClosePreview(); };
            previewPrevious.Click += delegate { MovePreview(-1); };
            previewNext.Click += delegate { MovePreview(1); };
            previewDownload.Click += async delegate { await Install(selected); };
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Escape && previewOverlay.Visibility == Visibility.Visible)
                {
                    ClosePreview();
                    args.Handled = true;
                }
            };
            window.Closed += delegate
            {
                closed = true;
                lifetime.Cancel();
                typing.Stop();
                if (request != null) request.Cancel();
                if (previewRequest != null) previewRequest.Cancel();
            };
            PresentPage();
        }

        private T Find<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
        private bool IsSelected { get { return !closed && mainTab.IsSelected && workshopTab.IsSelected; } }

        private async void SelectSection()
        {
            bool show = workshopTab.IsSelected;
            bool changed = (workshopView.Visibility == Visibility.Visible) != show;
            libraryView.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            workshopView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (changed && ActivityCapsule.ShouldAnimate())
            {
                FrameworkElement view = show ? workshopView : libraryView;
                view.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(170))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
                });
            }
            if (!show)
            {
                typing.Stop();
                ClosePreview();
            }
            if (IsSelected && !loading && (currentPage == null || (compatible.IsChecked == true &&
                !string.Equals(loadedGame, findGame(), StringComparison.OrdinalIgnoreCase)))) await Load(1);
        }

        private async Task Load(int page)
        {
            if (closed || !IsSelected) return;
            typing.Stop();
            if (request != null) request.Cancel();
            var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            request = source;
            loading = true;
            PresentPage();
            status.Text = UiLanguage.Text("Consultando Texture Workshop…");
            try
            {
                string game = findGame();
                string version = null;
                if (compatible.IsChecked == true)
                    version = await Task.Run(() =>
                    {
                        string gd, geode;
                        GeodeUpdates.ReadInstalledVersions(game, out gd, out geode);
                        return gd;
                    }, source.Token);
                if (closed || source != request) return;
                var option = sort.SelectedItem as ComboBoxItem;
                string order = option == null ? "" : option.Tag as string;
                var result = await TextureWorkshop.Browse(Math.Max(1, page), search.Text, order, version, source.Token);
                if (closed || source != request) return;
                current = page;
                currentPage = result;
                loadedGame = game;
                UpdateInstalled();
                results.ItemsSource = result.Packs;
                SmoothScroll.ResetTop(scroll);
                status.Text = compatible.IsChecked == true && string.IsNullOrEmpty(version) ?
                    UiLanguage.Text("No se detectó la versión del juego. Se muestran todos los paquetes.") : "";
                loading = false;
                PresentPage();
                using (var limit = new SemaphoreSlim(4))
                    await Task.WhenAll(result.Packs.Select(pack => LoadCover(pack, source, limit)));
            }
            catch (Exception error)
            {
                if (!TextureWorkshop.Expected(error)) throw;
                if (!closed && request == source && !source.IsCancellationRequested)
                    status.Text = UiLanguage.Text("No se pudo consultar Texture Workshop. Inténtalo de nuevo.");
            }
            finally
            {
                if (request == source)
                {
                    request = null;
                    loading = false;
                    if (!closed) PresentPage();
                }
                source.Dispose();
            }
        }

        private async Task LoadCover(WorkshopPack pack, CancellationTokenSource source, SemaphoreSlim limit)
        {
            if (pack.CoverAddress == null) return;
            bool entered = false;
            try
            {
                BitmapSource image;
                if (!covers.TryGetValue(pack.CoverAddress, out image))
                {
                    await limit.WaitAsync(source.Token);
                    entered = true;
                    if (!covers.TryGetValue(pack.CoverAddress, out image))
                    {
                        image = await TextureWorkshop.LoadImage(pack.CoverAddress, 220, source.Token);
                        if (image != null)
                        {
                            if (covers.Count >= 80) covers.Remove(covers.Keys.First());
                            covers[pack.CoverAddress] = image;
                        }
                    }
                }
                if (!closed && request == source && !source.IsCancellationRequested && image != null) pack.ShowCover(image);
            }
            catch (Exception error) { if (!TextureWorkshop.Expected(error)) throw; }
            finally { if (entered) limit.Release(); }
        }

        private void UpdateInstalled()
        {
            if (closed) return;
            installationStatus.Visibility = library.HasLoadedLibrary && !library.HasInstallation ? Visibility.Visible : Visibility.Collapsed;
            if (currentPage == null) return;
            bool ready = library.HasInstallation && !library.IsBusy;
            foreach (var pack in currentPage.Packs) pack.ShowInstalled(library.GetWorkshopInstalled(pack), ready, library.IsWorkshopPending(pack));
            if (selected != null) selected.ShowInstalled(library.GetWorkshopInstalled(selected), ready, library.IsWorkshopPending(selected));
        }

        private bool HasNext()
        {
            if (currentPage == null) return false;
            return currentPage.CountKnown ? current < currentPage.PageCount : currentPage.Packs.Count >= 10;
        }

        private void PresentPage()
        {
            previous.IsEnabled = !loading && current > 1;
            next.IsEnabled = !loading && HasNext();
            reload.IsEnabled = !loading;
            empty.Visibility = !loading && currentPage != null && currentPage.Packs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            pages.Text = currentPage == null ? "" : currentPage.CountKnown ?
                UiLanguage.Format("Página {0} de {1} · {2} paquetes", current, currentPage.PageCount, currentPage.Total) :
                UiLanguage.Format("Página {0}", current);
        }

        private async void ResultClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var pack = button == null ? null : button.DataContext as WorkshopPack;
            if (pack == null) return;
            args.Handled = true;
            if (button.Tag as string == "preview") OpenPreview(pack);
            else if (button.Tag as string == "download") await Install(pack);
        }

        private async Task Install(WorkshopPack pack)
        {
            if (pack == null || !pack.CanDownload || library.IsBusy) return;
            var pageAtStart = currentPage;
            await library.InstallWorkshop(pack);
            if (!closed)
            {
                UpdateInstalled();
                if (IsSelected && !loading && currentPage == pageAtStart) status.Text = library.OperationMessage;
            }
        }

        private void OpenPreview(WorkshopPack pack)
        {
            selected = pack;
            previewIndex = 0;
            previewCard.DataContext = pack;
            previewName.Text = pack.Name;
            previewDetails.Text = pack.Creator + "  ·  " + pack.Version + "\n" + pack.Compatibility + "  ·  " +
                UiLanguage.Format("{0:N0} descargas", pack.Downloads);
            previewDescription.Text = pack.Description.Length == 0 ? UiLanguage.Text("El autor no agregó una descripción.") : pack.Description;
            SmoothScroll.ResetTop(descriptionScroll);
            previewOverlay.Visibility = Visibility.Visible;
            ShowPreviewImage();
        }

        private void MovePreview(int distance)
        {
            if (selected == null) return;
            int target = previewIndex + distance;
            if (target < 0 || target >= selected.PreviewAddresses.Count) return;
            previewIndex = target;
            ShowPreviewImage();
        }

        private async void ShowPreviewImage()
        {
            if (previewRequest != null) previewRequest.Cancel();
            var pack = selected;
            if (pack == null) return;
            previewPrevious.IsEnabled = previewIndex > 0;
            previewNext.IsEnabled = previewIndex + 1 < pack.PreviewAddresses.Count;
            previewPrevious.Visibility = previewNext.Visibility = pack.PreviewAddresses.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            previewPosition.Text = pack.PreviewAddresses.Count == 0 ? "" : previewIndex == 0 && pack.CoverAddress != null ?
                UiLanguage.Text("Portada") + "  ·  " + UiLanguage.Format("{0} de {1}", previewIndex + 1, pack.PreviewAddresses.Count) :
                UiLanguage.Format("Vista previa {0} de {1}", previewIndex + 1, pack.PreviewAddresses.Count);
            previewImage.Source = previewIndex == 0 ? pack.Cover : null;
            previewEmpty.Visibility = previewImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
            previewEmpty.Text = pack.PreviewAddresses.Count == 0 ? UiLanguage.Text("Imagen no disponible.") : UiLanguage.Text("Cargando vista previa…");
            if (pack.PreviewAddresses.Count == 0) return;
            var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            previewRequest = source;
            try
            {
                BitmapSource image = await TextureWorkshop.LoadImage(pack.PreviewAddresses[previewIndex], 900, source.Token);
                if (closed || previewRequest != source || selected != pack) return;
                if (image != null) previewImage.Source = image;
                previewEmpty.Visibility = previewImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
                previewEmpty.Text = UiLanguage.Text("Imagen no disponible.");
            }
            catch (Exception error)
            {
                if (!TextureWorkshop.Expected(error)) throw;
                if (!closed && previewRequest == source) previewEmpty.Text = UiLanguage.Text("Imagen no disponible.");
            }
            finally
            {
                if (previewRequest == source) previewRequest = null;
                source.Dispose();
            }
        }

        private void ClosePreview()
        {
            if (previewRequest != null) previewRequest.Cancel();
            previewRequest = null;
            selected = null;
            previewOverlay.Visibility = Visibility.Collapsed;
            previewImage.Source = null;
        }
    }
}
