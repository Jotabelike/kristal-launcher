using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal sealed class ThemePanel
    {
        private const int DefaultOpacity = 38;
        private readonly Window window;
        private readonly AppearanceStore store;
        private readonly WindowBackdrop backdrop;
        private readonly Border wallpaper;
        private readonly Border shade;
        private readonly Border preview;
        private readonly Button choose;
        private readonly Button remove;
        private readonly Slider opacity;
        private readonly CheckBox liquidGlass;
        private readonly Slider blurStrength;
        private readonly TextBlock error;
        private readonly Brush emptyPreview;
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        private readonly Dictionary<string, object> originalResources = new Dictionary<string, object>();
        private readonly BlurEffect wallpaperBlur = new BlurEffect { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        private ThemePalette selected;
        private ThemePalette custom;
        private RadioButton customChoice;
        private bool importing;
        private bool closed;

        internal ThemePalette SelectedPalette { get { return selected; } }
        internal event Action<ThemePalette> PaletteChanged;

        internal ThemePanel(Window window) : this(window, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kristal Launcher", "appearance")) { }

        internal ThemePanel(Window window, string folder)
        {
            this.window = window;
            store = new AppearanceStore(folder);
            backdrop = new WindowBackdrop(window);
            wallpaper = Find<Border>("CustomWallpaper");
            shade = Find<Border>("WallpaperShade");
            preview = Find<Border>("WallpaperPreview");
            choose = Find<Button>("ChooseWallpaper");
            remove = Find<Button>("RemoveWallpaper");
            opacity = Find<Slider>("WallpaperOpacity");
            liquidGlass = Find<CheckBox>("LiquidGlassEnabled");
            blurStrength = Find<Slider>("BackgroundBlurStrength");
            error = Find<TextBlock>("AppearanceError");
            emptyPreview = preview.Background;

            string[] saved = new string[0];
            try { saved = store.ReadSettings(); }
            catch (IOException) { ShowError("No se pudieron leer tus preferencias de apariencia."); }
            catch (UnauthorizedAccessException) { ShowError("No se pudieron leer tus preferencias de apariencia."); }

            string id = saved.Length > 0 ? saved[0] : ThemePalette.DefaultId;
            Color customColor;
            if (saved.Length > 2 && ThemeColorPicker.TryParseHex(saved[2], out customColor))
                custom = ThemePalette.Custom(customColor);

            selected = (id == ThemePalette.CustomId ? custom : Array.Find(ThemePalette.All, palette => palette.Id == id)) ??
                Array.Find(ThemePalette.All, palette => palette.Id == ThemePalette.DefaultId);
            opacity.Value = ReadPercentage(saved, 1, DefaultOpacity);
            liquidGlass.IsChecked = ReadFlag(saved, 3, true);
            blurStrength.Value = ReadPercentage(saved, 4, 100);

            ApplyPalette();
            AddChoices();
            ConfigureGradientRow();
            new NavigationCapsule(Find<TabControl>("ThemeCategories"), matchHeaderHeight: true);
            new ThemeColorPicker(window, () => (custom ?? selected).BaseColor, ApplyCustomColor);
            SetWallpaper(null);
            try { SetWallpaper(store.ReadWallpaper()); }
            catch (Exception problem)
            {
                if (!ImageReadFailed(problem)) throw;
                ShowError("No se pudo cargar tu imagen de fondo guardada.");
            }

            choose.Click += ChooseWallpaper;
            remove.Click += RemoveWallpaper;
            opacity.ValueChanged += delegate
            {
                UpdateWallpaperOpacity();
                ScheduleSave();
            };
            liquidGlass.Checked += delegate { UpdateEffects(); ScheduleSave(); };
            liquidGlass.Unchecked += delegate { UpdateEffects(); ScheduleSave(); };
            blurStrength.ValueChanged += delegate { UpdateEffects(); ScheduleSave(); };
            UpdateEffects();
            saveTimer.Tick += delegate { SaveSettings(); };
            window.Closed += delegate
            {
                closed = true;
                if (saveTimer.IsEnabled)
                    SaveSettings();
            };
        }

        private void AddChoices()
        {
            var solids = Find<Panel>("SolidThemes");
            var gradients = Find<Panel>("GradientThemes");
            foreach (ThemePalette palette in ThemePalette.All)
                AddChoice(palette, palette.IsGradient ? gradients : solids);

            if (custom != null)
                customChoice = AddChoice(custom, solids);
        }

        private RadioButton AddChoice(ThemePalette palette, Panel list)
        {
            var choice = new RadioButton
            {
                Content = palette,
                GroupName = "KristalTheme",
                Style = (Style)window.FindResource(palette.IsGradient ? "ThemeChoice" : "SolidThemeChoice"),
                IsChecked = palette == selected
            };
            AutomationProperties.SetName(choice, palette.Name);
            choice.Checked += delegate { SelectPalette((ThemePalette)choice.Content); };
            if (palette.IsGradient)
            {
                choice.MouseEnter += delegate { LiftGradient(choice, -2); };
                choice.MouseLeave += delegate { LiftGradient(choice, 0); };
            }
            list.Children.Add(choice);
            return choice;
        }

        private static void LiftGradient(RadioButton choice, double target)
        {
            if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
                return;

            var card = choice.Template.FindName("Surface", choice) as Border;
            if (card == null)
                return;

            var lift = card.RenderTransform as TranslateTransform;
            if (lift == null)
            {
                lift = new TranslateTransform();
                card.RenderTransform = lift;
            }

            double from = lift.Y;
            lift.Y = target;
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }

        private void ApplyCustomColor(Color color)
        {
            custom = ThemePalette.Custom(color);
            if (customChoice == null)
                customChoice = AddChoice(custom, Find<Panel>("SolidThemes"));
            else
                customChoice.Content = custom;

            if (customChoice.IsChecked == true)
                SelectPalette(custom);
            else
                customChoice.IsChecked = true;
        }

        private void ConfigureGradientRow()
        {
            var row = Find<ScrollViewer>("GradientScroll");
            var page = Find<ScrollViewer>("ThemesScroll");
            var previous = Find<Button>("PreviousGradient");
            var next = Find<Button>("NextGradient");
            row.ScrollChanged += delegate
            {
                previous.IsEnabled = row.HorizontalOffset > 0.5;
                next.IsEnabled = row.HorizontalOffset < row.ScrollableWidth - 0.5;
            };
            previous.Click += delegate { row.ScrollToHorizontalOffset(row.HorizontalOffset - row.ViewportWidth * 0.72); };
            next.Click += delegate { row.ScrollToHorizontalOffset(row.HorizontalOffset + row.ViewportWidth * 0.72); };

            double initialOffset = 0;
            new HorizontalDrag(row, () => row.ScrollableWidth > 0,
                () => initialOffset = row.HorizontalOffset,
                distance => row.ScrollToHorizontalOffset(initialOffset - distance));

            row.PreviewMouseWheel += delegate (object sender, MouseWheelEventArgs args)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                    row.ScrollToHorizontalOffset(row.HorizontalOffset - args.Delta);
                else
                    page.RaiseEvent(new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta) { RoutedEvent = Mouse.MouseWheelEvent });
                args.Handled = true;
            };
        }

        private void SelectPalette(ThemePalette palette)
        {
            selected = palette;
            ApplyPalette();
            var changed = PaletteChanged;
            if (changed != null)
                changed(selected);
            SaveSettings();
        }

        private void ApplyPalette()
        {
            if (selected.Id == ThemePalette.DefaultId)
            {
                foreach (var item in originalResources)
                    window.Resources[item.Key] = item.Value;
                return;
            }

            foreach (var item in selected.CreateResources())
            {
                if (!originalResources.ContainsKey(item.Key))
                    originalResources.Add(item.Key, window.Resources[item.Key]);
                window.Resources[item.Key] = item.Value;
            }
        }

        private async void ChooseWallpaper(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Elegir imagen de fondo",
                Filter = "Imágenes (PNG, JPG, BMP)|*.png;*.jpg;*.jpeg;*.bmp",
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(window) == true)
                await ImportWallpaper(dialog.FileName);
        }

        private async Task ImportWallpaper(string path)
        {
            importing = true;
            UpdateWallpaperControls();
            ShowError(null);
            try
            {
                BitmapSource image = await Task.Run(() => store.ImportWallpaper(path));
                if (!closed)
                    SetWallpaper(image);
            }
            catch (Exception problem)
            {
                if (!ImageReadFailed(problem)) throw;
                if (!closed)
                    ShowError("No se pudo cargar o guardar la imagen de fondo.");
            }
            finally
            {
                importing = false;
                if (!closed)
                    UpdateWallpaperControls();
            }
        }

        private void RemoveWallpaper(object sender, RoutedEventArgs args)
        {
            try
            {
                store.RemoveWallpaper();
                SetWallpaper(null);
                ShowError(null);
            }
            catch (IOException) { ShowError("No se pudo quitar la imagen de fondo."); }
            catch (UnauthorizedAccessException) { ShowError("No se pudo quitar la imagen de fondo."); }
        }

        private void SetWallpaper(BitmapSource image)
        {
            wallpaper.Background = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            preview.Background = wallpaper.Background ?? emptyPreview;
            Find<FrameworkElement>("WallpaperPreviewIcon").Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("WallpaperStatus").Text = image == null ? "Sin imagen" : "Imagen personalizada";
            UpdateWallpaperControls();
            UpdateWallpaperOpacity();
            UpdateWallpaperBlur();
        }

        private void UpdateWallpaperControls()
        {
            choose.IsEnabled = !importing;
            remove.IsEnabled = !importing && wallpaper.Background != null;
            opacity.IsEnabled = wallpaper.Background != null;
        }

        private void UpdateWallpaperOpacity()
        {
            wallpaper.Opacity = wallpaper.Background == null ? 0 : opacity.Value / 100;
            shade.Opacity = wallpaper.Opacity;
        }

        private void UpdateEffects()
        {
            bool glassEnabled = liquidGlass.IsChecked == true;
            blurStrength.IsEnabled = glassEnabled;
            backdrop.Update(glassEnabled, (int)blurStrength.Value);
            UpdateWallpaperBlur();
        }

        private void UpdateWallpaperBlur()
        {
            bool blur = liquidGlass.IsChecked == true && blurStrength.Value > 0 && wallpaper.Background != null && !SystemParameters.HighContrast;
            if (blur)
                wallpaperBlur.Radius = blurStrength.Value * 0.30;
            wallpaper.Effect = blur ? wallpaperBlur : null;
        }

        private void ScheduleSave()
        {
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void SaveSettings()
        {
            saveTimer.Stop();
            try
            {
                string customColor = custom == null ? null : ThemeColorPicker.FormatHex(custom.BaseColor);
                store.SaveSettings(selected.Id, (int)opacity.Value, customColor, liquidGlass.IsChecked == true, (int)blurStrength.Value);
            }
            catch (IOException) { ShowError("No se pudieron guardar tus preferencias de apariencia."); }
            catch (UnauthorizedAccessException) { ShowError("No se pudieron guardar tus preferencias de apariencia."); }
        }

        private static int ReadPercentage(string[] settings, int index, int fallback)
        {
            int percentage;
            return settings.Length > index && int.TryParse(settings[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out percentage)
                && percentage >= 0 && percentage <= 100 ? percentage : fallback;
        }

        private static bool ReadFlag(string[] settings, int index, bool fallback)
        {
            bool value;
            return settings.Length > index && bool.TryParse(settings[index], out value) ? value : fallback;
        }

        private void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private static bool ImageReadFailed(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is FormatException ||
                error is NotSupportedException || error is ArgumentException || error is COMException;
        }

        private T Find<T>(string name) where T : class
        {
            return (T)window.FindName(name);
        }
    }
}
