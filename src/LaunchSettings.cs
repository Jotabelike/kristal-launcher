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
        private const string RegistryPath = @"Software\Kristal Launcher";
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
                Title = "Seleccionar GeometryDash.exe",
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
                ShowError("Selecciona el archivo GeometryDash.exe de tu instalación.");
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
                status.Text = "Esta compilación no incluye el archivo de sonido.";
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
                status.Text = "No se pudo leer la preferencia de sonido guardada.";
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
                    status.Text = "La preferencia de sonido se aplicó solo en esta sesión.";
                    status.Visibility = Visibility.Visible;
                }
            };
            option.Checked += change;
            option.Unchecked += change;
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
                ShowError("No se pudo leer el perfil de inicio guardado.");
            }
        }

        private void SaveProfile(string localPath, bool useLocal)
        {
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
                ShowError("No se pudo guardar el perfil de inicio.");
            }

            UpdateControls();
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

        private static bool IsSettingsError(Exception problem)
        {
            return problem is IOException || problem is UnauthorizedAccessException || problem is SecurityException;
        }
    }
}
