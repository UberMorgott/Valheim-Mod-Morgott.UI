using System;
using System.Collections;
using UnityEngine;

namespace Morgott.UI.MapScreen
{
    // One row of the large map's МЕТКИ filter list (docs\biome-overlay-design.md "Pin types in the filter list"): its
    // [Map Filters] config key, name token and the Minimap.PinType values it shows / hides together.
    public sealed class FilterRow
    {
        public readonly string Key, NameToken;
        public readonly Minimap.PinType[] Types;

        public FilterRow(string key, string nameToken, params Minimap.PinType[] types)
        {
            Key = key;
            NameToken = nameToken;
            Types = types;
        }
    }

    // Unity-light map filter / biome overlay math (linked into Morgott.UI.Tests).
    public static class MapFilterMath
    {
        // Portal pins of Morgott.Patcher (Core contract): their own row, apart from caves (Icon4).
        public const Minimap.PinType Portal = (Minimap.PinType)Morgott.Core.Contracts.PortalPinType;

        // The companion pin of Morgott.Summons (Core contract, Core 0.12.0): its own row, gold paw (MinimapAdapter.PetPaw).
        public const Minimap.PinType Pet = (Minimap.PinType)Morgott.Core.Contracts.PetPinType;

        // Ship pins of Morgott.Patcher (Core contract, Core 0.40.1): their own row, longship icon (MinimapAdapter.ShipLegend).
        public const Minimap.PinType Ship = (Minimap.PinType)Morgott.Core.Contracts.ShipPinType;

        // Not rows: None (never drawn), Player (ИГРОКИ section). Mod types (Epic Loot) come from their own buttons.
        public static readonly FilterRow[] Rows =
        {
            new FilterRow("Fire", "$ui_pin_icon0", Minimap.PinType.Icon0),
            new FilterRow("Home", "$ui_pin_icon1", Minimap.PinType.Icon1),
            new FilterRow("Hammer", "$ui_pin_icon2", Minimap.PinType.Icon2),
            new FilterRow("Dot", "$ui_pin_icon3", Minimap.PinType.Icon3),
            new FilterRow("Cave", "$ui_pin_icon4", Minimap.PinType.Icon4),
            new FilterRow("Portal", "$ui_pin_portal", Portal),
            new FilterRow("Pet", "$ui_pin_pet", Pet),
            new FilterRow("Ship", "$ui_pin_ship", Ship),
            new FilterRow("Death", "$ui_pin_death", Minimap.PinType.Death),
            new FilterRow("Boss", "$ui_pin_boss", Minimap.PinType.Boss),
            new FilterRow("Bed", "$ui_pin_bed", Minimap.PinType.Bed),
            new FilterRow("Event", "$ui_pin_event", Minimap.PinType.RandomEvent, Minimap.PinType.EventArea),
            new FilterRow("Hildir", "$ui_pin_hildir", Minimap.PinType.Hildir1, Minimap.PinType.Hildir2, Minimap.PinType.Hildir3),
            new FilterRow("Memorial", "$ui_pin_memorial", Minimap.PinType.Memorial),
            new FilterRow("Shout", "$ui_pin_shout", Minimap.PinType.Shout),
            new FilterRow("Ping", "$ui_pin_ping", Minimap.PinType.Ping),
        };

        // The row exists on this map: one of its types is inside m_visibleIconTypes, and Patcher-owned rows (Portal, Ship)
        // require Morgott.Patcher so Summons + EpicLoot growing m_visibleIconTypes past 101/102 cannot collide with them.
        public static bool Present(bool[] visible, FilterRow row) => Present(visible, row, hasPatcher: true);

        public static bool Present(bool[] visible, FilterRow row, bool hasPatcher)
        {
            if (!hasPatcher && IsPatcherRow(row)) return false;
            foreach (var t in row.Types)
                if ((int)t >= 0 && (int)t < visible.Length) return true;
            return false;
        }

        public static bool IsPatcherRow(FilterRow row)
        {
            foreach (var t in row.Types)
                if (t == Portal || t == Ship) return true;
            return false;
        }

        // Shown = any of its types visible (vanilla AddPin re-shows a single hidden type, Minimap.cs:2346).
        public static bool Shown(bool[] visible, FilterRow row)
        {
            foreach (var t in row.Types)
                if ((int)t >= 0 && (int)t < visible.Length && visible[(int)t]) return true;
            return false;
        }

        // Writes the row state into the array; true when anything changed.
        public static bool Apply(bool[] visible, FilterRow row, bool on)
        {
            var changed = false;
            foreach (var t in row.Types)
            {
                var i = (int)t;
                if (i < 0 || i >= visible.Length || visible[i] == on) continue;
                visible[i] = on;
                changed = true;
            }
            return changed;
        }

