using System.Collections.Generic;
using Morgott.Core;
using Morgott.UI.PlayerHud;
using Xunit;

namespace Morgott.UI.Tests
{
    // Bar end caps (0.10.2): every cap capW wide right after its window, over the rail band; stacked rail to rail the
    // caps of eitr / stamina / health touch (no gap, no step); full layers run under the cap, partial ones do not.
    public class BarCapTests
    {
        [Fact]
        public void CapsStackIntoOneColumn()
        {
            // slim: 46 sprite px x 1.4 / 2 = 32.2 ref, edges 0.7 / 0.7; HP: 43.5 ref, edges 6.5 top / 2 bottom.
            const float slimH = 32.2f, slimT = 0.7f, slimB = 0.7f, hpH = 43.5f, hpT = 6.5f, hpB = 2f, capW = 34f;
            HudMath.CapBox(49f, 355f, capW, slimH, slimT, slimB, out var ex, out var ey, out var ew, out var eh);
            var staminaY = HudMath.StackStep(slimH, slimT, slimB, 0f);
            HudMath.CapBox(49f, 355f, capW, slimH, slimT, slimB, out var sx, out var sy, out var sw, out var sh);
            var healthY = staminaY + HudMath.StackStep(slimH, slimT, hpB, 0f);
            HudMath.CapBox(47.5f, 356.5f, capW, hpH, hpT, hpB, out var hx, out var hy, out var hw, out var hh);
            Assert.Equal(ey + eh, staminaY + sy, 3);
            Assert.Equal(staminaY + sy + sh, healthY + hy, 3);
            Assert.Equal(ew, sw, 3);
            Assert.Equal(sw, hw, 3);
            Assert.Equal(49f + 355f + capW, ex + ew, 3);
            Assert.Equal(hx + hw, sx + sw, 3);
            Assert.Equal(35f, hh, 3);
            Assert.Equal(30.8f, sh, 3);
        }

        [Theory]
        [InlineData(300f, 300f, 18f, 318f)]
        [InlineData(299.995f, 300f, 18f, 317.995f)]
        [InlineData(150f, 300f, 18f, 150f)]
        [InlineData(300f, 300f, -4f, 300f)]
        public void ClippedEndRunsUnderTheCapOnlyWhenFull(float width, float window, float over, float want) =>
            Assert.Equal(want, HudMath.ClippedEnd(width, window, over), 3);
    }

    public class FixedBarTests
    {
        [Theory]
        [InlineData(438f, 93.5f, 160f, 344.5f)] // health frame caps (95 + 92 sprite px at PPU 200)
        [InlineData(438f, 53f, 160f, 385f)]     // slim frame caps (70 + 36)
        [InlineData(200f, 93.5f, 160f, 160f)]   // narrow outer: readable floor wins
        [InlineData(0f, 93.5f, 160f, 160f)]
        [InlineData(float.NaN, 93.5f, 160f, 160f)]
        public void WindowIsOuterMinusCaps(float outer, float caps, float min, float expected) =>
            Assert.Equal(expected, HudMath.FixedWindow(outer, caps, min), 3);

        [Theory]
        [InlineData(100f, 100.5f, false)] // food decay tick: debounced
        [InlineData(100f, 102f, false)]   // < 3 %
        [InlineData(100f, 104f, true)]
        [InlineData(160f, 100f, true)]    // shrink
        public void PulseOnlyForRealSteps(float a, float b, bool pulse) =>
            Assert.Equal(pulse, HudMath.IsMaxStep(a, b, 0.03f));
    }

    public class StripeTests
    {
        private static List<KeyValuePair<int, float>> P(params (int k, float v)[] e)
        {
            var l = new List<KeyValuePair<int, float>>();
            foreach (var x in e) l.Add(new KeyValuePair<int, float>(x.k, x.v));
            return l;
        }

