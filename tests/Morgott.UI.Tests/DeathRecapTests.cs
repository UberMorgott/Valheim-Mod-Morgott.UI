using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Morgott.Core;
using Morgott.UI.Theme;
using Morgott.UI.WorldHud;
using Xunit;

namespace Morgott.UI.Tests
{
    public class DeathRecapTests
    {
        private static Dictionary<string, string> LoadTranslations(string language)
        {
            using var stream = typeof(DeathRecapTests).Assembly.GetManifestResourceStream($"Morgott.UI.Translations.{language}.json");
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd())!;
        }

        [Theory]
        [InlineData(7.4f, 10.0f, "с", "-2.6с")]
        [InlineData(8.6f, 10.0f, "с", "-1.4с")]
        [InlineData(10.0f, 10.0f, "с", "0.0с")]
        [InlineData(9.97f, 10.0f, "с", "0.0с")]    // no "-0.0с"
        [InlineData(9.95005f, 10.0f, "s", "0.0s")] // -0.04995f rounds to 0.0 -> never "-0.0s"
        [InlineData(9.94f, 10.0f, "s", "-0.1s")]
        [InlineData(10.2f, 10.0f, "s", "0.0s")]    // future timestamp clamped <= 0.0s
        [InlineData(float.NaN, 10.0f, "s", "0.0s")]
        [InlineData(float.NegativeInfinity, 10.0f, "s", "0.0s")]
        public void RelativeTimeIsClampedAndFormattedCleanly(float hitTime, float frozenAt, string unit, string want)
        {
            Assert.True(DeathRecapMath.RelativeTime(hitTime, frozenAt) <= 0f);
            Assert.Equal(want, DeathRecapMath.FormatRelativeTime(hitTime, frozenAt, unit));
            Assert.DoesNotContain("-0.0", DeathRecapMath.FormatRelativeTime(hitTime, frozenAt, unit));
        }

        [Fact]
        public void EmptyOrNullBufferProducesZeroSummaryAndZeroRows()
        {
            var rows = new List<DeathRecapRow>();
            Assert.Equal(0, DeathRecapMath.BuildRows(null!, "s", rows));
            Assert.Empty(rows);

            var nullSummary = DeathRecapMath.BuildSummary(null!);
            Assert.Equal(DamageRecapTrigger.None, nullSummary.Trigger);
            Assert.Equal(0, nullSummary.TotalHpLoss);
            Assert.Equal(0, nullSummary.TotalMitigated);
            Assert.Equal(0, nullSummary.TotalHits);

            var buf = new DamageRecapBuffer();
            buf.Record(new DamageRecapEntry { Time = 10f, Source = "$enemy_goblin", HpLoss = 30f });
            // Not frozen yet -> HasSnapshot is false.
            Assert.Equal(0, DeathRecapMath.BuildRows(buf, "s", rows));
            Assert.Equal(DamageRecapTrigger.None, DeathRecapMath.BuildSummary(buf).Trigger);
        }

