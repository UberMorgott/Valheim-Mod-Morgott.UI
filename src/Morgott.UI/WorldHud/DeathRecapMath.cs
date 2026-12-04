using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Morgott.Core;

namespace Morgott.UI.WorldHud
{
    public readonly struct DeathRecapSummary
    {
        public readonly DamageRecapTrigger Trigger;
        public readonly int TotalHpLoss;
        public readonly int TotalMitigated;
        public readonly int TotalHits;
        public readonly float WindowSeconds;

        public DeathRecapSummary(DamageRecapTrigger trigger, int totalHpLoss, int totalMitigated, int totalHits, float windowSeconds)
        {
            Trigger = trigger;
            TotalHpLoss = totalHpLoss;
            TotalMitigated = totalMitigated;
            TotalHits = totalHits;
            WindowSeconds = windowSeconds;
        }
    }

    public readonly struct DeathRecapRow
    {
        public readonly float RelativeSeconds;
        public readonly string TimeText;
        public readonly string SourceRaw;
        public readonly int SourceStars;
        public readonly DamageChannel Channel;
        public readonly string ChannelToken;
        public readonly string ChannelColorHex;
        public readonly int HpLoss;
        public readonly int Blocked;
        public readonly int ShieldAbsorb;
        public readonly bool GuardBroken;
        public readonly bool Lethal;

        public DeathRecapRow(
            float relativeSeconds,
            string timeText,
            string sourceRaw,
            int sourceStars,
            DamageChannel channel,
            string channelToken,
            string channelColorHex,
            int hpLoss,
            int blocked,
            int shieldAbsorb,
            bool guardBroken,
            bool lethal)
        {
            RelativeSeconds = relativeSeconds;
            TimeText = timeText;
            SourceRaw = sourceRaw;
            SourceStars = sourceStars;
            Channel = channel;
            ChannelToken = channelToken;
            ChannelColorHex = channelColorHex;
            HpLoss = hpLoss;
            Blocked = blocked;
            ShieldAbsorb = shieldAbsorb;
            GuardBroken = guardBroken;
            Lethal = lethal;
        }
    }

    // Pure formatting, row selection, color mapping, and lifecycle rules for DeathRecapHud (Unity-free, unit-tested).
    public static class DeathRecapMath
    {
        public const int MaxVisibleRows = 10;
        public const float ExpandedWidth = 472f;
        public const float CollapsedMinWidth = 252f;
        public const float CollapsedMaxWidth = 324f;
        public const float CollapsedHeight = 44f;
        public const float RowHeight = 26f;
        public const float RowGap = 2f;

        public const string ColorHpNormalHex = "#F2C94C";
        public const string ColorHpLethalHex = "#FF5C5C";
        public const string ColorHpZeroHex = "#9AA7AD";
        public const string ColorMitigatedHex = "#52D1E0";
        public const string ColorGuardBreakHex = "#E89898";

        public static float RelativeTime(float hitTime, float frozenAt)
        {
            if (float.IsNaN(hitTime) || float.IsNaN(frozenAt) || float.IsInfinity(hitTime) || float.IsInfinity(frozenAt))
                return 0f;
            var diff = (double)frozenAt - hitTime;
            if (diff <= 0.0) return 0f;
            var tenths = (long)Math.Round(diff * 10.0, MidpointRounding.AwayFromZero);
            if (tenths <= 0) return 0f;
            return -(tenths / 10f);
        }

        public static string FormatRelativeTime(float hitTime, float frozenAt, string secUnit)
        {
            var unit = secUnit ?? "s";
            if (float.IsNaN(hitTime) || float.IsNaN(frozenAt) || float.IsInfinity(hitTime) || float.IsInfinity(frozenAt))
                return "0.0" + unit;
            var diff = (double)frozenAt - hitTime;
            if (diff <= 0.0) return "0.0" + unit;
            var tenths = (long)Math.Round(diff * 10.0, MidpointRounding.AwayFromZero);
            if (tenths <= 0) return "0.0" + unit;
            return "-" + (tenths / 10).ToString(CultureInfo.InvariantCulture) + "." + (tenths % 10).ToString(CultureInfo.InvariantCulture) + unit;
        }

        public static string FormatWindow(float windowSeconds)
        {
            var w = windowSeconds > 0f ? windowSeconds : DamageRecapBuffer.WindowSeconds;
            return w.ToString("0.0", CultureInfo.InvariantCulture);
        }

