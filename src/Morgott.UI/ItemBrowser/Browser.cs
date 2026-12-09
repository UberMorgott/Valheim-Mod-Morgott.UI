using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using BepInEx.Configuration;
using Morgott.Core;
using UnityEngine;

namespace Morgott.UI.ItemBrowser
{
    // Item browser facade (docs\item-browser-design.md sections 2, 5, 7): lazy index with a fingerprint rebuild, known
    // state, favorites, icons, vanilla tooltips, cheat take, and the typed probe the harness reads (EnsureReady / Query /
    // Take; public members only, the driver binds them by reflection).
    public static class Browser
    {
        public const string FavoritesKey = "ui_ib_favorites"; // Player.m_customData, ';'-joined prefab ids

        public static ConfigEntry<bool> Cheat, CheatCreatures, ShowUnknown, TameableBadge;
        public static ConfigEntry<KeyboardShortcut> Hotkey, RecipeKey, UsedInKey;

        public static BrowserIndex Index { get; private set; }
        internal static List<ItemFact> Facts { get; private set; }
        public static int Generation { get; private set; }
        public static double BuildMs { get; private set; }
        public static IReadOnlyDictionary<string, string> ProviderErrors => ItemSources.Errors;

        private static Parts _fingerprint;
        private static Dictionary<string, string> _mods = new Dictionary<string, string>();

        public static void Bind(ConfigFile cfg)
        {
            Cheat = cfg.Bind("ItemBrowser", "EnableCheating", true, "Right-click take in the ITEMS tab (only for admins, devcommands or worlds with no build / craft cost).");
            CheatCreatures = cfg.Bind("ItemBrowser", "CheatCreatures", true, "Take on a creature spawns it in front of you (same gate as EnableCheating).");
            ShowUnknown = cfg.Bind("ItemBrowser", "ShowUnknown", true, "ITEMS tab also lists what your character has not discovered yet (checkbox in the ITEMS header; devcommands always lists everything).");
            TameableBadge = cfg.Bind("ItemBrowser", "TameableBadge", true, "Paw on creatures in the ITEMS tab grid: gold = tameable, blue = summon.");
            Hotkey = cfg.Bind("ItemBrowser", "Hotkey", new KeyboardShortcut(KeyCode.H, KeyCode.LeftAlt), "Opens the inventory on the ITEMS tab.");
            // R / U as VNEI; free in the inventory: vanilla Hide (R) and Morgott.Power TopUpKey (U) only read while
            // Player.TakeInput holds, which an open inventory blocks.
            RecipeKey = cfg.Bind("ItemBrowser", "RecipeKey", new KeyboardShortcut(KeyCode.R), "Over an item in the inventory (any grid, crafting list, ITEMS tab): opens its ITEMS page at \"Obtained from\".");
            UsedInKey = cfg.Bind("ItemBrowser", "UsedInKey", new KeyboardShortcut(KeyCode.U), "Over an item in the inventory (any grid, crafting list, ITEMS tab): opens its ITEMS page at \"Used in\".");
        }

        // Through ZInput (the game's Input System layer, as the vanilla keys and Keys() read them), not
        // KeyboardShortcut.IsDown: BepInEx UnityInput takes the legacy Input manager whenever it exists, and the game
        // ships both (legacy reads in InputDefinition.cs), so IsDown misses Input System key events.
        public static bool Down(KeyboardShortcut k)
        {
            if (k.MainKey == KeyCode.None || !ZInput.GetKeyDown(k.MainKey, false)) return false;
            var mods = k.Modifiers as IList<KeyCode> ?? new List<KeyCode>(k.Modifiers);
            for (var i = 0; i < mods.Count; i++) if (!ZInput.GetKey(mods[i], false)) return false;
            return true;
        }

        // devcommands lists every entry, known or not (user, 2026-11-07).
        public static bool KnownFilter => PageModel.KnownFilter(!ShowUnknown.Value, Devcommands);

        // ---------------------------------------------------------------- index