        // Valid BepInEx config key for a mod filter button outside Epic Loot's Bounties / TreasureMaps.
        public static string ModFilterKey(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var s = name.Replace("(Clone)", "").Trim();
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var ch in s)
                if (ch != '=' && ch != '\n' && ch != '\r' && ch != '\t' && ch != '\\' && ch != '"' && ch != '\'' && ch != '[' && ch != ']')
                    sb.Append(ch);
            var key = sb.ToString().Trim();
            return key.Length > 0 ? key : null;
        }

        // Depth counter around Minimap.AddPin: ToggleIconFilter is suppressed while AddPin runs so background / synced pins
        // and unconfirmed ShowPinNameInput pins never unhide filters; a confirmed named pin unhides in OnPinTextEntered.
        private static int _addingPin;

        public static void EnterAddPin() => _addingPin++;
        public static void ExitAddPin() { if (_addingPin > 0) _addingPin--; }
        public static bool AllowToggleFilter => _addingPin == 0;

        public static bool ShouldUnhideConfirmedPin(bool[] visible, Minimap.PinType type, string text) =>
            !string.IsNullOrWhiteSpace(text) && visible != null && (int)type >= 0 && (int)type < visible.Length && !visible[(int)type];

        // Grace window after opening the large map so stale click timers or same-frame JoyButtonA release cannot place a pin.
        public const float OpenPinGraceSeconds = 0.35f;
        private static float _largeMapOpenedAt = float.NegativeInfinity;

        public static void NoteLargeMapOpened(float now) => _largeMapOpenedAt = now;
        public static void ResetLargeMapOpened() => _largeMapOpenedAt = float.NegativeInfinity;
        public static bool AllowAutoPinAfterOpen(float now) => AllowAutoPinAfterOpen(now, _largeMapOpenedAt);
        public static bool AllowAutoPinAfterOpen(float now, float openedAt, float graceSeconds = OpenPinGraceSeconds) =>
            float.IsNegativeInfinity(openedAt) || now - openedAt >= graceSeconds;

        // ---------------------------------------------------------------- biome overlay

        // Legend / colour order. Ocean has no entry (transparent).
        public static readonly Heightmap.Biome[] Biomes =
        {
            Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain,
            Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth,
        };

        // Grid id of a biome: 1 + its index in Biomes, 0 = ocean / none / unknown flag.
        public static byte Id(Heightmap.Biome biome)
        {
            var i = Array.IndexOf(Biomes, biome);
            return (byte)(i < 0 ? 0 : i + 1);
        }

        // Grid id of a map texel: underwater terrain (vanilla's map shows water there) is ocean whatever GetBiome says - its
        // ocean test is a base-height contour, so shallow sea came back as meadows and drew fill + outline rings over water.
        public static byte GridId(Heightmap.Biome biome, float height, float waterLevel) => height < waterLevel ? (byte)0 : Id(biome);

        // Theme token of a biome's overlay colour, its vanilla localisation key (EnvMan / MessageHud names).
        public static string ColorToken(Heightmap.Biome biome) => "color.map.biome." + BiomeSlug(biome);
        public static string NameKey(Heightmap.Biome biome) => "$biome_" + BiomeSlug(biome);

