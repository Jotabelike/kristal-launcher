using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace KristalLauncher
{
    internal sealed class DiagnosticsPanel
    {
        private readonly Func<string> findGame, findSteam;
        private readonly Func<bool> canChange;
        private readonly Button diagnose;
        private readonly TextBlock status;
        private bool closed;

        internal DiagnosticsPanel(Window window, Func<string> findGame, Func<string> findSteam, Func<bool> canChange)
        {
            this.findGame = findGame;
            this.findSteam = findSteam;
            this.canChange = canChange;
            diagnose = (Button)window.FindName("DiagnoseInstallation");
            status = (TextBlock)window.FindName("DiagnosisStatus");
            diagnose.Click += async delegate
            {
                diagnose.IsEnabled = false;
                status.Text = UiLanguage.Text("Comprobando instalación…");
                try
                {
                    var result = await Task.Run(() => Inspect(findGame(), findSteam()));
                    if (!closed) status.Text = result;
                    LauncherLog.Write("Installation diagnostic completed.");
                }
                catch (Exception error) { if (!Expected(error)) throw; Report(error); }
                finally { if (!closed) diagnose.IsEnabled = true; }
            };
            ((Button)window.FindName("VerifySteamFiles")).Click += delegate
            {
                Run(delegate
                {
                    if (!canChange()) throw new InvalidOperationException(UiLanguage.Text("Termina las operaciones activas antes de reparar la instalación."));
                    Installation.RequireGameClosed();
                    string steam = findSteam();
                    string installed = Installation.FindGameDirectory(steam);
                    if (installed == null || !string.Equals(installed, findGame(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(UiLanguage.Text("Selecciona la instalación de Steam para verificar sus archivos."));
                    OpenPath("steam://validate/" + Installation.AppId);
                    status.Text = UiLanguage.Text("Steam comprobará los archivos del juego.");
                });
            };
            ((Button)window.FindName("RepairGeode")).Click += delegate
            {
                Run(delegate
                {
                    if (!canChange()) throw new InvalidOperationException(UiLanguage.Text("Termina las operaciones activas antes de reparar la instalación."));
                    Installation.RequireGameClosed();
                    OpenPath("https://geode-sdk.org/install");
                    status.Text = UiLanguage.Text("Descarga el instalador oficial de Geode y elige la carpeta del juego.");
                });
            };
            ((Button)window.FindName("OpenGameFolder")).Click += delegate { Run(() => OpenDirectory(findGame())); };
            ((Button)window.FindName("OpenGeodeLogs")).Click += delegate
            {
                Run(delegate
                {
                    string game = findGame();
                    OpenDirectory(game == null ? null : Path.Combine(game, "geode", "logs"));
                });
            };
            ((Button)window.FindName("OpenGeodeCrashes")).Click += delegate
            {
                Run(delegate
                {
                    string game = findGame();
                    OpenDirectory(game == null ? null : Path.Combine(game, "geode", "crashlogs"));
                });
            };
            ((Button)window.FindName("OpenKristalLogs")).Click += delegate
            {
                Run(delegate { Directory.CreateDirectory(LauncherLog.Folder); OpenDirectory(LauncherLog.Folder); });
            };
            window.Closed += delegate { closed = true; };
        }

        internal static string Inspect(string game, string steam)
        {
            var lines = new List<string>();
            lines.Add(UiLanguage.Text(steam == null ? "Steam: no detectado" : "Steam: detectado"));
            if (game == null || !File.Exists(Path.Combine(game, Installation.GameExecutableName)))
            {
                lines.Add(UiLanguage.Text("Geometry Dash: no encontrado"));
                return string.Join("\n", lines);
            }
            string gd, geode;
            GeodeUpdates.ReadInstalledVersions(game, out gd, out geode);
            lines.Add("Geometry Dash: " + (gd ?? UiLanguage.Text("versión desconocida")));
            if (!Directory.Exists(Path.Combine(game, "Resources"))) lines.Add(UiLanguage.Text("Falta la carpeta Resources del juego."));
            if (!File.Exists(Path.Combine(game, "Geode.dll")))
                lines.Add(UiLanguage.Text("Geode: no instalado"));
            else
            {
                lines.Add("Geode: " + (geode ?? UiLanguage.Text("versión desconocida")));
                var catalog = GeodeCatalog.Read(game, readIcons: false);
                lines.Add(UiLanguage.Format("{0} mods detectados", catalog.Mods.Count));
                if (catalog.Skipped != 0) lines.Add(UiLanguage.Format("{0} paquetes de mods no se pudieron leer.", catalog.Skipped));
                if (catalog.Error != null) lines.Add(catalog.Error);
                if (catalog.SettingsError != null) lines.Add(catalog.SettingsError);
            }
            return string.Join("\n", lines);
        }

        internal static void OpenPath(string target)
        {
            using (var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { }
        }

        private static void OpenDirectory(string directory)
        {
            if (directory == null || !Directory.Exists(directory))
                throw new DirectoryNotFoundException(UiLanguage.Text("La carpeta todavía no existe."));
            OpenPath(directory);
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception error) { if (!Expected(error)) throw; Report(error); }
        }
        private void Report(Exception error)
        {
            LauncherLog.Error("Diagnostics", error);
            if (!closed) status.Text = error.Message;
        }
        private static bool Expected(Exception error)
        {
            return LaunchSettings.IsSettingsError(error) || error is InvalidDataException || error is InvalidOperationException ||
                error is ArgumentException || error is Win32Exception;
        }
    }
}