        [Fact]
        public void RightAlignedFromFillEndInFixedOrder()
        {
            var o = new HudMath.Stripe[3];
            // B 100 over 200 px, current 50 -> fill end at 100 px; poison 10, fire 5.
            var n = HudMath.Stripes(P((1, 10f), (2, 5f)), 50f, 100f, 200f, 4f, 3, o);
            Assert.Equal(2, n);
            Assert.Equal(1, o[0].Key);
            Assert.Equal(80f, o[0].Start, 3);
            Assert.Equal(20f, o[0].Width, 3);
            Assert.Equal(2, o[1].Key);
            Assert.Equal(70f, o[1].Start, 3);
            Assert.Equal(10f, o[1].Width, 3);
        }

        [Fact]
        public void TotalCappedAtCurrentValue()
        {
            var o = new HudMath.Stripe[3];
            var n = HudMath.Stripes(P((1, 500f)), 20f, 100f, 200f, 4f, 3, o);
            Assert.Equal(1, n);
            Assert.Equal(0f, o[0].Start, 3);
            Assert.Equal(40f, o[0].Width, 3); // whole current fill, never beyond
        }

        [Fact]
        public void MoreThanBudgetMergesIntoOther()
        {
            var o = new HudMath.Stripe[3];
            var n = HudMath.Stripes(P((1, 5f), (2, 5f), (3, 5f), (4, 5f)), 100f, 100f, 200f, 1f, 3, o);
            Assert.Equal(3, n);
            Assert.Equal(-1, o[2].Key);
            Assert.Equal(20f, o[2].Width, 3); // 3rd + 4th merged
        }

        [Fact]
        public void MinimumWidthWithoutGrowingTotal()
        {
            var o = new HudMath.Stripe[3];
            // 0.5 + 20 units over 200 px: 1 px + 40 px; min 4 px taken from the wide one.
            var n = HudMath.Stripes(P((1, 0.5f), (2, 20f)), 100f, 100f, 200f, 4f, 3, o);
            Assert.Equal(2, n);
            Assert.Equal(4f, o[0].Width, 3);
            Assert.Equal(37f, o[1].Width, 3);
            Assert.Equal(41f, o[0].Width + o[1].Width, 3);
        }

        [Fact]
        public void TooNarrowForAllKeepsWhatFits()
        {
            var o = new HudMath.Stripe[3];
            // total 6 px with min 4 -> one stripe holding everything.
            var n = HudMath.Stripes(P((1, 1f), (2, 1f), (3, 1f)), 100f, 100f, 200f, 4f, 3, o);
            Assert.Equal(1, n);
            Assert.Equal(6f, o[0].Width, 3);
        }

        [Fact]
        public void NothingForZeroOrInvalid()
        {
            var o = new HudMath.Stripe[3];
            Assert.Equal(0, HudMath.Stripes(P((1, 5f)), 0f, 100f, 200f, 4f, 3, o));
            Assert.Equal(0, HudMath.Stripes(P((1, 5f)), 10f, 0f, 200f, 4f, 3, o));
            Assert.Equal(0, HudMath.Stripes(P((1, float.NaN), (2, -3f)), 10f, 100f, 200f, 4f, 3, o));
        }

        [Fact]
        public void ReservedSegmentAtBarEnd()
        {
            HudMath.Reserved(60f, 100f, 200f, out var s, out var w);
            Assert.Equal(120f, s, 3);
            Assert.Equal(80f, w, 3);
            HudMath.Reserved(100f, 100f, 200f, out _, out w);
            Assert.Equal(0f, w);
            HudMath.Reserved(5f, 0f, 200f, out _, out w);
            Assert.Equal(0f, w);
        }

