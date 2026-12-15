using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal sealed class GdpsServer
    {
        public int Id { get; internal set; }
        public string Name { get; internal set; }
        public string Address { get; internal set; }
        public bool IsOfficial { get { return Id == GdpsServers.Official; } }
        public bool IsSelected { get; internal set; }
        internal Dictionary<string, object> Entry;
    }

    internal sealed class GdpsServers
    {
        internal const string ModId = "km7dev.gdps-switcher";
        internal const int Official = -2;
        private const int SettingsLimit = 2 * 1024 * 1024;
        private const int ServerLimit = 512;
        private readonly string path;
        private readonly string original;
        private readonly Dictionary<string, object> settings;
        private readonly List<GdpsServer> privateServers;
        internal readonly int Current;

        internal static string DefaultPath()
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(GeodeSaveData.DefaultPath())), ModId, "saved.json");
        }

        private GdpsServers(string path, string original, Dictionary<string, object> settings, List<GdpsServer> privateServers, int current)
        {
            this.path = path;
            this.original = original;
            this.settings = settings;
            this.privateServers = privateServers;
            Current = current;
        }

        internal static GdpsServers Read(string path)
        {
            string original = ReadText(path);
            var settings = new Dictionary<string, object>();
            if (original != null)
            {
                try { settings = Serializer().DeserializeObject(original) as Dictionary<string, object>; }
                catch (ArgumentException) { throw InvalidSettings(); }
                catch (InvalidOperationException) { throw InvalidSettings(); }
                if (settings == null) throw InvalidSettings();
            }

            var servers = new List<GdpsServer>();
            object entries;
            if (settings.TryGetValue("servers", out entries))
            {
                var list = entries as object[];
                if (list == null || list.Length > ServerLimit) throw InvalidSettings();
                var ids = new HashSet<int>();
                foreach (var value in list)
                {
                    var entry = value as Dictionary<string, object>;
                    object id;
                    string name, url;
                    if (entry == null || !entry.TryGetValue("id", out id) || !(id is int) || (int)id < 0 ||
                        !ids.Add((int)id) || !TryText(entry, "name", out name) || !TryText(entry, "url", out url))
                        throw InvalidSettings();
                    servers.Add(new GdpsServer { Id = (int)id, Name = name, Address = url, Entry = entry });
                }
            }
            else if (settings.ContainsKey("saved-servers"))
                throw new InvalidDataException(UiLanguage.Text("Abre GDPS Switcher en el juego para migrar tus servidores guardados."));

            object current;
            if (!settings.TryGetValue("current", out current)) current = Official;
            if (!(current is int)) throw InvalidSettings();
            return new GdpsServers(path, original, settings, servers, (int)current);
        }

        internal List<GdpsServer> List()
        {
            var items = new List<GdpsServer>
            {
                new GdpsServer { Id = Official, Name = UiLanguage.Text("Servidor oficial de RobTop"),
                    Address = UiLanguage.Text("Geometry Dash · Servidor oficial") }
            };
            items.AddRange(privateServers.OrderBy(server => server.Name, StringComparer.CurrentCultureIgnoreCase));
            foreach (var entry in items)
                entry.IsSelected = entry.Id == Current;
            return items;
        }

        internal void Add(string name, string address, CancellationToken cancel)
        {
            name = ValidateName(name);
            string url = NormalizeAddress(address);
            RequireUniqueAddress(url);
            if (privateServers.Count == ServerLimit)
                throw new InvalidOperationException(UiLanguage.Text("La lista de servidores está llena."));
            var ids = new HashSet<int>(privateServers.Select(server => server.Id));
            int id = 0;
            while (ids.Contains(id)) id++;
            var entry = new Dictionary<string, object>
            {
                { "id", id }, { "name", name }, { "url", url }, { "saveDir", SaveFolderFor(url) }
            };
            privateServers.Add(new GdpsServer { Id = id, Name = name, Address = url, Entry = entry });
            Save(cancel);
        }

        internal void Edit(int id, string name, string address, CancellationToken cancel)
        {
            var server = RequirePrivateServer(id);
            name = ValidateName(name);
            string url = NormalizeAddress(address);
            RequireUniqueAddress(url, id);
            if (!SameBase(server.Address, url))
            {
                Uri oldAddress;
                if (!Uri.TryCreate(server.Address, UriKind.Absolute, out oldAddress) || !IsDashboard(oldAddress) ||
                    !string.Equals(oldAddress.GetLeftPart(UriPartial.Authority), new Uri(url).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                    server.Entry["saveDir"] = SaveFolderFor(url);
            }
            server.Entry["name"] = name;
            server.Entry["url"] = url;
            Save(cancel);
        }

        private static string ValidateName(string name)
        {
            name = name.Trim();
            if (name.Length == 0 || name.Length > 64)
                throw new InvalidOperationException(UiLanguage.Text("Escribe un nombre de hasta 64 caracteres."));
            return name;
        }

        private void RequireUniqueAddress(string url, int? except = null)
        {
            if (privateServers.Any(server => server.Id != except && SameBase(server.Address, url)))
                throw new InvalidOperationException(UiLanguage.Text("Ese servidor ya está en la lista."));
        }

        private static bool SameBase(string left, string right)
        {
            return string.Equals(left.TrimEnd('/'), right.TrimEnd('/'), StringComparison.Ordinal);
        }

        private static string SaveFolderFor(string url)
        {
            using (var hash = SHA256.Create())
                return "kristal-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(url)), 0, 16).Replace("-", "").ToLowerInvariant();
        }

        internal void Select(int id, CancellationToken cancel)
        {
            if (id != Official)
                RequirePrivateServer(id);
            settings["current"] = id;
            Save(cancel);
        }

        internal void Remove(int id, CancellationToken cancel)
        {
            if (id == Current)
                throw new InvalidOperationException(UiLanguage.Text("Selecciona otro servidor antes de quitar el servidor activo."));
            var server = RequirePrivateServer(id);
            privateServers.Remove(server);
            object order;
            if (settings.TryGetValue("server-order", out order) && order is object[])
                settings["server-order"] = ((object[])order).Where(value => !Equals(value, id)).ToArray();
            Save(cancel);
        }

        internal void ValidateSelection(int id)
        {
            if (id == Official) return;
            var server = RequirePrivateServer(id);
            NormalizeAddress(server.Address);
            string saveFolder;
            if (!TryText(server.Entry, "saveDir", out saveFolder) || !ValidFolder(saveFolder) ||
                privateServers.Any(other => other.Id != id && string.Equals(Folder(other), saveFolder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(UiLanguage.Text("El servidor necesita una carpeta de partida propia. Vuelve a añadirlo con su URL."));
        }

        private static bool ValidFolder(string folder)
        {
            return folder.Length > 0 && folder.Length <= 160 && !folder.EndsWith(".", StringComparison.Ordinal) &&
                folder.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                    c == '-' || c == '_' || c == '.') &&
                !System.Text.RegularExpressions.Regex.IsMatch(folder, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        private static string Folder(GdpsServer server)
        {
            string value;
            return TryText(server.Entry, "saveDir", out value) ? value : null;
        }

        private GdpsServer RequirePrivateServer(int id)
        {
            var server = privateServers.Find(item => item.Id == id);
            if (server == null)
                throw new InvalidOperationException(UiLanguage.Text("El servidor ya no está en la lista. Elige otro en GDPS Switcher."));
            return server;
        }

        private static string NormalizeAddress(string value)
        {
            Uri address;
            value = value.Trim();
            if (value.Length > 512 || value.Contains("\\") || value.Any(char.IsWhiteSpace) ||
                !Uri.TryCreate(value, UriKind.Absolute, out address) || (address.Scheme != "https" && address.Scheme != "http") ||
                string.IsNullOrEmpty(address.Host) || address.UserInfo.Length != 0 || value.IndexOfAny(new[] { '?', '#' }) >= 0 ||
                string.Equals(address.Host.TrimEnd('.'), "boomlings.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(address.Host.TrimEnd('.'), "www.boomlings.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiLanguage.Text("Escribe la URL base del GDPS, con http:// o https://."));
            if (IsDashboard(address))
                throw new InvalidOperationException(UiLanguage.Text("Ese enlace abre el panel web. Usa la URL para GDPS Switcher que publica el servidor."));
            return address.AbsoluteUri.TrimEnd('/') + "/";
        }

        private static bool IsDashboard(Uri address)
        {
            return address.AbsolutePath.Split('/').Any(part => string.Equals(
                Uri.UnescapeDataString(part), "dashboard", StringComparison.OrdinalIgnoreCase));
        }

        private void Save(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Installation.RequireGameClosed();
            settings["servers"] = privateServers.Select(server => server.Entry).ToArray();
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            string stage = Path.Combine(folder, ".k-server-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(stage, Serializer().Serialize(settings), new UTF8Encoding(false));
                cancel.ThrowIfCancellationRequested();
                Installation.RequireGameClosed();
                if (!string.Equals(original, ReadText(path), StringComparison.Ordinal))
                    throw new IOException(UiLanguage.Text("La lista de servidores cambió. Recárgala e inténtalo de nuevo."));
                if (original == null) File.Move(stage, path);
                else File.Replace(stage, path, null);
            }
            finally
            {
                try { File.Delete(stage); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string ReadText(string path)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
                {
                    if (file.Length > SettingsLimit) throw InvalidSettings();
                    return reader.ReadToEnd();
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (DecoderFallbackException) { throw InvalidSettings(); }
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = SettingsLimit, RecursionLimit = 48 };
        }

        private static bool TryText(Dictionary<string, object> entry, string key, out string value)
        {
            object raw;
            value = entry.TryGetValue(key, out raw) ? raw as string : null;
            return !string.IsNullOrWhiteSpace(value);
        }

        private static InvalidDataException InvalidSettings()
        {
            return new InvalidDataException(UiLanguage.Text("No se pudo leer la lista de GDPS. Revisa el guardado de GDPS Switcher."));
        }
    }
}
