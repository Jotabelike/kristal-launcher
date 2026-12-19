using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;

namespace KristalLauncher
{
    internal sealed class TranslationSession : IDisposable
    {
        private const string CleanupArgument = "--translation-cleanup";
        private const string PackagePrefix = "kristal.translation-session-";
        private readonly EventWaitHandle finished;
        private bool disposed;
        internal string PackagePath { get; private set; }

        internal TranslationSession(string mods)
        {
            int pid;
            long started;
            using (var current = Process.GetCurrentProcess())
            {
                pid = current.Id;
                started = current.StartTime.ToUniversalTime().Ticks;
            }
            Guid token = Guid.NewGuid();
            PackagePath = Path.Combine(mods, PackageName(pid, token));
            finished = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "finished"));
            try
            {
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(token, "ready")))
                {
                    string args = string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3:N} \"{4}\"",
                        CleanupArgument, pid, started, token, PackagePath);
                    using (var worker = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                    }))
                    {
                        if (worker == null || !ready.WaitOne(TimeSpan.FromSeconds(5)))
                            throw new InvalidOperationException(UiLanguage.Text("No se pudo preparar la limpieza de la traducción."));
                    }
                }
            }
            catch (Win32Exception error)
            {
                finished.Set();
                finished.Dispose();
                throw new InvalidOperationException(UiLanguage.Text("No se pudo preparar la limpieza de la traducción."), error);
            }
            catch
            {
                finished.Set();
                finished.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { RemoveMatching(PackagePath); }
            finally
            {
                finished.Set();
                finished.Dispose();
            }
        }

        internal static bool TryRunCleanup(string[] args)
        {
            if (args.Length == 0 || args[0] != CleanupArgument) return false;
            int pid;
            long started;
            Guid token;
            if (args.Length != 5 || !int.TryParse(args[1], out pid) || !long.TryParse(args[2], out started) ||
                !Guid.TryParseExact(args[3], "N", out token))
                return true;
            string path = Path.GetFullPath(args[4]);
            string folder = Path.GetDirectoryName(path);
            if (Path.GetFileName(path) != PackageName(pid, token) ||
                !string.Equals(Path.GetFileName(folder), "mods", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "geode", StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                using (var parent = Process.GetProcessById(pid))
                {
                    if (parent.StartTime.ToUniversalTime().Ticks == started)
                    using (var ready = EventWaitHandle.OpenExisting(EventName(token, "ready")))
                    using (var finished = EventWaitHandle.OpenExisting(EventName(token, "finished")))
                    {
                        ready.Set();
                        while (!parent.WaitForExit(250) && !finished.WaitOne(0)) { }
                    }
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            catch (WaitHandleCannotBeOpenedException) { }

            for (int attempt = 0; attempt < 120 && !RemoveMatching(path); attempt++)
                Thread.Sleep(500);
            return true;
        }

        internal static void CollectAbandoned(string mods)
        {
            if (!Directory.Exists(mods) || Installation.IsGameRunning()) return;
            foreach (string path in Directory.GetFiles(mods, PackagePrefix + "*.geode"))
            {
                string[] parts = Path.GetFileNameWithoutExtension(path).Substring(PackagePrefix.Length).Split('-');
                int pid;
                Guid token;
                if (parts.Length != 2 || !int.TryParse(parts[0], out pid) || !Guid.TryParseExact(parts[1], "N", out token))
                    continue;
                try
                {
                    using (var owner = Process.GetProcessById(pid))
                        if (!owner.HasExited) continue;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { continue; }
                RemoveMatching(path);
            }
        }

        private static bool RemoveMatching(string path)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    if (GameTranslation.MatchesArchive(file)) File.Delete(path);
                return true;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string EventName(Guid token, string suffix)
        {
            return @"Local\Kristal.Translation." + token.ToString("N") + "." + suffix;
        }

        private static string PackageName(int pid, Guid token)
        {
            return PackagePrefix + pid.ToString(CultureInfo.InvariantCulture) + "-" + token.ToString("N") + ".geode";
        }
    }
}