        [Fact]
        public void ShaderAvailMatchesReserveHatchGate()
        {
            Assert.Equal(1f, HudMath.ShaderAvail(50f, 100f, 1f, false), 4);
            Assert.Equal(0.7f, HudMath.ShaderAvail(50f, 100f, 0.7f, false), 4);
            Assert.Equal(1f, HudMath.ShaderAvail(10f, 0f, 1f, true), 4);
            Assert.Equal(0.98f, HudMath.ShaderAvail(19.6f, 20f, 1f, true), 4);
            Assert.True(HudMath.ShaderAvail(19.6f, 20f, 1f, true) <= 1f - 0.0025f);
            Assert.Equal(0.9975f, HudMath.ShaderAvail(999f, 1000f, 1f, true), 4);
            Assert.Equal(0.5975f, HudMath.ShaderAvail(999f, 1000f, 0.6f, true), 4);
            Assert.Equal(0f, HudMath.ShaderAvail(0f, 100f, 1f, true), 4);
            Assert.Equal(0f, HudMath.ShaderAvail(-5f, 100f, 0.6f, true), 4);
        }
    }

    public class FlowTests
    {
        [Fact]
        public void EmptyDrawsNothing()
        {
            var f = HudMath.Wrap(0, 38f, 4f, 300f, 2);
            Assert.Equal(0, f.Visible);
            Assert.Equal(0, f.Rows);
            Assert.False(f.MoreCell);
        }

        [Fact]
        public void WrapsIntoRows()
        {
            // 300 px: (300+4)/(42) = 7 columns.
            var f = HudMath.Wrap(9, 38f, 4f, 300f, 2);
            Assert.Equal(7, f.Columns);
            Assert.Equal(2, f.Rows);
            Assert.Equal(9, f.Visible);
            Assert.Equal(0, f.Overflow);
        }

        [Fact]
        public void OverflowReservesTheMoreCellBeforeCounting()
        {
            var f = HudMath.Wrap(20, 38f, 4f, 300f, 2); // 14 cells capacity
            Assert.True(f.MoreCell);
            Assert.Equal(13, f.Visible);
            Assert.Equal(7, f.Overflow);
            Assert.Equal(14, f.Visible + 1);
        }

        [Fact]
        public void ExactFitNeedsNoMoreCell()
        {
            var f = HudMath.Wrap(14, 38f, 4f, 300f, 2);
            Assert.False(f.MoreCell);
            Assert.Equal(14, f.Visible);
        }

        [Fact]
        public void ZeroRowsSendsEverythingToTheFullList()
        {
            var f = HudMath.Wrap(5, 38f, 4f, 300f, 0);
            Assert.Equal(0, f.Visible);
            Assert.Equal(5, f.Overflow);
            Assert.False(f.MoreCell);
        }

        [Theory]
        [InlineData(84f, 38f, 4f, 2)]
        [InlineData(37f, 38f, 4f, 0)]
        [InlineData(38f, 38f, 4f, 1)]
        public void RowsFromHeightBudget(float budget, float cell, float gap, int rows) =>
            Assert.Equal(rows, HudMath.MaxRows(budget, cell, gap));

        [Fact]
        public void OneCellWideStillWraps()
        {
            var f = HudMath.Wrap(3, 46f, 5f, 10f, 3); // narrower than one cell -> 1 column
            Assert.Equal(1, f.Columns);
            Assert.Equal(3, f.Rows);
        }
    }

    public class ScaleTests
    {
        [Fact]
        public void HudScaleMultipliesGuiFactor() =>
            Assert.Equal(1.25f, HudMath.FrameScale(1f, 1.25f), 3);

        [Fact]
        public void HudScaleClampedToRange()
        {
            Assert.Equal(1.5f, HudMath.FrameScale(1f, 9f), 3);
            Assert.Equal(0.75f, HudMath.FrameScale(1f, 0.1f), 3);
        }

        // Frames / gaps carry no font floor (2026-10-27 RCA: the old ClusterScale floored at 12/13 = 0.923 where the
        // 720p guiFactor is 0.667, gaps +38 %); the readable floors live on the texts.
        [Fact]
        public void FrameScaleHasNoFontFloor() =>
            Assert.Equal(0.6667f, HudMath.FrameScale(0.6667f, 1f), 4);

