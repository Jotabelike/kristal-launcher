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
        private static readonly object preferenceLock = new object();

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
        private TranslationSession sessionPackage;

        internal bool IsBusy { get; private set; }
        internal Func<bool> CanChange { get; set; }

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
            window.Loaded += delegate { Refresh(); };
            window.Activated += delegate { Refresh(); };
            window.Closed += delegate { closed = true; lifetime.Cancel(); EndSession(); };
        }

        internal static bool IsManaged(string id)
        {
            return string.Equals(id, ModId, StringComparison.OrdinalIgnoreCase);
        }

        internal static GeodeMod ReadCard(string game, string savePath)
        {
            if (!HasGeode(game) || !HasResource()) return null;
            try
            {
                GeodeMod mod;
                using (Stream package = OpenBundledPackage())
                    mod = GeodeCatalog.ReadBundledMod(package);
                if (mod == null || !IsManaged(mod.Id)) return null;
                mod.IsDisabled = !ReadEnabled(game, savePath ?? GeodeSaveData.DefaultPath());
                return mod;
            }
            catch (Exception error)
            {
                if (!ExpectedError(error) && !(error is ArgumentException)) throw;
                return null;
            }
        }

        internal static GeodeModDetails ReadDocumentation()
        {
            using (Stream package = OpenBundledPackage())
                return package == null ? null : GeodeCatalog.ReadDocumentation(package);
        }

        private static Stream OpenBundledPackage()
        {
            return typeof(GameTranslation).Assembly.GetManifestResourceStream(ResourceName);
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

                bool enabled = await Task.Run(() => ReadEnabled(game, savePath), lifetime.Token);
                if (closed || current != revision) return;
                active = enabled;
                toggle.IsChecked = active;
                toggle.IsEnabled = HasResource();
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
            if (CanChange != null && !CanChange())
            {
                toggle.IsChecked = active;
                status.Text = UiLanguage.Text("Termina las descargas activas antes de cambiar la instalación.");
                return;
            }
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
                    status.Text = UiLanguage.Text(desired ? "La traducción se cargará la próxima vez que inicies desde Kristal." :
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

            ReadEnabled(game, savePath);
            if (!enabled)
            {
                cancel.ThrowIfCancellationRequested();
                SavePreference(game, false);
                return;
            }

            CheckCompatibility(game);
            string mods = Path.Combine(game, "geode", "mods");
            Directory.CreateDirectory(mods);
            var catalog = ReadCatalog(game, savePath);
            await GeodeDownloadIndex.EnsureDependency(catalog, NodeIds, NodeIdsRequirement, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            Installation.RequireGameClosed();
            SavePreference(game, true);
        }

        internal void PrepareSession(string game)
        {
            if (game == null || !ReadEnabled(game, savePath))
                return;

            Installation.RequireGameClosed();
            CheckCompatibility(game);
            var catalog = ReadCatalog(game, savePath);
            var nodeIds = catalog.Mods.Find(mod => mod.Id == NodeIds);
            if (nodeIds == null || nodeIds.IsDisabled || !GeodeUpdates.Satisfies(nodeIds.Version, NodeIdsRequirement))
                throw new InvalidOperationException(UiLanguage.Text("Activa Node IDs en Geode para iniciar con la traducción."));

            string mods = Path.Combine(game, "geode", "mods");
            string stage = Path.Combine(mods, ".k-translation-" + Guid.NewGuid().ToString("N") + ".tmp");
            TranslationSession session = null;
            try
            {
                using (Stream package = typeof(GameTranslation).Assembly.GetManifestResourceStream(ResourceName))
                {
                    if (!MatchesArchive(package))
                        throw new InvalidDataException(UiLanguage.Text("El paquete de traducción no coincide con la versión integrada."));
                    package.Position = 0;
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        package.CopyTo(output);
                }
                GeodeCatalog.VerifyPackage(ModId, ModVersion, stage);
                Installation.RequireGameClosed();
                if (GeodeSaveData.IsDisabled(GeodeSaveData.Read(savePath), ModId))
                    GeodeSaveData.SetEnabled(savePath, ModId, true);
                session = new TranslationSession(mods);
                Installation.RequireGameClosed();
                File.Move(stage, session.PackagePath);
                sessionPackage = session;
                session = null;
            }
            finally
            {
                if (session != null) session.Dispose();
                try { File.Delete(stage); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal void EndSession()
        {
            if (sessionPackage == null) return;
            sessionPackage.Dispose();
            sessionPackage = null;
        }

        private static GeodeCatalog ReadCatalog(string game, string savePath)
        {
            var catalog = GeodeCatalog.Read(game, savePath, readIcons: false);
            if (catalog.SettingsError != null || catalog.Error != null)
                throw new IOException(catalog.SettingsError ?? catalog.Error);
            if (catalog.Mods.Exists(mod => IsManaged(mod.Id)))
                throw new InvalidOperationException(UiLanguage.Text("Ya hay otra instalación de Modo Espanhol en Geode."));
            return catalog;
        }

        private static void CheckCompatibility(string game)
        {
            if (!HasResource())
                throw new InvalidOperationException(UiLanguage.Text("Esta compilación no incluye el paquete de traducción."));
            if (!HasGeode(game))
                throw new InvalidOperationException(UiLanguage.Text("Instala Geode en el perfil activo para usar la traducción."));
            string installedGame, installedLoader;
            GeodeUpdates.ReadInstalledVersions(game, out installedGame, out installedLoader);
            if (installedGame != GameVersion || !GeodeUpdates.Satisfies(installedLoader ?? "", LoaderRequirement))
                throw new InvalidOperationException(UiLanguage.Text("La traducción requiere Geometry Dash 2.2091 y Geode 6.1.0 o posterior."));
        }

        private static string PreferencePath(string game)
        {
            return Path.Combine(game, "geode", "config", "kristal-launcher", "spanish.enabled");
        }

        private static bool ReadEnabled(string game, string savePath)
        {
            lock (preferenceLock)
            {
                string preference = PreferencePath(game);
                bool? enabled = File.Exists(preference) ? File.ReadAllText(preference) == "1" : (bool?)null;
                string mods = Path.Combine(game, "geode", "mods");
                TranslationSession.CollectAbandoned(mods);
                string legacy = Path.Combine(mods, ModId + ".geode");
                if (!HasResource() || !File.Exists(legacy))
                    return enabled ?? false;
                using (var original = new FileStream(legacy, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (!MatchesArchive(original))
                        return enabled ?? false;
                    bool value = enabled ?? !GeodeSaveData.IsDisabled(GeodeSaveData.Read(savePath), ModId);
                    if (!Installation.IsGameRunning())
                    {
                        using (Stream bundled = typeof(GameTranslation).Assembly.GetManifestResourceStream(ResourceName))
                            if (!MatchesArchive(bundled))
                                throw new InvalidDataException(UiLanguage.Text("El paquete de traducción no coincide con la versión integrada."));
                        Installation.RequireGameClosed();
                        if (!enabled.HasValue) SavePreference(game, value);
                        File.Delete(legacy);
                    }
                    return value;
                }
            }
        }

        private static void SavePreference(string game, bool enabled)
        {
            lock (preferenceLock)
            {
                string path = PreferencePath(game);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, enabled ? "1" : "0");
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                }
                finally
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static bool MatchesArchive(Stream package)
        {
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(package)).Replace("-", ""),
                    ArchiveHash, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasGeode(string game)
        {
            return game != null && File.Exists(Path.Combine(game, Installation.GameExecutableName)) && File.Exists(Path.Combine(game, "Geode.dll"));
        }

        private static bool HasResource()
        {
            return typeof(GameTranslation).Assembly.GetManifestResourceInfo(ResourceName) != null;
        }

        internal static bool ExpectedError(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is InvalidDataException || error is InvalidOperationException ||
                error is HttpRequestException || error is OperationCanceledException;
        }
    }
}