        /// <summary>Builds or rebuilds the index when the fingerprint changed; returns the generation (0 = no world).</summary>
        public static int EnsureReady()
        {
            if (!ObjectDB.instance || !ZNetScene.instance) return Generation;
            var fp = Fingerprint();
            if (Index != null && fp.Equals(_fingerprint)) return Generation;
            var perRecipe = new Dictionary<string, int>(StringComparer.Ordinal);
            fp = Fingerprint(perRecipe); // rebuilds only: names the mutated recipes in the log
            var why = Index == null ? "first" : FingerprintDiff(_fingerprint, fp, _recipeHashes, perRecipe);
            _recipeHashes = perRecipe;
            var sw = Stopwatch.StartNew();
            var mods = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var modPrefabs = Jotunn.Utils.ModQuery.GetPrefabs();
                var list = modPrefabs as IList<Jotunn.Utils.IModPrefab> ?? new List<Jotunn.Utils.IModPrefab>(modPrefabs);
                for (var i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p?.Prefab && p.SourceMod != null && !mods.ContainsKey(p.Prefab.name)) mods[p.Prefab.name] = p.SourceMod.GUID;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Morgott.UI] item browser: ModQuery failed, mods unknown: {e.Message}"); }
            var ix = new BrowserIndex();
            VanillaScan.Run(ix, new ModLookup(mods).Get);
            foreach (var r in ItemSources.Collect()) ix.Add(r);
            ix.HideNpcOnlyGear();
            var facts = ItemFacts.Collect();
            ix.ApplyUnlisted(facts);
            _mods = mods;
            Facts = facts;
            Index = ix; // whole swap: no half-built snapshot visible
            _fingerprint = fp;
            Generation++;
            _tips.Clear();
            BuildMs = sw.Elapsed.TotalMilliseconds;
            Plugin.Log.LogInfo($"[Morgott.UI] item browser index #{Generation.ToString(CultureInfo.InvariantCulture)}: {ix.Entries.Count.ToString(CultureInfo.InvariantCulture)} entries, {ix.Relations.Count.ToString(CultureInfo.InvariantCulture)} relations, {BuildMs.ToString("F1", CultureInfo.InvariantCulture)} ms ({why})" +
                (ItemSources.Errors.Count > 0 ? $", provider errors: {string.Join("; ", ItemSources.Errors)}" : ""));
            return Generation;
        }

        private sealed class ModLookup
        {
            private readonly Dictionary<string, string> _map;
            public ModLookup(Dictionary<string, string> map) => _map = map;
            public string Get(string id) => _map.TryGetValue(id, out var g) ? g : null;
        }

