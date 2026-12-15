using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace KristalLauncher
{
    internal sealed class GameTranslation
    {
        internal const string ModId = "cherrywcode.modo_espanhol";
        private const string ModVersion = "v1.0.0-alpha.1";
        private const string GameVersion = "2.2091";
        private const string LoaderRequirement = ">=6.1.0";
        private const string NodeIds = "geode.node-ids";
        private const string NodeIdsRequirement = ">=v1.20.0";
        private const string ResourceName = "game-spanish.geode";
        private const string ArchiveHash = "E3182F299B29B7A6C849CA4EB13E6067F61FFBEA58EBE8851F20D6AB67D169B8";

        private readonly Func<string> findGameDirectory;
        private readonly string savePath;
        private readonly CheckBox toggle;
        private readonly TextBlock status;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private int revision;
        private bool closed;
        private bool active;
        private bool refreshPending;
        private string directory;

        internal bool IsBusy { get; private set; }

        internal GameTranslation(Window window, Func<string> findGameDirectory, string savePath = null)
        {
            this.findGameDirectory = findGameDirectory;
            this.savePath = savePath ?? GeodeSaveData.DefaultPath();
            toggle = (CheckBox)window.FindName("SpanishGameEnabled");
            status = (TextBlock)window.FindName("SpanishGameStatus");
            var navigation = (TabControl)window.FindName("Navigation");
            var settings = (TabItem)window.FindName("SettingsTab");
            toggle.Click += delegate { Change(); };
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && settings.IsSelected) Refresh();
            };
            window.Loaded += delegate { if (settings.IsSelected) Refresh(); };
            window.Activated += delegate { if (settings.IsSelected) Refresh(); };
            window.Closed += delegate { closed = true; lifetime.Cancel(); };
        }

        internal static bool IsManaged(string id)
        {
            return string.Equals(id, ModId, StringComparison.OrdinalIgnoreCase);
        }

        internal async void Refresh()
        {
            if (closed) return;
            if (IsBusy)
            {
                refreshPending = true;
                return;
            }

            int current = ++revision;
            toggle.IsEnabled = false;
            try
            {
                string game = await Task.Run(findGameDirectory, lifetime.Token);
                if (closed || current != revision) return;
                directory = game;
                active = false;
                toggle.IsChecked = false;
                if (!HasGeode(game))
                {
                    status.Text = UiLanguage.Text("Instala Geode en el perfil activo para usar la traducción.");
                    return;
                }

                var catalog = await Task.Run(() => GeodeCatalog.Read(game, savePath, readIcons: false), lifetime.Token);
                if (closed || current != revision) return;
                var existing = catalog.Mods.Find(mod => IsManaged(mod.Id));
                if (catalog.SettingsError != null)
                {
                    status.Text = catalog.SettingsError;
                    return;
                }
                active = existing != null && !existing.IsDisabled;
                toggle.IsChecked = active;
                toggle.IsEnabled = existing != null || HasResource();
                status.Text = toggle.IsEnabled ? "" : UiLanguage.Text("Esta compilación no incluye el paquete de traducción.");
            }
            catch (Exception error)
            {
                if (!ExpectedError(error)) throw;
                if (!closed && current == revision)
                    status.Text = UiLanguage.Text("No se pudo leer el estado de la traducción.");
            }
        }

        private async void Change()
        {
            if (closed || IsBusy) return;
            bool desired = toggle.IsChecked == true;
            string game = directory;
            IsBusy = true;
            revision++;
            toggle.IsEnabled = false;
            status.Text = UiLanguage.Text("Aplicando el ajuste de traducción…");
            try
            {
                await Task.Run(() => Apply(game, savePath, desired, lifetime.Token), lifetime.Token);
                active = desired;
                if (!closed)
                    status.Text = UiLanguage.Text(desired ? "La traducción se cargará la próxima vez que abras el juego." :
                        "La traducción está desactivada.");
            }
            catch (Exception error)
            {
                if (!ExpectedError(error)) throw;
                if (!closed)
                    status.Text = error is HttpRequestException || error is OperationCanceledException ?
                        UiLanguage.Text("No se pudo preparar la dependencia de la traducción. Inténtalo de nuevo.") : error.Message;
            }
            finally
            {
                IsBusy = false;
                if (!closed)
                {
                    toggle.IsChecked = active;
                    toggle.IsEnabled = true;
                    if (refreshPending)
                    {
                        refreshPending = false;
                        Refresh();
                    }
                }
            }
        }

        internal static async Task Apply(string game, string savePath, bool enabled, CancellationToken cancel)
        {
            Installation.RequireGameClosed();
            if (!HasGeode(game))
                throw new InvalidOperationException(UiLanguage.Text("Instala Geode en el perfil activo para usar la traducción."));

            if (enabled)
            {
                string installedGame, installedLoader;
                GeodeUpdates.ReadInstalledVersions(game, out installedGame, out installedLoader);
                if (installedGame != GameVersion || !GeodeUpdates.Satisfies(installedLoader ?? "", LoaderRequirement))
                    throw new InvalidOperationException(UiLanguage.Text("La traducción requiere Geometry Dash 2.2091 y Geode 6.1.0 o posterior."));
            }

            string mods = Path.Combine(game, "geode", "mods");
            if (enabled) Directory.CreateDirectory(mods);
            var catalog = GeodeCatalog.Read(game, savePath, readIcons: false);
            if (catalog.SettingsError != null)
                throw new IOException(catalog.SettingsError);
            if (catalog.Error != null && enabled)
                throw new IOException(catalog.Error);

            var existing = catalog.Mods.Find(mod => IsManaged(mod.Id));
            if (!enabled)
            {
                cancel.ThrowIfCancellationRequested();
                GeodeSaveData.SetEnabled(savePath, ModId, false);
                return;
            }
            if (existing != null && !GeodeUpdates.IsSameVersion(existing.Version, ModVersion))
                throw new InvalidOperationException(UiLanguage.Text("Ya hay otra versión de Modo Espanhol en esta instalación."));
            if (existing == null && !HasResource())
                throw new InvalidOperationException(UiLanguage.Text("Esta compilación no incluye el paquete de traducción."));

            await GeodeDownloadIndex.EnsureDependency(catalog, NodeIds, NodeIdsRequirement, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (existing == null)
                InstallBundledPackage(mods, savePath, cancel);
            else if (existing.IsDisabled)
                GeodeSaveData.SetEnabled(savePath, ModId, true);
        }

        private static void InstallBundledPackage(string mods, string savePath, CancellationToken cancel)
        {
            string destination = Path.Combine(mods, ModId + ".geode");
            string temp = Path.Combine(mods, ".k-localization-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (Stream package = typeof(GameTranslation).Assembly.GetManifestResourceStream(ResourceName))
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "");
                    if (!string.Equals(hash, ArchiveHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(UiLanguage.Text("El paquete de traducción no coincide con la versión integrada."));
                    package.Position = 0;
                    using (var staged = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        package.CopyTo(staged);
                }
                GeodeCatalog.VerifyPackage(ModId, ModVersion, temp);
                cancel.ThrowIfCancellationRequested();
                Installation.RequireGameClosed();
                bool disabled = GeodeSaveData.IsDisabled(GeodeSaveData.Read(savePath), ModId);
                File.Move(temp, destination);
                if (disabled)
                    GeodeSaveData.SetEnabled(savePath, ModId, true);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static bool HasGeode(string game)
        {
            return game != null && File.Exists(Path.Combine(game, Installation.GameExecutableName)) && File.Exists(Path.Combine(game, "Geode.dll"));
        }

        private static bool HasResource()
        {
            return typeof(GameTranslation).Assembly.GetManifestResourceInfo(ResourceName) != null;
        }

        private static bool ExpectedError(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is InvalidDataException || error is InvalidOperationException ||
                error is HttpRequestException || error is OperationCanceledException;
        }
    }
}
