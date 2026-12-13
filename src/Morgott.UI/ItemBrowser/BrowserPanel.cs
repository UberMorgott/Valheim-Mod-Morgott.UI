using System;
using System.Collections.Generic;
using System.Globalization;
using Morgott.Core;
using Morgott.UI.Classify;
using Morgott.UI.InfoScreens;
using Morgott.UI.InventoryScreen;
using Morgott.UI.Restyle;
using Morgott.UI.Theme;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Morgott.UI.ItemBrowser
{
    // The ITEMS tab of the crafting window (docs\item-browser-design.md sections 1 + 11, approved mockups
    // docs\mockups\2026-11-04\04-items-right-panel.png = list, 05-items-right-panel-item-page.png = item page). Tab = clone
    // of m_tabUpgrade in the tab row as VNEI does (MainVneiHandler.GetTabButton); up = RecipeList + Decription off, this
    // panel over the crafting body (CraftingSkin.Apply). Laid out in mockup units: the panel is 550 units wide (mockup px
    // x 0.905), every box below is scaled by the body width.
    public sealed partial class BrowserPanel : MonoBehaviour
    {
        public const string TabName = "MorgottItemsTab";
        private const float UnitW = 550f;
        // List (mockup 04): search, type row, category row, caption, 6-column grid with a thin scrollbar.
        private const float TypeY = 50f, TypeH = 34f, CatY = 97f, CatH = 43f, CellPitchX = 89.5f, CellW = 84f, CellH = 72f, CellPitchY = 114f;
        private static readonly string[] TypeTokens = { "$ib_type_all", "$ib_type_items", "$ib_type_pieces", "$ib_type_creatures", "$ib_type_stations", null };
        private static readonly float[] TypeW = { 62f, 94f, 94f, 101f, 93f, 36f };
        private static readonly EntryType?[] TypeOf = { null, EntryType.Item, EntryType.Piece, EntryType.Creature, EntryType.Station, null };
        private static readonly string[] CatKeys = { "weapons", "armor", "utility", "ammo", "tools", "food", "meads", "materials", "trophies", "fish", "gems", "misc" };

        public static BrowserPanel Instance { get; private set; }
        public static bool Up => Instance && Instance._up;
        public static bool Typing => Up && (Instance._search && Instance._search.isFocused || Instance._amountField && Instance._amountField.isFocused);
        public static Transform Root => Instance ? Instance._root : null;

        private InventoryGui _gui;
        private Button _tab;
        private RectTransform _root, _canvas;
        private GameObject _tooltipPrefab;
        private bool _up;
        private Box _a;
        private float _k, _f;
        private bool _dirty = true;

        // state; back to the list keeps search, type, category and scroll
        private string _query = "";
        private int _type = 1, _cat = -1, _gridScroll, _gridScrollMax, _pageScroll, _pageScrollMax, _quality = 1, _variant;
        private string _pageId;
        private PageSection _jump; // hover key: section the next page layout scrolls to
        private readonly History _history = new History();
        private List<Entry> _results = new List<Entry>();
        private int _resultsGen = -1, _resultsType = -1, _resultsCat = -2;
        private bool _resultsKnownOnly, _resultsDev;
        private string _resultsQuery;

        // list view
        private GameObject _gridView;
        private TMP_InputField _search;
        private Image _searchBack, _searchGlyph, _track, _thumb, _grip, _typeStar;
        private float _gridViewH, _gridThumbH, _grab, _gridTop, _gridBottom, _pageTop; // grid scrollbar geometry (mockup units) + drag-scroll bands
        private TMP_Text _caption, _empty, _hint, _unknownLabel;
        private Button _unknownBox;
        private Image _unknownCheck;
        private readonly Button[] _types = new Button[6];
        private readonly TMP_Text[] _typeLabels = new TMP_Text[6];
        private readonly Button[] _cats = new Button[CatKeys.Length];
        private readonly Image[] _catGlyphs = new Image[CatKeys.Length];
        private readonly List<Slot> _cells = new List<Slot>();

        // item page
        private GameObject _pageView;
        private Button _back, _fav;
        private Image _backPlate, _pageSocket, _pageIcon, _favOn, _favOff;
        private TMP_Text _crumb, _pageName, _pageType, _pageDesc, _pageMod, _pageFound, _qualLabel;
        private int _foundRev;
        private readonly List<Button> _quals = new List<Button>(), _variants = new List<Button>();
        private readonly Pool<Button> _rowQuals = new Pool<Button>(); // upgrade rows: resulting quality, click selects it
        private readonly List<int> _rowQualOf = new List<int>();
        private Image _fromHeader, _usedHeader;
        private TMP_Text _fromLabel, _usedLabel, _fromNote, _usedNote, _measure;
        private readonly Pool<Slot> _sockets = new Pool<Slot>(), _inChips = new Pool<Slot>(), _titles = new Pool<Slot>(), _stations = new Pool<Slot>();
        private readonly Pool<TMP_Text> _chances = new Pool<TMP_Text>();
        private readonly Pool<Image> _rules = new Pool<Image>();

        // One pooled interactive element: back plate (or clear hit area), icon, texts, the entry it shows.
        private sealed class Slot
        {
            public RectTransform Rt;
            public Image Back, Icon, Badge, Corner; // Corner: grid view's stage diamond
            public TMP_Text A, B, D;
            public RowParts Row; // list view parts, built on first use
            public string Id;
            public int Quality = 1;
            public StorageEntry Store; // storage mode grid cell: the item it shows (icon, tooltip, selection)
        }

        private sealed class Pool<T> where T : class
        {
            public readonly List<T> Items = new List<T>();
            public int Used;

            public T Next(Func<int, T> make)
            {
                if (Used == Items.Count) Items.Add(make(Items.Count));
                return Items[Used++];
            }
        }

        private sealed class IntClick
        {
            private readonly Action<int> _fn;
            private readonly int _arg;
            public IntClick(Action<int> fn, int arg) { _fn = fn; _arg = arg; }
            public void Invoke() => _fn(_arg);
        }

        // Pointer relay: click / enter callbacks per slot, the tooltip filled on enter (before UITooltip's own handler).
        private sealed class Hit : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler
        {
            public Action<PointerEventData> Click;
            public Action LeftClick;
            public BrowserPanel Panel;
            public Slot Slot;
            public UITooltip Tip;
            public bool IsPageIcon;

            public string HoveredId => IsPageIcon ? Panel._pageId : Slot?.Id;

            public void OnPointerClick(PointerEventData e)
            {
                if (e.dragging) return;
                if (Slot != null) Panel.OnSlotClick(Slot, e);
                Click?.Invoke(e);
                if (e.button == PointerEventData.InputButton.Left) LeftClick?.Invoke();
            }

            public void OnPointerEnter(PointerEventData e)
            {
                if (!Tip || !Panel) return;
                if (Slot != null && Slot.Store?.Item is ItemDrop.ItemData real)
                {
                    var stack = real.m_shared.m_maxStackSize > 1 ? Slot.Store.Count : -1;
                    var tip = Screens.TooltipSheet.PatchVanillaValue(real.GetTooltip(stack), real.m_shared.m_value, real.m_stack, stack);
                    Tip.Set(real.m_shared.m_name, tip);
                    return;
                }
                var id = IsPageIcon ? Panel._pageId : Slot?.Id;
                var quality = IsPageIcon ? Panel._quality : (Slot != null ? Slot.Quality : 1);
                var entry = id is string s && Browser.Index != null && Browser.Index.Entries.TryGetValue(s, out var x) ? x : null;
                if (entry == null) { Tip.Set("", ""); return; }
                Browser.Tooltip(entry, quality, out var topic, out var text);
                Tip.Set(topic, text);
            }
        }

        // Grid scrollbar hit area (the drawn track + thumb are 4-6 units wide, no raycast): press on the thumb grabs it, on
        // the track jumps the thumb under the pointer; dragging moves it. Pointer y comes in as units from the track top.
        private sealed class Grip : MonoBehaviour, IPointerDownHandler, IInitializePotentialDragHandler, IDragHandler
        {
            public Action<float, bool> Move;
            public void OnInitializePotentialDrag(PointerEventData e) => e.useDragThreshold = false;
            public void OnPointerDown(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Move?.Invoke(Y(e), true); }
            public void OnDrag(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Move?.Invoke(Y(e), false); }

            private float Y(PointerEventData e)
            {
                var rt = (RectTransform)transform;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, e.position, e.pressEventCamera, out var p);
                return (rt.rect.yMax - p.y) / Mathf.Max(rt.rect.height, 1e-6f);
            }
        }

        // ---------------------------------------------------------------- attach / tab wiring

        public static void Attach(InventoryGui gui)
        {
            if (!gui || !gui.m_tabUpgrade || gui.GetComponent<BrowserPanel>()) return;
            gui.gameObject.AddComponent<BrowserPanel>().Init(gui);
        }

        private void Init(InventoryGui gui)
        {
            Instance = this;
            _gui = gui;
            var canvas = gui.GetComponentInParent<Canvas>();
            _canvas = canvas ? (RectTransform)canvas.rootCanvas.transform : null;
            _tab = NewTab(gui.m_tabUpgrade, TabName, "$ib_tab", Open);
            _storeTab = NewTab(_tab, StoreTabName, "$ib_store_tab", () => Open(true));
            _storeTab.gameObject.SetActive(false); // StoreTick shows it while the station is in a network
            var tip = gui.m_playerGrid && gui.m_playerGrid.m_elementPrefab ? gui.m_playerGrid.m_elementPrefab.GetComponentInChildren<UITooltip>(true) : null;
            _tooltipPrefab = tip ? tip.m_tooltipPrefab : null;
            _root = (RectTransform)new GameObject("MorgottItemBrowser", typeof(RectTransform)).transform;
            _root.SetParent(gui.m_crafting, false);
            Build();
            _root.gameObject.SetActive(false);
            Api.ScreenRegistry.Restyle(gui.m_crafting); // the new tab takes the crafting tab look
        }

        private static Button NewTab(Button src, string name, string token, UnityEngine.Events.UnityAction click)
        {
            var tab = Instantiate(src, src.transform.parent);
            tab.name = name;
            tab.onClick = new Button.ButtonClickedEvent(); // drops the persistent OnTabUpgradePressed too
            tab.onClick.AddListener(click);
            foreach (var l in tab.GetComponentsInChildren<Localize>(true)) Destroy(l);
            var label = tab.GetComponentInChildren<TMP_Text>(true);
            if (label) label.text = Browser.Localize(token);
            tab.transform.SetSiblingIndex(src.transform.GetSiblingIndex() + 1);
            tab.gameObject.SetActive(true);
            tab.interactable = true;
            return tab;
        }

        private void OnDestroy()
        {
            Block(false);
            if (Instance == this) Instance = null;
        }

        public void Open() => Open(false);

        private void Open(bool storage)
        {
            if (_storage != storage)
            {
                // Each mode starts on its own list: no page, all categories, top row.
                DropAmountFocus();
                _storage = storage;
                _pageId = null;
                _history.Clear();
                _cat = -1;
                _gridScroll = 0;
                _resultsGen = -1;
            }
            if (storage) _stockNext = 0f; // fresh stock on open
            if (!_up)
            {
                // The vanilla tab selection (selected = not interactable) comes back on Close (Codex review: a workbench
                // reopened on Upgrade otherwise).
                _craftWas = _gui.m_tabCraft.interactable;
                _upgradeWas = _gui.m_tabUpgrade.interactable;
            }
            _up = true;
            Browser.EnsureReady();
            _resultsGen = -1; // known sets may have grown since the last open
            _dirty = true;
            if (storage) StoreTick(); // populate stock immediately on tab click (StoreTick skips Stock while closed)
            Enforce();
        }

        private bool _craftWas = true, _upgradeWas = true;
        private float _nextCheck;

        public void Close()
        {
            if (!_up) return;
            _up = false;
            DropAmountFocus();
            Block(false);
            _root.gameObject.SetActive(false);
            UITooltip.HideTooltip();
            Browser.DropQueue();
            if (_tab) _tab.interactable = true;
            if (_storeTab) _storeTab.interactable = true;
            _gui.m_tabCraft.interactable = _craftWas;
            _gui.m_tabUpgrade.interactable = _upgradeWas;
            SetBody(true);
        }

        // Vanilla UpdateCraftingPanel / SetupCrafting and other mods re-set the tab interactables / the vanilla body
        // after our click: the up state is re-applied each frame (change-only writes).
        internal void Enforce()
        {
            if (!_up) return;
            Button mine = _storage ? _storeTab : _tab, other = _storage ? _tab : _storeTab;
            if (mine.interactable) mine.interactable = false;
            if (!other.interactable) other.interactable = true;
            if (_gui.m_tabCraft.gameObject.activeSelf && !_gui.m_tabCraft.interactable) _gui.m_tabCraft.interactable = true;
            if (_gui.m_tabUpgrade.gameObject.activeSelf && !_gui.m_tabUpgrade.interactable) _gui.m_tabUpgrade.interactable = true;
            SetBody(false);
            if (!_root.gameObject.activeSelf) _root.gameObject.SetActive(true);
        }

        private void SetBody(bool on)
        {
            foreach (var part in new[] { "RecipeList", "Decription" })
            {
                var t = _gui.m_crafting.Find(part);
                if (t && t.gameObject.activeSelf != on) t.gameObject.SetActive(on);
            }
        }

        // ---------------------------------------------------------------- per frame

        private void Update()
        {
            if (Browser.Hotkey != null && Browser.Hotkey.Value.IsDown() && Player.m_localPlayer && !TextFocused())
            {
                if (InventoryGui.IsVisible() && _up) _gui.Hide();
                else
                {
                    if (!InventoryGui.IsVisible()) _gui.Show(null);
                    Open();
                }
                return;
            }
            if (InventoryGui.IsVisible()) HoverKeys();
            FoundInScan.UnloadWhenSafe(_up);
            if (InventoryGui.IsVisible()) StoreTick();
            if (Browser.Index != null && ZoneSystem.instance)
            {
                FoundInScan.Ensure(this, Browser.Generation);
                StageScan.Ensure(this, Browser.Generation);
            }
            if (!_up) return;
            if (!InventoryGui.IsVisible())
            {
                Close();
                return;
            }
            Enforce();
            if (_pageId == null && (Browser.Devcommands != _resultsDev || Browser.KnownFilter != _resultsKnownOnly)) _dirty = true; // devcommands / ShowUnknown (checkbox, ConfigurationManager) toggled: the list changes
            var typing = Typing;
            Block(typing);
            // Fingerprint (hash over every recipe) once a second, not per frame.
            if (Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + 1f;
                if (Browser.EnsureReady() != _resultsGen) _dirty = true;
            }
            if (StageScan.Revision != _stageRev) { _stageRev = StageScan.Revision; _dirty = true; }
            if (FoundInScan.Revision != _foundRev && _pageId != null) { _foundRev = FoundInScan.Revision; _dirty = true; }
            if (!typing) Keys();
            Browser.RenderQueued();
        }

        // Game input off while the search field has focus; toggled on change only (BlockInput is shared with other mods).
        private bool _blocked;

        private void Block(bool on)
        {
            if (_blocked == on) return;
            _blocked = on;
            _dirty = true; // the search hint hides while the field has focus
            Jotunn.Managers.GUIManager.BlockInput(on);
        }

        private void Keys()
        {
            if (ZInput.GetMouseButtonDown(3) || ZInput.GetKeyDown(KeyCode.LeftArrow)) { if (_pageId != null) Nav(_history.Back(), false); }
            else if (ZInput.GetMouseButtonDown(4) || ZInput.GetKeyDown(KeyCode.RightArrow)) { var f = _history.Forward(); if (f != null) Nav(f, false); }
            var wheel = ZInput.GetMouseScrollWheel();
            if (wheel == 0f || !RectTransformUtility.RectangleContainsScreenPoint(_root, ZInput.pointerPosition, null)) return;
            // Relayout only when the position moves: a tick at either end changes nothing on screen.
            var step = wheel < 0 ? 1 : -1;
            if (_chipOpen >= 0 && _pageId == null)
            {
                var next = Mathf.Clamp(_popScroll + step, 0, _popMax);
                if (next == _popScroll) return;
                _popScroll = next;
            }
            else if (_pageId != null)
            {
                var next = Mathf.Clamp(_pageScroll + step, 0, _pageScrollMax);
                if (next == _pageScroll) return;
                _pageScroll = next;
            }
            else
            {
                var next = Mathf.Clamp(_gridScroll + step, 0, _gridScrollMax);
                if (next == _gridScroll) return;
                _gridScroll = next;
            }
            _dirty = true;
        }

        // CraftingSkin.Apply: the body box (canvas units) while the tab is up.
        // ---------------------------------------------------------------- hover keys (VNEI R / U)

        /// <summary>Opens the ITEMS tab on an entry's page at a section; false when the index has no such entry.</summary>
        internal bool Show(string id, PageSection section)
        {
            if (id == null) return false;
            // Index first: an unknown id must not leave the ITEMS tab up on its grid (looked like "opened, wrong item").
            Browser.EnsureReady();
            if (Browser.Index == null || !Browser.Index.Entries.ContainsKey(id)) return false;
            Open();
            OpenPage(id);
            _jump = section;
            _dirty = true;
            return true;
        }

        private readonly List<RaycastResult> _rays = new List<RaycastResult>();

        private void HoverKeys()
        {
            if (Browser.RecipeKey == null) return;
            bool r = Browser.Down(Browser.RecipeKey.Value), u = Browser.Down(Browser.UsedInKey.Value);
            if (!r && !u) return;
            var section = PageModel.HoverKey(r, u, TextFocused());
            if (section != PageSection.None) Show(Hovered(), section);
        }

        // Any text input owns the keys: our search, chat, console, sign / rename dialogs, other mods' fields.
        private static bool TextFocused()
        {
            var go = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
            if (go && (go.TryGetComponent<TMP_InputField>(out var t) && t.isFocused || go.TryGetComponent<InputField>(out var f) && f.isFocused)) return true;
            return Chat.instance && Chat.instance.HasFocus() || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible();
        }

        // Prefab id under the pointer: a browser slot, any InventoryGrid cell (player, chest, backpack, EAQS doll / quick
        // cells, equipment / quick slot grids of other mods) through the public InventoryGrid.GetItem (InventoryGrid.cs:589), a crafting requirement cell, or a crafting list row.
        private string Hovered()
        {
            var es = EventSystem.current;
            if (!es) return null;
            var pos = ZInput.pointerPosition;
            _rays.Clear();
            es.RaycastAll(new PointerEventData(es) { position = pos }, _rays);
            foreach (var ray in _rays)
            {
                var go = ray.gameObject;
                if (!go) continue;
                var hit = go.GetComponentInParent<Hit>();
                if (hit && (hit.IsPageIcon || hit.Slot != null)) return hit.HoveredId;
                var grid = go.GetComponentInParent<InventoryGrid>();
                // EAQS 3.2 parents its slot cells (the doll) to EaqsSlotRoot under InventoryGui.m_player, outside the
                // grid's transform; they stay player grid elements (m_elements, EquipmentPanel.UpdateInventorySlots).
                if (!grid && go.GetComponentInParent<InventoryElement>() is InventoryElement cell && _gui.m_playerGrid.m_elements.Contains(cell)) grid = _gui.m_playerGrid;
                if (grid && grid.GetInventory() != null && ItemId(grid.GetItem(new Vector2i((int)pos.x, (int)pos.y))) is string item) return item;
                if (CraftingScreen.CraftingSkin.Instance && CraftingScreen.CraftingSkin.Instance.CellPrefab(go) is string material) return material;
                foreach (var p in _gui.m_availableRecipes)
                    if (p.InterfaceElement && go.transform.IsChildOf(p.InterfaceElement.transform))
                        return p.Recipe && p.Recipe.m_item ? p.Recipe.m_item.gameObject.name : null;
            }
            return null;
        }

        private static string ItemId(ItemDrop.ItemData item) => item != null && item.m_dropPrefab ? item.m_dropPrefab.name : null;

        public void Place(RectTransform canvas, Box area)
        {
            _canvas = canvas;
            Geo.Place(canvas, _root, area);
            var k = area.W / UnitW;
            if (!_dirty && Same(area, _a) && Mathf.Approximately(k, _k)) { Icons(); return; }
            _a = area;
            _k = k;
            _f = Geo.WorldPerUnit(canvas) / Mathf.Max(_root.lossyScale.x, 1e-6f);
            _dirty = false;
            if (_pageId != null) LayoutPage();
            else LayoutGrid();
        }

        private static bool Same(Box a, Box b) => Mathf.Approximately(a.X, b.X) && Mathf.Approximately(a.Y, b.Y) && Mathf.Approximately(a.W, b.W) && Mathf.Approximately(a.H, b.H);

        // Pending renders land without a relayout: only the icons of visible slots are re-read.
        private void Icons()
        {
            foreach (var list in new[] { _cells, _sockets.Items, _inChips.Items, _stations.Items })
                foreach (var s in list)
                    if (s.Rt.gameObject.activeSelf && s.Id != null && s.Icon && s.Icon.gameObject.activeSelf && !s.Icon.sprite) SetIcon(s.Icon, s.Id);
            if (_pageId != null && !_pageIcon.sprite) SetIcon(_pageIcon, _pageId);
        }

        // ---------------------------------------------------------------- build

        private void OnTypeClick(int n)
        {
            if (_storage) _cat = -1; // storage mode shows only "All" (Type0) in front of the categories
            else _type = n;
            _gridScroll = 0;
            _dirty = true;
        }

        private void OnCatClick(int n)
        {
            _cat = _cat == n ? -1 : n;
            _gridScroll = 0;
            _dirty = true;
        }

        private void Build()
        {
            _gridView = Child("Grid").gameObject;
            var g = _gridView.transform;
            ScrollHit(_gridView);
            var gridDrag = _gridView.AddComponent<DragScroll>();
            gridDrag.CanStart = e => _chipOpen < 0 && _gridScrollMax > 0 && InScrollBand((RectTransform)_gridView.transform, e, _gridTop, _gridBottom);
            gridDrag.StepSize = () => (!_storage && !_plainGrid && _listMode ? ListRowH : CellPitchY) * _k;
            gridDrag.OnStep = (steps, _) =>
            {
                var next = Mathf.Clamp(_gridScroll + steps, 0, _gridScrollMax);
                if (next == _gridScroll) return;
                _gridScroll = next;
                _dirty = true;
            };
            _searchBack = Img(g, "SearchField", "craft.search", true);
            _searchGlyph = Img(_searchBack.transform, "Glyph", "craft.glyph.search");
            _search = Field(_searchBack);
            for (var i = 0; i < _types.Length; i++)
                _types[i] = Btn(g, "Type" + i, "ib.square", out _typeLabels[i], new IntClick(OnTypeClick, i).Invoke);
            _typeStar = Img(_types[5].transform, "Star", "ib.star.type");
            for (var i = 0; i < _cats.Length; i++)
            {
                _cats[i] = Btn(g, "Cat" + i, "ib.square", out _, new IntClick(OnCatClick, i).Invoke);
                _catGlyphs[i] = Img(_cats[i].transform, "Glyph", "ib.cat." + CatKeys[i]);
                if (i == 0)
                {
                    // Mockup 04: diagonal sword. Rotated inside an unrotated box (Geo.Place positions by world corners).
                    var box = (RectTransform)new GameObject("GlyphBox", typeof(RectTransform)).transform;
                    box.SetParent(_cats[0].transform, false);
                    var g0 = _catGlyphs[0].rectTransform;
                    g0.SetParent(box, false);
                    g0.anchorMin = Vector2.zero;
                    g0.anchorMax = Vector2.one;
                    g0.offsetMin = g0.offsetMax = Vector2.zero;
                    g0.localRotation = Quaternion.Euler(0f, 0f, -45f);
                }
            }
            _caption = Txt(g, "Caption", "text.body", TextAlignmentOptions.Left);
            // "Show undiscovered" checkbox (config ItemBrowser.ShowUnknown), right of the caption.
            _unknownBox = Btn(g, "ShowUnknown", "toggle.box", out var boxLabel, () => { Browser.ShowUnknown.Value = !Browser.ShowUnknown.Value; _gridScroll = 0; _dirty = true; });
            Off(boxLabel);
            _unknownCheck = Img(_unknownBox.transform, "Check", "toggle.check");
            _unknownLabel = Txt(g, "ShowUnknownLabel", "text.body", TextAlignmentOptions.Right);
            _empty = Txt(g, "Empty", "text.muted", TextAlignmentOptions.Top, FontStyles.Italic);
            _empty.textWrappingMode = TextWrappingModes.Normal;
            _track = Img(g, "ScrollTrack", "scrollbar.track");
            _thumb = Img(g, "ScrollThumb", "scrollbar.handle");
            _grip = new GameObject("ScrollGrip", typeof(RectTransform)).AddComponent<Image>();
            _grip.rectTransform.SetParent(g, false);
            _grip.color = Color.clear;
            _grip.raycastTarget = true;
            DollCell.Mark(_grip, "content", "item browser scrollbar hit area");
            _grip.gameObject.AddComponent<Grip>().Move = GripMove;
            BuildStore(g);
            try { BuildFilters(g); }
            catch (Exception e) { PlainGrid(e); }

            _pageView = Child("Page").gameObject;
            var p = _pageView.transform;
            ScrollHit(_pageView);
            var pageDrag = _pageView.AddComponent<DragScroll>();
            pageDrag.CanStart = e => _pageScrollMax > 0 && InScrollBand((RectTransform)_pageView.transform, e, _pageTop, _a.H / Mathf.Max(_k, 1e-6f));
            pageDrag.StepSize = () => PageModel.RowH * _k;
            pageDrag.OnStep = (steps, _) =>
            {
                var next = Mathf.Clamp(_pageScroll + steps, 0, _pageScrollMax);
                if (next == _pageScroll) return;
                _pageScroll = next;
                _dirty = true;
            };
            _backPlate = Img(p, "BackPlate", "ib.square");
            _back = Btn(p, "Back", "craft.arrow.left", out _, () => Nav(_history.Back(), false));
            _crumb = Txt(p, "Crumb", "text.body", TextAlignmentOptions.Left);
            _pageSocket = Img(p, "IconSocket", "plate.side");
            _pageIcon = Img(p, "Icon", "content", true);
            TipPage(_pageIcon.gameObject);
            _pageIcon.gameObject.GetComponent<Hit>().Click = e => { if (e.button == PointerEventData.InputButton.Right) TakeUI(_pageId, _quality, _variant); };
            _pageName = Txt(p, "Name", "text.ember", TextAlignmentOptions.Left, FontStyles.Bold);
            _fav = Btn(p, "Favorite", "ib.square", out _, () => { Browser.ToggleFavorite(_pageId); _resultsGen = -1; _dirty = true; });
            _favOn = Img(_fav.transform, "StarOn", "ib.star.full");
            _favOff = Img(_fav.transform, "StarOff", "ib.star.empty");
            _pageType = Txt(p, "Type", "text.body", TextAlignmentOptions.Left);
            _pageDesc = Txt(p, "Desc", "text.muted", TextAlignmentOptions.TopLeft, FontStyles.Italic);
            _pageDesc.textWrappingMode = TextWrappingModes.Normal;
            _pageMod = Txt(p, "Mod", "text.muted", TextAlignmentOptions.Left, FontStyles.Italic);
            _pageFound = Txt(p, "FoundIn", "text.body", TextAlignmentOptions.Left);
            _pageWhy = Txt(p, "StageWhy", "text.muted", TextAlignmentOptions.Left, FontStyles.Italic);
            _qualLabel = Txt(p, "QualityLabel", "text.body", TextAlignmentOptions.Right);
            _fromHeader = Img(p, "FromHeader", "decor.plaque");
            _fromLabel = Txt(p, "FromLabel", "text.body", TextAlignmentOptions.Center, FontStyles.Bold);
            _fromNote = Txt(p, "FromNote", "text.muted", TextAlignmentOptions.Center, FontStyles.Italic);
            _usedHeader = Img(p, "UsedHeader", "decor.plaque");
            _usedLabel = Txt(p, "UsedLabel", "text.body", TextAlignmentOptions.Center, FontStyles.Bold);
            _usedNote = Txt(p, "UsedNote", "text.muted", TextAlignmentOptions.Center, FontStyles.Italic);
            _measure = Txt(p, "Measure", "text.accent", TextAlignmentOptions.Left); // never shown: chip widths
            _pageView.SetActive(false);
        }

        private static void ScrollHit(GameObject host)
        {
            var img = new GameObject("ScrollBg", typeof(RectTransform)).AddComponent<Image>();
            var rt = img.rectTransform;
            rt.SetParent(host.transform, false);
            rt.SetAsFirstSibling();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            img.color = Color.clear;
            img.raycastTarget = true;
            DollCell.Mark(img, "content", "item browser drag-scroll area");
        }

        private bool InScrollBand(RectTransform host, PointerEventData e, float top, float bottom)
        {
            if (_k <= 1e-6f || bottom <= top) return false;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(host, e.pressPosition, e.pressEventCamera, out var lp)) return false;
            var y = (host.rect.yMax - lp.y) / _k;
            return y >= top && y <= bottom;
        }

        private RectTransform Child(string name)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(_root, false);
            return rt;
        }

        private static Image Img(Transform parent, string name, string role, bool raycast = false)
        {
            var image = role == "content" ? new GameObject(name, typeof(RectTransform)).AddComponent<Image>() : InfoArt.OwnImage(parent, name, role, "item browser " + name);
            if (role == "content")
            {
                image.rectTransform.SetParent(parent, false);
                image.preserveAspect = true;
                DollCell.Mark(image, "content", "item browser icon");
            }
            image.raycastTarget = raycast;
            return image;
        }

        private static TMP_Text Txt(Transform parent, string name, string role, TextAlignmentOptions align, FontStyles style = FontStyles.Normal)
        {
            var t = InfoArt.RowText(parent, name, role, align);
            OwnFit.Claim(t); // sized by this layout: TextInset's truncation shrink took ellipsized chips down to 12 (run 20261104-225215)
            t.fontStyle = style;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        // Button with a plate role and a label (arrows: glyph only).
        private static Button Btn(Transform parent, string name, string role, out TMP_Text label, UnityEngine.Events.UnityAction click, string labelRole = "text.body")
        {
            var image = InfoArt.OwnImage(parent, name, role, "item browser button " + name);
            image.preserveAspect = role.StartsWith("craft.arrow", StringComparison.Ordinal);
            image.raycastTarget = true;
            var b = image.gameObject.AddComponent<Button>();
            b.targetGraphic = image;
            b.navigation = new Navigation { mode = Navigation.Mode.None };
            if (click != null) b.onClick.AddListener(click);
            // Styled after the Button exists: the role's sprite states go on its targetGraphic (CraftingSkin.StepButton).
            if (image.GetComponent<SkinMark>() is SkinMark m) m.Outcome = Restyler.Apply(image, m, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
            label = role.StartsWith("craft.arrow", StringComparison.Ordinal) ? null : Txt(image.transform, "Label", labelRole, TextAlignmentOptions.Center);
            return b;
        }

        private TMP_InputField Field(Image back)
        {
            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            area.SetParent(back.rectTransform, false);
            var text = Txt(area, "Text", "text.body", TextAlignmentOptions.Left);
            // Hint as a sibling of the field, shown by the layout (inside the RectMask2D viewport the TMP placeholder
            // stayed invisible in run 20261104-213108).
            _hint = Txt(_gridView.transform, "SearchHint", "text.muted", TextAlignmentOptions.Left, FontStyles.Italic);
            var f = back.gameObject.AddComponent<TMP_InputField>();
            f.textViewport = area;
            f.textComponent = text;
            f.targetGraphic = back;
            f.transition = Selectable.Transition.None;
            f.navigation = new Navigation { mode = Navigation.Mode.None };
            f.onValueChanged.AddListener(s =>
            {
                _query = s;
                _gridScroll = 0;
                if (_pageId != null) { _pageId = null; _history.Clear(); }
                _dirty = true;
            });
            return f;
        }

        private void OnSlotClick(Slot s, PointerEventData e)
        {
            if (s.Id == null) return;
            if (_storage)
            {
                if (e.button == PointerEventData.InputButton.Left) Select(s.Store);
                else if (e.button == PointerEventData.InputButton.Right) TakeClick(s.Store);
                return;
            }
            if (e.button == PointerEventData.InputButton.Right) TakeUI(s.Id, s.Quality, 0);
            else if (e.button == PointerEventData.InputButton.Middle) { Browser.ToggleFavorite(s.Id); _resultsGen = -1; _dirty = true; }
            else OpenPage(s.Id);
        }

        // role null = clear hit area (no CellFit cell: its text children stay where the layout puts them).
        private Slot NewSlot(Transform parent, string name, string role)
        {
            var s = new Slot { Back = role != null ? InfoArt.OwnImage(parent, name, role, "item browser " + name) : new GameObject(name, typeof(RectTransform)).AddComponent<Image>() };
            if (role == null)
            {
                s.Back.rectTransform.SetParent(parent, false);
                s.Back.color = Color.clear;
                DollCell.Mark(s.Back, "content", "item browser hit area");
            }
            s.Back.preserveAspect = false;
            s.Back.raycastTarget = true;
            s.Rt = s.Back.rectTransform;
            s.Icon = Img(s.Rt, "Icon", "content");
            // Left opens the entry's page, right takes it (at the slot's quality), middle toggles the favorite.
            var hit = s.Back.gameObject.AddComponent<Hit>();
            hit.Panel = this;
            hit.Slot = s;
            if (_tooltipPrefab)
            {
                var tip = s.Back.gameObject.AddComponent<UITooltip>();
                tip.m_tooltipPrefab = _tooltipPrefab;
                hit.Tip = tip;
            }
            return s;
        }

        private Slot Chip(string name, string textRole)
        {
            var s = NewSlot(_pageView.transform, name, null);
            s.A = Txt(s.Rt, "Text", textRole, TextAlignmentOptions.Left, textRole == "text.ember" ? FontStyles.Bold : FontStyles.Normal);
            return s;
        }

        // Vanilla tooltip (UITooltip + the player grid's tooltip prefab), text filled on enter from the vanilla path.
        // A real item (storage cell) gets the inventory's own tooltip, InventoryGrid.CreateItemTooltip (InventoryGrid.cs:411):
        // its quality, crafter, custom data (Epic Loot magic) show.
        private void TipPage(GameObject go)
        {
            var hit = go.GetComponent<Hit>() ?? go.AddComponent<Hit>();
            hit.Panel = this;
            hit.IsPageIcon = true;
            if (!_tooltipPrefab) return;
            var tip = go.AddComponent<UITooltip>();
            tip.m_tooltipPrefab = _tooltipPrefab;
            hit.Tip = tip;
        }

        // ---------------------------------------------------------------- layout helpers (mockup units)

        private void Put(Component c, float x, float y, float w, float h)
        {
            var rt = (RectTransform)c.transform;
            if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
            Geo.Place(_canvas, rt, new Box(_a.X + x * _k, _a.Y + y * _k, w * _k, h * _k));
        }

        // Text shrunk to fit its box (Russian labels are longer than the mockup's), never under the rendered readable
        // floor (16 px; the old 0.85 x size drew grid names at 14.3 px, run 20261107-021204): past it, the ellipsis.
        private void Fit(TMP_Text t, string s, float size)
        {
            if (t.text != s) t.text = s;
            var floor = Readable.Floor(t);
            var fs = Mathf.Max(size * _k * _f, floor);
            if (t.enableAutoSizing && Mathf.Abs(t.fontSizeMax - fs) < 0.05f && Mathf.Abs(t.fontSizeMin - floor) < 0.05f) return;
            t.enableAutoSizing = true;
            t.fontSizeMax = fs;
            t.fontSizeMin = floor;
        }

        private static void Off(Component c)
        {
            if (c && c.gameObject.activeSelf) c.gameObject.SetActive(false);
        }

        private void Text(TMP_Text t, string s, float size)
        {
            if (t.text != s) t.text = s;
            FontSize(t, size);
        }

        private void FontSize(TMP_Text t, float size)
        {
            var fs = Mathf.Max(size * _k * _f, Readable.Floor(t)); // mockup size, at least the readable floor
            if (t.enableAutoSizing) t.enableAutoSizing = false; // a pooled text Fit sized before keeps no autosize
            if (Mathf.Abs(t.fontSize - fs) > 0.05f) t.fontSize = fs;
        }

        private static void SetIcon(Image image, string id) => SetSprite(image, id != null ? Browser.Icon(id, out _) : null);

        private static void SetSprite(Image image, Sprite s)
        {
            if (image.sprite != s) image.sprite = s;
            if (image.enabled != (bool)s) image.enabled = s;
        }

        // Selected = not interactable (craft.category's disabled sprite is its selected plate).
        // Square button at a layout box: selected = not interactable (slot_cell_selected cyan rim), drawn at full
        // brightness with a soft cyan glow fading out around it (strip_glow) (mockup 04/05 selection); slim rim at any size.
        private readonly Dictionary<Button, Image> _halos = new Dictionary<Button, Image>();

        private void Square(Button b, bool on, float x, float y, float w, float h)
        {
            Put(b, x, y, w, h);
            if (b.interactable == on) b.interactable = !on;
            var img = (Image)b.targetGraphic;
            PlateFit(img, 1.6f);
            var tint = on ? Color.white : ThemeTokens.GetColor("color.frame", Color.white);
            if (img.color != tint) img.color = tint;
            if (!_halos.TryGetValue(b, out var halo))
            {
                _halos[b] = halo = Img(b.transform.parent, b.name + "Halo", "ib.halo");
                halo.transform.SetSiblingIndex(b.transform.GetSiblingIndex()); // behind its button
            }
            if (!on) { Off(halo); return; }
            // strip_glow: a soft falloff around a centre cell; its bright edge sits under the plate, the fade shows outside.
            Put(halo, x - 8f, y - 8f, w + 16f, h + 16f);
        }

        private static string L(string token) => Browser.Localize(token);

        // Ocean has no legend colour: plain body text.
        private static string BiomeWord(Heightmap.Biome b)
        {
            var word = L(Morgott.UI.MapScreen.MapFilterMath.NameKey(b));
            return b == Heightmap.Biome.Ocean ? word : $"<color=#{ColorUtility.ToHtmlStringRGB(Morgott.UI.MapScreen.BiomeOverlay.BiomeColor(b))}>{word}</color>";
        }
        private static string NameOf(string id) => Browser.Index != null && Browser.Index.Entries.TryGetValue(id, out var e) ? L(e.Name) : id;
        private static string CatName(ItemCategory c) => L("$ib_cat_" + CatKeys[(int)c]);

        // ---------------------------------------------------------------- list view (mockup 04)

        private List<Entry> Results()
        {
            var known = Browser.KnownFilter;
            var dev = Browser.Devcommands;
            var cat = _type == 1 || _storage ? _cat : -1;
            if (_resultsGen == Browser.Generation && _resultsQuery == _query && _resultsType == _type && _resultsCat == cat && _resultsKnownOnly == known && _resultsDev == dev &&
                _resultsFilter == _filterRev && _resultsStage == StageScan.Revision && _resultsList == _listMode) return _results;
            var fav = _type == 5 ? Browser.Favorites() : null;
            // Storage: one cell per network stock entry (StoreTick / mode switch reset _resultsGen).
            _results = _storage
                ? StoreResults(cat)
                : Filtered(cat, known, fav, dev);
            _resultsFilter = _filterRev;
            _resultsStage = StageScan.Revision;
            _resultsList = _listMode;
            _resultsDev = dev;
            _resultsGen = Browser.Generation;
            _resultsQuery = _query;
            _resultsType = _type;
            _resultsCat = cat;
            _resultsKnownOnly = known;
            return _results;
        }

        private void LayoutGrid()
        {
            Off(_pageView.transform);
            Put(_gridView.transform, 0f, 0f, UnitW, _a.H / _k);
            if (Browser.Index == null) return;
            var h = _a.H / _k;
            var store = _storage;
            // Storage (mockup network-storage-v2): network line on top, everything below moves down by it.
            var y0 = store ? 38f : 0f;
            if (store) NetLine();
            else StoreOff();
            Put(_searchBack, 0f, y0, UnitW, 36f);
            Put(_searchGlyph, 10f, y0 + 7f, 22f, 22f);
            Put(_search.textViewport, 40f, y0 + 2f, 500f, 32f);
            foreach (var t in _search.textViewport.GetComponentsInChildren<TMP_Text>(true)) { Put(t, 40f, y0 + 2f, 500f, 32f); Text(t, t.text, 20f); }
            if (_query.Length == 0 && !_search.isFocused)
            {
                Put(_hint, 40f, y0 + 2f, 500f, 32f);
                Text(_hint, L("$ib_search"), 20f);
            }
            else Off(_hint);
            var x = 0f;
            var catY = store ? y0 + 47f : CatY;
            for (var i = 0; i < _types.Length; i++)
            {
                if (store)
                {
                    // Storage: only "All", as the first square of the category row.
                    if (i > 0) { Off(_types[i]); if (_halos.TryGetValue(_types[i], out var ht)) Off(ht); continue; }
                    Square(_types[0], _cat < 0, 0f, catY, StoreAllW, CatH);
                    Put(_typeLabels[0], 3f, catY, StoreAllW - 6f, CatH);
                    Fit(_typeLabels[0], L(TypeTokens[0]), 19f);
                    continue;
                }
                Square(_types[i], i == _type, x, TypeY, TypeW[i], TypeH);
                if (i == 5) Put(_typeStar, x + 7f, TypeY + 6f, TypeW[i] - 14f, TypeH - 12f);
                else
                {
                    Put(_typeLabels[i], x + 3f, TypeY, TypeW[i] - 6f, TypeH);
                    Fit(_typeLabels[i], L(TypeTokens[i]), 19f);
                }
                x += TypeW[i] + 14f;
            }
            var items = store || _type == 1;
            var cx0 = store ? StoreAllW + 8f : 0f;
            for (var i = 0; i < _cats.Length; i++)
            {
                if (!items) { Off(_cats[i]); if (_halos.TryGetValue(_cats[i], out var hc)) Off(hc); continue; }
                var cx = cx0 + i * (UnitW - cx0 - CatH) / (_cats.Length - 1);
                Square(_cats[i], i == _cat, cx, catY, CatH, CatH);
                Put(i == 0 ? _catGlyphs[i].transform.parent : _catGlyphs[i].transform, cx + 7f, catY + 7f, CatH - 14f, CatH - 14f);
            }
            var list = Results();
            var capY = items ? catY + 52f : CatY;
            var filters = !store && !_plainGrid;
            if (filters)
            {
                try { capY = LayoutFilters(items ? catY + CatH + 13f : CatY); }
                catch (Exception e) { PlainGrid(e); return; }
            }
            else FiltersOff();
            Put(_caption, 0f, capY, filters ? CaptionW : UnitW - 304f, 26f);
            if (store) { Off(_unknownLabel); Off(_unknownBox); Off(_unknownCheck); }
            else
            {
                Put(_unknownLabel, UnitW - 300f, capY, 266f, 26f);
                Fit(_unknownLabel, L("$ib_show_unknown"), 18f);
                Put(_unknownBox, UnitW - 26f, capY, 26f, 26f);
                if (Browser.ShowUnknown.Value) Put(_unknownCheck, UnitW - 22f, capY + 4f, 18f, 18f);
                else Off(_unknownCheck);
            }
            var what = items && _cat >= 0 ? CatName((ItemCategory)_cat) : store ? L(TypeTokens[0]) : _type == 5 ? L("$ib_type_favorites") : L(TypeTokens[_type]);
            Fit(_caption, filters ? FilterCaption(what, list.Count) : $"{what} · {list.Count.ToString(CultureInfo.InvariantCulture)}", 20f);

            var top = capY + 37f;
            if (filters)
            {
                try { LayoutEntries(list, capY + ListDy, h); }
                catch (Exception e) { PlainGrid(e); }
                return;
            }
            var bottom = store ? StoreBar(h) : h;
            _gridTop = top;
            _gridBottom = bottom;
            var rows = Math.Max(1, (int)((bottom - top + 4f) / CellPitchY));
            var per = rows * 6;
            var total = (list.Count + 5) / 6;
            _gridScrollMax = Math.Max(0, total - rows);
            _gridScroll = Mathf.Clamp(_gridScroll, 0, _gridScrollMax);
            while (_cells.Count < per) _cells.Add(GridCell(_cells.Count));
            var fav = Browser.Favorites();
            var halo = false;
            for (var i = 0; i < _cells.Count; i++)
            {
                var c = _cells[i];
                HideRow(c);
                c.A.alignment = TextAlignmentOptions.Top;
                c.A.textWrappingMode = TextWrappingModes.Normal;
                var n = _gridScroll * 6 + i;
                if (i >= per || n >= list.Count) { c.Id = null; c.Store = null; Off(c.Back); Off(c.A); continue; }
                c.Id = list[n].Id;
                var row = c.Store = store ? _rows[n] : null;
                float cx = i % 6 * CellPitchX, cy = top + i / 6 * CellPitchY;
                Put(c.Back, cx, cy, CellW, CellH);
                Put(c.Icon, cx + 8f, cy + 5f, CellW - 16f, CellH - 10f);
                if (row != null) SetSprite(c.Icon, row.Item.GetIcon());
                else SetIcon(c.Icon, c.Id);
                // Top-right: favorite star; storage = the item's quality as the inventory draws it (InventoryGrid.cs:365).
                Put(c.D, cx + CellW - 22f, cy + 2f, 18f, 18f);
                Text(c.D, row != null ? row.Item.m_quality.ToString() : "★", 16f);
                c.D.enabled = row != null ? row.Item.m_shared.m_maxQuality > 1 : !store && fav.Contains(c.Id);
                // Storage: network count bottom-right (mockup), the selected cell glows.
                if (row != null && StorageMath.Badge(row.Count, row.Item.m_shared.m_maxStackSize))
                {
                    Put(c.B, cx + 4f, cy + CellH - 28f, CellW - 9f, 26f);
                    Text(c.B, StorageMath.Count(row.Count), 19f);
                }
                else Off(c.B);
                if (row != null && row == _sel)
                {
                    // Mockup: cyan rim (slot_cell_selected, as a selected ib.square) on the socket, glow behind it.
                    Put(_selHalo, cx - 8f, cy - 8f, CellW + 16f, CellH + 16f);
                    Put(_selRim, cx, cy, CellW, CellH);
                    PlateFit(_selRim, 1.6f);
                    _selRim.transform.SetAsLastSibling();
                    halo = true;
                }
                // Tame badge: bottom-left, 3 units in from the socket frame (approved mockup, art v1); gold = tameable, blue =
                // summon; cells are reused.
                var paw = Browser.TameableBadge.Value && list[n].Type == EntryType.Creature ? Browser.TameBadge(Browser.Tameable(c.Id, out _)) : null;
                if (paw)
                {
                    Put(c.Badge, cx + 3f, cy + CellH - 25f, 22f, 22f);
                    if (c.Badge.sprite != paw) c.Badge.sprite = paw;
                }
                else Off(c.Badge);
                Put(c.A, cx + 1f, cy + CellH + 1f, CellW - 2f, 41f); // 7.5 units between neighbours
                Fit(c.A, L(list[n].Name), 17.5f);
            }
            // Thin scrollbar: track over the grid's rows, thumb = visible share.
            if (_gridScrollMax > 0)
            {
                var viewH = rows * CellPitchY - 8f;
                var thumbH = PageModel.ThumbH(viewH, rows, total);
                _gridViewH = viewH;
                _gridThumbH = thumbH;
                Put(_track, UnitW - 5f, top, 4f, viewH);
                Put(_thumb, UnitW - 6f, top + (viewH - thumbH) * _gridScroll / _gridScrollMax, 6f, thumbH);
                Put(_grip, UnitW - 18f, top, 18f, viewH); // right of the last cell column (ends at 531.5)
            }
            else { Off(_track); Off(_thumb); Off(_grip); }
            // Undiscovered hidden (checkbox off): an empty list names the checkbox.
            if (!halo) { Off(_selHalo); Off(_selRim); }
            if (list.Count == 0 && Browser.KnownFilter && !store)
            {
                Put(_empty, 20f, top + 20f, UnitW - 40f, 80f);
                Fit(_empty, L("$ib_empty_known"), 18f);
            }
            else Off(_empty);
        }

        // Grip press / drag: share of the track height from its top -> grid row, relayout only when it moves.
        private void GripMove(float share, bool press)
        {
            var y = share * _gridViewH;
            if (press) _grab = PageModel.GrabOffset(y, (_gridViewH - _gridThumbH) * _gridScroll / Math.Max(1, _gridScrollMax), _gridThumbH);
            var next = PageModel.ScrollAt(y - _grab, _gridViewH, _gridThumbH, _gridScrollMax);
            if (next == _gridScroll) return;
            _gridScroll = next;
            _dirty = true;
        }

        private Slot GridCell(int i)
        {
            var s = NewSlot(_gridView.transform, "Cell" + i, "craft.socket");
            s.D = Txt(s.Rt, "FavStar", "text.ember", TextAlignmentOptions.Center);
            s.D.raycastTarget = false;
            s.Badge = Img(s.Rt, "TameBadge", "content");
            s.B = Txt(s.Rt, "Count", "text.body", TextAlignmentOptions.BottomRight, FontStyles.Bold);
            s.B.raycastTarget = false;
            // Name under the socket, a sibling of it: as a child CellFit.KeepTexts pulls it into the cell (467b038).
            s.A = Txt(_gridView.transform, "CellName" + i, "text.body", TextAlignmentOptions.Top);
            s.A.textWrappingMode = TextWrappingModes.Normal;
            return s;
        }

        private static void TakeUI(string id, int quality, int variant)
        {
            if (id == null || !Browser.CanTake) return;
            var why = Browser.Take(id, quality, ClickMode(), variant);
            if (why != null) Player.m_localPlayer?.Message(MessageHud.MessageType.Center, why);
        }

        // RMB modifiers of a take (ITEMS and STORAGE grids): Ctrl = Materials (storage: all), Shift = Stack, else One.
        private static Browser.TakeMode ClickMode()
        {
            var shift = ZInput.GetKey(KeyCode.LeftShift) || ZInput.GetKey(KeyCode.RightShift);
            var ctrl = ZInput.GetKey(KeyCode.LeftControl) || ZInput.GetKey(KeyCode.RightControl);
            return ctrl ? Browser.TakeMode.Materials : shift ? Browser.TakeMode.Stack : Browser.TakeMode.One;
        }

        private static string TypeName(Entry e)
        {
            if (e.Type == EntryType.Item && Browser.Prefab(e.Id) is GameObject go && go.TryGetComponent<ItemDrop>(out var d))
                return $"{CatName(e.Category)} · {L("$ib_itemtype_" + StageScan.ItemTypeLower(d.m_itemData.m_shared.m_itemType))}";
            return L("$ib_entry_" + BrowserIndex.EntryTypeLower(e.Type));
        }

        private static string Crumb(Entry e) => e.Type switch
        {
            EntryType.Item => $"{L("$ib_type_items")} > {CatName(e.Category)}",
            EntryType.Piece => L("$ib_type_pieces"),
            EntryType.Creature => L("$ib_type_creatures"),
            EntryType.Station => L("$ib_type_stations"),
            _ => L("$ib_type_all")
        };

        // ---------------------------------------------------------------- item page (mockup 05)

        private void OpenPage(string id)
        {
            if (id == null || Browser.Index == null || !Browser.Index.Entries.ContainsKey(id)) return;
            Nav(id, true);
        }

        // id null = back to the list (search, type, category and its scroll kept).
        private void Nav(string id, bool track)
        {
            if (track) _history.Go(id);
            if (id == null) _history.Clear();
            _pageId = id;
            _pageScroll = 0;
            _quality = 1;
            _variant = 0;
            _dirty = true;
        }

        private void LayoutPage()
        {
            Off(_gridView.transform);
            if (Browser.Index == null || !Browser.Index.Entries.TryGetValue(_pageId, out var e)) { _pageId = null; LayoutGrid(); return; }
            var ix = Browser.Index;
            var h = _a.H / _k;
            Put(_pageView.transform, 0f, 0f, UnitW, h);
            Put(_backPlate, 0f, 0f, 38f, 36f);
            PlateFit(_backPlate, 1.6f);
            Put(_back, 8f, 7f, 22f, 22f);
            Put(_crumb, 56f, 0f, UnitW - 56f, 36f);
            Fit(_crumb, Crumb(e), 20f);

            // Header: icon, name, favorite, type, description, mod + prefab id, quality selector.
            Put(_pageSocket, 0f, 50f, 100f, 100f);
            PlateFit(_pageSocket, 1.6f); // slim 3-4 unit rim with small corner cuts (mockup 05 header)
            Put(_pageIcon, 8f, 58f, 84f, 84f);
            SetIcon(_pageIcon, e.Id);
            Put(_pageName, 113f, 50f, 390f, 34f);
            Fit(_pageName, L(e.Name), 28f);
            Put(_fav, UnitW - 38f, 46f, 36f, 36f);
            PlateFit((Image)_fav.targetGraphic, 1.6f);
            var isFav = Browser.Favorites().Contains(e.Id);
            if (isFav) { Put(_favOn, UnitW - 32f, 52f, 24f, 24f); Off(_favOff); }
            else { Put(_favOff, UnitW - 32f, 52f, 24f, 24f); Off(_favOn); }
            Put(_pageType, 113f, 86f, 250f, 22f);
            Fit(_pageType, TypeName(e), 18f);
            Put(_pageDesc, 113f, 109f, 250f, 24f);
            Text(_pageDesc, System.Text.RegularExpressions.Regex.Replace(L(e.Desc) ?? "", "</?size[^>]*>", ""), 16f); // mods size their own tags
            Put(_pageMod, 113f, 133f, 250f, 20f);
            Text(_pageMod, $"{Browser.ModName(e.Mod)} · {e.Id}", 15f);
            _quality = Mathf.Clamp(_quality, 1, e.MaxQuality);
            var top = 152f;
            // Creature: where it lives (biomes coloured like the map legend) and how it appears; unknown = no line.
            var found = e.Type == EntryType.Creature ? FoundInScan.Line(e.Id, BiomeWord) : null;
            if (found != null)
            {
                Put(_pageFound, 0f, 156f, UnitW, 24f);
                Fit(_pageFound, L("$ib_found_in") + " " + found, 17f);
                top = 184f;
            }
            else Off(_pageFound);
            if (StageWhy(e) is string why)
            {
                Put(_pageWhy, 0f, top + 4f, UnitW, 24f);
                Fit(_pageWhy, why, 17f);
                top += 32f;
            }
            else Off(_pageWhy);
            if (e.MaxQuality > 1)
            {
                Put(_qualLabel, 360f, 108f, 48f, 31f);
                Fit(_qualLabel, L("$ib_quality_short"), 18f);
                // Four per line; modded qualities above 4 wrap to the next line.
                while (_quals.Count < e.MaxQuality)
                {
                    var n = _quals.Count + 1;
                    _quals.Add(Btn(_pageView.transform, "Q" + n, "ib.square", out _, new IntClick(OnQualClick, n).Invoke));
                }
                for (var i = 0; i < _quals.Count; i++)
                {
                    if (i >= e.MaxQuality) { Off(_quals[i]); if (_halos.TryGetValue(_quals[i], out var hq)) Off(hq); continue; }
                    float qx = 412f + i % 4 * 35f, qy = 108f + i / 4 * 35f;
                    Square(_quals[i], i + 1 == _quality, qx, qy, 31f, 31f);
                    var lab = _quals[i].transform.Find("Label").GetComponent<TMP_Text>();
                    Put(lab, qx, qy, 31f, 31f);
                    Fit(lab, (i + 1).ToString(), 18f);
                    top = Mathf.Max(top, qy + 35f);
                }
            }
            else
            {
                Off(_qualLabel);
                foreach (var q in _quals) { Off(q); if (_halos.TryGetValue(q, out var hq)) Off(hq); }
            }
            // Recipe variants at this quality (two or more): pick the one the Ctrl take gives.
            var variants = PageModel.Variants(ix, e.Id, _quality);
            _variant = Mathf.Clamp(_variant, 0, Math.Max(0, variants.Count - 1));
            var vLabels = variants.Count > 1 ? PageModel.VariantLabels(variants, NameOf, L("$ib_by_hand"), L("$ib_level_short"), L("$ib_variant")) : new List<string>();
            while (_variants.Count < vLabels.Count)
            {
                var n = _variants.Count;
                _variants.Add(Btn(_pageView.transform, "Variant" + n, "ib.square", out _, new IntClick(OnVariantClick, n).Invoke));
            }
            var vy = Mathf.Max(top, 158f) + 8f;
            for (var i = 0; i < _variants.Count; i++)
            {
                if (i >= vLabels.Count) { Off(_variants[i]); if (_halos.TryGetValue(_variants[i], out var hv)) Off(hv); continue; }
                float bx = 2f + i % 3 * 177f, by = vy + i / 3 * 42f;
                Square(_variants[i], i == _variant, bx, by, 163f, 34f);
                var lab = _variants[i].transform.Find("Label").GetComponent<TMP_Text>();
                Put(lab, bx + 4f, by, 155f, 34f);
                Fit(lab, vLabels[i], 18f);
                top = by + 34f;
            }
            top += 18f;
            _pageTop = top;

            // Scrolled body: the two sections as blocks of real heights, scrolled block by block.
            _sockets.Used = _inChips.Used = _titles.Used = _stations.Used = _chances.Used = _rules.Used = _rowQuals.Used = 0;
            // Input chips flow at their rendered widths (a name is never cut while it fits the input span): a row's line
            // count comes from that flow, cached per page / quality / index / scale / view (wheel ticks relayout).
            var key = $"{e.Id}|{_quality.ToString(CultureInfo.InvariantCulture)}|{Browser.Generation.ToString(CultureInfo.InvariantCulture)}|{_k.ToString("0.###", CultureInfo.InvariantCulture)}|{(h - top).ToString("0.#", CultureInfo.InvariantCulture)}";
            if (key != _flowKey)
            {
                _flowKey = key;
                _flows.Clear();
                _notes.Clear();
                _pageBlocks = Blocks(ix, e.Id, h - top);
            }
            var blocks = _pageBlocks;
            var heights = new List<float>(blocks.Count);
            for (var b = 0; b < blocks.Count; b++)
            {
                var (kind, row) = blocks[b];
                if (kind == 0 || kind == 3) { heights.Add(44f); continue; }
                if (kind == 2 || kind == 5) { heights.Add(34f); continue; }
                var flow = _flows[b];
                heights.Add(PageModel.Height(row, kind == 4, flow.Count == 0 ? 1 : flow[flow.Count - 1].Line + 1) + _notes[b].Count * NoteLineH);
            }
            _pageScrollMax = PageModel.MaxFirst(heights, h - top);
            if (_jump != PageSection.None)
            {
                var usedHeader = -1;
                for (var bi = 0; bi < blocks.Count; bi++) if (blocks[bi].Kind == 3) { usedHeader = bi; break; }
                _pageScroll = PageModel.SectionScroll(_jump, usedHeader, _pageScrollMax);
                _jump = PageSection.None;
            }
            _pageScroll = Mathf.Clamp(_pageScroll, 0, _pageScrollMax);
            var shown = new bool[6];
            var loot = PageModel.LootPage(e.Type, e.Id); // a creature's / loot table's second section lists what it drops
            var y = top;
            for (var i = _pageScroll; i < blocks.Count && (i == _pageScroll || y + heights[i] <= h + 0.5f); i++)
            {
                var (kind, row) = blocks[i];
                shown[kind] = true;
                switch (kind)
                {
                    case 0: Header(_fromHeader, _fromLabel, L("$ib_obtained_from"), y); break;
                    case 3: Header(_usedHeader, _usedLabel, L(loot ? "$ib_loot" : "$ib_used_in"), y); break;
                    case 2: Put(_fromNote, 0f, y, UnitW, 30f); Fit(_fromNote, L("$ib_no_source"), 17f); break;
                    case 5: Put(_usedNote, 0f, y, UnitW, 30f); Fit(_usedNote, L(loot ? "$ib_no_loot" : "$ib_not_used"), 17f); break;
                    default: Row(row, y, heights[i], kind == 4, _flows[i], _notes[i]); break;
                }
                y += heights[i];
            }
            if (!shown[0]) { Off(_fromHeader); Off(_fromLabel); }
            if (!shown[3]) { Off(_usedHeader); Off(_usedLabel); }
            if (!shown[2]) Off(_fromNote);
            if (!shown[5]) Off(_usedNote);
            Rest(_sockets);
            Rest(_inChips);
            Rest(_titles);
            Rest(_stations);
            for (var i = _chances.Used; i < _chances.Items.Count; i++) Off(_chances.Items[i]);
            for (var i = _rules.Used; i < _rules.Items.Count; i++) Off(_rules.Items[i]);
            for (var i = _rowQuals.Used; i < _rowQuals.Items.Count; i++) Off(_rowQuals.Items[i]);
        }

        private void OnQualClick(int n) { _quality = n; _variant = 0; _pageScroll = 0; _dirty = true; }
        private void OnVariantClick(int n) { _variant = n; _dirty = true; }
        private void OnRowQualClick(int i) { _quality = _rowQualOf[i]; _variant = 0; _pageScroll = 0; _dirty = true; }

        private Button MakeRowQual(int i)
        {
            _rowQualOf.Add(0);
            return Btn(_pageView.transform, "RowQuality" + i, "ib.square", out _, new IntClick(OnRowQualClick, i).Invoke);
        }

        // Upgrade row: the quality it makes as a numbered square like the page's quality selector, at the socket's
        // bottom-right corner; click selects that quality.
        private void RowQuality(PageRow r, float x, float y)
        {
            var n = _rowQuals.Used;
            var b = _rowQuals.Next(MakeRowQual);
            _rowQualOf[n] = r.Quality;
            b.transform.SetAsLastSibling(); // over the socket
            Square(b, false, x, y, 26f, 26f);
            var lab = b.transform.Find("Label").GetComponent<TMP_Text>();
            Put(lab, x, y, 26f, 26f);
            Fit(lab, r.Quality.ToString(), 16f);
        }

        // Input chip flow: icon, name, amount at rendered widths, wrapped inside [x0, InputEnd] (10 units before the station
        // rule at 390); a chip wider than the span is cut to it (its name gets the ellipsis).
        private const float InputEnd = 380f, ChipIcon = 34f, ChipGap = 14f, ChipFont = 18f;
        private readonly Dictionary<int, List<Chipped>> _flows = new Dictionary<int, List<Chipped>>();
        private readonly Dictionary<int, List<string>> _notes = new Dictionary<int, List<string>>();
        private string _flowKey;
        private List<(int Kind, PageRow Row)> _pageBlocks;
        private const float NoteLineH = 22f, NoteFont = 16f;

        // Page body blocks: section headers (0 / 3), empty notes (2 / 5), rows (1 / 4) with their flows / notes cached.
        private List<(int Kind, PageRow Row)> Blocks(BrowserIndex ix, string id, float view)
        {
            var from = PageModel.Obtain(ix, id, _quality);
            var used = PageModel.UsedIn(ix, id);
            var blocks = new List<(int Kind, PageRow Row)> { (0, null) };
            if (from.Count == 0) blocks.Add((2, null));
            foreach (var r in from) AddRow(blocks, 1, r, view);
            blocks.Add((3, null));
            if (used.Count == 0) blocks.Add((5, null));
            foreach (var r in used) AddRow(blocks, 4, r, view);
            return blocks;
        }

        // Block scroll shows a block only whole (or alone at the top): a row taller than the view under its section
        // header (the incinerator's "any one of" ~50 trophies) left "Used in" empty. Its inputs split into rows of the
        // same relation, each fitting under the header.
        private void AddRow(List<(int Kind, PageRow Row)> blocks, int kind, PageRow r, float view)
        {
            var used = kind == 4;
            float x0 = used ? 94f : 81f;
            var flow = Flow(r, x0);
            var notes = NoteLines(r, used);
            var lines = new int[flow.Count];
            for (var i = 0; i < flow.Count; i++) lines[i] = flow[i].Line;
            var room = view - 44f - notes.Count * NoteLineH - (used ? PageModel.UsedRowH : PageModel.RowH);
            foreach (var part in PageModel.SplitByLines(r, lines, 1 + Math.Max(0, (int)(room / PageModel.LineH))))
            {
                _flows[blocks.Count] = part == r ? flow : Flow(part, x0);
                _notes[blocks.Count] = notes;
                blocks.Add((kind, part));
            }
        }

        // A row's conditions that do not fit its chance box on one line: wrapped lines under the row (empty = as before).
        private List<string> NoteLines(PageRow r, bool used)
        {
            if (r.R.Conditions == null) return new List<string>();
            var right = r.Right != null || r.Recipe && r.Inputs.Length > 0;
            Text(_measure, "", right ? 15f : 18f); // the chance box's own size (Row)
            if (Measure(Chance(r, used ? r.Icon : _pageId, used)) <= (right ? UnitW - 400f : UnitW - 340f) - 2f) return new List<string>();
            Text(_measure, "", NoteFont);
            return PageModel.Wrap(L(r.R.Conditions), UnitW - 10f - (used ? 94f : 81f), Measure);
        }

        private struct Chipped
        {
            public float X, NameW, AmountW;
            public int Line;
        }

        private List<Chipped> Flow(PageRow r, float x0)
        {
            var list = new List<Chipped>(r.Inputs.Length);
            float x = x0, room = InputEnd - x0;
            var line = 0;
            Text(_measure, "", ChipFont);
            foreach (var st in r.Inputs)
            {
                float nameW = Measure(NameOf(st.Prefab)), amountW = Measure("x" + Amount(st));
                var w = ChipIcon + 6f + nameW + 4f + amountW;
                if (w > room) { nameW -= w - room; w = room; }
                if (x > x0 && x + w > InputEnd) { line++; x = x0; }
                list.Add(new Chipped { X = x, NameW = nameW, AmountW = amountW, Line = line });
                x += w + ChipGap;
            }
            return list;
        }

        // Rendered width of a string at the chip font, in layout units (TMP local size = units x _k x _f).
        private float Measure(string s) => _measure.GetPreferredValues(s).x / Mathf.Max(_k * _f, 1e-6f);

        private static void Rest(Pool<Slot> p)
        {
            for (var i = p.Used; i < p.Items.Count; i++)
            {
                p.Items[i].Id = null;
                Off(p.Items[i].Back);
            }
        }

        private void Header(Image plate, TMP_Text label, string text, float y)
        {
            Put(plate, 0f, y, UnitW, 36f);
            PlateFit(plate, 1f); // knotwork ends scale with the band
            Put(label, 100f, y, UnitW - 200f, 36f);
            Fit(label, text, 20f);
        }

        // One page row (mockup 05): "Obtained from" = socket + inputs (or source name + chance) + station; "Used in" = socket,
        // ember title (+quality), inputs line(s), station. A divider closes every row.
        private void Row(PageRow r, float y, float full, bool used, List<Chipped> flow, List<string> notes)
        {
            var h = full - notes.Count * NoteLineH; // the row as before; wrapped conditions below it
            var cond = notes.Count == 0;
            var sock = _sockets.Next(n => NewSlot(_pageView.transform, "RowIcon" + n, "craft.socket"));
            sock.Id = r.Icon;
            sock.Quality = Math.Max(1, r.Quality);
            float s = used ? 74f : 59f, sh = used ? 72f : 54f;
            Put(sock.Back, 4f, y + 4f, s, sh);
            Put(sock.Icon, 10f, y + 9f, s - 12f, sh - 10f);
            SetIcon(sock.Icon, r.Icon);
            if (r.Quality > 1) RowQuality(r, 4f + s - 24f, y + 4f + sh - 24f);
            var x0 = used ? 94f : 81f;
            var lines = flow.Count == 0 ? 1 : flow[flow.Count - 1].Line + 1;
            var iy = y + (used ? 38f : (h - PageModel.LineH * lines) / 2f);
            if (used)
            {
                var title = _titles.Next(n => Chip("RowTitle" + n, "text.ember"));
                title.Id = r.Icon;
                title.Quality = sock.Quality;
                Chip(title, x0, y + 6f, 290f, 30f, 0f, NameOf(r.Icon), 22f); // an upgrade's quality = its RowQuality square
            }
            else if (!r.Recipe)
            {
                var src = _stations.Next(n => Chip("Station" + n, "text.body"));
                src.Id = r.Icon;
                src.Quality = 1;
                Chip(src, x0, y, 290f, h, 0f, PageModel.SourceLabel(r, NameOf(r.Icon), L("$ib_grows_from")), 19f);
            }
            // Chips as flowed (Flow); the amount is its own label, so only a name wider than the whole span loses letters.
            for (var i = 0; i < r.Inputs.Length; i++)
            {
                var c = _inChips.Next(n =>
                {
                    var s = Chip("InChip" + n, "text.accent");
                    s.D = Txt(s.Rt, "Amount", "text.accent", TextAlignmentOptions.Left);
                    return s;
                });
                var st = r.Inputs[i];
                c.Id = st.Prefab;
                c.Quality = i == 0 && r.BaseQuality > 0 ? r.BaseQuality : 1;
                var f = flow[i];
                var cy = iy + f.Line * PageModel.LineH;
                Chip(c, f.X, cy, ChipIcon + 6f + f.NameW + 1f, PageModel.LineH, ChipIcon, NameOf(st.Prefab), ChipFont);
                Put(c.D, f.X + ChipIcon + 6f + f.NameW + 4f, cy, f.AmountW + 2f, PageModel.LineH);
                Text(c.D, "x" + Amount(st), ChipFont);
            }
            if (r.Right != null || r.Recipe && r.Inputs.Length > 0)
            {
                Rule(390f, y + 8f, 1.5f, h - 16f);
                var st = _stations.Next(n => Chip("Station" + n, "text.body"));
                st.Id = r.Right;
                st.Quality = 1;
                var label = r.Right == null ? L("$ib_by_hand") : r.R.StationLevel > 1 ? $"{NameOf(r.Right)} {L("$ib_level_short")}{r.R.StationLevel.ToString(CultureInfo.InvariantCulture)}" : NameOf(r.Right);
                // Output amount / conditions ("any one ingredient", per star) under the station when there are any.
                var note = Chance(r, used ? r.Icon : _pageId, used, cond);
                Chip(st, 398f, note.Length > 0 ? y + 2f : y + (h - 42f) / 2f, UnitW - 398f, note.Length > 0 ? 34f : 42f, r.Right == null ? 0f : note.Length > 0 ? 34f : 40f, label, 18f);
                if (note.Length > 0)
                {
                    var t = _chances.Next(n => Txt(_pageView.transform, "Chance" + n, "text.accent", TextAlignmentOptions.Right));
                    t.alignment = TextAlignmentOptions.Right; // pooled: a note line set Left
                    Put(t, 398f, y + 34f, UnitW - 400f, 24f);
                    Fit(t, note, 15f);
                }
            }
            else
            {
                var t = _chances.Next(n => Txt(_pageView.transform, "Chance" + n, "text.accent", TextAlignmentOptions.Right));
                t.alignment = TextAlignmentOptions.Right;
                Put(t, 330f, y, UnitW - 340f, h);
                Fit(t, Chance(r, used ? r.Icon : _pageId, used, cond), 18f);
            }
            var x0n = used ? 94f : 81f;
            for (var i = 0; i < notes.Count; i++)
            {
                var t = _chances.Next(n => Txt(_pageView.transform, "Chance" + n, "text.accent", TextAlignmentOptions.Right));
                t.alignment = TextAlignmentOptions.Left;
                Put(t, x0n, y + h - 8f + i * NoteLineH, UnitW - 10f - x0n, NoteLineH + 2f);
                Text(t, notes[i], NoteFont);
            }
            Rule(0f, y + full - 2f, UnitW, 1.5f);
        }

        // Clear hit area with an optional icon (size 0 = text only) and its text.
        private void Chip(Slot c, float x, float y, float w, float h, float icon, string text, float size)
        {
            Put(c.Back, x, y, w, h);
            if (icon > 0f)
            {
                Put(c.Icon, x, y + (h - icon) / 2f, icon, icon);
                SetIcon(c.Icon, c.Id);
            }
            else Off(c.Icon);
            var tx = icon > 0f ? icon + 6f : 0f;
            Put(c.A, x + tx, y, w - tx, h);
            Text(c.A, text, size); // one size per row (a long name gets an ellipsis, never a smaller font)
        }

        // Sliced plate drawn at its own proportions for this height (CraftingSkin.FrameInset formula); thin > 1 = thinner
        // borders (small buttons: the tab art's rim at ~1/4 of its height crowded the numerals).
        private void PlateFit(Image plate, float thin)
        {
            var s = plate.sprite;
            var h = plate.rectTransform.rect.height;
            var canvas = _canvas ? _canvas.GetComponent<Canvas>() : null;
            if (!s || h <= 0f || !canvas) return;
            var mult = thin * s.rect.height * canvas.referencePixelsPerUnit / (s.pixelsPerUnit * h);
            if (Mathf.Abs(plate.pixelsPerUnitMultiplier - mult) > 0.001f) plate.pixelsPerUnitMultiplier = mult;
        }

        private void Rule(float x, float y, float w, float h) => Put(_rules.Next(n => Img(_pageView.transform, "Rule" + n, "ib.rule")), x, y, w, h);

        private static string Amount(Stack s) => s.Max == 0 ? "?" : s.Min == s.Max ? s.Min.ToString(CultureInfo.InvariantCulture) : $"{s.Min.ToString(CultureInfo.InvariantCulture)}-{s.Max.ToString(CultureInfo.InvariantCulture)}"; // 0 = unknown (an altar from an older found-in table)

        // Source row / creature drop: amount, base chance (weighted tables: no number), conditions.
        private static string Chance(PageRow r, string item, bool used, bool cond = true)
        {
            var o = r.R.Outputs.Length > 0 ? r.R.Outputs[0] : default;
            foreach (var s in r.R.Outputs) if (s.Prefab == item) o = s;
            var parts = new List<string>();
            if (used && r.R.Kind == RelationKind.Grow) parts.Add(L("$ib_kind_grow")); // the page's creature / sapling grows into the row's
            if (o.Prefab != null && !(o.Min == 1 && o.Max == 1)) parts.Add("x" + Amount(o));
            var chance = float.IsNaN(o.Chance) ? L("$ib_weighted") : o.Chance < 1f ? $"{L("$ib_chance")} {(o.Chance * 100f).ToString("0.#", CultureInfo.InvariantCulture)}%" : null;
            return PageModel.JoinChance(parts, chance, cond && r.R.Conditions != null ? L(r.R.Conditions) : null);
        }
    }
}
