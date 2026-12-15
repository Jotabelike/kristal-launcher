using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace KristalLauncher
{
    internal sealed class MusicTrack : INotifyPropertyChanged
    {
        private bool favorite;
        private bool current;
        private bool playing;

        public int Id { get; internal set; }
        public string Title { get; internal set; }
        public string Artist { get; internal set; }
        public ImageSource Cover { get; internal set; }
        public bool IsFavorite { get { return favorite; } internal set { Set(ref favorite, value, "IsFavorite"); } }
        public bool IsCurrent { get { return current; } internal set { Set(ref current, value, "IsCurrent"); } }
        public bool IsPlaying { get { return playing; } internal set { Set(ref playing, value, "IsPlaying"); } }
        internal string FilePath;
        internal DateTime Downloaded;

        public event PropertyChangedEventHandler PropertyChanged;

        private void Set(ref bool field, bool value, string property)
        {
            if (field == value)
                return;
            field = value;
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs(property));
        }
    }

    internal static class MusicLibrary
    {
        private const int SaveLimit = 64 * 1024 * 1024;
        private const int TagLimit = 2 * 1024 * 1024;
        private static readonly ImageSource DefaultCover = MakeDefaultCover();

        internal static string SaveDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeometryDash");
        }

        internal static List<MusicTrack> Read(string saveDirectory, string gameDirectory, CancellationToken cancel)
        {
            var tracks = new Dictionary<int, MusicTrack>();
            foreach (string root in SongFolders(saveDirectory, gameDirectory))
            {
                try
                {
                    foreach (var file in new DirectoryInfo(root).EnumerateFiles())
                    {
                        cancel.ThrowIfCancellationRequested();
                        string extension = file.Extension.ToLowerInvariant();
                        int id;
                        if ((extension != ".mp3" && extension != ".ogg" && extension != ".wav") ||
                            !int.TryParse(Path.GetFileNameWithoutExtension(file.Name), NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
                            id <= 0 || file.Length == 0)
                            continue;

                        MusicTrack previous;
                        if (tracks.TryGetValue(id, out previous) && previous.Downloaded >= file.LastWriteTimeUtc)
                            continue;
                        tracks[id] = new MusicTrack { Id = id, FilePath = file.FullName, Downloaded = file.LastWriteTimeUtc };
                    }
                }
                catch (Exception error) { if (!ReadError(error) || root == saveDirectory && Directory.Exists(root)) throw; }
            }

            if (tracks.Count == 0)
                return new List<MusicTrack>();
            ReadSavedNames(Path.Combine(saveDirectory, "CCGameManager.dat"), tracks, cancel);
            foreach (MusicTrack track in tracks.Values)
            {
                cancel.ThrowIfCancellationRequested();
                if (Path.GetExtension(track.FilePath).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                    ReadId3(track);
                track.Title = track.Title ?? UiLanguage.Format("Pista #{0}", track.Id);
                track.Artist = track.Artist ?? UiLanguage.Text("Artista desconocido");
                track.Cover = track.Cover ?? DefaultCover;
            }
            return tracks.Values.OrderByDescending(track => track.Downloaded).ToList();
        }

        private static IEnumerable<string> SongFolders(string saves, string game)
        {
            yield return saves;
            if (game != null)
                yield return Path.Combine(game, "Resources", "songs");
        }

        private static void ReadSavedNames(string path, Dictionary<int, MusicTrack> tracks, CancellationToken cancel)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var input = new BinaryReader(file))
                {
                    if (file.Length <= 0 || file.Length > SaveLimit)
                        return;
                    byte[] encoded = input.ReadBytes((int)file.Length);
                    if (encoded.Length == 0)
                        return;
                    if (encoded[0] == '<')
                    {
                        using (var xml = new MemoryStream(encoded, false)) ReadSongDictionary(xml, tracks, cancel);
                        return;
                    }

                    for (int i = 0; i < encoded.Length; i++) encoded[i] ^= 11;
                    string base64 = Encoding.ASCII.GetString(encoded).Replace('-', '+').Replace('_', '/').Trim();
                    base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
                    using (var zipped = new MemoryStream(Convert.FromBase64String(base64), false))
                    using (var xml = new GZipStream(zipped, CompressionMode.Decompress))
                        ReadSongDictionary(xml, tracks, cancel);
                }
            }
            catch (Exception error) { if (!ReadError(error) && !(error is FormatException) && !(error is XmlException)) throw; }
        }

        private static void ReadSongDictionary(Stream input, Dictionary<int, MusicTrack> tracks, CancellationToken cancel)
        {
            using (var xml = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersInDocument = 192L * 1024 * 1024
            }))
            {
                while (!xml.EOF)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (xml.NodeType != XmlNodeType.Element || xml.Depth != 2 || xml.Name != "k")
                    {
                        xml.Read();
                        continue;
                    }

                    if (xml.ReadElementContentAsString() != "MDLM_001")
                    {
                        xml.MoveToContent();
                        xml.Skip();
                        continue;
                    }

                    xml.MoveToContent();
                    if (xml.Name != "d" && xml.Name != "dict")
                        return;
                    var entries = (XElement)XNode.ReadFrom(xml);
                    foreach (var song in entries.Elements().Where(element => element.Name.LocalName == "d" || element.Name.LocalName == "dict"))
                    {
                        int id;
                        MusicTrack track;
                        if (int.TryParse(Field(song, "1"), NumberStyles.None, CultureInfo.InvariantCulture, out id) && tracks.TryGetValue(id, out track))
                        {
                            track.Title = Field(song, "2");
                            track.Artist = Field(song, "4");
                        }
                    }
                    return;
                }
            }
        }

        private static string Field(XElement song, string key)
        {
            var element = song.Elements("k").FirstOrDefault(item => item.Value == key);
            var value = element == null ? null : element.ElementsAfterSelf().FirstOrDefault();
            return value == null ? null : CleanText(value.Value);
        }

        private static void ReadId3(MusicTrack track)
        {
            try
            {
                using (var file = new FileStream(track.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new BinaryReader(file))
                {
                    byte[] header = reader.ReadBytes(10);
                    if (header.Length != 10 || Encoding.ASCII.GetString(header, 0, 3) != "ID3" ||
                        (header[3] != 3 && header[3] != 4) || (header[5] & 0xC0) != 0)
                        return;
                    int size = ReadFrameSize(header, 6, true);
                    if (size <= 0 || size > TagLimit || size > file.Length - 10)
                        return;
                    byte[] tag = reader.ReadBytes(size);
                    for (int offset = 0; offset <= tag.Length - 10 && tag[offset] != 0; )
                    {
                        string key = Encoding.ASCII.GetString(tag, offset, 4);
                        int length = ReadFrameSize(tag, offset + 4, header[3] == 4);
                        bool plain = tag[offset + 9] == 0;
                        offset += 10;
                        if (length <= 0 || length > tag.Length - offset)
                            break;
                        if (plain && key == "TIT2" && track.Title == null)
                            track.Title = DecodeText(tag, offset, length);
                        if (plain && key == "TPE1" && track.Artist == null)
                            track.Artist = DecodeText(tag, offset, length);
                        if (plain && key == "APIC" && track.Cover == null)
                            track.Cover = DecodeCover(tag, offset, length);
                        offset += length;
                    }
                }
            }
            catch (Exception error) { if (!ReadError(error) && !(error is ArgumentException) && !(error is NotSupportedException)) throw; }
        }

        private static int ReadFrameSize(byte[] data, int offset, bool syncSafe)
        {
            int size = 0;
            for (int i = 0; i < 4; i++)
                size = syncSafe ? (size << 7) | (data[offset + i] & 127) : (size << 8) | data[offset + i];
            return size;
        }

        private static string DecodeText(byte[] data, int offset, int length)
        {
            if (length < 2 || data[offset] > 3)
                return null;
            Encoding[] encodings = { Encoding.GetEncoding(28591), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8 };
            Encoding encoding = encodings[data[offset]];
            if (data[offset] == 1 && length > 2 && data[offset + 1] == 0xFE && data[offset + 2] == 0xFF)
                encoding = Encoding.BigEndianUnicode;
            return CleanText(encoding.GetString(data, offset + 1, length - 1).Trim('\0', '\uFEFF'));
        }

        private static ImageSource DecodeCover(byte[] data, int offset, int length)
        {
            int end = offset + length;
            int type = Array.IndexOf(data, (byte)0, offset + 1, length - 1) + 1;
            if (type <= offset + 1 || type + 1 >= end)
                return null;

            int delimiter = data[offset] == 1 || data[offset] == 2 ? 2 : 1;
            int start = type + 1;
            for (; start + delimiter <= end; start += delimiter)
                if (data[start] == 0 && (delimiter == 1 || data[start + 1] == 0)) break;
            start += delimiter;
            if (end - start < 8 || (data[start] != 0xFF && data[start] != 0x89))
                return null;

            try
            {
                using (var image = new MemoryStream(data, start, end - start, false))
                {
                    var cover = new BitmapImage();
                    cover.BeginInit();
                    cover.CacheOption = BitmapCacheOption.OnLoad;
                    cover.DecodePixelWidth = 240;
                    cover.StreamSource = image;
                    cover.EndInit();
                    cover.Freeze();
                    return cover;
                }
            }
            catch (Exception error) { if (!ReadError(error) && !(error is ArgumentException) && !(error is NotSupportedException)) throw; }
            return null;
        }

        private static ImageSource MakeDefaultCover()
        {
            const int size = 180;
            var graphic = new DrawingGroup();
            using (DrawingContext drawing = graphic.Open())
            {
                var bounds = new Rect(0, 0, size, size);
                var tint = new LinearGradientBrush(Color.FromRgb(51, 125, 128), Color.FromRgb(39, 46, 87), new Point(0.025, 0.02), new Point(0.95, 0.98));
                drawing.DrawRectangle(tint, null, bounds);
                var center = new Point(90, 90);
                var halo = new RadialGradientBrush(Color.FromArgb(36, 209, 239, 255), Color.FromArgb(0, 209, 239, 255));
                drawing.DrawEllipse(halo, null, center, 71, 71);
                var ring = new Pen(new SolidColorBrush(Color.FromArgb(51, 221, 242, 255)), 1.25);
                foreach (int radius in new[] { 28, 37, 46, 56, 66 })
                    drawing.DrawEllipse(null, ring, center, radius, radius);

                var note = Geometry.Parse("M 85,99 V 80 L 102,75 V 94 M 85,98 C 83,94 75,97 75,102 C 75,107 85,105 85,99 M 102,93 C 100,89 92,92 92,97 C 92,102 102,100 102,94");
                var stroke = new Pen(new SolidColorBrush(Color.FromRgb(231, 247, 255)), 2.9)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                drawing.DrawGeometry(null, stroke, note);
            }
            var image = new DrawingImage(graphic);
            image.Freeze();
            return image;
        }

        private static string CleanText(string value)
        {
            value = value.Trim();
            return value.Length == 0 ? null : value.Substring(0, Math.Min(240, value.Length));
        }

        internal static bool ReadError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is SecurityException;
        }
    }
}
