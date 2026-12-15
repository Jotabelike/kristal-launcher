using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal sealed class LaunchSettings
    {
        internal const string RegistryPath = @"Software\Kristal Launcher";
        private const string RegistryValue = "GameLaunchProfile";
        private const string ButtonSoundValue = "ButtonSoundEnabled";
        private const string Local = "local";
        private const string Steam = "steam";

        private readonly Func<string> findSteam;
        private readonly Window window;
        private readonly RadioButton steamOption;
        private readonly RadioButton localOption;
        private readonly TextBlock location;
        private readonly TextBlock error;
        private volatile string activeLocal;
        private string savedLocal;
        private bool updating;

        internal string LocalExecutable { get { return activeLocal; } }
        internal event Action ProfileChanged;

        internal LaunchSettings(Window window, Func<string> findSteam)
        {
            this.window = window;
            this.findSteam = findSteam;
            steamOption = (RadioButton)window.FindName("SteamLaunchProfile");
            localOption = (RadioButton)window.FindName("LocalLaunchProfile");
            location = (TextBlock)window.FindName("LocalGamePath");
            error = (TextBlock)window.FindName("LaunchSettingsError");

            ReadProfile();
            UpdateControls();
            steamOption.Checked += delegate { if (!updating) SaveProfile(savedLocal, false); };
            localOption.Checked += delegate { if (!updating) SaveProfile(savedLocal, true); };
            ((Button)window.FindName("ChooseGameExecutable")).Click += delegate { ChooseExecutable(); };
            ConfigureButtonSound();
            ConfigureLanguage();
        }

        internal string FindGameDirectory()
        {
            string local = LocalExecutable;
            if (local != null)
                return File.Exists(local) ? Path.GetDirectoryName(local) : null;

            return Installation.FindGameDirectory(findSteam());
        }

        private void ChooseExecutable()
        {
            var picker = new OpenFileDialog
            {
                Title = UiLanguage.Text("Seleccionar GeometryDash.exe"),
                Filter = "Geometry Dash (GeometryDash.exe)|GeometryDash.exe",
                CheckFileExists = true,
                FileName = Installation.GameExecutableName
            };
            string initialDirectory = savedLocal == null ? FindGameDirectory() : Path.GetDirectoryName(savedLocal);
            if (Directory.Exists(initialDirectory))
                picker.InitialDirectory = initialDirectory;

            if (picker.ShowDialog(window) != true)
                return;

            if (!IsGamePath(picker.FileName) || !File.Exists(picker.FileName))
            {
                ShowError(UiLanguage.Text("Selecciona el archivo GeometryDash.exe de tu instalación."));
                return;
            }

            SaveProfile(picker.FileName, true);
        }

        private void ConfigureButtonSound()
        {
            var option = (CheckBox)window.FindName("ButtonSoundEnabled");
            var status = (TextBlock)window.FindName("ButtonSoundStatus");
            option.IsEnabled = ButtonPressSound.IsAvailable;
            if (!option.IsEnabled)
            {
                status.Text = UiLanguage.Text("Esta compilación no incluye el archivo de sonido.");
                status.Visibility = Visibility.Visible;
                return;
            }

            bool enabled = true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                    enabled = key == null || !Equals(key.GetValue(ButtonSoundValue), 0);
            }
            catch (Exception problem)
            {
                if (!IsSettingsError(problem)) throw;
                status.Text = UiLanguage.Text("No se pudo leer la preferencia de sonido guardada.");
                status.Visibility = Visibility.Visible;
            }

            option.IsChecked = enabled;
            ButtonPressSound.SetEnabled(enabled);
            RoutedEventHandler change = delegate
            {
                bool playSound = option.IsChecked == true;
                ButtonPressSound.SetEnabled(playSound);
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                        key.SetValue(ButtonSoundValue, playSound ? 1 : 0, RegistryValueKind.DWord);
                    status.Visibility = Visibility.Collapsed;
                }
                catch (Exception problem)
                {
                    if (!IsSettingsError(problem)) throw;
                    status.Text = UiLanguage.Text("La preferencia de sonido se aplicó solo en esta sesión.");
                    status.Visibility = Visibility.Visible;
                }
            };
            option.Checked += change;
            option.Unchecked += change;
        }

        private void ConfigureLanguage()
        {
            var spanish = (RadioButton)window.FindName("SpanishLanguage");
            var english = (RadioButton)window.FindName("EnglishLanguage");
            var status = (TextBlock)window.FindName("LanguageStatus");
            string saved = UiLanguage.ReadPreference();
            spanish.IsChecked = saved == UiLanguage.Spanish;
            english.IsChecked = saved == UiLanguage.English;
            Action<string> presentStatus = language =>
            {
                status.Text = UiLanguage.Text("Vuelve a abrir Kristal para aplicar el idioma.");
                status.Visibility = language == UiLanguage.Current ? Visibility.Collapsed : Visibility.Visible;
            };
            presentStatus(saved);

            bool restoring = false;
            RoutedEventHandler change = delegate
            {
                if (restoring)
                    return;

                string desired = english.IsChecked == true ? UiLanguage.English : UiLanguage.Spanish;
                try
                {
                    UiLanguage.SavePreference(desired);
                    saved = desired;
                    presentStatus(saved);
                }
                catch (Exception error)
                {
                    if (!IsSettingsError(error)) throw;
                    restoring = true;
                    spanish.IsChecked = saved == UiLanguage.Spanish;
                    english.IsChecked = saved == UiLanguage.English;
                    restoring = false;
                    status.Text = UiLanguage.Text("No se pudo guardar el idioma.");
                    status.Visibility = Visibility.Visible;
                }
            };
            spanish.Checked += change;
            english.Checked += change;
        }

        private void ReadProfile()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                {
                    var profile = key == null ? null : key.GetValue(RegistryValue) as string[];
                    if (profile == null || profile.Length != 2 || !IsGamePath(profile[1]))
                        return;

                    savedLocal = profile[1];
                    activeLocal = profile[0] == Local ? savedLocal : null;
                }
            }
            catch (Exception problem)
            {
                if (!IsSettingsError(problem)) throw;
                ShowError(UiLanguage.Text("No se pudo leer el perfil de inicio guardado."));
            }
        }

        private void SaveProfile(string localPath, bool useLocal)
        {
            string previous = activeLocal;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                    key.SetValue(RegistryValue, new[] { useLocal ? Local : Steam, localPath ?? string.Empty }, RegistryValueKind.MultiString);

                savedLocal = localPath;
                activeLocal = useLocal ? localPath : null;
                ShowError(string.Empty);
            }
            catch (Exception problem)
            {
                if (!IsSettingsError(problem)) throw;
                ShowError(UiLanguage.Text("No se pudo guardar el perfil de inicio."));
            }

            UpdateControls();
            var changed = ProfileChanged;
            if (changed != null && !string.Equals(previous, activeLocal, StringComparison.OrdinalIgnoreCase))
                changed();
        }

        private void UpdateControls()
        {
            updating = true;
            steamOption.IsChecked = activeLocal == null;
            localOption.IsChecked = activeLocal != null;
            localOption.IsEnabled = savedLocal != null;
            location.Text = savedLocal ?? string.Empty;
            location.Visibility = savedLocal == null ? Visibility.Collapsed : Visibility.Visible;
            updating = false;
        }

        private void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static bool IsGamePath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(path) &&
                string.Equals(Path.GetFileName(path), Installation.GameExecutableName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSettingsError(Exception problem)
        {
            return problem is IOException || problem is UnauthorizedAccessException || problem is SecurityException;
        }
    }
}
