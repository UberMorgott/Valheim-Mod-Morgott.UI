using System;
using System.Collections.Generic;
using System.Globalization;
using Morgott.Core;

namespace Morgott.UI.ItemBrowser
{
    // Grid tabs (docs\item-browser-design.md section 2); Other = sources that are no item / piece / creature (rocks,
    // pickables, loot tables), shown under All only.
    public enum EntryType { Item, Piece, Creature, Station, Other }

    public sealed class Entry
    {
        public string Id, Name, Desc, Mod, Hidden; // Name / Desc = localization tokens; Mod = plugin GUID, null = Valheim
        public string Icon; // prefab whose icon stands for this entry (Relation.SourceIcon), null = its own / Browser.Icon fallback
        public EntryType Type;
        public ItemCategory Category = ItemCategory.Misc; // items only, set by the vanilla scan (PageModel.Categorize)
        public int MaxQuality = 1;
    }

    // Unity-free index model: entries by prefab id + relations with the design's dedupe key (section 3) and the two
    // lookups the item page shows. Built whole by Browser.Build and swapped in, never patched.
    public sealed class BrowserIndex
    {
        public readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        public readonly List<Relation> Relations = new List<Relation>();
        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Relation>> _from = new Dictionary<string, List<Relation>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Relation>> _used = new Dictionary<string, List<Relation>>(StringComparer.Ordinal);
        private static readonly List<Relation> None = new List<Relation>();

        // Vanilla prefabs the player can never get or meet: test / dev objects, unused duplicates (CapeTest next to the
        // real capes, unused iron ore, NPC-only Dverger weapons, boss power items). Same ids VNEI hides (its
        // ItemBlacklist.json, vanilla only). Listed only with devcommands on (Search unlisted = true, user 2026-11-04).
        public const string UnlistedReason = "unlisted";
        private static readonly HashSet<string> Unlisted = new HashSet<string>(StringComparer.Ordinal)
        {
            "Rock_destructible_test", "TrainingDummy", "HealthUpgrade_Bonemass", "HealthUpgrade_GDKing",
            "StaminaUpgrade_Greydwarf", "StaminaUpgrade_Troll", "StaminaUpgrade_Wraith", "IronOre", "MineRock_Iron",
            "Pickable_BogIronOre", "Trailership", "FirTree_oldLog", "TrophyDraugrFem", "CapeTest", "DvergerArbalest",
            "DvergerArbalest_shoot", "DvergerStaffSupport", "DvergerTest", "EvilHeart_Forest", "EvilHeart_Swamp",
            "TorchMist", "FishAnglerRaw", "IceShoes", "IceSkates", "fallenvalkyrie_screech", "fallenvalkyrie_swoopattack", "fallenvalkyrie_wingspin",
        };

        /// <summary>Items a humanoid wears (default / random items and sets), filled by the vanilla scan.</summary>
        public readonly HashSet<string> NpcGear = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>After every relation is in (scan + providers): NPC gear nothing produces (FallenWarrior FW_ /
        /// ShadowPerson SP_ copies of player gear) is unlisted like the test prefabs.</summary>
        public void HideNpcOnlyGear()
        {
            foreach (var id in NpcGear)
                if (Entries.TryGetValue(id, out var e) && e.Type == EntryType.Item && e.Hidden == null && ObtainedFrom(id).Count == 0) e.Hidden = UnlistedReason;
        }

        /// <summary>Hides prefabs marked <see cref="ItemFact.Unlisted"/> by mod providers (shown only with devcommands, like vanilla unlisted prefabs).</summary>
        public void ApplyUnlisted(IList<ItemFact> facts)
        {
            if (facts == null) return;
            for (var i = 0; i < facts.Count; i++)
            {
                var f = facts[i];
                if (f != null && f.Unlisted && !string.IsNullOrEmpty(f.Prefab) && Entries.TryGetValue(f.Prefab, out var e) && e.Hidden == null)
                    e.Hidden = UnlistedReason;
            }
        }

        // First writer wins: the vanilla scan adds its entries before any relation names a pseudo source.
        public Entry Add(Entry e)
        {
            if (Entries.TryGetValue(e.Id, out var had)) return had;
            if (e.Hidden == null && Unlisted.Contains(e.Id)) e.Hidden = UnlistedReason;
            Entries[e.Id] = e;
            return e;
        }

        public static string Key(Relation r)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append((int)r.Kind).Append('|').Append(r.Source).Append('|').Append(r.Station).Append('|')
              .Append(r.StationLevel).Append('|').Append(r.Quality).Append('|').Append(r.Conditions);
            foreach (var s in r.Outputs) Stack(sb.Append('>'), s);
            foreach (var s in r.Inputs) Stack(sb.Append('<'), s);
            return sb.ToString();
        }

