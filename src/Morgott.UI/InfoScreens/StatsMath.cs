using System;
using System.Globalization;
using System.Text;
using Morgott.UI.InventoryScreen;

namespace Morgott.UI.InfoScreens
{
    // Pure maths of the character stats window (stats-full-b, 4x2 card grid): the design frame (1920x1080 mockup px)
    // mapped onto the canvas, card / row stacking, regeneration per SECOND (vanilla Player.UpdateFood /
    // UpdateStats formulas, cited per method), value formatting into a reused StringBuilder (no allocation).
    // Unit-tested on net8 (no Unity types).
    public static class StatsMath
    {
        public const float DesignW = 1920f, DesignH = 1080f;

        // Player.UpdateFood (Player.cs:2449-2466): every 10 s the summed food m_foodRegen x SEMan.ModifyHealthRegen
        // heals at once.
        public const float FoodTick = 10f;

        // Uniform scale of the design frame on a canvas of w x h units (the whole mockup fits, centred).
        public static float FitScale(float w, float h) => w > 0f && h > 0f ? Math.Min(w / DesignW, h / DesignH) : 0f;

        // A design rect (mockup px) on the canvas: frame centred, scale s.
        public static Box Map(float canvasW, float canvasH, float s, float x, float y, float w, float h)
        {
            var ox = (canvasW - DesignW * s) / 2f;
            var oy = (canvasH - DesignH * s) / 2f;
            return new Box(ox + x * s, oy + y * s, w * s, h * s);
        }

        // Card (col, row) of the grid: first card at (x0, y0), w x h, pitch px / py (design px).
        public static Box Card(int col, int row, float x0, float y0, float w, float h, float px, float py) =>
            new Box(x0 + col * px, y0 + row * py, w, h);

        // Health regeneration per second: sum of the eaten foods' m_foodRegen x the status-effect multiplier, paid once
        // per FoodTick (Player.cs:2457-2465).
        public static float HealthRegen(float foodRegenSum, float multiplier) =>
            foodRegenSum > 0f ? foodRegenSum * multiplier / FoodTick : 0f;

        // One food's healing in hp per second (its m_foodRegen is paid once per FoodTick).
        public static float FoodRegenPerSecond(float foodRegen) => foodRegen / FoodTick;

        // Vanilla item tooltip food line (ItemDrop.cs:1084, AppendFormat in the current culture) states m_foodRegen as
        // "hp/tick"; rewritten in place as hp per second (`perSecond` = the "/s" word or its $token). No line = unchanged.
        public static string FoodTooltipPerSecond(string tooltip, float foodRegen, bool comma, string perSecond)
        {
            if (string.IsNullOrEmpty(tooltip) || foodRegen <= 0f) return tooltip;
            var tick = "<color=orange>" + foodRegen.ToString(CultureInfo.CurrentCulture) + " hp/tick</color>";
            var i = tooltip.IndexOf(tick, StringComparison.Ordinal);
            if (i < 0) return tooltip;
            var sb = new StringBuilder(tooltip.Length + 16).Append(tooltip, 0, i).Append("<color=orange>");
            AppendFactor(sb, FoodRegenPerSecond(foodRegen), comma).Append(" hp").Append(perSecond).Append("</color>");
            return sb.Append(tooltip, i + tick.Length, tooltip.Length - i - tick.Length).ToString();
        }

        // Seconds to the next food heal (m_foodRegenTimer counts up to FoodTick, Player.cs:2450-2455).
        public static float HealthTickIn(float timer) => Math.Max(0f, FoodTick - Math.Max(0f, timer));

        // Stamina regeneration per second at `fill` (0..1) (Player.UpdateStats, Player.cs:2099-2117):
        // (regen + (1 - fill) x regen x timeMultiplier) x factor x multiplier, plus a flat per-second bonus (MorgottTweaks
        // AddStaminaRegen through Epic Loot, same factor, not multiplied), times the world rate (Game.m_staminaRegenRate).
        public static float StaminaRegen(float regen, float timeMultiplier, float fill, float factor, float multiplier, float flat, float worldRate)
        {
            var rate = (regen + (1f - Clamp01(fill)) * regen * timeMultiplier) * factor;
            return Math.Max(0f, (rate * multiplier + flat * factor) * worldRate);
        }