        [Fact]
        public void SummaryTotalsAndChronologicalRowsMatchMockupScenario()
        {
            var buf = new DamageRecapBuffer();
            buf.Record(new DamageRecapEntry { Time = 7.4f, Source = "$enemy_goblinbrute", SourceStars = 1, Channel = DamageChannel.Blunt, HpLoss = 38f, Blocked = 54f });
            buf.Record(new DamageRecapEntry { Time = 8.6f, Source = "$enemy_goblinshaman", Channel = DamageChannel.Fire, HpLoss = 22f, ShieldAbsorb = 40f });
            buf.Record(new DamageRecapEntry { Time = 9.3f, Source = "$mt_recap_burning", Channel = DamageChannel.Fire, HpLoss = 14f });
            buf.Record(new DamageRecapEntry { Time = 10.0f, Source = "$enemy_goblinbrute", SourceStars = 1, Channel = DamageChannel.Blunt, HpLoss = 104f, Blocked = 18f, GuardBroken = true, Lethal = true });
            buf.Freeze(DamageRecapTrigger.Downed, 10.0f);

            var sum = DeathRecapMath.BuildSummary(buf);
            Assert.Equal(DamageRecapTrigger.Downed, sum.Trigger);
            Assert.Equal(178, sum.TotalHpLoss);
            Assert.Equal(112, sum.TotalMitigated);
            Assert.Equal(4, sum.TotalHits);
            Assert.Equal("3.0", DeathRecapMath.FormatWindow(sum.WindowSeconds));

            var rows = new List<DeathRecapRow>();
            Assert.Equal(4, DeathRecapMath.BuildRows(buf, "с", rows));
            Assert.Equal("-2.6с", rows[0].TimeText);
            Assert.Equal("-1.4с", rows[1].TimeText);
            Assert.Equal("-0.7с", rows[2].TimeText);
            Assert.Equal("0.0с", rows[3].TimeText);
            Assert.False(rows[0].Lethal);
            Assert.True(rows[3].Lethal);
            Assert.Equal(1, rows[0].SourceStars);

            Assert.Equal("<color=#F2C94C><b>-38 ХП</b></color> <color=#52D1E0>(блок 54)</color>",
                DeathRecapMath.FormatDamageRich(rows[0], "ХП", "блок {0}", "щит {0}", "пробой {0}", "пробой"));
            Assert.Equal("<color=#F2C94C><b>-22 ХП</b></color> <color=#52D1E0>(щит 40)</color>",
                DeathRecapMath.FormatDamageRich(rows[1], "ХП", "блок {0}", "щит {0}", "пробой {0}", "пробой"));
            Assert.Equal("<color=#F2C94C><b>-14 ХП</b></color>",
                DeathRecapMath.FormatDamageRich(rows[2], "ХП", "блок {0}", "щит {0}", "пробой {0}", "пробой"));
            Assert.Equal("<color=#FF5C5C><b>-104 ХП</b></color> <color=#E89898>(пробой 18)</color>",
                DeathRecapMath.FormatDamageRich(rows[3], "ХП", "блок {0}", "щит {0}", "пробой {0}", "пробой"));
        }

        [Fact]
        public void FormatDamageHandlesZeroHpGuardBreakOnlyAndCombinedMitigation()
        {
            var zeroBlocked = new DeathRecapRow(0f, "0.0s", "mob", 0, DamageChannel.Slash, "$ui_recap_dmg_slash", "#E6E8EA", 0, 50, 0, false, false);
            Assert.Equal("<color=#9AA7AD><b>0 HP</b></color> <color=#52D1E0>(block 50)</color>",
                DeathRecapMath.FormatDamageRich(zeroBlocked, "HP", "block {0}", "shield {0}", "break {0}", "guard break"));

            var breakNoBlock = new DeathRecapRow(0f, "0.0s", "mob", 0, DamageChannel.Blunt, "$ui_recap_dmg_blunt", "#DCE2E6", 60, 0, 0, true, true);
            Assert.Equal("<color=#FF5C5C><b>-60 HP</b></color> <color=#E89898>(guard break)</color>",
                DeathRecapMath.FormatDamageRich(breakNoBlock, "HP", "block {0}", "shield {0}", "break {0}", "guard break"));

            var both = new DeathRecapRow(-0.5f, "-0.5s", "mob", 0, DamageChannel.Pierce, "$ui_recap_dmg_pierce", "#CADCE6", 12, 30, 20, false, false);
            Assert.Equal("<color=#F2C94C><b>-12 HP</b></color> <color=#52D1E0>(block 30, shield 20)</color>",
                DeathRecapMath.FormatDamageRich(both, "HP", "block {0}", "shield {0}", "break {0}", "guard break"));
        }

        [Fact]
        public void VisibleRangeCapsAtMaxRowsAndKeepsLethalHitAtBottom()
        {
            var buf = new DamageRecapBuffer();
            for (var i = 0; i < 15; i++)
                buf.Record(new DamageRecapEntry { Time = 10f + i * 0.1f, Source = "hit" + i, HpLoss = 10f, Lethal = i == 14 });
            buf.Freeze(DamageRecapTrigger.Death, 11.4f);

            var rows = new List<DeathRecapRow>();
            Assert.Equal(DeathRecapMath.MaxVisibleRows, DeathRecapMath.BuildRows(buf, "s", rows));
            Assert.Equal("hit5", rows[0].SourceRaw);
            Assert.Equal("hit14", rows[^1].SourceRaw);
            Assert.True(rows[^1].Lethal);

            // Edge case: lethal hit happened earlier than the tail window -> still included at bottom.
            var buf2 = new DamageRecapBuffer();
            for (var i = 0; i < 15; i++)
                buf2.Record(new DamageRecapEntry { Time = 10f + i * 0.1f, Source = "h" + i, HpLoss = 10f, Lethal = i == 3 });
            buf2.Freeze(DamageRecapTrigger.Death, 11.4f);
            Assert.Equal(4, DeathRecapMath.BuildRows(buf2, "s", rows));
            Assert.Equal("h3", rows[^1].SourceRaw);
            Assert.True(rows[^1].Lethal);
        }

