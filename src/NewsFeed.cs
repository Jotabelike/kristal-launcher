using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KristalLauncher
{
    internal sealed class NewsFeed
    {
        private const string FeedFile = "news.dat";
        private const int MaxFeedBytes = 512 * 1024;
        private const int MaxArticleImageBytes = 2 * 1024 * 1024;
        private static readonly Uri NewsAddress = new Uri("https://geometrydashfiles.b-cdn.net/news/");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslProtocols = SslProtocols.Tls12
        });
        private static readonly Regex ImageFile = new Regex(@"^[A-Za-z0-9_-]+\.(?:png|jpe?g)$", RegexOptions.IgnoreCase);
        private static readonly Regex ColorTag = new Regex(@"</?c[a-z]{0,3}>", RegexOptions.IgnoreCase);
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private readonly string gameNewsFolder;
        private readonly string launcherNewsFolder;
        private readonly Func<string, int, Task<byte[]>> download;

        internal NewsFeed()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeometryDash", "news"),
                   Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kristal Launcher", "news"))
        {
        }

        internal NewsFeed(string gameNewsFolder, string launcherNewsFolder, Func<string, int, Task<byte[]>> download = null)
        {
            this.gameNewsFolder = gameNewsFolder;
            this.launcherNewsFolder = launcherNewsFolder;
            this.download = download ?? DownloadAsync;
        }

        internal NewsSnapshot ReadCached()
        {
            var launcher = Parse(ReadFile(launcherNewsFolder, FeedFile, MaxFeedBytes));
            var game = Parse(ReadFile(gameNewsFolder, FeedFile, MaxFeedBytes));
            return launcher == null || (game != null && game.Version > launcher.Version) ? game : launcher;
        }

        internal async Task<NewsSnapshot> CheckForUpdatesAsync(int version)
        {
            byte[] stamp = await download("news_version.txt", 128).ConfigureAwait(false);
            int advertised;
            if (stamp == null || !int.TryParse(Encoding.UTF8.GetString(stamp).Trim('\uFEFF', ' ', '\r', '\n', '\t'),
                NumberStyles.None, CultureInfo.InvariantCulture, out advertised) || advertised <= version)
                return null;

            byte[] bytes = await download(FeedFile, MaxFeedBytes).ConfigureAwait(false);
            var updated = Parse(bytes);
            if (updated == null || updated.Version < advertised)
                return null;

            var cached = ReadCached();
            if (cached == null || updated.Version > cached.Version)
                SaveFile(FeedFile, bytes);
            return updated;
        }

        internal async Task<byte[]> LoadImageAsync(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !ImageFile.IsMatch(fileName))
                return null;

            byte[] bytes = await Task.Run(() => ReadFile(gameNewsFolder, fileName, MaxArticleImageBytes) ??
                ReadFile(launcherNewsFolder, fileName, MaxArticleImageBytes)).ConfigureAwait(false);
            if (bytes != null)
                return bytes;

            bytes = await download(fileName, MaxArticleImageBytes).ConfigureAwait(false);
            if (bytes != null)
                await Task.Run(() => SaveFile(fileName, bytes)).ConfigureAwait(false);
            return bytes;
        }

        internal static NewsSnapshot Parse(byte[] bytes)
        {
            if (bytes == null)
                return null;

            try
            {
                string content;
                using (var input = new MemoryStream(DecodeBase64(Utf8.GetString(bytes))))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                {
                    byte[] decoded = ReadBounded(gzip, 2 * 1024 * 1024);
                    if (decoded == null)
                        return null;
                    content = Utf8.GetString(decoded);
                }

                string[] records = content.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                if (records.Length == 0)
                    return null;

                var header = records[0].Split(',');
                int version;
                int total;
                if (header.Length != 2 || !int.TryParse(header[0], out version) || version < 1 ||
                    !int.TryParse(header[1], out total) || total != records.Length - 1)
                    return null;

                var articles = new List<NewsArticle>();
                var ids = new HashSet<int>();
                for (int i = 1; i < records.Length; i++)
                {
                    var article = ReadArticle(records[i]);
                    if (article == null)
                        return null;
                    if (ids.Add(article.Id))
                        articles.Add(article);
                }
                return new NewsSnapshot(version, articles);
            }
            catch (FormatException) { return null; }
            catch (DecoderFallbackException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
        }

        private static NewsArticle ReadArticle(string record)
        {
            var fields = new Dictionary<string, string>();
            foreach (string field in record.Split(';'))
            {
                int separator = field.IndexOf(':');
                if (separator > 0)
                    fields[field.Substring(0, separator)] = field.Substring(separator + 1);
            }

            string idField, date, title, content;
            int id;
            if (!fields.TryGetValue("1", out idField) || !int.TryParse(idField, out id) ||
                !fields.TryGetValue("2", out date) || !fields.TryGetValue("3", out title))
                return null;

            var article = new NewsArticle(id, ReadText(title), ReadText(date));
            if (!fields.TryGetValue("4", out content))
                return article;

            foreach (string item in content.Split('~'))
            {
                string[] parts = item.Split(',');
                if (parts.Length < 2)
                    continue;

                switch (parts[0])
                {
                    case "0":
                        article.Paragraphs.Add(ReadText(parts[1]));
                        break;
                    case "1":
                        if (article.Image == null && ImageFile.IsMatch(parts[1]))
                            article.Image = parts[1];
                        if (parts.Length >= 6)
                            article.AddLink(parts[5], UiLanguage.Text(parts[4] == "1" ? "Ver video" : "Abrir enlace"));
                        break;
                    case "2":
                        if (parts.Length >= 3)
                            article.AddLink(parts[2], ReadText(parts[1]));
                        break;
                }
            }

            return article;
        }

        internal static string ReadText(string encoded)
        {
            return ColorTag.Replace(Utf8.GetString(DecodeBase64(encoded)), string.Empty)
                .Replace(":eyes:", "👀").Replace(":party:", "🎉");
        }

        private static byte[] DecodeBase64(string encoded)
        {
            encoded = encoded.Trim().Replace('-', '+').Replace('_', '/');
            int remainder = encoded.Length % 4;
            if (remainder == 2 || remainder == 3)
                encoded = encoded.PadRight(encoded.Length + 4 - remainder, '=');
            return Convert.FromBase64String(encoded);
        }

        private static async Task<byte[]> DownloadAsync(string name, int limit)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            {
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(NewsAddress, name)))
                    {
                        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                        using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                            .ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
                                return null;
                            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var output = new MemoryStream())
                            {
                                var buffer = new byte[8192];
                                int count;
                                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                                {
                                    if (output.Length + count > limit)
                                        return null;
                                    output.Write(buffer, 0, count);
                                }
                                return output.ToArray();
                            }
                        }
                    }
                }
                catch (HttpRequestException) { return null; }
                catch (OperationCanceledException) { return null; }
                catch (IOException) { return null; }
            }
        }

        private static byte[] ReadFile(string folder, string name, int limit)
        {
            try
            {
                using (var stream = new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                    return stream.Length <= limit ? ReadBounded(stream, limit) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static byte[] ReadBounded(Stream stream, int limit)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + count > limit)
                        return null;
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private void SaveFile(string name, byte[] bytes)
        {
            string file = Path.Combine(launcherNewsFolder, name);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(launcherNewsFolder);
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(file))
                    File.Replace(temporary, file, null);
                else
                    File.Move(temporary, file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal sealed class NewsSnapshot
    {
        internal readonly int Version;
        internal readonly List<NewsArticle> Articles;

        internal NewsSnapshot(int version, List<NewsArticle> articles)
        {
            Version = version;
            Articles = articles;
        }
    }

    internal sealed class NewsArticle
    {
        internal readonly int Id;
        internal readonly string Title;
        internal readonly string Date;
        internal readonly List<string> Paragraphs = new List<string>();
        internal readonly List<NewsLink> Links = new List<NewsLink>();
        internal string Image;

        internal NewsArticle(int id, string title, string date)
        {
            Id = id;
            Title = title;
            Date = date;
        }

        internal void AddLink(string encoded, string title)
        {
            Uri address;
            if (Uri.TryCreate(NewsFeed.ReadText(encoded), UriKind.Absolute, out address) &&
                address.Scheme == Uri.UriSchemeHttps && !string.IsNullOrWhiteSpace(address.Host) &&
                !Links.Exists(link => link.Address == address))
                Links.Add(new NewsLink(string.IsNullOrWhiteSpace(title) ? UiLanguage.Text("Abrir enlace") : title, address));
        }
    }

    internal sealed class NewsLink
    {
        internal readonly string Title;
        internal readonly Uri Address;

        internal NewsLink(string title, Uri address)
        {
            Title = title;
            Address = address;
        }
    }
}