        // Eitr regeneration per second at `fill` (Player.cs:2133-2152): (regen + (1 - fill) x regen) x factor x
        // (status multiplier + equipment eitr regen modifier), plus a flat per-second bonus; no world rate.
        public static float EitrRegen(float regen, float fill, float factor, float multiplier, float flat)
        {
            var rate = (regen + (1f - Clamp01(fill)) * regen) * factor;
            return Math.Max(0f, rate * multiplier + flat * factor);
        }

        // Change of a value against its base in percent (speed factors, costs): 0 when the base is 0.
        public static float ChangePercent(float value, float baseValue) =>
            baseValue > 0f ? (value / baseValue - 1f) * 100f : 0f;

        // -1 = worse, 0 = neutral, 1 = better; `higherIsBetter` flips cost rows (a lower run drain is good).
        public static int Semantic(float delta, bool higherIsBetter, float epsilon = 0.5f)
        {
            if (delta > epsilon) return higherIsBetter ? 1 : -1;
            if (delta < -epsilon) return higherIsBetter ? -1 : 1;
            return 0;
        }

        // Reduction (share) green / orange against the armor-only share of the same probe.
        public static int ReductionSemantic(float reduction, float armorOnly) => Semantic((reduction - armorOnly) * 100f, true);

        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        /// <summary>Value column width of a label / value row (design px): the value's own width when the whole label
        /// still fits beside it; otherwise what the label leaves, but never less than the value needs at the readable
        /// floor (<paramref name="floorShare"/> = floor / full font size, the value auto-sizes down to it).</summary>
        public static float ValueColumn(float span, float labelW, float valueW, float gap, float min, float maxShare, float floorShare)
        {
            var room = span - labelW - gap;
            var w = valueW <= room ? valueW : Math.Max(room, valueW * floorShare);
            return Math.Min(Math.Max(w, min), Math.Max(min, span * maxShare));
        }

        /// <summary>Left cell width of a two-cell resistance row (design px): each column gets its measured need (longest
        /// label + icon/value overhead) and the slack is shared evenly; when both do not fit, the room is split in
        /// proportion to the needs so both labels shrink by the same factor. Never below <paramref name="minShare"/>.</summary>
        public static float CellSplit(float total, float needLeft, float needRight, float minShare)
        {
            var sum = needLeft + needRight;
            var left = sum <= 0f ? total / 2f : sum <= total ? needLeft + (total - sum) / 2f : total * needLeft / sum;
            return Math.Min(Math.Max(left, total * minShare), total * (1f - minShare));
        }

        // Skill steps of the stat breakdown (decompiled 1.0.20): Skills.GetRandomSkillFactor :188-195 (Lerp(0.4, 1, skill)
        // +-0.15, clamped), Attack.GetAttackStamina :481 (-33% x skill), Player.CheckRun :2525 / GetDodgeStaminaUse :5796
        // (Lerp(1, 0.5, skill)), Player.OnSwimming :2637 (Lerp(min, max, skill)).
        public static float SkillMean(float skillFactor) => 0.4f + 0.6f * Clamp01(skillFactor);

        public static void SkillRange(float skillFactor, out float min, out float max)
        {
            var mid = SkillMean(skillFactor);
            min = Clamp01(mid - 0.15f);
            max = Clamp01(mid + 0.15f);
        }

        public static float AttackSkillCut(float staminaUse, float skillFactor) => staminaUse * 0.33f * Clamp01(skillFactor);

        public static float RunDrainSkill(float skillFactor) => 1f - 0.5f * Clamp01(skillFactor);

        public static float SwimDrain(float minSkill, float maxSkill, float skillFactor) => minSkill + (maxSkill - minSkill) * Clamp01(skillFactor);

