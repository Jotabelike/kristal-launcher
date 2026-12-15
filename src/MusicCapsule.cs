using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace KristalLauncher
{
    internal sealed class MusicCapsule
    {
        private readonly ActivityCapsule capsule;
        private readonly FrameworkElement summary;
        private readonly TextBlock title;
        private readonly TextBlock artist;
        private readonly TextBlock elapsed;
        private readonly TextBlock duration;
        private readonly Button previous;
        private readonly Button play;
        private readonly Button next;
        private readonly Slider position;
        private readonly TabItem musicTab;
        private readonly ScaleTransform[] bars;
        private bool active;
        private bool playing;
        private bool animatingBars;
        private bool updatingPosition;
        private bool draggingPosition;
        private double requestedPosition;
        private double requestedDuration;
        private bool canSeek;

        internal MusicCapsule(Window window, ActivityCapsuleGroup group, Action togglePlayback, Action playPrevious, Action playNext,
            Action<double> seek)
        {
            capsule = new ActivityCapsule(window, group, "MusicCapsule", 318, 129,
                UiLanguage.Text("Mostrar controles de música"), UiLanguage.Text("Ocultar controles de música"));
            title = (TextBlock)window.FindName("MusicCapsuleTitle");
            artist = (TextBlock)window.FindName("MusicCapsuleArtist");
            elapsed = (TextBlock)window.FindName("MusicCapsuleElapsed");
            duration = (TextBlock)window.FindName("MusicCapsuleDuration");
            previous = (Button)window.FindName("MusicCapsulePrevious");
            play = (Button)window.FindName("MusicCapsulePlayPause");
            next = (Button)window.FindName("MusicCapsuleNext");
            position = (Slider)window.FindName("MusicCapsulePosition");
            bars = new[]
            {
                (ScaleTransform)((Rectangle)window.FindName("MusicEqualizerLeft")).RenderTransform,
                (ScaleTransform)((Rectangle)window.FindName("MusicEqualizerMiddle")).RenderTransform,
                (ScaleTransform)((Rectangle)window.FindName("MusicEqualizerRight")).RenderTransform
            };
            musicTab = (TabItem)window.FindName("MusicTab");
            var navigation = (TabControl)window.FindName("Navigation");
            summary = (FrameworkElement)window.FindName("MusicCapsuleSummary");

            previous.Click += delegate { playPrevious(); capsule.KeepOpen(); };
            play.Click += delegate { togglePlayback(); capsule.KeepOpen(); };
            next.Click += delegate { playNext(); capsule.KeepOpen(); };
            position.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(delegate
            {
                draggingPosition = true;
                capsule.KeepOpen();
            }));
            position.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(delegate(object sender, DragCompletedEventArgs args)
            {
                draggingPosition = false;
                if (!args.Canceled && position.IsEnabled) seek(position.Value);
                capsule.KeepOpen();
            }));
            position.ValueChanged += delegate
            {
                if (updatingPosition || !position.IsEnabled || !capsule.IsExpanded)
                    return;
                elapsed.Text = MusicPanel.FormatTime(position.Value);
                if (!draggingPosition) seek(position.Value);
                capsule.KeepOpen();
            };
            capsule.ExpansionChanged += delegate
            {
                if (capsule.IsExpanded) UpdateSlider();
                else draggingPosition = false;
            };
            navigation.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args)
            {
                if (args.Source == navigation) RefreshVisibility();
            };
            summary.IsVisibleChanged += delegate { UpdateEqualizer(); };
        }

        internal void Update(MusicTrack track, bool active, bool playing, bool canToggle, bool canPlayPrevious, bool canPlayNext)
        {
            this.active = track != null && active;
            this.playing = playing;
            if (track != null)
            {
                if (title.Text != track.Title)
                {
                    title.Text = track.Title;
                    if (capsule.IsShown && ActivityCapsule.ShouldAnimate())
                        title.BeginAnimation(UIElement.OpacityProperty, ActivityCapsule.Motion(0.45, 1, 175));
                }
                artist.Text = track.Artist;
            }

            play.Tag = playing;
            play.ToolTip = UiLanguage.Text(playing ? "Pausar" : "Reproducir");
            AutomationProperties.SetName(play, (string)play.ToolTip);
            play.IsEnabled = canToggle;
            previous.IsEnabled = canPlayPrevious;
            next.IsEnabled = canPlayNext;
            RefreshVisibility();
        }

        internal void ShowPosition(double seconds, double total, bool enabled)
        {
            requestedPosition = seconds;
            requestedDuration = total;
            canSeek = enabled;
            if (capsule.IsExpanded) UpdateSlider();
        }

        private void UpdateSlider()
        {
            position.IsEnabled = canSeek;
            if (draggingPosition)
                return;
            updatingPosition = true;
            position.Maximum = Math.Max(1, requestedDuration);
            position.Value = requestedPosition;
            elapsed.Text = MusicPanel.FormatTime(requestedPosition);
            duration.Text = MusicPanel.FormatTime(requestedDuration);
            updatingPosition = false;
        }

        private void RefreshVisibility()
        {
            capsule.Show(active && !musicTab.IsSelected);
            UpdateEqualizer();
        }

        private void UpdateEqualizer()
        {
            bool shouldAnimate = summary.IsVisible && playing && ActivityCapsule.ShouldAnimate();
            if (shouldAnimate == animatingBars)
                return;
            animatingBars = shouldAnimate;
            for (int i = 0; i < bars.Length; i++)
            {
                if (!shouldAnimate)
                {
                    bars[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    continue;
                }
                bars[i].BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(0.25 + i * 0.1, 1, TimeSpan.FromMilliseconds(285 + i * 105))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    });
            }
        }
    }
}
