using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class WorkshopPack : INotifyPropertyChanged
    {
        public int Id { get; internal set; }
        public string Name { get; internal set; }
        public string Creator { get; internal set; }
        public string Version { get; internal set; }
        public string GameVersion { get; internal set; }
        public string Description { get; internal set; }
        public long Downloads { get; internal set; }
        public bool Featured { get; internal set; }
        public BitmapSource Cover { get; private set; }
        public bool IsInstalled { get; private set; }
        public bool HasUpdate { get; private set; }
        public bool CanDownload { get { return !downloadQueued && (!IsInstalled || HasUpdate) && DownloadAddress != null && installationReady; } }
        public string ActionText { get { return UiLanguage.Text(downloadQueued ? "En cola" : HasUpdate ? "Actualizar" : IsInstalled ? "Instalado" : "Descargar"); } }
        public string Details { get { return Creator + "  ·  " + Version; } }
        public string Compatibility { get { return string.IsNullOrEmpty(GameVersion) ? UiLanguage.Text("versión desconocida") :
            string.Equals(GameVersion, "Any", StringComparison.OrdinalIgnoreCase) ? UiLanguage.Text("Todas las versiones") : "GD " + GameVersion; } }
        public string DownloadLabel { get { return UiLanguage.Format("{0:N0} descargas", Downloads); } }
        internal Uri CoverAddress, DownloadAddress;
        internal List<Uri> PreviewAddresses = new List<Uri>();
        private bool installationReady, downloadQueued;

        internal string FileName
        {
            get
            {
                string cleaned = new string(Name.Select(letter => Path.GetInvalidFileNameChars().Contains(letter) ? '_' : letter).ToArray());
                cleaned = cleaned.Trim().TrimEnd('.');
                if (cleaned.Length > 96) cleaned = cleaned.Substring(0, 96).TrimEnd('.', ' ');
                if (cleaned.Length != 0)
                {
                    try { return TexturePackLibrary.SafeName(cleaned + ".zip"); }
                    catch (InvalidDataException) { }
                }
                return "Workshop-" + Id.ToString(CultureInfo.InvariantCulture) + ".zip";
            }
        }

        internal void ShowCover(BitmapSource image) { Cover = image; Notify("Cover"); }
        internal void ShowInstalled(TexturePack installed, bool ready, bool queued = false)
        {
            bool value = installed != null;
            bool update = value && installed.CanUpdateFrom(this);
            if (IsInstalled == value && HasUpdate == update && installationReady == ready && downloadQueued == queued) return;
            IsInstalled = value;
            HasUpdate = update;
            installationReady = ready;
            downloadQueued = queued;
            Notify("IsInstalled");
            Notify("HasUpdate");
            Notify("CanDownload");
            Notify("ActionText");
        }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string name)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    internal sealed class WorkshopPage
    {
        internal readonly List<WorkshopPack> Packs = new List<WorkshopPack>();
        internal int PageCount, Total;
        internal bool CountKnown;
    }

    internal static class TextureWorkshop
    {
        private const string Host = "textureworkshop.xyz";
        private const string Endpoint = "https://" + Host + "/api/";
        private const int JsonLimit = 2 * 1024 * 1024;
        private const int CoverLimit = 8 * 1024 * 1024;
        private static readonly Regex ImageLink = new Regex(@"!\[(?<alt>[^\]]*)\]\((?<url>https?://[^\s\)]+)(?:\s+""[^""]*"")?\)", RegexOptions.IgnoreCase);
        private static readonly Regex BareLink = new Regex(@"https?://[^\s<>\)\]]+", RegexOptions.IgnoreCase);
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, SslProtocols = SslProtocols.Tls12
        }) { Timeout = TimeSpan.FromSeconds(20) };

        static TextureWorkshop()
        {
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("KristalLauncher/" + typeof(TextureWorkshop).Assembly.GetName().Version.ToString(3));
        }

        internal static async Task<WorkshopPage> Browse(int page, string search, string sort, string version, CancellationToken cancel)
        {
            string query = "?page=" + page.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(search)) query += "&search=" + Uri.EscapeDataString(search.Trim());
            if (!string.IsNullOrWhiteSpace(version)) query += "&version=" + Uri.EscapeDataString(version);
            string listQuery = query;
            if (sort == "featured" || sort == "downloads" || sort == "recent") listQuery += "&sort=" + sort;
            string countQuery = query + (sort == "featured" ? "&featured=1" : "");
            var pageTask = ReadJson(new Uri(Endpoint + "v2/tws/getTPs" + listQuery), cancel);
            var countTask = ReadCount(new Uri(Endpoint + "v1/tws/getTPsCount" + countQuery), cancel);
            object json = await pageTask.ConfigureAwait(false);
            WorkshopPage result = ParsePage(json);
            var count = await countTask.ConfigureAwait(false);
            if (count != null)
            {
                result.Total = count[0];
                result.PageCount = Math.Max(1, count[1]);
                result.CountKnown = true;
            }
            return result;
        }

        internal static async Task<List<WorkshopPack>> ReadCatalog(CancellationToken cancel)
        {
            var first = await Browse(1, null, null, null, cancel).ConfigureAwait(false);
            var packs = first.Packs.ToDictionary(pack => pack.Id);
            int limit = first.CountKnown ? Math.Min(first.PageCount, 200) : 200;
            for (int page = 2; page <= limit && packs.Count > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                if (!first.CountKnown && page == 2 && first.Packs.Count < 10) break;
                int batch = first.CountKnown ? Math.Min(4, limit - page + 1) : 1;
                var requests = Enumerable.Range(page, batch).Select(async number => ParsePage(await ReadJson(
                    new Uri(Endpoint + "v2/tws/getTPs?page=" + number.ToString(CultureInfo.InvariantCulture)), cancel).ConfigureAwait(false))).ToArray();
                var results = await Task.WhenAll(requests).ConfigureAwait(false);
                int count = packs.Count;
                foreach (var result in results)
                foreach (var pack in result.Packs) packs[pack.Id] = pack;
                if (!first.CountKnown && (results[0].Packs.Count < 10 || count == packs.Count)) break;
                page += batch;
            }
            return packs.Values.ToList();
        }

        internal static bool IsNewer(string offered, string installed)
        {
            return GeodeUpdates.IsNewer(NormalizeVersion(offered), NormalizeVersion(installed));
        }

        private static string NormalizeVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string trimmed = value.Trim().TrimStart('v', 'V');
            var match = Regex.Match(trimmed, @"\A(?<core>[0-9]+(?:\.[0-9]+){0,2})(?<suffix>[-+].*)?\z");
            if (!match.Success) return trimmed;
            string core = match.Groups["core"].Value;
            while (core.Count(character => character == '.') < 2) core += ".0";
            return core + match.Groups["suffix"].Value;
        }

        internal static WorkshopPage ParsePage(object json)
        {
            var page = new WorkshopPage();
            IEnumerable<object> rows;
            var map = json as Dictionary<string, object>;
            if (map != null) rows = map.OrderBy(pair => Position(pair.Key)).Select(pair => pair.Value);
            else if (json is object[]) rows = (object[])json;
            else throw new InvalidDataException(UiLanguage.Text("Texture Workshop devolvió un catálogo no válido."));
            var seen = new HashSet<int>();
            foreach (var row in rows.OfType<Dictionary<string, object>>())
            {
                int id;
                string name = Text(row, "packName");
                if (!int.TryParse(Value(row, "packID"), NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
                    id < 1 || name.Length == 0 || !seen.Add(id)) continue;
                long downloads;
                long.TryParse(Value(row, "packDownloads"), NumberStyles.None, CultureInfo.InvariantCulture, out downloads);
                var pack = new WorkshopPack
                {
                    Id = id, Name = name, Creator = Text(row, "packCreator"), Version = Text(row, "packVersion"),
                    GameVersion = Text(row, "gdVersion"), Downloads = Math.Max(0, downloads), Featured = Value(row, "packFeature") == "1",
                    CoverAddress = NormalizeLink(Text(row, "packLogo")), DownloadAddress = NormalizeLink(Text(row, "downloadLink"))
                };
                string description = Text(row, "packDescription").Replace("\\r\\n", "\n").Replace("\\n", "\n");
                if (pack.CoverAddress != null) pack.PreviewAddresses.Add(pack.CoverAddress);
                foreach (Match match in ImageLink.Matches(description)) AddPreview(pack, match.Groups["url"].Value);
                foreach (Match match in BareLink.Matches(description))
                {
                    Uri image = NormalizeLink(match.Value);
                    if (image != null && new[] { ".png", ".jpg", ".jpeg", ".webp" }.Contains(Path.GetExtension(image.AbsolutePath), StringComparer.OrdinalIgnoreCase))
                        AddPreview(pack, match.Value);
                }
                foreach (string key in new[] { "packPreview", "previews", "screenshots", "previewImages" })
                {
                    object raw;
                    if (!row.TryGetValue(key, out raw)) continue;
                    if (raw is string) AddPreview(pack, (string)raw);
                    else if (raw is object[])
                        foreach (var image in (object[])raw)
                            if (image is string) AddPreview(pack, (string)image);
                            else if (image is Dictionary<string, object>) AddPreview(pack, Text((Dictionary<string, object>)image, "url"));
                }
                pack.Description = ImageLink.Replace(description, match => match.Groups["alt"].Value).Trim();
                page.Packs.Add(pack);
            }
            if (page.Packs.Count == 0 && map != null && map.Count != 0)
                throw new InvalidDataException(UiLanguage.Text("Texture Workshop devolvió un catálogo no válido."));
            return page;
        }

        private static void AddPreview(WorkshopPack pack, string value)
        {
            Uri address = NormalizeLink(value);
            if (address != null && pack.PreviewAddresses.Count < 12 && !pack.PreviewAddresses.Contains(address))
                pack.PreviewAddresses.Add(address);
        }

        internal static Uri NormalizeLink(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return null;
            if (uri.Scheme == Uri.UriSchemeHttp && string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
                uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            return SafeAddress(uri) ? uri : null;
        }

        private static bool SafeAddress(Uri uri)
        {
            IPAddress ip;
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
                !uri.IsLoopback && uri.Host.Contains(".") && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
                !IPAddress.TryParse(uri.Host, out ip);
        }

        internal static async Task<BitmapSource> LoadImage(Uri uri, int width, CancellationToken cancel)
        {
            if (uri == null) return null;
            byte[] bytes = await ReadBytes(uri, CoverLimit, cancel).ConfigureAwait(false);
            int nativeWidth;
            using (var stream = new MemoryStream(bytes, false))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                var frame = decoder.Frames[0];
                if (frame.PixelWidth < 1 || frame.PixelHeight < 1 || frame.PixelWidth > 4096 || frame.PixelHeight > 4096)
                    return null;
                nativeWidth = frame.PixelWidth;
            }
            using (var stream = new MemoryStream(bytes, false))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = Math.Min(width, nativeWidth);
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private static async Task<int[]> ReadCount(Uri url, CancellationToken cancel)
        {
            try
            {
                var data = await ReadJson(url, cancel).ConfigureAwait(false) as Dictionary<string, object>;
                int total, pages;
                if (data != null && Value(data, "success") == "True" &&
                    int.TryParse(Value(data, "count"), out total) && total >= 0 &&
                    int.TryParse(Value(data, "pageCount"), out pages) && pages >= 0)
                    return new[] { total, pages };
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                cancel.ThrowIfCancellationRequested();
            }
            return null;
        }

        private static async Task<object> ReadJson(Uri address, CancellationToken cancel)
        {
            byte[] bytes = await ReadBytes(address, JsonLimit, cancel).ConfigureAwait(false);
            return new JavaScriptSerializer { MaxJsonLength = JsonLimit }.DeserializeObject(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'));
        }

        private static async Task<byte[]> ReadBytes(Uri address, int limit, CancellationToken cancel)
        {
            for (int redirects = 0; redirects <= 4; redirects++)
            {
                if (!SafeAddress(address)) throw new InvalidDataException(UiLanguage.Text("El enlace del catálogo no es válido."));
                using (var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        var location = response.Headers.Location;
                        if (location == null) break;
                        address = location.IsAbsoluteUri ? location : new Uri(address, location);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength.GetValueOrDefault() > limit)
                        throw new InvalidDataException(UiLanguage.Text("La respuesta de Texture Workshop es demasiado grande."));
                    using (cancel.Register(() => response.Dispose()))
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var result = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        int read;
                        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false)) != 0)
                        {
                            if (result.Length + read > limit) throw new InvalidDataException(UiLanguage.Text("La respuesta de Texture Workshop es demasiado grande."));
                            result.Write(buffer, 0, read);
                        }
                        return result.ToArray();
                    }
                }
            }
            throw new InvalidDataException(UiLanguage.Text("El enlace del catálogo no es válido."));
        }

        private static int Position(string key)
        {
            int number;
            return int.TryParse(key, out number) ? number : int.MaxValue;
        }
        private static string Text(Dictionary<string, object> row, string key)
        {
            object value;
            return row.TryGetValue(key, out value) ? value as string ?? "" : "";
        }
        private static string Value(Dictionary<string, object> row, string key)
        {
            object value;
            return row.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }
        internal static bool Expected(Exception error)
        {
            return TexturePackLibrary.Expected(error) || error is HttpRequestException || error is OperationCanceledException ||
                error is FormatException || error is System.Runtime.InteropServices.COMException;
        }
    }
}
