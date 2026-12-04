using System.Linq;
using Morgott.Core;
using Morgott.UI.Screens;
using Xunit;

namespace Morgott.UI.Tests
{
    // Item tooltip sheet (Variant A) on raw GetTooltip shapes (ItemDrop.cs:859-1090) and Epic Loot 0.15.6 magic text.
    public class TooltipSheetTests
    {
        private static readonly TooltipSheet.Style S = new TooltipSheet.Style();

        [Fact]
        public void GemSubtitleIsFullRarityWordInItsColourWithoutTheName()
        {
            Assert.Equal("<color=#0070DDFF>$ui_tip_rarity_0</color> · $ui_tip_type_gem", TooltipSheet.GemSubtitle(0, "0070DDFF"));
            Assert.Equal("$ui_tip_rarity_3 · $ui_tip_type_gem", TooltipSheet.GemSubtitle(3, null));
            Assert.Equal("$ui_tip_type_gem", TooltipSheet.GemSubtitle(-1, "FFFFFFFF"));
        }

        [Fact]
        public void UniformGemDropsAllSlotsLabelPerSlotKeepsNames()
        {
            const string all = "$mod_epicloot_shard_ifsocketed:\n  <color=#A335EE>All slots: +5% armor</color>\n";
            Assert.Equal("$mod_epicloot_shard_ifsocketed:\n  <color=#A335EE>+5% armor</color>\n", TooltipSheet.DropAllSlots(all, "All slots"));
            const string per = "$mod_epicloot_shard_ifsocketed:\n  <color=#A335EE>Armor: +5% armor</color>\n  <color=#A335EE>Shield: +3 block</color>\n";
            Assert.Equal(per, TooltipSheet.DropAllSlots(per, "All slots"));
        }

        private const string Axe =
            "$item_axe_bronze_description\n" +
            "\n$item_onehanded" +
            "\n$item_weight: <color=orange>2.0</color>" +
            "\n$item_quality: <color=orange>3</color>" +
            "\n$item_durability: <color=orange>75%</color> <color=yellow>(150/200)</color>" +
            "\n$item_repairlevel: <color=orange>2</color>" +
            "\n$inventory_slash: <color=orange>40</color> <color=yellow>(30-40) </color>" +
            "\n$item_staminause: <color=orange>8</color>" +
            "\n$item_blockarmor: <color=orange>10</color> <color=yellow>(10)</color>";

        private static TooltipSheet.SheetData Data() => new TooltipSheet.SheetData
        {
            Name = "$item_axe_bronze",
            Description = "$item_axe_bronze_description",
            Subtitle = "$ui_tip_type_onehandedweapon",
            IconId = 0,
            Quality = 3,
            MaxQuality = 4,
            Durability = 150f,
            MaxDurability = 200f,
            Weight = "2.0",
        };

        private static int At(string text, string part)
        {
            var i = text.IndexOf(part, System.StringComparison.Ordinal);
            Assert.True(i >= 0, "missing: " + part);
            return i;
        }

        private static void AssertInOrder(string text, params string[] parts)
        {
            var prev = -1;
            for (var i = 0; i < parts.Length; i++)
            {
                var cur = At(text, parts[i]);
                Assert.True(cur >= prev, $"out of order: {parts[i]} ({cur} < {prev})");
                prev = cur;
            }
        }

        [Fact]
        public void BackpackContentsWeightIsARow()
        {
            var raw = "$d\n\n$item_weight: <color=orange>4.0</color>\n$adventurebackpacks_contents_weight: <color=orange>−50%</color>";
            var r = TooltipSheet.Compose(raw, Data(), S);
            Assert.Contains("<color=#" + S.Body + ">$adventurebackpacks_contents_weight</color><line-height=0>\n<align=right><color=#" + S.Value + ">−50%</color>", r);
        }

        [Fact]
        public void DamageModRowsLabelTheDamageType()
        {
            // SE_Stats.GetDamageModifiersTooltipString shape (ArmorRootLegs: weak fire, resistant pierce).
            var raw = "$d\n\n$item_armor: <color=orange>20</color>" +
                      "\n$inventory_dmgmod: <color=orange>$inventory_weak</color> VS <color=orange>$inventory_fire</color>" +
                      "\n$inventory_dmgmod: <color=orange>$inventory_resistant</color> VS <color=orange>$inventory_pierce</color>";
            var r = TooltipSheet.Compose(raw, Data(), S);
            string Pair(string label, string value) =>
                "<color=#" + S.Body + ">" + label + "</color><line-height=0>\n<align=right><color=#" + S.Value + ">" + value + "</color>";
            Assert.True(At(r, Pair("$inventory_fire", "$inventory_weak")) < At(r, Pair("$inventory_pierce", "$inventory_resistant")));
            Assert.DoesNotContain("$inventory_dmgmod", r);
            Assert.DoesNotContain(" VS ", r);
        }