        [Fact]
        public void AllDamageChannelsHaveValidTokensAndDistinctColors()
        {
            var en = LoadTranslations("English");
            var ru = LoadTranslations("Russian");
            foreach (var ch in Enum.GetValues<DamageChannel>())
            {
                var token = DeathRecapMath.ChannelToken(ch);
                Assert.StartsWith("$ui_recap_dmg_", token, StringComparison.Ordinal);
                var key = token.Substring(1);
                Assert.True(en.TryGetValue(key, out var ev) && !string.IsNullOrWhiteSpace(ev), $"EN missing {key}");
                Assert.True(ru.TryGetValue(key, out var rv) && !string.IsNullOrWhiteSpace(rv), $"RU missing {key}");
                Assert.True(HexColor.TryParse(DeathRecapMath.ChannelColorHex(ch), out _), $"Invalid hex for {ch}");
            }
        }

        [Fact]
        public void AllRecapTranslationKeysExistInEnglishAndRussian()
        {
            var en = LoadTranslations("English");
            var ru = LoadTranslations("Russian");
            string[] keys =
            {
                "ui_recap_title_downed", "ui_recap_title_death", "ui_recap_collapse",
                "ui_recap_pill_prefix", "ui_recap_hp_short",
                "ui_recap_sum_hp", "ui_recap_sum_mit", "ui_recap_sum_hits",
                "ui_recap_col_time", "ui_recap_col_source", "ui_recap_col_type", "ui_recap_col_damage",
                "ui_recap_sec", "ui_recap_unknown",
                "ui_recap_note_block", "ui_recap_note_shield", "ui_recap_note_break", "ui_recap_note_break_only",
                "ui_recap_footer", "ui_recap_footer_nokey",
                "ui_recap_dmg_untyped", "ui_recap_dmg_blunt", "ui_recap_dmg_slash", "ui_recap_dmg_pierce",
                "ui_recap_dmg_fire", "ui_recap_dmg_frost", "ui_recap_dmg_lightning", "ui_recap_dmg_poison", "ui_recap_dmg_spirit",
            };
            foreach (var k in keys)
            {
                Assert.True(en.TryGetValue(k, out var ev) && !string.IsNullOrWhiteSpace(ev), $"English.json missing {k}");
                Assert.True(ru.TryGetValue(k, out var rv) && !string.IsNullOrWhiteSpace(rv), $"Russian.json missing {k}");
                Assert.Equal(ev.Contains("{0}"), rv.Contains("{0}"));
            }
        }

        [Fact]
        public void CollapseStateResetsOnNewSnapshotAndPreservesUserChoiceOnDownedToDeath()
        {
            // Fresh Downed snapshot uses StartCollapsed.
            Assert.False(DeathRecapMath.ResolveCollapsed(true, DamageRecapTrigger.None, DamageRecapTrigger.Downed, startCollapsed: false));
            Assert.True(DeathRecapMath.ResolveCollapsed(false, DamageRecapTrigger.None, DamageRecapTrigger.Downed, startCollapsed: true));

            // User collapsed during Downed -> bleeds out to Death -> keeps collapsed!
            Assert.True(DeathRecapMath.ResolveCollapsed(true, DamageRecapTrigger.Downed, DamageRecapTrigger.Death, startCollapsed: false));
            // User expanded during Downed -> bleeds out to Death -> keeps expanded!
            Assert.False(DeathRecapMath.ResolveCollapsed(false, DamageRecapTrigger.Downed, DamageRecapTrigger.Death, startCollapsed: true));

            // Direct Death without Downed resets to StartCollapsed.
            Assert.True(DeathRecapMath.ResolveCollapsed(false, DamageRecapTrigger.None, DamageRecapTrigger.Death, startCollapsed: true));
        }

        [Theory]
        [InlineData(false, true, true, true, true, false, false, false)]  // config disabled
        [InlineData(true, false, true, false, false, false, true, false)] // no Hud (main menu)
        [InlineData(true, true, false, true, true, false, true, false)]   // no snapshot
        [InlineData(true, true, true, true, false, false, true, false)]   // alive & not downed failsafe -> hide!
        [InlineData(true, true, true, true, false, true, false, true)]    // downed -> show
        [InlineData(true, true, true, true, true, false, false, true)]    // dead -> show
        [InlineData(true, true, true, false, false, false, true, true)]   // mid-respawn loading screen after death -> keep showing
        [InlineData(true, true, true, false, false, false, false, false)] // portal transition while not previously shown -> stay hidden
        public void VisibilityRulesAndAliveFailsafe(bool enabled, bool hasHud, bool hasSnap, bool hasPlayer, bool dead, bool downed, bool wasVisible, bool want) =>
            Assert.Equal(want, DeathRecapMath.ShouldShow(enabled, hasHud, hasSnap, hasPlayer, dead, downed, wasVisible));