        [Fact]
        public void UltrawideUsesCentredBox()
        {
            HudMath.HudBox(0f, 2560f, 1080f, true, 2.2f, out var x, out var w);
            Assert.Equal(1920f, w, 2);
            Assert.Equal(320f, x, 2);
            HudMath.HudBox(0f, 1920f, 1080f, true, 2.2f, out x, out w);
            Assert.Equal(0f, x);
            Assert.Equal(1920f, w);
            HudMath.HudBox(0f, 2560f, 1080f, false, 2.2f, out x, out w);
            Assert.Equal(2560f, w);
        }

        [Theory]
        [InlineData(0.4f, "1")]
        [InlineData(59.2f, "1:00")]
        [InlineData(65f, "1:05")]
        [InlineData(900f, "15m")]
        [InlineData(0f, "")]
        public void WholeSecondTimers(float s, string text) => Assert.Equal(text, HudMath.Timer(s));
    }

    public class TaxonomyTests
    {
        private static EffectFacts F() => new EffectFacts { HealthRegen = 1f, StaminaRegen = 1f, EitrRegen = 1f, ClassName = "SE_Stats" };

        [Fact]
        public void PoisonWithPoolIsForecastDot()
        {
            var f = F();
            f.ClassName = "SE_Poison";
            f.IsPoison = true;
            f.HasForecast = true;
            var c = EffectTaxonomy.Classify(f);
            Assert.True((c.Caps & Capability.DamageOverTime) != Capability.None);
            Assert.Equal(DotKind.Poison, c.Dot);
            Assert.True(c.Harmful);
            Assert.Equal(0, c.Category);
            Assert.Equal("color.dot.poison", c.TintToken);
        }

        [Fact]
        public void BurningSpiritKeepsItsKind()
        {
            var f = F();
            f.ClassName = "SE_Burning";
            f.IsSpirit = true;
            f.HasForecast = true;
            Assert.Equal(DotKind.Spirit, EffectTaxonomy.Classify(f).Dot);
        }

        [Fact]
        public void RestedIsRegenBuff()
        {
            var f = F();
            f.IsRested = true;
            f.StaminaRegen = 1.5f;
            var c = EffectTaxonomy.Classify(f);
            Assert.False(c.Harmful);
            Assert.True((c.Caps & Capability.RegenUp) != Capability.None);
            Assert.Equal(3, c.Category);
        }

        [Fact]
        public void NegativeHealthOverTimeIsNotDot()
        {
            var f = F();
            f.HealthOverTime = -10f;
            var c = EffectTaxonomy.Classify(f);
            Assert.Equal(Capability.None, c.Caps & Capability.DamageOverTime);
        }

        [Fact]
        public void ColdSuppressesRegenAndGetsFrostOverlayWetDrips()
        {
            var f = F();
            f.IsCold = true;
            f.HealthRegen = 0.5f;
            var c = EffectTaxonomy.Classify(f);
            Assert.True(c.Harmful);
            Assert.Equal(1, c.Category);
            Assert.Equal(FrameOverlay.Frost, c.Overlay);
            var w = F();
            w.IsWet = true;
            var wc = EffectTaxonomy.Classify(w);
            Assert.Equal(FrameOverlay.Wet, wc.Overlay);
            Assert.True(wc.OverlayPriority < c.OverlayPriority);
        }

        [Fact]
        public void NoFieldsIsMarkerNotHarmless()
        {
            var c = EffectTaxonomy.Classify(F());
            Assert.Equal(Capability.Marker, c.Caps);
            Assert.Equal(4, c.Category);
        }

        [Fact]
        public void MixedResistBuffWithSlowSortsAsControl()
        {
            var f = F();
            f.ResistUps = 3;
            f.Speed = -0.8f;
            var c = EffectTaxonomy.Classify(f);
            Assert.True((c.Caps & Capability.Defense) != Capability.None);
            Assert.True((c.Caps & Capability.Control) != Capability.None);
            Assert.Equal(0, c.Category);
        }

