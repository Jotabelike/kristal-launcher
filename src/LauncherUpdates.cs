using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal sealed class LauncherUpdate
    {
        internal Version Version;
        internal string Tag;
        internal Uri Download;
        internal string Hash;
        internal long Size;
        internal bool Installer;
    }

    internal static class LauncherUpdates
    {
        private const string Repository = "Jotabelike/kristal-launcher";
        private const string Releases = "https://api.github.com/repos/" + Repository + "/releases?per_page=100";
        private const int ResponseLimit = 8 * 1024 * 1024;
        private const long DownloadLimit = 256L * 1024 * 1024;
        internal const string PortableName = "Kristal-Launcher.exe";
        internal const string InstallerName = "Kristal-Launcher-Setup.exe";
        private static readonly Regex Digest = new Regex(@"\A[0-9a-fA-F]{64}\z");
        private static readonly Regex ReleaseTag = new Regex(@"\A[vV]?(?<version>\d+\.\d+\.\d+(?:\.\d+)?)(?:-[a-zA-Z0-9.-]+)?\z");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            SslProtocols = SslProtocols.Tls12
        }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = ResponseLimit };

        static LauncherUpdates()
        {
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("KristalLauncher/" + typeof(LauncherUpdates).Assembly.GetName().Version.ToString(3));
            Client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            Client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        }

        internal static async Task<LauncherUpdate> CheckAsync(Version current, bool installed, CancellationToken cancel)
        {
            using (var response = await Client.GetAsync(Releases, cancel).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return SelectRelease(json, current, installed);
            }
        }

        internal static LauncherUpdate SelectRelease(string json, Version current, bool installed)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = ResponseLimit, RecursionLimit = 48 };
            var releases = serializer.DeserializeObject(json) as object[];
            if (releases == null)
                throw new InvalidDataException(UiLanguage.Text("GitHub devolvió un listado de versiones no válido."));

            LauncherUpdate newest = null;
            foreach (var release in releases.OfType<Dictionary<string, object>>())
            {
                object draft;
                if (!release.TryGetValue("draft", out draft) || !(draft is bool) || (bool)draft)
                    continue;
                string tag = Value(release, "tag_name");
                Version version;
                if (!TryVersion(tag, out version) || version <= current || (newest != null && version <= newest.Version))
                    continue;

                object raw;
                if (!release.TryGetValue("assets", out raw) || !(raw is object[])) continue;
                var assets = ((object[])raw).OfType<Dictionary<string, object>>().ToList();
                var candidate = installed ? FindAsset(assets, tag, version, InstallerName, true) : null;
                candidate = candidate ?? FindAsset(assets, tag, version, PortableName, false);
                if (candidate != null)
                    newest = candidate;
            }
            return newest;
        }

        private static LauncherUpdate FindAsset(List<Dictionary<string, object>> assets, string tag, Version version, string name, bool installer)
        {
            foreach (var asset in assets)
            {
                if (Value(asset, "name") != name || Value(asset, "state") != "uploaded") continue;
                string digest = Value(asset, "digest");
                if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !IsDigest(digest.Substring(7))) continue;
                object rawSize;
                long size;
                if (!asset.TryGetValue("size", out rawSize) || !long.TryParse(Convert.ToString(rawSize, CultureInfo.InvariantCulture),
                    NumberStyles.None, CultureInfo.InvariantCulture, out size) || size <= 0 || size > DownloadLimit) continue;

                Uri url;
                string expectedPath = "/" + Repository + "/releases/download/" + Uri.EscapeDataString(tag) + "/" + name;
                if (!Uri.TryCreate(Value(asset, "browser_download_url"), UriKind.Absolute, out url) ||
                    !IsHttps(url) || !string.Equals(url.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(url.AbsolutePath, expectedPath, StringComparison.OrdinalIgnoreCase) ||
                    url.Query.Length != 0 || url.Fragment.Length != 0) continue;

                return new LauncherUpdate { Version = version, Tag = tag, Download = url, Hash = digest.Substring(7), Size = size, Installer = installer };
            }
            return null;
        }

        internal static async Task DownloadAsync(LauncherUpdate update, string destination, IProgress<double> progress, CancellationToken cancel)
        {
            Uri address = update.Download;
            for (int redirects = 0; redirects <= 4; redirects++)
            {
                if (!IsDownloadHost(address))
                    throw new InvalidDataException(UiLanguage.Text("GitHub devolvió una dirección de descarga no válida."));
                using (var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        Uri redirect = response.Headers.Location;
                        if (redirect == null) break;
                        address = redirect.IsAbsoluteUri ? redirect : new Uri(address, redirect);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    long? length = response.Content.Headers.ContentLength;
                    if (length.HasValue && length.Value != update.Size)
                        throw new InvalidDataException(UiLanguage.Text("El archivo de actualización está incompleto."));
                    long received = 0;
                    int reported = -1;
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        var buffer = new byte[65536];
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false)) > 0)
                        {
                            received += read;
                            if (received > update.Size)
                                throw new InvalidDataException(UiLanguage.Text("El archivo de actualización está incompleto."));
                            await output.WriteAsync(buffer, 0, read, cancel).ConfigureAwait(false);
                            int percent = (int)(received * 100 / update.Size);
                            if (progress != null && percent != reported)
                            {
                                reported = percent;
                                progress.Report(percent);
                            }
                        }
                    }
                    if (received != update.Size)
                        throw new InvalidDataException(UiLanguage.Text("El archivo de actualización está incompleto."));
                    cancel.ThrowIfCancellationRequested();
                    VerifyDigest(destination, update.Hash);
                    return;
                }
            }
            throw new InvalidDataException(UiLanguage.Text("GitHub no proporcionó una descarga válida."));
        }

        internal static void VerifyDigest(string path, string expected)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(UiLanguage.Text("El archivo de actualización no coincide con la huella publicada en GitHub."));
        }

        internal static bool IsDigest(string hash) { return hash != null && Digest.IsMatch(hash); }

        private static bool IsHttps(Uri url)
        {
            return url != null && url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.Port == 443 && url.UserInfo.Length == 0;
        }

        private static bool IsDownloadHost(Uri url)
        {
            if (!IsHttps(url)) return false;
            return url.Host == "github.com" || url.Host == "release-assets.githubusercontent.com" ||
                url.Host == "objects.githubusercontent.com" || url.Host == "github-releases.githubusercontent.com";
        }

        private static bool TryVersion(string tag, out Version version)
        {
            version = null;
            var match = ReleaseTag.Match(tag);
            Version parsed;
            if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out parsed)) return false;
            version = new Version(parsed.Major, parsed.Minor, parsed.Build, Math.Max(0, parsed.Revision));
            return true;
        }

        private static string Value(Dictionary<string, object> item, string key)
        {
            object value;
            return item.TryGetValue(key, out value) ? value as string ?? "" : "";
        }
    }
}
