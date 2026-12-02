using System.Collections.Generic;
using HarmonyLib;
using Morgott.Core;
using Morgott.UI.Compat;
using Morgott.UI.Ownership;
using Morgott.UI.Theme;
using UnityEngine;

namespace Morgott.UI.Screens
{
    // Structured data of one item tooltip sheet (TooltipSheet): ItemData (name, type, quality, durability, weight, value,
    // icon) + Epic Loot's ItemTooltipData (rarity, magic effects, sockets, sets). Called from the outermost non-crafting
    // GetTooltip postfix (DamageIcons), after Epic Loot's own postfix, so the raw text is the one Epic Loot finished.
    [HarmonyPatch]
    public static class TooltipSheetGather
    {
        private static bool Prepare() => OwnershipRegistry.IsOwned(OwnershipRegistry.Tooltips);

        // Key hints only for the inventory grids (their RMB / Ctrl actions): InventoryGrid.CreateItemTooltip
        // (InventoryGrid.cs:409) is the only caller there; Epic Loot's prefix (TooltipPatches, runs GetTooltip itself)
        // comes after ours.
        private static bool _inGrid;

        [HarmonyPatch(typeof(InventoryGrid), "CreateItemTooltip")]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void CreateItemTooltip_Prefix() => _inGrid = true;

        [HarmonyPatch(typeof(InventoryGrid), "CreateItemTooltip")]
        [HarmonyFinalizer]
        private static void CreateItemTooltip_Finalizer() => _inGrid = false;

        // Item icons for TooltipDecor, addressed by the id in the sheet's icon link (a tooltip shows at most two sheets:
        // the item and Epic Loot's comparison).
        private static readonly Sprite[] Icons = new Sprite[16];
        private static int _nextIcon;

        internal static Sprite Icon(int id) => id >= 0 && id < Icons.Length ? Icons[id] : null;

