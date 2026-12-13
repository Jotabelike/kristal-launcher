using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal enum GeodeSection { Installed, Featured, Download, Recent }

    internal sealed class GeodeIndexMod : INotifyPropertyChanged
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public string Description { get; internal set; }
        public string Developers { get; internal set; }
        public string Version { get; internal set; }
        public BitmapSource Icon { get; private set; }
        public bool CanInstall { get; private set; }
        public string ActionText { get; private set; }

        public event PropertyChangedEventHandler PropertyChanged;

        internal void AssignIcon(BitmapSource image)
        {
            Icon = image;
            Notify("Icon");
        }

        internal void ShowState(bool installed, bool canInstall)
        {
            SetAction(installed ? "Instalado" : "Instalar", !installed && canInstall);
        }

        internal void ShowInstalling()
        {
            SetAction("Instalando…", false);
        }

        private void SetAction(string label, bool canInstall)
        {
            CanInstall = canInstall;
            ActionText = label;
            Notify("CanInstall");
            Notify("ActionText");
        }

        private void Notify(string property)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(property));
        }
    }

    internal sealed class GeodeIndexPage
    {
        internal readonly List<GeodeIndexMod> Mods = new List<GeodeIndexMod>();
        internal int Total;
        internal bool HasTarget;
    }

    internal static class GeodeDownloadIndex
    {
        internal const int PageSize = 12;
        private const int MaxPackages = 32;

        internal static async Task<GeodeIndexPage> Browse(GeodeSection section, int page, string query, string game, CancellationToken cancel)
        {
            string target = await Task.Run(() => GeodeUpdates.FindTarget(game), cancel).ConfigureAwait(false);
            string filters = target == null ? "?platforms=win" : ListTarget(target);
            string sort = section == GeodeSection.Recent ? "recently_updated" : "downloads";
            string url = GeodeUpdates.Api.TrimEnd('/') + filters + "&sort=" + sort + "&page=" +
                page.ToString(CultureInfo.InvariantCulture) + "&per_page=" + PageSize.ToString(CultureInfo.InvariantCulture);
            if (section == GeodeSection.Featured)
                url += "&featured=true";
            if (query.Length != 0)
                url += "&query=" + Uri.EscapeDataString(query);

            var payload = await GetPayload(url, cancel).ConfigureAwait(false);
            int count;
            object rawCount;
            if (!payload.TryGetValue("count", out rawCount) || !(rawCount is int) || (count = (int)rawCount) < 0)
                throw new InvalidDataException("El índice de Geode devolvió una lista incompleta.");

            var result = new GeodeIndexPage { Total = count, HasTarget = target != null };
            foreach (var mod in Rows(payload, "data"))
            {
                string id = Text(mod, "id");
                if (!ValidPackageId(id))
                    continue;

                var release = Rows(mod, "versions").FirstOrDefault(version =>
                    Text(version, "mod_id") == id && Text(version, "status") == "accepted" &&
                    GeodeUpdates.ValidVersion(Text(version, "version")) && Text(version, "name").Length != 0);
                if (release == null)
                    continue;

                result.Mods.Add(new GeodeIndexMod
                {
                    Id = id,
                    Name = Text(release, "name"),
                    Description = Text(release, "description"),
                    Version = Text(release, "version"),
                    Developers = string.Join(", ", Rows(mod, "developers").Select(developer =>
                        string.IsNullOrWhiteSpace(Text(developer, "display_name")) ? Text(developer, "username") : Text(developer, "display_name"))
                        .Where(name => name.Length != 0))
                });
            }
            return result;
        }

        internal static async Task<BitmapSource> LoadIcon(string id, CancellationToken cancel)
        {
            byte[] bytes = await GeodeUpdates.ReadLogo(id, cancel).ConfigureAwait(false);
            if (bytes == null || bytes.Length < 24 || bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71)
                return null;
            int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (width < 1 || height < 1 || width > 2048 || height > 2048)
                return null;

            using (var input = new MemoryStream(bytes, false))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 64;
                image.StreamSource = input;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal static async Task<int> Install(string game, GeodeIndexMod mod, string savePath, CancellationToken cancel)
        {
            Installation.RequireGameClosed();
            var catalog = await Task.Run(() => GeodeCatalog.Read(game, savePath), cancel).ConfigureAwait(false);
            if (catalog.Error != null)
                throw new InvalidOperationException(catalog.Error);
            if (catalog.Mods.Any(existing => string.Equals(existing.Id, mod.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("«" + mod.Name + "» ya está instalado. Puedes administrarlo en Instalados.");
            if (catalog.SettingsError != null)
                throw new InvalidOperationException(catalog.SettingsError);

            string target = ListTarget(await GeodeUpdates.ReadTarget(game, cancel).ConfigureAwait(false));
            var plan = new InstallPlan(catalog, target, cancel);
            await plan.Add(mod.Id, "=" + mod.Version, isDependency: false).ConfigureAwait(false);
            return await plan.Download().ConfigureAwait(false);
        }

        private sealed class InstallPlan
        {
            private readonly GeodeCatalog catalog;
            private readonly string target;
            private readonly CancellationToken cancel;
            private readonly Dictionary<string, Package> packages = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
            private readonly List<Package> ordered = new List<Package>();
            private readonly Dictionary<string, GeodeMod> installed;
            private readonly Dictionary<string, object> settings;

            internal InstallPlan(GeodeCatalog catalog, string target, CancellationToken cancel)
            {
                this.catalog = catalog;
                this.target = target;
                this.cancel = cancel;
                installed = catalog.Mods.ToDictionary(mod => mod.Id, StringComparer.OrdinalIgnoreCase);
                settings = GeodeSaveData.Read(catalog.SavePath);
            }

            internal async Task Add(string id, string requirement, bool isDependency = true)
            {
                if (!ValidPackageId(id))
                    throw new InvalidDataException("Geode devolvió una dependencia con un identificador no válido.");
                GeodeMod existing;
                if (installed.TryGetValue(id, out existing))
                {
                    if (existing.IsDisabled || !GeodeUpdates.Satisfies(existing.Version, requirement))
                        throw new InvalidOperationException("«" + id + "» requiere la versión " + requirement +
                            " activa. Revísala en Instalados antes de continuar.");
                    return;
                }
                if (isDependency && GeodeSaveData.IsDisabled(settings, id))
                    throw new InvalidOperationException("Geode tiene «" + id + "» desactivado. Instálalo y reactívalo en Instalados.");

                Package chosen;
                if (packages.TryGetValue(id, out chosen))
                {
                    if (!GeodeUpdates.Satisfies(chosen.Version, requirement))
                        throw new InvalidOperationException("Los mods requieren versiones distintas de «" + id + "».");
                    if (!ordered.Contains(chosen))
                        throw new InvalidOperationException("Geode devolvió una dependencia circular de «" + id + "».");
                    return;
                }
                if (packages.Count >= MaxPackages)
                    throw new InvalidOperationException("El mod supera el número de dependencias que Kristal puede instalar a la vez.");

                string exact = requirement.StartsWith("=", StringComparison.Ordinal) ? requirement.Substring(1).TrimStart('v', 'V') : null;
                string address = GeodeUpdates.Api + Uri.EscapeDataString(id);
                if (exact == null)
                    exact = await FindVersion(address, id, requirement).ConfigureAwait(false);
                if (!GeodeUpdates.ValidVersion(exact))
                    throw new InvalidDataException("Geode no proporcionó una versión compatible de «" + id + "».");
                var details = await GetPayload(address + "/versions/" + Uri.EscapeDataString(exact) + DetailTarget(target), cancel).ConfigureAwait(false);
                if (!Compatible(details, id, requirement) || !GeodeUpdates.IsSameVersion(Text(details, "version"), exact))
                    throw new InvalidOperationException("La versión de «" + id + "» no es compatible con tu instalación de Geode.");
                string hash = Text(details, "hash");
                if (!GeodeUpdates.ValidDigest(hash))
                    throw new InvalidDataException("Geode no publicó la huella del paquete «" + id + "».");

                var package = new Package(id, exact, hash, new Uri(address + "/versions/" + Uri.EscapeDataString(exact) + "/download"), details);
                packages.Add(id, package);
                foreach (var dependency in GeodeUpdates.RequiredDependencies(details))
                    await Add(Text(dependency, "mod_id"), Text(dependency, "version")).ConfigureAwait(false);
                ordered.Add(package);
            }

            private async Task<string> FindVersion(string address, string id, string requirement)
            {
                for (int page = 1; page <= 5; page++)
                {
                    string url = address + "/versions?per_page=25&page=" + page.ToString(CultureInfo.InvariantCulture);
                    var list = await GetPayload(url, cancel).ConfigureAwait(false);
                    var versions = Rows(list, "data").ToList();
                    var match = versions.FirstOrDefault(version => Compatible(version, id, requirement));
                    if (match != null)
                        return Text(match, "version");
                    if (versions.Count < 25)
                        break;
                }
                throw new InvalidOperationException("No hay una versión compatible de «" + id + "» para instalar como dependencia.");
            }

            private bool Compatible(Dictionary<string, object> details, string id, string requirement)
            {
                object gd;
                if (Text(details, "mod_id") != id || Text(details, "status") != "accepted" ||
                    !GeodeUpdates.Satisfies(Text(details, "version"), requirement) || !details.TryGetValue("gd", out gd))
                    return false;

                string windows = Text(gd as Dictionary<string, object>, "win");
                string loader = Text(details, "geode");
                return (windows == "*" || windows == FilterValue(target, "gd")) && loader.Length != 0 &&
                    GeodeUpdates.Satisfies(FilterValue(target, "geode"), ">=" + loader);
            }

            internal async Task<int> Download()
            {
                CheckConflicts(installed);
                string folder = Path.Combine(catalog.GameDirectory, "geode", "mods");
                var staged = new List<Package>();
                var moved = new List<Package>();
                try
                {
                    foreach (Package package in ordered)
                    {
                        package.Temporary = Path.Combine(folder, ".k-" + Guid.NewGuid().ToString("N") + ".tmp");
                        package.Destination = Path.Combine(folder, package.Id + ".geode");
                        staged.Add(package);
                        await GeodeUpdates.DownloadVerified(package.Address, package.Hash, package.Temporary, cancel).ConfigureAwait(false);
                        GeodeCatalog.VerifyPackage(package.Id, package.Version, package.Temporary);
                    }
                    cancel.ThrowIfCancellationRequested();
                    Installation.RequireGameClosed();
                    if (!string.Equals(ListTarget(await GeodeUpdates.ReadTarget(catalog.GameDirectory, cancel).ConfigureAwait(false)),
                        target, StringComparison.Ordinal))
                        throw new InvalidOperationException("Cambió la versión de Geode o Geometry Dash. Vuelve a cargar el catálogo.");
                    var current = GeodeCatalog.Read(catalog.GameDirectory, catalog.SavePath);
                    if (current.Error != null || current.SettingsError != null || ordered.Any(package =>
                        current.Mods.Any(mod => string.Equals(mod.Id, package.Id, StringComparison.OrdinalIgnoreCase))))
                        throw new IOException("La lista de mods cambió durante la descarga. Recárgala y vuelve a intentarlo.");
                    CheckConflicts(current.Mods.ToDictionary(mod => mod.Id, StringComparer.OrdinalIgnoreCase));
                    foreach (Package package in ordered)
                        foreach (var dependency in GeodeUpdates.RequiredDependencies(package.Details))
                        {
                            string id = Text(dependency, "mod_id");
                            if (packages.ContainsKey(id))
                                continue;
                            GeodeMod stillInstalled = current.Mods.Find(mod => mod.Id == id);
                            if (stillInstalled == null || stillInstalled.IsDisabled ||
                                !GeodeUpdates.Satisfies(stillInstalled.Version, Text(dependency, "version")))
                                throw new IOException("Cambió una dependencia instalada. Recarga la lista y vuelve a intentarlo.");
                        }
                    cancel.ThrowIfCancellationRequested();
                    Installation.RequireGameClosed();
                    foreach (Package package in ordered)
                    {
                        File.Move(package.Temporary, package.Destination);
                        moved.Add(package);
                    }
                    return moved.Count;
                }
                catch (Exception error)
                {
                    bool restored = true;
                    for (int index = moved.Count - 1; index >= 0; index--)
                    {
                        Package package = moved[index];
                        try { File.Move(package.Destination, package.Temporary); }
                        catch (IOException) { restored = false; }
                        catch (UnauthorizedAccessException) { restored = false; }
                    }
                    if (!restored)
                        throw new IOException("La instalación se interrumpió y algunos archivos siguen en la carpeta de mods. Revisa Instalados.", error);
                    throw;
                }
                finally
                {
                    foreach (Package package in staged)
                    {
                        try { File.Delete(package.Temporary); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }

            private void CheckConflicts(Dictionary<string, GeodeMod> installedMods)
            {
                foreach (Package package in ordered)
                    foreach (var conflict in Rows(package.Details, "incompatibilities"))
                    {
                        if (!GeodeUpdates.AppliesToWindows(conflict) || Text(conflict, "importance") != "breaking")
                            continue;
                        string id = Text(conflict, "mod_id");
                        GeodeMod existing;
                        Package planned;
                        string version = installedMods.TryGetValue(id, out existing) && !existing.IsDisabled ? existing.Version :
                            packages.TryGetValue(id, out planned) ? planned.Version : null;
                        if (version != null && GeodeUpdates.Satisfies(version, Text(conflict, "version")))
                            throw new InvalidOperationException("«" + package.Id + "» es incompatible con «" + id +
                                "» " + version + ". Revisa esos mods en Instalados.");
                    }
            }
        }

        private sealed class Package
        {
            internal readonly string Id;
            internal readonly string Version;
            internal readonly string Hash;
            internal readonly Uri Address;
            internal readonly Dictionary<string, object> Details;
            internal string Temporary;
            internal string Destination;

            internal Package(string id, string version, string hash, Uri address, Dictionary<string, object> details)
            {
                Id = id;
                Version = version;
                Hash = hash;
                Address = address;
                Details = details;
            }
        }

        private static bool ValidPackageId(string id)
        {
            return GeodeUpdates.ValidId(id) && id.IndexOf('.') > 0 && !id.EndsWith(".", StringComparison.Ordinal) &&
                !string.Equals(id, "geode.loader", StringComparison.OrdinalIgnoreCase);
        }

        private static string ListTarget(string target)
        {
            return target.Replace("?platform=win", "?platforms=win");
        }

        private static string DetailTarget(string target)
        {
            return "?platforms=win&gd=" + Uri.EscapeDataString(FilterValue(target, "gd"));
        }

        private static string FilterValue(string target, string key)
        {
            string prefix = key + "=";
            foreach (string parameter in target.TrimStart('?').Split('&'))
                if (parameter.StartsWith(prefix, StringComparison.Ordinal))
                    return Uri.UnescapeDataString(parameter.Substring(prefix.Length));
            return string.Empty;
        }

        private static async Task<Dictionary<string, object>> GetPayload(string url, CancellationToken cancel)
        {
            var payload = GeodeUpdates.ParsePayload(await GeodeUpdates.GetJson(url, cancel).ConfigureAwait(false)) as Dictionary<string, object>;
            if (payload == null)
                throw new InvalidDataException("Geode devolvió un formato inesperado.");
            return payload;
        }

        private static IEnumerable<Dictionary<string, object>> Rows(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value is object[] ?
                ((object[])value).OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();
        }

        private static string Text(Dictionary<string, object> data, string key)
        {
            return GeodeUpdates.Text(data, key);
        }
    }
}