        private static string BiomeSlug(Heightmap.Biome biome)
        {
            switch (biome)
            {
                case Heightmap.Biome.None: return "none";
                case Heightmap.Biome.Meadows: return "meadows";
                case Heightmap.Biome.Swamp: return "swamp";
                case Heightmap.Biome.Mountain: return "mountain";
                case Heightmap.Biome.BlackForest: return "blackforest";
                case Heightmap.Biome.Plains: return "plains";
                case Heightmap.Biome.AshLands: return "ashlands";
                case Heightmap.Biome.DeepNorth: return "deepnorth";
                case Heightmap.Biome.Ocean: return "ocean";
                case Heightmap.Biome.Mistlands: return "mistlands";
                case Heightmap.Biome.All: return "all";
                default: return ((int)biome).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        // Pixel on a biome border, one side only so the texture line is one texel wide (Codex review 2): a 4-neighbour
        // inside the grid is a lower land id. Coasts are no border (the fill ramps out instead); ocean pixels never are.
        public static bool Border(byte[] ids, int size, int x, int y)
        {
            var id = ids[y * size + x];
            return id != 0 && (x > 0 && Lower(ids[y * size + x - 1], id)
                || x < size - 1 && Lower(ids[y * size + x + 1], id)
                || y > 0 && Lower(ids[(y - 1) * size + x], id)
                || y < size - 1 && Lower(ids[(y + 1) * size + x], id));
        }

        private static bool Lower(byte neighbour, byte id) => neighbour != 0 && neighbour < id;

        // Tent-weighted explored land around a texel: W = weight (0..81), R/G/B = weighted palette colour sums.
        public struct Mix
        {
            public int W, R, G, B;
        }

        // Land = ids where the texel is explored (by anyone), 0 elsewhere - the mask the fill blends over. Read from the
        // explored bits on the fly: no per-texel land copy is kept on the managed heap.
        public static Mix LandMix(byte[] ids, BitArray explored, BitArray others, int size, Color32[] palette, int x, int y)
        {
            var m = new Mix();
            for (var dy = -Rad; dy <= Rad; dy++)
            {
                var py = y + dy;
                if (py < 0 || py >= size) continue;
                for (var dx = -Rad; dx <= Rad; dx++)
                {
                    var px = x + dx;
                    if (px < 0 || px >= size) continue;
                    var i = py * size + px;
                    var id = ids[i];
                    if (id == 0 || id > palette.Length || !Seen(explored, others, i)) continue;
                    var c = palette[id - 1];
                    var k = Tent(dx) * Tent(dy);
                    m.W += k;
                    m.R += c.r * k;
                    m.G += c.g * k;
                    m.B += c.b * k;
                }
            }
            return m;
        }

        // Overlay pixel under the soft fog tint fogA (FogAlpha). Unexplored: the fog tint alone (fog of war: unexplored
        // biomes never show; fog.a = 0 = no tint). Explored: the tent-weighted colour of the explored land around it at
        // fill x W / 81, so coasts, biome edges, single-texel specks and the explored edge blend over ~4 texels instead
        // of stepping per 12 m texel. outline > 0: a border texel is its own biome colour at the outline alpha (the
        // zoomed-out outline texture; the fill texture passes 0).
        public static Color32 Pixel(byte[] ids, int size, int x, int y, bool seen, Mix m, byte fogA, Color32[] palette, byte fill, byte outline, Color32 fog)
        {
            var tint = new Color32(fog.r, fog.g, fog.b, fogA); // ocean / unexplored: fog colour kept for the bilinear edge
            if (!seen) return tint;
            var id = ids[y * size + x];
            if (outline > 0 && id != 0 && id <= palette.Length && Border(ids, size, x, y))
            {
                var o = palette[id - 1];
                o.a = outline;
                return Over(tint, o);
            }
            if (m.W == 0) return tint;
            var c = new Color32((byte)((m.R + m.W / 2) / m.W), (byte)((m.G + m.W / 2) / m.W), (byte)((m.B + m.W / 2) / m.W), (byte)((fill * m.W + Tent2 / 2) / Tent2));
            return Over(tint, c);
        }

        // Straight-alpha "a over b".
        public static Color32 Over(Color32 a, Color32 b)
        {
            if (a.a == 0) return b;
            if (a.a == 255 || b.a == 0) return a;
            var under = b.a * (255 - a.a) / 255f;
            var oa = a.a + under;
            return new Color32((byte)Mathf.RoundToInt((a.r * a.a + b.r * under) / oa), (byte)Mathf.RoundToInt((a.g * a.a + b.g * under) / oa),
                (byte)Mathf.RoundToInt((a.b * a.a + b.b * under) / oa), (byte)Mathf.RoundToInt(oa));
        }

        // Soft edges: a 5x5 tent (weights 1-2-3-2-1 per axis, Tent2 = 81 in all). Fog = unexplored share (outside the
        // grid counts as unexplored). Vanilla's _FogTex edge is soft in its shader; binary per-texel tint / fill drew
        // 12 m stair steps once a texel spans several screen pixels.
        private const int Rad = 2, Tent1 = 9, Tent2 = Tent1 * Tent1;

        private static int Tent(int d) => Rad + 1 - Math.Abs(d);

        private static bool Unseen(int size, BitArray explored, BitArray others, int x, int y) =>
            x < 0 || y < 0 || x >= size || y >= size || !Seen(explored, others, y * size + x);

        private static byte Scale(byte a, int s) => (byte)((a * s + Tent2 / 2) / Tent2);

        // Fog alpha of a texel = a x unexplored tent share.
        public static byte FogAlpha(BitArray explored, BitArray others, int size, int x, int y, byte a)
        {
            if (a == 0) return 0;
            var s = 0;
            for (var dy = -Rad; dy <= Rad; dy++)
                for (var dx = -Rad; dx <= Rad; dx++)
                    if (Unseen(size, explored, others, x + dx, y + dy)) s += Tent(dx) * Tent(dy);
            return Scale(a, s);
        }

        // FogAlpha of every texel (separable, same integers).
        public static void FogAlphas(BitArray explored, BitArray others, int size, byte a, byte[] into)
        {
            if (a == 0) { Array.Clear(into, 0, size * size); return; }
            var row = new int[size * size];
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var s = 0;
                    for (var d = -Rad; d <= Rad; d++)
                        if (Unseen(size, explored, others, x + d, y)) s += Tent(d);
                    row[y * size + x] = s;
                }
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var s = 0;
                    for (var d = -Rad; d <= Rad; d++)
                    {
                        var py = y + d;
                        s += Tent(d) * (py < 0 || py >= size ? Tent1 : row[py * size + x]);
                    }
                    into[y * size + x] = Scale(a, s);
                }
        }

