using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx.Configuration;

namespace Morgott.UI.MapScreen
{
    // Per-user map filter persistence in BepInEx\cache\Morgott.UI\map-filters.txt (excluded from modpack config sync so
    // uar.exe resetting morgott.valheim.ui.cfg never wipes unchecked filters). Simple LF key=value lines.
    public sealed class MapFilterStore
    {
        public const string BiomeOverlayKey = "BiomeOverlay";
        public const string OthersLayerKey = "OthersLayer";
        public const string HiddenCustomPinsKey = "HiddenCustomPins";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public readonly Dictionary<string, bool> Bools = new Dictionary<string, bool>(StringComparer.Ordinal);
        public string HiddenCustomPins;
        private bool _canWrite = true;

        public bool CanWrite => _canWrite;

        public static bool IsReservedKey(string key) =>
            key == BiomeOverlayKey || key == OthersLayerKey || key == HiddenCustomPinsKey;

        public static string Format(MapFilterStore store)
        {
            var sb = new StringBuilder("# Morgott.UI map filters: key=value (stored in cache so modpack config sync preserves user choices)\n");
            if (store == null) return sb.ToString();
            var keys = new List<string>(store.Bools.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var k in keys)
                sb.Append(k).Append('=').Append(store.Bools[k] ? "true" : "false").Append('\n');
            if (store.HiddenCustomPins != null)
                sb.Append(HiddenCustomPinsKey).Append('=').Append(SanitizeSingleLine(store.HiddenCustomPins)).Append('\n');
            return sb.ToString();
        }

        public static MapFilterStore Parse(string text)
        {
            var store = new MapFilterStore();
            if (string.IsNullOrEmpty(text)) return store;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line.Substring(0, eq).Trim();
                if (key.Length == 0) continue;
                var val = line.Substring(eq + 1).Trim();
                if (key == HiddenCustomPinsKey)
                {
                    store.HiddenCustomPins = val;
                    continue;
                }
                if (bool.TryParse(val, out var b))
                    store.Bools[key] = b;
            }
            return store;
        }

        public static bool TryLoad(string path, out MapFilterStore store, out bool fileExists, Action<string> logWarning = null)
        {
            store = new MapFilterStore();
            if (string.IsNullOrEmpty(path))
            {
                store._canWrite = false;
                fileExists = false;
                return false;
            }
            try
            {
                store = Parse(File.ReadAllText(path, Encoding.UTF8));
                fileExists = true;
                return true;
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
            {
                fileExists = false;
                return false;
            }
            catch (Exception e)
            {
                fileExists = true;
                store._canWrite = false; // unreadable cache (e.g. AV lock or ACL denial): never overwrite and wipe user settings later
                logWarning?.Invoke($"[Morgott.UI] map filters not read ({path}): {e.GetBaseException().Message}");
                return false;
            }
        }

        public static void Save(string path, MapFilterStore store, Action<string> logWarning = null)
        {
            if (string.IsNullOrEmpty(path) || store == null || !store._canWrite) return;
            var tmp = path + ".tmp";
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(tmp, Format(store), Utf8NoBom);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception e)
            {
                logWarning?.Invoke($"[Morgott.UI] map filters not saved ({path}): {e.GetBaseException().Message}");
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch (Exception) { }
            }
        }