        [Fact]
        public void StripOrderCategoryThenPriorityThenKey()
        {
            Assert.True(EffectTaxonomy.Compare(0, 0, 5, 3, 99, 1) < 0);
            Assert.True(EffectTaxonomy.Compare(1, 10, 5, 1, 2, 1) < 0);
            Assert.True(EffectTaxonomy.Compare(1, 2, 1, 1, 2, 5) < 0);
        }
    }

    public class ResourceCheckTests
    {
        private static ResourceState S() => new ResourceState { Valid = true, Current = 50f, Max = 100f, Available = 80f, ReservedAuras = 15f, ReservedSummons = 5f };

        [Fact]
        public void ConsistentSnapshotPasses() => Assert.True(ResourceCheck.IsSane(S(), true));

        [Fact]
        public void RejectsInconsistent()
        {
            var s = S(); s.Valid = false; Assert.False(ResourceCheck.IsSane(s, true));
            s = S(); s.Available = 120f; Assert.False(ResourceCheck.IsSane(s, true));
            s = S(); s.Max = float.NaN; Assert.False(ResourceCheck.IsSane(s, true));
            s = S(); s.ReservedAuras = 30f; Assert.False(ResourceCheck.IsSane(s, true));
            s = S(); s.Current = 150f; Assert.False(ResourceCheck.IsSane(s, true));
            s = S(); s.Current = 150f; Assert.True(ResourceCheck.IsSane(s, false)); // vanilla pools: current not used
            s = S(); s.PhaseSeconds = -1f; Assert.False(ResourceCheck.IsSane(s, true));
        }

        [Fact]
        public void ZeroCapacityIsValid()
        {
            var s = new ResourceState { Valid = true };
            Assert.True(ResourceCheck.IsSane(s, true));
            Assert.True(ResourceCheck.IsSane(new CapacityState { Valid = true, Count = 0 }));
            Assert.False(ResourceCheck.IsSane(new CapacityState { Valid = true, Count = -1 }));
        }

        // Status cell: the worst-case timer / icon text ("88m 88s", 7 glyphs; PT Sans digits + "m"/"s" average under
        // 0.62 em, line 1.3 em) fits inside the cell width with its pad and under the icon, at the shipped font sizes.
        [Theory]
        [InlineData(15f)]
        [InlineData(19f)]
        [InlineData(24f)]
        public void StatusCellHoldsWorstTimer(float font)
        {
            var textW = 7 * 0.62f * font;
            var textH = 1.3f * font;
            const float pad = 3f, share = 0.6f;
            var s = HudMath.StatusCell(42f, share, textW, textH, pad);
            Assert.True(s >= textW + 2f * pad, $"width {s} < {textW + 2f * pad}");
            Assert.True(s * share + textH + pad <= s + 0.01f, $"icon {s * share} + text {textH} over {s}");
            Assert.True(s >= 42f);
        }

        // Shield over the HP bar in its own scale (user 2026-11-03: max HP 1000, shield 30 of 60 = half the bar): from
        // the left end, current / max shield of the window, independent of HP.
        [Theory]
        [InlineData(30f, 60f, 600f, 300f)]                    // user's case: half the bar
        [InlineData(60f, 60f, 600f, 600f)]                    // full shield: the whole bar
        [InlineData(90f, 60f, 600f, 600f)]                    // over its max (the pair arrives apart): clamped
        [InlineData(0f, 60f, 600f, 0f)]                       // no shield
        [InlineData(-5f, 60f, 600f, 0f)]                      // nonsense shield
        [InlineData(float.PositiveInfinity, 60f, 600f, 0f)]
        [InlineData(30f, 0f, 600f, 0f)]                       // no max
        [InlineData(30f, 60f, 0f, 0f)]                        // no window
        public void ShieldOverlayOwnScale(float shield, float max, float window, float want) =>
            Assert.Equal(want, HudMath.ShieldOverlay(shield, max, window), 3);