        [Fact]
        public void VanillaWeaponSectionsInOrder()
        {
            var r = TooltipSheet.Compose(Axe, Data(), S);
            Assert.True(TooltipSheet.IsSheet(r));
            AssertInOrder(r,
                "mui:icon:0", "$item_axe_bronze", "$ui_tip_type_onehandedweapon", "$ui_tip_quality 3", "mui:hdr",
                "$inventory_slash", "$item_staminause", "$item_blockarmor", "$item_repairlevel",
                "em><i><color=#" + S.Description + ">$item_axe_bronze_description", "mui:bar:750", "150/200", "$ui_tip_weight 2.0", "$ui_tip_upgrade 3/4");
            // Meta lines shown from data, not twice; values without the game's orange / yellow.
            foreach (var gone in new[] { "$item_weight:", "$item_quality:", "$item_durability:", "$item_onehanded", "orange", "yellow" })
                Assert.DoesNotContain(gone, r);
            Assert.Contains("<align=right><color=#" + S.Value + ">40 (30-40)</color>", r);
            // Numbered pips: 3 on, 1 off.
            Assert.Equal(3, r.Split("<mark=#" + S.PipOn + ">").Length - 1);
            Assert.Contains(" 4 ", r);
        }

        [Fact]
        public void ElMagicBlocksReplacedBySections()
        {
            const string rarity = "#00abff";
            const string set = "#26ffff";
            var raw = "<color=#26ffff>$mod_epicloot_legendaryset</color>\n$item_desc\n" +
                      "\n$item_twohanded\n$item_weight: <color=#add8e6ff>4.0</color>" +
                      "\n$inventory_slash: <color=#add8e6ff>92</color>" +
                      "\n<color=" + rarity + ">● +12% fire\n● Lifesteal 3%\n</color>$mod_epicloot_itemtooltip_rarity: <color=" + rarity + ">Rare</color><pos=75%>$mod_epicloot_itemtooltip_effects: <color=" + rarity + ">2</color>\n" +
                      "\n\n<color=" + set + "> $mod_epicloot_set: Jarl (2/4):</color>\n  <color=white>Helm</color>\n  <color=#808080ff>Legs</color>\n<color=#808080ff>(4) ‣ Rage</color>" +
                      "\n$item_fulladrenaline: <color=orange>x</color>";
            var d = new TooltipSheet.SheetData
            {
                Name = "Blood axe",
                NameColor = "00ABFFFF",
                Subtitle = "Rare · Axe",
                Description = "$item_desc",
                MagicColor = "00ABFFFF",
                ElEffectsColor = rarity,
                ElSetColor = set,
                Sockets = "1/2",
            };
            d.DropLines.Add("$mod_epicloot_legendaryset");
            d.Effects.Add(new TooltipSheet.Effect { Text = "+12% fire" });
            d.Effects.Add(new TooltipSheet.Effect { Text = "Lifesteal 3%" });
            var s = new TooltipSheet.SetSection { Name = "Jarl", Equipped = 2, Full = 4 };
            s.Pieces.Add(new TooltipSheet.Piece { Name = "Helm", On = true });
            s.Pieces.Add(new TooltipSheet.Piece { Name = "Legs" });
            s.Bonuses.Add(new TooltipSheet.Bonus { Count = 4, Text = "Rage" });
            d.Sets.Add(s);

            var r = TooltipSheet.Compose(raw, d, S);
            foreach (var gone in new[] { "$mod_epicloot_itemtooltip_rarity", "$mod_epicloot_set:", "●", "$mod_epicloot_legendaryset", "#808080ff" })
                Assert.DoesNotContain(gone, r);
            AssertInOrder(r,
                "Blood axe", "$inventory_slash", "$item_fulladrenaline", "$ui_tip_magic", "+12% fire", "$ui_tip_sockets 1/2",
                "$ui_tip_set Jarl", "<b>2/4</b>", "Helm", "<color=#" + S.Dim + ">  Legs", "<color=#" + S.Dim + ">(4)  Rage", "$item_desc");
        }

