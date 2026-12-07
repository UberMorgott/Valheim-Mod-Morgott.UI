using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using Jotunn.Entities;
using Jotunn.Managers;

namespace Morgott.UI.Theme
{
    // Own texts are "$ui_*" localization keys from Translations\<Language>.json (Jotunn LocalizationManager via
    // Morgott.Core Translations.Load in Plugin.Awake; languages without a file fall back to English).
    public static class Words
    {
        // Localization.Localize builds its result in a new StringBuilder per call (Localization.cs): per-frame callers
        // (map legend labels) read a cache instead, dropped when the language changes. Bounded (texts of mods'
        // buttons are keys too).
        private static readonly Dictionary<string, string> Localized = new Dictionary<string, string>();
        private static string _language;
        private static bool _langHooked;
        public const int MaxLocalized = 1024;

        // Cached selected language: vanilla GetSelectedLanguage reads PlatformPrefs and allocates a new string every call.
        public static string Language
        {
            get
            {
                var loc = Localization.instance;
                if (loc == null) return _language;
                if (!_langHooked)
                {
                    _langHooked = true;
                    Localization.OnLanguageChange += OnLanguageChanged;
                }
                if (_language == null) _language = loc.GetSelectedLanguage();
                return _language;
            }
        }

        private static void OnLanguageChanged()
        {
            Localized.Clear();
            var loc = Localization.instance;
            _language = loc != null ? loc.GetSelectedLanguage() : null;
        }

        // Lazy English lookup for non-English search (vanilla CSVs + Jotunn English overrides), built once per session.
        private const string EnglishLanguage = "English";
        private const int MaxEnglishResolved = 16384;
        private static Dictionary<string, string> _english;
        private static bool _englishHooked;

        public static string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            var loc = Localization.instance;
            if (loc == null) return key;
            _ = Language;
            if (Localized.TryGetValue(key, out var text)) return text;
            text = loc.Localize(key);
            // "[key]" = not translated yet (a mod may add its words later): asked again next time.
            if (text.StartsWith("[", StringComparison.Ordinal)) return text;
            if (Localized.Count >= MaxLocalized) Localized.Clear();
            Localized[key] = text;
            return text;
        }

        public static string GetEnglish(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (key.IndexOf('$') < 0) return key;
            var loc = Localization.instance;
            if (loc == null) return "";
            if (string.Equals(Language, EnglishLanguage, StringComparison.Ordinal)) return Get(key);
            var map = _english ?? (_english = LoadEnglish(loc));
            if (map.TryGetValue(key, out var text)) return text;
            var resolved = ResolveTokens(key, map, loc.m_endChars);
            if (resolved == null) return "";
            if (map.Count < MaxEnglishResolved) map[key] = resolved;
            return resolved;
        }

        private static Dictionary<string, string> LoadEnglish(Localization loc)
        {
            if (!_englishHooked)
            {
                _englishHooked = true;
                LocalizationManager.OnLocalizationAdded += ClearEnglish;
            }
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var settings = Localization.m_localizationSettings;
            if (settings != null && settings.Localizations != null)
            {
                for (var i = 0; i < settings.Localizations.Count; i++)
                {
                    var file = settings.Localizations[i];
                    if (!file) continue;
                    using var reader = new StringReader(file.text);
                    var headerLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(headerLine)) continue;
                    var header = headerLine.Split(',');
                    var col = -1;
                    for (var c = 0; c < header.Length; c++)
                    {
                        if (loc.StripCitations(header[c].Trim()) == EnglishLanguage) { col = c; break; }
                    }
                    if (col < 0) continue;
                    foreach (var row in loc.DoQuoteLineSplit(reader))
                    {
                        if (row.Count <= col) continue;
                        var id = row[0];
                        if (id.Length == 0 || id.StartsWith("//", StringComparison.Ordinal)) continue;
                        var val = row[col].Trim();
                        if (val.Length > 0) map[id[0] == '$' ? id : "$" + id] = val;
                    }
                }
            }
            if (AccessTools.Field(typeof(LocalizationManager), "Localizations")?.GetValue(LocalizationManager.Instance)
                is Dictionary<string, CustomLocalization> mods)
            {
                var english = EnglishLanguage;
                foreach (var custom in mods.Values)
                {
                    if (custom == null) continue;
                    if (custom.GetTranslations(in english) is Dictionary<string, string> trans)
                    {
                        foreach (var kv in trans)
                        {
                            if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
                            map[kv.Key[0] == '$' ? kv.Key : "$" + kv.Key] = kv.Value;
                        }
                    }
                }
            }
            return map;
        }

        private static void ClearEnglish() => _english = null;

        private static string ResolveTokens(string text, Dictionary<string, string> map, char[] endChars)
        {
            var scan = 0;
            var copied = 0;
            StringBuilder sb = null;
            while (scan < text.Length - 1)
            {
                var start = text.IndexOf('$', scan);
                if (start < 0 || start >= text.Length - 1) break;
                var end = endChars != null ? text.IndexOfAny(endChars, start + 1) : -1;
                if (end < 0) end = text.Length;
                if (start == 0 && end == text.Length) return null; // single token already missed in caller
                var token = text.Substring(start, end - start);
                if (map.TryGetValue(token, out var value))
                {
                    if (sb == null) sb = new StringBuilder(text.Length);
                    if (start > copied) sb.Append(text, copied, start - copied);
                    sb.Append(value);
                    copied = end;
                }
                scan = end;
            }
            if (sb == null) return null;
            if (copied < text.Length) sb.Append(text, copied, text.Length - copied);
            return sb.ToString();
        }
    }
}