        // Segmented bar (user 2026-11-16 mockup): HP 250 | gear 80 | ext 120 -> widths by max share of 450.
        [Theory]
        [InlineData(250f, 80f, 120f, 450f, 250f, 80f, 120f)]           // mockup values, 1 px per point
        [InlineData(250f, 0f, 0f, 600f, 600f, 0f, 0f)]                 // no shields: HP takes the window
        [InlineData(250f, 0f, 120f, 370f, 250f, 0f, 120f)]             // gear absent: ext right after HP
        [InlineData(1f, 80f, 120f, 201f, 1f, 80f, 120f)]               // Chaos Inoculation as the formula: HP max 1 = 1 px
        [InlineData(250f, float.NaN, -5f, 600f, 600f, 0f, 0f)]         // nonsense maxes = absent
        [InlineData(0f, 0f, 0f, 600f, 600f, 0f, 0f)]                   // nothing at all: main keeps the window
        [InlineData(250f, float.PositiveInfinity, 0f, 600f, 600f, 0f, 0f)]
        public void SegmentsByMaxShare(float hp, float gear, float ext, float window, float wantHp, float wantGear, float wantExt)
        {
            HudMath.Segments(hp, gear, ext, window, out var h, out var g, out var e);
            Assert.Equal(wantHp, h, 3);
            Assert.Equal(wantGear, g, 3);
            Assert.Equal(wantExt, e, 3);
        }

        // Each segment fills current / max of its own width, clamped.
        [Theory]
        [InlineData(60f, 80f, 80f, 60f)]       // mockup gear 60/80
        [InlineData(30f, 120f, 120f, 30f)]     // mockup ext 30/120
        [InlineData(180f, 250f, 500f, 360f)]   // HP 180/250 in a 500 px segment
        [InlineData(90f, 80f, 80f, 80f)]       // over max: full, never past the segment
        [InlineData(0f, 80f, 80f, 0f)]
        [InlineData(30f, 0f, 80f, 0f)]         // no max
        [InlineData(float.NaN, 80f, 80f, 0f)]
        public void SegmentFillCurrentOverMax(float cur, float max, float segment, float want) =>
            Assert.Equal(want, HudMath.SegmentFill(cur, max, segment), 3);
        // Variant C (2026-10-26): HP value alone, "HP " while the fill is the energy shield; shield label of its own.
        [Theory]
        [InlineData(142f, 200f, false, "142/200")]
        [InlineData(141.2f, 200f, false, "142/200")] // rounded up as the bar shows them
        [InlineData(1f, 1f, true, "HP 1/1")]         // Chaos Inoculation: the centre never reads as the shield
        public void HpTextVariantC(float cur, float max, bool tagged, string want) =>
            Assert.Equal(want, HudMath.HpText(cur, max, tagged));

        // 2026-11-16 (segmented bar mockup): "cur/max  +gear  +ext", a part only while it is > 0, rounded up.
        [Theory]
        [InlineData(180f, 250f, false, 60f, 30f, "180/250  +60  +30")]
        [InlineData(180f, 250f, false, 59.2f, 0f, "180/250  +60")]
        [InlineData(180f, 250f, false, 0f, 30f, "180/250  +30")]
        [InlineData(180f, 250f, false, float.NaN, float.PositiveInfinity, "180/250")]
        [InlineData(1f, 1f, true, 0f, 30f, "HP 1/1  +30")]   // Chaos Inoculation: the external part still reads
        public void HpTextWithShields(float cur, float max, bool tagged, float gear, float ext, string want) =>
            Assert.Equal(want, HudMath.HpText(cur, max, tagged, gear, ext));

        // 2026-11-23: each +part in its segment's colour (gear cyan, staff bubble pink); absent parts stay absent.
        [Fact]
        public void HpTextTintsShieldParts()
        {
            Assert.Equal("69/69  <color=#00E0FFFF>+12</color>  <color=#F04CCCFF>+101</color>", HudMath.HpText(69f, 69f, false, 12f, 101f, "00E0FFFF", "F04CCCFF"));
            Assert.Equal("69/69  <color=#F04CCCFF>+101</color>", HudMath.HpText(69f, 69f, false, 0f, 101f, "00E0FFFF", "F04CCCFF"));
        }

