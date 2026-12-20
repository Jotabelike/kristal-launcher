using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace KristalLauncher
{
    internal static class GeodeSaveData
    {
        private const int MaxJsonLength = 8 * 1024 * 1024;
        private const string StateKey = "should-load-";

        internal static string DefaultPath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "GeometryDash", "geode", "mods", "geode.loader", "saved.json");
        }

        internal static Dictionary<string, object> Read(string path)
        {
            return Parse(ReadText(path));
        }

        internal static bool IsDisabled(Dictionary<string, object> settings, string id)
        {
            object enabled;
            return settings.TryGetValue(StateKey + id, out enabled) && enabled is bool && !(bool)enabled;
        }

        internal static void SetEnabled(string path, string id, bool enabled)
        {
            SetEnabledStates(path, new Dictionary<string, bool> { { id, enabled } });
        }

        internal static void SetEnabledStates(string path, Dictionary<string, bool> states)
        {
            Installation.RequireGameClosed();
            string current = ReadText(path);
            var settings = Parse(current);
            foreach (var state in states) settings[StateKey + state.Key] = state.Value;

            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, Serializer().Serialize(settings), new UTF8Encoding(false));
                Installation.RequireGameClosed();
                if (!string.Equals(ReadText(path), current, StringComparison.Ordinal))
                    throw new IOException(UiLanguage.Text("Geode cambió su configuración. Recarga la lista e inténtalo de nuevo."));

                if (current == null)
                    File.Move(temporary, path);
                else
                    File.Replace(temporary, path, null);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string ReadText(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                {
                    if (stream.Length > MaxJsonLength)
                        throw new InvalidDataException(UiLanguage.Text("El archivo de configuración de Geode es demasiado grande para editarlo."));
                    return reader.ReadToEnd();
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (DecoderFallbackException) { throw new InvalidDataException(UiLanguage.Text("No se pudo leer la configuración de Geode.")); }
        }

        private static Dictionary<string, object> Parse(string data)
        {
            if (data == null)
                return new Dictionary<string, object>();

            string error = UiLanguage.Text("No se pudo leer la configuración de Geode.");
            try
            {
                var settings = Serializer().DeserializeObject(data) as Dictionary<string, object>;
                if (settings == null)
                    throw new InvalidDataException(error);
                return settings;
            }
            catch (ArgumentException) { throw new InvalidDataException(error); }
            catch (InvalidOperationException) { throw new InvalidDataException(error); }
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxJsonLength, RecursionLimit = 96 };
        }
    }
}