        private static void Stack(System.Text.StringBuilder sb, Stack s) =>
            sb.Append(s.Prefab).Append(':').Append(s.Min).Append('-').Append(s.Max).Append('@').Append(s.Chance.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

        /// <returns>false when an equal relation is already indexed (dedupe, design section 3).</returns>
        public bool Add(Relation r)
        {
            if (!_keys.Add(Key(r))) return false;
            Relations.Add(r);
            // A recipe is no browsable thing (its station / inputs are); other bare sources (loot tables, rocks) are.
            if (!Entries.ContainsKey(r.Source))
                Add(new Entry { Id = r.Source, Icon = r.SourceIcon, Name = r.SourceName ?? SourceNames.EpicLootName(r.Source, o => Entries.TryGetValue(o, out var oe) ? oe.Name : null) ?? SourceNames.Readable(r.Source), Type = EntryType.Other, Hidden = r.Kind == RelationKind.Craft || r.Kind == RelationKind.Upgrade ? "recipe" : null });
            foreach (var s in r.Outputs) To(_from, s.Prefab, r);
            foreach (var s in r.Inputs) To(_used, s.Prefab, r);
            To(_used, r.Source, r); // a creature's drops, a tool's pieces, a nest's harvest
            if (r.Station != null && r.Station != r.Source) To(_used, r.Station, r);
            return true;
        }

        /// <summary>"Used in" of something that consumes items and makes none (fuel, ammo, a guardian power, a turret target, a
        /// quest delivery): hidden pseudo entry <paramref name="id"/> ("use:&lt;kind&gt;:&lt;host&gt;...") that is its own output, like
        /// Morgott.EpicLoot's "EL:" cost sinks. Nothing to consume = nothing added.</summary>
        public void Use(string id, string name, string icon, string station, Stack[] inputs, string cond, bool any = false)
        {
            if (inputs.Length == 0) return;
            Add(new Entry { Id = id, Name = name, Icon = icon, Type = EntryType.Other, Hidden = "use" });
            Add(new Relation { Kind = RelationKind.Other, Source = id, Station = station, Inputs = inputs, Outputs = new[] { new Stack(id) }, Conditions = cond, AnyInput = any });
        }

        /// <summary>One altar's offering (OfferingBowl): every stand group (items '|'-joined alternatives, count = stands; 0 =
        /// unknown, shown "x?") is needed, one row. A group with alternatives fills each stand with any of them: each
        /// alternative 1..count, the row notes "one per stand" + the stand total.</summary>
        // shortcut: several groups with alternatives flatten into one input list (A|B + C|D reads like A|C + B|D); none in vanilla
        // or the installed mods, upgrade to a row per stand group if one appears.
        public void Offering(string boss, IList<(string Item, int Count)> groups)
        {
            if (string.IsNullOrEmpty(boss)) return;
            var ins = new List<Stack>();
            var stands = 0;
            var mixed = false;
            foreach (var (item, n) in groups)
            {
                if (string.IsNullOrEmpty(item)) continue;
                stands += n;
                if (item == FoundInTable.AnyItem) { mixed = true; continue; } // any item: counted, nothing to list
                var alts = item.Split('|');
                mixed |= alts.Length > 1;
                foreach (var a in alts) ins.Add(alts.Length > 1 ? new Stack(a, Math.Min(1, n), n) : new Stack(a, n, n));
            }
            if (ins.Count == 0) return;
            var id = "use:altar:" + boss;
            Add(new Entry { Id = id, Name = "$piece_offerbowl", Icon = ins[0].Prefab, Type = EntryType.Other, Hidden = "use" });
            Add(new Relation { Kind = RelationKind.Other, Source = id, Inputs = ins.ToArray(), Outputs = new[] { new Stack(boss) }, Conditions = mixed ? "$ib_cond_stands " + stands : null });
        }

        private static void To(Dictionary<string, List<Relation>> map, string id, Relation r)
        {
            if (!map.TryGetValue(id, out var list)) map[id] = list = new List<Relation>();
            if (list.Count == 0 || list[list.Count - 1] != r) list.Add(r);
        }

        public List<Relation> ObtainedFrom(string id) => _from.TryGetValue(id, out var l) ? l : None;
        public List<Relation> UsedIn(string id) => _used.TryGetValue(id, out var l) ? l : None;

        // Distinct outputs of the relations an entry is used in ("Used in (N)" tiles), entry itself excluded.
        public List<string> UsedInResults(string id)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { id };
            var list = new List<string>();
            foreach (var r in UsedIn(id))
                foreach (var s in r.Outputs)
                    if (seen.Add(s.Prefab)) list.Add(s.Prefab);
            return list;
        }