        [Theory]
        [InlineData(45f, 0f, "45")]
        [InlineData(44.1f, 0f, "45")]
        [InlineData(0f, 0f, "")]          // no shield: no label
        [InlineData(-3f, 0f, "")]
        [InlineData(float.NaN, 0f, "")]
        [InlineData(119f, 119f, "119/119")] // energy shield pool carrying the player
        [InlineData(0f, 119f, "0/119")]     // depleted pool still labelled
        public void ShieldTextVariantC(float shield, float poolMax, string want) =>
            Assert.Equal(want, HudMath.ShieldText(shield, poolMax));

        // Refused-action pulse: 3 sin^2 humps over 0.6 s, a call while it runs restarts nothing (vanilla's NoStamina
        // state gate), the sound gate shared at 0.6 s.
        [Fact]
        public void DenyFlashPulsesThreeTimesAndIgnoresRepeats()
        {
            var f = new Morgott.UI.PlayerHud.DenyFlash(0.6f, 3);
            Assert.Equal(0f, f.Intensity(0f));
            Assert.True(f.Trigger(10f));
            Assert.False(f.Trigger(10.3f));
            Assert.Equal(1, f.Count);
            Assert.Equal(0f, f.Intensity(10f), 3);
            Assert.Equal(1f, f.Intensity(10.1f), 3);   // pulse 1 peak
            Assert.Equal(0f, f.Intensity(10.2f), 3);   // between pulses
            Assert.Equal(1f, f.Intensity(10.3f), 3);   // pulse 2
            Assert.Equal(1f, f.Intensity(10.5f), 3);   // pulse 3
            Assert.Equal(0f, f.Intensity(10.6f), 3);   // over
            Assert.True(f.Active(10.59f));
            Assert.False(f.Active(10.6f));
            Assert.True(f.Trigger(10.6f));
            Assert.Equal(2, f.Count);
        }

        [Fact]
        public void DenySoundGateSharedCooldown()
        {
            var last = Morgott.UI.PlayerHud.DenyFlash.NeverAt;
            Assert.True(Morgott.UI.PlayerHud.DenyFlash.Gate(ref last, 5f, 0.6f));
            Assert.False(Morgott.UI.PlayerHud.DenyFlash.Gate(ref last, 5.3f, 0.6f));
            Assert.True(Morgott.UI.PlayerHud.DenyFlash.Gate(ref last, 5.61f, 0.6f));
        }

        [Theory]
        [InlineData(21.41f, 11.29f, -15.47f, 0.8001f, 1.6722f)] // run 20261024-134656 HP "180/180 +90": 26.76 px ink, 2.1 px low
        [InlineData(21.41f, 8f, -8f, 1f, 0f)]                  // fits and centred: untouched
        [InlineData(21.41f, 6f, -10f, 1f, 2f)]                 // fits, low: shifted up only
        [InlineData(0f, 6f, -10f, 1f, 0f)]                     // no window yet
        public void ValueInkFitsWindow(float windowH, float top, float bottom, float wantScale, float wantShift)
        {
            HudMath.ValueInkFit(windowH, top, bottom, 0f, out var scale, out var shift);
            Assert.Equal(wantScale, scale, 3);
            Assert.Equal(wantShift, shift, 3);
            if (windowH > 0f)
            {
                // fitted ink inside the window (+-0.01) and centred on it
                Assert.True(top * scale + shift <= windowH / 2f + 0.01f);
                Assert.True(bottom * scale + shift >= -windowH / 2f - 0.01f);
                Assert.Equal(0f, (top + bottom) / 2f * scale + shift, 3);
            }
        }