        [Theory]
        [InlineData(0, 0, 2)]
        [InlineData(0, 5, 2)]
        [InlineData(0, 2, 1)]
        [InlineData(10, 10, 12)]
        public void SortingOrderStaysAboveHudAndBelowHigherMenu(int hudOrder, int menuOrder, int want) =>
            Assert.Equal(want, DeathRecapMath.ComputeSortingOrder(hudOrder, menuOrder));

        [Theory]
        [InlineData("H", "H")]
        [InlineData("Alpha5", "5")]
        [InlineData("Keypad3", "Num3")]
        [InlineData("None", "")]
        [InlineData("", "")]
        public void KeyLabelFormatting(string keyName, string want) =>
            Assert.Equal(want, DeathRecapMath.FormatKeyLabel(keyName));

        [Theory]
        [InlineData(false, DamageRecapTrigger.Death, false, false, false)]  // hidden -> never unlock
        [InlineData(true, DamageRecapTrigger.None, true, false, false)]     // no trigger -> never unlock
        [InlineData(true, DamageRecapTrigger.Death, false, true, false)]    // pause menu open -> menu owns cursor
        [InlineData(true, DamageRecapTrigger.Death, false, false, true)]    // death screen -> always unlock
        [InlineData(true, DamageRecapTrigger.Downed, false, false, false)]  // downed without Alt -> keep SpiritCamera look
        [InlineData(true, DamageRecapTrigger.Downed, true, false, true)]    // downed with Alt held -> unlock for LMB click
        [InlineData(true, DamageRecapTrigger.Downed, true, true, false)]    // downed + pause menu -> menu owns cursor
        public void CursorUnlockPreservesSpiritCameraAndEnablesDeathAndAltClicks(bool visible, DamageRecapTrigger trigger, bool altHeld, bool menuOpen, bool want) =>
            Assert.Equal(want, DeathRecapMath.ShouldUnlockCursor(visible, trigger, altHeld, menuOpen));

        [Fact]
        public void FooterHintFormatsKeyAndNoneCleanly()
        {
            var ru = LoadTranslations("Russian");
            var en = LoadTranslations("English");

            var ruWithKey = DeathRecapMath.FormatFooterHint("H", ru["ui_recap_footer"], ru["ui_recap_footer_nokey"]);
            Assert.Contains("[H] / Alt+ЛКМ", ruWithKey);

            var ruNoKey = DeathRecapMath.FormatFooterHint("None", ru["ui_recap_footer"], ru["ui_recap_footer_nokey"]);
            Assert.Contains("Alt + ЛКМ", ruNoKey);
            Assert.DoesNotContain("None", ruNoKey);

            var enWithKey = DeathRecapMath.FormatFooterHint("H", en["ui_recap_footer"], en["ui_recap_footer_nokey"]);
            Assert.Contains("[H] / Alt+LMB", enWithKey);

            var enNoKey = DeathRecapMath.FormatFooterHint("None", en["ui_recap_footer"], en["ui_recap_footer_nokey"]);
            Assert.Contains("Alt + LMB", enNoKey);
            Assert.DoesNotContain("None", enNoKey);
        }

        [Fact]
        public void StarsAndExpandedHeightScaleMonotonically()
        {
            Assert.Equal(0, DeathRecapMath.StarIconCount(0));
            Assert.Equal(2, DeathRecapMath.StarIconCount(2));
            Assert.Equal(3, DeathRecapMath.StarIconCount(3));
            Assert.Equal(1, DeathRecapMath.StarIconCount(5));
            Assert.Null(DeathRecapMath.StarOverflowLabel(3));
            Assert.Equal("×5", DeathRecapMath.StarOverflowLabel(5));

            Assert.True(DeathRecapMath.ComputeExpandedHeight(4) > DeathRecapMath.ComputeExpandedHeight(1));
            Assert.Equal(DeathRecapMath.ComputeExpandedHeight(10), DeathRecapMath.ComputeExpandedHeight(20));
        }
    }
}