        // World session + prefab / item counts + recipe content (in-place edits keep counts) + provider revision.
        // Kept per part so a rebuild log names what changed (world / prefabs / items / sources / recipes).
        internal readonly struct Parts : IEquatable<Parts>
        {
            public readonly int World, Prefabs, Items, Sources, Recipes;
            public Parts(int world, int prefabs, int items, int sources, int recipes) { World = world; Prefabs = prefabs; Items = items; Sources = sources; Recipes = recipes; }
            public bool Equals(Parts o) => World == o.World && Prefabs == o.Prefabs && Items == o.Items && Sources == o.Sources && Recipes == o.Recipes;
            public override bool Equals(object obj) => obj is Parts o && Equals(o);
            public override int GetHashCode() => BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Seed, World), Prefabs), Items), Sources), Recipes);
        }

        internal static string FingerprintDiff(Parts a, Parts b, IReadOnlyDictionary<string, int> recipesA = null, IReadOnlyDictionary<string, int> recipesB = null)
        {
            var d = new List<string>();
            if (a.World != b.World) d.Add("world");
            if (a.Prefabs != b.Prefabs) d.Add($"prefabs {a.Prefabs.ToString(CultureInfo.InvariantCulture)}->{b.Prefabs.ToString(CultureInfo.InvariantCulture)}");
            if (a.Items != b.Items) d.Add($"items {a.Items.ToString(CultureInfo.InvariantCulture)}->{b.Items.ToString(CultureInfo.InvariantCulture)}");
            if (a.Sources != b.Sources) d.Add($"source revision {a.Sources.ToString(CultureInfo.InvariantCulture)}->{b.Sources.ToString(CultureInfo.InvariantCulture)}");
            if (a.Recipes != b.Recipes)
                d.Add(recipesA != null && recipesB != null ? $"recipe content: {BrowserIndex.ChangedKeys(recipesA, recipesB, 8)}" : "recipe content");
            return "changed: " + string.Join(", ", d);
        }

        private static Dictionary<string, int> _recipeHashes = new Dictionary<string, int>(StringComparer.Ordinal);

        private static Parts Fingerprint(Dictionary<string, int> perRecipe = null)
        {
            var h = BrowserIndex.Seed;
            foreach (var r in ObjectDB.instance.m_recipes)
            {
                // VanillaScan.Recipe reads only enabled recipes with a result: other recipes never reach the index.
                if (!r || !r.m_enabled || !r.m_item) continue;
                var rh = RecipeHash(r);
                h = BrowserIndex.Mix(h, rh);
                if (perRecipe != null) perRecipe[r.name] = perRecipe.TryGetValue(r.name, out var dup) ? BrowserIndex.Mix(dup, rh) : rh;
            }
            return new Parts(ZNet.instance ? ZNet.instance.GetWorldUID().GetHashCode() : 0, ZNetScene.instance.m_namedPrefabs.Count,
                ObjectDB.instance.m_items.Count, BrowserIndex.Mix(BrowserIndex.Mix(ItemSources.Revision, ItemFacts.Revision), FoundInScan.OfferingRevision), h);
        }

        // The recipe fields VanillaScan.Recipe reads: result + max quality, flags, amount, station (repair only without a
        // crafting one, Recipe.GetRequiredStation), level, requirements with what Piece.Requirement.GetAmount reads.
        private static int RecipeHash(Recipe r)
        {
            var h = BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Seed, r.name), (r.m_requireOnlyOneIngredient ? 2 : 0) | (r.m_noCraftOnlyUpgrade ? 4 : 0));
            h = BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(h, r.m_item.name), r.m_item.m_itemData.m_shared.m_maxQuality), r.m_amount * 31 + r.m_minStationLevel);
            h = BrowserIndex.Mix(h, r.m_craftingStation ? r.m_craftingStation.name : r.m_repairStation ? "~" + r.m_repairStation.name : null);
            if (r.m_resources != null)
                foreach (var q in r.m_resources)
                    if (q?.m_resItem) h = BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(BrowserIndex.Mix(h, q.m_resItem.name), q.m_amount), q.m_amountPerLevel), q.m_upgraderResource ? 1 : 0);
            return h;
        }

        public static string Localize(string token) =>
            string.IsNullOrEmpty(token) ? token : Localization.instance != null ? Localization.instance.Localize(token) : token;

        public static string ModName(string modGuid)
        {
            if (modGuid == null) return "Valheim";
            return BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(modGuid, out var p) ? p.Metadata.Name : modGuid;
        }

        public static GameObject Prefab(string id)
        {
            var go = ZNetScene.instance ? ZNetScene.instance.GetPrefab(id) : null;
            return go ? go : ObjectDB.instance ? ObjectDB.instance.GetItemPrefab(id) : null;
        }

        // Read live from the prefab, so components other mods add at OnPrefabsRegistered (Morgott.Summons pet wiring adds
        // Tameable + consume items) count. Procreation needs Tameable (Procreation.Awake reads it); breeding only on Tame.
        public static TameKind Tameable(string id, out bool breed)
        {
            var go = Prefab(id);
            var t = go ? go.GetComponent<Tameable>() : null;
            var ai = go ? go.GetComponent<MonsterAI>() : null;
            var kind = PageModel.Kind(t, t && t.m_startsTamed, ai && ai.m_consumeItems != null && ai.m_consumeItems.Exists(i => i),
                t && (t.m_unsummonDistance > 0f || t.m_unsummonOnOwnerLogoutSeconds > 0f || Summoned().Contains(go)));
            breed = kind == TameKind.Tame && go.GetComponent<Procreation>();
            return kind;
        }

        private static ObjectDB _summonedDb;
        private static readonly HashSet<GameObject> _summoned = new HashSet<GameObject>();

        // Creature prefabs some item's attack spawns (staffs, mod summon weapons; SummonFrames.Summoned), once per ObjectDB.
        internal static HashSet<GameObject> Summoned()
        {
            var db = ObjectDB.instance;
            if (!db || db == _summonedDb) return _summoned;
            _summonedDb = db;
            _summoned.Clear();
            foreach (var item in db.m_items)
                if (item && item.TryGetComponent<ItemDrop>(out var drop)) Morgott.UI.PlayerHud.SummonFrames.Summoned(drop.m_itemData.m_shared, _summoned);
            return _summoned;
        }

        private static readonly Sprite[] _badges = new Sprite[3];
        private static readonly bool[] _badgeTried = new bool[3];

        // Gold paw (art v1) for Tame; its hue-rotated copy SummonBadge.png (+170 deg, same pixels otherwise) for Summon.
        public static Sprite TameBadge(TameKind kind)
        {
            var k = (int)kind;
            if (kind == TameKind.None || _badgeTried[k]) return _badges[k];
            _badgeTried[k] = true;
            var file = kind == TameKind.Tame ? "TameBadge" : "SummonBadge";
            var tex = Morgott.UI.Icons.ModStatusIcons.LoadEmbedded($"Morgott.UI.{file}.png", "UI_" + file);
            if (tex) _badges[k] = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            return _badges[k];
        }

        // ---------------------------------------------------------------- known / favorites

        // Computed at query time from the local player's known sets (design 5); creatures / sources by what they give.
        public static bool Known(Entry e)
        {
            var p = Player.m_localPlayer;
            if (!p || e == null) return false;
            switch (e.Type)
            {
                case EntryType.Item: return p.IsMaterialKnown(e.Name) || p.IsRecipeKnown(e.Name);
                case EntryType.Piece: return p.IsRecipeKnown(e.Name);
                case EntryType.Station: return p.IsRecipeKnown(e.Name) || p.m_knownStations.ContainsKey(e.Name);
                default:
                    foreach (var r in Index.UsedIn(e.Id))
                        if (r.Source == e.Id)
                            foreach (var s in r.Outputs)
                                if (Index.Entries.TryGetValue(s.Prefab, out var o) && o.Type == EntryType.Item && (p.IsMaterialKnown(o.Name) || p.IsRecipeKnown(o.Name))) return true;
                    return false;
            }
        }

        public static HashSet<string> Favorites()
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (Player.m_localPlayer && Player.m_localPlayer.m_customData.TryGetValue(FavoritesKey, out var v))
                foreach (var id in v.Split(';')) if (id.Length > 0) set.Add(id);
            return set;
        }

        public static void ToggleFavorite(string id)
        {
            if (!Player.m_localPlayer) return;
            var set = Favorites();
            if (!set.Remove(id)) set.Add(id);
            Player.m_localPlayer.m_customData[FavoritesKey] = string.Join(";", set);
        }

        // ---------------------------------------------------------------- icons (lazy renders, bounded per frame)

        public enum IconState { Ready, Pending, Missing }

        private static readonly Dictionary<string, Sprite> _rendered = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly List<string> _queue = new List<string>();
        private const int RendersPerFrame = 2;

        public static Sprite Icon(string id, out IconState state) => Icon(id, out state, 0);

        private static Sprite Icon(string id, out IconState state, int depth)
        {
            state = IconState.Missing;
            if (depth > 3) return null; // set -> set -> item chains are short; a cycle stops here
            if (SourceNames.LootTableOwner(id) is string owner) // Epic Loot table: its owner's icon, else (Tier3Mob: no prefab) its loot's
            {
                var o = Icon(owner, out state, depth + 1);
                return state != IconState.Missing ? o : PseudoIcon(id, out state, depth);
            }
            if (Index != null && Index.Entries.TryGetValue(id, out var e) && e.Icon != null) return Icon(e.Icon, out state, depth + 1); // provider's SourceIcon
            var go = Prefab(id);
            if (!go) return PseudoIcon(id, out state, depth);
            Sprite s = null;
            if (go.TryGetComponent<ItemDrop>(out var d)) s = d.m_itemData.GetIcon();
            else if (go.TryGetComponent<Piece>(out var p)) s = p.m_icon;
            else s = Trophy(go);
            if (!s && _rendered.TryGetValue(id, out s) && !s)
                return null; // render tried, nothing to draw
            if (s)
            {
                state = IconState.Ready;
                return s;
            }
            if (!_queue.Contains(id)) _queue.Add(id);
            state = IconState.Pending;
            return null;
        }

        // A creature reads at icon size by its trophy (a model render of a boss is a speck); none = the render.
        private static Sprite Trophy(GameObject go)
        {
            if (!go.TryGetComponent<Character>(out _) || !go.TryGetComponent<CharacterDrop>(out var cd)) return null;
            foreach (var drop in cd.m_drops)
                if (drop.m_prefab && drop.m_prefab.TryGetComponent<ItemDrop>(out var item) && item.m_itemData.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trophy)
                    return item.m_itemData.GetIcon();
            return null;
        }

        // A source with no prefab (Epic Loot set, mod loot table) shows the first of its outputs that has an icon.
        private static Sprite PseudoIcon(string id, out IconState state, int depth)
        {
            state = IconState.Missing;
            if (Index == null) return null;
            foreach (var r in Index.UsedIn(id))
                if (r.Source == id)
                    foreach (var o in r.Outputs)
                    {
                        if (o.Prefab == id) continue;
                        var s = Icon(o.Prefab, out state, depth + 1);
                        if (state != IconState.Missing) return s;
                    }
            return null;
        }

        // Called once a frame by the panel while it is up: at most RendersPerFrame Jotunn renders (synchronous each).
        public static void RenderQueued()
        {
            for (var n = 0; n < RendersPerFrame && _queue.Count > 0; n++)
            {
                var id = _queue[_queue.Count - 1];
                _queue.RemoveAt(_queue.Count - 1);
                Sprite s = null;
                try
                {
                    var go = Prefab(id);
                    if (go)
                        s = Jotunn.Managers.RenderManager.Instance.Render(new Jotunn.Managers.RenderManager.RenderRequest(go)
                        { Rotation = Jotunn.Managers.RenderManager.IsometricRotation, UseCache = true });
                }
                catch (Exception e) { Plugin.Log.LogDebug($"[Morgott.UI] item browser icon {id}: {e.Message}"); }
                _rendered[id] = s;
            }
        }

        public static void DropQueue() => _queue.Clear();

        // ---------------------------------------------------------------- tooltip (vanilla path on a copy)

        private static readonly Dictionary<string, ItemDrop.ItemData> _tips = new Dictionary<string, ItemDrop.ItemData>(StringComparer.Ordinal);

        // Topic + text: items through ItemDrop.ItemData.GetTooltip (ItemDrop.cs:859) on a cached clone, so Epic Loot and
        // our tooltip patches see a normal item; never the prefab's own ItemData.
        public static void Tooltip(Entry e, int quality, out string topic, out string text)
        {
            topic = e.Name;
            text = e.Desc ?? "";
            if (e.Type == EntryType.Creature) text = PageModel.CreatureTip(text, Tameable(e.Id, out var breed), breed);
            if (e.Type == EntryType.Item) text = ItemTip(e.Id, quality, e.MaxQuality) ?? text;
        }

        /// <summary>GetTooltip text of item prefab <paramref name="id"/> on its cached clone; null when it is no item.
        /// Also the crafting requirement cells (CraftingSkin.RequirementTip).</summary>
        public static string ItemTip(string id, int quality, int maxQuality)
        {
            if (!_tips.TryGetValue(id, out var copy))
            {
                var go = Prefab(id);
                if (!go || !go.TryGetComponent<ItemDrop>(out var d)) return null;
                copy = d.m_itemData.Clone();
                copy.m_dropPrefab = go;
                _tips[id] = copy;
            }
            copy.m_quality = Mathf.Clamp(quality, 1, maxQuality);
            copy.m_durability = copy.GetMaxDurability();
            return ItemDrop.ItemData.GetTooltip(copy, copy.m_quality, false, copy.m_worldLevel);
        }

        // ---------------------------------------------------------------- cheat take

        public enum TakeMode { One, Stack, Materials }

        // Vanilla devcommands state; also shows the unlisted test / dev prefabs in the grid (user, 2026-11-04).
        public static bool Devcommands => Console.instance && Console.instance.IsCheatsEnabled();

        // Admin (Jotunn), devcommands, or a world without build / craft cost (VNEI DisplayItem.WorldAllowsCheating keys
        // 24 / 25 = GlobalKeys.NoBuildCost / NoCraftCost); never plain single player.
        public static bool CanTake =>
            Cheat != null && Cheat.Value && Player.m_localPlayer &&
            // devcommands as vanilla reads it (Terminal.IsCheatsEnabled: m_cheat only counts on the server / single player).
            // Jotunn's PlayerIsAdmin is true for the local server too (single player / host): admin counts on a remote
            // server only, else plain single player could take (47i item-coverage-take-gate, 2026-11-04).
            (Devcommands ||
             ZNet.instance && !ZNet.instance.IsServer() && Jotunn.Managers.SynchronizationManager.Instance.PlayerIsAdmin ||
             ZoneSystem.instance && (ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost) || ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoCraftCost)));

        /// <returns>null when taken, else why not. The gate is checked here, not only in the UI (design 7).</returns>
        // variant = Ctrl take: index into PageModel.Variants at this quality (the item page's recipe button).
        public static string Take(string prefab, int quality, TakeMode mode, int variant = 0)
        {
            if (!CanTake) return "not allowed (admin / devcommands / no-cost world only)";
            var go = Prefab(prefab);
            if (!go) return "unknown prefab " + prefab;
            var player = Player.m_localPlayer;
            if (go.TryGetComponent<ItemDrop>(out var item))
            {
                var q = Mathf.Clamp(quality, 1, Math.Max(1, item.m_itemData.m_shared.m_maxQuality));
                if (mode != TakeMode.Materials) return Give(item, 1, q, mode == TakeMode.Stack);
                EnsureReady();
                // The chosen recipe variant at this quality; an upgrade gives its base one quality lower too (VNEI DisplayItem.CheatItem).
                var mats = Index != null ? PageModel.Materials(Index, prefab, q, variant) : null;
                if (mats == null) return "no recipe for " + prefab;
                string why = null;
                foreach (var m in mats) why = Give(Prefab(m.Prefab) is GameObject g ? g.GetComponent<ItemDrop>() : null, m.Amount, m.Quality, false) ?? why;
                return why;
            }
            if (go.TryGetComponent<Piece>(out var piece))
            {
                foreach (var r in piece.m_resources) Give(r.m_resItem, r.GetAmount(1), 1, mode == TakeMode.Stack);
                return null;
            }
            if (go.GetComponent<Character>())
            {
                if (!CheatCreatures.Value) return "creature spawn off (CheatCreatures)";
                var t = player.transform;
                UnityEngine.Object.Instantiate(go, t.position + t.forward * 2f + Vector3.up, Quaternion.identity);
                return null;
            }
            return "nothing to take for " + prefab;
        }

        private static string Give(ItemDrop item, int amount, int quality, bool stack)
        {
            if (!item) return "no item";
            var n = stack ? item.m_itemData.m_shared.m_maxStackSize : amount;
            if (n <= 0) return null;
            // Quality set at insertion (Inventory.AddItem by name), so it never merges into a stack of another quality.
            var got = Player.m_localPlayer.GetInventory().AddItem(item.gameObject.name, n, quality, 0, 0L, "", true);
            return got == null ? "inventory full" : null;
        }

        // ---------------------------------------------------------------- harness probe

        public sealed class Probe
        {
            public bool Indexed, Active, Known, Favorite;
            public string Hidden, Type, Category, Name, Desc, Mod, Icon;
            public int MaxQuality;
            public string[] Sources; // per relation: "Kind|source|station|input,input"
        }

        public static Probe Query(string prefab)
        {
            EnsureReady();
            if (Index == null || !Index.Entries.TryGetValue(prefab, out var e)) return new Probe { Indexed = false };
            Icon(prefab, out var icon);
            var src = new List<string>();
            foreach (var r in Index.ObtainedFrom(prefab))
            {
                var ins = new List<string>();
                foreach (var s in r.Inputs) ins.Add(s.Prefab);
                src.Add($"{BrowserIndex.KindName(r.Kind)}|{r.Source}|{r.Station}|{string.Join(",", ins)}");
            }
            return new Probe
            {
                Indexed = true,
                Active = e.Hidden == null,
                Hidden = e.Hidden,
                Type = BrowserIndex.EntryTypeName(e.Type),
                Category = BrowserIndex.CategoryName(e.Category),
                Name = Localize(e.Name),
                Desc = Localize(e.Desc),
                Mod = e.Mod,
                Icon = IconStateName(icon),
                MaxQuality = e.MaxQuality,
                Known = Known(e),
                Favorite = Favorites().Contains(prefab),
                Sources = src.ToArray()
            };
        }

        private static string IconStateName(IconState s) => s switch
        {
            IconState.Ready => "Ready",
            IconState.Pending => "Pending",
            IconState.Missing => "Missing",
            _ => ((int)s).ToString(CultureInfo.InvariantCulture)
        };

        /// <summary>Stages + facets of the current generation are solved.</summary>
        public static bool StageReady => StageScan.Done && StageScan.Data != null;

        /// <summary>One JSON line per listed entry (harness check item-stage-dump).</summary>
        public static string[] StageDump() => Index != null ? StageScan.Dump(Index).ToArray() : Array.Empty<string>();

        /// <summary>The location / room table of the last lazy scan, for FoundInTable.txt.</summary>
        public static string StageTable() => FoundInScan.TableText();

        public static string Take(string prefab, int quality, string mode) => Take(prefab, quality, mode, 0);

        public static string Take(string prefab, int quality, string mode, int variant) =>
            Enum.TryParse(mode, true, out TakeMode m) ? Take(prefab, quality, m, variant) : "mode One|Stack|Materials";
    }
}
