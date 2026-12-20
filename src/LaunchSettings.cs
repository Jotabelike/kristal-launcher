using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private const string ProfilesValue = "NamedGameProfiles";
        private const string ButtonSoundValue = "ButtonSoundEnabled";
        private const string Local = "local";
        private const string Steam = "steam";

        private readonly Func<string> findSteam;
        private readonly Window window;
        private readonly RadioButton steamOption;
        private readonly RadioButton localOption;
        private readonly TextBlock location;
        private readonly TextBlock error;
        private readonly ComboBox profileList;
        private readonly TextBox profileName;
        private readonly CheckBox safeMode;
        private GameProfiles profiles;
        private GameLaunchProfile activeProfile;
        private volatile string activeLocal;
        private string savedLocal;
        private bool updating;
        private bool profilesUnreadable;

        internal string LocalExecutable { get { return activeLocal; } }
        internal bool SafeMode { get { return activeProfile != null && activeProfile.SafeMode; } }
        internal string ProfileName { get { return activeProfile == null ? "" : activeProfile.Name; } }
        internal Func<bool> CanChangeProfile { get; set; }
        internal event Action ProfileChanged;

        internal LaunchSettings(Window window, Func<string> findSteam)
        {
            this.window = window;
            this.findSteam = findSteam;
            steamOption = (RadioButton)window.FindName("SteamLaunchProfile");
            localOption = (RadioButton)window.FindName("LocalLaunchProfile");
            location = (TextBlock)window.FindName("LocalGamePath");
            error = (TextBlock)window.FindName("LaunchSettingsError");
            profileList = (ComboBox)window.FindName("GameProfileList");
            profileName = (TextBox)window.FindName("GameProfileName");
            safeMode = (CheckBox)window.FindName("SafeModeLaunch");

            ReadProfile();
            UpdateControls();
            steamOption.Checked += delegate { if (!updating) SaveProfile(savedLocal, false); };
            localOption.Checked += delegate { if (!updating) SaveProfile(savedLocal, true); };
            ((Button)window.FindName("ChooseGameExecutable")).Click += delegate { ChooseExecutable(); };
            profileList.SelectionChanged += delegate
            {
                if (!updating && profileList.SelectedItem is GameLaunchProfile)
                    SwitchProfile((GameLaunchProfile)profileList.SelectedItem);
            };
            ((Button)window.FindName("AddGameProfile")).Click += delegate { CreateProfile(); };
            ((Button)window.FindName("RenameGameProfile")).Click += delegate { RenameProfile(); };
            ((Button)window.FindName("RemoveGameProfile")).Click += delegate { RemoveProfile(); };
            safeMode.Checked += delegate { if (!updating) SaveSafeMode(true); };
            safeMode.Unchecked += delegate { if (!updating) SaveSafeMode(false); };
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

        private string GameDirectory(GameLaunchProfile profile)
        {
            return profile.UseLocal ? (File.Exists(profile.LocalPath) ? Path.GetDirectoryName(profile.LocalPath) : null) :
                Installation.FindGameDirectory(findSteam());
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
                profiles = GameProfiles.Load(GameProfiles.StoragePath);
                if (profiles == null)
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                    {
                        string stored = key == null ? null : key.GetValue(ProfilesValue) as string;
                        if (!string.IsNullOrEmpty(stored)) profiles = GameProfiles.Parse(stored);
                        else
                        {
                            var profile = key == null ? null : key.GetValue(RegistryValue) as string[];
                            if (profile != null && profile.Length == 2 && IsGamePath(profile[1]))
                                profiles = GameProfiles.Initial(profile[1], profile[0] == Local);
                        }
                    }
                }
            }
            catch (Exception problem)
            {
                if (!ProfileError(problem)) throw;
                profilesUnreadable = true;
                ShowError(UiLanguage.Text("No se pudo leer el perfil de inicio guardado."));
            }
            if (profiles == null) profiles = GameProfiles.Initial(null, false);
            activeProfile = profiles.Items.First(item => item.Id == profiles.ActiveId);
            ReadActive();
            try { EnsureProfileReady(); }
            catch (Exception problem) { if (!ProfileError(problem)) throw; ShowError(problem.Message); }
        }

        private void SaveProfile(string localPath, bool useLocal)
        {
            string previous = activeLocal;
            string previousPath = activeProfile.LocalPath;
            bool previousMode = activeProfile.UseLocal;
            var previousStates = activeProfile.ModStates;
            var previousSettings = activeProfile.ModSettings;
            var previousTextures = activeProfile.TexturePacks;
            try
            {
                RequireProfileIdle();
                activeProfile.LocalPath = localPath;
                activeProfile.UseLocal = useLocal;
                activeProfile.ModStates = GameProfiles.ReadModStates(GameDirectory(activeProfile));
                activeProfile.ModSettings = GameProfiles.ReadModSettings(activeProfile.ModStates);
                activeProfile.TexturePacks = ReadTextureSelection(activeProfile.ModStates, GameDirectory(activeProfile));
                PersistProfiles();
                ReadActive();
                ShowError(string.Empty);
            }
            catch (Exception problem)
            {
                activeProfile.LocalPath = previousPath;
                activeProfile.UseLocal = previousMode;
                activeProfile.ModStates = previousStates;
                activeProfile.ModSettings = previousSettings;
                activeProfile.TexturePacks = previousTextures;
                if (!ProfileError(problem)) throw;
                ShowError(problem.Message);
            }

            UpdateControls();
            var changed = ProfileChanged;
            if (changed != null && !string.Equals(previous, activeLocal, StringComparison.OrdinalIgnoreCase))
                changed();
        }

        private void ReadActive()
        {
            savedLocal = activeProfile.LocalPath;
            activeLocal = activeProfile.UseLocal ? savedLocal : null;
        }

        private void RequireProfileIdle()
        {
            if (CanChangeProfile != null && !CanChangeProfile())
                throw new InvalidOperationException(UiLanguage.Text("Termina las operaciones activas antes de cambiar de perfil."));
            Installation.RequireGameClosed();
            EnsureProfileReady();
        }

        private void PersistProfiles()
        {
            if (profilesUnreadable) throw new InvalidOperationException(UiLanguage.Text("No se pudieron leer los perfiles de juego."));
            profiles.Save(GameProfiles.StoragePath);
        }

        internal void EnsureProfileReady()
        {
            if (profilesUnreadable) return;
            var pending = profiles.Pending;
            if (pending == null) return;
            Installation.RequireGameClosed();
            if (pending.States != null && pending.States.Count != 0)
                GeodeSaveData.SetEnabledStates(GeodeSaveData.DefaultPath(), pending.States);
            if (pending.Settings != null)
            {
                var ids = pending.Settings.Keys.ToDictionary(id => id, id => true);
                GameProfiles.ApplyModSettings(GameProfiles.ReadModSettings(ids), pending.Settings);
            }
            if (pending.TexturePacks != null) TexturePackLibrary.SaveSelection(pending.TexturePacks);
            profiles.Pending = null;
            try { PersistProfiles(); }
            catch { profiles.Pending = pending; throw; }
        }

        private bool SwitchProfile(GameLaunchProfile next)
        {
            if (next == activeProfile) return true;
            var previous = activeProfile;
            var previousStates = previous.ModStates;
            var previousSettings = previous.ModSettings;
            var previousTextures = previous.TexturePacks;
            var nextStates = next.ModStates;
            var nextSettings = next.ModSettings;
            var nextTextures = next.TexturePacks;
            PendingProfileSwitch journal = null;
            bool prepared = false;
            try
            {
                RequireProfileIdle();
                var outgoing = GameProfiles.ReadModStates(GameDirectory(previous));
                if (outgoing != null)
                {
                    previous.ModStates = outgoing;
                    previous.ModSettings = GameProfiles.ReadModSettings(outgoing);
                    previous.TexturePacks = ReadTextureSelection(outgoing, GameDirectory(previous));
                }
                var live = GameProfiles.ReadModStates(GameDirectory(next));
                var liveSettings = GameProfiles.ReadModSettings(live);
                var liveTextures = live != null && live.ContainsKey(TexturePackLibrary.LoaderId) ? TexturePackLibrary.ReadSelection() : null;
                profiles.Pending = new PendingProfileSwitch { States = live, Settings = liveSettings, TexturePacks = liveTextures };
                prepared = true;
                PersistProfiles();
                journal = profiles.Pending;
                GameProfiles.ApplyModStates(live, next.ModStates);
                GameProfiles.ApplyModSettings(liveSettings, next.ModSettings);
                if (liveTextures != null)
                {
                    var selection = TexturePackLibrary.SelectionFor(GameDirectory(next), next.TexturePacks ?? liveTextures);
                    if (!selection.SequenceEqual(liveTextures)) TexturePackLibrary.SaveSelection(selection);
                    next.TexturePacks = selection;
                }
                if (next.ModStates == null) next.ModStates = live;
                if (next.ModSettings == null) next.ModSettings = liveSettings;
                profiles.ActiveId = next.Id;
                profiles.Pending = null;
                PersistProfiles();
            }
            catch (Exception error)
            {
                profiles.ActiveId = previous.Id;
                next.ModStates = nextStates;
                next.ModSettings = nextSettings;
                next.TexturePacks = nextTextures;
                if (journal != null)
                {
                    profiles.Pending = journal;
                    try { EnsureProfileReady(); }
                    catch (Exception restore) { if (!ProfileError(restore)) throw; LauncherLog.Error("Profile rollback", restore); }
                }
                else
                {
                    if (prepared) profiles.Pending = null;
                    previous.ModStates = previousStates;
                    previous.ModSettings = previousSettings;
                    previous.TexturePacks = previousTextures;
                }
                if (!ProfileError(error)) throw;
                ShowError(error.Message);
                UpdateControls();
                return false;
            }
            activeProfile = next;
            ReadActive();
            ShowError("");
            UpdateControls();
            NotifyProfile();
            return true;
        }

        private static List<string> ReadTextureSelection(Dictionary<string, bool> mods, string game)
        {
            return mods != null && mods.ContainsKey(TexturePackLibrary.LoaderId) ?
                TexturePackLibrary.SelectionFor(game, TexturePackLibrary.ReadSelection()) : null;
        }

        private string ValidProfileName()
        {
            string name = profileName.Text.Trim();
            if (!GameProfiles.ValidName(name)) throw new InvalidOperationException(UiLanguage.Text("Escribe un nombre de perfil de hasta 48 caracteres."));
            if (profiles.Items.Any(item => item != activeProfile && string.Equals(item.Name, name, StringComparison.CurrentCultureIgnoreCase)))
                throw new InvalidOperationException(UiLanguage.Text("Ya existe un perfil con ese nombre."));
            return name;
        }

        private void CreateProfile()
        {
            try
            {
                RequireProfileIdle();
                string name = ValidProfileName();
                if (profiles.Items.Count >= 64 || string.Equals(name, activeProfile.Name, StringComparison.CurrentCultureIgnoreCase))
                    throw new InvalidOperationException(UiLanguage.Text("Elige un nombre distinto para el nuevo perfil."));
                var profile = new GameLaunchProfile
                {
                    Id = Guid.NewGuid().ToString("N"), Name = name, LocalPath = activeProfile.LocalPath, UseLocal = activeProfile.UseLocal,
                    SafeMode = activeProfile.SafeMode
                };
                profiles.Items.Add(profile);
                if (!SwitchProfile(profile))
                {
                    profiles.Items.Remove(profile);
                    if (profiles.Pending == null) PersistProfiles();
                    UpdateControls();
                }
            }
            catch (Exception error) { if (!ProfileError(error)) throw; ShowError(error.Message); }
        }

        private void RenameProfile()
        {
            string previous = activeProfile.Name;
            try
            {
                activeProfile.Name = ValidProfileName();
                PersistProfiles();
                ShowError("");
                UpdateControls();
                NotifyProfile();
            }
            catch (Exception error) { activeProfile.Name = previous; if (!ProfileError(error)) throw; ShowError(error.Message); }
        }

        private void RemoveProfile()
        {
            if (profiles.Items.Count <= 1) return;
            var removed = activeProfile;
            if (MessageBox.Show(window, UiLanguage.Text("¿Eliminar este perfil de inicio? Sus archivos del juego se conservarán."),
                TaskbarIdentity.DisplayName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!SwitchProfile(profiles.Items.First(profile => profile != removed))) return;
            profiles.Items.Remove(removed);
            try { PersistProfiles(); ShowError(""); }
            catch (Exception error) { profiles.Items.Add(removed); if (!ProfileError(error)) throw; ShowError(error.Message); }
            UpdateControls();
        }

        private void SaveSafeMode(bool enabled)
        {
            bool previous = activeProfile.SafeMode;
            try
            {
                RequireProfileIdle();
                activeProfile.SafeMode = enabled;
                PersistProfiles();
                ShowError("");
                NotifyProfile();
            }
            catch (Exception error)
            {
                activeProfile.SafeMode = previous;
                if (!ProfileError(error)) throw;
                ShowError(error.Message);
                UpdateControls();
            }
        }

        private void NotifyProfile()
        {
            var changed = ProfileChanged;
            if (changed != null) changed();
        }

        private void UpdateControls()
        {
            updating = true;
            steamOption.IsChecked = activeLocal == null;
            localOption.IsChecked = activeLocal != null;
            localOption.IsEnabled = savedLocal != null;
            location.Text = savedLocal ?? string.Empty;
            location.Visibility = savedLocal == null ? Visibility.Collapsed : Visibility.Visible;
            profileList.ItemsSource = null;
            profileList.ItemsSource = profiles.Items;
            profileList.SelectedItem = activeProfile;
            profileName.Text = activeProfile.Name;
            safeMode.IsChecked = activeProfile.SafeMode;
            ((Button)window.FindName("RemoveGameProfile")).IsEnabled = profiles.Items.Count > 1;
            updating = false;
        }

        private void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        internal static bool IsGamePath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(path) &&
                string.Equals(Path.GetFileName(path), Installation.GameExecutableName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSettingsError(Exception problem)
        {
            return problem is IOException || problem is UnauthorizedAccessException || problem is SecurityException;
        }

        private static bool ProfileError(Exception problem)
        {
            return IsSettingsError(problem) || problem is ArgumentException || problem is InvalidOperationException ||
                problem is InvalidDataException || problem is System.ComponentModel.Win32Exception;
        }
    }
}
