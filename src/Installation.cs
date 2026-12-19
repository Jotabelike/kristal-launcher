using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal static class Installation
    {
        internal const string AppId = "322170";
        internal const string GameProcessName = "GeometryDash";
        internal const string GameExecutableName = GameProcessName + ".exe";
        private static readonly Regex LibraryPath = new Regex(@"^\s*""(?:path|\d+)""[ \t]+""([^""\r\n]+)""", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        private static readonly Regex InstallDir = new Regex(@"^\s*""installdir""[ \t]+""([^""\r\n]+)""", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        internal static string FindSteam()
        {
            const string valveKey = @"SOFTWARE\Valve\Steam";
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string[] roots =
            {
                ReadRegistry(Registry.CurrentUser, valveKey, "SteamPath"),
                ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                ReadRegistry(Registry.LocalMachine, valveKey, "InstallPath"),
                string.IsNullOrEmpty(programFiles) ? null : Path.Combine(programFiles, "Steam")
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                    continue;

                string executable = Path.Combine(root, "steam.exe");
                if (File.Exists(executable))
                    return Path.GetFullPath(executable);
            }

            return null;
        }

        internal static void RequireGameClosed()
        {
            if (IsGameRunning())
                throw new IOException(UiLanguage.Text("Cierra Geometry Dash antes de aplicar este cambio."));
        }

        internal static bool IsGameRunning()
        {
            int session;
            using (Process current = Process.GetCurrentProcess())
                session = current.SessionId;

            Process[] games = Process.GetProcessesByName(GameProcessName);
            try
            {
                foreach (Process game in games)
                {
                    try
                    {
                        if (game.SessionId == session && !game.HasExited)
                            return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { throw new IOException(UiLanguage.Text("No se pudo verificar que Geometry Dash esté cerrado.")); }
                }
            }
            finally
            {
                foreach (Process game in games) game.Dispose();
            }
            return false;
        }

        internal static string FindGameDirectory(string steamExecutable)
        {
            if (string.IsNullOrEmpty(steamExecutable))
                return null;

            string steam = Path.GetDirectoryName(steamExecutable);
            string steamApps = Path.Combine(steam, "steamapps");
            foreach (Match match in LibraryPath.Matches(ReadSteamFile(Path.Combine(steamApps, "libraryfolders.vdf"))))
            {
                string library = match.Groups[1].Value.Replace(@"\\", @"\");
                if (library.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(library))
                    continue;

                string game = GameInLibrary(Path.Combine(library, "steamapps"));
                if (game != null)
                    return game;
            }

            return GameInLibrary(steamApps);
        }

        private static string GameInLibrary(string steamApps)
        {
            var match = InstallDir.Match(ReadSteamFile(Path.Combine(steamApps, "appmanifest_" + AppId + ".acf")));
            string name = match.Success ? match.Groups[1].Value : "Geometry Dash";
            if (name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;

            string folder = Path.Combine(steamApps, "common", name);
            return File.Exists(Path.Combine(folder, GameExecutableName)) ? folder : null;
        }

        private static string ReadSteamFile(string path)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) { return string.Empty; }
            catch (UnauthorizedAccessException) { return string.Empty; }
            catch (SecurityException) { return string.Empty; }
        }

        private static string ReadRegistry(RegistryKey root, string path, string name)
        {
            try
            {
                using (RegistryKey key = root.OpenSubKey(path))
                    return key == null ? null : key.GetValue(name) as string;
            }
            catch (SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
        }
    }
}