        [Fact]
        public void SocketedGemEffectUnderSocketCount()
        {
            var d = new TooltipSheet.SheetData { Name = "Mail", MagicColor = "00ABFFFF", Sockets = "1/1" };
            d.Effects.Add(new TooltipSheet.Effect { Text = "+1% armor" });
            d.SocketEffects.Add(new TooltipSheet.Effect { Text = "Eitr shield 8%", Color = "FFB75EFF" });
            var r = TooltipSheet.Compose("", d, S);
            Assert.True(At(r, "$ui_tip_sockets 1/1") < At(r, "<color=#FFB75EFF>◇ Eitr shield 8%</color>"));
        }

        [Fact]
        public void VanillaSetParagraphWithoutEpicLoot()
        {
            var raw = "$d\n\n$item_armor: <color=orange>20</color>\n\n$item_seteffect (<color=orange>3</color> $item_parts):<color=orange>$se_troll</color>\n$se_sneak: +15";
            var r = TooltipSheet.Compose(raw, new TooltipSheet.SheetData { Name = "$n", Description = "$d" }, S);
            Assert.True(At(r, "$item_armor") < At(r, "$item_seteffect"));
            Assert.True(At(r, "$se_sneak: +15") < At(r, "<i>"));
        }

        [Fact]
        public void PlainKeepsMeaningfulColours()
        {
            Assert.Equal("40 (30-40)", TooltipSheet.Plain("<color=orange>40</color> <color=yellow>(30-40) </color>"));
            var food = "<color=#ff8080ff>20</color>  ($item_current:<color=yellow>25</color>)";
            Assert.Equal(food, TooltipSheet.Plain(food));
            var r = TooltipSheet.Compose("$item_movement_modifier: <color=orange>-5%</color> ($item_total:<color=yellow>+0%</color>)", new TooltipSheet.SheetData { Name = "$n" }, S);
            Assert.Contains(">-5%</color></align>", r);
            Assert.DoesNotContain("$item_total", r);
        }

        private static string RowOf(string label, string value) =>
            "<color=#" + S.Body + ">" + label + "</color><line-height=0>\n<align=right><color=#" + S.Value + ">" + value + "</color>";

        private static int Count(string text, string part) => text.Split(part).Length - 1;

        private static TooltipSheet.EffectBlock Equip(string name, string text) => new TooltipSheet.EffectBlock
        {
            Label = TooltipSheet.EffectLabel,
            Name = name,
            Printed = name + "\n" + text,
            Text = text,
        };

        [Theory]
        [InlineData("orange")]
        [InlineData("#add8e6ff")] // Epic Loot's Finish recolours every orange / yellow tag
        public void RingEffectBecomesRowsOnceInItsSection(string color)
        {
            const string se = "$se_eitrregen: <color=orange>+4%</color>\nStealth <color=orange>+5</color>\n$se_ttl: <color=orange>60</color>\n";
            var raw = ("$d\n\n<color=orange>$item_utility</color>\n$item_weight: <color=orange>0.0</color>\n\n\n<color=orange>$se_ring</color>\n" + se +
                       "\n" + TooltipSheet.SkillDamageLine("$skill_elementalmagic", 1.03f)).Replace("orange", color);
            var d = new TooltipSheet.SheetData { Name = "$n", Description = "$d" };
            d.DropExact.Add("$item_utility");
            d.Blocks.Add(Equip("$se_ring", se));
            var r = TooltipSheet.Compose(raw, d, S);

            Assert.True(At(r, "$ui_tip_effect: $se_ring") < At(r, "<i>"));
            Assert.Contains(RowOf("$se_eitrregen", "+4%"), r);
            Assert.Contains(RowOf("Stealth", "+5"), r);
            Assert.Contains(RowOf("$se_ttl", "60 $ui_stats_sec"), r);
            Assert.Contains(RowOf("$ui_tip_skill_damage", "$skill_elementalmagic +3%"), r);
            Assert.Equal(1, Count(r, "$se_ring"));
            Assert.Equal(1, Count(r, "$se_eitrregen"));
            Assert.DoesNotContain("$item_utility", r);
        }

