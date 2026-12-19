using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class NewsPanel
    {
        private const int HistoryLimit = 128;
        private readonly Window window;
        private readonly NewsFeed feed;
        private readonly Action<BitmapSource> imageChanged;
        private readonly Grid stage;
        private readonly TextBlock status;
        private readonly TextBlock position;
        private readonly PointerDrag swipe;
        private readonly DispatcherTimer refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        private readonly DispatcherTimer rotation = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        private readonly Random random = new Random();
        private readonly List<int> history = new List<int>();
        private readonly List<int> queued = new List<int>();
        private ScrollViewer front;
        private ScrollViewer back;
        private NewsSnapshot current;
        private int historyIndex = -1;
        private int articleRevision;
        private int slideRevision;
        private bool refreshing;
        private bool closed;

        internal NewsPanel(Window window, NewsFeed feed, Action<BitmapSource> imageChanged = null)
        {
            this.window = window;
            this.feed = feed;
            this.imageChanged = imageChanged;
            stage = (Grid)window.FindName("NewsStage");
            front = (ScrollViewer)window.FindName("NewsReader");
            back = (ScrollViewer)window.FindName("NewsSlideBuffer");
            status = (TextBlock)window.FindName("NewsStatus");
            position = (TextBlock)window.FindName("NewsPosition");
            swipe = new PointerDrag(stage, CanMove, FinishSlide, Drag, EndDrag, focusOnDown: true, rightInset: 10);
            stage.PreviewKeyDown += OnPreviewKeyDown;
            stage.AddHandler(UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(delegate { RestartRotation(); }), true);
            stage.IsVisibleChanged += delegate { RestartRotation(); };
            rotation.Tick += delegate
            {
                if (!swipe.IsTracking && !stage.IsMouseCaptureWithin && !stage.AreAnyTouchesCapturedWithin &&
                    !(stage.IsKeyboardFocusWithin && Keyboard.FocusedElement is Hyperlink))
                    Move(false, 1, 0);
            };
            refreshTimer.Tick += delegate { Refresh(); };
            window.Loaded += delegate
            {
                refreshTimer.Start();
                Refresh();
            };
            window.StateChanged += delegate { RestartRotation(); };
            window.Closed += delegate
            {
                closed = true;
                refreshTimer.Stop();
                rotation.Stop();
            };
        }

        private async void Refresh()
        {
            if (refreshing || closed)
                return;

            refreshing = true;
            try
            {
                var cached = await System.Threading.Tasks.Task.Run(() => feed.ReadCached());
                PresentNewer(cached);
                if (closed)
                    return;

                var updated = await feed.CheckForUpdatesAsync(current == null ? 0 : current.Version);
                PresentNewer(updated);
                if (!closed && current == null)
                    status.Text = UiLanguage.Text("No se pudieron cargar las noticias.");
            }
            finally
            {
                refreshing = false;
            }
        }

        private void PresentNewer(NewsSnapshot snapshot)
        {
            if (closed || snapshot == null || (current != null && snapshot.Version <= current.Version))
                return;

            int? previousId = historyIndex >= 0 ? (int?)history[historyIndex] : null;
            current = snapshot;
            if (current.Articles.Count == 0)
            {
                articleRevision++;
                history.Clear();
                queued.Clear();
                historyIndex = -1;
                FinishSlide();
                front.Content = null;
                front.Visibility = Visibility.Collapsed;
                status.Visibility = Visibility.Visible;
                status.Text = UiLanguage.Text("Aún no hay noticias.");
                position.Text = string.Empty;
                rotation.Stop();
                if (imageChanged != null)
                    imageChanged(null);
                return;
            }

            var available = new HashSet<int>(current.Articles.ConvertAll(article => article.Id));
            for (int index = history.Count - 1; index >= 0; index--)
            {
                if (available.Contains(history[index]))
                    continue;

                history.RemoveAt(index);
                if (index <= historyIndex)
                    historyIndex--;
            }
            if (history.Count == 0)
                history.Add(current.Articles[0].Id);
            historyIndex = Math.Max(0, historyIndex);
            Shuffle(true);

            int selected = SelectedArticle();
            if (previousId == current.Articles[selected].Id && front.Content != null)
                SetPosition(selected);
            else
                ShowArticle(selected, 0, 0);
            RestartRotation();
        }

        private bool CanMove()
        {
            return current != null && current.Articles.Count > 1;
        }

        private void RestartRotation()
        {
            rotation.Stop();
            if (!closed && stage.IsVisible && window.WindowState != WindowState.Minimized && CanMove())
                rotation.Start();
        }

        private void Shuffle(bool excludeSelected)
        {
            queued.Clear();
            foreach (NewsArticle article in current.Articles)
            {
                if (!excludeSelected || article.Id != history[historyIndex])
                    queued.Add(article.Id);
            }

            for (int index = queued.Count - 1; index > 0; index--)
            {
                int other = random.Next(index + 1);
                int id = queued[index];
                queued[index] = queued[other];
                queued[other] = id;
            }
        }

        private int TakeRandomArticle()
        {
            if (queued.Count == 0)
                Shuffle(false);
            else if (queued.Count == 1 && queued[0] == history[historyIndex])
                Shuffle(true);

            int last = queued.Count - 1;
            if (last > 0 && queued[last] == history[historyIndex])
            {
                queued[last] = queued[0];
                queued[0] = history[historyIndex];
            }

            int id = queued[last];
            queued.RemoveAt(last);
            return id;
        }

        private int SelectedArticle()
        {
            return current.Articles.FindIndex(article => article.Id == history[historyIndex]);
        }

        private void Move(bool backward, int slideDirection, double offset)
        {
            if (!CanMove())
                return;

            if (backward)
            {
                if (historyIndex > 0)
                    historyIndex--;
                else
                {
                    history.Insert(0, TakeRandomArticle());
                    if (history.Count > HistoryLimit)
                        history.RemoveAt(history.Count - 1);
                }
            }
            else if (historyIndex + 1 < history.Count)
            {
                historyIndex++;
            }
            else
            {
                history.Add(TakeRandomArticle());
                if (history.Count > HistoryLimit)
                    history.RemoveAt(0);
                historyIndex = history.Count - 1;
            }

            ShowArticle(SelectedArticle(), slideDirection, offset);
            RestartRotation();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs args)
        {
            if (!CanMove() || swipe.IsTracking || (args.Key != Key.Left && args.Key != Key.Right))
                return;

            bool backward = args.Key == Key.Left;
            Move(backward, backward ? 1 : -1, 0);
            args.Handled = true;
        }

        private void Drag(double distance)
        {
            double limit = stage.ActualWidth * 0.75;
            front.RenderTransform = new TranslateTransform(Math.Max(-limit, Math.Min(limit, distance)), 0);
        }

        private void EndDrag(double distance)
        {
            var translation = front.RenderTransform as TranslateTransform;
            double offset = translation == null ? 0 : translation.X;
            double threshold = Math.Min(52, Math.Max(25, stage.ActualWidth * 0.15));
            if (CanMove() && Math.Abs(distance) >= threshold)
            {
                bool backward = distance > 0;
                Move(backward, backward ? 1 : -1, offset);
            }
            else
            {
                if (SystemParameters.ClientAreaAnimation && offset != 0)
                    Animate(front, offset, 0, 170, null);
                else
                    FinishSlide();
                RestartRotation();
            }
        }

        private void ShowArticle(int index, int direction, double offset)
        {
            FinishSlide();
            bool animate = direction != 0 && front.Content != null && stage.ActualWidth > 0 && SystemParameters.ClientAreaAnimation;
            ScrollViewer incoming = animate ? back : front;
            NewsArticle article = current.Articles[index];
            incoming.Content = CreateArticle(article, ++articleRevision);
            if (article.Image == null && imageChanged != null)
                imageChanged(null);
            incoming.Visibility = Visibility.Visible;
            incoming.IsHitTestVisible = true;
            SmoothScroll.ResetTop(incoming);
            status.Visibility = Visibility.Collapsed;
            SetPosition(index);

            if (animate)
            {
                back = front;
                front = incoming;
                back.IsHitTestVisible = false;
                double travel = direction * stage.ActualWidth;
                int revision = slideRevision;
                Animate(back, offset, travel, 340, null);
                Animate(front, offset - travel, 0, 340, delegate
                {
                    if (slideRevision == revision)
                        FinishSlide();
                });
            }
        }

        private void SetPosition(int index)
        {
            position.Text = UiLanguage.Format("{0} de {1}", index + 1, current.Articles.Count);
        }

        private void FinishSlide()
        {
            slideRevision++;
            front.RenderTransform = Transform.Identity;
            back.RenderTransform = Transform.Identity;
            back.Content = null;
            back.Visibility = Visibility.Collapsed;
        }

        private static void Animate(UIElement view, double from, double to, int milliseconds, EventHandler completed)
        {
            var translate = new TranslateTransform(from, 0);
            view.RenderTransform = translate;
            var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            if (completed != null)
                animation.Completed += completed;
            translate.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        private StackPanel CreateArticle(NewsArticle article, int revision)
        {
            var content = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            var lead = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            lead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            lead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(heading, 1);
            lead.Children.Add(heading);
            content.Children.Add(lead);

            heading.Children.Add(new TextBlock
            {
                Text = FormatDate(article.Date),
                Foreground = new SolidColorBrush(Color.FromRgb(169, 214, 246)),
                FontSize = 11
            });
            var title = new TextBlock
            {
                Text = article.Title,
                FontSize = 15,
                Foreground = Brushes.WhiteSmoke,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
            heading.Children.Add(title);

            if (article.Image != null)
            {
                var image = new Image
                {
                    Visibility = Visibility.Collapsed,
                    Stretch = Stretch.UniformToFill,
                    Width = 99,
                    Height = 63,
                    ClipToBounds = true,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 9, 0)
                };
                AutomationProperties.SetName(image, UiLanguage.Format("Imagen de {0}", article.Title));
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                lead.Children.Add(image);
                LoadImage(article.Image, revision, image);
            }

            if (article.Paragraphs.Count > 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = string.Join("\n\n", article.Paragraphs),
                    Foreground = new SolidColorBrush(Color.FromRgb(213, 233, 250)),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (article.Links.Count > 0)
                content.Children.Add(CreateLinks(article));
            return content;
        }

        private TextBlock CreateLinks(NewsArticle article)
        {
            var links = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
            foreach (var link in article.Links)
            {
                if (links.Inlines.Count > 0)
                    links.Inlines.Add(new Run("   "));
                var hyperlink = new Hyperlink(new Run(link.Title)) { Foreground = Brushes.LightSkyBlue, NavigateUri = link.Address };
                hyperlink.RequestNavigate += OpenLink;
                links.Inlines.Add(hyperlink);
            }
            return links;
        }

        private void OpenLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs args)
        {
            try { using (Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true })) { } }
            catch (Win32Exception)
            {
                MessageBox.Show(window, UiLanguage.Text("No se pudo abrir el enlace."), UiLanguage.Text("Noticias"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            args.Handled = true;
        }

        private async void LoadImage(string name, int request, Image image)
        {
            if (name == null)
                return;

            byte[] bytes = await feed.LoadImageAsync(name).ConfigureAwait(false);

            try
            {
                await window.Dispatcher.InvokeAsync(() => DisplayImage(bytes, request, image)).Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }

        private void DisplayImage(byte[] bytes, int request, Image image)
        {
            if (closed || request != articleRevision)
                return;

            try
            {
                if (bytes != null)
                {
                    using (var input = new MemoryStream(bytes))
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.DecodePixelWidth = 220;
                        bitmap.StreamSource = input;
                        bitmap.EndInit();
                        image.Source = bitmap;
                    }
                    image.Visibility = Visibility.Visible;
                }
            }
            catch (FileFormatException) { }
            catch (NotSupportedException) { }
            catch (IOException) { }
            if (imageChanged != null)
                imageChanged(image.Source as BitmapSource);
        }

        private static string FormatDate(string published)
        {
            DateTime date;
            return DateTime.TryParse(published, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out date)
                ? date.ToString("d MMM yyyy", UiLanguage.Culture)
                : published;
        }

    }
}