        // Factor with up to two decimals, trailing zeros trimmed ("1,25", "0,5", "2").
        public static StringBuilder AppendFactor(StringBuilder sb, float v, bool comma)
        {
            var hundredths = (int)Math.Round(Math.Abs(v) * 100f, MidpointRounding.AwayFromZero);
            if (v < 0f && hundredths > 0) sb.Append('−');
            Digits(sb, hundredths / 100);
            var frac = hundredths % 100;
            if (frac == 0) return sb;
            sb.Append(comma ? ',' : '.').Append((char)('0' + frac / 10));
            if (frac % 10 != 0) sb.Append((char)('0' + frac % 10));
            return sb;
        }

        // One number as a string (tooltip notes, built only while hovered).
        public static string Format(float v, bool comma) => AppendCompact(new StringBuilder(8), v, comma).ToString();

        // ---- formatting (into a reused builder; `comma` = decimal comma, Russian) ----

        // One decimal, trailing ",0" kept ("+2,4", "15,0"); `sign` writes '+' for positives.
        public static StringBuilder AppendDecimal(StringBuilder sb, float v, bool comma, bool sign)
        {
            var tenths = (int)Math.Round(Math.Abs(v) * 10f, MidpointRounding.AwayFromZero);
            if (v < 0f && tenths > 0) sb.Append('−');
            else if (sign && tenths > 0) sb.Append('+');
            Digits(sb, tenths / 10).Append(comma ? ',' : '.').Append((char)('0' + tenths % 10));
            return sb;
        }

        // Whole number with an optional sign ("+12", "−10", "0"); the minus is the typographic minus.
        public static StringBuilder AppendInt(StringBuilder sb, float v, bool sign)
        {
            var n = (int)Math.Round(v, MidpointRounding.AwayFromZero);
            if (n < 0) Digits(sb.Append('−'), -n);
            else
            {
                if (sign && n > 0) sb.Append('+');
                Digits(sb, n);
            }
            return sb;
        }

        // Shorter of one decimal / whole: 1.5 -> "1,5", 2 -> "2" (multipliers, regen per dish).
        public static StringBuilder AppendCompact(StringBuilder sb, float v, bool comma)
        {
            var tenths = (int)Math.Round(Math.Abs(v) * 10f, MidpointRounding.AwayFromZero);
            if (v < 0f && tenths > 0) sb.Append('−');
            Digits(sb, tenths / 10);
            if (tenths % 10 != 0) sb.Append(comma ? ',' : '.').Append((char)('0' + tenths % 10));
            return sb;
        }

        // m:ss below an hour, h:mm:ss above (food / rested timers; "16:15" readable, not "1 6:15").
        public static StringBuilder AppendClock(StringBuilder sb, float seconds)
        {
            var t = (int)Math.Max(0f, (float)Math.Ceiling(seconds));
            var h = t / 3600;
            var m = t / 60 % 60;
            var s = t % 60;
            if (h > 0) Two(Digits(sb, h).Append(':'), m);
            else Digits(sb, m);
            return Two(sb.Append(':'), s);
        }

        // Non-negative integer as digits, no string allocation (StringBuilder.Append(int) formats through a string on
        // .NET Framework).
        public static StringBuilder Digits(StringBuilder sb, int v)
        {
            if (v < 0) v = 0;
            var div = 1;
            while (v / div >= 10) div *= 10;
            for (; div > 0; div /= 10) sb.Append((char)('0' + v / div % 10));
            return sb;
        }

        private static StringBuilder Two(StringBuilder sb, int v) => sb.Append((char)('0' + v / 10 % 10)).Append((char)('0' + v % 10));

        // "<color=#RRGGBB>" ... "</color>" around what `write` appends; semantic 0 writes no tag.
        public static StringBuilder Open(StringBuilder sb, int semantic, string goodHex, string badHex)
        {
            if (semantic > 0) sb.Append("<color=#").Append(goodHex).Append('>');
            else if (semantic < 0) sb.Append("<color=#").Append(badHex).Append('>');
            return sb;
        }

