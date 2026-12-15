using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace KristalLauncher
{
    internal static class GdpsGameSupport
    {
        private const string BridgeId = "jotabelike.kristal_gdps";
        private const string BridgeVersion = "v1.0.1";
        private const string ServerApiId = "km7dev.server_api";
        private const string Resource = "kristal-gdps.geode";

        internal static void ValidateLaunch(string game, string settingsPath)
        {
            var servers = GdpsServers.Read(settingsPath);
            if (servers.Current == GdpsServers.Official) return;
            servers.ValidateSelection(servers.Current);
            var support = new Support(game);
            if (!support.IsInstalled())
                throw new InvalidOperationException(UiLanguage.Text("Vuelve a seleccionar el servidor en GDPS Switcher para instalar el componente de este perfil."));
            UpgradeBridge(support, CancellationToken.None);
        }

        internal static async Task Prepare(string game, CancellationToken cancel)
        {
            Installation.RequireGameClosed();
            var support = new Support(game);
            if (support.IsInstalled())
            {
                UpgradeBridge(support, cancel);
                return;
            }
            if (support.UseBridge)
                InstallBridge(support.Catalog, null, cancel);
            else
                await GeodeDownloadIndex.EnsureDependency(support.Catalog, GdpsServers.ModId, support.SwitcherRequirement, cancel).ConfigureAwait(false);
            if (!new Support(game).IsInstalled())
                throw new IOException(UiLanguage.Text("Geode no pudo preparar el componente GDPS."));
        }

        private static void UpgradeBridge(Support support, CancellationToken cancel)
        {
            if (!support.UseBridge) return;
            var installed = support.Catalog.Mods.Find(mod => mod.Id == BridgeId);
            if (installed != null && GeodeUpdates.IsNewer(BridgeVersion, installed.Version))
                InstallBridge(support.Catalog, installed, cancel);
        }

        private static void InstallBridge(GeodeCatalog catalog, GeodeMod previous, CancellationToken cancel)
        {
            Installation.RequireGameClosed();
            string folder = Path.Combine(catalog.GameDirectory, "geode", "mods");
            string stage = Path.Combine(folder, ".k-gdps-" + Guid.NewGuid().ToString("N") + ".tmp");
            string destination = Path.Combine(folder, BridgeId + ".geode");
            try
            {
                using (var resource = typeof(GdpsGameSupport).Assembly.GetManifestResourceStream(Resource))
                {
                    if (resource == null)
                        throw new InvalidOperationException(UiLanguage.Text("Esta compilación no incluye el puente GDPS para Geometry Dash 2.2091."));
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        resource.CopyTo(output);
                }
                GeodeCatalog.VerifyPackage(BridgeId, BridgeVersion, stage);
                cancel.ThrowIfCancellationRequested();
                Installation.RequireGameClosed();
                if (previous == null) File.Move(stage, destination);
                else catalog.InstallUpdate(previous, BridgeVersion, stage);
            }
            finally
            {
                try { File.Delete(stage); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private sealed class Support
        {
            internal readonly GeodeCatalog Catalog;
            internal readonly bool UseBridge;
            internal readonly string SwitcherRequirement;
            private readonly string apiRequirement;

            internal Support(string game)
            {
                string gameVersion, loader;
                GeodeUpdates.ReadInstalledVersions(game, out gameVersion, out loader);
                if (loader == null)
                    throw new InvalidOperationException(UiLanguage.Text("Instala Geode en el perfil activo para usar servidores privados."));
                if (gameVersion == null)
                    throw new InvalidOperationException(UiLanguage.Text("Abre Geometry Dash con Geode una vez para detectar sus versiones y vuelve a buscar."));
                switch (gameVersion)
                {
                    case "2.2091":
                        if (!GeodeUpdates.Satisfies(loader, ">=6.1.0"))
                            throw new InvalidOperationException(UiLanguage.Text("El puente GDPS para Geometry Dash 2.2091 requiere Geode 6.1.0 o posterior."));
                        UseBridge = true;
                        break;
                    case "2.2081":
                        SwitcherRequirement = "2.0.0";
                        apiRequirement = "4.0.0";
                        break;
                    case "2.2074":
                        SwitcherRequirement = "1.4.11";
                        apiRequirement = "2.0.2";
                        break;
                    default:
                        throw new InvalidOperationException(UiLanguage.Format("El selector GDPS todavía no admite Geometry Dash {0}.", gameVersion));
                }

                Catalog = GeodeCatalog.Read(game, readIcons: false);
                if (Catalog.Error != null || Catalog.SettingsError != null)
                    throw new IOException(Catalog.Error ?? Catalog.SettingsError);
            }

            internal bool IsInstalled()
            {
                if (UseBridge)
                {
                    if (Catalog.Mods.Exists(mod => !mod.IsDisabled && (mod.Id == GdpsServers.ModId || mod.Id == ServerApiId)))
                        throw new InvalidOperationException(UiLanguage.Text("Desactiva GDPS Switcher y Server API en Geode para usar el puente de Kristal."));
                    return CanLoad(BridgeId, "1.0.0");
                }

                if (!CanLoad(GdpsServers.ModId, SwitcherRequirement)) return false;
                if (!CanLoad(ServerApiId, apiRequirement))
                    throw new InvalidOperationException(UiLanguage.Text("Instala y activa Server API desde Geode para usar GDPS Switcher."));
                return true;
            }

            private bool CanLoad(string id, string requirement)
            {
                var mod = Catalog.Mods.Find(entry => entry.Id == id);
                if (mod == null)
                {
                    if (!GeodeSaveData.IsDisabled(GeodeSaveData.Read(Catalog.SavePath), id)) return false;
                }
                else if (!mod.IsDisabled && GeodeUpdates.Satisfies(mod.Version, requirement))
                    return true;

                throw new InvalidOperationException(UiLanguage.Format("Activa una versión compatible de «{0}» en Geode.", id));
            }
        }
    }
}
