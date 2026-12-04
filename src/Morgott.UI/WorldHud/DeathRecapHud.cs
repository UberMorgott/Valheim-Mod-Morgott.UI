using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using Morgott.Core;
using Morgott.UI.PlayerHud;
using Morgott.UI.Theme;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Morgott.UI.WorldHud
{
    public static class DeathRecapConfig
    {
        public static ConfigEntry<bool> Enabled { get; private set; }
        public static ConfigEntry<KeyCode> ToggleKey { get; private set; }
        public static ConfigEntry<bool> StartCollapsed { get; private set; }

        public static bool On => Enabled != null && Enabled.Value;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind("DeathRecap", "Enabled", true,
                "Show a collapsible 3-second incoming damage recap panel when knocked down or killed.");
            ToggleKey = config.Bind("DeathRecap", "ToggleKey", KeyCode.H,
                "Hotkey to collapse or expand the damage recap panel (works while downed or dead).");
            StartCollapsed = config.Bind("DeathRecap", "StartCollapsed", false,
                "Start the damage recap panel collapsed to a compact pill instead of expanded.");
        }
    }

    // Collapsible 3-second knockdown / death incoming damage recap HUD panel (Morgott.Core DamageRecap.Local).
    // Lives on its own ScreenSpaceOverlay Canvas above Hud.UpdateBlackScreen and below Pause Menu modals / tooltips,
    // anchored upper-right (-24, -415) below the minimap & biome plaque so it never overlaps minimap, BleedBarHud, GiveUpHud, or center death text.
    public sealed class DeathRecapHud : MonoBehaviour
    {
        private const string CanvasObjectName = "RuneSkin_DeathRecap";
        private const float MarginRight = 24f;
        private const float MarginTop = 415f;
        private const float PadX = 16f;
        private const float InnerW = DeathRecapMath.ExpandedWidth - 2f * PadX;

        private const float ColTimeX = 8f, ColTimeW = 56f;
        private const float ColSourceX = 70f, ColSourceW = 152f;
        private const float ColTypeX = 228f, ColTypeW = 74f;
        private const float ColDamageX = 306f, ColDamageW = 130f;

        private static readonly Color PanelBacking = new Color(0.043f, 0.075f, 0.094f, 0.94f); // #0B1318
        private static readonly Color PanelFrameTint = new Color(0.70f, 0.90f, 0.92f, 0.96f);  // crisp teal-slate RuneSkin frame
        private static readonly Color BorderFallback = new Color(0.173f, 0.431f, 0.451f, 0.95f); // #2C6E73
        private static readonly Color DividerStrong = new Color(0.173f, 0.431f, 0.451f, 0.80f);  // #2C6E73CC
        private static readonly Color DividerSubtle = new Color(0.133f, 0.271f, 0.298f, 0.72f);
        private static readonly Color VerticalSepColor = new Color(0.22f, 0.34f, 0.37f, 0.85f);
        private static readonly Color RowEvenTint = new Color(0.086f, 0.149f, 0.184f, 0.56f);
        private static readonly Color RowOddTint = new Color(0f, 0f, 0f, 0f);
        private static readonly Color RowLethalTint = new Color(0.42f, 0.09f, 0.11f, 0.48f);
        private static readonly Color LethalAccentColor = new Color(0.91f, 0.23f, 0.27f, 1f);
        private static readonly Color CrimsonText = new Color(1f, 0.361f, 0.361f, 1f);     // #FF5C5C
        private static readonly Color CyanText = new Color(0.322f, 0.820f, 0.878f, 1f);    // #52D1E0
        private static readonly Color GoldStarColor = new Color(0.949f, 0.788f, 0.298f, 1f); // #F2C94C
        private static readonly Color HeaderTextColor = new Color(0.933f, 0.957f, 0.969f, 1f);
        private static readonly Color BodyTextColor = new Color(0.902f, 0.925f, 0.937f, 1f);
        private static readonly Color MutedTextColor = new Color(0.588f, 0.647f, 0.675f, 1f);
        private static readonly Color SummaryHitsColor = new Color(0.773f, 0.812f, 0.831f, 1f);
        private static readonly Color FooterTextColor = new Color(0.486f, 0.553f, 0.588f, 1f);
        private static readonly Color ButtonTint = new Color(0.78f, 0.90f, 0.92f, 1f);

        private sealed class RowUi
        {
            public RectTransform Root;
            public Image Bg, LethalBar, LethalSkull;
            public TMP_Text TimeText, SourceText, StarExtra, TypeText, DamageText;
            public readonly Image[] Stars = new Image[3];
        }

        private static DeathRecapHud _instance;

        private readonly HudArt _art = new HudArt("DeathRecap");
        private readonly List<DeathRecapRow> _rowsData = new List<DeathRecapRow>(DeathRecapMath.MaxVisibleRows);
        private readonly RowUi[] _rowPool = new RowUi[DeathRecapMath.MaxVisibleRows];

        private GameObject _canvasGo;
        private Canvas _canvas;
        private RectTransform _expandedRoot, _collapsedRoot;
        private Image _expGlass, _expFrame, _colGlass, _colFrame;
        private Image _headerSkull, _pillSkull, _collapseBtnImg, _pillPlusImg;
        private Button _headerHitBtn, _collapseBtn, _pillBtn;
        private TMP_Text _titleText, _collapseBtnLabel;
        private TMP_Text _sumHpText, _sumMitText, _sumHitsText;
        private RectTransform _sumSep1, _sumSep2;
        private TMP_Text _colTimeHdr, _colSourceHdr, _colTypeHdr, _colDamageHdr;
        private TMP_Text _footerText;
        private TMP_Text _pillText, _pillPlusLabel;
        private RectTransform _pillPlusRt;

        private bool _built;
        private bool _visible;
        private bool _collapsed;
        private int _lastVersion = int.MinValue;
        private DamageRecapTrigger _lastTrigger = DamageRecapTrigger.None;
        private int _lastThemeRev = -1;
        private string _lastLang;
        private KeyCode _lastToggleKey = (KeyCode)(-1);
        private float _lastScaleFactor = -1f;
        private int _lastSortOrder = int.MinValue;

        public static bool IsVisible => _instance && _instance._visible;
        public static bool IsCollapsed => _instance && _instance._collapsed;

        internal static bool WantsUnlockedCursor()
        {
            if (!_instance || !_instance._visible) return false;
            var trigger = _instance._lastTrigger;
            if (Player.m_localPlayer && Player.m_localPlayer.IsDead())
                trigger = DamageRecapTrigger.Death;
            var altHeld = ZInput.instance != null
                && (ZInput.GetKey(KeyCode.LeftAlt, false) || ZInput.GetKey(KeyCode.RightAlt, false));
            return DeathRecapMath.ShouldUnlockCursor(true, trigger, altHeld, Menu.IsVisible());
        }

        public static void Attach(GameObject host)
        {
            if (!_instance && host) _instance = host.AddComponent<DeathRecapHud>();
        }

        private void OnDestroy()
        {
            if (_canvasGo) Destroy(_canvasGo);
            _canvasGo = null;
            if (_instance == this) _instance = null;
        }

        private void Update()
        {
            var buf = DamageRecap.Local;
            var hud = Hud.instance;
            var player = Player.m_localPlayer;
            var playerExists = (bool)player;
            var playerDead = playerExists && player.IsDead();
            var playerDowned = playerExists && !playerDead && IsPlayerDowned(player);

            var show = DeathRecapMath.ShouldShow(
                DeathRecapConfig.On,
                (bool)hud,
                buf.HasSnapshot,
                playerExists,
                playerDead,
                playerDowned,
                _visible);

            if (!show)
            {
                if (_visible || (_canvasGo && _canvasGo.activeSelf))
                    HideAndReset();
                return;
            }

            if (!_built) BuildUi();

            var key = DeathRecapConfig.ToggleKey != null ? DeathRecapConfig.ToggleKey.Value : KeyCode.H;
            var lang = Localization.instance != null ? Localization.instance.GetSelectedLanguage() : null;
            var themeRev = ThemeTokens.Revision;

            if (!_visible)
            {
                _visible = true;
                _canvasGo.SetActive(true);
                _canvas.enabled = true;
            }

            SyncCanvasOrderAndScale(hud);

            if (themeRev != _lastThemeRev)
            {
                RestyleTheme();
                _lastThemeRev = themeRev;
            }

            var trigger = buf.Trigger;
            var needsRefresh = buf.Version != _lastVersion
                || !ReferenceEquals(lang, _lastLang)
                || key != _lastToggleKey;

            if (needsRefresh)
            {
                var startCollapsed = DeathRecapConfig.StartCollapsed != null && DeathRecapConfig.StartCollapsed.Value;
                _collapsed = DeathRecapMath.ResolveCollapsed(_collapsed, _lastTrigger, trigger, startCollapsed);
                _lastTrigger = trigger;
                _lastVersion = buf.Version;
                _lastLang = lang;
                _lastToggleKey = key;
                RefreshContent(buf, key);
                ApplyCollapseVisual();
            }

            if (key != KeyCode.None && ZInput.instance != null && !IsTextInputFocused() && ZInput.GetKeyDown(key, false))
                ToggleCollapse();
        }

        private void HideAndReset()
        {
            _visible = false;
            _lastTrigger = DamageRecapTrigger.None;
            _lastVersion = int.MinValue;
            if (_canvas) _canvas.enabled = false;
            if (_canvasGo && _canvasGo.activeSelf) _canvasGo.SetActive(false);
            if (_expandedRoot && _expandedRoot.gameObject.activeSelf) _expandedRoot.gameObject.SetActive(false);
            if (_collapsedRoot && _collapsedRoot.gameObject.activeSelf) _collapsedRoot.gameObject.SetActive(false);
        }

        private static bool IsPlayerDowned(Player player)
        {
            var nview = player.m_nview;
            if (!nview) return false;
            var zdo = nview.GetZDO();
            if (zdo == null) return false;
            return Services.TryGet(out IDownedInfo downed) && downed.IsDowned(zdo);
        }

        private static bool IsTextInputFocused()
        {
            if ((Chat.instance && Chat.instance.HasFocus()) || global::Console.IsVisible() || TextInput.IsVisible())
                return true;
            var es = EventSystem.current;
            if (!es || !es.currentSelectedGameObject) return false;
            var go = es.currentSelectedGameObject;
            if (go.TryGetComponent<TMP_InputField>(out var tmp) && tmp.isFocused) return true;
            if (go.TryGetComponent<InputField>(out var legacy) && legacy.isFocused) return true;
            return false;
        }

        private void SyncCanvasOrderAndScale(Hud hud)
        {
            var hudCanvas = hud ? hud.GetComponentInParent<Canvas>() : null;
            var hudRoot = hudCanvas ? hudCanvas.rootCanvas : null;
            var scale = hudRoot && hudRoot.scaleFactor > 0.01f ? hudRoot.scaleFactor : 1f;
            if (!Mathf.Approximately(scale, _lastScaleFactor))
            {
                _lastScaleFactor = scale;
                _canvas.scaleFactor = scale;
            }
            if (hudRoot) _art.SyncPpu(hudRoot.referencePixelsPerUnit);

            var hudOrder = hudRoot ? hudRoot.sortingOrder : 0;
            var menuCanvas = Menu.instance ? Menu.instance.GetComponentInParent<Canvas>() : null;
            var menuOrder = menuCanvas && menuCanvas.rootCanvas ? menuCanvas.rootCanvas.sortingOrder : hudOrder;
            var order = DeathRecapMath.ComputeSortingOrder(hudOrder, menuOrder);
            if (order != _lastSortOrder)
            {
                _lastSortOrder = order;
                _canvas.sortingOrder = order;
            }
        }

        private void ToggleCollapse()
        {
            var es = EventSystem.current;
            if (es && es.currentSelectedGameObject) es.SetSelectedGameObject(null);
            _collapsed = !_collapsed;
            ApplyCollapseVisual();
        }

        private void ApplyCollapseVisual()
        {
            if (!_built) return;
            var showExpanded = _visible && !_collapsed;
            var showCollapsed = _visible && _collapsed;
            if (_expandedRoot.gameObject.activeSelf != showExpanded) _expandedRoot.gameObject.SetActive(showExpanded);
            if (_collapsedRoot.gameObject.activeSelf != showCollapsed) _collapsedRoot.gameObject.SetActive(showCollapsed);
        }

        private void BuildUi()
        {
            _built = true;
            _canvasGo = new GameObject(CanvasObjectName, typeof(RectTransform));
            DontDestroyOnLoad(_canvasGo);
            _canvas = _canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 2;
            _canvasGo.AddComponent<GraphicRaycaster>();
            _canvasGo.SetActive(false);

            var root = (RectTransform)_canvasGo.transform;
            BuildExpandedPanel(root);
            BuildCollapsedPill(root);
            _lastThemeRev = ThemeTokens.Revision;
        }

        private void BuildExpandedPanel(RectTransform parent)
        {
            _expandedRoot = HudArt.Rect("Expanded", parent);
            AnchorTopRight(_expandedRoot, -MarginRight, -MarginTop, DeathRecapMath.ExpandedWidth, DeathRecapMath.ComputeExpandedHeight(1));
            BuildPanelFrame(_expandedRoot, out _expGlass, out _expFrame);

            // Header clickable area (left of collapse button) + dedicated collapse button on right.
            var headerHit = AddFlatImage("HeaderHit", _expandedRoot, new Color(0f, 0f, 0f, 0f), raycast: true);
            PlaceTopLeft(headerHit.rectTransform, PadX, 14f, InnerW - 116f, 30f);
            _headerHitBtn = headerHit.gameObject.AddComponent<Button>();
            _headerHitBtn.targetGraphic = headerHit;
            _headerHitBtn.transition = Selectable.Transition.None;
            _headerHitBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            _headerHitBtn.onClick.AddListener(ToggleCollapse);

            _headerSkull = _art.Image("HeaderSkull", _expandedRoot, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
            _headerSkull.preserveAspect = true;
            _headerSkull.color = HeaderTextColor;
            PlaceTopLeft(_headerSkull.rectTransform, PadX, 19f, 20f, 20f);

            _titleText = MakeText("Title", _expandedRoot, "font.body.bold", HeaderTextColor, 15.5f, TextAlignmentOptions.MidlineLeft);
            _titleText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_titleText.rectTransform, PadX + 28f, 14f, InnerW - 146f, 30f);

            _collapseBtnImg = _art.Image("CollapseBtn", _expandedRoot, "sprite.button.icon.normal", "color.frame", Image.Type.Sliced, raycast: true);
            _collapseBtnImg.color = ButtonTint;
            PlaceTopLeft(_collapseBtnImg.rectTransform, PadX + InnerW - 112f, 16f, 112f, 26f);
            _collapseBtn = WireRuneButton(_collapseBtnImg, ToggleCollapse);
            _collapseBtnLabel = MakeText("Label", _collapseBtnImg.transform, "font.body", BodyTextColor, 12.5f, TextAlignmentOptions.Center);
            Stretch(_collapseBtnLabel.rectTransform, 4f);

            var div1 = AddFlatImage("Divider1", _expandedRoot, DividerStrong);
            PlaceTopLeft(div1.rectTransform, PadX, 52f, InnerW, 1.5f);

            // Summary strip: HP loss | Block / Shield | Hits
            _sumHpText = MakeText("SumHp", _expandedRoot, "font.body.bold", CrimsonText, 13.5f, TextAlignmentOptions.MidlineLeft);
            _sumSep1 = AddFlatImage("SumSep1", _expandedRoot, VerticalSepColor).rectTransform;
            _sumMitText = MakeText("SumMit", _expandedRoot, "font.body.bold", CyanText, 13.5f, TextAlignmentOptions.MidlineLeft);
            _sumSep2 = AddFlatImage("SumSep2", _expandedRoot, VerticalSepColor).rectTransform;
            _sumHitsText = MakeText("SumHits", _expandedRoot, "font.body", SummaryHitsColor, 13.5f, TextAlignmentOptions.MidlineLeft);

            var div2 = AddFlatImage("Divider2", _expandedRoot, DividerSubtle);
            PlaceTopLeft(div2.rectTransform, PadX, 91f, InnerW, 1f);

            // Table column headers
            _colTimeHdr = MakeText("ColTime", _expandedRoot, "font.body.bold", MutedTextColor, 12f, TextAlignmentOptions.MidlineLeft);
            PlaceTopLeft(_colTimeHdr.rectTransform, PadX + ColTimeX, 98f, ColTimeW, 18f);
            _colSourceHdr = MakeText("ColSource", _expandedRoot, "font.body.bold", MutedTextColor, 12f, TextAlignmentOptions.MidlineLeft);
            PlaceTopLeft(_colSourceHdr.rectTransform, PadX + ColSourceX, 98f, ColSourceW, 18f);
            _colTypeHdr = MakeText("ColType", _expandedRoot, "font.body.bold", MutedTextColor, 12f, TextAlignmentOptions.MidlineLeft);
            PlaceTopLeft(_colTypeHdr.rectTransform, PadX + ColTypeX, 98f, ColTypeW, 18f);
            _colDamageHdr = MakeText("ColDamage", _expandedRoot, "font.body.bold", MutedTextColor, 12f, TextAlignmentOptions.MidlineLeft);
            PlaceTopLeft(_colDamageHdr.rectTransform, PadX + ColDamageX, 98f, ColDamageW, 18f);

            // Pooled rows
            for (var i = 0; i < _rowPool.Length; i++)
                _rowPool[i] = BuildRow(i);

            _footerText = MakeText("Footer", _expandedRoot, "font.body", FooterTextColor, 11.5f, TextAlignmentOptions.Center);
            _footerText.overflowMode = TextOverflowModes.Ellipsis;
            _expandedRoot.gameObject.SetActive(false);
        }

        private RowUi BuildRow(int index)
        {
            var r = new RowUi { Root = HudArt.Rect("Row" + index.ToString(CultureInfo.InvariantCulture), _expandedRoot) };
            PlaceTopLeft(r.Root, PadX, 120f + index * (DeathRecapMath.RowHeight + DeathRecapMath.RowGap), InnerW, DeathRecapMath.RowHeight);

            r.Bg = AddFlatImage("Bg", r.Root, RowOddTint);
            Stretch(r.Bg.rectTransform, 0f);

            r.LethalBar = AddFlatImage("LethalBar", r.Root, LethalAccentColor);
            PlaceTopLeft(r.LethalBar.rectTransform, 0f, 0f, 3f, DeathRecapMath.RowHeight);
            r.LethalBar.gameObject.SetActive(false);

            r.TimeText = MakeText("Time", r.Root, "font.body", MutedTextColor, 13f, TextAlignmentOptions.MidlineLeft);
            PlaceTopLeft(r.TimeText.rectTransform, ColTimeX, 0f, 38f, DeathRecapMath.RowHeight);

            r.LethalSkull = _art.Image("Skull", r.Root, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
            r.LethalSkull.preserveAspect = true;
            r.LethalSkull.color = CrimsonText;
            PlaceTopLeft(r.LethalSkull.rectTransform, ColTimeX + 38f, (DeathRecapMath.RowHeight - 13f) * 0.5f, 13f, 13f);
            r.LethalSkull.gameObject.SetActive(false);

            r.SourceText = MakeText("Source", r.Root, "font.body", BodyTextColor, 13f, TextAlignmentOptions.MidlineLeft);
            r.SourceText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(r.SourceText.rectTransform, ColSourceX, 0f, ColSourceW, DeathRecapMath.RowHeight);

            for (var s = 0; s < r.Stars.Length; s++)
            {
                var star = _art.Image("Star" + s.ToString(CultureInfo.InvariantCulture), r.Root, "sprite.ib.glyph.star.full", "color.text.display.gold", Image.Type.Simple);
                star.preserveAspect = true;
                star.color = GoldStarColor;
                star.gameObject.SetActive(false);
                r.Stars[s] = star;
            }
            r.StarExtra = MakeText("StarExtra", r.Root, "font.body.bold", GoldStarColor, 11.5f, TextAlignmentOptions.MidlineLeft);
            r.StarExtra.gameObject.SetActive(false);

            r.TypeText = MakeText("Type", r.Root, "font.body", BodyTextColor, 13f, TextAlignmentOptions.MidlineLeft);
            r.TypeText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(r.TypeText.rectTransform, ColTypeX, 0f, ColTypeW, DeathRecapMath.RowHeight);

            r.DamageText = MakeText("Damage", r.Root, "font.body", BodyTextColor, 13f, TextAlignmentOptions.MidlineLeft);
            r.DamageText.richText = true;
            r.DamageText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(r.DamageText.rectTransform, ColDamageX, 0f, ColDamageW, DeathRecapMath.RowHeight);

            r.Root.gameObject.SetActive(false);
            return r;
        }

        private void BuildCollapsedPill(RectTransform parent)
        {
            _collapsedRoot = HudArt.Rect("Collapsed", parent);
            AnchorTopRight(_collapsedRoot, -MarginRight, -MarginTop, DeathRecapMath.CollapsedMinWidth, DeathRecapMath.CollapsedHeight);
            BuildPanelFrame(_collapsedRoot, out _colGlass, out _colFrame);

            var hit = AddFlatImage("PillHit", _collapsedRoot, new Color(0f, 0f, 0f, 0f), raycast: true);
            Stretch(hit.rectTransform, 0f);
            _pillBtn = hit.gameObject.AddComponent<Button>();
            _pillBtn.targetGraphic = hit;
            _pillBtn.transition = Selectable.Transition.None;
            _pillBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            _pillBtn.onClick.AddListener(ToggleCollapse);

            _pillSkull = _art.Image("Skull", _collapsedRoot, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
            _pillSkull.preserveAspect = true;
            _pillSkull.color = HeaderTextColor;
            PlaceTopLeft(_pillSkull.rectTransform, 14f, (DeathRecapMath.CollapsedHeight - 18f) * 0.5f, 18f, 18f);

            _pillText = MakeText("Label", _collapsedRoot, "font.body.bold", HeaderTextColor, 14f, TextAlignmentOptions.MidlineLeft);
            _pillText.richText = true;
            _pillText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_pillText.rectTransform, 40f, 0f, 170f, DeathRecapMath.CollapsedHeight);

            _pillPlusImg = _art.Image("PlusBtn", _collapsedRoot, "sprite.button.icon.normal", "color.frame", Image.Type.Sliced);
            _pillPlusImg.color = ButtonTint;
            _pillPlusRt = _pillPlusImg.rectTransform;
            _pillPlusLabel = MakeText("PlusLabel", _pillPlusImg.transform, "font.body.bold", BodyTextColor, 12.5f, TextAlignmentOptions.Center);
            _pillPlusLabel.text = "[ + ]";
            Stretch(_pillPlusLabel.rectTransform, 0f);

            _collapsedRoot.gameObject.SetActive(false);
        }

        private void BuildPanelFrame(RectTransform host, out Image glass, out Image frame)
        {
            var back = AddFlatImage("Back", host, PanelBacking, raycast: true);
            Stretch(back.rectTransform, 3f);

            glass = _art.Image("Glass", host, "sprite.fill.glass", "color.glass", Image.Type.Sliced);
            glass.color = new Color(1f, 1f, 1f, 0.30f);
            Stretch(glass.rectTransform, 3f);

            frame = _art.Image("Frame", host, "sprite.frame.tooltip", "color.frame", Image.Type.Sliced);
            frame.fillCenter = false;
            frame.color = PanelFrameTint;
            Stretch(frame.rectTransform, 0f);

            // Fallback crisp teal border if tooltip_frame sprite is unavailable (e.g. without art bundle).
            if (!frame.sprite)
            {
                AddFallbackBorder(host, "Top", 0f, 1f, 1f, 1f, 0f, -1.5f, 0f, 0f);
                AddFallbackBorder(host, "Bot", 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1.5f);
                AddFallbackBorder(host, "Left", 0f, 0f, 0f, 1f, 0f, 0f, 1.5f, 0f);
                AddFallbackBorder(host, "Right", 1f, 0f, 1f, 1f, -1.5f, 0f, 0f, 0f);
            }
        }

        private void AddFallbackBorder(RectTransform host, string side, float ax0, float ay0, float ax1, float ay1, float ox0, float oy0, float ox1, float oy1)
        {
            var img = AddFlatImage("Border" + side, host, BorderFallback);
            var rt = img.rectTransform;
            rt.anchorMin = new Vector2(ax0, ay0);
            rt.anchorMax = new Vector2(ax1, ay1);
            rt.offsetMin = new Vector2(ox0, oy0);
            rt.offsetMax = new Vector2(ox1, oy1);
        }

        private Button WireRuneButton(Image img, UnityEngine.Events.UnityAction onClick)
        {
            var btn = img.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ApplyButtonSprites(btn);
            btn.onClick.AddListener(onClick);
            return btn;
        }

        private static void ApplyButtonSprites(Button btn)
        {
            var hover = ThemeTokens.GetSprite("sprite.button.icon.hover");
            if (!hover) return;
            btn.transition = Selectable.Transition.SpriteSwap;
            btn.spriteState = new SpriteState
            {
                highlightedSprite = hover,
                pressedSprite = ThemeTokens.GetSprite("sprite.button.icon.pressed") ?? hover,
                selectedSprite = hover,
            };
        }

        private void RestyleTheme()
        {
            if (!_built) return;
            _art.Restyle(_expGlass, "sprite.fill.glass", "color.glass", Image.Type.Sliced);
            _expGlass.color = new Color(1f, 1f, 1f, 0.30f);
            _art.Restyle(_expFrame, "sprite.frame.tooltip", "color.frame", Image.Type.Sliced);
            _expFrame.fillCenter = false;
            _expFrame.color = PanelFrameTint;

            _art.Restyle(_colGlass, "sprite.fill.glass", "color.glass", Image.Type.Sliced);
            _colGlass.color = new Color(1f, 1f, 1f, 0.30f);
            _art.Restyle(_colFrame, "sprite.frame.tooltip", "color.frame", Image.Type.Sliced);
            _colFrame.fillCenter = false;
            _colFrame.color = PanelFrameTint;

            _art.Restyle(_headerSkull, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
            _headerSkull.color = HeaderTextColor;
            _art.Restyle(_pillSkull, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
            _pillSkull.color = HeaderTextColor;
            _art.Restyle(_collapseBtnImg, "sprite.button.icon.normal", "color.frame", Image.Type.Sliced);
            _collapseBtnImg.color = ButtonTint;
            ApplyButtonSprites(_collapseBtn);
            _art.Restyle(_pillPlusImg, "sprite.button.icon.normal", "color.frame", Image.Type.Sliced);
            _pillPlusImg.color = ButtonTint;

            for (var i = 0; i < _rowPool.Length; i++)
            {
                var r = _rowPool[i];
                _art.Restyle(r.LethalSkull, "sprite.glyph.death", "color.text.label", Image.Type.Simple);
                r.LethalSkull.color = CrimsonText;
                for (var s = 0; s < r.Stars.Length; s++)
                {
                    _art.Restyle(r.Stars[s], "sprite.ib.glyph.star.full", "color.text.display.gold", Image.Type.Simple);
                    r.Stars[s].color = GoldStarColor;
                }
            }
        }

        private void RefreshContent(DamageRecapBuffer buf, KeyCode toggleKey)
        {
            var summary = DeathRecapMath.BuildSummary(buf);
            var secUnit = Words.Get("$ui_recap_sec");
            var hpShort = Words.Get("$ui_recap_hp_short");
            var windowStr = DeathRecapMath.FormatWindow(summary.WindowSeconds);

            var titleFmt = summary.Trigger == DamageRecapTrigger.Death
                ? Words.Get("$ui_recap_title_death")
                : Words.Get("$ui_recap_title_downed");
            _titleText.text = Format1(titleFmt, windowStr);
            _collapseBtnLabel.text = Words.Get("$ui_recap_collapse");

            var totalHpStr = summary.TotalHpLoss.ToString(CultureInfo.InvariantCulture);
            var totalMitStr = summary.TotalMitigated.ToString(CultureInfo.InvariantCulture);
            var totalHitsStr = summary.TotalHits.ToString(CultureInfo.InvariantCulture);

            _sumHpText.text = Format1(Words.Get("$ui_recap_sum_hp"), totalHpStr);
            _sumMitText.text = Format1(Words.Get("$ui_recap_sum_mit"), totalMitStr);
            _sumHitsText.text = Format1(Words.Get("$ui_recap_sum_hits"), totalHitsStr);
            LayoutSummaryStrip();

            _colTimeHdr.text = Words.Get("$ui_recap_col_time");
            _colSourceHdr.text = Words.Get("$ui_recap_col_source");
            _colTypeHdr.text = Words.Get("$ui_recap_col_type");
            _colDamageHdr.text = Words.Get("$ui_recap_col_damage");

            var count = DeathRecapMath.BuildRows(buf, secUnit, _rowsData, DeathRecapMath.MaxVisibleRows);
            var blockFmt = Words.Get("$ui_recap_note_block");
            var shieldFmt = Words.Get("$ui_recap_note_shield");
            var breakFmt = Words.Get("$ui_recap_note_break");
            var breakOnly = Words.Get("$ui_recap_note_break_only");
            var unknownSource = Words.Get("$ui_recap_unknown");
            var boldFont = ThemeTokens.GetFont("font.body.bold");
            var regularFont = ThemeTokens.GetFont("font.body");

            for (var i = 0; i < _rowPool.Length; i++)
            {
                var r = _rowPool[i];
                var active = i < count;
                if (r.Root.gameObject.activeSelf != active) r.Root.gameObject.SetActive(active);
                if (!active) continue;

                var data = _rowsData[i];
                r.Bg.color = data.Lethal ? RowLethalTint : (i % 2 == 0 ? RowEvenTint : RowOddTint);
                if (r.LethalBar.gameObject.activeSelf != data.Lethal) r.LethalBar.gameObject.SetActive(data.Lethal);

                r.TimeText.text = data.TimeText;
                r.TimeText.color = data.Lethal ? CrimsonText : MutedTextColor;
                if (data.Lethal && boldFont) r.TimeText.font = boldFont;
                else if (!data.Lethal && regularFont) r.TimeText.font = regularFont;
                if (r.LethalSkull.gameObject.activeSelf != data.Lethal) r.LethalSkull.gameObject.SetActive(data.Lethal);
                if (data.Lethal)
                {
                    var tw = Mathf.Min(36f, r.TimeText.GetPreferredValues(data.TimeText).x);
                    PlaceTopLeft(r.LethalSkull.rectTransform, ColTimeX + tw + 4f, (DeathRecapMath.RowHeight - 13f) * 0.5f, 13f, 13f);
                }

                var sourceName = string.IsNullOrEmpty(data.SourceRaw) ? unknownSource : Words.Get(data.SourceRaw);
                if (string.IsNullOrEmpty(sourceName)) sourceName = unknownSource;
                BindSourceAndStars(r, sourceName, data.SourceStars);

                r.TypeText.text = Words.Get(data.ChannelToken);
                r.TypeText.color = HexColor.TryParse(data.ChannelColorHex, out var chColor) ? chColor : BodyTextColor;

                r.DamageText.text = DeathRecapMath.FormatDamageRich(data, hpShort, blockFmt, shieldFmt, breakFmt, breakOnly);
            }

            var rowsH = count > 0 ? count * DeathRecapMath.RowHeight + (count - 1) * DeathRecapMath.RowGap : 0f;
            _footerText.text = DeathRecapMath.FormatFooterHint(
                KeyCodeName(toggleKey),
                Words.Get("$ui_recap_footer"),
                Words.Get("$ui_recap_footer_nokey"));
            PlaceTopLeft(_footerText.rectTransform, PadX, 120f + rowsH + 10f, InnerW, 18f);

            var panelH = DeathRecapMath.ComputeExpandedHeight(count);
            AnchorTopRight(_expandedRoot, -MarginRight, -MarginTop, DeathRecapMath.ExpandedWidth, panelH);

            // Collapsed pill
            var pillPrefix = Format1(Words.Get("$ui_recap_pill_prefix"), windowStr);
            var hpSign = summary.TotalHpLoss > 0 ? "-" : "";
            var pillHp = hpSign + totalHpStr + " " + hpShort;
            _pillText.text = pillPrefix + "<color=" + DeathRecapMath.ColorHpNormalHex + ">" + pillHp + "</color>";
            var pillTextW = _pillText.GetPreferredValues(pillPrefix + pillHp).x;
            var pillW = Mathf.Clamp(pillTextW + 92f, DeathRecapMath.CollapsedMinWidth, DeathRecapMath.CollapsedMaxWidth);
            AnchorTopRight(_collapsedRoot, -MarginRight, -MarginTop, pillW, DeathRecapMath.CollapsedHeight);
            PlaceTopLeft(_pillText.rectTransform, 40f, 0f, pillW - 92f, DeathRecapMath.CollapsedHeight);
            PlaceTopLeft(_pillPlusRt, pillW - 44f, (DeathRecapMath.CollapsedHeight - 24f) * 0.5f, 32f, 24f);
        }

        private void LayoutSummaryStrip()
        {
            const float y = 61f;
            const float h = 22f;
            const float gap = 14f;
            var x = PadX + 6f;

            var w1 = Mathf.Ceil(_sumHpText.GetPreferredValues(_sumHpText.text).x) + 2f;
            PlaceTopLeft(_sumHpText.rectTransform, x, y, w1, h);
            x += w1 + gap;

            PlaceTopLeft(_sumSep1, x, y + 4f, 1f, 14f);
            x += 1f + gap;

            var w2 = Mathf.Ceil(_sumMitText.GetPreferredValues(_sumMitText.text).x) + 2f;
            PlaceTopLeft(_sumMitText.rectTransform, x, y, w2, h);
            x += w2 + gap;

            PlaceTopLeft(_sumSep2, x, y + 4f, 1f, 14f);
            x += 1f + gap;

            var w3 = Mathf.Max(40f, PadX + InnerW - x);
            PlaceTopLeft(_sumHitsText.rectTransform, x, y, w3, h);
        }

        private static void BindSourceAndStars(RowUi r, string sourceName, int stars)
        {
            const float starSize = 12f;
            const float starStep = 13f;
            var starCount = DeathRecapMath.StarIconCount(stars);
            var overflow = DeathRecapMath.StarOverflowLabel(stars);
            var extraW = overflow != null ? 24f : 0f;
            var starsW = starCount > 0 ? 5f + starCount * starStep + extraW : 0f;
            var maxNameW = Mathf.Max(60f, ColSourceW - starsW);

            r.SourceText.text = sourceName;
            PlaceTopLeft(r.SourceText.rectTransform, ColSourceX, 0f, maxNameW, DeathRecapMath.RowHeight);

            var nameW = Mathf.Min(maxNameW, r.SourceText.GetPreferredValues(sourceName).x);
            var sx = ColSourceX + nameW + 5f;
            var sy = (DeathRecapMath.RowHeight - starSize) * 0.5f;

            for (var s = 0; s < r.Stars.Length; s++)
            {
                var on = s < starCount;
                if (r.Stars[s].gameObject.activeSelf != on) r.Stars[s].gameObject.SetActive(on);
                if (!on) continue;
                PlaceTopLeft(r.Stars[s].rectTransform, sx + s * starStep, sy, starSize, starSize);
            }

            var hasOverflow = overflow != null;
            if (r.StarExtra.gameObject.activeSelf != hasOverflow) r.StarExtra.gameObject.SetActive(hasOverflow);
            if (hasOverflow)
            {
                r.StarExtra.text = overflow;
                PlaceTopLeft(r.StarExtra.rectTransform, sx + starCount * starStep + 1f, 0f, 24f, DeathRecapMath.RowHeight);
            }
        }

        private TMP_Text MakeText(string name, Transform parent, string fontToken, Color color, float size, TextAlignmentOptions align)
        {
            var t = _art.Text(name, parent, fontToken, "color.text.body", size, align);
            t.color = color;
            return t;
        }

        private static Image AddFlatImage(string name, Transform parent, Color color, bool raycast = false)
        {
            var rt = HudArt.Rect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        private static void AnchorTopRight(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
        }

        private static void PlaceTopLeft(RectTransform rt, float x, float yDown, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -yDown);
            rt.sizeDelta = new Vector2(w, h);
        }

        private static void Stretch(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        private static Dictionary<int, string> _keyCodeNames;

        // Enum.ToString() triggers a constrained-call analyzer error; cache int->name once without boxing.
        private static string KeyCodeName(KeyCode key)
        {
            if (_keyCodeNames == null)
            {
                var names = Enum.GetNames(typeof(KeyCode));
                var values = (int[])(object)Enum.GetValues(typeof(KeyCode));
                var map = new Dictionary<int, string>(names.Length);
                for (var i = 0; i < names.Length && i < values.Length; i++)
                    map[values[i]] = names[i];
                _keyCodeNames = map;
            }
            return _keyCodeNames.TryGetValue((int)key, out var name) ? name : "";
        }

        private static string Format1(string fmt, string arg)
        {
            if (string.IsNullOrEmpty(fmt)) return arg ?? "";
            return fmt.Replace("{0}", arg ?? "");
        }
    }

    // Unlocks cursor on Death or Alt+Downed via Prefix (never letting vanilla lock/re-center the pointer first),
    // while pausing mouse look in PlayerController.InInventoryEtc so SpiritCamera stays steady on Alt.
    [HarmonyPatch]
    internal static class DeathRecapCursorPatch
    {
        [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.UpdateMouseCapture)), HarmonyPrefix]
        private static bool UpdateMouseCapture_Prefix()
        {
            if (!DeathRecapHud.WantsUnlockedCursor() || ZInput.IsExclusiveGamepadActive()) return true;
            ZCursor.LockState = CursorLockMode.None;
            ZCursor.Show();
            return false;
        }

        [HarmonyPatch(typeof(PlayerController), "InInventoryEtc"), HarmonyPostfix]
        private static void InInventoryEtc_Postfix(ref bool __result)
        {
            if (!__result && DeathRecapHud.WantsUnlockedCursor()) __result = true;
        }
    }
}