        // Both overlay textures from the biome ids, the explored bits (Minimap.m_explored / m_exploredOthers, index
        // y * size + x) and their FogAlphas, one land mix per texel. Writes the band of rows y0 .. y0 + rows.Length / size
        // into outlineRows / fillRows (row y0 at index 0): the caller streams bands into the texture's own pixel data.
        public static void Compose(byte[] ids, int size, BitArray explored, BitArray others, byte[] fogA, Color32[] palette, byte fill, byte outline, Color32 fog, int y0, Color32[] outlineRows, Color32[] fillRows)
        {
            var y1 = y0 + outlineRows.Length / size;
            for (var y = y0; y < y1; y++)
                for (var x = 0; x < size; x++)
                {
                    var i = y * size + x;
                    var seen = Seen(explored, others, i);
                    var m = seen ? LandMix(ids, explored, others, size, palette, x, y) : default;
                    var o = i - y0 * size;
                    outlineRows[o] = Pixel(ids, size, x, y, seen, m, fogA[i], palette, fill, outline, fog);
                    fillRows[o] = Pixel(ids, size, x, y, seen, m, fogA[i], palette, fill, 0, fog);
                }
        }

        // Texels whose FogAlpha / LandMix / Pixel change when texel (x, y) gets explored: its 5x5 neighbourhood.
        public const int FogReach = Rad;

        // More newly explored texels than this in one frame (a map table, a shared map arriving) recompose the overlay on
        // the worker instead of redrawing each neighbourhood on the main thread.
        public const int ExploreBurst = 1024;

        // Fog texture red byte (Minimap.Explore clears red, Minimap.cs:1857-1868; Reset / ResetAndExplore white, :1899):
        // merged = texels explored by others (green cleared, ExploreOthers :1914-1929) render like own exploration.
        public static byte FogRed(bool explored, bool others, bool merged) => explored || merged && others ? (byte)0 : (byte)255;

        // Bit i of a BitArray copied to int words (BitArray.CopyTo(int[]): bit i = word i / 32, bit i % 32).
        public static bool Bit(int[] words, int i) => (words[i >> 5] >> (i & 31) & 1) != 0;

        // One biome border segment in texel-corner lattice units (texel (x, y) spans [x, x + 1) x [y, y + 1)); Id = the
        // colour's biome.
        public struct Segment
        {
            public float X0, Y0, X1, Y1;
            public byte Id;
        }

        private static bool Seen(BitArray explored, BitArray others, int i) => explored[i] || others[i];

        // Marching squares over the texel-centre grid inside the window [x0, x1) x [y0, y1): each 2x2 cell of texel
        // centres puts a line point on every cell edge whose two texels are explored land of different contour ids
        // (never against ocean - coasts are the fill ramp - and never against fog). Two points: one segment between them
        // (straight, or a 45-degree diagonal across the corner instead of a stair step); 1, 3 or 4: spokes to the cell
        // centre. Colour = the higher id of the first crossing. Straight segments continuing one another along a row
        // merge. Stops at max segments (returns false: too many, caller falls back to the outline texture).
        public static bool Segments(byte[] ids, int size, BitArray explored, BitArray others, int x0, int y0, int x1, int y1, int max, System.Collections.Generic.List<Segment> into)
        {
            into.Clear();
            x0 = Mathf.Clamp(x0, 0, size - 1);
            y0 = Mathf.Clamp(y0, 0, size - 1);
            x1 = Mathf.Clamp(x1, x0, size - 1);
            y1 = Mathf.Clamp(y1, y0, size - 1);
            var cols = x1 - x0 + 1;
            if (cols <= 1 || y1 <= y0) return true;
            var rowA = new byte[cols];
            var rowB = new byte[cols];
            FillContourRow(ids, size, explored, others, x0, cols, y0, rowA);
            for (var cy = y0; cy < y1; cy++)
            {
                FillContourRow(ids, size, explored, others, x0, cols, cy + 1, rowB);
                if (!EmitRow(rowA, rowB, x0, cy, x1 - x0, max, into)) return false;
                var tmp = rowA; rowA = rowB; rowB = tmp;
            }
            return true;
        }