        /// <summary>Visible entries matching the query: words against the localized name or the prefab id, "@x" against
        /// the mod GUID / name (also: extra lower-case text a word may match, gem sources "bonemass"); type null = All (Other
        /// included), Favorites passes its own filter.</summary>
        public List<Entry> Search(string query, EntryType? type, Func<Entry, bool> filter, Func<string, string> localize, Func<string, string> modName, bool unlisted = false, Func<Entry, string> also = null)
        {
            var words = Words(query);
            var hits = new List<KeyValuePair<string, Entry>>();
            foreach (var e in Entries.Values)
            {
                if (e.Hidden != null && !(unlisted && e.Hidden == UnlistedReason) || type.HasValue && e.Type != type.Value || filter != null && !filter(e)) continue;
                var name = NoTags(localize(e.Name) ?? e.Id);
                if (Matches(words, name.ToLowerInvariant() + also?.Invoke(e), e.Id.ToLowerInvariant(), (e.Mod ?? "valheim").ToLowerInvariant() + " " + (modName(e.Mod) ?? "").ToLowerInvariant()))
                    hits.Add(new KeyValuePair<string, Entry>(name, e));
            }
            hits.Sort((a, b) =>
            {
                var c = ((int)a.Value.Type).CompareTo((int)b.Value.Type);
                if (c == 0) c = string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.CompareOrdinal(a.Value.Id, b.Value.Id);
            });
            var list = new List<Entry>(hits.Count);
            foreach (var h in hits) list.Add(h.Value);
            return list;
        }

        // Game names may carry rich text (<color=orange>...): it must not decide the order or match a search word.
        public static string NoTags(string s)
        {
            for (var open = s.IndexOf('<'); open >= 0; open = s.IndexOf('<', open))
            {
                var close = s.IndexOf('>', open);
                if (close < 0) break;
                s = s.Remove(open, close - open + 1);
            }
            return s;
        }

