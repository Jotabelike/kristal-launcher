using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal sealed class BackupFile
    {
        public string Name { get; set; }
        public long Size { get; set; }
        public string Hash { get; set; }
    }

    internal sealed class BackupManifest
    {
        public string Created { get; set; }
        public string Kind { get; set; }
        public List<BackupFile> Files { get; set; }
    }

    internal sealed class GameBackup
    {
        internal string Path;
        internal BackupManifest Manifest;
        public string Label
        {
            get
            {
                var date = DateTime.Parse(Manifest.Created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime();
                string kind = Manifest.Kind == "automatic" ? "Automática" : Manifest.Kind == "restore" ? "Antes de restaurar" : "Manual";
                return date.ToString("g", UiLanguage.Culture) + "  ·  " + UiLanguage.Text(kind);
            }
        }
    }

    internal sealed class GameBackups
    {
        private const long MaxFile = 512L * 1024 * 1024;
        private const long MaxTotal = 4L * 1024 * 1024 * 1024;
        private const int MaxFiles = 4096;
        private static readonly Regex SaveName = new Regex(@"\ACC(?:GameManager|LocalLevels)(?:2)?\.dat(?:\.bak)?\z", RegexOptions.IgnoreCase);
        private static readonly Regex HashPattern = new Regex(@"\A[0-9a-fA-F]{64}\z");
        private static readonly Regex DeviceName = new Regex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase);
        private readonly string data;
        private readonly Action requireClosed;
        internal string Folder { get; private set; }

        internal GameBackups(string data = null, string folder = null, Action requireClosed = null)
        {
            this.data = Path.GetFullPath(data ?? MusicLibrary.SaveDirectory());
            Folder = Path.GetFullPath(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Kristal Launcher", "Backups"));
            this.requireClosed = requireClosed ?? Installation.RequireGameClosed;
        }

        internal List<GameBackup> List()
        {
            var backups = new List<GameBackup>();
            if (!Directory.Exists(Folder)) return backups;
            foreach (string path in Directory.GetFiles(Folder, "kristal-*.zip"))
            {
                try
                {
                    using (var archive = ZipFile.OpenRead(path))
                        backups.Add(new GameBackup { Path = path, Manifest = ReadManifest(archive) });
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                        error is ArgumentException || error is InvalidOperationException)) throw;
                }
            }
            return backups.OrderByDescending(item => item.Manifest.Created, StringComparer.Ordinal).ToList();
        }

        internal GameBackup Create(string kind, CancellationToken cancel)
        {
            requireClosed();
            var sources = Sources().OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            if (sources.Count == 0) return null;
            if (sources.Count > MaxFiles) throw new IOException(UiLanguage.Text("La copia supera el tamaño permitido."));
            Directory.CreateDirectory(Folder);
            string token = Guid.NewGuid().ToString("N");
            string stage = Path.Combine(Folder, ".kristal-" + token + ".tmp");
            string destination = Path.Combine(Folder, "kristal-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + token + ".zip");
            var manifest = new BackupManifest { Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), Kind = kind, Files = new List<BackupFile>() };
            try
            {
                long total = 0;
                using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    foreach (string source in sources)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string name = source.Substring(data.Length + 1).Replace('\\', '/');
                        CheckedDestination(name);
                        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            if (input.Length > MaxFile || (total += input.Length) > MaxTotal)
                                throw new IOException(UiLanguage.Text("La copia supera el tamaño permitido."));
                            using (var output = archive.CreateEntry("data/" + name, CompressionLevel.Fastest).Open())
                                manifest.Files.Add(new BackupFile { Name = name, Size = input.Length, Hash = Transfer(input, output, input.Length, cancel) });
                        }
                    }
                    using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open(), new UTF8Encoding(false)))
                        writer.Write(Serializer().Serialize(manifest));
                }
                cancel.ThrowIfCancellationRequested();
                requireClosed();
                if (kind == "automatic")
                {
                    var latest = List().FirstOrDefault();
                    if (latest != null && SameFiles(latest.Manifest.Files, manifest.Files)) return latest;
                }
                File.Move(stage, destination);
                return new GameBackup { Path = destination, Manifest = manifest };
            }
            finally { DeleteTemporary(stage); }
        }

        internal void Restore(GameBackup backup, CancellationToken cancel)
        {
            requireClosed();
            string archivePath = Path.GetFullPath(backup.Path);
            if (!string.Equals(Path.GetDirectoryName(archivePath), Folder, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(archivePath).StartsWith("kristal-", StringComparison.Ordinal) || Path.GetExtension(archivePath) != ".zip")
                throw new InvalidDataException(UiLanguage.Text("La copia de seguridad no es válida."));
            var staged = new List<RestoreItem>();
            try
            {
                using (var archive = ZipFile.OpenRead(archivePath))
                {
                    var manifest = ReadManifest(archive);
                    foreach (var item in manifest.Files)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string target = CheckedDestination(item.Name);
                        string directory = Path.GetDirectoryName(target);
                        Directory.CreateDirectory(directory);
                        CheckedDestination(item.Name);
                        var restore = new RestoreItem(target);
                        staged.Add(restore);
                        var entry = archive.GetEntry("data/" + item.Name);
                        if (entry == null || entry.Length != item.Size) throw InvalidBackup();
                        using (var input = entry.Open())
                        using (var output = new FileStream(restore.Stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            if (!string.Equals(Transfer(input, output, item.Size, cancel), item.Hash, StringComparison.OrdinalIgnoreCase))
                                throw InvalidBackup();
                    }
                }
                Create("restore", cancel);
                cancel.ThrowIfCancellationRequested();
                requireClosed();
                foreach (var item in staged)
                {
                    item.Existed = File.Exists(item.Target);
                    if (item.Existed) File.Replace(item.Stage, item.Target, item.Previous);
                    else File.Move(item.Stage, item.Target);
                    item.Applied = true;
                }
            }
            catch
            {
                for (int i = staged.Count - 1; i >= 0; i--)
                {
                    var item = staged[i];
                    if (!item.Applied) continue;
                    try
                    {
                        if (item.Existed) File.Replace(item.Previous, item.Target, null);
                        else File.Delete(item.Target);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }
            finally
            {
                foreach (var item in staged) DeleteTemporary(item.Stage);
            }
            foreach (var item in staged) DeleteTemporary(item.Previous);
        }

        private sealed class RestoreItem
        {
            internal readonly string Target, Stage, Previous;
            internal bool Existed, Applied;
            internal RestoreItem(string target)
            {
                Target = target;
                string token = Guid.NewGuid().ToString("N");
                Stage = target + "." + token + ".tmp";
                Previous = target + "." + token + ".previous";
            }
        }

        private IEnumerable<string> Sources()
        {
            if (!Directory.Exists(data)) yield break;
            if (IsLink(data)) throw InvalidBackup();
            var directories = new List<string> { data };
            string gdps = Path.Combine(data, "gdpses");
            if (Directory.Exists(gdps) && !IsLink(gdps))
                directories.AddRange(Directory.GetDirectories(gdps).Where(path => !IsLink(path)));
            foreach (string directory in directories)
                foreach (string file in Directory.GetFiles(directory))
                    if (SaveName.IsMatch(Path.GetFileName(file)) && !IsLink(file)) yield return file;
            string geode = Path.Combine(data, "geode", "mods");
            if (Directory.Exists(geode) && !IsLink(Path.GetDirectoryName(geode)) && !IsLink(geode))
            {
                foreach (string directory in Directory.GetDirectories(geode).Where(path => !IsLink(path)))
                    foreach (string file in Directory.GetFiles(directory))
                        if (ConfigName(Path.GetFileName(file)) && !IsLink(file)) yield return file;
            }
        }

        private static bool ConfigName(string name)
        {
            string extension = Path.GetExtension(name);
            return extension.Equals(".json", StringComparison.OrdinalIgnoreCase) || extension.Equals(".ini", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".cfg", StringComparison.OrdinalIgnoreCase);
        }

        private string CheckedDestination(string name)
        {
            string[] parts = name.Split('/');
            if (parts.Any(part => part.Length == 0 || part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ") ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || DeviceName.IsMatch(part))) throw InvalidBackup();
            bool allowed = parts.Length == 1 && SaveName.IsMatch(parts[0]) ||
                parts.Length == 3 && parts[0] == "gdpses" && SaveName.IsMatch(parts[2]) ||
                parts.Length == 4 && parts[0] == "geode" && parts[1] == "mods" && ConfigName(parts[3]);
            if (!allowed) throw InvalidBackup();
            string target = data;
            if (Directory.Exists(target) && IsLink(target)) throw InvalidBackup();
            foreach (string part in parts)
            {
                target = Path.Combine(target, part);
                if ((Directory.Exists(target) || File.Exists(target)) && IsLink(target)) throw InvalidBackup();
            }
            if (!Path.GetFullPath(target).StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw InvalidBackup();
            return target;
        }

        private BackupManifest ReadManifest(ZipArchive archive)
        {
            var entry = archive.GetEntry("manifest.json");
            if (entry == null || entry.Length > 2 * 1024 * 1024) throw InvalidBackup();
            BackupManifest manifest;
            using (var reader = new StreamReader(entry.Open(), new UTF8Encoding(false, true)))
                manifest = Serializer().Deserialize<BackupManifest>(reader.ReadToEnd());
            DateTime date;
            if (manifest == null || !DateTime.TryParse(manifest.Created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date) ||
                manifest.Files == null || manifest.Files.Count == 0 || manifest.Files.Count > MaxFiles ||
                (manifest.Kind != "automatic" && manifest.Kind != "manual" && manifest.Kind != "restore")) throw InvalidBackup();
            long total = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.Files)
            {
                if (file == null || string.IsNullOrEmpty(file.Name) || !names.Add(file.Name) || file.Size < 0 || file.Size > MaxFile ||
                    (total += file.Size) > MaxTotal || file.Hash == null || !HashPattern.IsMatch(file.Hash)) throw InvalidBackup();
                CheckedDestination(file.Name);
            }
            return manifest;
        }

        private static bool SameFiles(List<BackupFile> first, List<BackupFile> second)
        {
            return first.Count == second.Count && first.Zip(second, (left, right) => left.Name == right.Name && left.Hash == right.Hash).All(equal => equal);
        }

        private static string Transfer(Stream input, Stream output, long size, CancellationToken cancel)
        {
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[65536];
                long received = 0;
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if ((received += count) > size) throw InvalidBackup();
                    hash.TransformBlock(buffer, 0, count, buffer, 0);
                    output.Write(buffer, 0, count);
                }
                if (received != size) throw InvalidBackup();
                hash.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        private static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 }; }
        private static InvalidDataException InvalidBackup() { return new InvalidDataException(UiLanguage.Text("La copia de seguridad no es válida.")); }
        private static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
