using System.IO;
using Morgott.UI.MapScreen;
using Xunit;

namespace Morgott.UI.Tests
{
    public class ShipIconsTests
    {
        private static string ShipAssets()
        {
            var d = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Morgott.UI.sln"))) d = d.Parent;
            return Path.Combine(d!.FullName, "src", "Morgott.UI", "Assets", "Ships");
        }

        [Theory]
        [InlineData("Raft", "Morgott.UI.Ships.ship_raft.png")]
        [InlineData("Karve", "Morgott.UI.Ships.ship_karve.png")]
        [InlineData("VikingShip", "Morgott.UI.Ships.ship_longship.png")]
        [InlineData("VikingShip_Ashlands", "Morgott.UI.Ships.ship_drakkar.png")]
        [InlineData("Raft(Clone)", "Morgott.UI.Ships.ship_raft.png")]
        [InlineData("Karve(Clone)", "Morgott.UI.Ships.ship_karve.png")]
        [InlineData("VikingShip(Clone)", "Morgott.UI.Ships.ship_longship.png")]
        [InlineData("VikingShip_Ashlands(Clone)", "Morgott.UI.Ships.ship_drakkar.png")]
        [InlineData("  karve (clone)  ", "Morgott.UI.Ships.ship_karve.png")]
        [InlineData("VIKINGSHIP", "Morgott.UI.Ships.ship_longship.png")]
        [InlineData("UnknownShip", null)]
        [InlineData("", null)]
        [InlineData("   ", null)]
        [InlineData("(Clone)", null)]
        [InlineData(null, null)]
        public void ResourceNameMapsKnownShipPrefabs(string prefab, string expected) =>
            Assert.Equal(expected, ShipIconMath.ResourceName(prefab));

        [Theory]
        [InlineData("ship_raft.png")]
        [InlineData("ship_karve.png")]
        [InlineData("ship_longship.png")]
        [InlineData("ship_drakkar.png")]
        public void ShipAssetPngsExistAndAre128x128(string file)
        {
            var path = Path.Combine(ShipAssets(), file);
            Assert.True(File.Exists(path), path);
            var png = File.ReadAllBytes(path);
            int Be(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
            Assert.Equal(128, Be(16));
            Assert.Equal(128, Be(20));
        }
    }
}
