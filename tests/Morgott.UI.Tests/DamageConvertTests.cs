using System.Text;
using Morgott.Core;
using Morgott.UI.InfoScreens;
using Xunit;

namespace Morgott.UI.Tests
{
    public class DamageConvertTests
    {
        private static readonly DamageConversion.Source Avatar = new DamageConversion.Source
        {
            Name = "$mod_epicloot_me_avataroffire_name",
            From = DamageConversion.AllTypes,
            To = DamageConversion.Fire,
            Share = 1f,
            Bonus = 0.2f,
        };

        // Bone spear from the report: 54 pierce + 1 fire.
        private static HitData.DamageTypes Spear() => new HitData.DamageTypes { m_pierce = 54f, m_fire = 1f, m_chop = 3f };

        [Fact]
        public void Full_fire_conversion_leaves_no_pierce()
        {
            var d = DamageConvert.Apply(Spear(), new[] { Avatar });
            Assert.Equal(0f, d.m_pierce);
            Assert.Equal(55f * 1.2f, d.m_fire, 3);
            Assert.Equal(3f, d.m_chop); // tool damage never converts
        }

        [Fact]
        public void No_source_is_unchanged()
        {
            var d = DamageConvert.Apply(Spear(), new DamageConversion.Source[0]);
            Assert.Equal(54f, d.m_pierce);
            Assert.Equal(1f, d.m_fire);
        }

        [Fact]
        public void Row_names_moved_types_and_shares()
        {
            Assert.Equal("$inventory_pierce → $inventory_fire 100% +20%", DamageConvert.Describe(DamageConvert.Parts(Spear()), Avatar, w => w, false));
            var partial = new DamageConversion.Source { From = DamageConversion.Physical, To = DamageConversion.Lightning, Share = 0.255f };
            Assert.Equal("$inventory_pierce → $inventory_lightning 25,5%", DamageConvert.Describe(DamageConvert.Parts(Spear()), partial, w => w, true));
            Assert.Null(DamageConvert.Describe(DamageConvert.Parts(new HitData.DamageTypes { m_fire = 5f }), Avatar, w => w, false));
        }

        [Fact]
        public void Tooltip_row_goes_after_the_damage_rows_once()
        {
            const string tip = "$desc\n$inventory_pierce: <color=orange>54</color>\n$inventory_fire: <color=orange>1</color>\n$item_staminause: <color=orange>8</color>";
            var once = DamageConvert.TooltipRows(tip, Spear(), new[] { Avatar }, false);
            Assert.Contains("$inventory_fire: <color=orange>1</color>\n$ui_tip_conversion: <color=orange>$inventory_pierce → $inventory_fire 100% +20%</color>\n$item_staminause", once);
            Assert.Equal(once, DamageConvert.TooltipRows(once, Spear(), new[] { Avatar }, false));
            Assert.Equal(tip, DamageConvert.TooltipRows(tip, Spear(), new DamageConversion.Source[0], false));
        }

