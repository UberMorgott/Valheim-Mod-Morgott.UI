using System;

namespace Morgott.UI.MapScreen
{
    // Pure prefab -> embedded resource mapping for per-ship map pin icons (linked into Morgott.UI.Tests).
    public static class ShipIconMath
    {
        private const string CloneSuffix = "(Clone)";

        public static string ResourceName(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName)) return null;
            var name = prefabName.Trim();
            if (name.EndsWith(CloneSuffix, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - CloneSuffix.Length).Trim();
            if (string.Equals(name, "Raft", StringComparison.OrdinalIgnoreCase)) return "Morgott.UI.Ships.ship_raft.png";
            if (string.Equals(name, "Karve", StringComparison.OrdinalIgnoreCase)) return "Morgott.UI.Ships.ship_karve.png";
            if (string.Equals(name, "VikingShip", StringComparison.OrdinalIgnoreCase)) return "Morgott.UI.Ships.ship_longship.png";
            if (string.Equals(name, "VikingShip_Ashlands", StringComparison.OrdinalIgnoreCase)) return "Morgott.UI.Ships.ship_drakkar.png";
            return null;
        }
    }
}