        public static TooltipSheet.Style Style()
        {
            string C(string token, string fallback) => ColorUtility.ToHtmlStringRGBA(ThemeTokens.GetColor(token, Hex(fallback)));
            int P(string token, int fallback) => Mathf.RoundToInt(ThemeTokens.GetFloat(token, fallback));
            return new TooltipSheet.Style
            {
                Accent = C("color.tooltip.section", "4FE0E6FF"),
                Value = C("color.tooltip.value", "4FE0E6FF"),
                Dim = C("color.tooltip.inactive", "A3ADB3FF"),
                Description = C("color.tooltip.description", "A8AFB4FF"),
                Body = C("color.text.body", "E3E6E8FF"),
                PipOn = C("color.tooltip.pip.on", "4FE0E6FF"),
                PipOff = C("color.tooltip.pip.off", "4FE0E633"),
                PipDigit = C("color.tooltip.pip.digit", "06090BFF"),
                PipDigitOff = C("color.tooltip.pip.digit.off", "A3ADB3FF"),
                Key = C("color.tooltip.key", "FFFFFF26"),
                NameSize = P("size.tooltip.name", 125),
                LabelSize = P("size.tooltip.label", 82),
                SmallSize = P("size.tooltip.small", 90),
                RuleSize = P("size.tooltip.rule.line", 45),
                IconIndent = ThemeTokens.GetFloat("size.tooltip.icon", 60f) + ThemeTokens.GetFloat("size.tooltip.icon.gap", 12f),
                DescriptionInset = ThemeTokens.GetFloat("share.tooltip.description.inset", 0.25f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        private static Color Hex(string rgba) => ColorUtility.TryParseHtmlString("#" + rgba, out var c) ? c : Color.white;

        // The sheet text, or the raw text when it cannot be one (Epic Loot set runes keep their own layout).
        public static string Build(ItemDrop.ItemData item, int quality, string raw, int stackOverride = -1)
        {
            if (item?.m_shared == null || TooltipSheet.IsSheet(raw)) return raw;
            var el = EpicLootTooltipData.Get(item, quality);
            if (el != null && el.Kind == "SetRune") return raw;
            var s = item.m_shared;
            var d = new TooltipSheet.SheetData
            {
                Name = s.m_name,
                Description = s.m_description,
                Quality = quality,
                MaxQuality = s.m_maxQuality,
                Subtitle = Subtitle(item),
            };

            var icon = item.GetIcon();
            if (icon)
            {
                d.IconId = _nextIcon;
                Icons[_nextIcon] = icon;
                _nextIcon = (_nextIcon + 1) % Icons.Length; // ring: ids of live sheets stay valid
            }
            if (s.m_useDurability)
            {
                d.Durability = item.m_durability;
                d.MaxDurability = item.GetMaxDurability(quality);
            }
            d.Weight = item.GetWeight(stackOverride).ToString("0.0");
            if (s.m_value > 0) d.Value = TooltipSheet.FormatValue(s.m_value, item.m_stack, stackOverride);

            AccessoryTooltip.Gather(item, quality, d);
            if (el != null) Apply(el, d, ref raw);
            AddSetTiers(item, quality, d);
            if (_inGrid) Hints(item, d, el != null);
            return TooltipSheet.Compose(raw, d, Style());
        }

        private static ISetTiersTooltip _setTiersFailed;

        private static void AddSetTiers(ItemDrop.ItemData item, int quality, TooltipSheet.SheetData d)
        {
            if (!Services.TryGet(out ISetTiersTooltip setTiers) || ReferenceEquals(setTiers, _setTiersFailed)) return;
            try
            {
                if (setTiers.TryGetTooltip(Player.m_localPlayer, item, quality, out var st))
                {
                    var loc = Localization.instance;
                    TooltipSheet.AddSetTier(d, in st, loc != null ? loc.Localize : null);
                }
            }
            catch (System.Exception e)
            {
                _setTiersFailed = setTiers;
                Plugin.Log.LogWarning($"[Morgott.UI] ISetTiersTooltip.TryGetTooltip threw, SetTiers tooltips off: {e.GetBaseException().Message}");
            }
        }

        private static void Apply(EpicLootTooltipData.Data el, TooltipSheet.SheetData d, ref string raw)
        {
            if (el.Stats != null && el.Stats.Exists(st => st.Id == "$item_durability" && st.Variant == "Indestructible"))
            {
                d.Durability = -1f;
                d.Indestructible = true;
            }
            // Epic Loot's Finish prepends "<color=X>Rarity $mod_epicloot_craftingmaterial\n</color>" to materials.
            const string material = "$mod_epicloot_craftingmaterial\n</color>";
            var m = el.MaterialRarity >= 0 && raw.StartsWith("<color=") ? raw.IndexOf(material, System.StringComparison.Ordinal) : -1;
            if (m >= 0)
            {
                d.Subtitle = raw.Substring(0, m + material.Length).Replace("\n", "");
                raw = raw.Substring(m + material.Length);
            }
            if (el.IsMagic)
            {
                var rarity = EpicLootTooltipData.Hex(el.RarityColor);
                d.Name = string.IsNullOrEmpty(el.DisplayName) ? d.Name : el.DisplayName;
                d.NameColor = rarity;
                d.MagicColor = rarity;
                d.Subtitle = string.IsNullOrEmpty(el.ItemTypeName) ? el.RarityName : el.RarityName + " · " + el.ItemTypeName;
                if (el.Kind == "Shard")
                {
                    d.Subtitle = TooltipSheet.GemSubtitle(el.Rarity, rarity);
                    raw = TooltipSheet.DropAllSlots(raw, Localization.instance.Localize("$mod_epicloot_shard_allslots"));
                }
                if (!string.IsNullOrEmpty(el.Description)) d.Description = el.Description;
                if (!string.IsNullOrEmpty(el.SetLabel)) d.DropLines.Add(el.SetLabel);
                if (!string.IsNullOrEmpty(el.UniqueLabel))
                {
                    d.DropLines.Add(el.UniqueLabel);
                    d.UniqueLabel = el.UniqueLabel;
                    d.UniqueColor = EpicLootTooltipData.Hex(el.UniqueColor);
                }
                if (el.Kind != "Shard") d.ElEffectsColor = el.RarityColor;
                foreach (var e in el.Effects ?? new List<EpicLootTooltipData.Effect>()) d.Effects.Add(new TooltipSheet.Effect { Text = e.Text });
                if (el.Sockets != null && el.Sockets.Count > 0)
                {
                    d.Sockets = el.Sockets.Used + "/" + el.Sockets.Count;
                    // as Epic Loot's TooltipRenderer: the gem's effect in its rarity colour, an inert shard / inactive rune dimmed
                    foreach (var so in el.Sockets.Entries)
                        d.SocketEffects.Add(so.State == "InertShard" ? new TooltipSheet.Effect { Text = "$mod_epicloot_shard_noeffect", Color = Style().Dim }
                            : so.State == "InactiveRune" ? new TooltipSheet.Effect { Text = so.Text + " $mod_epicloot_socket_tip_runeinactive", Color = Style().Dim }
                            : new TooltipSheet.Effect { Text = so.Text, Color = so.Color });
                }
            }
            if (el.Sets != null && el.Sets.Count > 0)
            {
                d.ElSetColor = el.SetColor;
                foreach (var set in el.Sets)
                {
                    var t = new TooltipSheet.SetSection { Name = set.Name, Equipped = set.Equipped, Full = set.Full };
                    foreach (var p in set.Pieces ?? new List<EpicLootTooltipData.Piece>()) t.Pieces.Add(new TooltipSheet.Piece { Name = p.Name, On = p.Equipped });
                    foreach (var b in set.Bonuses ?? new List<EpicLootTooltipData.Bonus>()) t.Bonuses.Add(new TooltipSheet.Bonus { Count = b.Count, Text = b.Text, Active = b.Active });
                    d.Sets.Add(t);
                }
            }
        }

        // "$item_twohanded · $skill_axes", "$ui_tip_type_helmet": vanilla words for handedness and skill.
        private static string Subtitle(ItemDrop.ItemData item)
        {
            var s = item.m_shared;
            var type = "$ui_tip_type_" + ItemTypeSlug(s.m_itemType);
            if (s.m_skillType == Skills.SkillType.None || !(item.IsWeapon() || s.m_itemType == ItemDrop.ItemData.ItemType.Ammo)) return type;
            return type + " · $skill_" + SkillSlug(s.m_skillType);
        }

        internal static string SkillSlug(Skills.SkillType skill)
        {
            switch (skill)
            {
                case Skills.SkillType.None: return "none";
                case Skills.SkillType.Swords: return "swords";
                case Skills.SkillType.Knives: return "knives";
                case Skills.SkillType.Clubs: return "clubs";
                case Skills.SkillType.Polearms: return "polearms";
                case Skills.SkillType.Spears: return "spears";
                case Skills.SkillType.Blocking: return "blocking";
                case Skills.SkillType.Axes: return "axes";
                case Skills.SkillType.Bows: return "bows";
                case Skills.SkillType.ElementalMagic: return "elementalmagic";
                case Skills.SkillType.BloodMagic: return "bloodmagic";
                case Skills.SkillType.Unarmed: return "unarmed";
                case Skills.SkillType.Pickaxes: return "pickaxes";
                case Skills.SkillType.WoodCutting: return "woodcutting";
                case Skills.SkillType.Crossbows: return "crossbows";
                case Skills.SkillType.Jump: return "jump";
                case Skills.SkillType.Sneak: return "sneak";
                case Skills.SkillType.Run: return "run";
                case Skills.SkillType.Swim: return "swim";
                case Skills.SkillType.Fishing: return "fishing";
                case Skills.SkillType.Cooking: return "cooking";
                case Skills.SkillType.Farming: return "farming";
                case Skills.SkillType.Crafting: return "crafting";
                case Skills.SkillType.Dodge: return "dodge";
                case Skills.SkillType.Ride: return "ride";
                case Skills.SkillType.All: return "all";
                default: return ((int)skill).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private static string ItemTypeSlug(ItemDrop.ItemData.ItemType type)
        {
            switch (type)
            {
                case ItemDrop.ItemData.ItemType.None: return "none";
                case ItemDrop.ItemData.ItemType.Material: return "material";
                case ItemDrop.ItemData.ItemType.Consumable: return "consumable";
                case ItemDrop.ItemData.ItemType.OneHandedWeapon: return "onehandedweapon";
                case ItemDrop.ItemData.ItemType.Bow: return "bow";
                case ItemDrop.ItemData.ItemType.Shield: return "shield";
                case ItemDrop.ItemData.ItemType.Helmet: return "helmet";
                case ItemDrop.ItemData.ItemType.Chest: return "chest";
                case ItemDrop.ItemData.ItemType.Ammo: return "ammo";
                case ItemDrop.ItemData.ItemType.Customization: return "customization";
                case ItemDrop.ItemData.ItemType.Legs: return "legs";
                case ItemDrop.ItemData.ItemType.Hands: return "hands";
                case ItemDrop.ItemData.ItemType.Trophy: return "trophy";
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon: return "twohandedweapon";
                case ItemDrop.ItemData.ItemType.Torch: return "torch";
                case ItemDrop.ItemData.ItemType.Misc: return "misc";
                case ItemDrop.ItemData.ItemType.Shoulder: return "shoulder";
                case ItemDrop.ItemData.ItemType.Utility: return "utility";
                case ItemDrop.ItemData.ItemType.Tool: return "tool";
                case ItemDrop.ItemData.ItemType.Attach_Atgeir: return "attach_atgeir";
                case ItemDrop.ItemData.ItemType.Fish: return "fish";
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft: return "twohandedweaponleft";
                case ItemDrop.ItemData.ItemType.AmmoNonEquipable: return "ammononequipable";
                case ItemDrop.ItemData.ItemType.Trinket: return "trinket";
                default: return ((int)type).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        // RMB = InventoryGui.OnRightClickItem -> UseItem (equip / unequip / consume, InventoryGui.cs); Ctrl = Epic Loot's
        // comparison while LeftControl is held (TooltipPatches, KeyCode 306, its HasEquipmentOfType = an equipped item of the
        // same type). Mouse buttons / fixed modifier: no binding to read, labels Latin (memory key-hints-english).
        private static void Hints(ItemDrop.ItemData item, TooltipSheet.SheetData d, bool epicLoot)
        {
            var player = Player.m_localPlayer;
            if (item.IsEquipable()) d.Hints.Add("[RMB] " + (item.m_equipped ? "$ui_tip_unequip" : "$ui_tip_equip"));
            else if (item.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Consumable) d.Hints.Add("[RMB] $ui_tip_use");
            if (epicLoot && item.IsEquipable() && !item.m_equipped && player &&
                HasEquippedOfType(player.GetInventory().GetEquippedItems(), item.m_shared.m_itemType))
                d.Hints.Add("[Ctrl] $ui_tip_compare");
        }

        private static bool HasEquippedOfType(List<ItemDrop.ItemData> equipped, ItemDrop.ItemData.ItemType type)
        {
            for (var i = 0; i < equipped.Count; i++)
                if (equipped[i].m_shared.m_itemType == type) return true;
            return false;
        }
    }
}