        // Run 20261024-143631 text-min-1280x720: the fit drew the HP value at 13.2 px under its 14 px floor. At 720p the
        // strip is 0.55x (design 16.5 px, window 11.8 px): the scale stops at the floor (14 / 16.5) and the ink stays
        // centred, overhanging the window evenly (well inside shield-text-inside's 1 px); at 1080p the floor (14 / 30)
        // is below the fit (0.8), nothing changes.
        [Theory]
        [InlineData(11.78f, 6.21f, -8.51f, 14f / 16.5f, 0.8484f)]
        [InlineData(21.41f, 11.29f, -15.47f, 14f / 30f, 0.8001f)]
        public void ValueInkFit_StopsAtTheReadableFloor(float windowH, float top, float bottom, float minScale, float wantScale)
        {
            HudMath.ValueInkFit(windowH, top, bottom, minScale, out var scale, out var shift);
            Assert.Equal(wantScale, scale, 3);
            Assert.True(scale >= minScale - 1e-4f);
            Assert.Equal(0f, (top + bottom) / 2f * scale + shift, 3); // ink centred
            var over = System.Math.Max(0f, (top - bottom) * scale - windowH) / 2f;
            Assert.True(over <= 1f, $"ink overhang {over} px a side");
        }

        [Theory]
        [InlineData(120f, 340f, 400f, 42f, 0.4f, 141.176f, 16.8f, 25.2f)] // band = top 40 %, HP visible below
        [InlineData(900f, 340f, 400f, 42f, 0.4f, 400f, 16.8f, 25.2f)]     // over max: clamped width
        [InlineData(0f, 340f, 400f, 42f, 0.4f, 0f, 0f, 42f)]              // no shield: nothing
        [InlineData(50f, 100f, 400f, 42f, 2f, 200f, 42f, 0f)]             // share clamped to 1
        public void ShieldBandRect(float shield, float max, float ww, float wh, float share, float w, float h, float y)
        {
            HudMath.ShieldBand(shield, max, ww, wh, share, out var bx, out var by, out var bw, out var bh);
            Assert.Equal(0f, bx);
            Assert.Equal(w, bw, 2);
            Assert.Equal(h, bh, 2);
            Assert.Equal(y, by, 2);
            Assert.True(by + bh <= wh + 0.001f);
        }

        [Fact]
        public void StatusCellKeepsThemeMinimum() => Assert.Equal(60f, HudMath.StatusCell(60f, 0.6f, 20f, 10f, 3f));
    }

    // HUD food cell tooltip (0.25.49): current / max per pool, regen per second, time left mm:ss.
    public class FoodTooltipTests
    {
        [Fact]
        public void LinesForAPartlyEatenFood()
        {
            // Cooked meat-like food: 30 hp / 10 sta max, decayed; m_foodRegen 2 per 10 s tick = 0.2 hp/s; 755.2 s left.
            var t = HudMath.FoodText(26.6f, 30f, 8.9f, 10f, 0f, 0f, 2f / 10f, 755.2f, "/s", "#H", "#S", "#E", "#R");
            Assert.Equal("$item_food_health: <color=#H>27 / 30</color>\n" +
                "$item_food_stamina: <color=#S>9 / 10</color>\n" +
                "$item_food_regen: <color=#R>0.2 hp/s</color>\n" +
                "$item_food_duration: <color=#R>12:36</color>", t);
        }

        [Fact]
        public void EitrShownOnlyWhenTheFoodGivesIt()
        {
            Assert.Contains("$item_food_eitr: <color=#E>40 / 60</color>", HudMath.FoodText(10f, 20f, 5f, 10f, 40f, 60f, 0f, 1f, "/s", "#H", "#S", "#E", "#R"));
            Assert.DoesNotContain("$item_food_regen", HudMath.FoodText(10f, 20f, 5f, 10f, 40f, 60f, 0f, 1f, "/s", "#H", "#S", "#E", "#R"));
        }

        [Theory]
        [InlineData(0f, "00:00")]
        [InlineData(-3f, "00:00")]
        [InlineData(0.2f, "00:01")]
        [InlineData(59f, "00:59")]
        [InlineData(3600f, "60:00")]
        public void ClockRoundsUp(float seconds, string expected) => Assert.Equal(expected, HudMath.FoodClock(seconds));
    }
}
