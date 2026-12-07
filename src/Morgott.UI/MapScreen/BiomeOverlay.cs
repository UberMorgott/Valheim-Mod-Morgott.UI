using System;
using System.Globalization;
using System.IO;
using System.Threading;
using HarmonyLib;
using Morgott.UI.Ownership;
using Morgott.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace Morgott.UI.MapScreen
{
    // "Подсветка биомов" (docs\biome-overlay-design.md): large map only, explored pixels only. A biome id grid on the
    // vanilla map grid (Minimap.GenerateWorldMap samples WorldGenerator.GetBiome per pixel centre, Minimap.cs:1950-1966)
    // is built once per world on a worker thread - vanilla calls GetBiome off the main thread itself (HeightmapBuilder
    // BuildThread, HeightmapBuilder.cs:83/159) - and cached in BepInEx\cache\Morgott.UI. The overlay RawImage is the
    // first child of m_mapImageLarge (drawn over the map, under its pin / marker children; uvRect mirrored each frame).
    // Unexplored pixels carry the fog tint (color.map.fog, [Map] FogTint: the vanilla beige clouds pulled toward the
    // mockup's cold grey), soft-edged over a 5x5 tent (MapFilterMath.FogAlpha); underwater texels are ocean. Borders: zoomed in (a texel wider than size.map.biome.line.switch screen px) the texture is
    // fill only and BorderLines draws 1-2 px screen-space lines over it; zoomed out the texture's one-texel outline is
    // already that thin. Jotunn MinimapManager overlays were checked and not used: they draw on the small map too and
    // replace the map colour (MainTex at full alpha) instead of tinting it.
    public sealed class BiomeOverlay
    {
        private const int CacheMagic = 0x4D424932; // "MBI2": underwater texels are ocean (old "MBIO" grids are rebuilt)
        public const string ImageName = "RuneSkin_BiomeOverlay";
        public const string LinesName = "RuneSkin_BiomeLines";

        public static BiomeOverlay Instance { get; private set; }

        private readonly Minimap _map;
        private readonly int _size;
        private byte[] _ids;
        private volatile bool _gridReady, _composed;
        // Pixels live only in the textures' own CPU copies (GetPixelData): managed 2048^2 Color32[] mirrors were 32 MiB
        // of Mono heap every full GC walked (heap census 2026-11-16).
        private Texture2D _texOutline, _texFill;
        private Unity.Collections.NativeArray<Color32> _pxOutline, _pxFill;
        private RawImage _image;
        private BorderLines _lines;
        private Color32[] _palette;
        private Color32 _fog;
        private byte _fill, _outline;
        private bool _full = true, _dirty, _linesDirty = true, _cleared;
        private float _nextApply, _nextLines;
        private Thread _worker;
        // Full compose (~350 ms for 2048^2) runs on a worker as soon as the grid is ready, not in the first large-map frame
        // (user 2026-11-16: freeze before the map appeared). Pixels explored meanwhile are replayed after it.
        private volatile bool _composing, _composeDone, _composeOk;
        private bool _fresh; // the uploaded textures match the explored bits (false after a reset until the recompose lands)
        private readonly System.Collections.Generic.List<int> _pending = new System.Collections.Generic.List<int>();
        private int _themeRev = -1, _burst;
        private RectInt _window;
        private volatile int _linesGen;
        private volatile bool _linesBusy, _linesDone;
        private bool _linesQueued;
        private RectInt _queuedWindow;
        private int _queuedMax;
        private int[] _expWords, _othWords;
        private System.Collections.Generic.List<MapFilterMath.Segment> _workSegs;
        private MapFilterMath.SegmentGrid _workGrid;
        private bool _workFits;
        private RectInt _workWindow;
        private int _workGen;

        // Harness: overlay textures (read back by the driver), grid / line state.
        public Texture2D Texture => _texOutline;
        public Texture2D FillTexture => _texFill;
        public bool Ready => _gridReady && _composed;
        public bool Shown => _fresh && On;
        public bool Composing => _composing;
        public RawImage Image => _image;
        public bool LinesShown => _lines && _lines.isActiveAndEnabled && _lines.Count > 0;
        public int LineSegments => _lines ? _lines.Count : 0;
        public float LineScreenPx => _lines ? _lines.MeasuredPx : 0f;
        public int LineQuads => _lines ? _lines.Quads : 0;
        public Color32 Fog => _fog;

        private BiomeOverlay(Minimap map)
        {
            _map = map;
            _size = map.m_textureSize;
        }

        private static bool _hooked;

        public static void Attach(Minimap map)
        {
            Instance = new BiomeOverlay(map);
            if (_hooked || MapConfig.BiomeOverlay == null) return;
            _hooked = true;
            MapConfig.BiomeOverlay.SettingChanged += (_, __) => Instance?.Restyle();
            MapConfig.FillAlpha.SettingChanged += (_, __) => Instance?.Restyle();
            MapConfig.OutlineAlpha.SettingChanged += (_, __) => Instance?.Restyle();
            MapConfig.FogTint.SettingChanged += (_, __) => Instance?.Restyle();
        }

        // Every frame (MinimapSkin.LateUpdate): the grid starts once the world generator exists (a joining client gets
        // its world after Minimap.Start).
        public void EnsureGrid()
        {
            _burst = 0;
            if (_worker == null && WorldGenerator.instance != null) StartGrid();
            if (_composeDone) FinishCompose();
            if (_themeRev != ThemeTokens.Revision) { _themeRev = ThemeTokens.Revision; Restyle(); } // ui_reload: new colours
            if (_cleared) Upload(); // before the worker takes the pixel arrays again
            if (_full && _gridReady && !_composing && On) StartCompose();
        }

        private static bool On => (MapConfig.BiomeOverlay?.Value ?? true) || (MapConfig.FogTint?.Value ?? true);

        private sealed class ComposeState
        {
            public readonly BiomeOverlay Owner;
            public readonly Color32[] Palette;
            public readonly byte Fill, Outline;
            public readonly Color32 Fog;
            public readonly System.Collections.BitArray Explored, Others;
            public readonly byte[] Ids;
            public readonly int Size;
            public readonly Unity.Collections.NativeArray<Color32> PxOutline, PxFill;

            public ComposeState(BiomeOverlay owner, Color32[] palette, byte fill, byte outline, Color32 fog,
                System.Collections.BitArray explored, System.Collections.BitArray others, byte[] ids, int size,
                Unity.Collections.NativeArray<Color32> pxOutline, Unity.Collections.NativeArray<Color32> pxFill)
            {
                Owner = owner;
                Palette = palette;
                Fill = fill;
                Outline = outline;
                Fog = fog;
                Explored = explored;
                Others = others;
                Ids = ids;
                Size = size;
                PxOutline = pxOutline;
                PxFill = pxFill;
            }
        }

        // Main thread: palette + explored snapshot; the worker fills both pixel arrays.
        private void StartCompose()
        {
            _full = false;
            _composing = true;
            var palette = Palette();
            var explored = (System.Collections.BitArray)_map.m_explored.Clone();
            var others = (System.Collections.BitArray)_map.m_exploredOthers.Clone();
            if (!_texOutline)
            {
                _texOutline = NewTexture(_size, "Morgott.UI biome overlay");
                _texFill = NewTexture(_size, "Morgott.UI biome overlay (fill)");
                _pxOutline = _texOutline.GetPixelData<Color32>(0);
                _pxFill = _texFill.GetPixelData<Color32>(0);
            }
            var state = new ComposeState(this, palette, _fill, _outline, _fog, explored, others, _ids, _size, _pxOutline, _pxFill);
            ThreadPool.QueueUserWorkItem(RunCompose, state);
        }

        private static void RunCompose(object stateObj)
        {
            var s = (ComposeState)stateObj;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var fogA = new byte[s.Size * s.Size];
                MapFilterMath.FogAlphas(s.Explored, s.Others, s.Size, s.Fog.a, fogA);
                // Small-heap bands (16 rows) streamed into the texture data; Detach waits for this worker.
                const int band = 16;
                Color32[] bo = null, bf = null;
                for (var y0 = 0; y0 < s.Size; y0 += band)
                {
                    var n = Math.Min(band, s.Size - y0) * s.Size;
                    if (bo == null || bo.Length != n) { bo = new Color32[n]; bf = new Color32[n]; }
                    MapFilterMath.Compose(s.Ids, s.Size, s.Explored, s.Others, fogA, s.Palette, s.Fill, s.Outline, s.Fog, y0, bo, bf);
                    Unity.Collections.NativeArray<Color32>.Copy(bo, 0, s.PxOutline, y0 * s.Size, n);
                    Unity.Collections.NativeArray<Color32>.Copy(bf, 0, s.PxFill, y0 * s.Size, n);
                }
                Plugin.Log.LogInfo($"[Morgott.UI] biome overlay composed in {sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)} ms (worker)");
                s.Owner._composeOk = true;
            }
            catch (Exception e) { Plugin.Log.LogError($"[Morgott.UI] biome overlay compose failed (overlay stays off): {e}"); }
            s.Owner._composeDone = true;
        }

        private void FinishCompose()
        {
            _composeDone = false;
            _composing = false;
            _composed = _composeOk; // failed: overlay off, half-written arrays never uploaded
            _composeOk = false;
            if (!_composed) _fresh = false;
            _dirty = _composed;
            _linesDirty = true;
            if (_composed && !_full && _pending.Count > MapFilterMath.ExploreBurst) // _full: reset / restyle meanwhile, replayed below
            {
                _full = true;
                foreach (var i in _pending) Clear(i); // compose + cleared texels = current, uploaded before the next compose
            }
            else if (_composed) foreach (var i in _pending) Explored(i % _size, i / _size);
            _pending.Clear();
        }

        public static void Detach(Minimap map)
        {
            if (Instance == null || Instance._map != map) return;
            Instance._linesGen++;
            // The compose worker writes into the textures' pixel data: never free it under the worker (world exit only).
            while (Instance._composing && !Instance._composeDone) Thread.Sleep(1);
            if (Instance._texOutline) UnityEngine.Object.Destroy(Instance._texOutline);
            if (Instance._texFill) UnityEngine.Object.Destroy(Instance._texFill);
            Instance = null;
        }
        private void Restyle()
        {
            _palette = null;
            _full = true;
            _linesGen++;
            _linesDirty = true;
        }

        // ---------------------------------------------------------------- grid

        private sealed class GridState
        {
            public readonly BiomeOverlay Owner;
            public readonly WorldGenerator Wg;
            public readonly string Path;
            public readonly float Pixel, Water;
            public readonly int Size;

            public GridState(BiomeOverlay owner, WorldGenerator wg, string path, float pixel, int size, float water)
            {
                Owner = owner;
                Wg = wg;
                Path = path;
                Pixel = pixel;
                Size = size;
                Water = water;
            }
        }

        private string CachePath()
        {
            var world = WorldGenerator.instance?.m_world;
            if (world == null) return null;
            return Path.Combine(BepInEx.Paths.CachePath, "Morgott.UI",
                $"biomes-{world.m_seed.ToString(CultureInfo.InvariantCulture)}-{world.m_worldGenVersion.ToString(CultureInfo.InvariantCulture)}-{_size.ToString(CultureInfo.InvariantCulture)}-{_map.m_pixelSize.ToString("0.###", CultureInfo.InvariantCulture)}.bin");
        }

        private void StartGrid()
        {
            var wg = WorldGenerator.instance;
            if (wg == null || _size <= 0 || _worker != null) return;
            var path = CachePath();
            var pixel = _map.m_pixelSize;
            var size = _size;
            var water = ZoneSystem.instance ? ZoneSystem.instance.m_waterLevel : 30f; // ZoneSystem.cs:466 default
            _worker = new Thread(RunGrid) { IsBackground = true, Name = "Morgott.UI biome grid" };
            _worker.Start(new GridState(this, wg, path, pixel, size, water));
        }

        private static void RunGrid(object stateObj)
        {
            var s = (GridState)stateObj;
            try
            {
                var ids = ReadCache(s.Path, s.Size);
                if (ids == null)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    ids = new byte[s.Size * s.Size];
                    for (var y = 0; y < s.Size; y++)
                    {
                        var wy = MapFilterMath.WorldCoord(y, s.Size, s.Pixel);
                        for (var x = 0; x < s.Size; x++)
                        {
                            // Same samples as Minimap.GenerateWorldMap (Minimap.cs:1967-1968): biome, then its height.
                            var wx = MapFilterMath.WorldCoord(x, s.Size, s.Pixel);
                            var biome = s.Wg.GetBiome(wx, wy);
                            ids[y * s.Size + x] = MapFilterMath.GridId(biome, s.Wg.GetBiomeHeight(biome, wx, wy, out _), s.Water);
                        }
                    }
                    WriteCache(s.Path, s.Size, ids);
                    var sizeText = s.Size.ToString(CultureInfo.InvariantCulture);
                    Plugin.Log.LogInfo($"[Morgott.UI] biome overlay grid {sizeText}x{sizeText} built in {sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)} ms, cached {s.Path}");
                }
                s.Owner._ids = ids;
                s.Owner._gridReady = true;
            }
            catch (Exception e) { Plugin.Log.LogError($"[Morgott.UI] biome overlay grid failed (overlay stays off): {e}"); }
        }

        private static byte[] ReadCache(string path, int size)
        {
            if (path == null || !File.Exists(path)) return null;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != CacheMagic || r.ReadInt32() != size) return null;
                    var ids = r.ReadBytes(size * size);
                    return ids.Length == size * size ? ids : null;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Morgott.UI] biome overlay cache {path} unreadable, rebuilt: {e.Message}");
                return null;
            }
        }

        private static void WriteCache(string path, int size, byte[] ids)
        {
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp = path + ".tmp";
                using (var w = new BinaryWriter(File.Create(tmp)))
                {
                    w.Write(CacheMagic);
                    w.Write(size);
                    w.Write(ids);
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Morgott.UI] biome overlay cache not written ({path}): {e.Message}"); }
        }

        // ---------------------------------------------------------------- texture

        private Color32[] Palette()
        {
            if (_palette != null) return _palette;
            var p = new Color32[MapFilterMath.Biomes.Length];
            for (var i = 0; i < p.Length; i++) p[i] = BiomeColor(MapFilterMath.Biomes[i]);
            var on = MapConfig.BiomeOverlay?.Value ?? true;
            _fill = on ? MapFilterMath.Alpha(MapConfig.FillAlpha?.Value ?? 0.25f) : (byte)0;
            _outline = on ? MapFilterMath.Alpha(MapConfig.OutlineAlpha?.Value ?? 0.6f) : (byte)0;
            _fog = (MapConfig.FogTint?.Value ?? true) ? (Color32)ThemeTokens.GetColor("color.map.fog", new Color(0.216f, 0.306f, 0.4f, 0.65f)) : new Color32(0, 0, 0, 0);
            _linesDirty = true;
            return _palette = p;
        }

        public static Color BiomeColor(Heightmap.Biome biome) => ThemeTokens.GetColor(MapFilterMath.ColorToken(biome), Color.white);

        // Explore / ExploreOthers postfix: one newly explored pixel.
        internal void Explored(int x, int y)
        {
            if (x < 0 || y < 0 || x >= _size || y >= _size) return;
            if (_composing)
            {
                _pending.Add(y * _size + x); // the worker owns the pixel arrays
                // A burst it cannot clear meanwhile: hidden until FinishCompose clears + uploads these texels (no stale fog tint).
                if (_pending.Count > MapFilterMath.ExploreBurst) _fresh = false;
                return;
            }
            if (!Ready) return;
            if (_full || ++_burst > MapFilterMath.ExploreBurst)
            {
                // Recompose pending: the shown texture must not keep the fog tint here meanwhile (cleared, uploaded this frame).
                _full = true;
                if (_fresh && On) Clear(y * _size + x);
                return;
            }
            // The soft fog edge / land blend spread FogReach texels: the whole neighbourhood is redone.
            var r = MapFilterMath.FogReach;
            for (var py = Mathf.Max(0, y - r); py <= Mathf.Min(_size - 1, y + r); py++)
                for (var px = Mathf.Max(0, x - r); px <= Mathf.Min(_size - 1, x + r); px++)
                {
                    var i = py * _size + px;
                    var seen = _map.m_explored[i] || _map.m_exploredOthers[i];
                    var a = MapFilterMath.FogAlpha(_map.m_explored, _map.m_exploredOthers, _size, px, py, _fog.a);
                    var m = seen ? MapFilterMath.LandMix(_ids, _map.m_explored, _map.m_exploredOthers, _size, _palette, px, py) : default;
                    _pxOutline[i] = MapFilterMath.Pixel(_ids, _size, px, py, seen, m, a, _palette, _fill, _outline, _fog);
                    _pxFill[i] = MapFilterMath.Pixel(_ids, _size, px, py, seen, m, a, _palette, _fill, 0, _fog);
                }
            _dirty = true;
            _linesDirty = true;
        }

        // A texel explored while a recompose is pending: no tint, no fill (the vanilla map) until the recompose lands.
        private void Clear(int i)
        {
            _pxOutline[i] = default;
            _pxFill[i] = default;
            _cleared = true;
        }

        // The explored bits were replaced (SetMapData, Reset, ResetSharedMapData, ExploreAll).
        internal void Invalidate()
        {
            _full = true;
            _cleared = false; // the CPU data is stale now: never uploaded as current
            _fresh = false; // hidden until the recompose is uploaded: forgotten biomes must not show over the new fog
            _nextApply = _nextLines = 0f; // stale lit pixels / lines must not outlive a reset
            _linesGen++;
            _linesDirty = true;
            _linesQueued = false;
            _window = default;
            if (_lines) _lines.ClearData();
        }

        private static Texture2D NewTexture(int size, string name) =>
            new Texture2D(size, size, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };

        private void Upload()
        {
            _texOutline.Apply(false); // pixels already in its CPU data (compose / Explored): upload only
            _texFill.Apply(false);
            _dirty = _cleared = false;
            _fresh = true;
        }

        // Per frame while the large map is open (MinimapSkin.LargeLateUpdate).
        public void LateUpdate()
        {
            var img = _map.m_mapImageLarge;
            if (!img || !_gridReady) return;
            EnsureGrid(); // a compose requested this frame (toggle / reload) starts now, on the worker
            if (_dirty && _composed && !_composing && !_full && Time.unscaledTime >= _nextApply)
            {
                Upload();
                _nextApply = Time.unscaledTime + 0.5f; // exploring with the map open: at most two uploads a second
            }
            var on = On && _fresh; // nothing drawn until a current compose is uploaded
            if (!_image)
            {
                if (!on) return;
                _image = new GameObject(ImageName, typeof(RectTransform)).AddComponent<RawImage>();
                _image.rectTransform.SetParent(img.rectTransform, false);
                MinimapSkin.Stretch(_image.rectTransform);
                _image.raycastTarget = false;
                _lines = new GameObject(LinesName, typeof(RectTransform)).AddComponent<BorderLines>();
                _lines.rectTransform.SetParent(img.rectTransform, false);
                MinimapSkin.Stretch(_lines.rectTransform);
                _lines.raycastTarget = false;
            }
            if (_image.gameObject.activeSelf != on) _image.gameObject.SetActive(on);
            if (!on)
            {
                if (_lines.gameObject.activeSelf) _lines.gameObject.SetActive(false);
                return;
            }
            // Under pins / markers / mod layers: overlay first, its lines right after it.
            if (_image.transform.GetSiblingIndex() != 0) _image.transform.SetAsFirstSibling();
            if (_lines.transform.GetSiblingIndex() != 1) _lines.transform.SetSiblingIndex(1);
            var uv = img.uvRect;
            if (_image.uvRect != uv) _image.uvRect = uv;
            UpdateLines(img, uv);
        }

        private sealed class LinesJob
        {
            public readonly BiomeOverlay Owner;
            public readonly byte[] Ids;
            public readonly int Size, Max, Gen;
            public readonly int[] Explored, Others;
            public readonly RectInt Window;
            public readonly System.Collections.Generic.List<MapFilterMath.Segment> Segs;
            public readonly MapFilterMath.SegmentGrid Grid;

            public LinesJob(BiomeOverlay owner, byte[] ids, int size, int[] explored, int[] others, RectInt window, int max, int gen,
                System.Collections.Generic.List<MapFilterMath.Segment> segs, MapFilterMath.SegmentGrid grid)
            {
                Owner = owner;
                Ids = ids;
                Size = size;
                Explored = explored;
                Others = others;
                Window = window;
                Max = max;
                Gen = gen;
                Segs = segs;
                Grid = grid;
            }
        }

        private void StartLinesJob(RectInt window, int max)
        {
            var words = (_size * _size + 31) >> 5;
            if (_expWords == null || _expWords.Length != words) _expWords = new int[words];
            if (_othWords == null || _othWords.Length != words) _othWords = new int[words];
            _map.m_explored.CopyTo(_expWords, 0);
            _map.m_exploredOthers.CopyTo(_othWords, 0);
            if (_workSegs == null) _workSegs = new System.Collections.Generic.List<MapFilterMath.Segment>(1024);
            if (_workGrid == null) _workGrid = new MapFilterMath.SegmentGrid();
            _linesBusy = true;
            _linesDone = false;
            _linesQueued = false;
            var job = new LinesJob(this, _ids, _size, _expWords, _othWords, window, max, _linesGen, _workSegs, _workGrid);
            ThreadPool.QueueUserWorkItem(RunLinesJob, job);
        }

        private static void RunLinesJob(object stateObj)
        {
            var j = (LinesJob)stateObj;
            var ok = false;
            try
            {
                if (j.Gen == j.Owner._linesGen)
                {
                    ok = MapFilterMath.Segments(j.Ids, j.Size, j.Explored, j.Others, j.Window.xMin, j.Window.yMin, j.Window.xMax, j.Window.yMax, j.Max, j.Segs);
                    if (ok && j.Gen == j.Owner._linesGen) j.Grid.Build(j.Segs);
                    else j.Grid.Clear();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Morgott.UI] biome border lines build failed: {e}");
                j.Grid.Clear();
                ok = false;
            }
            j.Owner._workFits = ok;
            j.Owner._workWindow = j.Window;
            j.Owner._workGen = j.Gen;
            j.Owner._linesDone = true;
        }

        private void FinishLinesJob()
        {
            _linesDone = false;
            _linesBusy = false;
            if (_workGen == _linesGen && _lines)
            {
                _window = _workWindow;
                _workGrid = _lines.Publish(_workGrid, _workFits);
            }
            if (_linesQueued && _ids != null)
            {
                var win = _queuedWindow;
                var max = _queuedMax;
                _linesQueued = false;
                StartLinesJob(win, max);
            }
        }

        // Screen-space borders while a texel is wider than the switch size; else the texture's own one-texel outline.
        private void UpdateLines(RawImage img, Rect uv)
        {
            if (_linesDone) FinishLinesJob();
            var scale = img.rectTransform.lossyScale.x;
            var texelPx = MapFilterMath.TexelPixels(img.rectTransform.rect.width * scale, uv.width, _size);
            var wantLines = (MapConfig.BiomeOverlay?.Value ?? true) && _outline > 0 && texelPx > ThemeTokens.GetFloat("size.map.biome.line.switch", 2f);
            var useLines = false;
            if (wantLines)
            {
                // Texel window = the view + half a view on each side; re-read off-thread when the view leaves it, the
                // zoom moved more than a third, or exploring / colours changed (at most twice a second).
                var vx = Mathf.FloorToInt(uv.xMin * _size);
                var vy = Mathf.FloorToInt(uv.yMin * _size);
                var vw = Mathf.CeilToInt(uv.width * _size) + 1;
                var vh = Mathf.CeilToInt(uv.height * _size) + 1;
                var covers = MapFilterMath.CoversViewport(_window, vx, vy, vw, vh);
                var inside = covers && vw * 1.5f >= _window.width * 0.5f;
                if (!inside || _linesDirty && Time.unscaledTime >= _nextLines)
                {
                    var reqWindow = new RectInt(vx - vw / 2, vy - vh / 2, vw * 2, vh * 2);
                    // VertexHelper.FillMesh refuses more than 65000 vertices (4 per segment): hard cap under any theme value.
                    var max = Mathf.Min(Mathf.RoundToInt(ThemeTokens.GetFloat("count.map.biome.lines.max", 12000f)), 16000);
                    _linesDirty = false;
                    _nextLines = Time.unscaledTime + 0.5f;
                    if (_linesBusy)
                    {
                        _linesQueued = true;
                        _queuedWindow = reqWindow;
                        _queuedMax = max;
                    }
                    else StartLinesJob(reqWindow, max);
                }
                // Only switch to _texFill + vector BorderLines when the published window fully covers the viewport;
                // partial overlap falls back to _texOutline (hiding BorderLines) so borders never vanish or double-draw.
                useLines = _lines.Fits && covers;
            }
            var tex = useLines ? _texFill : _texOutline;
            if (_image.texture != tex) _image.texture = tex;
            if (_lines.gameObject.activeSelf != useLines) _lines.gameObject.SetActive(useLines);
            if (useLines) _lines.Show(uv, _size, _palette, _outline, ThemeTokens.GetFloat("size.map.biome.line", 1.5f), scale);
        }
    }

    // Biome border lines on the map image in screen pixels (UI quads along the marching-squares segments of the texel
    // window, MapFilterMath.Segments: straight or 45-degree, land-land only).
    public sealed class BorderLines : MaskableGraphic
    {
        private MapFilterMath.SegmentGrid _grid = new MapFilterMath.SegmentGrid();
        private Rect _uv;
        private int _size;
        private Color32[] _palette;
        private byte _alpha;
        private float _half;

        public int Count => _grid.Count;
        public bool Fits { get; private set; }
        public float ScreenPx { get; private set; }
        // Harness: quads in the last built mesh and the thinnest unclipped line across, in screen px.
        public int Quads { get; private set; }
        public float MeasuredPx { get; private set; }

        public MapFilterMath.SegmentGrid Publish(MapFilterMath.SegmentGrid ready, bool fits)
        {
            var old = _grid;
            _grid = ready;
            Fits = fits;
            if (!fits) _grid.Clear();
            SetVerticesDirty();
            return old;
        }

        public void ClearData()
        {
            _grid.Clear();
            Fits = false;
            SetVerticesDirty();
        }

        public void Show(Rect uv, int size, Color32[] palette, byte alpha, float px, float lossyScale)
        {
            var half = px * 0.5f / Mathf.Max(lossyScale, 1e-6f);
            if (uv == _uv && size == _size && palette == _palette && alpha == _alpha && Mathf.Approximately(half, _half)) return;
            _uv = uv;
            _size = size;
            _palette = palette;
            _alpha = alpha;
            _half = half;
            ScreenPx = px;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Quads = 0;
            MeasuredPx = 0f;
            if (_palette == null || _size <= 0 || _uv.width <= 0f || _uv.height <= 0f || _grid.Count == 0) return;
            var k = rectTransform.lossyScale.x;
            var thin = float.MaxValue;
            var r = rectTransform.rect;
            var sx = r.width / (_uv.width * _size);
            var sy = r.height / (_uv.height * _size);
            if (sx <= 1e-6f || sy <= 1e-6f) return;
            var ox = r.xMin - _uv.xMin * _size * sx;
            var oy = r.yMin - _uv.yMin * _size * sy;
            // Clipped to the map image shrunk by half the line (hoisted once per mesh rebuild, not per segment).
            var inner = new Rect(r.xMin + _half, r.yMin + _half, r.width - 2f * _half, r.height - 2f * _half);
            var visX0 = (inner.xMin - ox) / sx;
            var visX1 = (inner.xMax - ox) / sx;
            var visY0 = (inner.yMin - oy) / sy;
            var visY1 = (inner.yMax - oy) / sy;
            if (!_grid.TileRange(visX0, visY0, visX1, visY1, out var tx0, out var ty0, out var tx1, out var ty1)) return;
            var tilesX = _grid.TilesX;
            var starts = _grid.TileStarts;
            var binned = _grid.Binned;
            var xMin = inner.xMin;
            var xMax = inner.xMax;
            var yMin = inner.yMin;
            var yMax = inner.yMax;
            var widthPx = 2f * _half * k;
            for (var ty = ty0; ty <= ty1; ty++)
            {
                var rowBase = ty * tilesX;
                for (var tx = tx0; tx <= tx1; tx++)
                {
                    var tile = rowBase + tx;
                    var end = starts[tile + 1];
                    for (var idx = starts[tile]; idx < end; idx++)
                    {
                        var s = binned[idx];
                        // Fast texel-space AABB reject (X0 <= X1 guaranteed by MapFilterMath.Add).
                        if (s.X1 < visX0 || s.X0 > visX1) continue;
                        if (s.Y0 <= s.Y1 ? (s.Y1 < visY0 || s.Y0 > visY1) : (s.Y0 < visY0 || s.Y1 > visY1)) continue;
                        var p0 = new Vector2(ox + s.X0 * sx, oy + s.Y0 * sy);
                        var p1 = new Vector2(ox + s.X1 * sx, oy + s.Y1 * sy);
                        var inside = p0.x >= xMin && p0.x <= xMax && p0.y >= yMin && p0.y <= yMax
                            && p1.x >= xMin && p1.x <= xMax && p1.y >= yMin && p1.y <= yMax;
                        if (!inside && !MapFilterMath.Clip(inner, ref p0, ref p1)) continue;
                        // Quad along the segment, widened by half the line on every side (ends overlap: diagonal / straight
                        // pieces of one contour join without gaps).
                        var dir = p1 - p0;
                        var len = dir.magnitude;
                        if (len < 1e-4f) continue;
                        var c = _palette[s.Id - 1];
                        c.a = _alpha;
                        dir *= _half / len;
                        var nrm = new Vector2(-dir.y, dir.x);
                        var i = vh.currentVertCount;
                        vh.AddVert(p0 - dir - nrm, c, Vector4.zero);
                        vh.AddVert(p0 - dir + nrm, c, Vector4.zero);
                        vh.AddVert(p1 + dir + nrm, c, Vector4.zero);
                        vh.AddVert(p1 + dir - nrm, c, Vector4.zero);
                        vh.AddTriangle(i, i + 1, i + 2);
                        vh.AddTriangle(i + 2, i + 3, i);
                        Quads++;
                        if (inside && widthPx < thin) thin = widthPx;
                    }
                }
            }
            MeasuredPx = thin < float.MaxValue ? thin : 0f;
        }
    }
    [HarmonyPatch]
    public static class BiomeOverlayAdapter
    {
        private static bool Prepare() => OwnershipRegistry.IsOwned(OwnershipRegistry.Minimap);

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.Explore), new[] { typeof(int), typeof(int) })]
        [HarmonyPostfix]
        private static void Explore_Postfix(int x, int y, bool __result)
        {
            if (__result) BiomeOverlay.Instance?.Explored(x, y);
        }

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.ExploreOthers))]
        [HarmonyPostfix]
        private static void ExploreOthers_Postfix(int x, int y, bool __result)
        {
            if (__result) BiomeOverlay.Instance?.Explored(x, y);
        }

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.ResetAndExplore), new[] { typeof(System.Collections.BitArray), typeof(System.Collections.BitArray) })]
        [HarmonyPostfix]
        private static void ResetAndExplore_Postfix() => BiomeOverlay.Instance?.Invalidate();

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.ExploreAll))]
        [HarmonyPostfix]
        private static void ExploreAll_Postfix() => BiomeOverlay.Instance?.Invalidate();

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.Reset))]
        [HarmonyPostfix]
        private static void Reset_Postfix() => BiomeOverlay.Instance?.Invalidate();

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.ResetSharedMapData))]
        [HarmonyPostfix]
        private static void ResetShared_Postfix() => BiomeOverlay.Instance?.Invalidate();

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.OnDestroy))]
        [HarmonyPostfix]
        private static void OnDestroy_Postfix(Minimap __instance) => BiomeOverlay.Detach(__instance);
    }
}
