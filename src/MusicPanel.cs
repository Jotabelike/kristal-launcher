using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal sealed class MusicPanel
    {
        private readonly Window window;
        private readonly Func<string> gameDirectory;
        private readonly string saveDirectory;
        private readonly ListBox list;
        private readonly TextBox search;
        private readonly ToggleButton favorites;
        private readonly ToggleButton shuffle;
        private readonly Button sort;
        private readonly Button refresh;
        private readonly Button play;
        private readonly Button previous;
        private readonly Button next;
        private readonly Button repeat;
        private readonly Button copyId;
        private readonly Slider volume;
        private readonly Slider seek;
        private readonly FrameworkElement nowPlaying;
        private readonly ScaleTransform coverScale;
        private readonly MusicCapsule capsule;
        private readonly TextBlock count;
        private readonly TextBlock status;
        private readonly TextBlock empty;
        private readonly TextBlock title;
        private readonly TextBlock artist;
        private readonly TextBlock elapsed;
        private readonly TextBlock duration;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly DispatcherTimer playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly Random random = new Random();
        private readonly HashSet<int> favoriteIds = new HashSet<int>();
        private List<MusicTrack> tracks = new List<MusicTrack>();
        private List<MusicTrack> visible = new List<MusicTrack>();
        private List<MusicTrack> queue = new List<MusicTrack>();
        private MusicTrack current;
        private MediaPlayer player;
        private string temporary;
        private CancellationTokenSource starting;
        private bool opened;
        private bool playing;
        private bool scanning;
        private bool closed;
        private bool updatingSeek;
        private bool draggingSeek;
        private bool byName;
        private int repeatMode;

        internal MusicPanel(Window window, Func<string> gameDirectory, string saveDirectory = null, ActivityCapsuleGroup capsuleGroup = null)
        {
            this.window = window;
            this.gameDirectory = gameDirectory;
            this.saveDirectory = saveDirectory ?? MusicLibrary.SaveDirectory();
            list = Find<ListBox>("MusicList");
            search = Find<TextBox>("MusicSearch");
            favorites = Find<ToggleButton>("MusicFavorites");
            shuffle = Find<ToggleButton>("MusicShuffle");
            sort = Find<Button>("MusicSort");
            refresh = Find<Button>("MusicRefresh");
            play = Find<Button>("MusicPlayPause");
            previous = Find<Button>("MusicPrevious");
            next = Find<Button>("MusicNext");
            repeat = Find<Button>("MusicRepeat");
            copyId = Find<Button>("MusicCopyId");
            volume = Find<Slider>("MusicVolume");
            seek = Find<Slider>("MusicSeek");
            nowPlaying = Find<FrameworkElement>("MusicNowPlaying");
            coverScale = (ScaleTransform)Find<FrameworkElement>("MusicNowCover").RenderTransform;
            count = Find<TextBlock>("MusicCount");
            status = Find<TextBlock>("MusicStatus");
            empty = Find<TextBlock>("MusicEmpty");
            title = Find<TextBlock>("MusicNowTitle");
            artist = Find<TextBlock>("MusicNowArtist");
            elapsed = Find<TextBlock>("MusicElapsed");
            duration = Find<TextBlock>("MusicDuration");
            capsule = new MusicCapsule(window, capsuleGroup ?? new ActivityCapsuleGroup(), Toggle, () => Move(-1, false), () => Move(1, false), SetPosition);

            var navigation = Find<TabControl>("Navigation");
            var tab = Find<TabItem>("MusicTab");
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation && tab.IsSelected) Reload();
            };
            window.Loaded += delegate { if (tab.IsSelected) Reload(); };
            window.Activated += delegate { if (tab.IsSelected) Reload(); };
            window.Closed += delegate
            {
                closed = true;
                lifetime.Cancel();
                ResetPlayback();
                if (saveTimer.IsEnabled) Save();
            };
            list.Loaded += delegate
            {
                list.ApplyTemplate();
                var scroll = (ScrollViewer)list.Template.FindName("MusicListScroll", list);
                if (scroll != null && !Equals(scroll.Tag, "drag"))
                {
                    PointerDrag.AttachVerticalScroll(scroll);
                    scroll.Tag = "drag";
                }
            };

            ReadPreferences();
            refresh.Click += delegate { Reload(); };
            search.TextChanged += delegate { ShowList(); };
            favorites.Click += delegate { ShowList(); };
            sort.Click += delegate
            {
                byName = !byName;
                sort.Content = UiLanguage.Text(byName ? "A–Z" : "Recientes");
                ShowList();
            };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(ListAction));
            list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs args)
            {
                var row = list.ContainerFromElement(args.OriginalSource as DependencyObject) as ListBoxItem;
                var source = args.OriginalSource as Visual;
                while (source != null && source != row && !(source is ButtonBase))
                    source = VisualTreeHelper.GetParent(source) as Visual;
                if (row != null && source == row && row.DataContext is MusicTrack)
                    StartFromList((MusicTrack)row.DataContext);
            };
            list.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Enter && list.SelectedItem is MusicTrack && !(Keyboard.FocusedElement is ButtonBase))
                {
                    StartFromList((MusicTrack)list.SelectedItem);
                    args.Handled = true;
                }
            };
            play.Click += delegate { Toggle(); };
            previous.Click += delegate { Move(-1, false); };
            next.Click += delegate { Move(1, false); };
            copyId.Click += delegate { CopyId(); };
            shuffle.Click += delegate { if (current != null) SetQueue(current); ScheduleSave(); };
            repeat.Click += delegate { repeatMode = (repeatMode + 1) % 3; UpdateTransport(); ScheduleSave(); };
            volume.ValueChanged += delegate
            {
                if (player != null) player.Volume = volume.Value / 100;
                ScheduleSave();
            };
            seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(delegate { draggingSeek = true; }));
            seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(delegate { draggingSeek = false; SetPosition(seek.Value); }));
            seek.ValueChanged += delegate
            {
                if (updatingSeek || !opened)
                    return;
                if (draggingSeek) elapsed.Text = FormatTime(seek.Value);
                else SetPosition(seek.Value);
            };
            playbackTimer.Tick += delegate { UpdatePosition(); };
            saveTimer.Tick += delegate { Save(); };
            UpdateTransport();
        }

        private async void Reload()
        {
            if (closed || scanning)
                return;
            scanning = true;
            refresh.IsEnabled = false;
            if (tracks.Count == 0)
                empty.Text = UiLanguage.Text("Buscando canciones descargadas…");
            try
            {
                var found = await Task.Run(() => MusicLibrary.Read(saveDirectory, gameDirectory(), lifetime.Token), lifetime.Token);
                if (closed)
                    return;
                var old = current;
                tracks = found;
                foreach (MusicTrack track in tracks)
                {
                    track.IsFavorite = favoriteIds.Contains(track.Id);
                    if (old != null && track.Id == old.Id)
                    {
                        current = track;
                        track.IsCurrent = true;
                        track.IsPlaying = playing;
                    }
                }
                if (old != null && !tracks.Contains(current))
                {
                    ResetPlayback();
                    current = null;
                }
                queue = queue.Select(oldTrack => tracks.Find(track => track.Id == oldTrack.Id)).Where(track => track != null).ToList();
                ShowList();
                ShowCurrent(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!MusicLibrary.ReadError(error)) throw;
                if (!closed) empty.Text = UiLanguage.Text("No se pudo leer la biblioteca de Geometry Dash.");
            }
            finally
            {
                scanning = false;
                if (!closed) refresh.IsEnabled = true;
            }
        }

        private void ShowList()
        {
            string query = search.Text.Trim();
            int selected = list.SelectedItem is MusicTrack ? ((MusicTrack)list.SelectedItem).Id : 0;
            var results = tracks.Where(track => (favorites.IsChecked != true || track.IsFavorite) &&
                (query.Length == 0 || Contains(track.Title, query) || Contains(track.Artist, query) ||
                 track.Id.ToString(CultureInfo.InvariantCulture).Contains(query)));
            if (byName)
                results = results.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase);
            visible = results.ToList();
            list.ItemsSource = visible;
            list.SelectedItem = visible.Find(track => track.Id == selected);
            count.Text = visible.Count == 1 ? UiLanguage.Text("1 canción") : UiLanguage.Format("{0} canciones", visible.Count);
            empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (tracks.Count == 0)
                empty.Text = UiLanguage.Text("Las canciones que descargues en Geometry Dash aparecerán aquí.");
            else if (favorites.IsChecked == true && query.Length == 0)
                empty.Text = UiLanguage.Text("Aún no tienes canciones favoritas.");
            else
                empty.Text = UiLanguage.Text("No hay canciones que coincidan con la búsqueda.");
            UpdateTransport();
        }

        private static bool Contains(string text, string query)
        {
            return UiLanguage.Culture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        }

        private void ListAction(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var track = button == null ? null : button.DataContext as MusicTrack;
            if (track == null)
                return;
            args.Handled = true;
            if (button.Name == "MusicRowFavorite")
            {
                track.IsFavorite = !track.IsFavorite;
                if (track.IsFavorite) favoriteIds.Add(track.Id);
                else favoriteIds.Remove(track.Id);
                if (favorites.IsChecked == true) ShowList();
                ScheduleSave();
            }
            else if (button.Name == "MusicRowPlay")
                StartFromList(track);
        }

        private void StartFromList(MusicTrack track)
        {
            int id = track.Id;
            track = tracks.Find(item => item.Id == id);
            if (track == null)
                return;
            if (current != null && current.Id == track.Id && opened)
            {
                Toggle();
                return;
            }
            SetQueue(track);
            Start(track);
        }

        private void SetQueue(MusicTrack selected)
        {
            queue = new List<MusicTrack>(visible.Contains(selected) ? visible : tracks);
            if (shuffle.IsChecked != true)
                return;
            queue.Remove(selected);
            for (int i = queue.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                MusicTrack swap = queue[j];
                queue[j] = queue[i];
                queue[i] = swap;
            }
            queue.Insert(0, selected);
        }

        private async void Start(MusicTrack track)
        {
            ResetPlayback();
            if (current != null) current.IsCurrent = false;
            current = track;
            current.IsCurrent = true;
            if (visible.Contains(track))
            {
                list.SelectedItem = track;
                list.ScrollIntoView(track);
            }
            ShowCurrent(true);
            status.Text = UiLanguage.Text("Preparando la canción…");
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            starting = request;
            UpdateTransport();
            try
            {
                string path = await MusicAudio.Prepare(track.FilePath, request.Token);
                bool isTemporary = !string.Equals(path, track.FilePath, StringComparison.Ordinal);
                if (starting != request)
                {
                    if (isTemporary) MusicAudio.RemoveTemporary(path);
                    return;
                }

                temporary = isTemporary ? path : null;
                var media = new MediaPlayer { Volume = volume.Value / 100 };
                player = media;
                media.MediaOpened += delegate
                {
                    if (player != media) return;
                    if (!media.HasAudio || !media.NaturalDuration.HasTimeSpan)
                    {
                        PlaybackError();
                        return;
                    }
                    opened = true;
                    status.Text = "";
                    SetPlaying(true);
                };
                media.MediaEnded += delegate { if (player == media) Move(1, true); };
                media.MediaFailed += delegate { if (player == media) PlaybackError(); };
                media.Open(new Uri(path));
                media.Play();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!(MusicLibrary.ReadError(error) || error is ArgumentException || error is NotSupportedException ||
                    error is InvalidOperationException || error is BadImageFormatException || error is TypeLoadException)) throw;
                if (starting == request) PlaybackError();
            }
            finally
            {
                if (starting == request) starting = null;
                request.Dispose();
                if (!closed) UpdateTransport();
            }
        }

        private void PlaybackError()
        {
            ResetPlayback();
            status.Text = UiLanguage.Text("No se pudo reproducir esta canción.");
            UpdateTransport();
        }

        internal void StopPlayback()
        {
            if (starting == null && player == null)
                return;

            ResetPlayback();
            status.Text = string.Empty;
            UpdateTransport();
        }

        private void ResetPlayback()
        {
            var request = starting;
            starting = null;
            if (request != null) request.Cancel();
            playbackTimer.Stop();
            if (player != null)
            {
                var old = player;
                player = null;
                old.Close();
            }
            MusicAudio.RemoveTemporary(temporary);
            temporary = null;
            opened = false;
            playing = false;
            draggingSeek = false;
            if (current != null) current.IsPlaying = false;
            UpdatePosition();
        }

        private void Toggle()
        {
            if (current == null)
            {
                var track = list.SelectedItem as MusicTrack ?? visible.FirstOrDefault();
                if (track != null) StartFromList(track);
            }
            else if (opened)
                SetPlaying(!playing);
            else if (starting == null && player == null)
                Start(current);
        }

        private void SetPlaying(bool value)
        {
            playing = value;
            current.IsPlaying = value;
            if (value)
            {
                player.Play();
                playbackTimer.Start();
            }
            else
            {
                player.Pause();
                playbackTimer.Stop();
            }
            UpdateTransport();
        }

        private void Move(int direction, bool automatic)
        {
            if (current == null)
                return;
            if (opened && (direction < 0 && player.Position.TotalSeconds > 3 || automatic && repeatMode == 2))
            {
                player.Position = TimeSpan.Zero;
                if (automatic) SetPlaying(true);
                else UpdatePosition();
                return;
            }
            int index = queue.FindIndex(track => track.Id == current.Id);
            int nextIndex = index + direction;
            if (index >= 0 && nextIndex >= 0 && nextIndex < queue.Count)
                Start(queue[nextIndex]);
            else if (queue.Count > 0 && repeatMode == 1)
                Start(direction > 0 ? queue[0] : queue[queue.Count - 1]);
            else if (automatic && opened)
            {
                ResetPlayback();
                UpdateTransport();
            }
            else if (direction < 0 && opened)
            {
                player.Position = TimeSpan.Zero;
                UpdatePosition();
            }
        }

        private void UpdateTransport()
        {
            play.IsEnabled = opened || player == null && starting == null && (current != null || visible.Count > 0);
            play.Tag = playing;
            play.ToolTip = UiLanguage.Text(playing ? "Pausar" : "Reproducir");
            AutomationProperties.SetName(play, (string)play.ToolTip);
            previous.IsEnabled = current != null;
            int queueIndex = current == null ? -1 : queue.FindIndex(track => track.Id == current.Id);
            next.IsEnabled = queueIndex >= 0 && (queueIndex < queue.Count - 1 || repeatMode == 1);
            seek.IsEnabled = opened;
            repeat.Tag = repeatMode != 0;
            repeat.Content = repeatMode == 2 ? "↻¹" : "↻";
            repeat.ToolTip = UiLanguage.Text(repeatMode == 0 ? "Repetición desactivada" : repeatMode == 1 ? "Repetir cola" : "Repetir canción");
            AutomationProperties.SetName(repeat, (string)repeat.ToolTip);
            capsule.Update(current, opened || starting != null || player != null, playing, play.IsEnabled, previous.IsEnabled, next.IsEnabled);
            UpdatePosition();
        }

        private void UpdatePosition()
        {
            if (draggingSeek)
                return;
            updatingSeek = true;
            double total = opened ? player.NaturalDuration.TimeSpan.TotalSeconds : 0;
            seek.Maximum = Math.Max(1, total);
            seek.Value = opened ? player.Position.TotalSeconds : 0;
            elapsed.Text = FormatTime(seek.Value);
            duration.Text = FormatTime(total);
            updatingSeek = false;
            capsule.ShowPosition(seek.Value, total, opened);
        }

        private void SetPosition(double seconds)
        {
            if (!opened)
                return;
            player.Position = TimeSpan.FromSeconds(seconds);
            UpdatePosition();
        }

        internal static string FormatTime(double seconds)
        {
            var value = TimeSpan.FromSeconds(seconds);
            return ((int)value.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + value.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        private void ShowCurrent(bool animate)
        {
            nowPlaying.DataContext = current;
            title.Text = current == null ? UiLanguage.Text("Elige una canción") : current.Title;
            artist.Text = current == null ? "" : current.Artist;
            copyId.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            if (animate && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                nowPlaying.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(200)) { FillBehavior = FillBehavior.Stop });
                var scale = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
                coverScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
                coverScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
            }
        }

        private void CopyId()
        {
            if (current == null)
                return;
            try
            {
                Clipboard.SetText(current.Id.ToString(CultureInfo.InvariantCulture));
                status.Text = UiLanguage.Text("ID copiado.");
            }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = UiLanguage.Text("No se pudo copiar el ID."); }
        }

        private void ReadPreferences()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(LaunchSettings.RegistryPath))
                {
                    if (key == null) return;
                    object savedVolume = key.GetValue("MusicVolume", 65);
                    if (savedVolume is int) volume.Value = Math.Max(0, Math.Min(100, (int)savedVolume));
                    shuffle.IsChecked = Equals(key.GetValue("MusicShuffle"), 1);
                    object repeatValue = key.GetValue("MusicRepeat", 0);
                    if (repeatValue is int) repeatMode = Math.Max(0, Math.Min(2, (int)repeatValue));
                    foreach (string value in key.GetValue("MusicFavorites") as string[] ?? new string[0])
                    {
                        int id;
                        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id)) favoriteIds.Add(id);
                    }
                }
            }
            catch (Exception error) { if (!LaunchSettings.IsSettingsError(error)) throw; }
        }

        private void ScheduleSave()
        {
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void Save()
        {
            saveTimer.Stop();
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(LaunchSettings.RegistryPath))
                {
                    key.SetValue("MusicVolume", (int)volume.Value, RegistryValueKind.DWord);
                    key.SetValue("MusicShuffle", shuffle.IsChecked == true ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("MusicRepeat", repeatMode, RegistryValueKind.DWord);
                    key.SetValue("MusicFavorites", favoriteIds.OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray(), RegistryValueKind.MultiString);
                }
            }
            catch (Exception error)
            {
                if (!LaunchSettings.IsSettingsError(error)) throw;
                if (!closed) status.Text = UiLanguage.Text("No se pudieron guardar las preferencias de música.");
            }
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }
    }
}
