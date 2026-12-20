using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        internal enum DownloadKind { Mod, Texture }
        internal enum DownloadState { Queued, Running, Cancelling, Completed, Failed, Cancelled }

        private static readonly Geometry Checkmark = Geometry.Parse("M1,6 L5,10 12,2");
        private static readonly Geometry Warning = Geometry.Parse("M6,1 V7 M6,10 V11");

        internal sealed class Operation : INotifyPropertyChanged
        {
            internal readonly string Key;
            internal readonly DownloadKind Kind;
            internal readonly Func<Operation, CancellationToken, Task> Execute;
            internal TaskCompletionSource<bool> Completion = new TaskCompletionSource<bool>();
            internal CancellationTokenSource Cancellation;
            internal DownloadState State = DownloadState.Queued;
            internal IProgress<GeodeTransfer> Progress;
            internal GeodeTransfer Latest;
            internal string Error;

            public string Name { get; private set; }
            public string Category { get { return UiLanguage.Text(Kind == DownloadKind.Mod ? "Mods de Geode" : "Texture Packs"); } }
            public bool IsTerminal { get { return State == DownloadState.Completed || State == DownloadState.Failed || State == DownloadState.Cancelled; } }
            public bool Succeeded { get { return State == DownloadState.Completed; } }
            public bool Failed { get { return State == DownloadState.Failed; } }
            public bool CanCancel { get { return State == DownloadState.Queued || State == DownloadState.Running && (Latest == null || !Latest.Applying); } }
            public bool CanRetry { get { return State == DownloadState.Failed || State == DownloadState.Cancelled; } }
            public bool HasProgress { get { return State == DownloadState.Running || State == DownloadState.Cancelling; } }
            public bool IsIndeterminate { get { return HasProgress && (Latest == null || Latest.Applying || Latest.Length.GetValueOrDefault() <= 0); } }
            public double Percent { get { return Latest == null || Latest.Length.GetValueOrDefault() <= 0 ? 0 : Math.Min(100, Latest.Received * 100.0 / Latest.Length.Value); } }
            public string PercentText { get { return HasProgress && !IsIndeterminate ? UiLanguage.Format("{0:0}%", Math.Floor(Percent)) : ""; } }
            public string Status
            {
                get
                {
                    switch (State)
                    {
                        case DownloadState.Queued: return UiLanguage.Text("En cola");
                        case DownloadState.Cancelling: return UiLanguage.Text("Cancelando…");
                        case DownloadState.Completed: return UiLanguage.Text("Instalación completada");
                        case DownloadState.Failed: return UiLanguage.Text("No se completó la instalación");
                        case DownloadState.Cancelled: return UiLanguage.Text("Descarga cancelada");
                        default:
                            if (Latest == null) return UiLanguage.Text("Preparando descarga…");
                            if (Latest.Applying) return UiLanguage.Text("Verificando e instalando…");
                            return Latest.PackageCount == 1 ? UiLanguage.Text("Descargando paquete…") :
                                UiLanguage.Format("Descargando paquete {0} de {1}…", Latest.Package, Latest.PackageCount);
                    }
                }
            }
            public string Detail
            {
                get
                {
                    if (Failed) return Error ?? "";
                    if (!HasProgress || Latest == null || Latest.Applying) return "";
                    return Latest.Length.GetValueOrDefault() > 0 ? UiLanguage.Format("{0} de {1}", FormatBytes(Latest.Received), FormatBytes(Latest.Length.Value)) :
                        UiLanguage.Format("{0} recibidos", FormatBytes(Latest.Received));
                }
            }

            internal Operation(string key, string name, DownloadKind kind, Func<Operation, CancellationToken, Task> execute)
            {
                Key = key;
                Name = name;
                Kind = kind;
                Execute = execute;
            }

            internal void Notify()
            {
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs(string.Empty));
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly ActivityCapsule capsule;
        private readonly Border surface;
        private readonly TextBlock title, badge, summary;
        private readonly Button clear;
        private readonly Path icon;
        private readonly Geometry downloadIcon;
        private readonly Brush downloadStroke;
        private readonly ObservableCollection<Operation> entries = new ObservableCollection<Operation>();
        private readonly List<Operation> pending = new List<Operation>();
        private readonly DispatcherTimer preview = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        private Operation running;
        private bool processing, closed;

        internal bool IsBusy { get { return running != null || pending.Count > 0; } }
        internal Func<bool> CanRun { get; set; }
        internal event Action Changed;

        internal DownloadCapsule(Window window, ActivityCapsuleGroup group)
        {
            capsule = new ActivityCapsule(window, group, "DownloadCapsule", 358, 320,
                UiLanguage.Text("Mostrar gestor de descargas"), UiLanguage.Text("Ocultar gestor de descargas"));
            surface = (Border)window.FindName("DownloadCapsule");
            title = (TextBlock)window.FindName("DownloadCapsuleTitle");
            badge = (TextBlock)window.FindName("DownloadCapsuleBadge");
            summary = (TextBlock)window.FindName("DownloadManagerSummary");
            clear = (Button)window.FindName("DownloadManagerClear");
            icon = (Path)window.FindName("DownloadCapsuleIcon");
            downloadIcon = icon.Data;
            downloadStroke = icon.Stroke;
            var list = (ItemsControl)window.FindName("DownloadManagerItems");
            list.ItemsSource = entries;
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(RowAction));
            clear.Click += delegate { ClearFinished(); };
            PointerDrag.AttachVerticalScroll((ScrollViewer)window.FindName("DownloadManagerScroll"));
            capsule.PreferIconOnly(true);
            preview.Tick += delegate
            {
                preview.Stop();
                if (surface.IsMouseOver || surface.IsKeyboardFocusWithin) capsule.KeepOpen();
                else capsule.Collapse();
            };
            dismiss.Tick += delegate
            {
                if (capsule.IsExpanded && (surface.IsMouseOver || surface.IsKeyboardFocusWithin)) return;
                dismiss.Stop();
                if (!IsBusy && entries.All(entry => entry.Succeeded)) capsule.Dismiss();
            };
            window.Closed += delegate
            {
                closed = true;
                preview.Stop();
                dismiss.Stop();
                foreach (var entry in pending) entry.Completion.TrySetResult(false);
                pending.Clear();
                if (running != null && running.Cancellation != null) running.Cancellation.Cancel();
            };
        }

        internal static string Key(DownloadKind kind, string game, string id)
        {
            return kind.ToString() + "|" + (game ?? "") + "|" + id;
        }

        internal bool IsPending(string key)
        {
            return entries.Any(entry => !entry.IsTerminal && string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        internal bool HasPending(DownloadKind kind)
        {
            return entries.Any(entry => entry.Kind == kind && !entry.IsTerminal);
        }

        internal Task<bool> Enqueue(string key, string name, DownloadKind kind, Func<Operation, CancellationToken, Task> execute)
        {
            if (closed || IsPending(key)) return Task.FromResult(false);
            foreach (var previous in entries.Where(entry => entry.IsTerminal && string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase)).ToArray())
                entries.Remove(previous);
            var operation = new Operation(key, name, kind, execute);
            entries.Add(operation);
            pending.Add(operation);
            OpenPreview();
            Publish();
            RunQueue();
            return operation.Completion.Task;
        }

        private void RowAction(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var entry = button == null ? null : button.DataContext as Operation;
            if (entry == null) return;
            args.Handled = true;
            capsule.KeepOpen();
            if (button.Tag as string == "cancel") Cancel(entry);
            else if (button.Tag as string == "retry") Retry(entry);
        }

        private void Cancel(Operation entry)
        {
            if (closed || !entry.CanCancel) return;
            if (pending.Remove(entry))
            {
                entry.State = DownloadState.Cancelled;
                entry.Notify();
                Publish();
                entry.Completion.TrySetResult(false);
                return;
            }
            if (entry != running || entry.Cancellation == null) return;
            entry.State = DownloadState.Cancelling;
            entry.Notify();
            Publish();
            entry.Cancellation.Cancel();
        }

        private void Retry(Operation entry)
        {
            if (closed || !entry.CanRetry || IsPending(entry.Key)) return;
            entry.Completion = new TaskCompletionSource<bool>();
            entry.State = DownloadState.Queued;
            entry.Latest = null;
            entry.Error = null;
            entries.Remove(entry);
            entries.Add(entry);
            pending.Add(entry);
            entry.Notify();
            OpenPreview();
            Publish();
            RunQueue();
        }

        private async void RunQueue()
        {
            if (processing || closed) return;
            processing = true;
            try
            {
                while (!closed && pending.Count > 0)
                {
                    var entry = pending[0];
                    pending.RemoveAt(0);
                    running = entry;
                    entry.State = DownloadState.Running;
                    var cancellation = new CancellationTokenSource();
                    entry.Cancellation = cancellation;
                    entry.Progress = new Progress<GeodeTransfer>(value =>
                    {
                        if (closed || running != entry || entry.Cancellation != cancellation) return;
                        entry.Latest = value;
                        entry.Notify();
                        RefreshHeader();
                    });
                    entry.Notify();
                    Publish();
                    try
                    {
                        if (CanRun != null && !CanRun())
                            throw new InvalidOperationException(UiLanguage.Text("Termina las operaciones activas antes de instalar una descarga."));
                        await entry.Execute(entry, cancellation.Token);
                        entry.State = DownloadState.Completed;
                    }
                    catch (Exception error)
                    {
                        entry.State = cancellation.IsCancellationRequested ? DownloadState.Cancelled : DownloadState.Failed;
                        if (entry.State == DownloadState.Failed)
                        {
                            entry.Error = error.Message;
                            LauncherLog.Error("Download " + entry.Name, error);
                        }
                    }
                    finally
                    {
                        entry.Cancellation = null;
                        cancellation.Dispose();
                        running = null;
                        if (!closed)
                        {
                            entry.Notify();
                            TrimHistory();
                            Publish();
                        }
                        entry.Completion.TrySetResult(entry.Succeeded);
                    }
                }
            }
            finally { processing = false; }
            if (!closed && entries.Count > 0 && !IsBusy)
            {
                preview.Stop();
                capsule.Show(true);
                capsule.Open();
                if (entries.All(entry => entry.Succeeded)) dismiss.Start();
            }
        }

        private void OpenPreview()
        {
            preview.Stop();
            dismiss.Stop();
            capsule.Show(true);
            capsule.Open();
            preview.Start();
        }

        private void ClearFinished()
        {
            foreach (var entry in entries.Where(item => item.IsTerminal).ToArray()) entries.Remove(entry);
            Publish();
            if (entries.Count == 0) capsule.Dismiss();
        }

        private void TrimHistory()
        {
            while (entries.Count(item => item.IsTerminal) > 20)
                entries.Remove(entries.First(item => item.IsTerminal));
        }

        private void Publish()
        {
            if (closed) return;
            RefreshHeader();
            var changed = Changed;
            if (changed != null) changed();
        }

        private void RefreshHeader()
        {
            int count = pending.Count + (running == null ? 0 : 1);
            title.Text = UiLanguage.Text("Descargas");
            badge.Text = count > 1 ? count.ToString(UiLanguage.Culture) : running == null ? "" : running.PercentText;
            summary.Text = count > 0 ? UiLanguage.Format("{0} en curso · {1} en cola", running == null ? 0 : 1, pending.Count) :
                UiLanguage.Format("{0} finalizadas", entries.Count);
            clear.IsEnabled = entries.Any(entry => entry.IsTerminal);
            bool allSucceeded = entries.Count > 0 && entries.All(entry => entry.Succeeded);
            bool hasFailure = entries.Any(entry => entry.Failed);
            icon.Data = count > 0 ? downloadIcon : allSucceeded ? Checkmark : hasFailure ? Warning : downloadIcon;
            icon.Stroke = count > 0 ? downloadStroke : allSucceeded ? Brushes.PaleGreen : hasFailure ? Brushes.LightSalmon : downloadStroke;
        }

        private static string FormatBytes(long count)
        {
            if (count < 1024) return UiLanguage.Format("{0} B", count);
            return count >= 1024 * 1024 ? UiLanguage.Format("{0:0.0} MB", count / (1024.0 * 1024)) :
                UiLanguage.Format("{0:0} KB", count / 1024.0);
        }
    }
}
