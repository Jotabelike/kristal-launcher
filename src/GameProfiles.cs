using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal sealed class GameLaunchProfile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string LocalPath { get; set; }
        public bool UseLocal { get; set; }
        public bool SafeMode { get; set; }
        public Dictionary<string, bool> ModStates { get; set; }
        public Dictionary<string, string> ModSettings { get; set; }
        public List<string> TexturePacks { get; set; }
    }

    internal sealed class PendingProfileSwitch
    {
        public Dictionary<string, bool> States { get; set; }
        public Dictionary<string, string> Settings { get; set; }
        public List<string> TexturePacks { get; set; }
    }

    internal sealed class GameProfiles
    {
        public string ActiveId { get; set; }
        public List<GameLaunchProfile> Items { get; set; }
        public PendingProfileSwitch Pending { get; set; }
        private const int MaxProfilesSize = 32 * 1024 * 1024;
        private const int MaxSettingSize = 1024 * 1024;
        internal static string StoragePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kristal Launcher", "game-profiles.json"); } }

        internal static GameProfiles Initial(string localPath, bool useLocal)
        {
            var profile = new GameLaunchProfile
            {
                Id = Guid.NewGuid().ToString("N"), Name = UiLanguage.Text("Principal"),
                LocalPath = localPath, UseLocal = useLocal
            };
            return new GameProfiles { ActiveId = profile.Id, Items = new List<GameLaunchProfile> { profile } };
        }

        internal static GameProfiles Parse(string json)
        {
            var profiles = Serializer().Deserialize<GameProfiles>(json);
            Guid id;
            if (profiles == null || profiles.Items == null || profiles.Items.Count == 0 || profiles.Items.Count > 64 ||
                profiles.Items.Any(profile => profile == null || !Guid.TryParseExact(profile.Id, "N", out id) ||
                    !ValidName(profile.Name) || (profile.LocalPath != null && !LaunchSettings.IsGamePath(profile.LocalPath)) ||
                    (profile.UseLocal && profile.LocalPath == null) || (profile.ModStates != null &&
                    profile.ModStates.Keys.Any(key => !ValidModId(key))) || !ValidSettings(profile.ModSettings) ||
                    (profile.TexturePacks != null && !TexturePackLibrary.ValidSelection(profile.TexturePacks))) ||
                profiles.Items.Select(profile => profile.Id).Distinct().Count() != profiles.Items.Count ||
                !profiles.Items.Any(profile => profile.Id == profiles.ActiveId) ||
                (profiles.Pending != null && ((profiles.Pending.States != null && profiles.Pending.States.Keys.Any(key => !ValidModId(key))) ||
                    !ValidSettings(profiles.Pending.Settings) || (profiles.Pending.TexturePacks != null &&
                    !TexturePackLibrary.ValidSelection(profiles.Pending.TexturePacks)))))
                throw new InvalidDataException(UiLanguage.Text("No se pudieron leer los perfiles de juego."));
            return profiles;
        }

        internal string Serialize() { return Serializer().Serialize(this); }
        internal static bool ValidName(string name) { return !string.IsNullOrWhiteSpace(name) && name.Length <= 48; }
        internal static GameProfiles Load(string path)
        {
            if (!File.Exists(path)) return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
            {
                if (file.Length > MaxProfilesSize) throw new InvalidDataException(UiLanguage.Text("No se pudieron leer los perfiles de juego."));
                return Parse(reader.ReadToEnd());
            }
        }

        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string json = Serialize();
                if (Encoding.UTF8.GetByteCount(json) > MaxProfilesSize)
                    throw new IOException(UiLanguage.Text("Los ajustes de los perfiles superan el tamaño permitido."));
                File.WriteAllText(stage, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(stage, path, null);
                else File.Move(stage, path);
            }
            finally { TryDelete(stage); }
        }

        internal static Dictionary<string, bool> ReadModStates(string directory, string savePath = null)
        {
            if (directory == null || !File.Exists(Path.Combine(directory, "Geode.dll"))) return null;
            string mods = Path.Combine(directory, "geode", "mods");
            if (!Directory.Exists(mods)) return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var catalog = GeodeCatalog.Read(directory, savePath, readIcons: false);
            if (catalog.Error != null || catalog.SettingsError != null)
                throw new IOException(catalog.Error ?? catalog.SettingsError);
            return catalog.Mods.Where(mod => mod.Id != "geode.loader" && !GameTranslation.IsManaged(mod.Id))
                .ToDictionary(mod => mod.Id, mod => !mod.IsDisabled, StringComparer.OrdinalIgnoreCase);
        }

        internal static void ApplyModStates(Dictionary<string, bool> installed, Dictionary<string, bool> desired, string savePath = null)
        {
            if (installed == null || desired == null) return;
            var states = new Dictionary<string, bool>(desired, StringComparer.OrdinalIgnoreCase);
            var changes = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in installed)
            {
                bool enabled;
                states.TryGetValue(mod.Key, out enabled);
                if (enabled != mod.Value) changes.Add(mod.Key, enabled);
            }
            if (changes.Count != 0) GeodeSaveData.SetEnabledStates(savePath ?? GeodeSaveData.DefaultPath(), changes);
        }

        internal static Dictionary<string, string> ReadModSettings(Dictionary<string, bool> mods, string savePath = null)
        {
            if (mods == null) return null;
            var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in mods.Keys) settings.Add(id, ReadSetting(SettingPath(id, savePath)));
            return settings;
        }

        internal static void ApplyModSettings(Dictionary<string, string> live, Dictionary<string, string> desired, string savePath = null)
        {
            if (live == null || desired == null) return;
            Installation.RequireGameClosed();
            var settings = new Dictionary<string, string>(desired, StringComparer.OrdinalIgnoreCase);
            var changes = new List<SettingChange>();
            try
            {
                foreach (var current in live)
                {
                    string value;
                    if (!settings.TryGetValue(current.Key, out value) || current.Value == value) continue;
                    var change = new SettingChange(SettingPath(current.Key, savePath), current.Value, value);
                    changes.Add(change);
                    if (value != null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(change.Path));
                        File.WriteAllText(change.Stage, value, new UTF8Encoding(false));
                    }
                }
                Installation.RequireGameClosed();
                foreach (var change in changes)
                {
                    if (ReadSetting(change.Path) != change.Previous)
                        throw new IOException(UiLanguage.Text("Los ajustes de un mod cambiaron durante el cambio de perfil."));
                    bool exists = change.Previous != null;
                    if (change.Value == null) File.Move(change.Path, change.Backup);
                    else if (exists) File.Replace(change.Stage, change.Path, change.Backup);
                    else File.Move(change.Stage, change.Path);
                    change.Applied = true;
                }
            }
            catch
            {
                for (int i = changes.Count - 1; i >= 0; i--)
                {
                    var change = changes[i];
                    if (!change.Applied) continue;
                    try
                    {
                        if (change.Previous == null) File.Delete(change.Path);
                        else if (File.Exists(change.Path)) File.Replace(change.Backup, change.Path, null);
                        else File.Move(change.Backup, change.Path);
                    }
                    catch (IOException error) { LauncherLog.Error("Profile settings rollback", error); }
                    catch (UnauthorizedAccessException error) { LauncherLog.Error("Profile settings rollback", error); }
                }
                throw;
            }
            finally { foreach (var change in changes) TryDelete(change.Stage); }
            foreach (var change in changes) TryDelete(change.Backup);
        }

        private sealed class SettingChange
        {
            internal readonly string Path, Stage, Backup, Previous, Value;
            internal bool Applied;
            internal SettingChange(string path, string previous, string value)
            {
                Path = path;
                Previous = previous;
                Value = value;
                string token = Guid.NewGuid().ToString("N");
                Stage = path + "." + token + ".tmp";
                Backup = path + "." + token + ".previous";
            }
        }

        private static bool ValidModId(string id)
        {
            return id != null && GeodeUpdates.ValidId(id) && !id.EndsWith(".") &&
                !Regex.IsMatch(id, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase);
        }

        private static bool ValidSettings(Dictionary<string, string> settings)
        {
            return settings == null || settings.All(item => ValidModId(item.Key) &&
                (item.Value == null || Encoding.UTF8.GetByteCount(item.Value) <= MaxSettingSize));
        }

        private static string SettingPath(string id, string savePath)
        {
            if (!ValidModId(id)) throw new InvalidDataException(UiLanguage.Text("No se pudieron leer los perfiles de juego."));
            string root = Path.GetDirectoryName(Path.GetDirectoryName(savePath ?? GeodeSaveData.DefaultPath()));
            string directory = Path.Combine(root, id);
            string path = Path.Combine(directory, "settings.json");
            foreach (string part in new[] { Path.GetDirectoryName(root), root, directory, path })
                if ((Directory.Exists(part) || File.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(UiLanguage.Text("No se pudieron leer los perfiles de juego."));
            return path;
        }

        private static string ReadSetting(string path)
        {
            if (!File.Exists(path)) return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
            {
                if (file.Length > MaxSettingSize) throw new IOException(UiLanguage.Text("Los ajustes de un mod son demasiado grandes para guardarlos en el perfil."));
                return reader.ReadToEnd();
            }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = MaxProfilesSize }; }
    }
}
