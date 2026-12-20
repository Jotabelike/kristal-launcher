using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace KristalLauncher
{
    internal static class LauncherLog
    {
        private static readonly object sync = new object();
        internal static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kristal Launcher", "Logs"); } }
        internal static void Write(string message)
        {
            lock (sync)
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    string current = Path.Combine(Folder, "kristal.log");
                    if (File.Exists(current) && new FileInfo(current).Length > 2 * 1024 * 1024)
                    {
                        string previous = Path.Combine(Folder, "kristal-previous.log");
                        if (File.Exists(previous)) File.Replace(current, previous, null);
                        else File.Move(current, previous);
                    }
                    File.AppendAllText(current, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "  " +
                        message.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine, new UTF8Encoding(false));
                }
                catch (Exception error) { if (!LaunchSettings.IsSettingsError(error)) throw; }
            }
        }

        internal static void Error(string context, Exception error)
        {
            Write(context + ": " + error.GetType().Name + ": " + error.Message + " " + (error.StackTrace ?? ""));
        }
    }
}