        public static string[] Words(string query) => (query ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Lower-case query words against a lower-case name / prefab id; "@x" words against the mod text.</summary>
        public static bool Matches(string[] words, string name, string id, string mod)
        {
            foreach (var w in words)
            {
                if (w[0] == '@') { if (w.Length > 1 && !mod.Contains(w.Substring(1))) return false; }
                else if (!name.Contains(w) && !id.Contains(w)) return false;
            }
            return true;
        }

        // FNV-1a over strings / ints: the rebuild fingerprint (design section 5).
        public static int Mix(int h, string s)
        {
            unchecked
            {
                if (s != null) foreach (var c in s) h = (h ^ c) * 16777619;
                return (h ^ 0x1F) * 16777619;
            }
        }

        public static int Mix(int h, int v) { unchecked { return (h ^ v) * 16777619; } }

        public const int Seed = unchecked((int)2166136261);

        // Keys added, removed or rehashed between two per-recipe fingerprints, so a rebuild log names the mutated recipes.
        public static string ChangedKeys(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b, int max)
        {
            var d = new List<string>();
            var bList = new List<KeyValuePair<string, int>>(b);
            for (var i = 0; i < bList.Count; i++)
            {
                var kv = bList[i];
                if (!a.TryGetValue(kv.Key, out var h) || h != kv.Value) d.Add(kv.Key);
            }
            var aList = new List<KeyValuePair<string, int>>(a);
            for (var i = 0; i < aList.Count; i++)
            {
                var k = aList[i].Key;
                if (!b.ContainsKey(k)) d.Add(k);
            }
            d.Sort(StringComparer.Ordinal);
            return d.Count <= max ? string.Join(", ", d) : string.Join(", ", d.GetRange(0, max)) + $" (+{(d.Count - max).ToString(CultureInfo.InvariantCulture)})";
        }

        internal static string EntryTypeName(EntryType t) => t switch
        {
            EntryType.Item => "Item",
            EntryType.Piece => "Piece",
            EntryType.Creature => "Creature",
            EntryType.Station => "Station",
            EntryType.Other => "Other",
            _ => ((int)t).ToString(CultureInfo.InvariantCulture)
        };

        internal static string EntryTypeLower(EntryType t) => t switch
        {
            EntryType.Item => "item",
            EntryType.Piece => "piece",
            EntryType.Creature => "creature",
            EntryType.Station => "station",
            EntryType.Other => "other",
            _ => ((int)t).ToString(CultureInfo.InvariantCulture)
        };

        internal static string CategoryName(ItemCategory c) => c switch
        {
            ItemCategory.Weapons => "Weapons",
            ItemCategory.Armor => "Armor",
            ItemCategory.Utility => "Utility",
            ItemCategory.Ammo => "Ammo",
            ItemCategory.Tools => "Tools",
            ItemCategory.Food => "Food",
            ItemCategory.Meads => "Meads",
            ItemCategory.Materials => "Materials",
            ItemCategory.Trophies => "Trophies",
            ItemCategory.Fish => "Fish",
            ItemCategory.Gems => "Gems",
            ItemCategory.Misc => "Misc",
            _ => ((int)c).ToString(CultureInfo.InvariantCulture)
        };

        internal static string CategoryLower(ItemCategory c) => c switch
        {
            ItemCategory.Weapons => "weapons",
            ItemCategory.Armor => "armor",
            ItemCategory.Utility => "utility",
            ItemCategory.Ammo => "ammo",
            ItemCategory.Tools => "tools",
            ItemCategory.Food => "food",
            ItemCategory.Meads => "meads",
            ItemCategory.Materials => "materials",
            ItemCategory.Trophies => "trophies",
            ItemCategory.Fish => "fish",
            ItemCategory.Gems => "gems",
            ItemCategory.Misc => "misc",
            _ => ((int)c).ToString(CultureInfo.InvariantCulture)
        };

        internal static string KindName(RelationKind k) => k switch
        {
            RelationKind.Craft => "Craft",
            RelationKind.Upgrade => "Upgrade",
            RelationKind.Conversion => "Conversion",
            RelationKind.Build => "Build",
            RelationKind.CreatureDrop => "CreatureDrop",
            RelationKind.KillDrop => "KillDrop",
            RelationKind.LootTable => "LootTable",
            RelationKind.Trader => "Trader",
            RelationKind.Pickable => "Pickable",
            RelationKind.Destroy => "Destroy",
            RelationKind.Mine => "Mine",
            RelationKind.Tree => "Tree",
            RelationKind.Container => "Container",
            RelationKind.Grow => "Grow",
            RelationKind.Spawn => "Spawn",
            RelationKind.Other => "Other",
            _ => ((int)k).ToString(CultureInfo.InvariantCulture)
        };

        internal static string KindLower(RelationKind k) => k switch
        {
            RelationKind.Craft => "craft",
            RelationKind.Upgrade => "upgrade",
            RelationKind.Conversion => "conversion",
            RelationKind.Build => "build",
            RelationKind.CreatureDrop => "creaturedrop",
            RelationKind.KillDrop => "killdrop",
            RelationKind.LootTable => "loottable",
            RelationKind.Trader => "trader",
            RelationKind.Pickable => "pickable",
            RelationKind.Destroy => "destroy",
            RelationKind.Mine => "mine",
            RelationKind.Tree => "tree",
            RelationKind.Container => "container",
            RelationKind.Grow => "grow",
            RelationKind.Spawn => "spawn",
            RelationKind.Other => "other",
            _ => ((int)k).ToString(CultureInfo.InvariantCulture)
        };

        internal static string StageViaName(StageVia v) => v switch
        {
            StageVia.Unknown => "Unknown",
            StageVia.Derived => "Derived",
            StageVia.Incidental => "Incidental",
            StageVia.Authored => "Authored",
            StageVia.Magic => "Magic",
            _ => ((int)v).ToString(CultureInfo.InvariantCulture)
        };
    }

    // Back / forward history of item pages (mouse buttons + arrow hotkeys).
    public sealed class History
    {
        private readonly List<string> _items = new List<string>();
        private int _at = -1;

        public string Current => _at >= 0 ? _items[_at] : null;

        public void Go(string id)
        {
            if (id == Current) return;
            _items.RemoveRange(_at + 1, _items.Count - _at - 1);
            _items.Add(id);
            _at = _items.Count - 1;
        }

        public string Back() => _at > 0 ? _items[--_at] : null;
        public string Forward() => _at < _items.Count - 1 ? _items[++_at] : null;
        public void Clear() { _items.Clear(); _at = -1; }
    }
}