        // Fast thread-safe overload operating on int[] word snapshots of BitArray (BitArray.CopyTo(int[], 0)).
        // Uses a 2-row rolling contour cache so ContourId is evaluated once per texel instead of 4x.
        public static bool Segments(byte[] ids, int size, int[] exploredWords, int[] othersWords, int x0, int y0, int x1, int y1, int max, System.Collections.Generic.List<Segment> into)
        {
            into.Clear();
            x0 = Mathf.Clamp(x0, 0, size - 1);
            y0 = Mathf.Clamp(y0, 0, size - 1);
            x1 = Mathf.Clamp(x1, x0, size - 1);
            y1 = Mathf.Clamp(y1, y0, size - 1);
            var cols = x1 - x0 + 1;
            if (cols <= 1 || y1 <= y0) return true;
            var rowA = new byte[cols];
            var rowB = new byte[cols];
            FillContourRowWords(ids, size, exploredWords, othersWords, x0, cols, y0, rowA);
            for (var cy = y0; cy < y1; cy++)
            {
                FillContourRowWords(ids, size, exploredWords, othersWords, x0, cols, cy + 1, rowB);
                if (!EmitRow(rowA, rowB, x0, cy, x1 - x0, max, into)) return false;
                var tmp = rowA; rowA = rowB; rowB = tmp;
            }
            return true;
        }

        private static void FillContourRow(byte[] ids, int size, BitArray explored, BitArray others, int x0, int cols, int y, byte[] dst)
        {
            var rowBase = y * size;
            var interiorY = y > 0 && y < size - 1;
            for (var k = 0; k < cols; k++)
            {
                var x = x0 + k;
                var i = rowBase + x;
                if (!explored[i] && !others[i]) { dst[k] = 0; continue; }
                var id = ids[i];
                if (id == 0 || !interiorY || x <= 0 || x >= size - 1) { dst[k] = id; continue; }
                var n = ids[i - 1];
                dst[k] = n != 0 && n != id && ids[i + 1] == n && ids[i - size] == n && ids[i + size] == n ? n : id;
            }
        }

        private static void FillContourRowWords(byte[] ids, int size, int[] exploredWords, int[] othersWords, int x0, int cols, int y, byte[] dst)
        {
            var rowBase = y * size;
            var interiorY = y > 0 && y < size - 1;
            for (var k = 0; k < cols; k++)
            {
                var x = x0 + k;
                var i = rowBase + x;
                var word = i >> 5;
                if ((((exploredWords[word] | othersWords[word]) >> (i & 31)) & 1) == 0) { dst[k] = 0; continue; }
                var id = ids[i];
                if (id == 0 || !interiorY || x <= 0 || x >= size - 1) { dst[k] = id; continue; }
                var n = ids[i - 1];
                dst[k] = n != 0 && n != id && ids[i + 1] == n && ids[i - size] == n && ids[i + size] == n ? n : id;
            }
        }

        private static bool EmitRow(byte[] rowA, byte[] rowB, int x0, int cy, int cellCols, int max, System.Collections.Generic.List<Segment> into)
        {
            for (var k = 0; k < cellCols; k++)
            {
                // Corners: a = (cx, cy), b = (cx + 1, cy), c = (cx + 1, cy + 1), d = (cx, cy + 1).
                var a = rowA[k];
                var b = rowA[k + 1];
                var c = rowB[k + 1];
                var d = rowB[k];
                if (a == b && b == c && c == d) continue; // fast-path uniform cell (majority of the map)
                var cx = x0 + k;
                float px0 = 0f, py0 = 0f, px1 = 0f, py1 = 0f, px2 = 0f, py2 = 0f, px3 = 0f, py3 = 0f;
                var n = 0;
                byte colour = 0;
                if (Cross(a, b, ref colour)) { px0 = cx + 1f; py0 = cy + 0.5f; n = 1; }
                if (Cross(b, c, ref colour))
                {
                    if (n == 0) { px0 = cx + 1.5f; py0 = cy + 1f; }
                    else { px1 = cx + 1.5f; py1 = cy + 1f; }
                    n++;
                }
                if (Cross(c, d, ref colour))
                {
                    if (n == 0) { px0 = cx + 1f; py0 = cy + 1.5f; }
                    else if (n == 1) { px1 = cx + 1f; py1 = cy + 1.5f; }
                    else { px2 = cx + 1f; py2 = cy + 1.5f; }
                    n++;
                }
                if (Cross(d, a, ref colour))
                {
                    if (n == 0) { px0 = cx + 0.5f; py0 = cy + 1f; }
                    else if (n == 1) { px1 = cx + 0.5f; py1 = cy + 1f; }
                    else if (n == 2) { px2 = cx + 0.5f; py2 = cy + 1f; }
                    else { px3 = cx + 0.5f; py3 = cy + 1f; }
                    n++;
                }
                if (n == 0) continue;
                if (n == 2)
                {
                    if (!Add(into, max, px0, py0, px1, py1, colour)) return false;
                }
                else
                {
                    var mx = cx + 1f;
                    var my = cy + 1f;
                    if (!Add(into, max, px0, py0, mx, my, colour)) return false;
                    if (n >= 2 && !Add(into, max, px1, py1, mx, my, colour)) return false;
                    if (n >= 3 && !Add(into, max, px2, py2, mx, my, colour)) return false;
                    if (n >= 4 && !Add(into, max, px3, py3, mx, my, colour)) return false;
                }
            }
            return true;
        }