        private static string SanitizeSingleLine(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var trimmed = value.Trim();
            if (trimmed.IndexOf('\r') < 0 && trimmed.IndexOf('\n') < 0) return trimmed;
            var sb = new StringBuilder(trimmed.Length);
            for (var i = 0; i < trimmed.Length; i++)
            {
                var c = trimmed[i];
                if (c != '\r' && c != '\n') sb.Append(c);
            }
            return sb.ToString();
        }
    }

    // [Map] biome overlay + [Map Filters] one entry per МЕТКИ row (default on, ConfigurationManager-editable). The list and
    // the config stay in sync both ways: a checkbox writes its entry, SettingChanged (ConfigurationManager, file reload)
    // writes Minimap.m_visibleIconTypes (MinimapSkin.ApplyFilters, also after saved pins load), and a type vanilla toggles
    // itself (AddPin re-shows a hidden type, Minimap.cs:2346) is written back to its entry (MinimapSkin.OnVanillaToggle).
    // User filter choices also persist in BepInEx\cache\Morgott.UI\map-filters.txt so modpack config overwrites never wipe them.
    public static class MapConfig
    {
        public const string MapSection = "Map", FilterSection = "Map Filters";
        public const string BountiesKey = "Bounties", TreasureMapsKey = "TreasureMaps";

        public static ConfigEntry<bool> BiomeOverlay { get; private set; }
        public static ConfigEntry<float> FillAlpha { get; private set; }
        public static ConfigEntry<float> OutlineAlpha { get; private set; }
        public static ConfigEntry<bool> FogTint { get; private set; }
        public static ConfigEntry<bool> OthersLayer { get; private set; }
        public static ConfigEntry<bool> PortalPicker { get; private set; }
        public static ConfigEntry<bool> PortalArchIcons { get; private set; }
        public static ConfigEntry<string> HiddenCustomPins { get; private set; }
        public static readonly Dictionary<string, ConfigEntry<bool>> Filters = new Dictionary<string, ConfigEntry<bool>>(StringComparer.Ordinal);
        public static readonly Dictionary<string, ConfigEntry<bool>> ModFilters = new Dictionary<string, ConfigEntry<bool>>(StringComparer.Ordinal);

        public static string DefaultStorePath =>
            string.IsNullOrEmpty(BepInEx.Paths.CachePath) ? null : Path.Combine(BepInEx.Paths.CachePath, "Morgott.UI", "map-filters.txt");

        private static readonly EventHandler BoolSettingChangedHandler = OnBoolSettingChanged;
        private static readonly EventHandler HiddenCustomPinsSettingChangedHandler = OnHiddenCustomPinsSettingChanged;

        private static ConfigFile _config;
        private static string _storePath;
        private static Action<string> _logWarning;
        private static MapFilterStore _store = new MapFilterStore();
        private static bool _loading, _migrating;

        public static void Bind(ConfigFile config) => Bind(config, DefaultStorePath, null);

        public static void Bind(ConfigFile config, string storePath, Action<string> logWarning = null)
        {
            _config = config;
            _storePath = storePath;
            _logWarning = logWarning;
            _store = new MapFilterStore();
            _loading = false;
            _migrating = false;

            BiomeOverlay = config.Bind(MapSection, "BiomeOverlay", true,
                "Large map: tint explored land by biome with a biome border line (layer \"Biome highlight\" in the map's filter list).");
            FillAlpha = config.Bind(MapSection, "BiomeOverlayFillAlpha", 0.25f, new ConfigDescription(
                "Opacity of the biome tint inside a biome (0 = borders only).", new AcceptableValueRange<float>(0f, 1f)));
            OutlineAlpha = config.Bind(MapSection, "BiomeOverlayOutlineAlpha", 0.60f, new ConfigDescription(
                "Opacity of the biome border line.", new AcceptableValueRange<float>(0f, 1f)));
            FogTint = config.Bind(MapSection, "FogTint", true,
                "Large map: tint the unexplored fog toward a cold grey (theme colour color.map.fog).");
            OthersLayer = config.Bind(MapSection, "OthersLayer", false,
                "Maps: show areas explored by other players (map table, world map sharing) as vanilla's separate lighter fog layer (checkbox \"Shared map as layer\" in the map's filter list). Off = drawn exactly like your own exploration. Display only: saved exploration is never changed.");
            PortalPicker = config.Bind(MapSection, "PortalPicker", true,
                "Walking into a portal opens the large map with a portal list to travel to any portal (Morgott.Patcher portals). Off = vanilla paired portals. Read once at startup (restart to change).");
            PortalArchIcons = config.Bind(MapSection, "PortalArchIcons", true,
                "Show each portal's chosen icon inside its arch (both sides; Morgott.Patcher portal style). Read once at startup (restart to change).");
            Filters.Clear();
            ModFilters.Clear();
            foreach (var row in MapFilterMath.Rows)
                Filters[row.Key] = config.Bind(FilterSection, row.Key, true,
                    $"Large map: show {row.Key} pins (the checkbox of that row in the map's filter list).");
            HiddenCustomPins = config.Bind(FilterSection, "HiddenCustomPins", "",
                "Large map: comma-separated custom pin icon IDs currently hidden in the Custom Pins filter grid.");

            if (!string.IsNullOrEmpty(_storePath))
            {
                if (MapFilterStore.TryLoad(_storePath, out _store, out var fileExists, _logWarning))
                    ApplyLoadedStore(config);
                else if (!fileExists)
                    MigrateFromConfig(config);
            }

            if (BiomeOverlay != null) BiomeOverlay.SettingChanged += BoolSettingChangedHandler;
            if (OthersLayer != null) OthersLayer.SettingChanged += BoolSettingChangedHandler;
            foreach (var pair in Filters)
                if (pair.Value != null) pair.Value.SettingChanged += BoolSettingChangedHandler;
            if (HiddenCustomPins != null) HiddenCustomPins.SettingChanged += HiddenCustomPinsSettingChangedHandler;
        }

        public static void BindEpicLoot()
        {
            ModFilter(BountiesKey);
            ModFilter(TreasureMapsKey);
        }

        public static ConfigEntry<bool> ModFilter(string key)
        {
            if (string.IsNullOrEmpty(key) || _config == null) return null;
            if (Filters.ContainsKey(key) || MapFilterStore.IsReservedKey(key)) key = "Mod_" + key;
            if (ModFilters.TryGetValue(key, out var existing)) return existing;
            var prevAutoSave = _config.SaveOnConfigSet;
            _config.SaveOnConfigSet = false;
            ConfigEntry<bool> entry;
            try
            {
                entry = _config.Bind(FilterSection, key, true,
                    $"Large map: show {key} pins (the checkbox of that mod row in the map's filter list).");
            }
            finally { _config.SaveOnConfigSet = prevAutoSave; }
            ModFilters[key] = entry;
            if (_store.Bools.TryGetValue(key, out var saved))
            {
                if (entry.Value != saved) AssignEntry(entry, saved);
                else if (prevAutoSave) TrySaveConfig(_config);
            }
            else
            {
                if (_migrating && !entry.Value) PersistBool(key, entry.Value);
                if (prevAutoSave) TrySaveConfig(_config);
            }
            entry.SettingChanged += BoolSettingChangedHandler;
            return entry;
        }

        public static bool Shown(FilterRow row) => !Filters.TryGetValue(row.Key, out var e) || e.Value;

        public static void SetBiomeOverlay(bool value) => SetBool(BiomeOverlay, MapFilterStore.BiomeOverlayKey, value);

        public static void SetOthersLayer(bool value) => SetBool(OthersLayer, MapFilterStore.OthersLayerKey, value);

        public static void SetFilter(string key, bool value)
        {
            if (!string.IsNullOrEmpty(key) && Filters.TryGetValue(key, out var entry))
                SetBool(entry, key, value);
        }

        public static void SetModFilter(string key, bool value)
        {
            var entry = ModFilter(key);
            if (entry != null) SetBool(entry, entry.Definition.Key, value);
        }

        public static void SetHiddenCustomPins(string value)
        {
            var entry = HiddenCustomPins;
            if (entry == null) return;
            var normalized = value ?? "";
            if (string.Equals(entry.Value, normalized, StringComparison.Ordinal)) return;
            PersistHiddenCustomPins(normalized);
            AssignEntry(entry, normalized);
        }

        private static void ApplyLoadedStore(ConfigFile config)
        {
            var prevAutoSave = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            _loading = true;
            var changed = false;
            try
            {
                changed |= ApplyBool(BiomeOverlay, MapFilterStore.BiomeOverlayKey);
                changed |= ApplyBool(OthersLayer, MapFilterStore.OthersLayerKey);
                foreach (var pair in Filters)
                    changed |= ApplyBool(pair.Value, pair.Key);
                if (_store.HiddenCustomPins != null && !string.Equals(HiddenCustomPins.Value, _store.HiddenCustomPins, StringComparison.Ordinal))
                {
                    HiddenCustomPins.Value = _store.HiddenCustomPins;
                    changed = true;
                }
            }
            finally
            {
                _loading = false;
                config.SaveOnConfigSet = prevAutoSave;
            }
            if (changed && prevAutoSave) TrySaveConfig(config);
        }

        private static bool ApplyBool(ConfigEntry<bool> entry, string key)
        {
            if (entry == null || !_store.Bools.TryGetValue(key, out var saved) || entry.Value == saved) return false;
            entry.Value = saved;
            return true;
        }

        private static void MigrateFromConfig(ConfigFile config)
        {
            _migrating = true;
            SyncBoundToStore();
            var anyNonDefault = !BiomeOverlay.Value || OthersLayer.Value || !string.IsNullOrEmpty(HiddenCustomPins.Value);
            foreach (var pair in Filters)
                if (!pair.Value.Value) anyNonDefault = true;
            anyNonDefault |= MigrateOrphanedModFilters(config.ConfigFilePath);
            if (anyNonDefault)
                MapFilterStore.Save(_storePath, _store, _logWarning);
        }

        // Captures late-bound [Map Filters] entries (e.g. Bounties, TreasureMaps, third-party mod filters) on first-time
        // migration even if their mods haven't registered yet or the player quits before opening the map.
        private static bool MigrateOrphanedModFilters(string cfgPath)
        {
            if (string.IsNullOrEmpty(cfgPath) || !File.Exists(cfgPath)) return false;
            var anyNonDefault = false;
            try
            {
                var inSection = false;
                foreach (var raw in File.ReadAllLines(cfgPath, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        inSection = string.Equals(line.Substring(1, line.Length - 2).Trim(), FilterSection, StringComparison.Ordinal);
                        continue;
                    }
                    if (!inSection) continue;
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = line.Substring(0, eq).Trim();
                    if (key.Length == 0 || Filters.ContainsKey(key) || MapFilterStore.IsReservedKey(key)) continue;
                    if (bool.TryParse(line.Substring(eq + 1).Trim(), out var b))
                    {
                        _store.Bools[key] = b;
                        if (!b) anyNonDefault = true;
                    }
                }
            }
            catch (Exception e)
            {
                _logWarning?.Invoke($"[Morgott.UI] map filter migration skipped ({cfgPath}): {e.GetBaseException().Message}");
            }
            return anyNonDefault;
        }

        private static void SyncBoundToStore()
        {
            if (BiomeOverlay != null) _store.Bools[MapFilterStore.BiomeOverlayKey] = BiomeOverlay.Value;
            if (OthersLayer != null) _store.Bools[MapFilterStore.OthersLayerKey] = OthersLayer.Value;
            foreach (var pair in Filters) _store.Bools[pair.Key] = pair.Value.Value;
            foreach (var pair in ModFilters) _store.Bools[pair.Key] = pair.Value.Value;
            if (HiddenCustomPins != null) _store.HiddenCustomPins = HiddenCustomPins.Value ?? "";
        }

        private static void SetBool(ConfigEntry<bool> entry, string key, bool value)
        {
            if (entry == null || entry.Value == value) return;
            PersistBool(key, value);
            AssignEntry(entry, value);
        }

        // Write cache first, then update entry with SaveOnConfigSet suppressed so SettingChanged still fires
        // (and doesn't double-save cache) even when morgott.valheim.ui.cfg is locked on disk.
        private static void AssignEntry<T>(ConfigEntry<T> entry, T value)
        {
            var cfg = entry.ConfigFile;
            var prevAutoSave = cfg != null && cfg.SaveOnConfigSet;
            var prevLoading = _loading;
            if (cfg != null) cfg.SaveOnConfigSet = false;
            _loading = true;
            try
            {
                entry.Value = value;
            }
            finally
            {
                _loading = prevLoading;
                if (cfg != null) cfg.SaveOnConfigSet = prevAutoSave;
            }
            if (prevAutoSave) TrySaveConfig(cfg);
        }

        private static void TrySaveConfig(ConfigFile cfg)
        {
            if (cfg == null) return;
            try
            {
                cfg.Save();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _logWarning?.Invoke($"[Morgott.UI] map filters config not saved ({cfg.ConfigFilePath}): {e.GetBaseException().Message}");
            }
        }

        private static void PersistBool(string key, bool value)
        {
            if (string.IsNullOrEmpty(_storePath) || !_store.CanWrite) return;
            SyncBoundToStore();
            _store.Bools[key] = value;
            MapFilterStore.Save(_storePath, _store, _logWarning);
        }

        private static void PersistHiddenCustomPins(string value)
        {
            if (string.IsNullOrEmpty(_storePath) || !_store.CanWrite) return;
            SyncBoundToStore();
            _store.HiddenCustomPins = value ?? "";
            MapFilterStore.Save(_storePath, _store, _logWarning);
        }

        private static void OnBoolSettingChanged(object sender, EventArgs e)
        {
            if (_loading || !(e is SettingChangedEventArgs args) || !(args.ChangedSetting is ConfigEntry<bool> entry) || entry.ConfigFile != _config) return;
            PersistBool(entry.Definition.Key, entry.Value);
        }

        private static void OnHiddenCustomPinsSettingChanged(object sender, EventArgs e)
        {
            if (_loading || !(e is SettingChangedEventArgs args) || !(args.ChangedSetting is ConfigEntry<string> entry) || entry.ConfigFile != _config) return;
            PersistHiddenCustomPins(entry.Value);
        }
    }
}
