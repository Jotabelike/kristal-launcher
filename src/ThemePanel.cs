using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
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
        private readonly Border wallpaper;
        private readonly Border shade;
        private readonly Border preview;
        private readonly Button choose;
        private readonly Button remove;
        private readonly Slider opacity;
        private readonly TextBlock error;
        private readonly Brush emptyPreview;
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        private readonly Dictionary<string, object> originalResources = new Dictionary<string, object>();
        private ThemePalette selected;
        private bool importing;
        private bool closed;

        internal ThemePanel(Window window) : this(window, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kristal Launcher", "appearance")) { }

        internal ThemePanel(Window window, string folder)
        {
            this.window = window;
            store = new AppearanceStore(folder);
            wallpaper = Find<Border>("CustomWallpaper");
            shade = Find<Border>("WallpaperShade");
            preview = Find<Border>("WallpaperPreview");
            choose = Find<Button>("ChooseWallpaper");
            remove = Find<Button>("RemoveWallpaper");
            opacity = Find<Slider>("WallpaperOpacity");
            error = Find<TextBlock>("AppearanceError");
            emptyPreview = preview.Background;

            string[] saved = new string[0];
            try { saved = store.ReadSettings(); }
            catch (IOException) { ShowError("No se pudieron leer tus preferencias de apariencia."); }
            catch (UnauthorizedAccessException) { ShowError("No se pudieron leer tus preferencias de apariencia."); }

            string id = saved.Length > 0 ? saved[0] : ThemePalette.DefaultId;
            selected = Array.Find(ThemePalette.All, palette => palette.Id == id) ??
                Array.Find(ThemePalette.All, palette => palette.Id == ThemePalette.DefaultId);
            int savedOpacity;
            opacity.Value = saved.Length > 1 && int.TryParse(saved[1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out savedOpacity) && savedOpacity >= 0 && savedOpacity <= 100
                ? savedOpacity : DefaultOpacity;

            ApplyPalette();
            AddChoices();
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
                saveTimer.Stop();
                saveTimer.Start();
            };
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
            var solids = Find<WrapPanel>("SolidThemes");
            var gradients = Find<WrapPanel>("GradientThemes");
            var style = (Style)window.FindResource("ThemeChoice");
            foreach (ThemePalette palette in ThemePalette.All)
            {
                var choice = new RadioButton
                {
                    Content = palette,
                    GroupName = "KristalTheme",
                    Style = style,
                    IsChecked = palette == selected
                };
                AutomationProperties.SetName(choice, palette.Name);
                choice.Checked += SelectPalette;
                (palette.IsGradient ? gradients : solids).Children.Add(choice);
            }
        }

        private void SelectPalette(object sender, RoutedEventArgs args)
        {
            selected = (ThemePalette)((RadioButton)sender).Content;
            ApplyPalette();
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

        private void SaveSettings()
        {
            saveTimer.Stop();
            try { store.SaveSettings(selected.Id, (int)opacity.Value); }
            catch (IOException) { ShowError("No se pudieron guardar tus preferencias de apariencia."); }
            catch (UnauthorizedAccessException) { ShowError("No se pudieron guardar tus preferencias de apariencia."); }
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