        // Spatial 64-texel tile index over marching-squares segments (flat CSR layout: TileStarts + Binned).
        // Each segment is stored once in the tile of its (minX, minY) anchor, and MaxSpanX/MaxSpanY pad the lower query
        // bound so any segment overlapping [visX0..visX1] x [visY0..visY1] is visited exactly once without duplicates.
        public sealed class SegmentGrid
        {
            public const int TileShift = 6;
            public const int TileSize = 1 << TileShift;

            public int BaseTx, BaseTy, TilesX, TilesY, Count;
            public float MaxSpanX, MaxSpanY;
            public int[] TileStarts = Array.Empty<int>();
            public Segment[] Binned = Array.Empty<Segment>();

            public void Clear()
            {
                Count = 0;
                TilesX = TilesY = 0;
                MaxSpanX = MaxSpanY = 0f;
            }

            public void Build(System.Collections.Generic.List<Segment> segs)
            {
                var n = segs.Count;
                Count = n;
                if (n == 0) { TilesX = TilesY = 0; MaxSpanX = MaxSpanY = 0f; return; }
                int minTx = int.MaxValue, minTy = int.MaxValue, maxTx = int.MinValue, maxTy = int.MinValue;
                float maxSpanX = 0f, maxSpanY = 0f;
                for (var i = 0; i < n; i++)
                {
                    var s = segs[i];
                    var ax = s.X0 <= s.X1 ? s.X0 : s.X1;
                    var ay = s.Y0 <= s.Y1 ? s.Y0 : s.Y1;
                    var spanX = Math.Abs(s.X1 - s.X0);
                    var spanY = Math.Abs(s.Y1 - s.Y0);
                    if (spanX > maxSpanX) maxSpanX = spanX;
                    if (spanY > maxSpanY) maxSpanY = spanY;
                    var tx = (int)Math.Floor(ax) >> TileShift;
                    var ty = (int)Math.Floor(ay) >> TileShift;
                    if (tx < minTx) minTx = tx;
                    if (tx > maxTx) maxTx = tx;
                    if (ty < minTy) minTy = ty;
                    if (ty > maxTy) maxTy = ty;
                }
                BaseTx = minTx;
                BaseTy = minTy;
                TilesX = maxTx - minTx + 1;
                TilesY = maxTy - minTy + 1;
                MaxSpanX = maxSpanX;
                MaxSpanY = maxSpanY;
                var tileCount = TilesX * TilesY;
                if (TileStarts.Length < tileCount + 1) TileStarts = new int[tileCount + 1];
                Array.Clear(TileStarts, 0, tileCount + 1);
                if (Binned.Length < n) Binned = new Segment[n];
                for (var i = 0; i < n; i++)
                {
                    var s = segs[i];
                    var tx = ((int)Math.Floor(s.X0 <= s.X1 ? s.X0 : s.X1) >> TileShift) - BaseTx;
                    var ty = ((int)Math.Floor(s.Y0 <= s.Y1 ? s.Y0 : s.Y1) >> TileShift) - BaseTy;
                    TileStarts[ty * TilesX + tx + 1]++;
                }
                for (var t = 1; t <= tileCount; t++) TileStarts[t] += TileStarts[t - 1];
                var write = new int[tileCount];
                Array.Copy(TileStarts, 0, write, 0, tileCount);
                for (var i = 0; i < n; i++)
                {
                    var s = segs[i];
                    var tx = ((int)Math.Floor(s.X0 <= s.X1 ? s.X0 : s.X1) >> TileShift) - BaseTx;
                    var ty = ((int)Math.Floor(s.Y0 <= s.Y1 ? s.Y0 : s.Y1) >> TileShift) - BaseTy;
                    var idx = ty * TilesX + tx;
                    Binned[write[idx]++] = s;
                }
            }

