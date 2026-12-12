using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace KristalLauncher
{
    internal sealed class GameProfileArtwork
    {
        private static readonly int[] Palette =
        {
            0x7DFF00, 0x00FF00, 0x00FF7D, 0x00FFFF, 0x007DFF, 0x0000FF, 0x7D00FF, 0xFF00FF,
            0xFF007D, 0xFF0000, 0xFF7D00, 0xFFFF00, 0xFFFFFF, 0xB900FF, 0xFFB900, 0x000000,
            0x00C8FF, 0xAFAFAF, 0x5A5A5A, 0xFF7D7D, 0x00AF4B, 0x007D7D, 0x004BAF, 0x4B00AF,
            0x7D007D, 0xAF004B, 0xAF4B00, 0x7D7D00, 0x4BAF00, 0xFF4B00, 0x963200, 0x966400,
            0x649600, 0x009664, 0x006496, 0x640096, 0x960064, 0x960000, 0x009600, 0x000096,
            0x7DFFAF, 0x7D7DFF, 0xFFFA7F, 0xFA7FFF, 0x00FFC0, 0x50320E, 0xCDA576, 0xB680FF,
            0xFF3A3A, 0x4D4D8F, 0x000A4C, 0xFDD4CE, 0xBEB5FF, 0x700000, 0x520200, 0x380106,
            0x804F4F, 0x7A3535, 0x512424, 0xA36246, 0x754936, 0x563528, 0xFFB972, 0xFFA040,
            0x66311E, 0x5B2700, 0x472000, 0xA77B4D, 0x6D5339, 0x513E2A, 0xFFFFC0, 0xFDE0A0,
            0xC0FFA0, 0xB1FF6D, 0xC0FFE0, 0x94FFE4, 0x43A18A, 0x316D5F, 0x265449, 0x006000,
            0x004000, 0x006060, 0x004040, 0xA0FFFF, 0x010770, 0x00496D, 0x00324C, 0x002638,
            0x5080AD, 0x335375, 0x233C56, 0xE0E0E0, 0x3D068C, 0x370860, 0x404040, 0x6F49A4,
            0x54367F, 0x422A63, 0xFCB5FF, 0xAF57AF, 0x824382, 0x5E315E, 0x808080, 0x66033E,
            0x470134, 0xD2FF32, 0x76BDFF
        };
        private const int White = 0xFFFFFF;
        private static readonly Regex Coordinates = new Regex(@"-?\d+(?:\.\d+)?", RegexOptions.CultureInvariant);

        internal readonly List<ProfileTile> Statistics = new List<ProfileTile>();
        internal readonly List<ProfileTile> Icons = new List<ProfileTile>();
        internal ImageSource Cube { get; private set; }

        internal static GameProfileArtwork Load(GameProfile profile, string gameDirectory, CancellationToken cancellation)
        {
            var artwork = new GameProfileArtwork();
            string resources = string.IsNullOrEmpty(gameDirectory) ? null : Path.Combine(gameDirectory, "Resources");
            var sheets = new Dictionary<string, SpriteSheet>();
            foreach (var statistic in profile.Statistics)
            {
                cancellation.ThrowIfCancellationRequested();
                SpriteSheet sheet;
                if (!sheets.TryGetValue(statistic.Sheet, out sheet))
                {
                    sheet = resources == null ? null : SpriteSheet.Load(Path.Combine(resources, statistic.Sheet));
                    sheets.Add(statistic.Sheet, sheet);
                }
                Rect bounds;
                var image = sheet == null ? null : sheet.Frame(statistic.Frame, out bounds);
                artwork.Statistics.Add(new ProfileTile(statistic.Name, statistic.Value, image));
            }

            foreach (var icon in profile.Icons)
            {
                cancellation.ThrowIfCancellationRequested();
                var image = resources == null ? null : RenderIcon(resources, icon, profile);
                artwork.Icons.Add(new ProfileTile(icon.Name, "#" + icon.Id.ToString(CultureInfo.InvariantCulture), image));
                if (icon.Prefix == "player")
                    artwork.Cube = image;
            }
            return artwork;
        }

        private static ImageSource RenderIcon(string resources, EquippedIcon icon, GameProfile profile)
        {
            string name = icon.Prefix + "_" + icon.Id.ToString("D2", CultureInfo.InvariantCulture);
            var sheet = SpriteSheet.Load(Path.Combine(resources, "icons", name));
            if (sheet == null)
                return null;

            bool articulated = icon.Prefix == "robot" || icon.Prefix == "spider";
            var parts = articulated ? ReadPose(resources, icon.Prefix, name, sheet.Scale) :
                new[] { new IconPart(name, Matrix.Identity, 0) };
            if (parts.Length == 0)
                return null;

            int primary = FindColor(profile.PrimaryColor, Palette[0]);
            int secondary = FindColor(profile.SecondaryColor, White);
            int glow = FindColor(profile.GlowColor.GetValueOrDefault(-1), secondary);
            if (glow == 0)
                glow = secondary == 0 ? White : secondary;

            var layers = new DrawingGroup();
            using (var context = layers.Open())
            {
                if (profile.Glow || primary == 0)
                    foreach (var part in parts)
                        DrawLayer(context, sheet, part, "_glow_001.png", glow);

                foreach (var part in parts)
                {
                    if (icon.Prefix == "bird")
                        DrawLayer(context, sheet, part, "_3_001.png", White);
                    DrawLayer(context, sheet, part, "_2_001.png", secondary);
                    DrawLayer(context, sheet, part, "_001.png", primary);
                    DrawLayer(context, sheet, part, "_extra_001.png", White);
                }
            }
            if (layers.Bounds.IsEmpty)
                return null;
            var image = new DrawingImage(layers);
            image.Freeze();
            return image;
        }

        private static void DrawLayer(DrawingContext context, SpriteSheet sheet, IconPart part, string suffix, int color)
        {
            Rect bounds;
            var sprite = sheet.Frame(part.Name + suffix, out bounds);
            if (sprite == null)
                return;

            context.PushTransform(new MatrixTransform(part.Transform));
            context.DrawImage(color == White ? sprite : Tint(sprite, color), bounds);
            context.Pop();
        }

        private static BitmapSource Tint(BitmapSource sprite, int color)
        {
            var source = new FormatConvertedBitmap(sprite, PixelFormats.Bgra32, null, 0);
            int stride = source.PixelWidth * 4;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            int red = color >> 16, green = (color >> 8) & 255, blue = color & 255;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)(pixels[i] * blue / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * green / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * red / 255);
            }
            var tinted = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            tinted.Freeze();
            return tinted;
        }

        private static IconPart[] ReadPose(string resources, string prefix, string icon, int scale)
        {
            string name = char.ToUpperInvariant(prefix[0]) + prefix.Substring(1);
            var document = ReadPlist(Path.Combine(resources, name + "_AnimDesc.plist"));
            var idle = Entries(Value(Value(document, "animationContainer"), name + "_idle_001.png"));
            var pose = new List<IconPart>();
            foreach (var sprite in idle.Values)
            {
                string texture = (string)Value(sprite, "texture");
                if (texture == null || texture.Length != prefix.Length + 14 || !texture.EndsWith("_001.png", StringComparison.Ordinal))
                    continue;
                string piece = texture.Substring(texture.Length - 11, 3);
                var position = Pair(Value(sprite, "position"), new Point());
                var size = Pair(Value(sprite, "scale"), new Point(1, 1));
                var flip = Pair(Value(sprite, "flipped"), new Point());
                double angle;
                int depth;
                double.TryParse((string)Value(sprite, "rotation"), NumberStyles.Float, CultureInfo.InvariantCulture, out angle);
                int.TryParse((string)Value(sprite, "zValue"), NumberStyles.Integer, CultureInfo.InvariantCulture, out depth);
                var transform = Matrix.Identity;
                transform.Scale(flip.X == 0 ? size.X : -size.X, flip.Y == 0 ? size.Y : -size.Y);
                transform.Rotate(angle);
                transform.Translate(position.X * scale, -position.Y * scale);
                pose.Add(new IconPart(icon + piece, transform, depth));
            }
            return pose.OrderBy(part => part.Depth).ToArray();
        }

        private static int FindColor(int index, int fallback)
        {
            return index >= 0 && index < Palette.Length ? Palette[index] : fallback;
        }

        private static XElement ReadPlist(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > 12 * 1024 * 1024)
                    return null;
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 12 * 1024 * 1024 };
                using (var input = new StringReader(File.ReadAllText(path).TrimStart()))
                using (var reader = XmlReader.Create(input, settings))
                    return XDocument.Load(reader).Root.Element("dict");
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is XmlException || error is UnauthorizedAccessException)) throw;
                return null;
            }
        }

        private static XElement Value(XElement dict, string key)
        {
            if (dict == null)
                return null;
            var entry = dict.Elements("key").FirstOrDefault(element => element.Value == key);
            return entry == null ? null : entry.ElementsAfterSelf().FirstOrDefault();
        }

        private static Dictionary<string, XElement> Entries(XElement dict)
        {
            var entries = new Dictionary<string, XElement>(StringComparer.Ordinal);
            if (dict != null)
                foreach (var key in dict.Elements("key"))
                    entries[key.Value] = key.ElementsAfterSelf().FirstOrDefault();
            return entries;
        }

        private static Point Pair(XElement element, Point fallback)
        {
            if (element == null)
                return fallback;
            var matches = Coordinates.Matches(element.Value);
            return matches.Count == 2 ? new Point(ReadCoordinate(matches[0]), ReadCoordinate(matches[1])) : fallback;
        }

        private static double ReadCoordinate(Match match)
        {
            return double.Parse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private sealed class IconPart
        {
            internal readonly string Name;
            internal readonly Matrix Transform;
            internal readonly int Depth;

            internal IconPart(string name, Matrix transform, int depth)
            {
                Name = name;
                Transform = transform;
                Depth = depth;
            }
        }

        private sealed class SpriteSheet
        {
            private readonly BitmapSource texture;
            private readonly Dictionary<string, XElement> frames;
            internal readonly int Scale;

            private SpriteSheet(BitmapSource texture, Dictionary<string, XElement> frames, int scale)
            {
                this.texture = texture;
                this.frames = frames;
                Scale = scale;
            }

            internal static SpriteSheet Load(string path)
            {
                return Load(path + "-hd", 2) ?? Load(path, 1);
            }

            private static SpriteSheet Load(string path, int scale)
            {
                var frames = Value(ReadPlist(path + ".plist"), "frames");
                if (frames == null)
                    return null;
                try
                {
                    using (var input = File.OpenRead(path + ".png"))
                    {
                        var image = BitmapFrame.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        image.Freeze();
                        return new SpriteSheet(image, Entries(frames), scale);
                    }
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException ||
                        error is NotSupportedException || error is FormatException)) throw;
                    return null;
                }
            }

            internal BitmapSource Frame(string name, out Rect bounds)
            {
                bounds = Rect.Empty;
                XElement frame;
                if (!frames.TryGetValue(name, out frame))
                    return null;
                var region = (string)(Value(frame, "textureRect") ?? Value(frame, "frame"));
                if (region == null)
                    return null;
                var values = Coordinates.Matches(region);
                if (values.Count != 4)
                    return null;

                int x = (int)ReadCoordinate(values[0]), y = (int)ReadCoordinate(values[1]);
                int width = (int)ReadCoordinate(values[2]), height = (int)ReadCoordinate(values[3]);
                var rotation = Value(frame, "textureRotated") ?? Value(frame, "rotated");
                bool rotated = rotation != null && rotation.Name.LocalName == "true";
                int storedWidth = rotated ? height : width, storedHeight = rotated ? width : height;
                if (x < 0 || y < 0 || storedWidth < 1 || storedHeight < 1 ||
                    x > texture.PixelWidth - storedWidth || y > texture.PixelHeight - storedHeight)
                    return null;

                var offset = Pair(Value(frame, "spriteOffset") ?? Value(frame, "offset"), new Point());
                bounds = new Rect(offset.X - width / 2.0, -offset.Y - height / 2.0, width, height);
                var cropped = new CroppedBitmap(texture, new Int32Rect(x, y, storedWidth, storedHeight));
                BitmapSource result = rotated ? (BitmapSource)new TransformedBitmap(cropped, new RotateTransform(-90)) : cropped;
                result.Freeze();
                return result;
            }
        }
    }

    internal sealed class ProfileTile
    {
        public string Label { get; private set; }
        public string Value { get; private set; }
        public ImageSource Graphic { get; private set; }

        internal ProfileTile(string label, string value, ImageSource graphic)
        {
            Label = label;
            Value = value;
            Graphic = graphic;
        }
    }
}
