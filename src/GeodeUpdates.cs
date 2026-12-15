using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal static class GeodeUpdates
    {
        private const int BatchSize = 50;
        private const int ResponseLimit = 2 * 1024 * 1024;
        private const int PackageLimit = 192 * 1024 * 1024;
        internal const string Api = "https://api.geode-sdk.org/v1/mods/";
        private static readonly Regex ModId = new Regex(@"\A[a-zA-Z0-9._-]{1,128}\z");
        private static readonly Regex Startup = new Regex(@"\[Geode\]: Running Geode v?(?<geode>[0-9A-Za-z.+-]+) in Geometry Dash v?(?<gd>[0-9]+\.[0-9]+(?:\.[0-9]+)?) on Windows\b");
        private static readonly Regex Release = new Regex(@"\A[vV]?(?<core>[0-9]+\.[0-9]+\.[0-9]+)(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        private static readonly Regex Digest = new Regex(@"\A[0-9a-fA-F]{64}\z");
        private static readonly Regex Constraint = new Regex(@"\A(?<op>>=|<=|>|<|=)?(?<version>[^<>=]+)\z");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslProtocols = SslProtocols.Tls12
        }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = ResponseLimit };

        internal static async Task<Dictionary<string, string>> CheckAsync(GeodeCatalog catalog, CancellationToken cancel)
        {
            string target = await ReadTarget(catalog.GameDirectory, cancel).ConfigureAwait(false);
            return await CheckMods(catalog.Mods.Where(mod => !GameTranslation.IsManaged(mod.Id)), target, cancel).ConfigureAwait(false);
        }

        internal static async Task InstallAsync(GeodeCatalog catalog, GeodeMod mod, string version, CancellationToken cancel,
            IProgress<GeodeTransfer> progress = null)
        {
            Installation.RequireGameClosed();
            string target = await ReadTarget(catalog.GameDirectory, cancel).ConfigureAwait(false);
            var current = await CheckMods(new[] { mod }, target, cancel).ConfigureAwait(false);
            string offered;
            if (!current.TryGetValue(mod.Id, out offered) || !IsSameVersion(offered, version))
                throw new InvalidOperationException(UiLanguage.Text("La versión disponible cambió. Vuelve a buscar actualizaciones."));

            string endpoint = Api + Uri.EscapeDataString(mod.Id) + "/versions/" +
                Uri.EscapeDataString(offered.TrimStart('v', 'V')) + target.Replace("?platform=win", "?platforms=win");
            var payload = ParsePayload(await GetJson(endpoint, cancel).ConfigureAwait(false)) as Dictionary<string, object>;
            Uri address;
            string hash = Text(payload, "hash");
            if (Text(payload, "mod_id") != mod.Id || !IsSameVersion(Text(payload, "version"), offered) ||
                !Digest.IsMatch(hash) || !Uri.TryCreate(Text(payload, "download_link"), UriKind.Absolute, out address))
                throw new InvalidDataException(UiLanguage.Text("Geode no devolvió los datos de descarga esperados."));

            CheckDependencies(catalog, payload);
            string directory = Path.GetDirectoryName(Path.GetFullPath(mod.PackagePath));
            string temporary = Path.Combine(directory, ".k-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
            try
            {
                await DownloadVerified(address, hash, temporary, cancel, 1, 1, progress).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (progress != null) progress.Report(new GeodeTransfer(1, 1, 0, null, applying: true));
                catalog.InstallUpdate(mod, offered, temporary);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static async Task<string> ReadTarget(string directory, CancellationToken cancel)
        {
            string target = await Task.Run(() => FindTarget(directory), cancel).ConfigureAwait(false);
            if (target == null)
                throw new InvalidOperationException(UiLanguage.Text("Abre Geometry Dash con Geode una vez para detectar sus versiones y vuelve a buscar."));
            return target;
        }

        private static async Task<Dictionary<string, string>> CheckMods(IEnumerable<GeodeMod> mods, string target, CancellationToken cancel)
        {
            var installed = mods.Where(mod => ModId.IsMatch(mod.Id) && mod.Id != "geode.loader")
                .ToDictionary(mod => mod.Id, StringComparer.OrdinalIgnoreCase);
            string[] ids = installed.Keys.ToArray();
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int first = 0; first < ids.Length; first += BatchSize)
            {
                string batch = string.Join(";", ids, first, Math.Min(BatchSize, ids.Length - first));
                string data = await GetJson(Api + "updates" + target + "&ids=" + Uri.EscapeDataString(batch), cancel).ConfigureAwait(false);
                ReadUpdates(data, installed, found);
            }
            return found;
        }

        internal static async Task<string> GetJson(string url, CancellationToken cancel)
        {
            using (var request = GetRequest(new Uri(url)))
            using (var response = await Client.SendAsync(request, cancel).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        private static HttpRequestMessage GetRequest(Uri url)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("KristalLauncher/" + typeof(GeodeUpdates).Assembly.GetName().Version.ToString(3));
            return request;
        }

        internal static object ParsePayload(string data)
        {
            object payload;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = ResponseLimit, RecursionLimit = 48 };
                var root = serializer.DeserializeObject(data) as Dictionary<string, object>;
                if (root == null || !root.TryGetValue("payload", out payload))
                    throw new InvalidDataException();
                return payload;
            }
            catch (ArgumentException) { throw new InvalidDataException(); }
            catch (InvalidOperationException) { throw new InvalidDataException(); }
        }

        internal static void ReadUpdates(string data, Dictionary<string, GeodeMod> installed, Dictionary<string, string> found)
        {
            object payload = ParsePayload(data);
            var currentFormat = payload as Dictionary<string, object>;
            if (currentFormat != null && !currentFormat.TryGetValue("updates", out payload))
                throw new InvalidDataException();
            var updates = payload as object[];
            if (updates == null)
                throw new InvalidDataException();

            foreach (var entry in updates.OfType<Dictionary<string, object>>())
            {
                object id, version;
                GeodeMod mod;
                if (!entry.TryGetValue("id", out id) || !(id is string) || !installed.TryGetValue((string)id, out mod) ||
                    !entry.TryGetValue("version", out version) || !(version is string) || !IsNewer((string)version, mod.Version))
                    continue;

                string existing;
                if (!found.TryGetValue(mod.Id, out existing) || IsNewer((string)version, existing))
                    found[mod.Id] = (string)version;
            }
        }

        internal static string Text(Dictionary<string, object> entry, string key)
        {
            object value;
            return entry != null && entry.TryGetValue(key, out value) ? value as string ?? string.Empty : string.Empty;
        }

        private static void CheckDependencies(GeodeCatalog catalog, Dictionary<string, object> payload)
        {
            foreach (var dependency in RequiredDependencies(payload))
            {
                string id = Text(dependency, "mod_id");
                string version = Text(dependency, "version");
                var installed = catalog.Mods.Find(mod => mod.Id == id);
                if (installed == null || installed.IsDisabled || !Satisfies(installed.Version, version))
                    throw new InvalidOperationException(UiLanguage.Format("Esta versión requiere «{0}» {1} activo y compatible. Resuelve la dependencia desde Geode y vuelve a intentarlo.", id, version));
            }
        }

        internal static IEnumerable<Dictionary<string, object>> RequiredDependencies(Dictionary<string, object> payload)
        {
            object value;
            if (!payload.TryGetValue("dependencies", out value) || !(value is object[]))
                yield break;

            foreach (var dependency in ((object[])value).OfType<Dictionary<string, object>>())
            {
                object required;
                if (dependency.TryGetValue("required", out required) && required is bool && !(bool)required)
                    continue;
                string importance = Text(dependency, "importance");
                if (importance == "optional" || importance == "recommended" || Text(dependency, "mod_id") == "geode.loader")
                    continue;
                if (AppliesToWindows(dependency))
                    yield return dependency;
            }
        }

        internal static bool AppliesToWindows(Dictionary<string, object> entry)
        {
            object platforms;
            return !entry.TryGetValue("platforms", out platforms) || !(platforms is object[]) || ((object[])platforms).Length == 0 ||
                ((object[])platforms).OfType<string>().Any(platform => platform.StartsWith("win", StringComparison.OrdinalIgnoreCase));
        }

        internal static bool Satisfies(string installed, string requirement)
        {
            if (requirement == "*")
                return true;

            Match match = Constraint.Match(requirement);
            if (!match.Success)
                return false;

            string expected = match.Groups["version"].Value;
            string actualMajor = Release.Match(installed).Groups["core"].Value.Split('.')[0];
            string expectedMajor = Release.Match(expected).Groups["core"].Value.Split('.')[0];
            int? comparison = CompareVersions(installed, expected);
            if (comparison == null || actualMajor != expectedMajor)
                return false;

            switch (match.Groups["op"].Value)
            {
                case ">": return comparison > 0;
                case "<": return comparison < 0;
                case ">=": return comparison >= 0;
                case "<=": return comparison <= 0;
                case "=": return comparison == 0;
                default: return comparison >= 0;
            }
        }

        internal static bool ValidId(string id)
        {
            return ModId.IsMatch(id) && id != "." && id != "..";
        }

        internal static bool ValidVersion(string version)
        {
            return Release.IsMatch(version);
        }

        internal static bool ValidDigest(string hash)
        {
            return Digest.IsMatch(hash);
        }

        internal static async Task<byte[]> ReadLogo(string id, CancellationToken cancel)
        {
            if (!ValidId(id))
                return null;

            Uri logo = new Uri("https://cdn.geode-sdk.org/mods/" + Uri.EscapeDataString(id) + "/logo.png");
            const int limit = 256 * 1024;
            using (var request = GetRequest(logo))
            using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
                    return null;

                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int count;
                    while ((count = await input.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false)) != 0)
                    {
                        if (output.Length + count > limit)
                            return null;
                        output.Write(buffer, 0, count);
                    }
                    return output.ToArray();
                }
            }
        }

        internal static async Task DownloadVerified(Uri address, string hash, string destination, CancellationToken cancel,
            int package = 1, int packageCount = 1, IProgress<GeodeTransfer> progress = null)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                for (int redirects = 0; redirects <= 3; redirects++)
                {
                    if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                        (address.Host != "api.geode-sdk.org" && address.Host != "cdn.geode-sdk.org"))
                        throw new InvalidDataException(UiLanguage.Text("Geode devolvió una dirección de descarga no admitida."));

                    using (var request = GetRequest(address))
                    using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400 && response.Headers.Location != null)
                        {
                            address = new Uri(address, response.Headers.Location);
                            continue;
                        }

                        response.EnsureSuccessStatusCode();
                        long? length = response.Content.Headers.ContentLength;
                        if (length > PackageLimit)
                            throw new InvalidDataException(UiLanguage.Text("El paquete supera el tamaño permitido."));
                        if (progress != null) progress.Report(new GeodeTransfer(package, packageCount, 0, length));

                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, true))
                        using (var digest = SHA256.Create())
                        {
                            var buffer = new byte[64 * 1024];
                            int total = 0;
                            int count;
                            var interval = progress == null ? null : Stopwatch.StartNew();
                            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) != 0)
                            {
                                total += count;
                                if (total > PackageLimit)
                                    throw new InvalidDataException(UiLanguage.Text("El paquete supera el tamaño permitido."));
                                digest.TransformBlock(buffer, 0, count, buffer, 0);
                                await output.WriteAsync(buffer, 0, count, timeout.Token).ConfigureAwait(false);
                                if (interval != null && interval.ElapsedMilliseconds >= 100)
                                {
                                    progress.Report(new GeodeTransfer(package, packageCount, total, length));
                                    interval.Restart();
                                }
                            }

                            digest.TransformFinalBlock(new byte[0], 0, 0);
                            string actual = BitConverter.ToString(digest.Hash).Replace("-", string.Empty);
                            if (!string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException(UiLanguage.Text("El archivo descargado no coincide con la huella publicada por Geode."));
                            if (progress != null) progress.Report(new GeodeTransfer(package, packageCount, total, length));
                        }
                        return;
                    }
                }
            }
            throw new IOException(UiLanguage.Text("No se pudo abrir la descarga de Geode."));
        }

        internal static bool IsNewer(string version, string installed)
        {
            return CompareVersions(version, installed) > 0;
        }

        internal static bool IsSameVersion(string version, string installed)
        {
            return CompareVersions(version, installed) == 0;
        }

        private static int? CompareVersions(string version, string installed)
        {
            var left = Release.Match(version);
            var right = Release.Match(installed);
            Version newCore, oldCore;
            if (!left.Success || !right.Success || !Version.TryParse(left.Groups["core"].Value, out newCore) ||
                !Version.TryParse(right.Groups["core"].Value, out oldCore))
                return null;

            int comparison = newCore.CompareTo(oldCore);
            if (comparison != 0)
                return comparison;

            string next = left.Groups["pre"].Value;
            string previous = right.Groups["pre"].Value;
            if (next.Length == 0 || previous.Length == 0)
                return (previous.Length == 0 ? 0 : 1) - (next.Length == 0 ? 0 : 1);

            string[] nextParts = next.Split('.');
            string[] previousParts = previous.Split('.');
            for (int index = 0; index < Math.Min(nextParts.Length, previousParts.Length); index++)
            {
                comparison = CompareIdentifier(nextParts[index], previousParts[index]);
                if (comparison != 0)
                    return comparison;
            }
            return nextParts.Length.CompareTo(previousParts.Length);
        }

        private static int CompareIdentifier(string left, string right)
        {
            bool leftNumber = left.All(character => character >= '0' && character <= '9');
            bool rightNumber = right.All(character => character >= '0' && character <= '9');
            if (leftNumber != rightNumber)
                return leftNumber ? -1 : 1;

            if (leftNumber)
            {
                left = left.TrimStart('0');
                right = right.TrimStart('0');
                if (left.Length != right.Length)
                    return left.Length.CompareTo(right.Length);
            }
            return string.CompareOrdinal(left, right);
        }

        internal static string FindTarget(string game)
        {
            if (game == null)
                return null;

            string geode = Path.Combine(game, "geode");
            string version = ReadGeodeVersion(geode);
            Match startup = FindStartup(geode, Path.Combine(game, Installation.GameExecutableName), version);
            if (startup == null)
                return null;

            string loader = version ?? startup.Groups["geode"].Value;
            return "?platform=win&gd=" + startup.Groups["gd"].Value +
                "&geode=" + Uri.EscapeDataString(loader.TrimStart('v', 'V'));
        }

        internal static void ReadInstalledVersions(string game, out string geometryDash, out string geodeVersion)
        {
            geometryDash = null;
            geodeVersion = null;
            if (game == null)
                return;

            string executable = Path.Combine(game, Installation.GameExecutableName);
            if (!File.Exists(executable))
                return;

            string geode = Path.Combine(game, "geode");
            string loader = Path.Combine(game, "Geode.dll");
            bool geodeInstalled = File.Exists(loader);
            string version = geodeInstalled ? ReadGeodeVersion(geode) : null;
            Match startup = FindStartup(geode, executable, version);
            geometryDash = startup == null ? ReadExecutableVersion(executable) : startup.Groups["gd"].Value;
            if (!geodeInstalled)
                return;

            geodeVersion = version ?? ReadExecutableVersion(loader, 3);
            if (geodeVersion == null && startup != null)
                geodeVersion = startup.Groups["geode"].Value;
            if (geodeVersion != null)
                geodeVersion = geodeVersion.TrimStart('v', 'V');
        }

        private static Match FindStartup(string geode, string executable, string loaderVersion)
        {
            try
            {
                DateTime updated = File.GetLastWriteTimeUtc(executable);
                var logs = new DirectoryInfo(Path.Combine(geode, "logs")).GetFiles("*.log")
                    .Where(file => file.LastWriteTimeUtc >= updated).OrderByDescending(file => file.LastWriteTimeUtc).Take(8);
                foreach (FileInfo log in logs)
                {
                    Match startup = ReadStartup(log.FullName);
                    if (startup != null && (loaderVersion != null || Release.IsMatch(startup.Groups["geode"].Value)))
                        return startup;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        private static string ReadExecutableVersion(string path, int minimumParts = 2)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                foreach (string value in new[] { info.ProductVersion, info.FileVersion })
                {
                    if (string.IsNullOrWhiteSpace(value))
                        continue;

                    Version parsed;
                    if (!Version.TryParse(value.Trim().TrimStart('v', 'V').Replace(',', '.').Replace(" ", ""), out parsed) || parsed.Major == 0)
                        continue;

                    if (parsed.Revision > 0)
                        return parsed.ToString(4);
                    return minimumParts == 3 || parsed.Build > 0 ? new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)).ToString(3) : parsed.ToString(2);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        private static string ReadGeodeVersion(string geode)
        {
            return ReadVersion(Path.Combine(geode, "resources", "geode.loader", "version"));
        }

        private static string ReadVersion(string path)
        {
            try
            {
                using (var reader = OpenText(path))
                {
                    string version = (reader.ReadLine() ?? string.Empty).Trim();
                    return Release.IsMatch(version) ? version : null;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
        }

        private static Match ReadStartup(string path)
        {
            try
            {
                using (var reader = OpenText(path))
                {
                    for (int line = 0; line < 80 && !reader.EndOfStream; line++)
                    {
                        Match match = Startup.Match(reader.ReadLine());
                        if (match.Success)
                            return match;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        private static StreamReader OpenText(string path)
        {
            return new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        }
    }
}
