using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal static class LauncherUpdateInstaller
    {
        private const string ApplyArgument = "--apply-kristal-update";
        private const string WorkerName = "KristalUpdater.exe";
        private const string BackupName = "previous-launcher.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{DD0BE2D1-3F96-4E79-A332-B58A4B78363D}_is1";

        private static string JobsRoot
        {
            get { return Path.Combine(Path.GetTempPath(), "KristalLauncherUpdates"); }
        }

        internal static bool IsInstalled(string executable)
        {
            if (!string.Equals(Path.GetFileName(executable), "Kristal Launcher.exe", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view))
                using (var key = root.OpenSubKey(UninstallKey))
                {
                    var location = key == null ? null : key.GetValue("InstallLocation") as string;
                    if (location == null || !Path.IsPathRooted(location)) continue;
                    if (string.Equals(Path.GetFullPath(Path.Combine(location, "Kristal Launcher.exe")),
                        Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException ||
                    error is ArgumentException)) throw;
            }
            return false;
        }

        internal static string CreateJob()
        {
            string directory = Path.Combine(JobsRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        internal static string PayloadPath(string job, LauncherUpdate update)
        {
            return Path.Combine(job, update.Installer ? LauncherUpdates.InstallerName : LauncherUpdates.PortableName);
        }

        internal static void Start(string job, LauncherUpdate update)
        {
            string target = Assembly.GetExecutingAssembly().Location;
            string payload = PayloadPath(job, update);
            VerifyExecutable(payload, update.Version, update.Installer);
            string workerPath = Path.Combine(job, WorkerName);
            File.Copy(target, workerPath);
            Guid token = Guid.NewGuid();

            using (var current = Process.GetCurrentProcess())
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName(token)))
            {
                string args = string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3:N} \"{4}\" {5} {6} {7}",
                    ApplyArgument, current.Id, current.StartTime.ToUniversalTime().Ticks, token, target,
                    update.Version, update.Hash, update.Installer ? "installer" : "portable");
                using (var worker = Process.Start(new ProcessStartInfo(workerPath, args)
                {
                    WorkingDirectory = job,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    if (worker == null)
                        throw new InvalidOperationException(UiLanguage.Text("No se pudo iniciar el instalador de actualización."));
                    if (!ready.WaitOne(TimeSpan.FromSeconds(10)))
                    {
                        try
                        {
                            if (!worker.HasExited) worker.Kill();
                        }
                        catch (InvalidOperationException) { }
                        throw new InvalidOperationException(UiLanguage.Text("No se pudo iniciar el instalador de actualización."));
                    }
                }
            }
        }

        internal static bool TryRun(string[] args)
        {
            if (args.Length == 0 || args[0] != ApplyArgument) return false;
            int pid;
            long started;
            Guid token;
            Version version;
            if (args.Length != 8 || !int.TryParse(args[1], out pid) || !long.TryParse(args[2], out started) ||
                !Guid.TryParseExact(args[3], "N", out token) || !Version.TryParse(args[5], out version) ||
                !LauncherUpdates.IsDigest(args[6]) || (args[7] != "installer" && args[7] != "portable"))
                return true;

            bool installer = args[7] == "installer";
            string self = Assembly.GetExecutingAssembly().Location;
            string job = Path.GetDirectoryName(self);
            Guid jobId;
            if (Path.GetFileName(self) != WorkerName ||
                !Guid.TryParseExact(Path.GetFileName(job), "N", out jobId) ||
                !string.Equals(Path.GetDirectoryName(job), JobsRoot, StringComparison.OrdinalIgnoreCase))
                return true;

            string target;
            string payload = Path.Combine(job, installer ? LauncherUpdates.InstallerName : LauncherUpdates.PortableName);
            bool acknowledged = false;
            try
            {
                target = Path.GetFullPath(args[4]);
                Version current = Assembly.GetExecutingAssembly().GetName().Version;
                if (version <= current || (installer && !IsInstalled(target))) return true;
                VerifyExecutable(target, current, false);
                VerifyExecutable(payload, version, installer);
                LauncherUpdates.VerifyDigest(payload, args[6]);
                using (var parent = Process.GetProcessById(pid))
                using (var ready = EventWaitHandle.OpenExisting(ReadyName(token)))
                {
                    if (parent.StartTime.ToUniversalTime().Ticks != started ||
                        !string.Equals(parent.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase))
                        return true;
                    ready.Set();
                    acknowledged = true;
                    if (!parent.WaitForExit(45000))
                        throw new InvalidOperationException(UiLanguage.Text("Kristal sigue abierto. Intenta actualizar de nuevo."));
                }
            }
            catch (Exception error)
            {
                if (acknowledged)
                    MessageBox.Show(error.Message, TaskbarIdentity.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return true;
            }

            bool restarted = false;
            try
            {
                bool first;
                using (var barrier = new Mutex(false, Program.InstanceName, out first))
                {
                    if (!first)
                        throw new InvalidOperationException(UiLanguage.Text("Kristal sigue abierto. Intenta actualizar de nuevo."));
                    LauncherUpdates.VerifyDigest(payload, args[6]);
                    if (installer) InstallSetup(target, payload, version, job);
                    else ReplacePortable(target, payload, version, args[6]);
                }
                Restart(target);
                restarted = true;
            }
            catch (Exception error)
            {
                MessageBox.Show(UiLanguage.Text("No se pudo aplicar la actualización.") + "\n" + error.Message,
                    TaskbarIdentity.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                if (!restarted && File.Exists(target))
                {
                    try { Restart(target); }
                    catch (Win32Exception) { }
                }
                DiscardJob(job);
            }
            return true;
        }

        private static void ReplacePortable(string target, string payload, Version version, string digest)
        {
            string suffix = Guid.NewGuid().ToString("N");
            string stage = target + "." + suffix + ".tmp";
            string backup = target + "." + suffix + ".bak";
            try
            {
                File.Copy(payload, stage);
                LauncherUpdates.VerifyDigest(stage, digest);
                VerifyExecutable(stage, version, false);
                File.Replace(stage, target, backup);
                try { VerifyExecutable(target, version, false); }
                catch
                {
                    File.Replace(backup, target, null);
                    throw;
                }
                TryDelete(backup);
            }
            finally { TryDelete(stage); }
        }

        private static void InstallSetup(string target, string payload, Version version, string job)
        {
            string backup = Path.Combine(job, BackupName);
            File.Copy(target, backup);
            string directory = Path.GetDirectoryName(target);
            bool desktopShortcut = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "Kristal Launcher.lnk"));
            string arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"" + directory +
                "\" /TASKS=\"" + (desktopShortcut ? "desktopicon" : "") + "\"";
            try
            {
                using (var setup = Process.Start(new ProcessStartInfo(payload, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = job
                }))
                {
                    if (setup == null) throw new InvalidOperationException(UiLanguage.Text("No se pudo iniciar el instalador de actualización."));
                    setup.WaitForExit();
                    if (setup.ExitCode != 0)
                        throw new InvalidOperationException(UiLanguage.Format("El instalador terminó con el código {0}.", setup.ExitCode));
                }
                VerifyExecutable(target, version, false);
                TryDelete(backup);
            }
            catch
            {
                string stage = target + "." + Guid.NewGuid().ToString("N") + ".restore";
                try
                {
                    File.Copy(backup, stage);
                    if (File.Exists(target)) File.Replace(stage, target, null);
                    else File.Move(stage, target);
                    TryDelete(backup);
                }
                finally { TryDelete(stage); }
                throw;
            }
        }

        internal static void VerifyExecutable(string path, Version version, bool installer)
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var fileVersion = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            if (!string.Equals((info.ProductName ?? "").Trim(), TaskbarIdentity.DisplayName, StringComparison.Ordinal) || fileVersion != version ||
                (!installer && AssemblyName.GetAssemblyName(path).Version != version))
                throw new InvalidDataException(UiLanguage.Text("El ejecutable descargado no corresponde a la versión anunciada de Kristal."));
        }

        private static void Restart(string target)
        {
            using (var process = Process.Start(new ProcessStartInfo(target)
            {
                WorkingDirectory = Path.GetDirectoryName(target),
                UseShellExecute = false
            })) { }
        }

        internal static void DiscardJob(string job)
        {
            foreach (string name in new[] { LauncherUpdates.PortableName, LauncherUpdates.InstallerName, WorkerName })
                TryDelete(Path.Combine(job, name));
            try { Directory.Delete(job, false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void CollectOldJobs()
        {
            if (!Directory.Exists(JobsRoot)) return;
            try
            {
                foreach (string directory in Directory.GetDirectories(JobsRoot))
                {
                    Guid token;
                    if (Guid.TryParseExact(Path.GetFileName(directory), "N", out token) &&
                        Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow.AddDays(-1))
                        DiscardJob(directory);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string ReadyName(Guid token) { return @"Local\Kristal.Update." + token.ToString("N"); }
    }
}
