using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KristalLauncher
{
    internal sealed class GameProfile
    {
        internal string UserName { get; private set; }
        internal int PrimaryColor { get; private set; }
        internal int SecondaryColor { get; private set; }
        internal int? GlowColor { get; private set; }
        internal bool Glow { get; private set; }
        internal List<ProfileStatistic> Statistics { get; private set; }
        internal List<EquippedIcon> Icons { get; private set; }

        internal static GameProfile Parse(string response, int accountId)
        {
            var fields = new Dictionary<string, string>();
            string[] parts = response.Split(':');
            for (int i = 0; i + 1 < parts.Length; i += 2)
                fields[parts[i]] = parts[i + 1];

            string name;
            if (Number(fields, "16") != accountId || !fields.TryGetValue("1", out name) || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException();

            var profile = new GameProfile
            {
                UserName = name,
                PrimaryColor = Number(fields, "10") ?? 0,
                SecondaryColor = Number(fields, "11") ?? 12,
                GlowColor = Number(fields, "51"),
                Glow = Number(fields, "28").GetValueOrDefault() != 0,
                Statistics = new List<ProfileStatistic>(),
                Icons = new List<EquippedIcon>()
            };

            profile.AddStatistic(UiLanguage.Text("Estrellas"), Number(fields, "3"), "GJ_starsIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Lunas"), Number(fields, "52"), "GJ_moonsIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Monedas secretas"), Number(fields, "13"), "GJ_coinsIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Monedas de usuario"), Number(fields, "17"), "GJ_coinsIcon2_001.png");
            profile.AddStatistic(UiLanguage.Text("Demonios"), Number(fields, "4"), "GJ_demonIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Diamantes"), Number(fields, "46"), "GJ_diamondsIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Puntos de creador"), Number(fields, "8"), "GJ_hammerIcon_001.png");
            profile.AddStatistic(UiLanguage.Text("Seguidores"), Number(fields, "67"), "GJ_followIcon_001.png", "GJ_GameSheet04");
            int? rank = Number(fields, "30");
            if (rank > 0)
                profile.AddStatistic(UiLanguage.Text("Rango global"), rank, "GJ_trophyIcon_001.png", "GJ_GameSheet04", "#");

            profile.AddIcon(UiLanguage.Text("Cubo"), "player", Number(fields, "21"));
            profile.AddIcon(UiLanguage.Text("Nave"), "ship", Number(fields, "22"));
            profile.AddIcon(UiLanguage.Text("Bola"), "player_ball", Number(fields, "23"));
            profile.AddIcon(UiLanguage.Text("OVNI"), "bird", Number(fields, "24"));
            profile.AddIcon(UiLanguage.Text("Onda"), "dart", Number(fields, "25"));
            profile.AddIcon("Robot", "robot", Number(fields, "26"));
            profile.AddIcon(UiLanguage.Text("Araña"), "spider", Number(fields, "43"));
            profile.AddIcon("Swing", "swing", Number(fields, "53"));
            profile.AddIcon("Jetpack", "jetpack", Number(fields, "54"));
            return profile;
        }

        private void AddStatistic(string name, int? value, string frame, string sheet = "GJ_GameSheet03", string prefix = "")
        {
            if (value.HasValue)
                Statistics.Add(new ProfileStatistic(name, prefix + value.Value.ToString("N0", UiLanguage.Culture), sheet, frame));
        }

        private void AddIcon(string name, string prefix, int? id)
        {
            if (id > 0)
                Icons.Add(new EquippedIcon(name, prefix, id.Value));
        }

        private static int? Number(Dictionary<string, string> fields, string key)
        {
            string value;
            int number;
            if (fields.TryGetValue(key, out value) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                return number;
            return null;
        }
    }

    internal sealed class ProfileStatistic
    {
        internal readonly string Name;
        internal readonly string Value;
        internal readonly string Sheet;
        internal readonly string Frame;

        internal ProfileStatistic(string name, string value, string sheet, string frame)
        {
            Name = name;
            Value = value;
            Sheet = sheet;
            Frame = frame;
        }
    }

    internal sealed class EquippedIcon
    {
        internal readonly string Name;
        internal readonly string Prefix;
        internal readonly int Id;

        internal EquippedIcon(string name, string prefix, int id)
        {
            Name = name;
            Prefix = prefix;
            Id = id;
        }
    }
}