        [Fact]
        public void Combat_damage_excludes_chop_and_pickaxe()
        {
            var axe = new HitData.DamageTypes { m_slash = 60f, m_chop = 96.2f, m_pickaxe = 25f, m_fire = 15f };
            var combat = DamageConvert.CombatOnly(axe);
            Assert.Equal(0f, combat.m_chop);
            Assert.Equal(0f, combat.m_pickaxe);
            Assert.Equal(75f, DamageConvert.CombatTotal(axe), 3);
            Assert.Equal(60f, DamageConvert.CombatType(combat, 1), 3);
            Assert.Equal(15f, DamageConvert.CombatType(combat, 3), 3);

            // Shares exclude chop/pickaxe and compute percentages against combat total only (60/75 = 80%, 15/75 = 20%).
            var bd = new StatBreakdown();
            bd.Clear("Damage");
            DamageConvert.AddCombatShares(bd, combat, w => w);
            Assert.Equal(2, bd.Count);
            Assert.Equal(0.8f, bd[0].Value2, 3);
            Assert.Equal(0.2f, bd[1].Value2, 3);
            var sb = new StringBuilder();
            bd.Render(sb, false, "00FF00", "FF0000", "AAAAAA");
            var text = sb.ToString();
            Assert.Contains("$inventory_slash:  60  <color=#AAAAAA>80%</color>", text);
            Assert.Contains("$inventory_fire:  15  <color=#AAAAAA>20%</color>", text);
            Assert.DoesNotContain("chop", text);
            Assert.DoesNotContain("pickaxe", text);

            // Per-hit, primary mean hit, secondary attack, and DPS all exclude chop/pickaxe.
            var empty = new DamageConversion.Source[0];
            StatsMath.SkillRange(0.5f, out var min, out var max);
            Assert.Equal(75f * min, DamageConvert.CombatTotal(combat) * min, 3);
            Assert.Equal(75f * max, DamageConvert.CombatTotal(combat) * max, 3);
            var mean = DamageConvert.CombatMeanHit(axe, empty, 0.5f);
            Assert.Equal(75f * 0.7f, mean, 3);
            var secondary = DamageConvert.CombatMeanHit(axe, empty, 0.5f, 1.5f);
            Assert.Equal(75f * 0.7f * 1.5f, secondary, 3);
            Assert.Equal(75f * 0.7f / 1.2f, mean / 1.2f, 3);
            Assert.Equal(75f * 1.2f * 0.7f, DamageConvert.CombatMeanHit(axe, new[] { Avatar }, 0.5f), 3);
        }

        [Fact]
        public void Pure_tool_produces_zero_combat_damage_without_nan()
        {
            var tool = new HitData.DamageTypes { m_chop = 45f, m_pickaxe = 30f };
            Assert.Equal(0f, DamageConvert.CombatTotal(tool));
            var mean = DamageConvert.CombatMeanHit(tool, new DamageConversion.Source[0], 0.5f);
            var secondary = DamageConvert.CombatMeanHit(tool, new DamageConversion.Source[0], 0.5f, 2f);
            Assert.Equal(0f, mean);
            Assert.Equal(0f, secondary);
            Assert.False(float.IsNaN(mean));

            var bd = new StatBreakdown();
            bd.Clear("Damage");
            DamageConvert.AddCombatShares(bd, DamageConvert.CombatOnly(tool), w => w);
            Assert.Equal(0, bd.Count);
            bd.Base("Weapon", DamageConvert.CombatTotal(tool));
            StatsMath.SkillRange(0.5f, out var min, out var max);
            bd.MulRange("Skill", null, min, max);
            bd.ResultRange("Per hit", 0f * min, 0f * max);
            var sb = new StringBuilder();
            bd.Render(sb, false, "00FF00", "FF0000", "AAAAAA");
            var text = sb.ToString();
            Assert.DoesNotContain("NaN", text);
            Assert.DoesNotContain("Infinity", text);
            Assert.Contains("Weapon:  0", text);
            Assert.Contains("<b>Per hit:  0</b>", text);
        }

        [Fact]
        public void NonPlayer_damage_is_preserved_in_combat_totals_and_dps()
        {
            var d = new HitData.DamageTypes { m_slash = 50f, m_nonPlayer = 30f, m_chop = 40f, m_pickaxe = 20f };
            var combat = DamageConvert.CombatOnly(d);
            Assert.Equal(0f, combat.m_chop);
            Assert.Equal(0f, combat.m_pickaxe);
            Assert.Equal(30f, combat.m_nonPlayer, 3);
            Assert.Equal(80f, DamageConvert.CombatTotal(d), 3);

            var empty = new DamageConversion.Source[0];
            var mean = DamageConvert.CombatMeanHit(d, empty, 0.5f);
            Assert.Equal(80f * 0.7f, mean, 3);
            Assert.Equal(80f * 0.7f / 1.2f, mean / 1.2f, 3);
            // Conversion moves slash -> fire (+20%) while keeping m_nonPlayer intact.
            Assert.Equal((50f * 1.2f + 30f) * 0.7f, DamageConvert.CombatMeanHit(d, new[] { Avatar }, 0.5f), 3);
        }

