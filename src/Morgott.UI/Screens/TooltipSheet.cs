using System;
using System.Collections.Generic;
using System.Text;
using Morgott.Core;

namespace Morgott.UI.Screens
{
    // Item tooltip "Variant A" (user-approved mockup docs/mockups/tooltip/v2-a.png, 2026-11-08): one narrow column split by
    // thin accent rules with small accent section labels: header (icon, rarity-coloured name, "rarity · type", numbered
    // quality pips) / main stats (label left, value right) + requirements / magic effects / set / description (dimmed) /
    // footer (durability bar, weight, value, key hints). Pure: the header, effects, set, footer come from structured data
    // (SheetData, filled from ItemData + Epic Loot's ItemTooltipData by TooltipSheetGather); only the stat rows come from
    // the raw GetTooltip text, because the game builds them inline as "$token: <value>" lines (ItemDrop.cs:859-1090,
    // HitData.GetTooltipString) and Epic Loot's magic renderer writes the same lines with its modified values.
    // Rules, the icon and the durability bar are TMP links (LinkRule, LinkIcon, LinkBar) that TooltipDecor draws as images.
    public static class TooltipSheet
    {
        public const string Marker = "<link=\"mui:sheet\"></link>";
        public const string LinkRule = "mui:rule";
        public const string LinkIcon = "mui:icon:";   // + cache id
        public const string LinkHeaderEnd = "mui:hdr";
        public const string LinkBar = "mui:bar:";     // + fill in 1/1000
        public const string LinkBarValue = "mui:barval";
        private const char Nbsp = '\u00A0';

        public sealed class Effect { public string Text; public string Color; }

        // Append-only icon store keyed by Sprite.GetInstanceID so eager tooltip caches never evict earlier icon ids.
        public sealed class IconCache<T> where T : class
        {
            private readonly List<T> _items = new List<T>();
            private readonly Dictionary<int, int> _ids = new Dictionary<int, int>();

            public int Count => _items.Count;

            public int GetOrAdd(int key, T item)
            {
                if (item == null) return -1;
                if (_ids.TryGetValue(key, out var id))
                {
                    _items[id] = item;
                    return id;
                }
                id = _items.Count;
                _ids[key] = id;
                _items.Add(item);
                return id;
            }

            public T Get(int id) => id >= 0 && id < _items.Count ? _items[id] : null;
        }
        public sealed class Piece { public string Name; public bool On; }
        public sealed class Bonus { public int Count; public string Text; public bool Active; }
        public sealed class SetSection
        {
            public string Name; public int Equipped, Full;
            public bool FromSetTiers;
            public List<Piece> Pieces = new List<Piece>();
            public List<Bonus> Bonuses = new List<Bonus>();
        }

        // Appends a [SetTiers] snapshot to d.Sets; omits the piece list when an existing set section already lists the exact same pieces.
        public static bool AddSetTier(SheetData d, in SetTierTooltipInfo info, Func<string, string> localize = null)
        {
            if (d == null || info.Bonuses == null || info.Bonuses.Length == 0) return false;
            var section = new SetSection
            {
                Name = info.LineName ?? "",
                Equipped = info.WornCount,
                Full = info.MaxCount,
                FromSetTiers = true,
            };
            for (var i = 0; i < info.Bonuses.Length; i++)
            {
                var b = info.Bonuses[i];
                if (!string.IsNullOrEmpty(b.Text))
                    section.Bonuses.Add(new Bonus { Count = b.Threshold, Text = b.Text, Active = b.Active });
            }
            if (section.Bonuses.Count == 0) return false;
            if (info.Pieces != null && info.Pieces.Length > 0 && !HasSamePieces(d.Sets, info.Pieces, localize))
            {
                for (var i = 0; i < info.Pieces.Length; i++)
                {
                    var p = info.Pieces[i];
                    if (!string.IsNullOrEmpty(p.Name))
                        section.Pieces.Add(new Piece { Name = p.Name, On = p.Worn });
                }
            }
            d.Sets.Add(section);
            return true;
        }