        [Fact]
        public void UnmatchedBlockKeepsTheRawText()
        {
            var d = new TooltipSheet.SheetData { Name = "$n" };
            d.Blocks.Add(Equip("$se_x", "$se_healthregen: <color=orange>+9%</color>\n"));
            var r = TooltipSheet.Compose("$d\n\nSome mod's line\n<color=orange>$se_x</color>\n$se_healthregen: <color=orange>+2%</color>", d, S);
            Assert.Contains("Some mod's line", r);
            Assert.Contains("$se_healthregen: <color=orange>+2%</color>", r); // the stale block is not invented, the raw one stays
            Assert.DoesNotContain("$ui_tip_effect", r);
            Assert.DoesNotContain("+9%", r);
        }

        [Fact]
        public void EffectTextEqualToDescriptionShownOnce()
        {
            var d = new TooltipSheet.SheetData { Name = "$n", Description = "$d" };
            d.Blocks.Add(new TooltipSheet.EffectBlock { Label = TooltipSheet.EffectLabel, Printed = "$n\n$d\n\n", Text = "$d\n\n" });
            Assert.Equal(1, Count(TooltipSheet.Compose("$d\n\n<color=orange>$n</color>\n$d\n\n", d, S), "$d"));
        }

        [Fact]
        public void FullAdrenalineWrappedBlockAndFactsGetSections()
        {
            const string se = "$se_x_description\n\n$se_health_upfront: <color=orange>100</color>\n";
            var raw = "$d\n\n$item_maxadrenaline: <color=orange>50</color>\n$item_fulladrenaline: <color=orange>" + se + "</color>" +
                      "\n\n<color=orange>$ui_adr_title</color>\n$ui_adr_full: <color=orange>$ui_adr_reset</color>";
            var d = new TooltipSheet.SheetData { Name = "$n", Description = "$d" };
            d.Blocks.Add(new TooltipSheet.EffectBlock { Label = TooltipSheet.FullAdrenalineLabel, Printed = "$item_fulladrenaline: " + se, Text = se });
            var r = TooltipSheet.Compose(raw, d, S);
            AssertInOrder(r, "$item_maxadrenaline", "$ui_tip_full_adrenaline", "$se_x_description", "$se_health_upfront", "$ui_adr_title", "$ui_adr_full");
            Assert.DoesNotContain("$item_fulladrenaline", r);
            Assert.DoesNotContain("orange", r);
        }

        [Fact]
        public void OwnerRowsMakeTheEffectSectionAndPetItemDropsHints()
        {
            var d = new TooltipSheet.SheetData { Name = "$n", Subtitle = "$ui_tip_type_utility" };
            d.Hints.Add("[RMB] $ui_tip_equip");
            d.Effects.Add(new TooltipSheet.Effect { Text = "<color=#808080>Fire $no</color>" });
            var r = TooltipSheet.Compose("$su_collar_pet_health: <color=orange>+25%</color>\n$ui_tip_pet_item: <color=orange>$kind</color>\nUnknown line", d, S);
            Assert.True(At(r, "$kind") < At(r, "$ui_tip_effect"));
            Assert.Contains(RowOf("$su_collar_pet_health", "+25%"), r);
            Assert.Contains("Unknown line", r);
            Assert.DoesNotContain("$ui_tip_equip", r);
            Assert.DoesNotContain("$ui_tip_type_utility", r);
            Assert.DoesNotContain("#808080", r);
            Assert.Contains("<color=#" + S.Dim + ">◆</color> <color=#" + S.Dim + ">Fire $no</color>", r);
        }

        [Fact]
        public void ElUniqueLabelMovesToHeaderWithUniqueColor()
        {
            const string rarity = "#00abff";
            const string unique = "#f7c548";
            var raw = "<color=" + unique + ">$mod_epicloot_legendaryuniquelabel</color>\n$item_desc\n" +
                      "\n$item_onehanded\n$inventory_slash: <color=#add8e6ff>92</color>" +
                      "\n<color=" + rarity + ">● +12% fire\n</color>$mod_epicloot_itemtooltip_rarity: <color=" + rarity + ">Legendary</color>";
            var d = new TooltipSheet.SheetData
            {
                Name = "Mjolnir",
                NameColor = "00ABFFFF",
                Subtitle = "Legendary · Hammer",
                UniqueLabel = "$mod_epicloot_legendaryuniquelabel",
                UniqueColor = "F7C548FF",
                Description = "$item_desc",
                MagicColor = "00ABFFFF",
                ElEffectsColor = rarity,
            };
            d.DropLines.Add("$mod_epicloot_legendaryuniquelabel");
            d.Effects.Add(new TooltipSheet.Effect { Text = "+12% fire" });

            var r = TooltipSheet.Compose(raw, d, S);
            AssertInOrder(r,
                "Mjolnir", "Legendary · Hammer", "<color=#F7C548FF>$mod_epicloot_legendaryuniquelabel</color>", "mui:hdr",
                "$inventory_slash", "$ui_tip_magic", "+12% fire", "$item_desc");
            Assert.Equal(1, Count(r, "$mod_epicloot_legendaryuniquelabel"));
            Assert.DoesNotContain("<color=" + unique + ">", r);
        }

