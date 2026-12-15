using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace KristalLauncher
{
    internal sealed class ThemePalette
    {
        internal const string DefaultId = "kristal";
        internal const string CustomId = "custom";
        private static readonly Color Ink = Color.FromRgb(6, 10, 19);

        internal static readonly ThemePalette[] All =
        {
            new ThemePalette("cobalt", "Cobalto", 0x356FE0),
            new ThemePalette("arctic", "Turquesa", 0x13ADBC),
            new ThemePalette("emerald", "Esmeralda", 0x1C9C64),
            new ThemePalette("amber", "Ámbar", 0xD89534),
            new ThemePalette("coral", "Coral", 0xE06351),
            new ThemePalette("raspberry", "Frambuesa", 0xD74788),
            new ThemePalette("violet", "Violeta", 0x8B59DD),
            new ThemePalette("graphite", "Grafito", 0x7F899B),
            new ThemePalette(DefaultId, "Cristal azul", 0x67C4F2, 0x234A96),
            new ThemePalette("aurora", "Aurora", 0x33D8A8, 0x4149C7),
            new ThemePalette("ocean", "Océano", 0x24B7DD, 0x183AA0),
            new ThemePalette("sunset", "Atardecer", 0xF59E45, 0xAD387E),
            new ThemePalette("nebula", "Nebulosa", 0x795BEB, 0xB742B0),
            new ThemePalette("jade", "Jade y oro", 0x32B99A, 0xAA7932),
            new ThemePalette("berry", "Mora y rosa", 0xEA7499, 0x6439AF),
            new ThemePalette("midnight", "Medianoche", 0x405DB1, 0x141D37),
            new ThemePalette("glacier", "Glaciar", 0x83E4F0, 0x3762C6),
            new ThemePalette("orchid", "Orquídea", 0xD680F0, 0x6944B7),
            new ThemePalette("copper", "Cobre", 0xF2A061, 0x8E3C34),
            new ThemePalette("rainforest", "Selva", 0x61C57B, 0x0C6960),
            new ThemePalette("lilac", "Lavanda", 0xB5ADF5, 0x7860A2),
            new ThemePalette("cherry", "Cereza", 0xEE6880, 0x8A2C49),
            new ThemePalette("mist", "Bruma", 0x97B4CE, 0x465471),
            new ThemePalette("dawn", "Alba", 0xF9C87D, 0xC46693),
            new ThemePalette("lagoon", "Laguna", 0x77E6D1, 0x2A83BB),
            new ThemePalette("cosmos", "Cosmos", 0x5976D5, 0x5D2B73),
            new ThemePalette("matcha", "Matcha", 0xB6D46F, 0x478B61),
            new ThemePalette("pearl", "Perla rosa", 0xF6C5DC, 0x8D78C3)
        };

        private readonly Color first;
        private readonly Color last;

        internal string Id { get; private set; }
        internal bool IsGradient { get { return first != last; } }
        internal Color BaseColor { get { return first; } }
        public string Name { get; private set; }
        public Brush Preview { get; private set; }

        private ThemePalette(string id, string name, int color) : this(id, name, color, color) { }

        private ThemePalette(string id, string name, int first, int last)
        {
            Id = id;
            Name = UiLanguage.Text(name);
            this.first = FromRgb(first);
            this.last = FromRgb(last);
            Preview = Ramp(this.first, this.last);
        }

        internal static ThemePalette Custom(Color color)
        {
            return new ThemePalette(CustomId, "Personalizado", (color.R << 16) | (color.G << 8) | color.B);
        }

        internal Color Highlight(double position, double brightness)
        {
            return Mix(Mix(first, last, position), Colors.White, brightness);
        }

        internal Dictionary<string, object> CreateResources()
        {
            Color glint = Mix(first, Colors.White, 0.46);
            Color rimEnd = Mix(last, Colors.White, 0.45);
            var tint = new RadialGradientBrush
            {
                Center = new Point(0.45, 0.35), GradientOrigin = new Point(0.33, 0.18),
                RadiusX = 0.74, RadiusY = 0.95,
                GradientStops =
                {
                    new GradientStop(WithAlpha(first, 83), 0),
                    new GradientStop(WithAlpha(Mix(first, last, 0.45), 49), 0.44),
                    new GradientStop(WithAlpha(last, 72), 1)
                }
            };
            var rim = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop(WithAlpha(glint, 174), 0),
                    new GradientStop(WithAlpha(first, 78), 0.43),
                    new GradientStop(WithAlpha(last, 55), 0.72),
                    new GradientStop(WithAlpha(rimEnd, 130), 1)
                }
            };
            var play = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop(WithAlpha(glint, 109), 0),
                    new GradientStop(WithAlpha(Mix(first, Ink, 0.47), 70), 0.52),
                    new GradientStop(WithAlpha(rimEnd, 111), 1)
                }
            };

            return new Dictionary<string, object>
            {
                { "DesktopTint", Ramp(WithAlpha(Mix(first, Ink, 0.65), 151), WithAlpha(Mix(last, Ink, 0.65), 151)) },
                { "GlassTint", tint },
                { "GlassRim", rim },
                { "TitleTint", new SolidColorBrush(WithAlpha(Mix(first, Ink, 0.72), 137)) },
                { "TitleDivider", new SolidColorBrush(WithAlpha(glint, 69)) },
                { "RailTint", new SolidColorBrush(WithAlpha(Mix(last, Ink, 0.77), 147)) },
                { "RailDivider", new SolidColorBrush(WithAlpha(rimEnd, 65)) },
                { "PlayTint", play },
                { "PlayGlow", glint },
                { "NavigationGlow", glint }
            };
        }

        private static Brush Ramp(Color start, Color end)
        {
            if (start == end)
                return new SolidColorBrush(start);
            return new LinearGradientBrush(start, end, new Point(0, 0), new Point(1, 1));
        }

        private static Color Mix(Color start, Color end, double amount)
        {
            return Color.FromRgb((byte)(start.R + (end.R - start.R) * amount),
                (byte)(start.G + (end.G - start.G) * amount), (byte)(start.B + (end.B - start.B) * amount));
        }

        private static Color WithAlpha(Color color, byte alpha)
        {
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        private static Color FromRgb(int value)
        {
            return Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
    }
}