        private static bool HasSamePieces(List<SetSection> existing, SetTierPieceInfo[] pieces, Func<string, string> localize)
        {
            if (existing == null || existing.Count == 0 || pieces == null) return false;
            string Norm(string name)
            {
                if (string.IsNullOrEmpty(name)) return "";
                var s = localize != null ? localize(name) : name;
                return string.IsNullOrEmpty(s) ? "" : s.Trim();
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < pieces.Length; i++)
            {
                var n = Norm(pieces[i].Name);
                if (n.Length > 0) names.Add(n);
            }
            if (names.Count == 0) return false;
            for (var s = 0; s < existing.Count; s++)
            {
                var list = existing[s].Pieces;
                if (list == null || list.Count == 0) continue;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var match = true;
                for (var i = 0; i < list.Count; i++)
                {
                    var n = Norm(list[i].Name);
                    if (n.Length == 0 || !names.Contains(n)) { match = false; break; }
                    seen.Add(n);
                }
                if (match && seen.Count == names.Count) return true;
            }
            return false;
        }

        // One status effect of an accessory: its section, the block GetTooltip printed for it and the effect lines.
        public sealed class EffectBlock
        {
            public string Label, Name; // section label; effect name after it, null = none
            public string Printed;     // as printed in the raw text, colours aside; not found = the raw lines stay as they are
            public string Text;        // GetTooltipString lines
        }

        public sealed class SheetData
        {
            public List<EffectBlock> Blocks = new List<EffectBlock>();
            public HashSet<string> DropExact = new HashSet<string>(StringComparer.Ordinal); // raw lines equal to these (colours aside) are dropped
            public string Name, NameColor, Subtitle, UniqueLabel, UniqueColor, Description;
            public int IconId = -1;                 // TooltipDecor icon cache id, -1 = none
            public int Quality, MaxQuality;
            public float Durability = -1f, MaxDurability; // < 0 = no durability
            public bool Indestructible;
            public string Weight, Value;           // formatted numbers, null = hidden
            public string MagicColor;              // effect bullets / magic label colour (rarity), null = Style.Accent
            public List<Effect> Effects = new List<Effect>();
            public string Sockets;                 // "used/count", null = none
            public List<Effect> SocketEffects = new List<Effect>(); // one line per filled socket (Epic Loot TooltipSockets.Entries)
            public List<SetSection> Sets = new List<SetSection>();
            public List<string> Hints = new List<string>(); // "[RMB] $ui_tip_equip" (key labels already Latin)
            public List<string> DropLines = new List<string>(); // raw lines containing one of these are shown elsewhere (Epic Loot set label token)
            public string ElEffectsColor, ElSetColor; // Epic Loot drew its effects / set blocks into the raw text: stripped
        }

        // Colours = 8 hex digits (RGBA, no '#'); sizes = percent of the text size; IconIndent in text units.
        public sealed class Style
        {
            public string Accent = "4FE0E6FF", Value = "4FE0E6FF", Dim = "A3ADB3FF", Description = "A8AFB4FF", Body = "E3E6E8FF";
            public string PipOn = "4FE0E6FF", PipOff = "4FE0E633", PipDigit = "06090BFF", PipDigitOff = "A3ADB3FF", Key = "FFFFFF26";
            public int NameSize = 125, LabelSize = 82, SmallSize = 90, RuleSize = 45;
            public float IconIndent = 72f;
            public string DescriptionInset = "0.25"; // em, invariant culture
        }

        // Vanilla stat tokens shown as label / value rows (ItemDrop.cs:884-1089, HitData.cs:508-603, Player.s_equipmentModifierTooltips).
        private static readonly HashSet<string> RowTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "inventory_damage", "inventory_blunt", "inventory_slash", "inventory_pierce", "inventory_fire", "inventory_frost",
            "inventory_lightning", "inventory_poison", "inventory_spirit", "item_damagemultipliertotal", "item_damagemultiplierhp",
            "item_staminause", "item_eitruse", "item_healthuse", "item_healthhitreturn", "item_eitrhitreturn", "item_staminahold",
            "item_armor", "item_blockarmor", "item_blockforce", "item_parrybonus", "item_parryadrenaline",
            "item_knockback", "item_backstab", "item_eitrregen_modifier", "item_movement_modifier", "base_item_modifier",
            "item_heat_modifier", "se_jumpstamina", "se_attackstamina", "se_blockstamina", "se_dodgestamina", "se_swimstamina",
            "se_sneakstamina", "se_runstamina", "item_maxadrenaline", "item_food_health", "item_food_stamina", "item_food_eitr",
            "item_food_duration", "item_food_regen", "item_crafter",
            "adventurebackpacks_contents_weight", // AdventureBackpacks fork ItemDataGetTooltipPatch
            "ui_tip_attack_rate", // WeaponAttackRate
            "ui_tip_conversion", // DamageConvert
        };

