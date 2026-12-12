using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace KristalLauncher
{
    internal sealed class GeodeLaunchIndicator
    {
        private const int PreviewCount = 4;
        private readonly FrameworkElement panel;
        private readonly ItemsControl previews;
        private readonly Border countBadge;
        private readonly TextBlock countText;

        internal GeodeLaunchIndicator(Window window)
        {
            panel = (FrameworkElement)window.FindName("LaunchModIndicator");
            previews = (ItemsControl)window.FindName("LaunchModPreviews");
            countBadge = (Border)window.FindName("LaunchModCountBadge");
            countText = (TextBlock)window.FindName("LaunchModCountText");
        }

        internal void Show(GeodeCatalog catalog)
        {
            if (catalog.Error != null || catalog.SettingsError != null)
            {
                panel.Visibility = Visibility.Collapsed;
                return;
            }

            var active = catalog.Mods.Where(mod => !mod.IsDisabled).ToList();
            int count = active.Count;
            int rest = count - PreviewCount;
            string total = count == 1 ? "1 mod activo" : count + " mods activos";

            previews.ItemsSource = active.OrderBy(mod => mod.Icon == null).Take(PreviewCount).ToArray();
            countBadge.Visibility = rest > 0 || count == 0 ? Visibility.Visible : Visibility.Collapsed;
            countText.Text = rest > 0 ? "+" + rest : "0";
            if (catalog.Skipped > 0)
                total += " entre los paquetes legibles";

            countBadge.ToolTip = rest > 0 ? rest + " más · " + total : total;
            panel.ToolTip = total;
            AutomationProperties.SetName(panel, total);
            panel.Visibility = Visibility.Visible;
        }
    }
}
