using System;
using System.Collections.Generic;
using Morgott.Core;
using UnityEngine;

namespace Morgott.UI.MapScreen
{
    // Core IShipIcons: per-ship minimap pin icons (Assets\Ships\ship_*.png), lazy-loaded and cached per resource.
    public sealed class ShipIcons : IShipIcons
    {
        public static readonly ShipIcons Instance = new ShipIcons();
        private readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>(StringComparer.Ordinal);

        public Sprite Legend => Get("VikingShip");

        public Sprite Get(string prefabName)
        {
            var resource = ShipIconMath.ResourceName(prefabName);
            if (resource == null) return null;
            if (_cache.TryGetValue(resource, out var cached)) return cached;
            var spriteName = "UI_ShipIcon_" + resource;
            var tex = Icons.ModStatusIcons.LoadEmbedded(resource, spriteName);
            Sprite sprite = null;
            if (tex)
            {
                sprite = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = spriteName;
            }
            _cache[resource] = sprite;
            return sprite;
        }
    }
}
