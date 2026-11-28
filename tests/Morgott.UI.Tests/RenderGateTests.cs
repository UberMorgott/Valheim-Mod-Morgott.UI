using System.Linq;
using Morgott.UI.Restyle;
using Xunit;

namespace Morgott.UI.Tests
{
    // Overdraw track: hidden = not rendered (RenderGate ledger, fade floor, cover geometry).
    public class RenderGateTests
    {
        // A destroyed (disabled) gate canvas left its subtree undrawn for good (Vaettir boss bar segments / despawn bar
        // after Tab, 2026-11-03): the gate re-enables the canvas it added, never destroys it.
        [Fact]
        public void GateNeverDestroysItsCanvas()
        {
            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "Morgott.UI.sln"))) d = d.Parent;
            var src = System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, "src", "Morgott.UI", "Restyle", "RenderGate.cs"));
            Assert.DoesNotContain("Destroy", src.Split('\n').Where(l => !l.TrimStart().StartsWith("//")).Aggregate("", (a, l) => a + l));
        }

        // Prewarmed inactive panels under m_inventoryRoot (e.g. AB_BackpackPanel) have not run UIGroupHandler.Awake()
        // yet: attaching a CanvasGroup in FullWindow.Apply would bind m_canvasGroup and break them on later activation.
        [Fact]
        public void FullWindowSkipsInactiveRootChildrenBeforeAddingCanvasGroup()
        {
            var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "Morgott.UI.sln"))) d = d.Parent;
            var src = System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, "src", "Morgott.UI", "InventoryScreen", "FullWindow.cs"));
            var code = string.Join("\n", src.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
            var apply = code.IndexOf("private static void Apply(", System.StringComparison.Ordinal);
            var skip = code.IndexOf("if (!child.gameObject.activeSelf) continue;", apply, System.StringComparison.Ordinal);
            var add = code.IndexOf("AddComponent<CanvasGroup>()", apply, System.StringComparison.Ordinal);
            Assert.True(apply >= 0 && skip > apply && add > skip, "FullWindow.Apply must skip !child.gameObject.activeSelf before AddComponent<CanvasGroup>()");
            Assert.Equal(add, code.IndexOf("AddComponent<CanvasGroup>()", System.StringComparison.Ordinal));
        }

        [Fact]
        public void FadeWritesEndValuesAtOnceAndStepsAtMost60Hz()
        {
            const float step = RenderGateMath.FadeWriteInterval;
            Assert.True(RenderGateMath.FadeWrite(0.9f, 1f, 1f, 0f));        // reached the target: written the same frame
            Assert.True(RenderGateMath.FadeWrite(0.1f, 0f, 0f, 0f));        // faded out: written (park reads 0)
            Assert.False(RenderGateMath.FadeWrite(0.2f, 0.25f, 1f, step * 0.5f)); // fast frames: held under one 60 Hz period
            Assert.True(RenderGateMath.FadeWrite(0.2f, 0.25f, 1f, step));   // 60 fps and slower: every frame
            Assert.False(RenderGateMath.FadeWrite(1f, 1f, 1f, 10f));        // settled: no write
            Assert.True(RenderGateMath.FadeWrite(0f, 0.05f, 1f, float.PositiveInfinity)); // first step of an open
        }
        [Fact]
        public void FirstOwnerConcealsLastOwnerReveals()
        {
            var l = new GateLedger<int>();
            Assert.Equal(GateLedger<int>.Change.Concealed, l.Set(1, "fullwindow", true));
            Assert.Equal(GateLedger<int>.Change.None, l.Set(1, "cover", true));
            Assert.Equal(GateLedger<int>.Change.None, l.Set(1, "fullwindow", false));
            Assert.True(l.Has(1));
            Assert.Equal(GateLedger<int>.Change.Revealed, l.Set(1, "cover", false));
            Assert.False(l.Has(1));
        }

        [Fact]
        public void RepeatedWritesAreNoChange()
        {
            var l = new GateLedger<int>();
            l.Set(7, "fade", true);
            Assert.Equal(GateLedger<int>.Change.None, l.Set(7, "fade", true));
            Assert.Equal(GateLedger<int>.Change.None, l.Set(8, "fade", false)); // never held
            Assert.Equal(GateLedger<int>.Change.Revealed, l.Set(7, "fade", false));
            Assert.Equal(GateLedger<int>.Change.None, l.Set(7, "fade", false));
        }

        [Fact]
        public void ReleaseAllRevealsOnlyKeysNoOtherOwnerHolds()
        {
            var l = new GateLedger<int>();
            l.Set(1, "cover", true);
            l.Set(2, "cover", true);
            l.Set(2, "largemap", true);
            var revealed = l.ReleaseAll("cover");
            Assert.Equal(new[] { 1 }, revealed.ToArray());
            Assert.True(l.Holds(2, "largemap"));
            Assert.False(l.Holds(2, "cover"));
            Assert.Equal(1, l.Count);
        }

        [Theory]
        [InlineData(0f, true)]
        [InlineData(0.0005f, true)]
        [InlineData(0.001f, true)]
        [InlineData(0.002f, false)]
        [InlineData(1f, false)]
        [InlineData(float.NaN, true)]
        public void FadedOutMeansGated(float alpha, bool gated) => Assert.Equal(gated, RenderGateMath.Concealed(alpha));

        [Fact]
        public void InsideNeedsAllFourEdgesWithinTolerance()
        {
            Assert.True(RenderGateMath.Inside(0, 0, 100, 100, 10, 10, 90, 90, 0f));
            Assert.True(RenderGateMath.Inside(0, 0, 100, 100, -0.4f, 0, 100.4f, 100, 0.5f));
            Assert.False(RenderGateMath.Inside(0, 0, 100, 100, -1f, 10, 90, 90, 0.5f));
            Assert.False(RenderGateMath.Inside(0, 0, 100, 100, 10, 10, 90, 101f, 0.5f));
        }

        [Fact]
        public void OverlapExcludesTouchingEdges()
        {
            Assert.True(RenderGateMath.Overlaps(0, 0, 100, 100, 99, 99, 120, 120));
            Assert.False(RenderGateMath.Overlaps(0, 0, 100, 100, 100, 0, 120, 100));
        }
    }
}