        public static StringBuilder Close(StringBuilder sb, int semantic) => semantic != 0 ? sb.Append("</color>") : sb;

        // ---- stacking ----

        // Top offsets of rows of the given heights from `top`; returns the content height. `tops` must hold n.
        public static float Stack(float[] heights, int n, float top, float[] tops)
        {
            var y = top;
            for (var i = 0; i < n; i++)
            {
                tops[i] = y;
                y += heights[i];
            }
            return y - top;
        }

        // Minimum box height (design px) for one line of TMP text at `fontSize` (canvas units) so TextOverflowModes.Ellipsis
        // never drops line 0 (+1 canvas unit headroom for float rounding).
        public static float MinLineHeight(float fontSize, float lineRatio, float verticalMargin, float scale) =>
            scale > 0f && fontSize > 0f ? (fontSize * lineRatio + verticalMargin + 1f) / scale : 0f;

        // Shrinks flexible rows uniformly to fit `viewH` (down to `minFactor`), never below each row's `minHeights[i]`
        // (and raises rows already shorter than their text line height, e.g. when the readable floor grows at low GUI scale).
        // Water-filling: rows hitting their floor lock at `minHeights[i]` so remaining rows absorb the slack down to `minFactor`.
        public static void FitRows(float[] heights, float[] minHeights, bool[] isFixed, int n, float viewH, float minFactor)
        {
            var fixedH = 0f;
            for (var i = 0; i < n; i++)
            {
                if (isFixed[i]) fixedH += heights[i];
                else if (heights[i] <= minHeights[i])
                {
                    heights[i] = minHeights[i];
                    fixedH += heights[i];
                }
            }

            var f = 1f;
            while (true)
            {
                var flex = 0f;
                for (var i = 0; i < n; i++)
                    if (!isFixed[i] && heights[i] > minHeights[i]) flex += heights[i];
                if (flex <= 0f) break;

                f = (viewH - fixedH) / flex;
                if (f >= 1f) { f = 1f; break; }
                if (f < minFactor) f = minFactor;

                var locked = false;
                for (var i = 0; i < n; i++)
                {
                    if (isFixed[i] || heights[i] <= minHeights[i]) continue;
                    if (heights[i] * f < minHeights[i])
                    {
                        heights[i] = minHeights[i];
                        fixedH += heights[i];
                        locked = true;
                    }
                }
                if (!locked) break;
            }

            for (var i = 0; i < n; i++)
                if (!isFixed[i] && heights[i] > minHeights[i]) heights[i] = Math.Max(heights[i] * f, minHeights[i]);
        }

        // Height of each of `count` shrinkable rows (now `full` high) so `total` fits `view`, never below `min`.
        public static float Compress(float total, float view, int count, float full, float min)
        {
            if (count <= 0 || total <= view) return full;
            var h = full - (total - view) / count;
            return Math.Max(min, Math.Min(full, h));
        }

        // Scroll offset clamp: content taller than the view scrolls 0..(content - view).
        public static float ClampScroll(float offset, float content, float view) =>
            content <= view ? 0f : Math.Max(0f, Math.Min(offset, content - view));

        // Scroll offset at rest on a row top, so the view never starts in the middle of a row (combat card, 0.23.0 live
        // report: the first row cut in half under the header): the nearest row top, and at the end the first row top
        // that shows the last row whole (the view may end below the content then). 0 when everything fits.
        public static float SnapScroll(float offset, float[] tops, int n, float content, float view)
        {
            if (content <= view + 0.5f || tops == null || n <= 0) return 0f;
            var end = content - view;
            var last = 0f;
            for (var i = 0; i < n; i++)
            {
                last = tops[i];
                if (tops[i] >= end - 0.5f) break;
            }
            if (offset >= end - 0.5f) return last;
            var best = 0f;
            for (var i = 0; i < n && tops[i] <= last + 0.01f; i++)
                if (Math.Abs(tops[i] - offset) < Math.Abs(best - offset)) best = tops[i];
            return best;
        }
    }
}