        public static int RoundNonNegative(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f) return 0;
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        public static string ChannelToken(DamageChannel channel)
        {
            switch (channel)
            {
                case DamageChannel.Blunt: return "$ui_recap_dmg_blunt";
                case DamageChannel.Slash: return "$ui_recap_dmg_slash";
                case DamageChannel.Pierce: return "$ui_recap_dmg_pierce";
                case DamageChannel.Fire: return "$ui_recap_dmg_fire";
                case DamageChannel.Frost: return "$ui_recap_dmg_frost";
                case DamageChannel.Lightning: return "$ui_recap_dmg_lightning";
                case DamageChannel.Poison: return "$ui_recap_dmg_poison";
                case DamageChannel.Spirit: return "$ui_recap_dmg_spirit";
                default: return "$ui_recap_dmg_untyped";
            }
        }

        public static string ChannelColorHex(DamageChannel channel)
        {
            switch (channel)
            {
                case DamageChannel.Blunt: return "#DCE2E6";
                case DamageChannel.Slash: return "#E6E8EA";
                case DamageChannel.Pierce: return "#CADCE6";
                case DamageChannel.Fire: return "#FF943D";
                case DamageChannel.Frost: return "#7AD4FF";
                case DamageChannel.Lightning: return "#FFE066";
                case DamageChannel.Poison: return "#7ED957";
                case DamageChannel.Spirit: return "#C9A8FF";
                default: return "#D9E0E4";
            }
        }

        public static DeathRecapSummary BuildSummary(DamageRecapBuffer buffer)
        {
            if (buffer == null || !buffer.HasSnapshot)
                return new DeathRecapSummary(DamageRecapTrigger.None, 0, 0, 0, DamageRecapBuffer.WindowSeconds);
            return new DeathRecapSummary(
                buffer.Trigger,
                RoundNonNegative(buffer.TotalHpLoss),
                RoundNonNegative(buffer.TotalMitigated),
                buffer.SnapshotCount,
                DamageRecapBuffer.WindowSeconds);
        }

        // Selects up to maxRows chronological hits, keeping the lethal blow visible (at the bottom when it is the final blow).
        public static void SelectVisibleRange(DamageRecapBuffer buffer, int maxRows, out int start, out int count)
        {
            start = 0;
            count = 0;
            if (buffer == null || !buffer.HasSnapshot || maxRows <= 0) return;
            var total = buffer.SnapshotCount;
            if (total <= maxRows)
            {
                count = total;
                return;
            }
            var lethalIndex = -1;
            for (var i = total - 1; i >= 0; i--)
            {
                if (buffer.GetSnapshot(i).Lethal)
                {
                    lethalIndex = i;
                    break;
                }
            }
            if (lethalIndex >= 0 && lethalIndex < total - maxRows)
            {
                var end = lethalIndex + 1;
                start = Math.Max(0, end - maxRows);
                count = end - start;
            }
            else
            {
                start = total - maxRows;
                count = maxRows;
            }
        }

        public static int BuildRows(DamageRecapBuffer buffer, string secUnit, List<DeathRecapRow> into, int maxRows = MaxVisibleRows)
        {
            if (into == null) throw new ArgumentNullException(nameof(into));
            into.Clear();
            SelectVisibleRange(buffer, maxRows, out var start, out var count);
            if (count == 0) return 0;
            var frozenAt = buffer.FrozenAt;
            for (var i = 0; i < count; i++)
            {
                var e = buffer.GetSnapshot(start + i);
                var rel = RelativeTime(e.Time, frozenAt);
                into.Add(new DeathRecapRow(
                    rel,
                    FormatRelativeTime(e.Time, frozenAt, secUnit),
                    e.Source ?? "",
                    Math.Max(0, e.SourceStars),
                    e.Channel,
                    ChannelToken(e.Channel),
                    ChannelColorHex(e.Channel),
                    RoundNonNegative(e.HpLoss),
                    RoundNonNegative(e.Blocked),
                    RoundNonNegative(e.ShieldAbsorb),
                    e.GuardBroken,
                    e.Lethal));
            }
            return count;
        }

