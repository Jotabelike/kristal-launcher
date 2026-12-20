using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal sealed class BackupPanel
    {
        private readonly Window window;
        private readonly GameBackups store;
        private readonly Func<bool> canChange;
        private readonly CheckBox automatic;
        private readonly Button create, restore;
        private readonly ComboBox snapshots;
        private readonly TextBlock status;
        private readonly TabControl navigation;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool closed;
        internal bool IsBusy { get; private set; }
        internal bool IsRestoring { get; private set; }
        internal bool Automatic { get { return automatic.IsChecked == true; } }

        internal BackupPanel(Window window, Func<bool> canChange)
        {
            this.window = window;
            this.canChange = canChange;
            store = new GameBackups();
            automatic = (CheckBox)window.FindName("AutomaticBackups");
            create = (Button)window.FindName("CreateGameBackup");
            restore = (Button)window.FindName("RestoreGameBackup");
            snapshots = (ComboBox)window.FindName("GameBackups");
            status = (TextBlock)window.FindName("GameBackupStatus");
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(LaunchSettings.RegistryPath))
                    automatic.IsChecked = key == null || !Equals(key.GetValue("AutomaticBackups"), 0);
            }
            catch (Exception error) { if (!LaunchSettings.IsSettingsError(error)) throw; automatic.IsChecked = true; }
            automatic.Checked += delegate { SaveAutomatic(); };
            automatic.Unchecked += delegate { SaveAutomatic(); };
            create.Click += async delegate { await Create("manual"); };
            restore.Click += async delegate { await Restore(); };
            snapshots.SelectionChanged += delegate { Present(); };
            ((Button)window.FindName("OpenBackupFolder")).Click += delegate
            {
                try { Directory.CreateDirectory(store.Folder); DiagnosticsPanel.OpenPath(store.Folder); }
                catch (Exception error) { if (!Expected(error)) throw; SetStatus(error.Message); }
            };
            navigation = (TabControl)window.FindName("Navigation");
            var tab = (TabItem)window.FindName("SettingsTab");
            navigation.SelectionChanged += async delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && tab.IsSelected && !IsBusy) await Refresh();
            };
            window.Closed += delegate { closed = true; lifetime.Cancel(); };
            Present();
        }

        internal Task<bool> BeforeLaunch()
        {
            return Automatic ? Create("automatic", true) : Task.FromResult(true);
        }

        internal async void AfterGame()
        {
            if (!closed && Automatic && !IsBusy)
            {
                try { if (!Installation.IsGameRunning()) await Create("automatic", true); }
                catch (Exception error) { if (!Expected(error)) throw; LauncherLog.Write("Backup after game: " + error.Message); }
            }
        }

        private void SaveAutomatic()
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(LaunchSettings.RegistryPath))
                    key.SetValue("AutomaticBackups", Automatic ? 1 : 0, RegistryValueKind.DWord);
            }
            catch (Exception error) { if (!Expected(error)) throw; SetStatus(error.Message); }
        }

        private async Task<bool> Create(string kind, bool scheduled = false)
        {
            if (closed || IsBusy) return false;
            if (!scheduled && !canChange())
            {
                SetStatus(UiLanguage.Text("Termina las operaciones activas antes de gestionar las copias."));
                return false;
            }
            IsBusy = true;
            bool navigationLocked = navigation.IsEnabled;
            if (navigationLocked) navigation.IsEnabled = false;
            Present();
            SetStatus(UiLanguage.Text("Creando copia de seguridad…"));
            try
            {
                var backup = await Task.Run(() => store.Create(kind, lifetime.Token));
                if (closed) return false;
                SetStatus(backup == null ? UiLanguage.Text("Todavía no hay partidas guardadas.") : UiLanguage.Text("Copia de seguridad lista."));
                await Refresh();
                if (backup != null) LauncherLog.Write("Backup completed.");
                return true;
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                LauncherLog.Write("Backup failed: " + error.Message);
                SetStatus(error.Message);
                return false;
            }
            finally
            {
                IsBusy = false;
                if (!closed && navigationLocked) navigation.IsEnabled = true;
                Present();
            }
        }

        private async Task Restore()
        {
            var backup = snapshots.SelectedItem as GameBackup;
            if (closed || IsBusy || backup == null) return;
            if (!canChange())
            {
                SetStatus(UiLanguage.Text("Termina las operaciones activas antes de gestionar las copias."));
                return;
            }
            if (MessageBox.Show(window, UiLanguage.Text("Se restaurarán los archivos de esta copia. Kristal guardará una copia del estado actual antes de restaurar. ¿Continuar?"),
                TaskbarIdentity.DisplayName, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            IsBusy = true;
            IsRestoring = true;
            bool navigationLocked = navigation.IsEnabled;
            if (navigationLocked) navigation.IsEnabled = false;
            Present();
            SetStatus(UiLanguage.Text("Restaurando copia de seguridad…"));
            try
            {
                await Task.Run(() => store.Restore(backup, lifetime.Token));
                SetStatus(UiLanguage.Text("Copia restaurada correctamente."));
                LauncherLog.Write("Game backup restored.");
                await Refresh();
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                LauncherLog.Write("Backup restore failed: " + error.Message);
                SetStatus(error.Message);
            }
            finally
            {
                IsRestoring = false;
                IsBusy = false;
                if (!closed && navigationLocked) navigation.IsEnabled = true;
                Present();
            }
        }

        private async Task Refresh()
        {
            try
            {
                var items = await Task.Run(() => store.List());
                if (closed) return;
                snapshots.ItemsSource = items;
                snapshots.SelectedIndex = items.Count == 0 ? -1 : 0;
            }
            catch (Exception error) { if (!Expected(error)) throw; SetStatus(error.Message); }
            Present();
        }

        private void SetStatus(string message) { if (!closed) status.Text = message; }
        private void Present()
        {
            if (closed) return;
            create.IsEnabled = snapshots.IsEnabled = automatic.IsEnabled = !IsBusy;
            restore.IsEnabled = !IsBusy && snapshots.SelectedItem != null;
        }
        private static bool Expected(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is InvalidDataException || error is InvalidOperationException ||
                error is ArgumentException || error is OperationCanceledException || error is System.ComponentModel.Win32Exception;
        }
    }
}