        [Fact]
        public void FoodRowsStripCurrentSuffixAndKeepFoodColours()
        {
            var raw = "$item_raspberries_description\n" +
                "\n$item_weight: <color=orange>0.1</color>" +
                "\n$item_food_health: <color=#ff8080ff>15</color>  ($item_current:<color=yellow>84</color>)" +
                "\n$item_food_stamina: <color=#ffff80ff>15</color>  ($item_current:<color=yellow>100</color>)" +
                "\n$item_food_eitr: <color=#9090ffff>45</color>  ($item_current:<color=yellow>60</color>)" +
                "\n$item_food_duration: <color=orange>10m </color>";
            var d = new TooltipSheet.SheetData { Name = "$item_raspberries", Description = "$item_raspberries_description", Weight = "0.1" };
            var r = TooltipSheet.Compose(raw, d, S);
            Assert.Contains(RowOf("$item_food_health", "<color=#ff8080ff>15</color>"), r);
            Assert.Contains(RowOf("$item_food_stamina", "<color=#ffff80ff>15</color>"), r);
            Assert.Contains(RowOf("$item_food_eitr", "<color=#9090ffff>45</color>"), r);
            Assert.DoesNotContain("$item_current", r);
        }

        [Fact]
        public void FormatValueShowsUnitAndStackTotalAndRespectsOverride()
        {
            Assert.Null(TooltipSheet.FormatValue(0, 5));
            Assert.Equal("45", TooltipSheet.FormatValue(45, 1));
            Assert.Equal("45 (225)", TooltipSheet.FormatValue(45, 5));
            Assert.Equal("45 (450)", TooltipSheet.FormatValue(45, 1, stackOverride: 10));
            Assert.Equal("45", TooltipSheet.FormatValue(45, 5, stackOverride: 1));
            var d = new TooltipSheet.SheetData { Name = "$item_diamond", Weight = "1.0", Value = TooltipSheet.FormatValue(45, 5) };
            var r = TooltipSheet.Compose("$item_value: <color=orange>45 (225 $item_total)</color>", d, S);
            Assert.Contains("$ui_tip_value 45 (225)", r);
        }

        [Fact]
        public void PatchVanillaValueUpdatesTotalForStackOverrideWithoutTouchingSheets()
        {
            const string vanilla =
                "$item_ruby_description\n" +
                "\n$item_value: <color=orange>20 (100 $item_total)</color>" +
                "\n$item_weight: <color=orange>0.1 (15.0 $item_total)</color>";

            // Storage hover: 1 chest stack of 5 (100), combined network stock of 150 (3000).
            var patched = TooltipSheet.PatchVanillaValue(vanilla, unitValue: 20, itemStack: 5, stackOverride: 150);
            Assert.Contains("$item_value: <color=orange>20 (3000 $item_total)</color>", patched);
            Assert.Contains("$item_weight: <color=orange>0.1 (15.0 $item_total)</color>", patched);

            // Preserves non-default color tags and leaves no-op / sheet / unstackable inputs unchanged.
            const string tinted = "$item_value: <color=#add8e6ff>10 (50 $item_total)</color>";
            Assert.Equal("$item_value: <color=#add8e6ff>10 (250 $item_total)</color>",
                TooltipSheet.PatchVanillaValue(tinted, unitValue: 10, itemStack: 5, stackOverride: 25));
            Assert.Equal(vanilla, TooltipSheet.PatchVanillaValue(vanilla, unitValue: 20, itemStack: 5, stackOverride: -1));
            Assert.Equal(vanilla, TooltipSheet.PatchVanillaValue(vanilla, unitValue: 20, itemStack: 5, stackOverride: 5));
            Assert.Equal(vanilla, TooltipSheet.PatchVanillaValue(vanilla, unitValue: 0, itemStack: 5, stackOverride: 150));

            var sheet = TooltipSheet.Marker + "\n$item_value: <color=orange>20 (100 $item_total)</color>";
            Assert.Equal(sheet, TooltipSheet.PatchVanillaValue(sheet, unitValue: 20, itemStack: 5, stackOverride: 150));
        }

