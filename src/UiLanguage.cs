using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Xml.Linq;
using Microsoft.Win32;

namespace KristalLauncher
{
    internal static class UiLanguage
    {
        internal const string English = "en-US";
        internal const string Spanish = "es-CO";
        private const string Preference = "InterfaceLanguage";
        private static readonly Lazy<Dictionary<string, string>> Translations = new Lazy<Dictionary<string, string>>(ReadTranslations);
        private static readonly Regex BindingFormat = new Regex("StringFormat='([^']+)'");
        private static readonly HashSet<string> TextAttributes = new HashSet<string>
            { "Text", "Content", "Header", "ToolTip", "Value", "Tag", "AutomationProperties.Name", "AutomationProperties.HelpText" };

        internal static readonly string Current = ReadPreference();
        internal static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(Current); } }

        internal static string Text(string source)
        {
            string translation;
            return Current == English && Translations.Value.TryGetValue(source, out translation) ? translation : source;
        }

        internal static string Format(string source, params object[] values)
        {
            return string.Format(Culture, Text(source), values);
        }

        internal static Window LoadWindow(Stream layout)
        {
            if (Current != English)
                return (Window)XamlReader.Load(layout);

            var document = XDocument.Load(layout, LoadOptions.PreserveWhitespace);
            document.Root.SetAttributeValue(XNamespace.Xml + "lang", Current);
            foreach (var element in document.Descendants())
            foreach (var attribute in element.Attributes())
            {
                if (!TextAttributes.Contains(attribute.Name.LocalName))
                    continue;
                string source = attribute.Value;
                attribute.Value = source.StartsWith("{Binding", StringComparison.Ordinal)
                    ? BindingFormat.Replace(source, match => "StringFormat='" + Text(match.Groups[1].Value) + "'")
                    : Text(source);
            }

            using (var reader = document.CreateReader())
                return (Window)XamlReader.Load(reader);
        }

        internal static string ReadPreference()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(LaunchSettings.RegistryPath))
                    return key != null && Equals(key.GetValue(Preference), English) ? English : Spanish;
            }
            catch (Exception error)
            {
                if (!LaunchSettings.IsSettingsError(error)) throw;
                return Spanish;
            }
        }

        internal static void SavePreference(string language)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(LaunchSettings.RegistryPath))
                key.SetValue(Preference, language == English ? English : Spanish, RegistryValueKind.String);
        }

        private static Dictionary<string, string> ReadTranslations()
        {
            var translations = new Dictionary<string, string>(StringComparer.Ordinal);
            using (Stream stream = typeof(UiLanguage).Assembly.GetManifestResourceStream("Strings.en-US.tsv"))
            using (var reader = new StreamReader(stream))
            {
                for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                {
                    int tab = line.IndexOf('\t');
                    if (tab > 0)
                        translations.Add(line.Substring(0, tab).Replace("\\n", "\n"), line.Substring(tab + 1).Replace("\\n", "\n"));
                }
            }
            return translations;
        }
    }
}
