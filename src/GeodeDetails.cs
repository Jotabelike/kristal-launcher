using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KristalLauncher
{
    internal sealed class GeodeDetails
    {
        private const int DocumentLimit = 64 * 1024;
        private static readonly FontFamily CodeFont = new FontFamily("Consolas");
        private static readonly Regex InlineMarkup = new Regex(@"!?\[(?<label>[^\[\]\r\n]{1,160})\]\([^\)\r\n]{1,2048}\)|\*\*(?<bold>[^*\r\n]{1,300})\*\*|`(?<code>[^`\r\n]{1,300})`");
        private readonly Window window;
        private readonly Func<GeodeCatalog> installed;
        private readonly TabControl navigation;
        private readonly TabControl tabs;
        private readonly Border overlay;
        private readonly Button close;
        private readonly Button website;
        private readonly Image icon;
        private readonly TextBlock description;
        private readonly TextBlock changes;
        private Button returnFocus;
        private CancellationTokenSource active;

        internal GeodeDetails(Window window, Func<GeodeCatalog> installed)
        {
            this.window = window;
            this.installed = installed;
            navigation = Find<TabControl>("Navigation");
            tabs = Find<TabControl>("GeodeDetailsTabs");
            overlay = Find<Border>("GeodeDetailsOverlay");
            close = Find<Button>("GeodeDetailsClose");
            website = Find<Button>("GeodeDetailsWebsite");
            icon = Find<Image>("GeodeDetailsIcon");
            description = Find<TextBlock>("GeodeDetailsDescription");
            changes = Find<TextBlock>("GeodeDetailsChanges");
            var geode = Find<TabItem>("GeodeTab");

            new NavigationCapsule(tabs);
            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>("GeodeDetailsDataScroll"));
            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>("GeodeDescriptionScroll"));
            PointerDrag.AttachVerticalScroll(Find<ScrollViewer>("GeodeChangesScroll"));
            close.Click += delegate { Close(true); };
            overlay.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args)
            {
                if (args.OriginalSource == overlay)
                    Close(true);
            };
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (overlay.Visibility == Visibility.Visible && args.Key == Key.Escape)
                {
                    Close(true);
                    args.Handled = true;
                }
            };
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && !geode.IsSelected)
                    Close(false);
            };
            window.Closed += delegate { Close(false); };
            website.Click += OpenWebsite;
        }

        internal async void Show(Button button)
        {
            var index = button.DataContext as GeodeIndexMod;
            var local = button.DataContext as GeodeMod;
            if (index == null && local == null)
                return;

            Close(false);
            var catalog = installed();
            var installedMod = local ?? (catalog == null ? null : catalog.Mods.Find(item =>
                string.Equals(item.Id, index.Id, StringComparison.OrdinalIgnoreCase)));
            string id = local == null ? index.Id : local.Id;
            string summary = local == null ? index.Description : local.Description;
            bool exclusive = local != null && local.IsKristalExclusive;
            returnFocus = button;
            SetText("GeodeDetailsTitle", local == null ? index.Name : local.Name);
            SetText("GeodeDetailsAuthor", local == null ? index.Developers : local.Developers);
            SetText("GeodeDetailsId", id);
            SetText("GeodeDetailsVersion", local == null ? index.Version : local.Version);
            if (installedMod == null)
                SetText("GeodeDetailsState", UiLanguage.Text("Disponible en el catálogo"));
            else if (exclusive)
                SetText("GeodeDetailsState", UiLanguage.Text(installedMod.IsDisabled ? "Integrado · Desactivado" : "Integrado · Activo") +
                    "\n" + UiLanguage.Text("Exclusivo de Kristal"));
            else
                SetText("GeodeDetailsState", (installedMod.IsDisabled ? UiLanguage.Text("Instalado · Desactivado") : UiLanguage.Text("Instalado · Activo")) +
                    (installedMod.UpdateVersion == null ? "" : "\n" + UiLanguage.Format("Actualización disponible: {0}", installedMod.UpdateVersion)));
            var mark = window.TryFindResource("GeodeMark") as ImageSource;
            icon.SetBinding(Image.SourceProperty, new Binding("Icon") { Source = (object)local ?? index, TargetNullValue = mark, FallbackValue = mark });

            SetMetadata(new GeodeModDetails());
            bool validId = GeodeUpdates.ValidId(id);
            website.Tag = validId ? new Uri("https://geode-sdk.org/mods/" + Uri.EscapeDataString(id)) : null;
            website.Visibility = validId && index != null ? Visibility.Visible : Visibility.Collapsed;
            SetText("GeodeDetailsStatus", exclusive ? UiLanguage.Text("Se aplica al iniciar desde Kristal.") : UiLanguage.Text("Consultando el índice de Geode…"));
            Render(description, summary, UiLanguage.Text("Este mod no tiene descripción."));
            changes.Text = UiLanguage.Text("Consultando el historial…");
            tabs.SelectedIndex = 0;
            SmoothScroll.ResetTop(Find<ScrollViewer>("GeodeDescriptionScroll"));
            SmoothScroll.ResetTop(Find<ScrollViewer>("GeodeChangesScroll"));
            overlay.Visibility = Visibility.Visible;
            navigation.IsEnabled = false;
            close.Focus();
            if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                overlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop });

            var request = new CancellationTokenSource();
            active = request;
            GeodeModDetails package = null;
            try
            {
                if (exclusive)
                {
                    package = await Task.Run(() => GameTranslation.ReadDocumentation(), request.Token);
                    if (active != request) return;
                    Render(description, FirstText(package == null ? null : package.About, summary), UiLanguage.Text("Se aplica al iniciar desde Kristal."));
                    Render(changes, package == null ? null : package.Changes, UiLanguage.Text("Historial de cambios no disponible."));
                    return;
                }

                if (local != null && catalog != null)
                {
                    try { package = await Task.Run(() => catalog.ReadDocumentation(local), request.Token); }
                    catch (Exception error)
                    {
                        if (!ExpectedError(error)) throw;
                    }
                    if (active != request)
                        return;
                    if (package != null)
                    {
                        Render(description, FirstText(package.About, summary), UiLanguage.Text("Este mod no tiene descripción."));
                        if (!string.IsNullOrWhiteSpace(package.Changes))
                            Render(changes, package.Changes, null);
                    }
                }

                var entry = await GeodeDownloadIndex.ReadDetails(id, request.Token);
                if (active != request)
                    return;
                SetMetadata(entry);
                website.Visibility = Visibility.Visible;
                SetText("GeodeDetailsStatus", "");
                Render(description, FirstText(package == null ? null : package.About, FirstText(entry.About, summary)), UiLanguage.Text("Este mod no tiene descripción."));
                Render(changes, FirstText(package == null ? null : package.Changes, entry.Changes), UiLanguage.Text("Este mod no publicó un historial de cambios."));
            }
            catch (Exception error)
            {
                if (!ExpectedError(error)) throw;
                if (active == request)
                {
                    SetText("GeodeDetailsStatus", UiLanguage.Text("No se pudo cargar la ficha en línea."));
                    Render(changes, package == null ? null : package.Changes, UiLanguage.Text("Historial de cambios no disponible."));
                }
            }
            finally
            {
                if (active == request)
                    active = null;
                request.Dispose();
            }
        }

        private void SetMetadata(GeodeModDetails entry)
        {
            SetText("GeodeDetailsDownloads", entry.Downloads ?? "—");
            SetText("GeodeDetailsReleased", entry.Released ?? "—");
            SetText("GeodeDetailsUpdated", entry.Updated ?? "—");
            Find<ItemsControl>("GeodeDetailsTags").ItemsSource = entry.Tags;
            Find<StackPanel>("GeodeDetailsTagsGroup").Visibility = entry.Tags != null && entry.Tags.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Close(bool restoreFocus)
        {
            if (overlay.Visibility != Visibility.Visible)
                return;
            var request = active;
            active = null;
            if (request != null)
                request.Cancel();
            overlay.BeginAnimation(UIElement.OpacityProperty, null);
            overlay.Visibility = Visibility.Collapsed;
            BindingOperations.ClearBinding(icon, Image.SourceProperty);
            navigation.IsEnabled = true;
            if (restoreFocus && returnFocus != null && returnFocus.IsVisible && returnFocus.IsEnabled)
                returnFocus.Focus();
            returnFocus = null;
        }

        private void OpenWebsite(object sender, RoutedEventArgs args)
        {
            var address = website.Tag as Uri;
            if (address == null)
                return;
            try { using (Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })) { } }
            catch (Win32Exception) { SetText("GeodeDetailsStatus", UiLanguage.Text("No se pudo abrir Geode en el navegador.")); }
        }

        private static void Render(TextBlock block, string markdown, string empty)
        {
            block.Inlines.Clear();
            if (string.IsNullOrWhiteSpace(markdown))
            {
                block.Text = empty ?? "";
                return;
            }
            if (markdown.Length > DocumentLimit)
                markdown = markdown.Substring(0, DocumentLimit) + "\n…";

            bool code = false;
            bool firstLine = true;
            foreach (string line in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Trim().Split('\n'))
            {
                string text = line.TrimStart();
                if (text.StartsWith("```", StringComparison.Ordinal) || text.StartsWith("~~~", StringComparison.Ordinal))
                {
                    code = !code;
                    continue;
                }
                if (!firstLine)
                    block.Inlines.Add(new LineBreak());
                firstLine = false;
                if (code)
                {
                    block.Inlines.Add(new Run(line) { FontFamily = CodeFont, FontSize = 12, Foreground = Brushes.LightSkyBlue });
                    continue;
                }

                int heading = 0;
                while (heading < text.Length && heading < 6 && text[heading] == '#') heading++;
                if (heading > 0 && heading < text.Length && text[heading] == ' ')
                {
                    block.Inlines.Add(new Run(text.Substring(heading + 1).Trim()) { FontSize = heading == 1 ? 21 : 17, FontWeight = FontWeights.SemiBold });
                    continue;
                }
                if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal) || text.StartsWith("+ ", StringComparison.Ordinal))
                    text = "• " + text.Substring(2);
                AddInlineText(block, text);
            }
        }

        private static void AddInlineText(TextBlock block, string text)
        {
            int offset = 0;
            foreach (Match match in InlineMarkup.Matches(text))
            {
                block.Inlines.Add(new Run(text.Substring(offset, match.Index - offset)));
                if (match.Groups["code"].Success)
                    block.Inlines.Add(new Run(match.Groups["code"].Value) { FontFamily = CodeFont, Foreground = Brushes.LightSkyBlue });
                else if (match.Groups["bold"].Success)
                    block.Inlines.Add(new Run(match.Groups["bold"].Value) { FontWeight = FontWeights.Bold });
                else
                    block.Inlines.Add(new Run(match.Groups["label"].Value));
                offset = match.Index + match.Length;
            }
            block.Inlines.Add(new Run(text.Substring(offset)));
        }

        private static string FirstText(string preferred, string fallback)
        {
            return string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
        }

        private static bool ExpectedError(Exception error)
        {
            return error is HttpRequestException || error is IOException || error is InvalidDataException || error is InvalidOperationException ||
                error is OperationCanceledException || error is UnauthorizedAccessException || error is SecurityException || error is NotSupportedException;
        }

        private void SetText(string name, string value)
        {
            Find<TextBlock>(name).Text = value ?? "";
        }

        private T Find<T>(string name) where T : class
        {
            return (T)window.FindName(name);
        }
    }
}