        [Fact]
        public void SetTierStandaloneRendersFullBlockForSetlessArmor()
        {
            var d = new TooltipSheet.SheetData { Name = "$item_chest_bronze", Description = "$desc" };
            var info = new SetTierTooltipInfo
            {
                LineName = "$mt_settier_vanguard",
                WornCount = 2,
                MaxCount = 4,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "$item_helmet_bronze", Worn = true },
                    new SetTierPieceInfo { Name = "$item_chest_bronze", Worn = true },
                    new SetTierPieceInfo { Name = "$item_legs_bronze", Worn = false },
                    new SetTierPieceInfo { Name = "$item_shield_bronze", Worn = false },
                },
                Bonuses = new[]
                {
                    new SetTierBonusInfo { Threshold = 2, Text = "+10% block power", Active = true },
                    new SetTierBonusInfo { Threshold = 3, Text = "+12% physical resistance", Active = false },
                    new SetTierBonusInfo { Threshold = 4, Text = "Stamina gain on block +2", Active = false },
                },
            };

            Assert.True(TooltipSheet.AddSetTier(d, in info));
            var r = TooltipSheet.Compose("$desc\n\n$item_armor: <color=orange>12</color>", d, S);
            AssertInOrder(r,
                "$item_armor",
                "$ui_tip_set $mt_settier_vanguard", "<b>2/4</b>",
                "<color=#" + S.Body + ">  $item_helmet_bronze</color>",
                "<color=#" + S.Body + ">  $item_chest_bronze</color>",
                "<color=#" + S.Dim + ">  $item_legs_bronze</color>",
                "<color=#" + S.Dim + ">  $item_shield_bronze</color>",
                "<color=#" + S.Accent + ">(2)  +10% block power</color>",
                "<color=#" + S.Dim + ">(3)  +12% physical resistance</color>",
                "<color=#" + S.Dim + ">(4)  Stamina gain on block +2</color>",
                "$desc");
        }

        [Fact]
        public void SetTierAlongsideVanillaElSetDedupesIdenticalPiecesAndKeepsExtraPieces()
        {
            // Identical pieces: keeps both vanilla signature block and [SetTiers] block without repeating piece names.
            var same = new TooltipSheet.SheetData { Name = "$item_helmet_troll", Description = "$desc" };
            var vanilla = new TooltipSheet.SetSection { Name = "$se_troll", Equipped = 2, Full = 3 };
            vanilla.Pieces.Add(new TooltipSheet.Piece { Name = "Helmet", On = true });
            vanilla.Pieces.Add(new TooltipSheet.Piece { Name = "Tunic", On = true });
            vanilla.Pieces.Add(new TooltipSheet.Piece { Name = "Pants", On = false });
            vanilla.Bonuses.Add(new TooltipSheet.Bonus { Count = 3, Text = "Sneak +15", Active = false });
            same.Sets.Add(vanilla);

            var tierSame = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 2,
                MaxCount = 3,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "Helmet", Worn = true },
                    new SetTierPieceInfo { Name = "Tunic", Worn = true },
                    new SetTierPieceInfo { Name = "Pants", Worn = false },
                },
                Bonuses = new[]
                {
                    new SetTierBonusInfo { Threshold = 2, Text = "-8% sprint stamina", Active = true },
                    new SetTierBonusInfo { Threshold = 3, Text = "-12% noise", Active = false },
                },
            };
            Assert.True(TooltipSheet.AddSetTier(same, in tierSame));
            var rSame = TooltipSheet.Compose("$desc\n\n$item_armor: <color=orange>10</color>", same, S);
            AssertInOrder(rSame, "$ui_tip_set $se_troll", "(3)  Sneak +15", "$ui_tip_set Stealth", "(2)  -8% sprint stamina", "(3)  -12% noise");
            Assert.Equal(2, Count(rSame, "<b>2/3</b>"));
            Assert.Equal(1, Count(rSame, "  Helmet"));

            // Extra piece (e.g. cape/ring/shield -> 3/4): keeps the [SetTiers] piece list so the 4th piece is visible.
            var extra = new TooltipSheet.SheetData { Name = "$item_helmet_troll", Description = "$desc" };
            extra.Sets.Add(vanilla);
            var tierExtra = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 3,
                MaxCount = 4,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "Helmet", Worn = true },
                    new SetTierPieceInfo { Name = "Tunic", Worn = true },
                    new SetTierPieceInfo { Name = "Pants", Worn = false },
                    new SetTierPieceInfo { Name = "Cape", Worn = true },
                },
                Bonuses = new[]
                {
                    new SetTierBonusInfo { Threshold = 2, Text = "-8% sprint stamina", Active = true },
                    new SetTierBonusInfo { Threshold = 4, Text = "Backstab +3x", Active = false },
                },
            };
            Assert.True(TooltipSheet.AddSetTier(extra, in tierExtra));
            var rExtra = TooltipSheet.Compose("$desc\n\n$item_armor: <color=orange>10</color>", extra, S);
            AssertInOrder(rExtra, "$ui_tip_set $se_troll", "$ui_tip_set Stealth", "<b>3/4</b>", "  Cape", "(2)  -8% sprint stamina", "(4)  Backstab +3x");
        }

        [Fact]
        public void SetTierDedupesRawItemTokensAgainstLocalizedDisplayNames()
        {
            var map = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal)
            {
                ["$item_helmet_troll"] = "Troll leather helmet",
                ["$item_chest_troll"] = "Troll leather tunic",
                ["$item_legs_troll"] = "Troll leather pants",
                ["$item_cape_troll"] = "Troll hide cape",
            };
            string Loc(string s) => map.TryGetValue(s, out var v) ? v : s;

            // EpicLootTooltipData stores raw $item_* tokens while ISetTiersTooltip returns localized display names.
            var d1 = new TooltipSheet.SheetData { Name = "$item_helmet_troll", Description = "$desc" };
            var el = new TooltipSheet.SetSection { Name = "$se_troll", Equipped = 2, Full = 3 };
            el.Pieces.Add(new TooltipSheet.Piece { Name = "$item_helmet_troll", On = true });
            el.Pieces.Add(new TooltipSheet.Piece { Name = "$item_chest_troll", On = true });
            el.Pieces.Add(new TooltipSheet.Piece { Name = "$item_legs_troll", On = false });
            el.Bonuses.Add(new TooltipSheet.Bonus { Count = 3, Text = "Sneak +15", Active = false });
            d1.Sets.Add(el);

            var tierLocalized = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 2,
                MaxCount = 3,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "Troll leather helmet", Worn = true },
                    new SetTierPieceInfo { Name = "Troll leather tunic", Worn = true },
                    new SetTierPieceInfo { Name = "Troll leather pants", Worn = false },
                },
                Bonuses = new[] { new SetTierBonusInfo { Threshold = 2, Text = "-8% sprint stamina", Active = true } },
            };
            Assert.True(TooltipSheet.AddSetTier(d1, in tierLocalized, Loc));
            Assert.Empty(d1.Sets[1].Pieces);

            // Reverse direction: existing localized names vs raw $item_* tokens in SetTierTooltipInfo.
            var d2 = new TooltipSheet.SheetData { Name = "$item_helmet_troll", Description = "$desc" };
            var elLoc = new TooltipSheet.SetSection { Name = "$se_troll", Equipped = 2, Full = 3 };
            elLoc.Pieces.Add(new TooltipSheet.Piece { Name = "Troll leather helmet", On = true });
            elLoc.Pieces.Add(new TooltipSheet.Piece { Name = "Troll leather tunic", On = true });
            elLoc.Pieces.Add(new TooltipSheet.Piece { Name = "Troll leather pants", On = false });
            d2.Sets.Add(elLoc);

            var tierRaw = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 2,
                MaxCount = 3,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "$item_helmet_troll", Worn = true },
                    new SetTierPieceInfo { Name = "$item_chest_troll", Worn = true },
                    new SetTierPieceInfo { Name = "$item_legs_troll", Worn = false },
                },
                Bonuses = new[] { new SetTierBonusInfo { Threshold = 2, Text = "-8% sprint stamina", Active = true } },
            };
            Assert.True(TooltipSheet.AddSetTier(d2, in tierRaw, Loc));
            Assert.Empty(d2.Sets[1].Pieces);

            // Extra piece still keeps the piece list even when tokens localize to matching base pieces.
            var d3 = new TooltipSheet.SheetData { Name = "$item_helmet_troll", Description = "$desc" };
            d3.Sets.Add(el);
            var tierWithCape = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 3,
                MaxCount = 4,
                Pieces = new[]
                {
                    new SetTierPieceInfo { Name = "Troll leather helmet", Worn = true },
                    new SetTierPieceInfo { Name = "Troll leather tunic", Worn = true },
                    new SetTierPieceInfo { Name = "Troll leather pants", Worn = false },
                    new SetTierPieceInfo { Name = "Troll hide cape", Worn = true },
                },
                Bonuses = new[] { new SetTierBonusInfo { Threshold = 4, Text = "Backstab +3x", Active = false } },
            };
            Assert.True(TooltipSheet.AddSetTier(d3, in tierWithCape, Loc));
            Assert.Equal(4, d3.Sets[1].Pieces.Count);
        }

        [Fact]
        public void SetTierDoesNotHideRawVanillaSetParagraphWithoutEpicLoot()
        {
            var raw = "$d\n\n$item_armor: <color=orange>20</color>\n\n$item_seteffect (<color=orange>3</color> $item_parts):<color=orange>$se_troll</color>\n$se_sneak: +15";
            var d = new TooltipSheet.SheetData { Name = "$n", Description = "$d" };
            var info = new SetTierTooltipInfo
            {
                LineName = "Stealth",
                WornCount = 2,
                MaxCount = 4,
                Bonuses = new[] { new SetTierBonusInfo { Threshold = 2, Text = "-8% sprint stamina", Active = true } },
            };
            Assert.True(TooltipSheet.AddSetTier(d, in info));
            var r = TooltipSheet.Compose(raw, d, S);
            AssertInOrder(r, "$item_armor", "$item_seteffect", "$se_sneak: +15", "$ui_tip_set Stealth", "(2)  -8% sprint stamina", "<i>");
        }

        [Fact]
        public void EmptySetTierInfoIsIgnored()
        {
            var d = new TooltipSheet.SheetData { Name = "$n" };
            var empty = new SetTierTooltipInfo { LineName = "Empty", WornCount = 0, MaxCount = 4 };
            Assert.False(TooltipSheet.AddSetTier(d, in empty));
            Assert.Empty(d.Sets);
        }

        [Fact]
        public void TokenRules()
        {
            Assert.Equal("item_twohanded", TooltipSheet.Token("$item_twohanded"));
            Assert.Null(TooltipSheet.Token("$item_weight"));
            Assert.Null(TooltipSheet.Token("<color=orange>$item_noteleport</color>"));
            Assert.Equal("inventory_spirit", TooltipSheet.Token("$inventory_spirit: <color=orange>5</color>"));
        }

        [Fact]
        public void IconCachePreserves300DistinctIconsAndDeduplicatesKeys()
        {
            var cache = new TooltipSheet.IconCache<string>();
            var ids = new int[300];
            for (var i = 0; i < ids.Length; i++)
                ids[i] = cache.GetOrAdd(1000 + i, "icon_" + i);

            Assert.Equal(300, cache.Count);
            Assert.Equal(15, ids[15]);
            Assert.Equal(271, ids[271]);
            // Slot 271 (271 % 16 == 15) must never overwrite slot 15.
            Assert.Equal("icon_15", cache.Get(ids[15]));
            Assert.Equal("icon_271", cache.Get(ids[271]));
            for (var i = 0; i < ids.Length; i++)
                Assert.Equal("icon_" + i, cache.Get(ids[i]));

            // Duplicate keys reuse the same id without growing and refresh the stored reference.
            Assert.Equal(15, cache.GetOrAdd(1015, "icon_15_refreshed"));
            Assert.Equal(300, cache.Count);
            Assert.Equal("icon_15_refreshed", cache.Get(15));

            // Invalid inputs and out-of-range lookups fail safely.
            Assert.Equal(-1, cache.GetOrAdd(9999, null));
            Assert.Equal(300, cache.Count);
            Assert.Null(cache.Get(-1));
            Assert.Null(cache.Get(300));
        }
    }
}