        // SE_Stats.GetTooltipString lines (SE_Stats.cs:490-698) without a RowTokens entry: rows inside an effect section only.
        private static readonly HashSet<string> SeTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "se_health_upfront", "se_health", "se_healthregen", "se_stamina_upfront", "se_stamina", "se_staminaregen",
            "se_eitr_upfront", "se_eitr", "se_eitrregen", "se_max_carryweight", "se_noisemod", "se_sneakmod",
            "item_swimspeed_modifier", "item_limitfallspeed", "item_falldamage", "se_jumpheight", "se_jumplength",
            "se_blockstaminaflat", "se_blockstaminaflat_minus", "se_adrenaline_upfront", "se_adrenaline", "se_stagger",
            "inventory_chop", "inventory_pickaxe", "se_ttl",
        };

        // Accessory effect lines our mods and AccessoryTooltip append to the raw text: moved into the effect section.
        private static readonly HashSet<string> OwnerTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "ui_tip_skill_damage", "ui_tip_ice",
            "su_collar_pet_health", "su_collar_pet_damage", "su_collar_pet_attack", "su_collar_pet_move", // Morgott.Summons
            "mt_tip_blink_distance", "mt_tip_blink_eitr", "mt_tip_arc_when", "mt_tip_arc_damage", "mt_tip_arc_range", // Morgott.Power
            "mt_tip_set_extra", "mt_tip_set_extra_limit",
        };

        public const string EffectLabel = "$ui_tip_effect";
        public const string FullAdrenalineLabel = "$ui_tip_full_adrenaline";
        private const string AdrenalineTitle = "$ui_adr_title"; // AdrenalineText's block: its own section
        private const string PetItem = "ui_tip_pet_item";       // "$ui_tip_pet_item: <type>" (Morgott.Summons): pet gear, the player cannot wear it
        private const string InactiveTag = "<color=#808080>";   // Morgott.Summons CollarPatches: this magic effect does nothing here

        // Shown from structured data (header / footer): their raw lines are dropped.
        private static readonly HashSet<string> MetaTokens = new HashSet<string>(StringComparer.Ordinal)
        {
            "item_onehanded", "item_twohanded", "item_quality", "item_durability", "item_weight", "item_value",
        };

        private const string Requirement = "item_repairlevel";
        private const string DamageMod = "inventory_dmgmod";
        private const string VanillaSet = "$item_seteffect";
        private const string ElRarityLine = "$mod_epicloot_itemtooltip_rarity:";
        private const string ElSetHeader = "> $mod_epicloot_set:";

        // Localization.FindNextWord word ends.
        private static readonly char[] EndChars = " (){}[]+-!?/\\&%,.:-=<>\n".ToCharArray();

        public static bool IsSheet(string text) => text != null && text.StartsWith(Marker, StringComparison.Ordinal);

        // The token of a raw line: "$token: ..." (colon right after the word) or a bare handedness line; null otherwise.
        public static string Token(string line)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '$') return null;
            var end = line.IndexOfAny(EndChars, 1);
            var token = end < 0 ? line.Substring(1) : line.Substring(1, end - 1);
            if (end < 0) return token == "item_onehanded" || token == "item_twohanded" ? token : null;
            return line[end] == ':' ? token : null;
        }

        public static string Compose(string raw, SheetData d, Style s)
        {
            raw ??= "";
            var body = StripElBlocks(raw, d.ElEffectsColor, d.ElSetColor);
            if (!string.IsNullOrEmpty(d.Description))
            {
                var at = body.IndexOf(d.Description, StringComparison.Ordinal);
                if (at >= 0 && (at == 0 || body[at - 1] == '\n')) body = body.Remove(at, d.Description.Length);
            }

            var lines = new List<string>(body.Split('\n'));
            var sections = new List<KeyValuePair<string, List<string>>>();
            foreach (var b in d.Blocks)
            {
                if (b.Printed != null && !Cut(lines, b.Printed)) continue;
                var label = string.IsNullOrEmpty(b.Name) ? b.Label : b.Label + ": " + b.Name;
                sections.Add(new KeyValuePair<string, List<string>>(label, EffectRows(b.Text, d.Description, s)));
            }
            var adrenaline = TakeAdrenaline(lines, s);

            var owned = new List<string>();
            var rows = new List<string>();
            var reqs = new List<string>();
            var setLines = new List<string>();
            var inSet = false;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    inSet = false;
                    if (rows.Count > 0 && rows[rows.Count - 1] != Spacer(s)) rows.Add(Spacer(s));
                    continue;
                }
                if (d.DropLines.Exists(trimmed.Contains) || d.DropExact.Contains(Bare(trimmed))) continue; // string.Contains(string) is ordinal
                if (inSet || trimmed.StartsWith(VanillaSet, StringComparison.Ordinal)) { inSet = true; setLines.Add(line); continue; }
                var token = Token(trimmed);
                if (token != null && MetaTokens.Contains(token)) continue;
                if (token == PetItem)
                {
                    if (d.MagicColor == null) d.Subtitle = Plain(trimmed.Substring(trimmed.IndexOf(':') + 1));
                    d.Hints.Clear();
                }
                else if (token != null && OwnerTokens.Contains(token)) owned.Add(Row(trimmed, s, s.Body, s.Value));
                else if (token == Requirement) reqs.Add(Row(trimmed, s, s.Accent, s.Accent));
                else if (token == DamageMod) rows.Add(Row(DamageModRow(trimmed), s, s.Body, s.Value));
                else if (token != null && RowTokens.Contains(token)) rows.Add(Row(trimmed, s, s.Body, s.Value));
                else rows.Add(line);
            }
            while (rows.Count > 0 && rows[rows.Count - 1] == Spacer(s)) rows.RemoveAt(rows.Count - 1);
            if (owned.Count > 0)
            {
                if (sections.Count == 0 || !sections[0].Key.StartsWith(EffectLabel, StringComparison.Ordinal))
                    sections.Insert(0, new KeyValuePair<string, List<string>>(EffectLabel, new List<string>()));
                sections[0].Value.AddRange(owned);
            }
            if (adrenaline != null) sections.Add(new KeyValuePair<string, List<string>>(AdrenalineTitle, adrenaline));

            var sb = new StringBuilder(raw.Length + 1024).Append(Marker);
            Header(sb, d, s);
            if (rows.Count + reqs.Count > 0)
            {
                Rule(sb, s);
                foreach (var r in rows) sb.Append('\n').Append(r);
                foreach (var r in reqs) sb.Append('\n').Append(r);
            }
            foreach (var section in sections)
            {
                Section(sb, s, section.Key, s.Accent);
                foreach (var r in section.Value) sb.Append('\n').Append(r);
            }
            if (d.Effects.Count > 0 || d.Sockets != null)
            {
                var magic = d.MagicColor ?? s.Accent;
                var inactive = "<color=#" + s.Dim + ">";
                Section(sb, s, "$ui_tip_magic", s.Accent);
                foreach (var e in d.Effects)
                    sb.Append("\n<color=#").Append(e.Text.StartsWith(InactiveTag, StringComparison.Ordinal) ? s.Dim : e.Color ?? magic)
                      .Append(">◆</color> ").Append(e.Text.Replace(InactiveTag, inactive));
                if (d.Sockets != null) sb.Append("\n<color=#").Append(s.Dim).Append(">$ui_tip_sockets ").Append(d.Sockets).Append("</color>");
                foreach (var e in d.SocketEffects)
                    sb.Append("\n  <color=#").Append(e.Text.StartsWith(InactiveTag, StringComparison.Ordinal) ? s.Dim : e.Color ?? magic)
                      .Append(">◇ ").Append(e.Text.Replace(InactiveTag, inactive)).Append("</color>");
            }
            if (setLines.Count > 0 && !d.Sets.Exists(set => !set.FromSetTiers))
            {
                Section(sb, s, null, s.Accent);
                foreach (var l in setLines) sb.Append('\n').Append(l);
            }
            foreach (var set in d.Sets)
            {
                var count = set.Full > 0 ? set.Equipped + "/" + set.Full : null;
                Section(sb, s, "$ui_tip_set " + set.Name, s.Accent, count);
                foreach (var p in set.Pieces)
                    sb.Append("\n<color=#").Append(p.On ? s.Body : s.Dim).Append(">  ").Append(p.Name).Append("</color>");
                foreach (var b in set.Bonuses)
                    sb.Append("\n<color=#").Append(b.Active ? s.Accent : s.Dim).Append(">(").Append(b.Count).Append(")  ").Append(b.Text).Append("</color>");
            }
            if (!string.IsNullOrEmpty(d.Description))
            {
                Rule(sb, s);
                // Italic shears each line's first glyph left of the text edge (run 20261108-193552: 1-4 px): inset by the shear.
                sb.Append("\n<margin-left=").Append(s.DescriptionInset).Append("em><i><color=#").Append(s.Description).Append('>')
                  .Append(d.Description.Trim('\n')).Append("</color></i></margin>");
            }
            Footer(sb, d, s);
            return sb.ToString();
        }

        private static string Spacer(Style s) => "<size=" + s.RuleSize + "%>" + Nbsp + "</size>";

        // "$ui_tip_skill_damage: <skill> +3%": SE_Stats.m_damageModifier / m_modifyAttackSkill (SE_Stats.cs:361-363), never printed by the game.
        public static string SkillDamageLine(string skill, float modifier) =>
            "$ui_tip_skill_damage: <color=orange>" + skill + " " +
            ((modifier - 1f) * 100f).ToString("+0;-0", System.Globalization.CultureInfo.InvariantCulture) + "%</color>";

        // Epic Loot shard (gem) header: "<rarity> · Gem", the rarity's full word in its colour. Epic Loot's ItemTypeName of a
        // shard is its own lowercased name (MagicItem.GetItemTypeName) and its RU rarity names are abbreviated ("Мифическ.").
        public static string GemSubtitle(int rarity, string colorHex)
        {
            if (rarity < 0 || rarity > 5) return "$ui_tip_type_gem"; // ItemRarity Magic..Ancient
            var word = "$ui_tip_rarity_" + rarity;
            return (colorHex == null ? word : "<color=#" + colorHex + ">" + word + "</color>") + " · $ui_tip_type_gem";
        }

        // Epic Loot's uniform shard preview line "  <color=X>All slots: effect</color>" (TooltipRenderer.AddShardPreview,
        // slot name localized by TooltipGatherer.GatherShardPreview) -> the effect only; per-slot lines keep their names.
        public static string DropAllSlots(string raw, string allSlots) =>
            string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(allSlots) ? raw : raw.Replace(">" + allSlots + ": ", ">");

        // The line without colour tags, trimmed: Epic Loot recolours every orange / yellow value (TooltipRenderer.Finish).
        private static string Bare(string line) => StripColors(line).Trim();

        // Removes the block's lines (blank lines inside it skipped); false = not there, nothing removed.
        private static bool Cut(List<string> lines, string printed)
        {
            var want = new List<string>();
            foreach (var l in printed.Split('\n'))
                if (Bare(l).Length > 0) want.Add(Bare(l));
            if (want.Count == 0) return false;
            for (var start = 0; start < lines.Count; start++)
            {
                if (Bare(lines[start]) != want[0]) continue;
                int i = start, matched = 0;
                for (; i < lines.Count && matched < want.Count; i++)
                {
                    var b = Bare(lines[i]);
                    if (b.Length == 0) continue;
                    if (b != want[matched]) break;
                    matched++;
                }
                if (matched < want.Count) continue;
                lines.RemoveRange(start, i - start);
                return true;
            }
            return false;
        }

        private static List<string> EffectRows(string text, string description, Style s)
        {
            var rows = new List<string>();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || (description != null && Bare(t) == Bare(description))) continue; // Wisplight: SE text = description
                var row = EffectRow(t, s);
                if (!rows.Contains(row)) rows.Add(row);
            }
            return rows;
        }

        private static string EffectRow(string line, Style s)
        {
            var token = Token(line);
            if (token == "se_ttl") line += " $ui_stats_sec";
            if (token != null && (RowTokens.Contains(token) || SeTokens.Contains(token) || OwnerTokens.Contains(token)))
                return Row(line, s, s.Body, s.Value);
            // Skill lines have no token: "<localized skill> <color=orange>+5</color>" (SE_Stats.cs:647-653).
            var at = line.IndexOf(" <color=", StringComparison.Ordinal);
            if (at <= 0 || !line.EndsWith("</color>", StringComparison.Ordinal)) return line;
            var value = StripColors(line.Substring(at + 1)).Trim();
            return value.Length > 0 && (value[0] == '+' || value[0] == '-')
                ? "<color=#" + s.Body + ">" + line.Substring(0, at) + "</color>" + RightCell(value, s.Value)
                : line;
        }

        // AdrenalineText's block (title line up to the next blank line), out of the raw lines; null = none.
        private static List<string> TakeAdrenaline(List<string> lines, Style s)
        {
            var start = lines.FindIndex(l => Bare(l) == AdrenalineTitle);
            if (start < 0) return null;
            var end = start + 1;
            var block = new List<string>();
            for (; end < lines.Count && lines[end].Trim().Length > 0; end++)
                block.Add(lines[end].Replace("<color=orange>", "<color=#" + s.Value + ">"));
            lines.RemoveRange(start, end - start);
            return block;
        }

        private static void Header(StringBuilder sb, SheetData d, Style s)
        {
            var indent = d.IconId >= 0 && s.IconIndent > 0f;
            if (indent) sb.Append("<indent=").Append(s.IconIndent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append('>');
            sb.Append("<link=\"").Append(LinkIcon).Append(d.IconId).Append("\">").Append(Nbsp).Append("</link>");
            sb.Append("<size=").Append(s.NameSize).Append("%><b>");
            if (d.NameColor != null) sb.Append("<color=#").Append(d.NameColor).Append('>').Append(d.Name).Append("</color>");
            else sb.Append(d.Name);
            sb.Append("</b></size>");
            if (!string.IsNullOrEmpty(d.Subtitle)) sb.Append('\n').Append(d.Subtitle);
            if (!string.IsNullOrEmpty(d.UniqueLabel))
            {
                sb.Append('\n');
                if (d.UniqueColor != null) sb.Append("<color=#").Append(d.UniqueColor).Append('>').Append(d.UniqueLabel).Append("</color>");
                else sb.Append(d.UniqueLabel);
            }
            if (d.MaxQuality > 1)
            {
                sb.Append("\n$ui_tip_quality ").Append(d.Quality).Append("  ");
                for (var q = 1; q <= d.MaxQuality; q++)
                {
                    var on = q <= d.Quality;
                    sb.Append("<mark=#").Append(on ? s.PipOn : s.PipOff).Append("><color=#").Append(on ? s.PipDigit : s.PipDigitOff)
                      .Append('>').Append(Nbsp).Append(q).Append(Nbsp).Append("</color></mark> ");
                }
            }
            sb.Append("<link=\"").Append(LinkHeaderEnd).Append("\">").Append(Nbsp).Append("</link>");
            if (indent) sb.Append("</indent>");
        }

        private static void Rule(StringBuilder sb, Style s) =>
            sb.Append("\n<size=").Append(s.RuleSize).Append("%><link=\"").Append(LinkRule).Append("\">").Append(Nbsp).Append("</link></size>");

        // count = right-aligned on the label line (set "2/4"; a long name wrapped it onto its own line, Codex review).
        private static void Section(StringBuilder sb, Style s, string label, string color, string count = null)
        {
            Rule(sb, s);
            if (label == null) return;
            sb.Append("\n<size=").Append(s.LabelSize).Append("%><b><uppercase><color=#").Append(color).Append('>')
              .Append(label).Append("</color></uppercase></b>");
            if (count != null) sb.Append(RightCell("<b>" + count + "</b>", color));
            sb.Append("</size>");
        }

        private static void Footer(StringBuilder sb, SheetData d, Style s)
        {
            var bar = d.Durability >= 0f && d.MaxDurability > 0f;
            if (!bar && !d.Indestructible && d.Weight == null && d.Value == null && d.Hints.Count == 0) return;
            Rule(sb, s);
            if (bar)
            {
                var fill = (int)Math.Round(Math.Max(0f, Math.Min(1f, d.Durability / d.MaxDurability)) * 1000f);
                sb.Append("\n<link=\"").Append(LinkBar).Append(fill).Append("\">").Append(Nbsp).Append("</link>")
                  .Append(RightCell("<link=\"" + LinkBarValue + "\">" + Math.Round(d.Durability) + "/" + Math.Round(d.MaxDurability) + "</link>", s.Body));
            }
            else if (d.Indestructible) sb.Append("\n<color=#").Append(s.Accent).Append(">$ui_tip_indestructible</color>");
            var parts = new List<string>();
            if (d.Weight != null) parts.Add("$ui_tip_weight " + d.Weight);
            if (d.Value != null) parts.Add("$ui_tip_value " + d.Value);
            if (d.MaxQuality > 1) parts.Add("$ui_tip_upgrade " + d.Quality + "/" + d.MaxQuality);
            if (parts.Count > 0)
                sb.Append("\n<size=").Append(s.SmallSize).Append("%>").Append(string.Join("<color=#" + s.Dim + ">  |  </color>", parts)).Append("</size>");
            if (d.Hints.Count > 0)
            {
                sb.Append("\n<size=").Append(s.SmallSize).Append("%>");
                for (var i = 0; i < d.Hints.Count; i++)
                    sb.Append(i > 0 ? "    " : "").Append(d.Hints[i].Replace("[", "<mark=#" + s.Key + ">[").Replace("]", "]</mark>"));
                sb.Append("</size>");
            }
        }

        // "$label: value": label left, value right-aligned on the same line (line-height 0 before the break).
        private static string Row(string line, Style s, string labelColor, string valueColor)
        {
            var colon = line.IndexOf(':');
            var label = line.Substring(0, colon);
            var value = Plain(line.Substring(colon + 1).Trim());
            // "+5% ($item_total:+10%)" (ItemDrop.cs eitr regen, Player.AppendEquipmentModifierTooltips) and
            // "15  ($item_current:100)" (ItemDrop.cs food health/stamina/eitr): the parenthesized total/current suffix
            // collided with the left label in the narrow column; the row keeps the item's own value.
            var total = value.IndexOf(" ($item_total", StringComparison.Ordinal);
            if (total > 0) value = value.Substring(0, total);
            var current = value.IndexOf("($item_current", StringComparison.Ordinal);
            if (current > 0) value = value.Substring(0, current).TrimEnd();
            return "<color=#" + labelColor + ">" + label + "</color>" + RightCell(value, valueColor);
        }

        // Valuable footer text: "45" for a single item, "45 (225)" when stacked (unit value + stack total).
        public static string FormatValue(int unitValue, int itemStack, int stackOverride = -1)
        {
            if (unitValue <= 0) return null;
            var stack = stackOverride >= 0 ? stackOverride : itemStack;
            if (stack <= 1) return unitValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return string.Concat(
                unitValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
                " (",
                ((long)unitValue * stack).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ")");
        }

        // Vanilla ItemData.GetTooltip formats "$item_value: ... ({GetValue()} $item_total)" ignoring stackOverride while
        // GetWeight uses it. On the vanilla tooltip path (not a sheet), rewrite that total to match stackOverride.
        public static string PatchVanillaValue(string tooltip, int unitValue, int itemStack, int stackOverride)
        {
            if (string.IsNullOrEmpty(tooltip) || unitValue <= 0 || stackOverride < 0 || stackOverride == itemStack || IsSheet(tooltip))
                return tooltip;
            var at = tooltip.IndexOf("$item_value:", StringComparison.Ordinal);
            if (at < 0) return tooltip;
            var nl = tooltip.IndexOf('\n', at);
            var lineEnd = nl < 0 ? tooltip.Length : nl;
            var oldTotal = "(" + ((long)unitValue * itemStack).ToString(System.Globalization.CultureInfo.InvariantCulture) + " $item_total)";
            var totalAt = tooltip.IndexOf(oldTotal, at, lineEnd - at, StringComparison.Ordinal);
            if (totalAt < 0) return tooltip;
            var newTotal = "(" + ((long)unitValue * stackOverride).ToString(System.Globalization.CultureInfo.InvariantCulture) + " $item_total)";
            return new StringBuilder(tooltip.Length - oldTotal.Length + newTotal.Length)
                .Append(tooltip, 0, totalAt)
                .Append(newTotal)
                .Append(tooltip, totalAt + oldTotal.Length, tooltip.Length - (totalAt + oldTotal.Length))
                .ToString();
        }

        // "$inventory_dmgmod: <mod> VS <type>" (SE_Stats.GetDamageModifiersTooltipString, SE_Stats.cs:702-760): the
        // value ran over the label in the narrow column (ArmorRootLegs); reshaped to "<type>: <mod>", the type word gets
        // its DamageIcons sprite when UITooltip decorates the text. No " VS " -> line unchanged.
        private static string DamageModRow(string line)
        {
            var vs = line.IndexOf(" VS ", StringComparison.Ordinal);
            if (vs < 0) return line;
            var colon = line.IndexOf(':');
            return Plain(line.Substring(vs + 4)) + ": " + line.Substring(colon + 1, vs - colon - 1).Trim();
        }

        private static string RightCell(string value, string color) =>
            "<line-height=0>\n<align=right><color=#" + color + ">" + value + "</color></align></line-height>";

        // Drops the game's / Epic Loot's value colours (orange / yellow / light blue) so the theme's value colour shows;
        // any other colour (food health / stamina / eitr) carries meaning and stays.
        public static string Plain(string value)
        {
            var lower = value.ToLowerInvariant();
            foreach (var keep in new[] { "<color=#ff", "<color=#9090" })
                if (lower.Contains(keep)) return value;
            return StripColors(value).Trim();
        }

        private static string StripColors(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '<' && (string.CompareOrdinal(value, i, "<color=", 0, 7) == 0 || string.CompareOrdinal(value, i, "</color>", 0, 8) == 0))
                {
                    var close = value.IndexOf('>', i);
                    if (close > i) { i = close; continue; }
                }
                sb.Append(value[i]);
            }
            return sb.ToString();
        }

        // Epic Loot's own effect and set blocks (TooltipRenderer.RenderEffects / RenderSets, 0.15.6) inside its text:
        // replaced by the structured sections. Effects block = "\n<color=RARITY>" ... the "$mod_epicloot_itemtooltip_rarity:"
        // line it always ends with. Set block = "\n\n<color=SETCOLOR> $mod_epicloot_set: ..." and every following line
        // that starts with a colour tag (pieces "  <color=", bonuses / details "<color="). Not found -> text unchanged.
        public static string StripElBlocks(string text, string effectsColor, string setColor)
        {
            if (effectsColor != null)
            {
                var end = text.IndexOf(ElRarityLine, StringComparison.Ordinal);
                if (end >= 0)
                {
                    var start = text.LastIndexOf("\n<color=" + effectsColor + ">", end, StringComparison.Ordinal);
                    var stop = text.IndexOf('\n', end);
                    if (start >= 0) text = text.Remove(start, (stop < 0 ? text.Length : stop) - start);
                }
            }
            if (setColor != null)
            {
                var head = text.IndexOf("\n\n<color=" + setColor + ElSetHeader, StringComparison.Ordinal);
                while (head >= 0)
                {
                    var stop = text.IndexOf('\n', head + 2);
                    while (stop >= 0 && stop + 1 < text.Length && text.Substring(stop + 1).TrimStart(' ').StartsWith("<color=", StringComparison.Ordinal))
                        stop = text.IndexOf('\n', stop + 1);
                    text = text.Remove(head, (stop < 0 ? text.Length : stop) - head);
                    head = text.IndexOf("\n\n<color=" + setColor + ElSetHeader, StringComparison.Ordinal);
                }
            }
            return text;
        }
    }
}
