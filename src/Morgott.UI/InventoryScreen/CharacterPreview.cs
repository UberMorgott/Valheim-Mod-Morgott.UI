using System;
using System.Collections.Generic;
using System.Globalization;
using Morgott.UI.Theme;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Morgott.UI.InventoryScreen
{
    // Live 3D preview of the local player in the inventory (replaces the carved silhouette). Self-contained: a RawImage
    // placed by its host (Place(stage, figure) in canvas units: the image covers the stage, the body is framed to the
    // figure box's height inside it) that owns everything behind it while the inventory is open:
    // - clone: the vanilla character-select approach (FejdStartup.SetupCharacterPreview: player prefab instantiated
    //   with ZNetView.m_forceDisableInit, so its ZNetView destroys itself in Awake and never gets a ZDO), but stripped
    //   BEFORE activation to visuals only (no Player / Character / AI / Rigidbody / colliders / audio / sfx / lights;
    //   Awake of the stripped scripts never runs). Its VisEquipment stays disabled (not in VisEquipment.Instances, no
    //   per-frame update) and is filled by the player's own Player.SetupVisEquipment(clone, false) - the call vanilla
    //   uses for ragdolls (Humanoid.OnRagdollCreated) - so armour, weapons (hand and back), cape, utility, trinket,
    //   hair / beard, model and skin / hair colours and other mods' items follow the standard VisEquipment path.
    //   Refreshed only when the player's equipment / appearance changes (MarkDirty from InventoryAdapter hooks).
    //   No ZDO is ever written (the clone has none): multiplayer-neutral.
    // - own culling layer (first unnamed layer), own camera (enabled only while shown: drawn in Unity's camera loop, LateUpdate) and light rig (key / fill /
    //   rim lights culling only that layer); while it renders, the world's directional lights, fog and ambient are
    //   swapped for the rig's and restored right after: the preview looks the same at any time of day / weather.
    // - drag on the image turns the clone; the idle animation runs on the clone's Animator (no events, no root motion).
    // - lifecycle: built once per local player - prewarmed while the inventory is closed (Prewarm, called by
    //   InventorySkin every frame: the first frame with a live local player, i.e. behind the spawn's loading screen),
    //   else on the first open - and kept: a close only PARKS it (rig deactivated: no camera, lights, animator or cloth
    //   work; the render texture kept created: re-allocating it per open was the remaining intermittent open spike,
    //   EnsureTexture), the next open re-activates the rig. A
    //   rebuild per open (instantiate the player prefab, strip it, 4 animator warm-up steps, SetupVisEquipment of every
    //   worn item, 2 x Resources.FindObjectsOfTypeAll<Material / Mesh> material-ownership windows, a new MSAA render
    //   texture) was the Tab hitch (user 2026-10-27: "window not optimized"). Torn down (camera, clone, lights, render
    //   texture, runtime materials and meshes) only when the player changes / logs out or this component is destroyed.
    //   A disable while the inventory stays open (an ancestor toggled for a frame) keeps the rig live. LiveClones /
    //   LiveTextures count what exists and History lists the last builds / parks / teardowns with their reason
    //   (autotest leak check; KeepsClone tells the harness this contract).
    public sealed class CharacterPreview : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        public static CharacterPreview Instance { get; private set; }

        // Leak counters: objects this component created and has not destroyed yet.
        public static int LiveClones { get; private set; }
        public static int LiveTextures { get; private set; }

        // Equipment / appearance revision of the local player (MarkDirty) and refreshes done (autotest).
        private static int _revision;
        public int Refreshes { get; private set; }
        public int Builds { get; private set; }

        // Last lifecycle events ("f<frame> build" / "f<frame> teardown <reason>"), newest last (autotest diagnostics).
        private static readonly Queue<string> Events = new Queue<string>();
        public static string History => string.Join(" | ", Events);

        private static void Note(string what)
        {
            if (Events.Count >= 24) Events.Dequeue();
            Events.Enqueue($"f{Time.frameCount.ToString(CultureInfo.InvariantCulture)} {what}");
        }

        // The clone survives a close (parked, header): Live = rig active with a created texture (shown / showable now).
        public bool Live => _clone && _rig && _rig.activeSelf && _rt && _rt.IsCreated();
        // Harness contract: a close parks the clone instead of tearing it down (builds stay flat over open / close cycles).
        public static bool KeepsClone => true;
        // Harness contract: a park keeps the render texture created (at most one created RuneSkinPreview texture after a close).
        public static bool KeepsTexture => true;
        public RenderTexture Texture => _rt;
        public GameObject Clone => _clone;
        public int Layer => _layer;
        public float Yaw => _yaw;
        // Share of the stage height the framed figure takes (1 - top - bottom margin) and the framed figure height in
        // metres (smoothed live renderer bounds, Frame).
        public float FigureShare => 1f - Top - Bottom;
        public static float FramedBodyHeight => Instance && !float.IsNaN(Instance._yMax) ? Instance._yMax - Instance._yMin : BodyH;

        // World point far from any playable area (worlds span about +-10500 m on x/z, terrain below ~1000 m).
        private static readonly Vector3 Origin = new Vector3(0f, 12000f, 0f);
        // The figure (live renderer bounds, feet .. helmet) fills the whole alcove height: Top / Bottom = view shares
        // free above the head / under the feet; CoreW = shoulder width kept inside a very narrow alcove (held weapons and
        // shields may overflow sideways, never shrink the figure: user 2026-10-28). BodyH = span before any bounds.
        private const float BodyH = 2.0f, Top = 0.05f, Bottom = 0.025f, CoreW = 0.8f, Fov = 30f, DegPerPixel = 0.45f;
        // Framing ease (1/s) and the bounds change ignored (m): equip changes glide, idle sway does not move the camera.
        private const float EaseRate = 10f, Deadband = 0.01f;

        private RawImage _image;
        private RectTransform _rect;
        private GameObject _rig, _clone;
        private VisEquipment _vis;
        private Camera _camera;
        private RenderTexture _rt;
        private Player _player;
        private int _layer = -1, _applied = -1;
        private float _yaw, _yMin = float.NaN, _yMax = float.NaN, _nearLo = float.NaN, _nearHi = float.NaN;
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly List<Vector3> _verts = new List<Vector3>();
        // Posed height span (MeasureHeight), the equipment revision it was measured for and the bake scratch mesh.
        private int _measuredFor = int.MinValue, _warnedSpanFor = int.MinValue, _settleAt;
        private const int SettleFrames = 30;
        private bool _clothSettled;
        private float _posedLo, _posedHi, _posedNearLo, _posedNearHi;
        private readonly List<Vector3> _points = new List<Vector3>();
        // Share of the height span at each end whose points' depth counts for the perspective fit (feet, helmet).
        private const float ExtremeBand = 0.04f;
        private Mesh _bake;
        private bool _placed, _hidden, _failed, _alphaChecked;
        // Runtime materials created while this component built / refreshed the clone (destroyed on teardown).
        private readonly List<Material> _owned = new List<Material>();
        private readonly List<Mesh> _ownedMeshes = new List<Mesh>();
        private readonly PreviewOwnership _ownership = new PreviewOwnership();
        private static bool _ownedLogged;
        private static readonly int VisibleHash = Animator.StringToHash("visible");
        private static bool _opaqueClear;
        private readonly List<Light> _worldLights = new List<Light>();
        private readonly List<Light> _swapped = new List<Light>();
        // The rig's key / fill / rim lights: enabled only inside Render. A light's culling mask does not keep it off the
        // world under the main camera's deferred path (Unity supports only 4 excluded layers there; the rig excludes 31),
        // so lights left enabled lit the whole world while the inventory was open (user 2026-10-23: "as if day comes";
        // run 20261023-161531 hud2 vs hud2-inv: world strip luma 209 -> 224, blue +35, i.e. a warm-white light added).
        private readonly List<Light> _rigLights = new List<Light>();

        public static CharacterPreview Create(RectTransform parent, string name)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            var image = rt.gameObject.AddComponent<RawImage>();
            image.raycastTarget = true; // drag to rotate
            image.color = Color.white;
            image.enabled = false;
            DollCell.Mark(image, "content", "live 3D character preview (render texture)");
            var preview = rt.gameObject.AddComponent<CharacterPreview>();
            preview._image = image;
            preview._rect = rt;
            rt.gameObject.SetActive(false);
            return preview;
        }

        // The local player's equipment or appearance changed (InventoryAdapter hooks): refresh on the next frame.
        public static void MarkDirty() => _revision++;

        public bool Failed => _failed;

        // Host placement: the stage the image covers (canvas units, top-left origin; same canvas, so the body follows the
        // GUI / skin scale with the layout). The body is framed to the whole stage height (Frame); the figure box only
        // gates visibility. An empty stage only hides the image while the inventory stays open (the clone is kept: no
        // rebuild on a transient layout state).
        public void Place(RectTransform canvas, Box box, Box figure)
        {
            if (_failed || !IsOpen())
            {
                if (gameObject.activeSelf) Close("place while closed");
                return;
            }
            _placed = true;
            _hidden = box.IsEmpty || figure.IsEmpty;
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            if (!_hidden) Geo.Place(canvas, _rect, box);
        }

        // The inventory's own open state. InventoryGui.IsVisible() stays true one frame after Hide (m_hiddenFrames <= 1,
        // InventoryGui.cs:1019): using it rebuilt the clone once per close (in-game run 20261022-174939, builds 18 / 10).
        private static bool IsOpen()
        {
            var gui = InventoryGui.instance;
            return gui && gui.m_animator && gui.m_animator.GetBool(VisibleHash);
        }

        // Hides the image and parks the clone (inventory closed).
        public void Close()
        {
            _checkAt = -1f; // a hidden open (ghost) never reaches the shown check
            Close("inventory hidden");
        }

        private void Close(string why)
        {
            _placed = false;
            Park(why);
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        private void Awake() => Instance = this;

        // Diagnostics only (prod 2026-11-24: doll backdrop without the figure after a trader; not reproduced by the
        // harness: preview-after-trade / preview-trade-open-inv PASS live in run 20261124-012359). Armed by every InventoryGui.Show (InventoryAdapter), checked by InventorySkin only while the inventory
        // is visible: one warning per open when the image is still not shown ~0.5 s later (deferred while a full window
        // covers the doll on purpose). Reads state, changes nothing.
        // Due = 0.5 s AND a few frames after the Show: one hitch frame (GC / UnloadUnusedAssets) passed the 0.5 s before the
        // preview's first LateUpdate (run 20261124-012359, 11th warning). A disabled component (harness control batch) is
        // off on purpose, no warning (the other 10).
        private static float _checkAt = -1f;
        private static int _checkFrame;
        private const int CheckFrames = 3;
        public static void ArmShownCheck()
        {
            if (IsOpen()) return; // a Show while open is the same open
            _checkAt = Time.unscaledTime + 0.5f;
            _checkFrame = Time.frameCount + CheckFrames;
        }

        public void CheckShown()
        {
            if (_checkAt < 0f) return;
            if (FullWindow.Any)
            {
                _checkAt = Time.unscaledTime + 0.5f; // covered on purpose: check 0.5 s after it closes
                _checkFrame = Time.frameCount + CheckFrames;
                return;
            }
            if (Time.unscaledTime < _checkAt || Time.frameCount < _checkFrame) return;
            if (!enabled)
            {
                _checkAt = -1f;
                return;
            }
            _checkAt = -1f;
            var concealed = Morgott.UI.Restyle.RenderGate.IsConcealed(transform);
            var span = FramedBodyHeight;
            // Shown = the LateUpdate path reached its end and framed a human-scale figure (a null bone skins to world (0,0,0),
            // giving a ~12 km span at Origin y=12000 and backing the camera out to ~24 km = 0 px with camera + RT still live).
            if (gameObject.activeInHierarchy && _image && _image.enabled && _camera && _camera.enabled && _rt && _rt.IsCreated()
                && !concealed && !_hidden && !_failed && span <= PreviewMath.MaxFramedSpan) return;
            var history = Events.ToArray();
            Plugin.Log.LogWarning("[Morgott.UI] character preview not shown 0.5 s after open: "
                + $"active={gameObject.activeSelf.ToString()}/{gameObject.activeInHierarchy.ToString()} image={(_image && _image.enabled).ToString()} "
                + $"placed={_placed.ToString()} hidden={_hidden.ToString()} failed={_failed.ToString()} concealed={concealed.ToString()} span={span.ToString("0.00", CultureInfo.InvariantCulture)}m "
                + $"gates='{Morgott.UI.Restyle.RenderGate.ConcealedBy(transform)}' suspended={Morgott.UI.Restyle.RenderGate.Suspended.ToString()} "
                + $"camera={(_camera && _camera.enabled).ToString()} rig={(_rig && _rig.activeSelf).ToString()} clone={((bool)_clone).ToString()} "
                + $"rt={(_rt ? $"{_rt.width.ToString(CultureInfo.InvariantCulture)}x{_rt.height.ToString(CultureInfo.InvariantCulture)} created={_rt.IsCreated().ToString()}" : "none")} "
                + $"history: {string.Join(" | ", history, Math.Max(0, history.Length - 8), Math.Min(8, history.Length))}");
        }

        // Closed (or no longer placed): park now. Still open: a transient disable, the rig stays live (header) but stops
        // rendering (the texture keeps its last frame, as without LateUpdate before the camera loop render).
        private void OnDisable()
        {
            if (_camera) _camera.enabled = false;
            SwapOut();
            if (!_placed || !IsOpen()) Park("disabled");
        }

        // Inventory closed: build (and dress) the clone ahead of the first open, then park it. Called every frame by
        // InventorySkin (this object is inactive while closed); a no-op once built for the current player. Skipped while
        // this component is disabled (autotest control batch) or the preview failed.
        public void Prewarm()
        {
            if (!enabled || _failed || IsOpen()) return;
            var player = Player.m_localPlayer;
            if (!player || player.IsDead()) return;
            if (_clone && _player == player) return;
            if (_clone) Teardown("player changed");
            if (!Build(player)) return;
            Refresh();
            Note("prewarm");
            Park("prewarmed");
        }

        // Deactivates the rig (camera, lights, animators, cloth stop); the clone, its materials and the render texture
        // (GPU memory included, EnsureTexture) are kept for the next open.
        private void Park(string why)
        {
            SwapOut();
            if (_rig && _rig.activeSelf)
            {
                _rig.SetActive(false);
                Note("park " + why);
            }
            if (_image) _image.enabled = false;
        }

        // Next open: the parked rig back on, cached world directional lights reused unless empty / destroyed.
        private void Unpark()
        {
            if (!_rig || _rig.activeSelf) return;
            _rig.SetActive(true);
            _settleAt = PreviewMath.UnparkSettleAt(_settleAt, Time.frameCount, SettleFrames);
            RefreshWorldLights();
            Note("unpark");
        }

        private void RefreshWorldLights()
        {
            if (_worldLights.Count > 0)
            {
                var valid = true;
                for (var i = 0; i < _worldLights.Count; i++)
                    if (!_worldLights[i]) { valid = false; break; }
                if (valid) return;
            }
            _worldLights.Clear();
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l && l.type == LightType.Directional && !l.transform.IsChildOf(_rig.transform)) _worldLights.Add(l);
        }

        private void OnDestroy()
        {
            Teardown("destroyed");
            if (Instance == this) Instance = null;
        }

        // The hidden first open (InventorySkin.GhostOpen) lasts ~1 shown frame (vanilla hides it when the spawn's "wakeup"
        // animation enters its cutscene tag): InventorySkin calls this after placing the doll in that frame, so the first
        // render + CheckAlpha readback happen behind the loading screen even when this LateUpdate already ran unplaced.
        public void RenderNow() => LateUpdate();

        private void LateUpdate()
        {
            var player = Player.m_localPlayer;
            if (!_placed || !IsOpen() || !player || player.IsDead())
            {
                Close(!_placed ? "not placed" : !IsOpen() ? "inventory closed" : "no live player");
                return;
            }
            if (_clone && _player != player) Teardown("player changed");
            if (!_clone && !Build(player)) return;
            Unpark();
            _camera.enabled = false; // on again below only when this frame shows the preview
            if (_hidden)
            {
                _image.enabled = false;
                return;
            }
            // Under a full window (stats, compendium) the doll panel is gated (FullWindow, RenderGate): the camera would
            // render the rig every frame into a texture nobody sees. The texture keeps its last frame for the return.
            if (Morgott.UI.Restyle.RenderGate.IsConcealed(transform)) return;
            var px = ScreenSize();
            var size = PreviewMath.TextureSize(px.x, px.y, 1f);
            if (size.W <= 0) return;
            EnsureTexture(size.W, size.H);
            if (_applied != _revision) Refresh();
            _image.enabled = true;
            Frame();
            // Drawn by Unity's camera loop this frame (enabled, depth below every scene / GUI camera), not by Camera.Render():
            // a manual render runs Canvas.willRenderCanvases, i.e. a second full uGUI layout / graphic rebuild of every
            // canvas per frame (run 20261122-234635: CanvasUpdateRegistry.PerformUpdate 2.2 calls/frame, this LateUpdate
            // 15.2 ms/frame with the 1070-row craft list open). The light / fog / ambient swap follows the camera (CameraHook).
            _camera.enabled = true;
            if (!_alphaChecked)
            {
                _alphaChecked = true;
                Render(); // once per session: the readback needs this frame's image now
                CheckAlpha();
            }
        }

        // The texture at the image's pixel size. A park keeps its GPU memory (KeepsTexture): releasing it on every close
        // made each open re-allocate the 4x MSAA colour + depth surfaces and their resolve target, a driver allocation
        // whose cost varied per open (run 20261027-224537: CharacterPreview.LateUpdate +4.9 ms on 3 of 10 re-opens, its
        // timed internals flat). Freed only on a resize or teardown (player change / logout / destroy).
        private void EnsureTexture(int w, int h)
        {
            if (!_rt || PreviewMath.NeedsResize(_rt.width, _rt.height, w, h)) MakeTexture(w, h);
            else if (!_rt.IsCreated()) _rt.Create(); // lost with the device (Unity re-creates on use; explicit here)
        }

        // On-screen pixel size of the image (any canvas mode / scale): the texture matches the pixels it covers.
        private Vector2 ScreenSize()
        {
            var canvas = _image.canvas ? _image.canvas.rootCanvas : null;
            var cam = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            _rect.GetWorldCorners(Corners);
            var a = RectTransformUtility.WorldToScreenPoint(cam, Corners[0]);
            var b = RectTransformUtility.WorldToScreenPoint(cam, Corners[2]);
            return new Vector2(Mathf.Abs(b.x - a.x), Mathf.Abs(b.y - a.y));
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        // ------------------------------------------------------------------ build / teardown

        private bool Build(Player player)
        {
            var prefab = Game.instance ? Game.instance.m_playerPrefab : null;
            if (!prefab) return false;
            if (_layer < 0) _layer = PreviewMath.PickLayer(LayerMask.LayerToName);
            if (_layer < 0)
            {
                Fail("no free culling layer");
                return false;
            }
            var before = MaterialIds();
            _ownership.SetBaseline(before);
            try
            {
                _player = player;
                _rig = new GameObject("RuneSkinPreviewRig");
                _rig.SetActive(false);
                _rig.transform.position = Origin;
                _clone = Instantiate(prefab, _rig.transform);
                LiveClones++;
                _clone.name = "RuneSkinPreviewCharacter";
                _clone.transform.localPosition = Vector3.zero;
                _clone.transform.localRotation = Quaternion.Euler(0f, _yaw, 0f);
                _vis = _clone.GetComponent<VisEquipment>();
                if (!_vis) throw new InvalidOperationException("player prefab has no VisEquipment");
                _vis.m_playerComponent = null;
                _vis.enabled = false; // Awake still runs on activation; never joins VisEquipment.Instances
                Strip(_clone, build: true);
                BuildRig();
                SetLayer(_rig.transform, _layer);
                var force = ZNetView.m_forceDisableInit;
                ZNetView.m_forceDisableInit = true; // the clone's ZNetView destroys itself in Awake (no ZDO)
                try { _rig.SetActive(true); }
                finally { ZNetView.m_forceDisableInit = force; }
                foreach (var animator in _clone.GetComponentsInChildren<Animator>(true))
                {
                    animator.updateMode = AnimatorUpdateMode.Normal;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    animator.applyRootMotion = false;
                    animator.fireEvents = false; // the receivers (CharacterAnimEvent) are stripped
                    animator.keepAnimatorStateOnDisable = true; // a park / unpark resumes the idle loop (no spawn pose)
                    foreach (var p in animator.parameters)
                        if (p.type == AnimatorControllerParameterType.Bool && (p.name == "onGround" || p.name == "wakeup"))
                            animator.SetBool(p.nameHash, p.name == "onGround");
                    // Past the spawn / wake-up state the prefab starts in (in-game run 20261022-174939: kneeling figure
                    // on open) into the idle loop.
                    for (var i = 0; i < 4; i++) animator.Update(2f);
                }
                _worldLights.Clear();
                RefreshWorldLights();
                _applied = -1;
                Builds++;
                Note("build");
                Adopt(before);
                return true;
            }
            catch (Exception e)
            {
                Adopt(before);
                Fail(e.ToString());
                Teardown("build failed");
                return false;
            }
        }

        private void BuildRig()
        {
            var camGo = new GameObject("RuneSkinPreviewCamera");
            camGo.transform.SetParent(_rig.transform, false);
            _camera = camGo.AddComponent<Camera>();
            camGo.AddComponent<CameraHook>().Owner = this;
            _camera.enabled = false; // enabled by LateUpdate while shown (camera loop); Render only for a readback
            _camera.depth = -100f; // before the cameras whose UI shows the texture: this frame's image, not last frame's
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.cullingMask = 1 << _layer;
            _camera.fieldOfView = Fov;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 30f;
            _camera.allowHDR = false;
            _camera.allowMSAA = true;
            _camera.useOcclusionCulling = false;
            _camera.depthTextureMode = DepthTextureMode.None;
            AddLight("Key", new Vector3(-0.45f, -0.55f, -1f), ThemeTokens.GetColor("color.inv.preview.key", new Color(1f, 0.93f, 0.82f)), ThemeTokens.GetFloat("scale.inv.preview.key", 1.15f));
            AddLight("Fill", new Vector3(0.7f, -0.15f, -1f), ThemeTokens.GetColor("color.inv.preview.fill", new Color(0.62f, 0.7f, 0.85f)), ThemeTokens.GetFloat("scale.inv.preview.fill", 0.45f));
            AddLight("Rim", new Vector3(0.2f, -0.35f, 1f), ThemeTokens.GetColor("color.inv.preview.rim", new Color(1f, 0.78f, 0.5f)), ThemeTokens.GetFloat("scale.inv.preview.rim", 0.7f));
        }

        private void AddLight(string name, Vector3 direction, Color color, float intensity)
        {
            var go = new GameObject("RuneSkinPreview" + name);
            go.transform.SetParent(_rig.transform, false);
            go.transform.rotation = Quaternion.LookRotation(direction.normalized);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.color = color;
            l.intensity = intensity;
            l.shadows = LightShadows.None;
            l.cullingMask = 1 << _layer;
            l.renderMode = LightRenderMode.ForcePixel;
            l.enabled = false; // only while the preview camera renders (Render)
            _rigLights.Add(l);
        }

        private void MakeTexture(int w, int h)
        {
            FreeTexture();
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
            {
                name = "RuneSkinPreview",
                antiAliasing = 4,
                useMipMap = false,
                autoGenerateMips = false
            };
            _rt.Create();
            LiveTextures++;
            if (_camera) _camera.targetTexture = _rt;
            _image.texture = _rt;
            _image.enabled = true;
        }

        private void FreeTexture()
        {
            if (_camera) _camera.targetTexture = null;
            if (_image) { _image.texture = null; _image.enabled = false; }
            if (!_rt) return;
            _rt.Release();
            Destroy(_rt);
            _rt = null;
            LiveTextures--;
        }

        private void Teardown(string why)
        {
            if (_clone || _rt || _rig) Note("teardown " + why);
            FreeTexture();
            if (_clone)
            {
                ClaimClone(_clone);
                LiveClones--;
            }
            foreach (var m in _owned)
                if (m && !SharedWithPlayer(m)) Destroy(m);
            _owned.Clear();
            foreach (var m in _ownedMeshes)
                if (m) Destroy(m);
            _ownedMeshes.Clear();
            _ownership.Reset();
            if (_rig) Destroy(_rig);
            _rig = _clone = null;
            _vis = null;
            SwapOut();
            _camera = null;
            _player = null;
            _worldLights.Clear();
            _rigLights.Clear();
            _applied = -1;
            _yMin = _yMax = _nearLo = _nearHi = float.NaN; // next build snaps its framing
            _measuredFor = int.MinValue;
            _warnedSpanFor = int.MinValue;
            _settleAt = 0;
            if (_bake)
            {
                Destroy(_bake);
                _bake = null;
            }
        }

        // Runtime materials / meshes on the clone's renderers (PreviewOwnership: not in the pre-build baseline) are the
        // clone's: Renderer.material(s) copies of VisEquipment (m_bodyModel, VisEquipment.cs:636-700, :1025-1125) and of
        // item scripts, new Material(...) copies under any name, MeshFilter.mesh / skinned mesh instances. Unity never
        // frees them with the GameObject. Claimed before and after every refresh (an item replaced by the refresh had its
        // late-made copies claimed first) and at teardown, then destroyed there.
        private void ClaimClone(GameObject root)
        {
            if (!root || !_ownership.HasBaseline) return;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (var m in r.sharedMaterials)
                    if (m && _ownership.Claim(m.GetInstanceID(), Internal(m))) _owned.Add(m);
                if (r is SkinnedMeshRenderer s) ClaimMesh(s.sharedMesh);
            }
            foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
                ClaimMesh(f.sharedMesh);
        }

        private void ClaimMesh(Mesh m)
        {
            if (m && _ownership.Claim(m.GetInstanceID(), Internal(m))) _ownedMeshes.Add(m);
        }

        private static bool Internal(UnityEngine.Object o) => (o.hideFlags & HideFlags.DontSave) != HideFlags.None;
        private void Fail(string why)
        {
            _failed = true;
            _placed = false;
            Plugin.Log.LogWarning($"[Morgott.UI] character preview off (silhouette stays): {why}");
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ per change / per frame

        private void Refresh()
        {
            _applied = _revision;
            if (!_vis || !_player) return;
            ClaimClone(_clone);
            try
            {
                _player.SetupVisEquipment(_vis, false);
                _vis.UpdateVisuals();
                // UpdateVisuals colors hair/beard BEFORE UpdateEquipmentVisuals instantiates newly visible ones;
                // _vis is disabled so no next-frame CustomUpdate would color them after removing a helmet.
                if (_vis.m_isPlayer && !_vis.m_isArmorStand) _vis.UpdateColors();
                Strip(_clone, build: false);
                SetLayer(_clone.transform, _layer);
            }
            // Claimed from the clone (ClaimClone), no scene-wide FindObjectsOfTypeAll window: four full object-table
            // scans on every open after an equipment change.
            finally { ClaimClone(_clone); }
            Refreshes++;
        }

        // Material ownership by creation window: every material that appears while this component synchronously
        // builds or refreshes the clone (renderer.material instances of VisEquipment / item scripts, copies made with
        // new Material(...) that keep the source name) is the clone's; Unity never frees them with the GameObject
        // (in-game run 20261022-174939: +2 materials per build). Meshes the same way (MeshFilter.mesh /
        // SkinnedMeshRenderer instancing by item scripts: "<mesh> Instance" copies). Unity-internal (DontSave) ones are
        // left alone.
        private static HashSet<int> MaterialIds()
        {
            var ids = new HashSet<int>();
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                if (m) ids.Add(m.GetInstanceID());
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
                if (m) ids.Add(m.GetInstanceID());
            return ids;
        }

        private void Adopt(HashSet<int> before)
        {
            var added = 0;
            var names = new List<string>();
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                if (m && !before.Contains(m.GetInstanceID()) && (m.hideFlags & HideFlags.DontSave) == HideFlags.None)
                {
                    _ownership.Claim(m.GetInstanceID(), false);
                    _owned.Add(m);
                    added++;
                    if (names.Count < 8) names.Add(m.name);
                }
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
                if (m && !before.Contains(m.GetInstanceID()) && (m.hideFlags & HideFlags.DontSave) == HideFlags.None && !_ownedMeshes.Contains(m))
                {
                    _ownership.Claim(m.GetInstanceID(), false);
                    _ownedMeshes.Add(m);
                    added++;
                    if (names.Count < 8) names.Add("mesh " + m.name);
                }
            if (added > 0 && !_ownedLogged)
            {
                _ownedLogged = true;
                Plugin.Log.LogInfo($"[Morgott.UI] character preview owns {added.ToString(CultureInfo.InvariantCulture)} runtime material(s) / mesh(es): {string.Join(", ", names)}");
            }
        }

        private static bool SharedWithPlayer(Material m)
        {
            var player = Player.m_localPlayer;
            if (!player) return false;
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
                foreach (var pm in r.sharedMaterials)
                    if (pm == m) return true;
            return false;
        }

        private void Frame()
        {
            _clone.transform.localRotation = Quaternion.Euler(0f, _yaw, 0f);
            var aspect = _rt.height > 0 ? (float)_rt.width / _rt.height : 1f;
            MeasureHeight(out var lo, out var hi, out var nearLo, out var nearHi);
            var dt = Time.unscaledDeltaTime;
            _yMin = PreviewMath.Smooth(_yMin, lo, dt, EaseRate, Deadband);
            _yMax = PreviewMath.Smooth(_yMax, hi, dt, EaseRate, Deadband);
            _nearLo = PreviewMath.Smooth(_nearLo, nearLo, dt, EaseRate, Deadband);
            _nearHi = PreviewMath.Smooth(_nearHi, nearHi, dt, EaseRate, Deadband);
            var (d, cy) = PreviewMath.FitHeight(_yMin, _yMax, aspect, Fov, Top, Bottom, CoreW, _nearLo, _nearHi);
            _camera.aspect = aspect;
            _camera.farClipPlane = d + 10f;
            _camera.transform.position = Origin + new Vector3(0f, cy, d);
            _camera.transform.rotation = Quaternion.LookRotation(Vector3.back);
            var clear = ThemeTokens.GetColor("color.inv.preview.clear", new Color(0f, 0f, 0f, 0f));
            if (_opaqueClear) clear.a = 1f;
            _camera.backgroundColor = clear;
        }

        // World height span of the clone's drawn meshes in the current pose (body, armour, hair, helmet, held / back
        // items): feet .. top of head or helmet, relative to the rig origin; yaw turns about the vertical axis and leaves it
        // unchanged. Skinned meshes are baked (BakeMesh) — their culling AABB is the rest-pose localBounds, ~14% of the
        // height looser than the idle pose (run 20261028-003302: figure 77% of the alcove for 91% framed). Measured once
        // per build / equipment refresh (MeasuredFor), cached between: idle sway never moves the camera. Static meshes:
        // mesh vertices (AABB corners when the mesh is not readable). No drawn mesh: 0 .. BodyH.
        // `nearLo` / `nearHi`: horizontal radius (around the turn axis) of the points in the lowest / highest
        // ExtremeBand of the span (feet / helmet): the depth they reach toward the camera at any yaw (FitHeight).
        private void MeasureHeight(out float lo, out float hi, out float nearLo, out float nearHi)
        {
            // One re-measure SettleFrames after a refresh: items attached by it (MagicaCloth BuildAndRun is async) are not
            // in their settled pose in the refresh frame, and that first measure was cached until the next equip change.
            var settle = _settleAt > 0 && Time.frameCount >= _settleAt;
            if (settle) _settleAt = 0;
            if (_measuredFor == _applied && _clone && !settle)
            {
                lo = _posedLo;
                hi = _posedHi;
                nearLo = _posedNearLo;
                nearHi = _posedNearHi;
                return;
            }
            if (_measuredFor != _applied) _settleAt = Time.frameCount + SettleFrames;
            // A Unity Cloth's render bounds come from its simulation: in the refresh frame the cloth just attached has
            // not simulated at the preview pose yet and its bounds are those of the bone skinning (troll cape2: -8.99..46.82 m,
            // run 20261104-184701; the figure shrank on every equip until the re-measure). Cloth joins at the re-measure.
            _clothSettled = settle;
            _measuredFor = _applied;
            lo = float.MaxValue;
            hi = float.MinValue;
            nearLo = nearHi = 0f;
            if (!_bake) _bake = new Mesh { name = "RuneSkinPreviewBake" };
            _clone.GetComponentsInChildren(false, _renderers);
            // Diagnostics (Note / History): the renderers holding the span's ends.
            Renderer low = null, high = null;
            float lowY = float.MaxValue, highY = float.MinValue;
            foreach (var r in _renderers)
            {
                if (!r || !r.enabled) continue;
                var first = _points.Count;
                Collect(r);
                for (var i = first; i < _points.Count; i++)
                {
                    if (_points[i].y < lowY) { lowY = _points[i].y; low = r; }
                    if (_points[i].y > highY) { highY = _points[i].y; high = r; }
                }
            }
            if (low) Note($"measure {lowY.ToString("0.00", CultureInfo.InvariantCulture)}..{highY.ToString("0.00", CultureInfo.InvariantCulture)} m low '{low.name}' high '{(high ? high.name : "-")}'");
            foreach (var p in _points)
            {
                if (p.y < lo) lo = p.y;
                if (p.y > hi) hi = p.y;
            }
            if (lo > hi)
            {
                lo = 0f;
                hi = BodyH;
            }
            else
            {
                var band = (hi - lo) * ExtremeBand;
                foreach (var p in _points)
                {
                    if (p.y <= lo + band) nearLo = Mathf.Max(nearLo, Mathf.Sqrt(p.x * p.x + p.z * p.z));
                    if (p.y >= hi - band) nearHi = Mathf.Max(nearHi, Mathf.Sqrt(p.x * p.x + p.z * p.z));
                }
            }
            _renderers.Clear();
            _verts.Clear();
            _points.Clear();
            _bake.Clear();
            _posedLo = lo;
            _posedHi = hi;
            _posedNearLo = nearLo;
            _posedNearHi = nearHi;
            if (hi - lo > PreviewMath.MaxFramedSpan && _warnedSpanFor != _applied)
            {
                _warnedSpanFor = _applied;
                Plugin.Log.LogWarning($"[Morgott.UI] character preview framing outlier: {lo.ToString("0.00", CultureInfo.InvariantCulture)}..{hi.ToString("0.00", CultureInfo.InvariantCulture)} m (settle={settle.ToString()}, low '{(low ? low.name : "-")}', high '{(high ? high.name : "-")}')");
            }
        }

        // The drawn mesh points of one renderer (rig-relative) into _points.
        private void Collect(Renderer r)
        {
            if (r is SkinnedMeshRenderer s)
            {
                if (!s.sharedMesh) return;
                // A Unity Cloth draws its simulated vertices, not the bone skinning BakeMesh returns: Warfare's cape2
                // (lossyScale 95, bind poses off the body skeleton) skins to -30..45 m while its cloth hangs on the body.
                // Measured by its render bounds, the world AABB Unity computes from the simulation (on the body: probe runs
                // 20261104-174443-2 / -181346).
                if (s.TryGetComponent<Cloth>(out var cloth) && cloth.enabled)
                {
                    if (_clothSettled) AddCorners(s.bounds);
                    return;
                }
                s.BakeMesh(_bake, true); // scaled local space: localToWorldMatrix to world
                _bake.GetVertices(_verts);
                var m = s.transform.localToWorldMatrix;
                foreach (var v in _verts) _points.Add(m.MultiplyPoint3x4(v) - Origin);
            }
            else if (r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh && mf.sharedMesh.isReadable)
            {
                mf.sharedMesh.GetVertices(_verts);
                var m = r.transform.localToWorldMatrix;
                foreach (var v in _verts) _points.Add(m.MultiplyPoint3x4(v) - Origin);
            }
            else if (r is MeshRenderer) AddCorners(r.bounds);
        }

        private void AddCorners(Bounds b)
        {
            if (b.size.sqrMagnitude <= 0f) return;
            for (var c = 0; c < 8; c++)
                _points.Add(b.center - Origin + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1)));
        }

        // A synchronous render now (CheckAlpha readback, harness path cost); the shown frames are drawn by the camera loop.
        // The swap runs in the camera callbacks either way.
        private void Render()
        {
            try { DrawCamera(); }
            finally { SwapOut(); }
        }

        // The camera's render alone (culling, skinning, draw submission; rp-open-hitch inner attribution).
        private void DrawCamera() => _camera.Render();

        // Time of day / weather independent: world directional lights off, rig lights on, fog off, flat ambient for this
        // camera's cull + render only, camera loop and manual Render alike. Per-camera messages on the camera's own object
        // (CameraHook), not the static Camera.onPreCull / onPostRender: another subscriber throwing there would skip the
        // restore. SwapOut is idempotent; park, disable and teardown call it too.
        private sealed class CameraHook : MonoBehaviour
        {
            public CharacterPreview Owner;
            private void OnPreCull() { if (Owner) Owner.SwapIn(); }
            private void OnPostRender() { if (Owner) Owner.SwapOut(); }
        }

        private bool _swappedIn, _fog;
        private AmbientMode _ambientMode;
        private Color _ambient;
        private float _ambientIntensity;

        private void SwapIn()
        {
            if (_swappedIn) return;
            _swappedIn = true;
            _fog = RenderSettings.fog;
            _ambientMode = RenderSettings.ambientMode;
            _ambient = RenderSettings.ambientLight;
            _ambientIntensity = RenderSettings.ambientIntensity;
            _swapped.Clear();
            foreach (var l in _worldLights)
                if (l && l.enabled && (l.cullingMask & (1 << _layer)) != 0)
                {
                    l.enabled = false;
                    _swapped.Add(l);
                }
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = ThemeTokens.GetColor("color.inv.preview.ambient", new Color(0.36f, 0.34f, 0.32f));
            RenderSettings.ambientIntensity = 1f;
            foreach (var l in _rigLights)
                if (l) l.enabled = true;
        }

        private void SwapOut()
        {
            if (!_swappedIn) return;
            _swappedIn = false;
            foreach (var l in _rigLights)
                if (l) l.enabled = false;
            foreach (var l in _swapped)
                if (l) l.enabled = true;
            _swapped.Clear();
            RenderSettings.fog = _fog;
            RenderSettings.ambientMode = _ambientMode;
            RenderSettings.ambientLight = _ambient;
            RenderSettings.ambientIntensity = _ambientIntensity;
        }

        // Once per session: shaders that write alpha 0 for opaque surfaces would leave the transparent-cleared texture
        // invisible on the RawImage; then the preview clears to an opaque theme colour instead.
        private void CheckAlpha()
        {
            if (_opaqueClear) return;
            var s = Sample();
            if (s.ColorCoverage > 0.01f && s.Coverage < s.ColorCoverage * 0.1f)
            {
                _opaqueClear = true;
                Plugin.Log.LogInfo($"[Morgott.UI] character preview: shaders write no alpha (coverage {s.Coverage.ToString("0.000", CultureInfo.InvariantCulture)} vs colour {s.ColorCoverage.ToString("0.000", CultureInfo.InvariantCulture)}): opaque background");
            }
        }

        // Diagnostics (autotest, CheckAlpha): share of pixels with alpha, share differing from the clear colour, and a
        // coarse hash of the image. Reads the texture back (GPU stall): not for per-frame use.
        public PreviewSample Sample()
        {
            var result = new PreviewSample();
            if (!_rt) return result;
            var prev = RenderTexture.active;
            var tex = new Texture2D(_rt.width, _rt.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = _rt;
                tex.ReadPixels(new Rect(0, 0, _rt.width, _rt.height), 0, 0, false);
                tex.Apply(false);
                var px = tex.GetPixels32();
                var bg = (Color32)(_camera ? _camera.backgroundColor : Color.clear);
                int alpha = 0, color = 0, hash = 17;
                double luma = 0;
                for (var i = 0; i < px.Length; i++)
                {
                    var p = px[i];
                    if (p.a > 25) alpha++;
                    if (Math.Abs(p.r - bg.r) + Math.Abs(p.g - bg.g) + Math.Abs(p.b - bg.b) > 24)
                    {
                        color++;
                        luma += (0.2126 * p.r + 0.7152 * p.g + 0.0722 * p.b) / 255.0;
                    }
                    if (i % 61 == 0) hash = unchecked(hash * 31 + (p.r >> 4) * 256 + (p.g >> 4) * 16 + (p.b >> 4));
                }
                result.Coverage = px.Length > 0 ? (float)alpha / px.Length : 0f;
                result.ColorCoverage = px.Length > 0 ? (float)color / px.Length : 0f;
                result.Luma = color > 0 ? (float)(luma / color) : 0f;
                result.Hash = hash;
                result.Width = _rt.width;
                result.Height = _rt.height;
            }
            finally
            {
                RenderTexture.active = prev;
                Destroy(tex);
            }
            return result;
        }

        public struct PreviewSample
        {
            public float Coverage, ColorCoverage, Luma; // Luma: mean luminance of the drawn (non-background) pixels
            public int Hash, Width, Height;
        }

        // ------------------------------------------------------------------ drag

        public void OnBeginDrag(PointerEventData eventData) { }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left) return;
            _yaw = PreviewMath.Yaw(_yaw, eventData.delta.x, DegPerPixel);
        }

        // ------------------------------------------------------------------ strip

        // Visual-only: everything but transforms, renderers, meshes, LOD groups, animators, particle systems, cloth
        // (Unity / MagicaCloth2), the clone's VisEquipment and MaterialMan's notifier goes; the clone's ZNetView stays
        // until activation (VisEquipment.Awake reads it; it then destroys itself). Removed in RequireComponent order,
        // so Unity never refuses (and logs) a removal.
        private static void Strip(GameObject root, bool build)
        {
            var pending = new List<Component>();
            foreach (var c in root.GetComponentsInChildren<Component>(true))
                if (c && !Keep(c, build)) pending.Add(c);
            for (var pass = 0; pass < 8 && pending.Count > 0; pass++)
            {
                var progress = false;
                for (var i = pending.Count - 1; i >= 0; i--)
                {
                    var c = pending[i];
                    if (!c) { pending.RemoveAt(i); continue; }
                    if (Required(c)) continue;
                    DestroyImmediate(c);
                    pending.RemoveAt(i);
                    progress = true;
                }
                if (!progress) break;
            }
            foreach (var c in pending)
                if (c is Behaviour b) b.enabled = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
        }

        private static bool Keep(Component c, bool build)
        {
            if (c is Transform || c is Renderer || c is MeshFilter || c is LODGroup || c is Animator || c is VisEquipment || c is MaterialManNotifier) return true;
            if (build && c is ZNetView) return true;
            var t = c.GetType();
            var ns = t.Namespace ?? "";
            return t.FullName == "UnityEngine.ParticleSystem" || t.FullName == "UnityEngine.Cloth" || ns.StartsWith("MagicaCloth2", StringComparison.Ordinal);
        }

        private static bool Required(Component c)
        {
            var type = c.GetType();
            foreach (var other in c.GetComponents<Component>())
            {
                if (!other || other == c) continue;
                foreach (RequireComponent req in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                    if (Needs(req.m_Type0, type) || Needs(req.m_Type1, type) || Needs(req.m_Type2, type)) return true;
            }
            return false;
        }

        private static bool Needs(Type required, Type have) => required != null && required.IsAssignableFrom(have);

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (var i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }
    }
}