        public static string FormatDamageRich(
            in DeathRecapRow row,
            string hpShort,
            string blockFmt,
            string shieldFmt,
            string breakFmt,
            string breakOnly)
        {
            var sb = new StringBuilder(64);
            var hpColor = row.Lethal ? ColorHpLethalHex : row.HpLoss > 0 ? ColorHpNormalHex : ColorHpZeroHex;
            sb.Append("<color=").Append(hpColor).Append("><b>");
            if (row.HpLoss > 0) sb.Append('-');
            sb.Append(row.HpLoss.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(hpShort ?? "HP");
            sb.Append("</b></color>");

            var hasBlock = row.Blocked > 0;
            var hasShield = row.ShieldAbsorb > 0;
            var hasBreak = row.GuardBroken;
            if (!hasBlock && !hasShield && !hasBreak) return sb.ToString();

            var noteColor = hasBreak ? ColorGuardBreakHex : ColorMitigatedHex;
            sb.Append(" <color=").Append(noteColor).Append(">(");
            var first = true;
            if (hasBreak)
            {
                if (hasBlock) sb.Append(Format1(breakFmt, row.Blocked));
                else sb.Append(breakOnly ?? "guard break");
                first = false;
            }
            else if (hasBlock)
            {
                sb.Append(Format1(blockFmt, row.Blocked));
                first = false;
            }
            if (hasShield)
            {
                if (!first) sb.Append(", ");
                sb.Append(Format1(shieldFmt, row.ShieldAbsorb));
            }
            sb.Append(")</color>");
            return sb.ToString();
        }

        private static string Format1(string fmt, int val)
        {
            var s = val.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(fmt)) return s;
            return fmt.Replace("{0}", s);
        }

        public static int StarIconCount(int stars) => stars <= 0 ? 0 : stars > 3 ? 1 : stars;

        public static string StarOverflowLabel(int stars) => stars > 3 ? "×" + stars.ToString(CultureInfo.InvariantCulture) : null;

        // Resets collapsed state to StartCollapsed only on a fresh snapshot (None -> Downed/Death); preserves user toggle on Downed -> Death.
        public static bool ResolveCollapsed(bool currentCollapsed, DamageRecapTrigger prevTrigger, DamageRecapTrigger nextTrigger, bool startCollapsed)
        {
            if (prevTrigger == DamageRecapTrigger.None && nextTrigger != DamageRecapTrigger.None)
                return startCollapsed;
            return currentCollapsed;
        }

        public static bool ShouldShow(bool enabled, bool hasHud, bool hasSnapshot, bool playerExists, bool playerDead, bool playerDowned, bool wasVisible = false)
        {
            if (!enabled || !hasHud || !hasSnapshot) return false;
            if (!playerExists) return wasVisible;
            if (!playerDead && !playerDowned) return false;
            return true;
        }

        // Unlocks the cursor for direct LMB clicks on the recap panel: always on Death screen (not in Pause Menu),
        // or while holding Alt during Downed so SpiritCamera free mouse look stays untouched otherwise.
        public static bool ShouldUnlockCursor(bool visible, DamageRecapTrigger trigger, bool altHeld, bool menuOpen)
        {
            if (!visible || menuOpen) return false;
            if (trigger == DamageRecapTrigger.Death) return true;
            if (trigger == DamageRecapTrigger.Downed) return altHeld;
            return false;
        }

        public static string FormatFooterHint(string keyName, string withKeyFmt, string noKeyFmt)
        {
            var key = FormatKeyLabel(keyName);
            if (key.Length == 0) return noKeyFmt ?? "";
            return string.IsNullOrEmpty(withKeyFmt) ? key : withKeyFmt.Replace("{0}", key);
        }

        // Above Hud / UpdateBlackScreen (hudOrder), below Pause Menu if it sits on a higher canvas, and below ModalLayer (+5) / TopOverlay (+10).
        public static int ComputeSortingOrder(int hudOrder, int menuOrder)
        {
            var target = hudOrder + 2;
            if (menuOrder > hudOrder + 1 && target >= menuOrder)
                target = menuOrder - 1;
            return target;
        }

        public static string FormatKeyLabel(string keyName)
        {
            if (string.IsNullOrEmpty(keyName) || string.Equals(keyName, "None", StringComparison.OrdinalIgnoreCase))
                return "";
            if (keyName.StartsWith("Alpha", StringComparison.Ordinal) && keyName.Length == 6 && char.IsDigit(keyName[5]))
                return keyName.Substring(5, 1);
            if (keyName.StartsWith("Keypad", StringComparison.Ordinal) && keyName.Length > 6)
                return "Num" + keyName.Remove(0, 6);
            return keyName;
        }

        public static float ComputeExpandedHeight(int rowCount)
        {
            var rows = Math.Max(0, Math.Min(rowCount, MaxVisibleRows));
            var rowsH = rows > 0 ? rows * RowHeight + (rows - 1) * RowGap : 0f;
            // topPad(14) + header(30) + gap(8) + div(1) + gap(8) + summary(22) + gap(8) + div(1) + gap(6) + colHdr(18) + gap(4) + rows + gap(10) + footer(18) + bottomPad(12)
            return 160f + rowsH;
        }
    }
}
