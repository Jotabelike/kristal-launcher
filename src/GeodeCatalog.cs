using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class GeodeMod
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public string Version { get; internal set; }
        public string Developers { get; internal set; }
        public string Description { get; internal set; }
        public BitmapSource Icon { get; internal set; }
        public string UpdateVersion { get; internal set; }
        public bool CanManage { get { return !ManagementBlocked; } }
        internal bool ManagementBlocked;
        public bool UpdateQueued { get; internal set; }
        public bool CanQueueUpdate { get { return !UpdateQueued; } }
        public string UpdateActionText { get { return UiLanguage.Text(UpdateQueued ? "En cola" : "Actualizar"); } }
        public bool Expanded { get; set; }
        public bool IsDisabled { get; internal set; }
        public bool IsKristalExclusive { get { return GameTranslation.IsManaged(Id); } }
        internal string PackagePath { get; set; }
        internal long PackageLength { get; set; }
        internal DateTime PackageWriteTimeUtc { get; set; }
    }

    internal sealed class GeodeCatalog
    {
        private const int MetadataLimit = 256 * 1024;
        private const int IconLimit = 2 * 1024 * 1024;
        private const int FileExistsError = 80;
        private const int AlreadyExistsError = 183;
        private const int OriginalMovedError = 1177;
        private const uint DirectoryAttribute = 0x10;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal readonly List<GeodeMod> Mods = new List<GeodeMod>();
        internal string GameDirectory { get; private set; }
        internal string SavePath { get; private set; }
        internal string Error { get; private set; }
        internal string SettingsError { get; private set; }
        internal int Skipped { get; private set; }

        internal static GeodeCatalog Read(string gameDirectory, string savePath = null, bool readIcons = true)
        {
            var catalog = new GeodeCatalog { GameDirectory = gameDirectory, SavePath = savePath ?? GeodeSaveData.DefaultPath() };
            if (gameDirectory == null)
            {
                catalog.Error = UiLanguage.Text("No se encontró Geometry Dash para el perfil de inicio activo.");
                return catalog;
            }

            string modsDirectory = Path.Combine(gameDirectory, "geode", "mods");
            string[] packages;
            try { packages = Directory.GetFiles(modsDirectory, "*.geode"); }
            catch (DirectoryNotFoundException)
            {
                catalog.Error = UiLanguage.Text("No se encontró la carpeta de mods de Geode en Geometry Dash.");
                return catalog;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException)) throw;
                catalog.Error = UiLanguage.Text("No se pudo leer la carpeta de mods de Geode.");
                return catalog;
            }

            Dictionary<string, object> settings;
            try { settings = GeodeSaveData.Read(catalog.SavePath); }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is SecurityException)) throw;
                settings = new Dictionary<string, object>();
                catalog.SettingsError = UiLanguage.Text("No se pudo leer el estado de activación de Geode.");
            }

            var serializer = ModSerializer();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in packages)
            {
                if (!string.Equals(Path.GetExtension(path), ".geode", StringComparison.OrdinalIgnoreCase))
                    continue;

                GeodeMod mod = ReadMod(path, serializer, readIcons);
                if (mod == null)
                    catalog.Skipped++;
                else if (ids.Add(mod.Id))
                {
                    mod.IsDisabled = GeodeSaveData.IsDisabled(settings, mod.Id);
                    catalog.Mods.Add(mod);
                }
            }

            catalog.Mods.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return catalog;
        }

        internal void Uninstall(GeodeMod mod)
        {
            using (OpenInstalledPackage(mod))
            {
                string source = Path.GetFullPath(mod.PackagePath);
                string geode = Path.GetDirectoryName(Path.GetDirectoryName(source));
                string backup = ExtendedPath(Path.Combine(geode, "mods-desinstalados"));
                EnsureBackupDirectory(backup);
                string name = Path.GetFileName(source);
                string destination = Path.Combine(backup, name);
                source = ExtendedPath(source);
                if (MoveFileEx(source, destination, 0))
                    return;

                int error = Marshal.GetLastWin32Error();
                if (error != FileExistsError && error != AlreadyExistsError)
                    throw MoveError(error);

                string unique = Path.Combine(backup, Guid.NewGuid().ToString("N") + ".geode");
                if (!MoveFileEx(source, unique, 0))
                    throw MoveError(Marshal.GetLastWin32Error());
            }
        }

        internal void ToggleEnabled(GeodeMod mod)
        {
            using (OpenInstalledPackage(mod))
                GeodeSaveData.SetEnabled(SavePath, mod.Id, mod.IsDisabled);
        }

        internal void InstallUpdate(GeodeMod mod, string expectedVersion, string stagedPackage)
        {
            VerifyPackage(mod.Id, expectedVersion, stagedPackage);

            Installation.RequireGameClosed();
            using (OpenInstalledPackage(mod))
            {
                string source = Path.GetFullPath(mod.PackagePath);
                string geode = Path.GetDirectoryName(Path.GetDirectoryName(source));
                string backup = ExtendedPath(Path.Combine(geode, "mods-anteriores"));
                EnsureBackupDirectory(backup);
                string previous = Path.Combine(backup, Guid.NewGuid().ToString("N") + ".geode");
                source = ExtendedPath(source);
                if (ReplaceFile(source, ExtendedPath(stagedPackage), previous, 0, IntPtr.Zero, IntPtr.Zero))
                    return;

                int error = Marshal.GetLastWin32Error();
                if (error == OriginalMovedError && !MoveFileEx(previous, source, 0))
                    throw new IOException(UiLanguage.Text("El paquete anterior quedó en geode\\mods-anteriores. Windows no pudo restaurarlo automáticamente."));
                throw MoveError(error);
            }
        }

        internal static void VerifyPackage(string id, string version, string stagedPackage)
        {
            GeodeMod downloaded = ReadMod(stagedPackage, ModSerializer(), false);
            if (downloaded == null || downloaded.Id != id || !GeodeUpdates.IsSameVersion(downloaded.Version, version))
                throw new InvalidDataException(UiLanguage.Text("El paquete descargado no coincide con el mod y la versión solicitados."));
        }

        internal GeodeModDetails ReadDocumentation(GeodeMod mod)
        {
            using (var stream = OpenInstalledPackage(mod))
                return ReadDocumentation(stream, mod.PackagePath);
        }

        internal static GeodeModDetails ReadDocumentation(Stream stream, string path = null)
        {
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                return new GeodeModDetails
                {
                    About = ReadDocumentationEntry(path, archive.GetEntry("about.md")),
                    Changes = ReadDocumentationEntry(path, archive.GetEntry("changelog.md"))
                };
        }

        private static string ReadDocumentationEntry(string path, ZipArchiveEntry entry)
        {
            byte[] bytes = ReadEntry(path, entry, MetadataLimit);
            return bytes == null ? string.Empty : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }

        private FileStream OpenInstalledPackage(GeodeMod mod)
        {
            if (!Mods.Contains(mod) || mod.Id == "geode.loader")
                throw new IOException(UiLanguage.Text("El mod ya no se puede editar desde esta lista. Recárgala e inténtalo de nuevo."));

            var package = new FileStream(mod.PackagePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            try
            {
                if (package.Length != mod.PackageLength || File.GetLastWriteTimeUtc(mod.PackagePath) != mod.PackageWriteTimeUtc)
                    throw new IOException(UiLanguage.Text("El archivo del mod cambió. Recarga la lista e inténtalo de nuevo."));
                return package;
            }
            catch
            {
                package.Dispose();
                throw;
            }
        }

        private static void EnsureBackupDirectory(string path)
        {
            if (CreateDirectory(path, IntPtr.Zero))
                return;

            int error = Marshal.GetLastWin32Error();
            uint attributes = GetFileAttributes(path);
            if (error == AlreadyExistsError && attributes != uint.MaxValue && (attributes & DirectoryAttribute) != 0)
                return;

            throw MoveError(error);
        }

        private static string ExtendedPath(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        private static IOException MoveError(int code)
        {
            var error = new Win32Exception(code);
            return new IOException(error.Message, error);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existing, string destination, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ReplaceFile(string existing, string replacement, string backup, uint flags, IntPtr exclude, IntPtr reserved);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectory(string path, IntPtr attributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributes(string path);

        private static JavaScriptSerializer ModSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MetadataLimit, RecursionLimit = 48 };
        }

        private static GeodeMod ReadMod(string path, JavaScriptSerializer serializer, bool readIcon = true)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    long length = stream.Length;
                    DateTime modified = File.GetLastWriteTimeUtc(path);
                    var mod = ReadMetadata(archive, path, serializer, readIcon);
                    if (mod == null) return null;
                    mod.PackagePath = path;
                    mod.PackageLength = length;
                    mod.PackageWriteTimeUtc = modified;
                    return mod;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is InvalidOperationException || error is NotSupportedException ||
                    error is SecurityException)) throw;
                return null;
            }
        }

        internal static GeodeMod ReadBundledMod(Stream stream)
        {
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                return ReadMetadata(archive, null, ModSerializer(), true);
        }

        private static GeodeMod ReadMetadata(ZipArchive archive, string path, JavaScriptSerializer serializer, bool readIcon)
        {
            byte[] bytes = ReadEntry(path, archive.GetEntry("mod.json"), MetadataLimit);
            if (bytes == null)
                return null;
            var data = serializer.DeserializeObject(Utf8.GetString(bytes).TrimStart('\uFEFF')) as Dictionary<string, object>;
            if (data == null)
                return null;
            string id = Text(data, "id");
            string name = Text(data, "name");
            string version = Text(data, "version");
            if (id.Length == 0 || name.Length == 0 || version.Length == 0)
                return null;

            return new GeodeMod
            {
                Id = id,
                Name = name,
                Version = version,
                Developers = Developers(data),
                Description = Text(data, "description"),
                Icon = readIcon ? ReadIcon(path, archive) : null
            };
        }

        private static string Developers(Dictionary<string, object> data)
        {
            object names;
            if (data.TryGetValue("developers", out names) && names is object[])
            {
                string authors = string.Join(", ", ((object[])names).OfType<string>().Select(name => name.Trim())
                    .Where(name => name.Length > 0));
                if (authors.Length > 0)
                    return authors;
            }
            return Text(data, "developer");
        }

        private static string Text(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value is string ? ((string)value).Trim() : string.Empty;
        }

        private static byte[] ReadEntry(string path, ZipArchiveEntry entry, int limit)
        {
            if (entry == null || entry.Length <= 0 || entry.Length > limit)
                return null;

            int length = (int)entry.Length;
            try
            {
                using (Stream input = entry.Open())
                    return ReadExact(input, length).GetAwaiter().GetResult();
            }
            catch (InvalidDataException)
            {
                return path == null ? null : ReadWithWindowsTar(path, entry.FullName, length);
            }
        }

        private static byte[] ReadWithWindowsTar(string path, string name, int length)
        {
            string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (!File.Exists(tar))
                return null;

            var start = new ProcessStartInfo(tar, "-xOf \"" + path + "\" -- " + name)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            try
            {
                using (Process process = Process.Start(start))
                {
                    process.BeginErrorReadLine();
                    Task<byte[]> read = ReadExact(process.StandardOutput.BaseStream, length);
                    if (!process.WaitForExit(5000))
                    {
                        if (!process.HasExited) process.Kill();
                        return null;
                    }
                    return process.ExitCode == 0 ? read.GetAwaiter().GetResult() : null;
                }
            }
            catch (Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static async Task<byte[]> ReadExact(Stream input, int length)
        {
            var bytes = new byte[length];
            int total = 0;
            while (total < bytes.Length)
            {
                int count = await input.ReadAsync(bytes, total, bytes.Length - total).ConfigureAwait(false);
                if (count == 0)
                    return null;
                total += count;
            }
            return input.ReadByte() == -1 ? bytes : null;
        }

        private static BitmapSource ReadIcon(string path, ZipArchive archive)
        {
            try
            {
                byte[] bytes = ReadEntry(path, archive.GetEntry("logo.png"), IconLimit);
                if (bytes == null)
                    return null;

                using (var stream = new MemoryStream(bytes))
                {
                    var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                    var frame = decoder.Frames[0];
                    if (frame.PixelWidth > 4096 || frame.PixelHeight > 4096)
                        return null;

                    stream.Position = 0;
                    var icon = new BitmapImage();
                    icon.BeginInit();
                    icon.CacheOption = BitmapCacheOption.OnLoad;
                    icon.StreamSource = stream;
                    if (frame.PixelWidth >= frame.PixelHeight)
                        icon.DecodePixelWidth = Math.Min(frame.PixelWidth, 96);
                    else
                        icon.DecodePixelHeight = Math.Min(frame.PixelHeight, 96);
                    icon.EndInit();
                    icon.Freeze();
                    return icon;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is FormatException ||
                    error is NotSupportedException || error is ArgumentException || error is COMException)) throw;
                return null;
            }
        }
    }
}