            public bool TileRange(float visX0, float visY0, float visX1, float visY1, out int tx0, out int ty0, out int tx1, out int ty1)
            {
                if (Count == 0 || TilesX <= 0 || TilesY <= 0) { tx0 = ty0 = 0; tx1 = ty1 = -1; return false; }
                tx0 = ((int)Math.Floor(visX0 - MaxSpanX) >> TileShift) - BaseTx;
                ty0 = ((int)Math.Floor(visY0 - MaxSpanY) >> TileShift) - BaseTy;
                tx1 = ((int)Math.Floor(visX1) >> TileShift) - BaseTx;
                ty1 = ((int)Math.Floor(visY1) >> TileShift) - BaseTy;
                if (tx0 < 0) tx0 = 0;
                if (ty0 < 0) ty0 = 0;
                if (tx1 >= TilesX) tx1 = TilesX - 1;
                if (ty1 >= TilesY) ty1 = TilesY - 1;
                return tx0 <= tx1 && ty0 <= ty1;
            }
        }

        private static bool Cross(byte p, byte q, ref byte colour)
        {
            if (p == 0 || q == 0 || p == q) return false;
            if (colour == 0) colour = Math.Max(p, q);
            return true;
        }

        private static bool Add(System.Collections.Generic.List<Segment> into, int max, float x0, float y0, float x1, float y1, byte id)
        {
            if (x1 < x0 || x1 == x0 && y1 < y0) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); } // left / lower end first
            var n = into.Count;
            if (n > 0)
            {
                // Merge a straight continuation of the last segment (same colour, same line, end = start).
                var l = into[n - 1];
                if (l.Id == id && l.X1 == x0 && l.Y1 == y0 && (y0 == y1 && l.Y0 == l.Y1 || x0 == x1 && l.X0 == l.X1))
                {
                    l.X1 = x1;
                    l.Y1 = y1;
                    into[n - 1] = l;
                    return true;
                }
            }
            if (n >= max) return false;
            into.Add(new Segment { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Id = id });
            return true;
        }

        // Liang-Barsky: clips the segment p0-p1 to the rect; false when nothing is left.
        public static bool Clip(Rect r, ref Vector2 p0, ref Vector2 p1)
        {
            float t0 = 0f, t1 = 1f;
            var d = p1 - p0;
            if (!Edge(-d.x, p0.x - r.xMin, ref t0, ref t1) || !Edge(d.x, r.xMax - p0.x, ref t0, ref t1)
                || !Edge(-d.y, p0.y - r.yMin, ref t0, ref t1) || !Edge(d.y, r.yMax - p0.y, ref t0, ref t1)) return false;
            var a = p0;
            p0 = a + d * t0;
            p1 = a + d * t1;
            return t0 < t1 || d == Vector2.zero;
        }

        private static bool Edge(float p, float q, ref float t0, ref float t1)
        {
            if (p == 0f) return q >= 0f;
            var t = q / p;
            if (p < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
            return true;
        }

        // Screen pixels one map texel spans: map image width on screen / texels the uv window shows.
        public static float TexelPixels(float imageScreenWidth, float uvWidth, int size) => uvWidth > 0f && size > 0 ? imageScreenWidth / (uvWidth * size) : 0f;

        // True only when the published border-line window fully contains the viewport [vx, vx + vw] x [vy, vy + vh];
        // partial overlap must fall back to the outlined texture so biome borders never vanish outside the old window.
        public static bool CoversViewport(RectInt window, int vx, int vy, int vw, int vh) =>
            window.width > 0 && window.height > 0 && vw > 0 && vh > 0
            && vx >= window.xMin && vy >= window.yMin && vx + vw <= window.xMax && vy + vh <= window.yMax;
        // World position of a grid pixel centre, as Minimap.GenerateWorldMap samples it (Minimap.cs:1958-1964).
        public static float WorldCoord(int pixel, int size, float pixelSize) => (pixel - size / 2) * pixelSize + pixelSize / 2f;

        public static byte Alpha(float a) => (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f);

        // ---------------------------------------------------------------- filter list layout

        // First row of a scrolled list window: clamped so the window never runs past the last row.
        public static int ClampScroll(int first, int rows, int window) => Mathf.Clamp(first, 0, Mathf.Max(0, rows - window));

        // Rows that fit a list height (at least one).
        public static int Window(float height, float rowH) => Mathf.Max(1, Mathf.FloorToInt((height + 0.5f) / Mathf.Max(1f, rowH)));

        public readonly struct CustomSectionLayout
        {
            public readonly float CellSize;
            public readonly int TotalRows, VisibleRows, PlayersShown;
            public readonly bool Scrolling;
            public readonly float GridHeight, SectionHeight, PinsAvailHeight;

            public CustomSectionLayout(float cellSize, int totalRows, int visibleRows, int playersShown, bool scrolling, float gridHeight, float sectionHeight, float pinsAvailHeight)
            {
                CellSize = cellSize;
                TotalRows = totalRows;
                VisibleRows = visibleRows;
                PlayersShown = playersShown;
                Scrolling = scrolling;
                GridHeight = gridHeight;
                SectionHeight = sectionHeight;
                PinsAvailHeight = pinsAvailHeight;
            }
        }

        // Budgets the collapsible СВОИ МЕТКИ 5-column grid and scrollable ИГРОКИ window inside the right MapLegend so:
        // - lower sections (ИГРОКИ / СЛОИ / PublicPanel / Масштаб) NEVER overflow even at 1280x720 @ 150% GUI with 25 icons & 4+ players,
        // - expanded СВОИ МЕТКИ always reserves >= 1 visible row (shrinking scrollable ИГРОКИ down to >= 1 row first if tight),
        // - МЕТКИ always keeps >= minPinsHeight.
        public static CustomSectionLayout ComputeCustomSectionLayout(
            float legendHeight,
            float pad,
            float sectionH,
            float fixedBelowWithoutPlayers,
            int playerCount,
            int maxPlayersShown,
            float playerRowH,
            float minPinsHeight,
            int iconCount,
            bool expanded,
            int cols,
            float maxCell,
            float minCell,
            float gap)
        {
            var listTop = pad + sectionH;
            var playersShown = Mathf.Min(playerCount, maxPlayersShown);
            var minPlayersShown = Mathf.Min(playerCount, 1);

            float PlayersSectionH(int shown) => sectionH + shown * playerRowH + 6f;

            if (iconCount <= 0)
            {
                var budget = legendHeight - listTop - fixedBelowWithoutPlayers - PlayersSectionH(playersShown);
                return new CustomSectionLayout(maxCell, 0, 0, playersShown, false, 0f, 0f, Mathf.Max(minPinsHeight, budget));
            }

            var totalRows = (iconCount + cols - 1) / cols;
            var headerCost = sectionH + 6f;
            var minCustomNeeded = headerCost + (expanded ? minCell + 4f : 0f);

            // Reserve space for at least 1 visible СВОИ МЕТКИ row from scrollable ИГРОКИ when tight (keeping >= 1 player row).
            while (playersShown > minPlayersShown)
            {
                var availForCustom = legendHeight - listTop - fixedBelowWithoutPlayers - PlayersSectionH(playersShown) - minPinsHeight;
                if (availForCustom >= minCustomNeeded) break;
                playersShown--;
            }

            var budgetWithoutCustom = legendHeight - listTop - fixedBelowWithoutPlayers - PlayersSectionH(playersShown);
            if (!expanded)
            {
                var availCollapsed = Mathf.Max(minPinsHeight, budgetWithoutCustom - headerCost);
                return new CustomSectionLayout(maxCell, totalRows, 0, playersShown, false, 0f, headerCost, availCollapsed);
            }

            var maxGridBudget = budgetWithoutCustom - minPinsHeight - headerCost;
            var cell = maxCell;
            var visibleRows = 0;
            if (maxGridBudget > 0f)
            {
                var fitFull = Mathf.FloorToInt((maxGridBudget - 4f + gap) / (cell + gap));
                if (fitFull < totalRows && cell > minCell)
                {
                    var compactFit = Mathf.FloorToInt((maxGridBudget - 4f + gap) / (minCell + gap));
                    if (compactFit > fitFull)
                    {
                        cell = minCell;
                        fitFull = compactFit;
                    }
                }
                visibleRows = Mathf.Clamp(fitFull, 0, totalRows);
                if (visibleRows == 0 && maxGridBudget >= 20f)
                {
                    cell = Mathf.Max(16f, Mathf.Floor(maxGridBudget - 4f));
                    visibleRows = 1;
                }
            }

            var gridH = visibleRows > 0 ? visibleRows * cell + (visibleRows - 1) * gap + 4f : 0f;
            var sectionTotal = headerCost + gridH;
            var pinsAvail = Mathf.Max(minPinsHeight, budgetWithoutCustom - sectionTotal);
            return new CustomSectionLayout(cell, totalRows, visibleRows, playersShown, visibleRows < totalRows && visibleRows > 0, gridH, sectionTotal, pinsAvail);
        }
    }
}
