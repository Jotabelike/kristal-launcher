using System.Diagnostics;
using System.Media;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KristalLauncher
{
    internal static class ButtonPressSound
    {
        private static SoundPlayer player;
        private static long nextPlayTime;
        private static bool enabled = true;

        internal static bool IsAvailable { get { return player != null; } }

        internal static void Enable(Assembly resources)
        {
            if (player != null)
                return;

            var sample = resources.GetManifestResourceStream("button-press.wav");
            if (sample == null)
                return;

            player = new SoundPlayer(sample);
            player.Load();

            var press = new MouseButtonEventHandler(Play);
            EventManager.RegisterClassHandler(typeof(ButtonBase), Mouse.PreviewMouseDownEvent, press);
            EventManager.RegisterClassHandler(typeof(TabItem), Mouse.PreviewMouseDownEvent, press);
        }

        internal static void SetEnabled(bool value)
        {
            enabled = value;
            if (!value && player != null)
                player.Stop();
        }

        private static void Play(object sender, MouseButtonEventArgs args)
        {
            var control = (Control)sender;
            if (!enabled || args.ChangedButton != MouseButton.Left || !control.IsEnabled || control is RepeatButton)
                return;

            long now = Stopwatch.GetTimestamp();
            if (now < nextPlayTime)
                return;

            nextPlayTime = now + Stopwatch.Frequency * 60 / 1000;
            player.Play();
        }
    }
}
