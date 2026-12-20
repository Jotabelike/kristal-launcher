using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class TexturePack : INotifyPropertyChanged
    {
        public string Name { get; internal set; }
        public string Details { get; internal set; }
        public BitmapSource Icon { get; internal set; }
        public bool IsActive { get; internal set; }
        public bool CanActivate { get; internal set; }
        public bool CanMoveUp { get; internal set; }
        public bool CanMoveDown { get; internal set; }
        public string Priority { get; internal set; }
        public bool HasUpdate { get { return Update != null; } }
        public string UpdateLabel { get { return Update == null ? "" : InstalledVersion + "  →  " + Update.Version; } }
        public bool CanManage { get { return !managementBlocked; } }
        public bool CanActivateNow { get { return CanManage && CanActivate; } }
        public bool CanMoveUpNow { get { return CanManage && CanMoveUp; } }
        public bool CanMoveDownNow { get { return CanManage && CanMoveDown; } }
        public bool CanQueueUpdate { get { return !updateQueued; } }
        public string UpdateActionText { get { return UiLanguage.Text(updateQueued ? "En cola" : "Actualizar"); } }
        private bool managementBlocked, updateQueued;
        internal string Path, Id, Author, MetadataVersion, WorkshopVersion;
        internal int WorkshopId;
        internal bool Valid, Conflict, HasMetadata, IsZip;
        internal long FileLength, FileWriteTicks;
        internal string InstalledVersion { get { return WorkshopVersion ?? MetadataVersion; } }
        internal WorkshopPack Update { get; private set; }

        internal bool CanUpdateFrom(WorkshopPack workshop)
        {
            return Valid && !Conflict && IsZip && workshop != null && workshop.DownloadAddress != null &&
                TextureWorkshop.IsNewer(workshop.Version, InstalledVersion);
        }

        internal void ShowUpdate(WorkshopPack workshop)
        {
            Update = CanUpdateFrom(workshop) ? workshop : null;
            var changed = PropertyChanged;
            if (changed != null)
            {
                changed(this, new PropertyChangedEventArgs("HasUpdate"));
                changed(this, new PropertyChangedEventArgs("UpdateLabel"));
            }
        }

        internal void ShowDownloadState(bool blocked, bool queued)
        {
            if (managementBlocked == blocked && updateQueued == queued) return;
            managementBlocked = blocked;
            updateQueued = queued;
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs(string.Empty));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class TexturePackLibrary
    {
        internal const string LoaderId = "geode.texture-loader";
        internal const long DownloadLimit = 1024L * 1024 * 1024;
        private const long ExtractedLimit = 4L * 1024 * 1024 * 1024;
        private const int EntryLimit = 50000;
        private const int JsonLimit = 2 * 1024 * 1024;
        private static readonly Regex Device = new Regex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase);
        private static readonly HashSet<string> ExecutableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".exe", ".dll", ".com", ".scr", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".sys" };
        private readonly string game, saved;
        private readonly Action requireClosed;
        internal string Folder { get; private set; }
        internal string GameDirectory { get { return game; } }
        internal bool HasGeode, LoaderInstalled, LoaderEnabled;
        internal string LoaderVersion;
        internal readonly List<TexturePack> Packs = new List<TexturePack>();

        internal TexturePackLibrary(string game, string savePath = null, Action requireClosed = null)
        {
            this.game = game == null ? null : Path.GetFullPath(game);
            saved = savePath ?? DefaultSavePath();
            this.requireClosed = requireClosed ?? Installation.RequireGameClosed;
            Folder = game == null ? null : Path.Combine(this.game, "geode", "config", LoaderId, "packs");
        }

        internal static string DefaultSavePath()
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(GeodeSaveData.DefaultPath())), LoaderId, "saved.json");
        }

        internal void Read(CancellationToken cancel, bool readIcons = true)
        {
            Packs.Clear();
            HasGeode = game != null && File.Exists(Path.Combine(game, "Geode.dll"));
            LoaderInstalled = LoaderEnabled = false;
            LoaderVersion = null;
            if (HasGeode)
            {
                var catalog = GeodeCatalog.Read(game, readIcons: false);
                if (catalog.SettingsError != null) throw new IOException(catalog.SettingsError);
                var loader = catalog.Mods.Find(mod => mod.Id == LoaderId);
                LoaderInstalled = loader != null;
                LoaderEnabled = loader != null && !loader.IsDisabled;
                LoaderVersion = loader == null ? null : loader.Version;
            }
            if (Folder == null || !Directory.Exists(Folder)) return;
            CheckPackFolder();
            var nativeVersions = ReadNativeWorkshopVersions();
            foreach (var path in Directory.GetFileSystemEntries(Folder))
            {
                cancel.ThrowIfCancellationRequested();
                if (!Directory.Exists(path) && !ArchiveExtension(path)) continue;
                TexturePack pack;
                try { pack = Inspect(path, LoaderVersion, cancel, readIcons); }
                catch (Exception error)
                {
                    if (!Expected(error)) throw;
                    pack = new TexturePack { Name = Path.GetFileNameWithoutExtension(path), Path = path,
                        Id = Path.GetFileName(path), Details = UiLanguage.Text("Paquete no válido o incompatible") };
                }
                if (pack.Valid && pack.IsZip) ReadWorkshopVersion(pack, nativeVersions);
                Packs.Add(pack);
            }
            foreach (var group in Packs.Where(pack => pack.Valid).GroupBy(pack => pack.Id, StringComparer.Ordinal))
                if (group.Count() > 1) foreach (var pack in group)
                {
                    pack.Conflict = true;
                    pack.Details = UiLanguage.Text("Identificador de textura duplicado");
                }
            var selected = ReadSelection(saved);
            var active = new List<TexturePack>();
            foreach (string path in selected)
            {
                string full = Resolve(path, game);
                var pack = Packs.Find(item => string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase));
                if (pack != null && !active.Contains(pack)) active.Add(pack);
            }
            for (int i = 0; i < active.Count; i++)
            {
                active[i].IsActive = true;
                active[i].Priority = (i + 1).ToString(CultureInfo.InvariantCulture);
                active[i].CanMoveUp = i > 0;
                active[i].CanMoveDown = i < active.Count - 1;
            }
            foreach (var pack in Packs) pack.CanActivate = LoaderEnabled && pack.Valid && !pack.Conflict && !pack.IsActive;
            Packs.Sort((left, right) => left.IsActive && right.IsActive ? active.IndexOf(left).CompareTo(active.IndexOf(right)) :
                left.IsActive ? -1 : right.IsActive ? 1 : StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
        }

        internal static List<string> ReadSelection(string savePath = null)
        {
            return Selected(ReadJson(ReadText(savePath ?? DefaultSavePath())));
        }

        internal static void SaveSelection(List<string> paths, string savePath = null, Action checkClosed = null)
        {
            if (!ValidSelection(paths)) throw InvalidPack();
            var guard = checkClosed ?? Installation.RequireGameClosed;
            guard();
            string target = savePath ?? DefaultSavePath();
            string original = ReadText(target);
            var settings = ReadJson(original);
            Selected(settings);
            settings["applied"] = paths.Select(path => new Dictionary<string, object> { { "path", path } }).ToArray();
            string directory = Path.GetDirectoryName(target);
            Directory.CreateDirectory(directory);
            string stage = Path.Combine(directory, ".k-textures-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(stage, Serializer().Serialize(settings), new UTF8Encoding(false));
                guard();
                if (ReadText(target) != original)
                    throw new IOException(UiLanguage.Text("La selección de texturas cambió. Recarga la lista."));
                if (original == null) File.Move(stage, target);
                else File.Replace(stage, target, null);
            }
            finally { DeleteFile(stage); }
        }

        internal static bool ValidSelection(List<string> paths)
        {
            return paths != null && paths.Count <= 4096 && paths.All(path => !string.IsNullOrWhiteSpace(path) &&
                path.Length <= 2048 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0);
        }

        internal static List<string> SelectionFor(string game, List<string> paths)
        {
            if (game == null || paths == null) return new List<string>();
            string folder = Path.Combine(game, "geode", "config", LoaderId, "packs");
            return paths.Where(path =>
            {
                string full = Resolve(path, game);
                return full != null && string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        internal void Change(string path, string action, CancellationToken cancel)
        {
            requireClosed();
            cancel.ThrowIfCancellationRequested();
            Read(cancel, false);
            var pack = Packs.Find(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
            if (pack == null) throw InvalidPack();
            var active = Packs.Where(item => item.IsActive).ToList();
            switch (action)
            {
                case "activate":
                    if (!pack.CanActivate) throw new InvalidOperationException(UiLanguage.Text("El paquete no se puede activar."));
                    active.Insert(0, pack);
                    break;
                case "deactivate": active.Remove(pack); break;
                case "up":
                case "down":
                    int position = active.IndexOf(pack);
                    int destination = position + (action == "up" ? -1 : 1);
                    if (position < 0 || destination < 0 || destination >= active.Count) return;
                    active.RemoveAt(position);
                    active.Insert(destination, pack);
                    break;
                default: throw new ArgumentException("action");
            }
            SaveSelection(active.Select(item => item.Path).ToList(), saved, requireClosed);
        }

        internal string Import(string source, string name, CancellationToken cancel)
        {
            requireClosed();
            EnsureFolder();
            bool directory = Directory.Exists(source);
            if (!directory && !ArchiveExtension(name)) throw InvalidPack();
            string fileName = SafeName(name);
            if (!directory) fileName = Path.GetFileNameWithoutExtension(fileName) + Path.GetExtension(fileName).ToLowerInvariant();
            string destination = Path.Combine(Folder, fileName);
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException(UiLanguage.Text("Ya existe un paquete con ese nombre o identificador."));
            string stageRoot = Path.Combine(Path.GetDirectoryName(Folder), ".k-import-" + Guid.NewGuid().ToString("N"));
            if (directory && stageRoot.StartsWith(Path.GetFullPath(source).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw InvalidPack();
            Read(cancel, false);
            Directory.CreateDirectory(stageRoot);
            string stage = Path.Combine(stageRoot, fileName);
            try
            {
                if (directory) CopyFolder(source, stage, cancel);
                else
                {
                    using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (input.Length > DownloadLimit) throw InvalidPack();
                        Copy(input, output, cancel);
                    }
                }
                var imported = Inspect(stage, LoaderVersion, cancel, false);
                if (File.Exists(destination) || Directory.Exists(destination) || Packs.Any(pack => pack.Valid && pack.Id == imported.Id))
                    throw new IOException(UiLanguage.Text("Ya existe un paquete con ese nombre o identificador."));
                cancel.ThrowIfCancellationRequested();
                requireClosed();
                CheckPackFolder();
                if (directory) Directory.Move(stage, destination);
                else File.Move(stage, destination);
                return destination;
            }
            finally
            {
                try { if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal TexturePack FindWorkshopPack(WorkshopPack workshop)
        {
            if (workshop == null) return null;
            return Packs.FirstOrDefault(pack => pack.WorkshopId == workshop.Id && workshop.Id > 0) ??
                Packs.FirstOrDefault(pack => pack.WorkshopId == 0 && string.Equals(Path.GetFileName(pack.Path), workshop.FileName, StringComparison.OrdinalIgnoreCase)) ??
                Packs.FirstOrDefault(pack => pack.WorkshopId == 0 && pack.HasMetadata && !string.IsNullOrWhiteSpace(pack.Author) &&
                    string.Equals(pack.Name, workshop.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(pack.Author, workshop.Creator, StringComparison.OrdinalIgnoreCase));
        }

        internal string InstallWorkshop(string source, WorkshopPack workshop, string installedPath, CancellationToken cancel)
        {
            requireClosed();
            EnsureFolder();
            Read(cancel, false);
            var installed = FindWorkshopPack(workshop);
            if (installedPath == null)
            {
                if (installed != null) throw new IOException(UiLanguage.Text("El paquete ya está instalado. Recarga la lista."));
                string path = Import(source, workshop.FileName, cancel);
                try { WriteWorkshopVersion(path, workshop); }
                catch { File.Delete(path); throw; }
                return path;
            }
            if (installed == null || !string.Equals(installed.Path, installedPath, StringComparison.OrdinalIgnoreCase) || !installed.CanUpdateFrom(workshop))
                throw new InvalidOperationException(UiLanguage.Text("La versión instalada cambió. Busca actualizaciones de nuevo."));

            string stageRoot = Path.Combine(Path.GetDirectoryName(Folder), ".k-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stageRoot);
            string stage = Path.Combine(stageRoot, Path.GetFileName(installed.Path));
            string backup = Path.Combine(stageRoot, "previous.bak");
            bool preserveBackup = false;
            try
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (input.Length > DownloadLimit) throw InvalidPack();
                    Copy(input, output, cancel);
                }
                var replacement = Inspect(stage, LoaderVersion, cancel, false);
                if ((installed.HasMetadata && (!replacement.HasMetadata || !string.Equals(installed.Id, replacement.Id, StringComparison.Ordinal))) ||
                    TextureWorkshop.IsNewer(installed.MetadataVersion, replacement.MetadataVersion) ||
                    Packs.Any(pack => pack != installed && pack.Valid && pack.Id == replacement.Id))
                    throw new InvalidDataException(UiLanguage.Text("La actualización no coincide con el paquete instalado."));
                cancel.ThrowIfCancellationRequested();
                requireClosed();
                CheckPackFolder();
                var current = new FileInfo(installed.Path);
                if (!current.Exists || IsLink(installed.Path) || current.Length != installed.FileLength || current.LastWriteTimeUtc.Ticks != installed.FileWriteTicks)
                    throw new IOException(UiLanguage.Text("La versión instalada cambió. Busca actualizaciones de nuevo."));
                File.Replace(stage, installed.Path, backup);
                try { WriteWorkshopVersion(installed.Path, workshop); }
                catch
                {
                    try { File.Replace(backup, installed.Path, null); }
                    catch { preserveBackup = true; throw; }
                    throw;
                }
                return installed.Path;
            }
            finally
            {
                if (!preserveBackup)
                {
                    try { if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private Dictionary<string, object> ReadNativeWorkshopVersions()
        {
            try
            {
                string mods = Path.GetDirectoryName(Path.GetDirectoryName(saved));
                if (mods != null) return ReadJson(ReadText(Path.Combine(mods, "uproxide.textures", "saved.json")));
            }
            catch (Exception error) { if (!Expected(error)) throw; }
            return new Dictionary<string, object>();
        }

        private string WorkshopRecordPath(string path)
        {
            string folder = Path.Combine(Path.GetDirectoryName(Folder), "kristal-workshop");
            if (Directory.Exists(folder) && IsLink(folder)) throw InvalidPack();
            return Path.Combine(folder, Path.GetFileName(path) + ".json");
        }

        private void ReadWorkshopVersion(TexturePack pack, Dictionary<string, object> nativeVersions)
        {
            var file = new FileInfo(pack.Path);
            pack.FileLength = file.Length;
            pack.FileWriteTicks = file.LastWriteTimeUtc.Ticks;
            try
            {
                string path = WorkshopRecordPath(pack.Path);
                if (File.Exists(path) && !IsLink(path))
                {
                    var record = ReadJson(ReadText(path));
                    int id;
                    if (int.TryParse(Text(record, "id"), out id) && id > 0 &&
                        Text(record, "length") == pack.FileLength.ToString(CultureInfo.InvariantCulture) &&
                        Text(record, "writeTime") == pack.FileWriteTicks.ToString(CultureInfo.InvariantCulture))
                    {
                        pack.WorkshopId = id;
                        pack.WorkshopVersion = Text(record, "version");
                        return;
                    }
                }
            }
            catch (Exception error) { if (!Expected(error)) throw; }
            string version = Text(nativeVersions, Path.GetFileNameWithoutExtension(pack.Path));
            if (version.Length > 0 && (pack.MetadataVersion == null || !TextureWorkshop.IsNewer(pack.MetadataVersion, version)))
                pack.WorkshopVersion = version;
        }

        private void WriteWorkshopVersion(string packPath, WorkshopPack workshop)
        {
            string path = WorkshopRecordPath(packPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && IsLink(path)) throw InvalidPack();
            var file = new FileInfo(packPath);
            var record = new Dictionary<string, object>
            {
                { "id", workshop.Id.ToString(CultureInfo.InvariantCulture) }, { "version", workshop.Version },
                { "length", file.Length.ToString(CultureInfo.InvariantCulture) },
                { "writeTime", file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) }
            };
            string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(stage, Serializer().Serialize(record), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(stage, path, null);
                else File.Move(stage, path);
            }
            finally { DeleteFile(stage); }
        }

        internal void Remove(string path, CancellationToken cancel)
        {
            requireClosed();
            Read(cancel, false);
            var pack = Packs.Find(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
            if (pack == null || IsLink(pack.Path)) throw InvalidPack();
            var original = ReadSelection(saved);
            var remaining = Packs.Where(item => item.IsActive && item != pack).Select(item => item.Path).ToList();
            string removed = Path.Combine(Path.GetDirectoryName(Folder), "kristal-removed");
            Directory.CreateDirectory(removed);
            if (IsLink(removed)) throw InvalidPack();
            string destination = Path.Combine(removed, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(pack.Path));
            cancel.ThrowIfCancellationRequested();
            requireClosed();
            if (pack.IsActive) SaveSelection(remaining, saved, requireClosed);
            try
            {
                if (Directory.Exists(pack.Path)) Directory.Move(pack.Path, destination);
                else File.Move(pack.Path, destination);
            }
            catch
            {
                if (pack.IsActive) SaveSelection(original, saved, requireClosed);
                throw;
            }
        }

        internal void EnsureFolder()
        {
            if (Folder == null || !File.Exists(Path.Combine(game, "Geode.dll")))
                throw new InvalidOperationException(UiLanguage.Text("Instala Geode para administrar las texturas."));
            CheckPackFolder();
            Directory.CreateDirectory(Folder);
            CheckPackFolder();
        }

        private void CheckPackFolder()
        {
            string directory = Folder;
            while (directory != null && directory.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(directory) && IsLink(directory)) throw InvalidPack();
                directory = Path.GetDirectoryName(directory);
            }
        }

        private static TexturePack Inspect(string path, string loaderVersion, CancellationToken cancel, bool readIcon)
        {
            if (IsLink(path)) throw InvalidPack();
            bool directory = Directory.Exists(path);
            if (directory)
            {
                var files = new Dictionary<string, string>(StringComparer.Ordinal);
                long total = 0;
                foreach (string file in Walk(path, cancel))
                {
                    string relative = file.Substring(path.Length + 1).Replace('\\', '/');
                    CheckEntry(relative, false);
                    if ((total += new FileInfo(file).Length) > ExtractedLimit || files.Count >= EntryLimit) throw InvalidPack();
                    files.Add(relative, file);
                }
                return MakePack(path, files.Keys, name => files.ContainsKey(name) ? File.OpenRead(files[name]) : null, loaderVersion, readIcon);
            }
            if (!ArchiveExtension(path) || new FileInfo(path).Length > DownloadLimit) throw InvalidPack();
            using (var archive = ZipFile.OpenRead(path))
            {
                var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0;
                foreach (var entry in archive.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = entry.FullName.Replace('\\', '/');
                    bool isDirectory = name.EndsWith("/", StringComparison.Ordinal);
                    string checkedName = isDirectory ? name.TrimEnd('/') : name;
                    CheckEntry(checkedName, isDirectory);
                    if (!names.Add(checkedName) || names.Count > EntryLimit || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                        (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 || (total += entry.Length) > ExtractedLimit)
                        throw InvalidPack();
                    if (!isDirectory) entries.Add(name, entry);
                }
                return MakePack(path, entries.Keys, name => entries.ContainsKey(name) ? entries[name].Open() : null, loaderVersion, readIcon);
            }
        }

        private static TexturePack MakePack(string path, IEnumerable<string> files, Func<string, Stream> open, string loaderVersion, bool readIcon)
        {
            var names = new HashSet<string>(files, StringComparer.Ordinal);
            if (!names.Any(name => IsTexture(name))) throw InvalidPack();
            string resources = Path.GetExtension(path).Equals(".apk", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(path) ? "assets/" :
                FindResources(names) ?? "";
            var pack = new TexturePack { Path = path, Id = Path.GetFileName(path), Valid = true,
                IsZip = !Directory.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase),
                Name = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path),
                Details = UiLanguage.Text(Directory.Exists(path) ? "Carpeta" : "Archivo de texturas") };
            if (names.Contains(resources + "pack.json"))
            {
                Dictionary<string, object> metadata;
                using (var stream = open(resources + "pack.json"))
                    metadata = ReadJson(ReadLimitedText(stream, 256 * 1024));
                string name = Text(metadata, "name"), id = Text(metadata, "id"), version = Text(metadata, "version"), loader = Text(metadata, "textureldr");
                string author = Text(metadata, "author");
                object authors;
                object rawAuthor;
                if (!metadata.TryGetValue("author", out rawAuthor) || !(rawAuthor is string))
                {
                    if (!metadata.TryGetValue("authors", out authors) || !(authors is object[]) || ((object[])authors).Any(item => !(item is string)))
                        throw InvalidPack();
                    author = string.Join(", ", ((object[])authors).OfType<string>());
                }
                if (name.Length == 0 || id.Length == 0 || version.Length == 0 || !GeodeUpdates.ValidVersion(loader)) throw InvalidPack();
                if (loaderVersion != null && !CompatibleLoader(loader, loaderVersion))
                    throw new InvalidDataException(UiLanguage.Text("El paquete requiere una versión más reciente de Texture Loader."));
                pack.Name = name;
                pack.Id = id;
                pack.HasMetadata = true;
                pack.Author = author;
                pack.MetadataVersion = version;
                pack.Details = string.IsNullOrEmpty(author) ? version : author + " · " + version;
            }
            if (readIcon && names.Contains(resources + "pack.png"))
            {
                try { using (var stream = open(resources + "pack.png")) pack.Icon = ReadIcon(stream); }
                catch (Exception error) { if (!Expected(error) && !(error is FormatException || error is System.Runtime.InteropServices.COMException)) throw; }
            }
            return pack;
        }

        private static bool CompatibleLoader(string required, string installed)
        {
            Version need, have;
            if (!Version.TryParse(required.TrimStart('v', 'V').Split('-')[0], out need) ||
                !Version.TryParse(installed.TrimStart('v', 'V').Split('-')[0], out have)) return true;
            return need.Major < have.Major || need.Major == have.Major && need.Minor <= have.Minor;
        }

        private sealed class ResourceFolder
        {
            internal readonly HashSet<string> Files = new HashSet<string>(StringComparer.Ordinal);
            internal readonly SortedDictionary<string, ResourceFolder> Folders = new SortedDictionary<string, ResourceFolder>(StringComparer.Ordinal);
        }

        private static string FindResources(HashSet<string> files)
        {
            var root = new ResourceFolder();
            foreach (string file in files)
            {
                var parts = file.Split('/');
                var folder = root;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    ResourceFolder child;
                    if (!folder.Folders.TryGetValue(parts[i], out child))
                    {
                        child = new ResourceFolder();
                        folder.Folders.Add(parts[i], child);
                    }
                    folder = child;
                }
                folder.Files.Add(parts[parts.Length - 1]);
            }
            return FindResources(root, "", 0);
        }

        private static string FindResources(ResourceFolder folder, string prefix, int depth)
        {
            if (depth > 20) return null;
            if (folder.Files.Contains("pack.json") || folder.Files.Contains("pack.png")) return prefix;
            if (folder.Folders.ContainsKey("Resources")) return prefix + "Resources/";
            if (folder.Folders.ContainsKey("icons") || folder.Files.Any(RecognizedRootFile)) return prefix;
            foreach (var child in folder.Folders)
            {
                string found = FindResources(child.Value, prefix + child.Key + "/", depth + 1);
                if (found != null) return found;
            }
            return null;
        }

        private static bool RecognizedRootFile(string name)
        {
            string extension = Path.GetExtension(name).ToLowerInvariant(), stem = Path.GetFileNameWithoutExtension(name);
            return extension == ".plist" || extension == ".ogg" || extension == ".mp3" ||
                extension == ".png" && (stem.StartsWith("GJ_", StringComparison.Ordinal) || stem.EndsWith("-hd") || stem.EndsWith("-uhd"));
        }

        private static bool IsTexture(string name)
        {
            string extension = Path.GetExtension(name).ToLowerInvariant();
            return Path.GetFileName(name) != "pack.png" && (extension == ".png" || extension == ".plist" ||
                extension == ".ogg" || extension == ".mp3" || extension == ".fnt" || extension == ".webp" ||
                extension == ".jpg" || extension == ".jpeg" || extension == ".ttf" || extension == ".json" && name.Contains("/"));
        }

        private static BitmapSource ReadIcon(Stream input)
        {
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192];
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) != 0)
                {
                    if (buffer.Length + read > 4 * 1024 * 1024) return null;
                    buffer.Write(chunk, 0, read);
                }
                byte[] bytes = buffer.GetBuffer();
                if (buffer.Length < 24 || bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71) return null;
                int width = bytes[16] << 24 | bytes[17] << 16 | bytes[18] << 8 | bytes[19];
                int height = bytes[20] << 24 | bytes[21] << 16 | bytes[22] << 8 | bytes[23];
                if (width < 1 || height < 1 || width > 2048 || height > 2048) return null;
                buffer.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = Math.Min(width, 128);
                image.StreamSource = buffer;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private static IEnumerable<string> Walk(string root, CancellationToken cancel)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            int folders = 0;
            while (pending.Count != 0)
            {
                cancel.ThrowIfCancellationRequested();
                string folder = pending.Pop();
                if (IsLink(folder) || ++folders > EntryLimit) throw InvalidPack();
                foreach (string directory in Directory.GetDirectories(folder)) pending.Push(directory);
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (IsLink(file)) throw InvalidPack();
                    yield return file;
                }
            }
        }

        private static void CopyFolder(string source, string target, CancellationToken cancel)
        {
            source = Path.GetFullPath(source).TrimEnd('\\', '/');
            Directory.CreateDirectory(target);
            long total = 0;
            int count = 0;
            foreach (var file in Walk(source, cancel))
            {
                string relative = file.Substring(source.Length + 1);
                CheckEntry(relative.Replace('\\', '/'), false);
                if (++count > EntryLimit) throw InvalidPack();
                string destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if ((total += input.Length) > ExtractedLimit) throw InvalidPack();
                    Copy(input, output, cancel);
                }
            }
        }

        private static void Copy(Stream input, Stream output, CancellationToken cancel)
        {
            var buffer = new byte[65536];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
        }

        private static void CheckEntry(string name, bool directory)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 1000 || name.Split('/').Any(part => part.Length == 0 ||
                part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ") || Device.IsMatch(part) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                (!directory && ExecutableExtensions.Contains(Path.GetExtension(name)))) throw InvalidPack();
        }

        internal static string SafeName(string name)
        {
            name = Path.GetFileName(name);
            CheckEntry(name, true);
            return name;
        }
        internal static bool ArchiveExtension(string path)
        {
            string ext = Path.GetExtension(path);
            return ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) || ext.Equals(".apk", StringComparison.OrdinalIgnoreCase);
        }
        private static string Resolve(string path, string game)
        {
            try { return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(game, path)); }
            catch (Exception error) { if (!(error is ArgumentException || error is NotSupportedException || error is IOException)) throw; return null; }
        }
        private static List<string> Selected(Dictionary<string, object> settings)
        {
            object raw;
            if (!settings.TryGetValue("applied", out raw)) return new List<string>();
            if (!(raw is object[])) return new List<string>();
            var paths = new List<string>();
            foreach (var item in (object[])raw)
            {
                var row = item as Dictionary<string, object>;
                if (row == null) continue;
                string path = Text(row, "path");
                if (!string.IsNullOrWhiteSpace(path) && path.Length <= 2048 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                    paths.Add(path);
            }
            if (!ValidSelection(paths)) throw InvalidPack();
            return paths;
        }
        private static string ReadText(string path)
        {
            try { using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return ReadLimitedText(file, JsonLimit); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        private static string ReadLimitedText(Stream stream, int limit)
        {
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
            {
                var text = new StringBuilder();
                var buffer = new char[4096];
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (text.Length + count > limit) throw InvalidPack();
                    text.Append(buffer, 0, count);
                }
                return text.ToString();
            }
        }
        private static Dictionary<string, object> ReadJson(string text)
        {
            if (text == null) return new Dictionary<string, object>();
            var data = Serializer().DeserializeObject(text) as Dictionary<string, object>;
            if (data == null) throw InvalidPack();
            return data;
        }
        private static string Text(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string ?? "" : "";
        }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = JsonLimit }; }
        private static InvalidDataException InvalidPack() { return new InvalidDataException(UiLanguage.Text("El paquete de texturas no es válido.")); }
        private static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        private static void DeleteFile(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        internal static bool Expected(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is InvalidDataException || error is InvalidOperationException ||
                error is ArgumentException || error is NotSupportedException;
        }
    }
}
