using System;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class AppearanceStore
    {
        private const int MaxImageEdge = 2560;
        private readonly string folder;
        private readonly string settingsFile;
        private readonly string wallpaperFile;

        internal AppearanceStore(string folder)
        {
            this.folder = folder;
            settingsFile = Path.Combine(folder, "appearance.txt");
            wallpaperFile = Path.Combine(folder, "wallpaper.png");
        }

        internal string[] ReadSettings()
        {
            return File.Exists(settingsFile) ? File.ReadAllLines(settingsFile) : new string[0];
        }

        internal void SaveSettings(string palette, int opacity, string customColor, bool glassEnabled, int blurStrength)
        {
            WriteFile(settingsFile, output =>
            {
                using (var writer = new StreamWriter(output))
                {
                    writer.WriteLine(palette);
                    writer.WriteLine(opacity.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine(customColor ?? string.Empty);
                    writer.WriteLine(glassEnabled);
                    writer.WriteLine(blurStrength.ToString(CultureInfo.InvariantCulture));
                }
            });
        }

        internal BitmapSource ReadWallpaper()
        {
            return File.Exists(wallpaperFile) ? DecodeImage(wallpaperFile) : null;
        }

        internal BitmapSource ImportWallpaper(string path)
        {
            BitmapSource image = DecodeImage(path);
            WriteFile(wallpaperFile, output =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(output);
            });
            return image;
        }

        internal void RemoveWallpaper()
        {
            File.Delete(wallpaperFile);
        }

        private static BitmapSource DecodeImage(string path)
        {
            using (var input = File.OpenRead(path))
            {
                var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                BitmapFrame frame = decoder.Frames[0];
                int width = frame.PixelWidth;
                int height = frame.PixelHeight;
                input.Position = 0;

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = input;
                if (width > MaxImageEdge && width >= height)
                    image.DecodePixelWidth = MaxImageEdge;
                else if (height > MaxImageEdge)
                    image.DecodePixelHeight = MaxImageEdge;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private void WriteFile(string destination, Action<Stream> write)
        {
            Directory.CreateDirectory(folder);
            string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    write(stream);

                if (File.Exists(destination))
                    File.Replace(temporary, destination, null);
                else
                    File.Move(temporary, destination);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