        [Fact]
        public void WeaponStages_increase_equally_uses_full_damage_without_residual_drift()
        {
            // Real Valheim IncreaseEqually(10, true) on 20 pierce + 80 pickaxe distributes
            // proportionally (+2 pierce, +8 pickaxe), so the combat delta is +2, never +10.
            var baseDmg = new HitData.DamageTypes { m_pierce = 20f, m_pickaxe = 80f };
            var perLevel = new HitData.DamageTypes { m_pierce = 5f, m_pickaxe = 20f };

            DamageConvert.WeaponStages(baseDmg, perLevel, 1, 10f, out var b1, out var q1, out var w1);
            Assert.Equal(20f, b1, 3);
            Assert.Equal(0f, q1, 3);
            Assert.Equal(2f, w1, 3);

            // Compare against real Valheim ItemData.GetDamage math at quality 3 + world bonus 10 -> zero residual.
            var real = baseDmg;
            real.Add(perLevel, 2);
            real.IncreaseEqually(10f, true);
            DamageConvert.WeaponStages(baseDmg, perLevel, 3, 10f, out var b3, out var q3, out var w3);
            Assert.Equal(20f, b3, 3);
            Assert.Equal(10f, q3, 3);
            Assert.Equal(2f, w3, 3); // 30 pierce / (30 + 120) * 10 = +2
            Assert.Equal(DamageConvert.CombatTotal(real), b3 + q3 + w3, 4);
        }

        [Fact]
        public void WeaponStages_negative_world_bonus_attributes_to_world_step_without_residual()
        {
            // Negative world bonus (e.g. test ngplayerdamage -10) on 20 pierce + 80 pickaxe -> -2 combat delta, zero residual.
            var baseDmg = new HitData.DamageTypes { m_pierce = 20f, m_pickaxe = 80f };
            var perLevel = new HitData.DamageTypes();

            var real = baseDmg;
            real.IncreaseEqually(-10f, true);
            DamageConvert.WeaponStages(baseDmg, perLevel, 1, -10f, out var b, out var q, out var w);
            Assert.Equal(20f, b, 3);
            Assert.Equal(0f, q, 3);
            Assert.Equal(-2f, w, 3);
            Assert.Equal(DamageConvert.CombatTotal(real), b + q + w, 4);
        }

        [Fact]
        public void Post_modifier_filtering_preserves_aura_bonus_from_full_attack()
        {
            // Axe: 60 slash + 50 chop (full total = 110). An aura like Morgott.Power Anger runs in SEMan.ModifyAttack
            // on the full hit and adds +20% of GetTotalDamage() as fire (+22 fire), before chop is excluded from combat.
            var full = new HitData.DamageTypes { m_slash = 60f, m_chop = 50f };
            var hit = new HitData { m_damage = full };
            hit.m_damage.m_fire += hit.m_damage.GetTotalDamage() * 0.2f; // +22 fire from full 110

            var combat = DamageConvert.CombatOnly(hit.m_damage);
            Assert.Equal(0f, combat.m_chop);
            Assert.Equal(60f, combat.m_slash, 3);
            Assert.Equal(22f, combat.m_fire, 3);
            Assert.Equal(82f, DamageConvert.CombatTotal(hit.m_damage), 3);

            var empty = new DamageConversion.Source[0];
            Assert.Equal(82f * 0.7f, DamageConvert.CombatMeanHit(hit.m_damage, empty, 0.5f), 3);
            Assert.Equal(82f * 0.7f * 1.5f, DamageConvert.CombatMeanHit(hit.m_damage, empty, 0.5f, 1.5f), 3);
        }
    }
}
