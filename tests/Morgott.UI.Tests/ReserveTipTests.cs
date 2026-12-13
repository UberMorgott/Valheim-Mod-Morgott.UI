using Morgott.UI.PlayerHud;
using Xunit;

namespace Morgott.UI.Tests
{
    // Reserve tooltip of the strip bars (HudStrip.ReserveTooltip) and its stats-window twin: shown only when reserved.
    public class ReserveTipTests
    {
        [Theory]
        [InlineData(0f, 0f, false)]
        [InlineData(0.2f, 0.2f, false)]
        [InlineData(0.3f, 0.2f, true)]
        [InlineData(40f, 0f, true)]
        [InlineData(0f, 25f, true)]
        [InlineData(-5f, 0.4f, false)]
        [InlineData(float.NaN, 30f, false)]
        public void ShownOnlyWhenSomethingIsReserved(float auras, float summons, bool shown) =>
            Assert.Equal(shown, HudMath.ReserveShown(auras, summons));

        [Fact]
        public void TextListsAvailableAndEachNonZeroPart()
        {
            Assert.Equal("Available: 120 / 200\nAuras: 50\nSummons: 30",
                HudMath.ReserveText(120f, 200f, 50f, 30f, "Available", "Auras", "Summons"));
            Assert.Equal("Available: 150 / 200\nSummons: 50",
                HudMath.ReserveText(149.6f, 200.2f, 0.2f, 50f, "Available", "Auras", "Summons"));
        }

        [Theory]
        [InlineData(Morgott.Core.Theme.PoolEnergyShield, "$ui_stats_es")]
        [InlineData(Morgott.Core.Theme.PoolHealth, "$ui_stats_health")]
        [InlineData("stamina", "$ui_stats_stamina")]
        [InlineData(Morgott.Core.Theme.PoolEitr, "$ui_stats_eitr")]
        public void TopicKeyMapsEveryPoolIncludingEnergyShield(string pool, string key) =>
            Assert.Equal(key, HudMath.ReserveTopicKey(pool));

        [Theory]
        [InlineData(true, true, false, Morgott.Core.Theme.PoolEnergyShield)]   // CI with reserved ES
        [InlineData(true, false, false, Morgott.Core.Theme.PoolEnergyShield)]  // CI without reserve
        [InlineData(false, true, false, Morgott.Core.Theme.PoolEnergyShield)]  // non-CI Eitr Bulwark reserving ES
        [InlineData(false, false, true, Morgott.Core.Theme.PoolHealth)]        // Blood Magic reserving HP
        [InlineData(false, true, true, Morgott.Core.Theme.PoolHealth)]         // HP reserve takes precedence if both
        [InlineData(false, false, false, Morgott.Core.Theme.PoolHealth)]       // plain HP bar
        public void MainBarTooltipPoolSelectsEsForCiAndNonCiBulwark(bool esMain, bool esRes, bool hpRes, string expected) =>
            Assert.Equal(expected, HudMath.MainBarTooltipPool(esMain, esRes, hpRes));
    }
}
