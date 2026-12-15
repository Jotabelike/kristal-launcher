using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class GeodeTransfer
    {
        internal readonly int Package;
        internal readonly int PackageCount;
        internal readonly long Received;
        internal readonly long? Length;
        internal readonly bool Applying;

        internal GeodeTransfer(int package, int packageCount, long received, long? length, bool applying = false)
        {
            Package = package;
            PackageCount = packageCount;
            Received = received;
            Length = length;
            Applying = applying;
        }
    }

    internal sealed class DownloadCapsule
    {
        private static readonly Geometry Checkmark = Geometry.Parse("M1,6 L5,10 12,2");
        private static readonly Geometry Warning = Geometry.Parse("M6,1 V7 M6,10 V11");

        internal sealed class Operation
        {
            internal readonly string Name;
            internal IProgress<GeodeTransfer> Progress;
            internal GeodeTransfer Latest;

            internal Operation(string name) { Name = name; }
        }

        private readonly ActivityCapsule capsule;
        private readonly TextBlock title;
        private readonly TextBlock badge;
        private readonly TextBlock status;
        private readonly TextBlock bytes;
        private readonly ProgressBar progress;
        private readonly Path icon;
        private readonly Geometry downloadIcon;
        private readonly Brush downloadStroke;
        private readonly List<Operation> operations = new List<Operation>();
        private readonly DispatcherTimer preview = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        private bool indeterminate;

        internal DownloadCapsule(Window window, ActivityCapsuleGroup group)
        {
            capsule = new ActivityCapsule(window, group, "DownloadCapsule", 269, 104,
                UiLanguage.Text("Mostrar progreso de descarga"), UiLanguage.Text("Ocultar progreso de descarga"));
            title = (TextBlock)window.FindName("DownloadCapsuleTitle");
            badge = (TextBlock)window.FindName("DownloadCapsuleBadge");
            status = (TextBlock)window.FindName("DownloadCapsuleStatus");
            bytes = (TextBlock)window.FindName("DownloadCapsuleBytes");
            progress = (ProgressBar)window.FindName("DownloadCapsuleProgress");
            icon = (Path)window.FindName("DownloadCapsuleIcon");
            downloadIcon = icon.Data;
            downloadStroke = icon.Stroke;
            capsule.PreferIconOnly(true);
            capsule.ExpansionChanged += UpdateIndeterminate;
            preview.Tick += delegate { preview.Stop(); capsule.Collapse(); };
            dismiss.Tick += delegate { dismiss.Stop(); capsule.Dismiss(); };
            window.Closed += delegate
            {
                preview.Stop();
                dismiss.Stop();
                operations.Clear();
                indeterminate = false;
                UpdateIndeterminate();
            };
        }

        internal Operation Begin(string name)
        {
            var operation = new Operation(name);
            operation.Progress = new Progress<GeodeTransfer>(value =>
            {
                if (!operations.Contains(operation)) return;
                operation.Latest = value;
                if (operations[operations.Count - 1] == operation) Display(operation);
            });
            operations.Add(operation);
            preview.Stop();
            dismiss.Stop();
            icon.Data = downloadIcon;
            icon.Stroke = downloadStroke;
            Display(operation);
            capsule.Show(true);
            capsule.Open();
            preview.Start();
            return operation;
        }

        internal void Finish(Operation operation, bool success)
        {
            if (!operations.Remove(operation))
                return;
            if (operations.Count > 0)
            {
                Display(operations[operations.Count - 1]);
                return;
            }

            preview.Stop();
            dismiss.Stop();
            title.Text = operation.Name;
            status.Text = UiLanguage.Text(success ? "Instalación completada" : "No se completó la instalación");
            bytes.Text = "";
            SetProgress(null, false);
            icon.Data = success ? Checkmark : Warning;
            icon.Stroke = success ? Brushes.PaleGreen : Brushes.LightSalmon;
            capsule.Show(true);
            capsule.Open();
            dismiss.Start();
        }

        private void Display(Operation operation)
        {
            title.Text = operation.Name;
            var transfer = operation.Latest;
            if (transfer == null || transfer.Applying)
            {
                status.Text = UiLanguage.Text(transfer == null ? "Preparando descarga…" : "Verificando e instalando…");
                bytes.Text = "";
                SetProgress(null, true);
                return;
            }

            status.Text = transfer.PackageCount == 1 ? UiLanguage.Text("Descargando paquete…") :
                UiLanguage.Format("Descargando paquete {0} de {1}…", transfer.Package, transfer.PackageCount);
            bool known = transfer.Length.GetValueOrDefault() > 0;
            bytes.Text = known ? UiLanguage.Format("{0} de {1}", FormatBytes(transfer.Received), FormatBytes(transfer.Length.Value)) :
                UiLanguage.Format("{0} recibidos", FormatBytes(transfer.Received));
            SetProgress(known ? Math.Min(100, transfer.Received * 100.0 / transfer.Length.Value) : (double?)null, !known);
        }

        private void SetProgress(double? percent, bool unknown)
        {
            indeterminate = unknown;
            progress.Value = percent.GetValueOrDefault();
            progress.Visibility = percent.HasValue || unknown ? Visibility.Visible : Visibility.Collapsed;
            bytes.Visibility = bytes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            badge.Text = percent.HasValue ? UiLanguage.Format("{0:0}%", Math.Floor(percent.Value)) : "";
            UpdateIndeterminate();
        }

        private void UpdateIndeterminate()
        {
            progress.IsIndeterminate = indeterminate && capsule.IsExpanded && ActivityCapsule.ShouldAnimate();
        }

        private static string FormatBytes(long count)
        {
            if (count < 1024) return UiLanguage.Format("{0} B", count);
            return count >= 1024 * 1024 ? UiLanguage.Format("{0:0.0} MB", count / (1024.0 * 1024)) :
                UiLanguage.Format("{0:0} KB", count / 1024.0);
        }
    }
}
