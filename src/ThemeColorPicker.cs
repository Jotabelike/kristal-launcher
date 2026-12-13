using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KristalLauncher
{
    internal sealed class ThemeColorPicker
    {
        private readonly FrameworkElement editor;
        private readonly Button open;
        private readonly Button apply;
        private readonly TextBox hex;
        private readonly Slider red;
        private readonly Slider green;
        private readonly Slider blue;
        private readonly SolidColorBrush preview = new SolidColorBrush();
        private bool updating;

        internal ThemeColorPicker(Window window, Func<Color> initialColor, Action<Color> selected)
        {
            editor = (FrameworkElement)window.FindName("CustomThemeEditor");
            open = (Button)window.FindName("ChooseCustomTheme");
            apply = (Button)window.FindName("ApplyCustomTheme");
            hex = (TextBox)window.FindName("CustomThemeHex");
            red = (Slider)window.FindName("CustomThemeRed");
            green = (Slider)window.FindName("CustomThemeGreen");
            blue = (Slider)window.FindName("CustomThemeBlue");
            ((Border)window.FindName("CustomThemePreview")).Background = preview;

            open.Click += delegate
            {
                editor.Visibility = Visibility.Visible;
                Display(initialColor(), true);
                hex.Focus();
                hex.SelectAll();
            };

            red.ValueChanged += ReadSliders;
            green.ValueChanged += ReadSliders;
            blue.ValueChanged += ReadSliders;
            hex.TextChanged += delegate
            {
                if (updating)
                    return;

                Color color;
                if (TryParseHex(hex.Text, out color))
                    Display(color, false);
                else
                    apply.IsEnabled = false;
            };

            Action confirm = delegate
            {
                if (!apply.IsEnabled)
                    return;

                selected(preview.Color);
                Close();
            };
            apply.Click += delegate { confirm(); };
            ((Button)window.FindName("CancelCustomTheme")).Click += delegate { Close(); };
            editor.PreviewKeyDown += delegate (object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Escape)
                    Close();
                else if (args.Key == Key.Enter && hex.IsKeyboardFocused)
                    confirm();
                else
                    return;

                args.Handled = true;
            };
        }

        private void ReadSliders(object sender, RoutedPropertyChangedEventArgs<double> args)
        {
            if (!updating)
                Display(Color.FromRgb((byte)red.Value, (byte)green.Value, (byte)blue.Value), true);
        }

        private void Display(Color color, bool updateHex)
        {
            updating = true;
            red.Value = color.R;
            green.Value = color.G;
            blue.Value = color.B;
            if (updateHex)
                hex.Text = FormatHex(color);
            preview.Color = color;
            apply.IsEnabled = true;
            updating = false;
        }

        private void Close()
        {
            editor.Visibility = Visibility.Collapsed;
            open.Focus();
        }

        internal static string FormatHex(Color color)
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);
        }

        internal static bool TryParseHex(string text, out Color color)
        {
            color = default(Color);
            string hexText = text.Trim();
            if (hexText.StartsWith("#", StringComparison.Ordinal))
                hexText = hexText.Substring(1);

            int rgb;
            if (hexText.Length != 6 || !int.TryParse(hexText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb))
                return false;

            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
    }
}
