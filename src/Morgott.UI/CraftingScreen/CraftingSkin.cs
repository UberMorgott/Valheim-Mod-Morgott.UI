using Morgott.UI.Api;
using System;
using System.Collections.Generic;
using System.Globalization;
using Morgott.UI.Classify;
using Morgott.UI.InventoryScreen;
using Morgott.UI.Ownership;
using Morgott.UI.Restyle;
using Morgott.UI.Theme;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Morgott.UI.Compat;

namespace Morgott.UI.CraftingScreen
{
    // Family "Crafting" (M3, mockup-1 crafting column = right column of layout A). Owns the look and the geometry of
    // InventoryGui.m_crafting inside the box InventoryMath gives (same top / bottom / gutters as dock and centre).
    // Reposition, never rebuild: every vanilla child keeps its parent and name, because mods find them by path -
    // our item browser (Crafting/RecipeList, Crafting/Decription), Epic Loot (row "icon" +
    // sibling "magicItemIconBG", RepairButton/Glow), ValheimPlus CraftFromChest (SetupRequirement prefix: res_icon /
    // res_name / res_amount), MorgottTweaks CraftingFilter (MT_CraftFilter under RecipeList) and RecipeChains
    // (MT_ChainTree docks above the highest active requirement cell). Geometry runs in LateUpdate, after the
    // InventoryGui animator and every Update-phase writer, change-only (Geo.Place).
    public sealed partial class CraftingSkin : MonoBehaviour
    {
        public const string ScreenId = "Crafting";
        private const string Prefix = "RuneSkinCraft";

        public static CraftingSkin Instance { get; private set; }

        private InventoryGui _gui;
        private RectTransform _crafting, _canvas, _host;
        private Canvas _rootCanvas;
        private Image _listWell, _detailWell, _craftGlyph, _progressFrame;
        private Button _minus, _plus;
        private TMP_InputField _amountField;
        private TMP_Text _amountText;
        // Stepper amount (1 = single craft, vanilla Shift still multi-crafts), its max for the selected recipe (cached
        // 0.25 s: HaveRequirements also counts ValheimPlus CraftFromChest chests), vanilla's m_multiCraftAmount to restore.
        // _want = the player's pick; _amount = _want clamped to the live max each layout. A dip of the max (a chest not
        // counted for a moment, another recipe) must not overwrite the pick (2026-11-13: amount 2 crafted 1).
        private int _amount = 1, _want = 1, _max = 1, _vanillaMulti, _amountWritten = -1;
        private string _amountShown;
        private bool _amountOwned;
        private Recipe _maxRecipe;
        private int _maxEpoch = -1;
        private float _maxAt;
        private Box _troughBox;
        private RowArrows _tabArrows, _catArrows, _subArrows;
        private readonly CraftingTokens _t = new CraftingTokens();
        private readonly CraftingInput _in = new CraftingInput();
        private CraftingLayout _layout;
        private int _hash;
        private int _tabOffset, _catOffset, _subOffset;
        private bool _frameReady, _wasFullWindow, _applyDirty = true;
        private int _applyKey, _tabSelMask;
        private TMP_Text _craftLabel;
        private int _rowCount = -1, _rowFirst, _rowsTheme = -1;
        private float _rowPitch = -1f;
        private int _reqCells = -1;
        private readonly List<RectTransform> _tabs = new List<RectTransform>(8);
        private readonly List<RectTransform> _cats = new List<RectTransform>(16);
        private readonly List<RectTransform> _subs = new List<RectTransform>(16);
        private readonly List<int> _reqActive = new List<int>(8);
        private readonly Dictionary<GameObject, CraftingMath.Stock> _cellShown = new Dictionary<GameObject, CraftingMath.Stock>();
        private readonly Dictionary<GameObject, TMP_Text> _cellAmount = new Dictionary<GameObject, TMP_Text>();

        public static void Attach(InventoryGui gui)
        {
            if (!gui || !gui.m_crafting || gui.GetComponent<CraftingSkin>()) return;
            gui.gameObject.AddComponent<CraftingSkin>().Init(gui);
        }

        private void Init(InventoryGui gui)
        {
            Instance = this;
            _gui = gui;
            _crafting = gui.m_crafting;
            _rootCanvas = gui.GetComponentInParent<Canvas>();
            if (_rootCanvas) _rootCanvas = _rootCanvas.rootCanvas;
            _canvas = _rootCanvas ? (RectTransform)_rootCanvas.transform : null;
            HideVanilla();
            BuildOwn();
            ScreenRegistry.Register(_crafting, Context);
            ScreenRegistry.Restyle(_crafting);
            Plugin.Log.LogInfo("[Morgott.UI] crafting column attached");
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ---------------------------------------------------------------- build

        // Vanilla backgrounds, frames and dividers of the crafting panel: replaced by the panel stack and the two wells.
        private void HideVanilla()
        {
            if (_crafting.TryGetComponent<Image>(out var own)) own.enabled = false;
            foreach (var child in Children.Of(_crafting))
                if (IsVanillaBackground(child))
                    foreach (var image in child.GetComponentsInChildren<Image>(true))
                        image.enabled = false;
            var tabs = TabsRoot();
            var border = tabs ? tabs.Find("TabBorder") : null;
            if (border && border.TryGetComponent<Image>(out var b)) b.enabled = false;
            foreach (var t in new[] { _gui.m_repairPanel, _gui.m_repairPanelSelection })
                if (t && t.TryGetComponent<Image>(out var r)) r.enabled = false;
            // Wells replace the vanilla text backdrops; the scroll view keeps its raycast (drag / wheel) but draws nothing.
            var detail = _crafting.Find("Decription");
            if (detail && detail.TryGetComponent<Image>(out var di)) di.enabled = false;
            var req = Requirements();
            if (req && req.TryGetComponent<Image>(out var ri)) ri.enabled = false;
            var view = ListView();
            if (view && view.TryGetComponent<Image>(out var vi)) vi.color = Color.clear;
            var repairText = _gui.m_repairButton ? _gui.m_repairButton.transform.Find("Text") : null;
            if (repairText) repairText.gameObject.SetActive(false);
            // craft_button_panel's own black plate (alpha 0.56, prefab) = the black box behind the progress bar.
            if (ButtonPanel() is RectTransform bp && bp.TryGetComponent<Image>(out var bpi)) bpi.enabled = false;
        }

        // Vanilla craft_button_panel: parent of m_craftButton and m_craftProgressPanel.
        private RectTransform ButtonPanel() => _gui.m_craftButton ? _gui.m_craftButton.transform.parent as RectTransform : null;

        private static bool IsVanillaBackground(Transform t) =>
            t.name == "Bkg" || t.name == "Darken" || t.name == "selected_frame" || t.name == "TitlePanel" ||
            t.name.StartsWith("BraidLineHorisontalMedium", StringComparison.Ordinal);

        private void BuildOwn()
        {
            // Panel stack host (glass + carved frame + corner caps) beside the inventory's hosts, behind every panel.
            var decor = _gui.m_inventoryRoot ? _gui.m_inventoryRoot.Find("RuneSkinInventory") as RectTransform : null;
            _host = (RectTransform)new GameObject("RuneSkinInventory_Crafting", typeof(RectTransform)).transform;
            _host.SetParent(decor ? decor : _gui.m_inventoryRoot, false);
            if (!decor) _host.SetAsFirstSibling();
            PanelDecor.Ensure(_host, "size.panel.glass.inset", glass: true, plaque: false);
            _host.gameObject.SetActive(false);
            var detail = _crafting.Find("Decription");
            _listWell = OwnImage(Prefix + "ListWell", "craft.well", "recipe list well (frame_inset)", 0);
            _detailWell = OwnImage(Prefix + "DetailWell", "craft.well", "detail well (frame_inset)", detail ? detail.GetSiblingIndex() : 1);
            // Craft / upgrade glyph left of the craft button's label (art: glyph_act_craft / _upgrade on button_*).
            if (_gui.m_craftButton)
            {
                _craftGlyph = new GameObject(Prefix + "ButtonGlyph", typeof(RectTransform)).AddComponent<Image>();
                _craftGlyph.rectTransform.SetParent(_gui.m_craftButton.transform, false);
                _craftGlyph.raycastTarget = false;
                _craftGlyph.preserveAspect = true;
                var mark = DollCell.Mark(_craftGlyph, "craft.glyph.craft", "craft button glyph");
                mark.Outcome = Restyler.Apply(_craftGlyph, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
                _craftGlyph.enabled = mark.Outcome == Outcome.Styled;
            }
            BuildAmount();
            BuildProgress();
            _tabArrows = new RowArrows(_crafting, Prefix + "Tab", () => _tabOffset--, () => _tabOffset++);
            _catArrows = new RowArrows(_crafting, Prefix + "Category", () => _catOffset--, () => _catOffset++);
            _subArrows = new RowArrows(_crafting, Prefix + "SubCategory", () => _subOffset--, () => _subOffset++);
        }

        // Amount stepper [-][N][+] left of the craft button (craft tab only). It drives vanilla's own multi-craft path:
        // m_multiCraftAmount (InventoryGui.cs:97) + the touch arm m_touchMultiCrafting (read by UpdateRecipe :1498 for the
        // label / requirement check and by OnCraftPressed :2059 for the craft), set in their prefixes (Arm). Vanilla has
        // no amount control on desktop (the touch path is a long press, :2041-2047), so the stepper is ours; Shift
        // (AltPlace) stays vanilla.
        private void BuildAmount()
        {
            var panel = ButtonPanel();
            if (!panel) return;
            _minus = StepButton(panel, Prefix + "AmountMinus", "craft.amount.glyph.minus", () => SetAmount(_amount - 1));
            _plus = StepButton(panel, Prefix + "AmountPlus", "craft.amount.glyph.plus", () => SetAmount(_amount + 1));
            var field = new GameObject(Prefix + "AmountField", typeof(RectTransform)).AddComponent<Image>();
            field.rectTransform.SetParent(panel, false);
            var mark = DollCell.Mark(field, "craft.amount.field", "craft amount field (recessed well)");
            mark.Outcome = Restyler.Apply(field, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            area.SetParent(field.rectTransform, false);
            Stretch(area);
            var text = NewText("Text", area, "1");
            _amountField = field.gameObject.AddComponent<TMP_InputField>();
            _amountField.textViewport = area;
            _amountField.textComponent = text;
            _amountField.targetGraphic = field;
            _amountField.transition = Selectable.Transition.None;
            _amountField.navigation = new Navigation { mode = Navigation.Mode.None };
            _amountField.contentType = TMP_InputField.ContentType.IntegerNumber;
            _amountField.characterLimit = 3;
            _amountField.SetTextWithoutNotify("1");
            _amountField.onEndEdit.AddListener(s => SetAmount(CraftingMath.ParseAmount(s, _amount, MaxAmount())));
            _amountText = text;
            _vanillaMulti = _gui.m_multiCraftAmount;
            ShowAmount(false);
        }

        // Step glyph = one sprite pair of the same stroke (glyph_minus / glyph_plus, 48 px, 12 px bars) in one colour
        // (roles craft.amount.glyph.*): the old TMP en dash "–" drew a hairline beside the bold "+" and was dimmed to
        // alpha 0.35 at amount 1 (0.25.0 user report: [-] barely visible). The disabled step keeps its plate only.
        private Button StepButton(RectTransform parent, string name, string glyphRole, UnityAction click)
        {
            var image = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
            image.rectTransform.SetParent(parent, false);
            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            // Styled after the Button exists: the role's sprite states go on its targetGraphic.
            var mark = DollCell.Mark(image, "craft.amount.step", "craft amount step button (square glyph plate)");
            mark.Outcome = Restyler.Apply(image, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
            button.onClick.AddListener(click);
            var glyph = new GameObject("Glyph", typeof(RectTransform)).AddComponent<Image>();
            glyph.rectTransform.SetParent(image.rectTransform, false);
            glyph.raycastTarget = false;
            glyph.preserveAspect = true;
            var gm = DollCell.Mark(glyph, glyphRole, "craft amount step glyph (" + glyphRole + ")");
            gm.Outcome = Restyler.Apply(glyph, gm, ThemeTokens.Role(glyphRole)) ? Outcome.Styled : Outcome.Degraded;
            glyph.enabled = gm.Outcome == Outcome.Styled;
            return button;
        }

        private TMP_Text NewText(string name, RectTransform parent, string value, string role = "content")
        {
            var src = CraftLabel();
            var t = UiText.Add(new GameObject(name, typeof(RectTransform)), src ? src.font : null, src ? src.fontSharedMaterial : null);
            t.rectTransform.SetParent(parent, false);
            Stretch(t.rectTransform);
            if (src) t.fontStyle = src.fontStyle;
            t.alignment = TextAlignmentOptions.Center;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.raycastTarget = false;
            t.color = ThemeTokens.GetColor("color.text.body", Color.white);
            t.text = value;
            // Own text, laid out by this screen: unmarked, the network row label (inside its Button) was classified as a
            // plate label and PlateLabelFit's 4 px pads left a 20 px line box under the 16 px font's line height, so TMP's
            // Ellipsis overflow emptied it (run 20261116-104928-2, nothing drawn).
            // role "content" = kept as made (the amount text follows the craft label face, SameFace); a theme role (no
            // fitInset) is re-applied by the Restyler on theme reloads.
            var mark = SkinMark.Own(t.gameObject, role, "crafting screen text (own layout)");
            if (role != "content") mark.Outcome = Restyler.Apply(t, mark, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
            return t;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private TMP_Text CraftLabel() => _craftLabel ? _craftLabel : (_craftLabel = _gui.m_craftButton ? _gui.m_craftButton.GetComponentInChildren<TMP_Text>(true) : null);

        // Progress state: vanilla progressbar (GuiBar m_craftProgressBar: bkg trough + bar fill) restyled to the craft row kit
        // (craft_bar_trough / craft_bar_fill, roles craft.progress.*) inside craft_bar_frame (own image), approved mockup craft-progress.png.
        private void BuildProgress()
        {
            var panel = _gui.m_craftProgressPanel;
            var bar = _gui.m_craftProgressBar;
            if (!panel || !bar) return;
            _progressFrame = new GameObject(Prefix + "ProgressFrame", typeof(RectTransform)).AddComponent<Image>();
            _progressFrame.rectTransform.SetParent(panel, false);
            _progressFrame.rectTransform.SetSiblingIndex(bar.transform.GetSiblingIndex() + 1);
            _progressFrame.raycastTarget = false;
            var mark = DollCell.Mark(_progressFrame, "craft.progress.frame", "craft progress frame (craft_bar_frame)");
            mark.Outcome = Restyler.Apply(_progressFrame, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
            _progressFrame.enabled = mark.Outcome == Outcome.Styled;
        }

        private Image OwnImage(string name, string role, string reason, int sibling)
        {
            var image = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
            image.rectTransform.SetParent(_crafting, false);
            image.rectTransform.SetSiblingIndex(Mathf.Clamp(sibling, 0, _crafting.childCount - 1));
            image.raycastTarget = false;
            var mark = DollCell.Mark(image, role, reason);
            mark.Outcome = Restyler.Apply(image, mark, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
            image.enabled = mark.Outcome == Outcome.Styled;
            return image;
        }

        // Prev / next arrows of a scrolled row (pooled pair, own glyph buttons).
        private sealed class RowArrows
        {
            public readonly RectTransform Prev, Next;

            public RowArrows(RectTransform parent, string name, UnityAction prev, UnityAction next)
            {
                Prev = Make(parent, name + "Prev", "craft.arrow.left", prev);
                Next = Make(parent, name + "Next", "craft.arrow.right", next);
            }

            private static RectTransform Make(RectTransform parent, string name, string role, UnityAction click)
            {
                var image = new GameObject(name, typeof(RectTransform)).AddComponent<Image>();
                image.rectTransform.SetParent(parent, false);
                image.preserveAspect = true;
                var mark = DollCell.Mark(image, role, "row scroll arrow");
                mark.Outcome = Restyler.Apply(image, mark, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
                if (mark.Outcome != Outcome.Styled) image.color = new Color(0.89f, 0.9f, 0.91f, 0.8f); // degraded: plain hit area
                var button = image.gameObject.AddComponent<Button>();
                button.targetGraphic = image;
                button.transition = Selectable.Transition.None;
                button.navigation = new Navigation { mode = Navigation.Mode.None };
                button.onClick.AddListener(click);
                image.gameObject.SetActive(false);
                return image.rectTransform;
            }

            public void Show(RectTransform canvas, RowFit f)
            {
                Set(canvas, Prev, f.Scroll ? f.Prev : default, f.Scroll && f.First > 0);
                Set(canvas, Next, f.Scroll ? f.Next : default, f.Scroll && f.First + f.Visible < f.Cells.Length);
            }

            private static void Set(RectTransform canvas, RectTransform rt, Box b, bool enabled)
            {
                var on = !b.IsEmpty;
                if (rt.gameObject.activeSelf != on) rt.gameObject.SetActive(on);
                if (!on) return;
                Geo.Place(canvas, rt, b);
                var button = rt.GetComponent<Button>();
                if (button.interactable != enabled) button.interactable = enabled;
                var image = rt.GetComponent<Image>();
                var a = enabled ? 1f : 0.3f;
                if (!Mathf.Approximately(image.canvasRenderer.GetAlpha(), a)) image.canvasRenderer.SetAlpha(a);
            }
        }

        // ---------------------------------------------------------------- lookups

        private bool RepairShown() => _gui.m_repairButton && _gui.m_repairButton.gameObject.activeSelf && _gui.m_repairButton.interactable;

        private RectTransform TabsRoot() => _gui.m_tabCraft ? _gui.m_tabCraft.transform.parent as RectTransform : null;
        private RectTransform ListView() => _gui.m_recipeListScroll ? FindScrollRect() : null;
        private RectTransform RecipeList() => _crafting.Find("RecipeList") as RectTransform;
        private RectTransform Requirements() =>
            _gui.m_recipeRequirementList != null && _gui.m_recipeRequirementList.Length > 0 && _gui.m_recipeRequirementList[0]
                ? _gui.m_recipeRequirementList[0].transform.parent as RectTransform : null;

        private RectTransform FindScrollRect()
        {
            var sr = _gui.m_recipeListRoot ? _gui.m_recipeListRoot.GetComponentInParent<ScrollRect>(true) : null;
            return sr ? (RectTransform)sr.transform : null;
        }

        private RectTransform Filter()
        {
            var list = RecipeList();
            var f = list ? list.Find(Morgott.Core.Contracts.CraftFilter) as RectTransform : null;
            return f && f.gameObject.activeInHierarchy ? f : null;
        }

        // ---------------------------------------------------------------- classification

        private ScreenContext Context()
        {
            var ctx = new ScreenContext(ScreenId, OwnershipRegistry.Crafting);
            if (ItemBrowser.BrowserPanel.Root) ctx.Exclude(ItemBrowser.BrowserPanel.Root, "item browser (ITEMS tab): own graphics, styled at build");
            foreach (var image in _crafting.GetComponentsInChildren<Image>(true))
            {
                var t = image.transform;
                if (image.GetComponent<SkinMark>() is SkinMark m && m.Internal) continue;
                if (t == _crafting || IsUnder(t, IsVanillaBackground)) ctx.Role(image, "skip", "vanilla crafting background / frame (replaced by the panel stack)");
                else if (t.name == "TabBorder") ctx.Role(image, "skip", "vanilla tab divider (hidden)");
                else if (_gui.m_repairPanel && t == _gui.m_repairPanel || _gui.m_repairPanelSelection && t == _gui.m_repairPanelSelection) ctx.Role(image, "skip", "vanilla repair plate (hidden, round repair button)");
                else if (t.name == "Decription" && t.parent == _crafting) ctx.Role(image, "skip", "vanilla detail backdrop (replaced by the detail well)");
                else if (t.name == "requirements" && t.parent && t.parent.name == "Decription") ctx.Role(image, "skip", "vanilla requirement row backdrop (hidden)");
                else if (t.name == Morgott.Core.Contracts.ChainTree) ctx.Role(image, "craft.missing", "RecipeChains 'missing' box (MorgottTweaks; RuneSkin adds its tree scroll)");
                else if (image.GetComponent<ScrollRect>()) ctx.Role(image, "skip", "recipe scroll view hit area (drawn clear, list well behind)");
                else if (_gui.m_craftingStationLevelRoot && t == _gui.m_craftingStationLevelRoot) ctx.Role(image, "craft.badge", "station level badge (InventoryGui.m_craftingStationLevelRoot)");
                else if (_gui.m_craftingStationIcon && image == _gui.m_craftingStationIcon) ctx.Role(image, "content", "station icon (CraftingStation.m_icon)");
                // Vanilla m_craftCancelButton (craft_button_panel/Progress/CraftCancelButton, a sprite-less alpha-0 hit area
                // stretched over the bar in the prefab): moved beside the bar (ProgressCue) and plated as the craft button,
                // so its own onClick -> OnCraftCancelPressed (:2008, wired in Awake :406) stays the only cancel logic.
                else if (_gui.m_craftCancelButton && t == _gui.m_craftCancelButton.transform) ctx.Role(image, "craft.button", "craft cancel button (vanilla m_craftCancelButton beside the bar, craft button plate)");
                else if (ButtonPanel() && t == ButtonPanel()) ctx.Role(image, "skip", "craft_button_panel black plate (hidden: the black box behind the bar)");
                else if (_gui.m_craftProgressBar && t.parent == _gui.m_craftProgressBar.transform && t.name == "bkg") ctx.Role(image, "craft.progress.trough", "craft progress trough (craft_bar_trough)");
                else if (_gui.m_craftProgressBar && _gui.m_craftProgressBar.m_bar && t == _gui.m_craftProgressBar.m_bar) ctx.Role(image, "craft.progress.fill", "craft progress fill (craft_bar_fill, teal)");
                else if (_gui.m_craftButton && image == _gui.m_craftButton.targetGraphic) ctx.Role(image, "craft.button", "craft / upgrade button (button_craft_*, falls back to button_*)");
                else if (t.name == DescView && t.parent && t.parent.name == "Decription") ctx.Role(image, "skip", "description scroll view hit area (RuneSkin, clear)");
                else if (_gui.m_repairButton && image == _gui.m_repairButton.targetGraphic) ctx.Role(image, "craft.repair", "repair button (round)");
                else if (_gui.m_repairButton && t.parent == _gui.m_repairButton.transform && t.name == "Image") ctx.Role(image, "craft.repair.glyph", "repair button hammer glyph");
                else if (_gui.m_repairButtonGlow && image == _gui.m_repairButtonGlow) ctx.Role(image, "content", "repair glow (vanilla pulses it; Epic Loot finds RepairButton/Glow)");
                else if (IsTab(t, out var tabTarget)) ctx.Role(image, tabTarget ? (IsCategory(t) ? "craft.category" : "craft.tab") : t.name == "Selected" ? "skip" : "content",
                    tabTarget ? "crafting tab button (selected = interactable off: sprite disabled state)" : "tab child");
                else if (t.name == Morgott.Core.Contracts.CraftSearch && image.GetComponent<Selectable>()) ctx.Role(image, "craft.search", "CraftingFilter search field");
                else if (Row(t, out var row)) RowImage(ctx, image, row);
                else if (IsRequirementCell(t)) ctx.Role(image, CraftingMath.SocketRole(CellShown(t.gameObject)), "requirement socket (m_recipeRequirementList cell)");
                else if (_gui.m_minStationLevelIcon && t == _gui.m_minStationLevelIcon.transform.parent && t.parent == Requirements()) ctx.Role(image, "craft.socket", "required station level: its own requirement socket (level, parent of MinLevel)");
                else if (_gui.m_minStationLevelIcon && t == _gui.m_minStationLevelIcon.transform) ctx.Role(image, "content", "required station level icon (MinLevel, shows the station's icon)");
                else if (t.name == "res_icon" || t.parent && t.parent.name == "level" || t.name == "MinLevel") ctx.Role(image, "content", "requirement icon / min station level glyph");
                else if (t.name == Morgott.Core.Contracts.ChainTree) ctx.Role(image, "craft.missing", "RecipeChains 'missing' box (MorgottTweaks)");
                else if (_gui.m_recipeIcon && image == _gui.m_recipeIcon || t.name == "magicItemIconBG" || t.name == Morgott.Core.Contracts.CraftIcon) ctx.Role(image, "content", "item icon / magic background / category icon");
                else if (Leftover(image)) ctx.Role(image, "content", "vanilla crafting graphic kept (no theme role): " + (image.sprite ? image.sprite.name : "no sprite"));
            }
            foreach (var g in _crafting.GetComponentsInChildren<Graphic>(true))
                if (!(g is Image) && !(g is TMP_Text) && !(g is TMP_SubMeshUI)) ctx.Role(g, "content", g.GetType().Name + " (input caret / mod graphic, kept)");
            foreach (var text in _crafting.GetComponentsInChildren<TMP_Text>(true))
            {
                var t = text.transform;
                if (_gui.m_recipeName && text == _gui.m_recipeName) ctx.Role(text, "craft.title", "recipe title (gold, mockup)");
                else if (_gui.m_craftingStationName && text == _gui.m_craftingStationName) ctx.Role(text, "text.header", "station title (serif, no plaque)");
                else if (_gui.m_craftingStationLevel && text == _gui.m_craftingStationLevel) ctx.Role(text, "craft.level", "station level digit on the star badge (text_active)");
                else if (IsTab(t, out _)) ctx.Role(text, "craft.tab.label", "tab label");
                else if (Row(t, out _)) ctx.Role(text, CraftingMath.RowTextRole, RowTextReason);
                else if (CancelLabel() == text) ctx.Role(text, "skip", "craft cancel label: the craft label's face (ProgressCue)");
                else if (_gui.m_craftCancelButton && t.IsChildOf(_gui.m_craftCancelButton.transform)) ctx.Role(text, "skip", "craft cancel gamepad hint (vanilla, kept as is)");
                else if (_gui.m_craftProgressPanel && t.parent == _gui.m_craftProgressPanel) ctx.Role(text, "skip", "craft progress state text: craft label face + outline (ProgressCue)");
                else if (IsAmountPart(t)) ctx.Role(text, "skip", "craft amount stepper text: craft label face (BuildAmount)");
            }
            return ctx;
        }

        private const string RowTextReason = "recipe row name / quality (body sans, mockup-1)";

        // One recipe row image's role (CraftingMath.RowImageRole): the same rule for the full pass and the per-row pass.
        private void RowImage(ScreenContext ctx, Image image, Transform row)
        {
            var t = image.transform;
            var child = t.parent == row;
            var button = image.GetComponentInParent<Button>(true);
            var target = button && button.targetGraphic == image;
            var n = t.name;
            var canCraft = !child || n != "bkg" || RowCraftable(row); // m_availableRecipes scan for the strip only
            ctx.Role(image, CraftingMath.RowImageRole(n, child, target, canCraft), CraftingMath.RowImageReason(n, child, target));
        }

        private readonly List<Graphic> _rowGraphics = new List<Graphic>(64);

        private bool IsAmountPart(Transform t) =>
            _minus && t.IsChildOf(_minus.transform) || _plus && t.IsChildOf(_plus.transform) || _amountField && t.IsChildOf(_amountField.transform);

        // t is (inside) a direct child of m_crafting that passes `test`.
        private bool IsUnder(Transform t, Func<Transform, bool> test)
        {
            for (var p = t; p && p != _crafting; p = p.parent)
                if (p.parent == _crafting && test(p)) return true;
            return false;
        }

        // Leftover vanilla graphics without a theme role (progress bar back, upgrade panel parts, mod decor): kept as
        // they are, explained instead of "unknown". Never overrides component semantics (buttons, scrollbars, masks,
        // GuiBar fills) or sprite roles.
        private static bool Leftover(Image image)
        {
            var bar = image.GetComponentInParent<GuiBar>(true);
            if (image.GetComponentInParent<Scrollbar>(true) || image.GetComponent<Mask>() || image.GetComponent<RectMask2D>() || bar && bar.m_bar && bar.m_bar.gameObject == image.gameObject) return false;
            var sel = image.GetComponentInParent<Selectable>(true);
            if (sel && sel.targetGraphic == image) return false;
            var sprite = image.sprite ? image.sprite.name : null;
            return string.IsNullOrEmpty(sprite) || Classifier.BySprite(sprite, OwnershipRegistry.Crafting) == null;
        }

        // A tab button (mode tab under TabsButtons, or a CraftingFilter category tab) or one of its children.
        private bool IsTab(Transform t, out bool target)
        {
            target = false;
            var tabs = TabsRoot();
            for (var p = t; p && p != _crafting; p = p.parent)
            {
                if (p.parent && (p.parent == tabs || IsFilterRow(p.parent)) && p.GetComponent<Button>())
                {
                    target = p == t && p.GetComponent<Button>().targetGraphic && p.GetComponent<Button>().targetGraphic.transform == t;
                    return true;
                }
            }
            return false;
        }

        private static bool IsCategory(Transform t) => t.parent && IsFilterRow(t.parent);

        // CraftingFilter's category row (Tabs) or its sub-group row (Subs).
        private static bool IsFilterRow(Transform row) =>
            (row.name == "Tabs" || row.name == Morgott.Core.Contracts.CraftSubs) && row.parent && row.parent.name == Morgott.Core.Contracts.CraftFilter;

        private bool Row(Transform t, out Transform row)
        {
            row = null;
            var listRoot = _gui.m_recipeListRoot;
            var template = _gui.m_recipeElementPrefab ? _gui.m_recipeElementPrefab.transform : null;
            for (var p = t; p && p != _crafting; p = p.parent)
            {
                if (p == template || listRoot && p.parent == listRoot)
                {
                    row = p;
                    return true;
                }
            }
            return false;
        }

        // Row -> RecipeDataPair.CanCraft: a scan of m_availableRecipes per row image made every restyle pass O(rows^2)
        // (987 rows under `nocost`). CanCraft is fixed per row instance (InventoryGui.AddRecipeToList, :1385); a row the
        // map lacks (vanilla rebuilt the list) rebuilds it, at most once a frame: rows awaiting their deferred Destroy are
        // in no list (Codex review), each of them rescanning would be O(rows^2) again.
        // Stock per row, fixed per list build like vanilla's CanCraft (the chain verdict is taken at the same moment), so a
        // row never changes state between rebuilds.
        private readonly Dictionary<Transform, CraftingMath.Stock> _canCraft = new Dictionary<Transform, CraftingMath.Stock>();
        private readonly Dictionary<Recipe, bool> _chainRowCache = new Dictionary<Recipe, bool>();
        private int _canCraftFrame = -1, _canCraftFirst;
        private int _chainCacheEpoch = -1, _chainCacheStation;
        private bool _chainCacheDetached;
        private float _chainCacheAt;

        private CraftingMath.Stock RowStock(Transform row)
        {
            if (_canCraft.TryGetValue(row, out var can)) return can;
            var rows = _gui.m_availableRecipes;
            var first = rows.Count > 0 && rows[0].InterfaceElement ? rows[0].InterfaceElement.GetInstanceID() : 0;
            if (_canCraftFrame == Time.frameCount && _canCraftFirst == first) return CraftingMath.Stock.Have; // same list, already mapped
            _canCraftFrame = Time.frameCount;
            _canCraftFirst = first;
            _canCraft.Clear();
            var chain = Chain();
            if (chain != null)
            {
                var station = Station();
                var stationId = station ? station.GetInstanceID() : 0;
                var detached = station && Network() is Morgott.Core.IStationNetwork net && net.IsDetached(station);
                var now = Time.unscaledTime;
                if (_chainCacheEpoch != _stockEpoch || _chainCacheStation != stationId || _chainCacheDetached != detached || now >= _chainCacheAt)
                {
                    _chainCacheEpoch = _stockEpoch;
                    _chainCacheStation = stationId;
                    _chainCacheDetached = detached;
                    _chainCacheAt = now + 10f;
                    _chainRowCache.Clear();
                }
            }
            for (var n = 0; n < rows.Count; n++)
            {
                var r = rows[n];
                if (!r.InterfaceElement) continue;
                var viaChain = false;
                if (!r.CanCraft && r.ItemData == null && chain != null && r.Recipe)
                {
                    if (!_chainRowCache.TryGetValue(r.Recipe, out viaChain))
                        _chainRowCache[r.Recipe] = viaChain = chain.CanCraft(r.Recipe, 1);
                }
                _canCraft[r.InterfaceElement.transform] = CraftingMath.StockOf(r.CanCraft, viaChain);
            }
            return _canCraft.TryGetValue(row, out can) ? can : CraftingMath.Stock.Have;
        }

        // Bright row (craftable now or through the chain); read by the autotest harness (reflection).
        public bool RowCraftable(Transform row) => RowStock(row) != CraftingMath.Stock.Missing;

        private static Morgott.Core.IChainCraft Chain() =>
            Morgott.Core.Services.TryGet<Morgott.Core.IChainCraft>(out var chain) ? chain : null;

        // ---------------------------------------------------------------- requirement stock (cells)

        // Cell -> its requirement as the last SetupRequirement drew it (craft multiplier included, InventoryGui.cs:1760).
        private readonly Dictionary<GameObject, (string Name, int Need, int Multi, string Prefab)> _cellReq = new Dictionary<GameObject, (string, int, int, string)>();
        // Chain verdicts of the selection, recomputed when any inventory changed (player or chest: Inventory.Changed) or
        // the selection / multiplier changed; never on a timer.
        private readonly Dictionary<(string, int), bool> _chainCells = new Dictionary<(string, int), bool>();
        private readonly Dictionary<string, List<Recipe>> _producers = new Dictionary<string, List<Recipe>>();
        private List<Recipe> _known = new List<Recipe>();
        private int _stockEpoch, _cellsEpoch = -1, _cellsMulti;
        private Recipe _cellsRecipe;
        private CraftingMath.Stock _cellsTarget;

        internal struct AmountGuard
        {
            public TMP_Text Text;
            public string String;
            public float Size;
            public Color Color;
            public bool WasDirty, PrefWDirty, PrefHDirty;
        }

        public void StockChanged() => _stockEpoch++;

        internal bool SnapshotAmount(Transform cell, out AmountGuard guard)
        {
            guard = default;
            if (!IsRequirementCell(cell)) return false;
            var go = cell.gameObject;
            if (!_cellAmount.TryGetValue(go, out var text) || !text)
            {
                var amount = cell.Find("res_amount");
                if (!amount || !amount.TryGetComponent(out text)) return false;
                _cellAmount[go] = text;
            }
            guard = new AmountGuard
            {
                Text = text,
                String = text.text,
                Size = text.fontSize,
                Color = text.color,
                WasDirty = text.m_havePropertiesChanged || text.m_isLayoutDirty || !text.gameObject.activeInHierarchy,
                PrefWDirty = text.m_isPreferredWidthDirty,
                PrefHDirty = text.m_isPreferredHeightDirty,
            };
            return true;
        }

        public void Requirement(Transform cell, Piece.Requirement req, int quality, int multi, bool shown = true) =>
            Requirement(cell, req, quality, multi, shown, default);

        internal void Requirement(Transform cell, Piece.Requirement req, int quality, int multi, bool shown, AmountGuard guard)
        {
            if (!IsRequirementCell(cell)) return; // Hud build pieces draw with it too (Hud.cs)
            _cellReq[cell.gameObject] = (req.m_resItem.m_itemData.m_shared.m_name, req.GetAmount(quality) * multi, multi, req.m_resItem.gameObject.name);
            if (shown) SocketState(cell.gameObject, guard);
        }

        // Prefab id of the requirement cell `go` is (or sits in); null outside the cells. Click (ReqCellClick) and the
        // item browser's R / U hover keys (BrowserPanel.Hovered).
        public string CellPrefab(GameObject go)
        {
            for (var t = go ? go.transform : null; t; t = t.parent)
                if (_cellReq.TryGetValue(t.gameObject, out var r)) return r.Prefab;
            return null;
        }

        // (prefab, incoming tooltip text) -> composed text: SetupRequirement runs every frame and UITooltip re-shows on a
        // changed m_text, so GetTooltip runs once per material and Patcher text. Cleared when the player's max health /
        // stamina / eitr change: food tooltips print them (ItemDrop.cs:1065, "current" values).
        private readonly Dictionary<(string, string), string> _reqTips = new Dictionary<(string, string), string>();
        private int _reqTipsStamp;

        // SetupRequirement postfix after Morgott.Patcher's (its producer lines are in m_text by now): topic = the name,
        // text = the full item tooltip (food stats, ...) + those lines (vanilla wrote the name only, InventoryGui.cs:1756).
        public void RequirementTip(Transform cell, Piece.Requirement req)
        {
            if (!IsRequirementCell(cell) || !cell.TryGetComponent<UITooltip>(out var tip)) return;
            var prefab = req.m_resItem.gameObject.name;
            // Nobody rewrote it this frame (a SetupRequirement replacement that leaves the tooltip): never compose twice.
            if (_tipShown.TryGetValue(cell.gameObject, out var shown) && ReferenceEquals(shown, tip.m_text)) return;
            var player = Player.m_localPlayer;
            var stamp = player ? ((int)player.GetMaxHealth() * 31 + (int)player.GetMaxStamina()) * 31 + (int)player.GetMaxEitr() : 0;
            if (stamp != _reqTipsStamp)
            {
                _reqTipsStamp = stamp;
                _reqTips.Clear();
            }
            if (!_reqTips.TryGetValue((prefab, tip.m_text), out var text))
            {
                if (_reqTips.Count >= 256) _reqTips.Clear();
                text = _reqTips[(prefab, tip.m_text)] = CraftingMath.RequirementTip(ItemBrowser.Browser.ItemTip(prefab, 1, 1), tip.m_text);
            }
            tip.m_topic = req.m_resItem.m_itemData.m_shared.m_name;
            tip.m_text = _tipShown[cell.gameObject] = text;
        }

        private readonly Dictionary<GameObject, string> _tipShown = new Dictionary<GameObject, string>();

        public void HideTip(Transform cell)
        {
            if (IsRequirementCell(cell) && cell.TryGetComponent<UITooltip>(out var tip)) tip.m_topic = "";
        }

        // A requirement short by `shortBy`: craftable through the chain when the whole selection is (its plan makes every
        // missing input), else when a recipe listed here makes it - by hand now, or itself through a chain.
        private bool CellChain(Player player, string name, int shortBy, int multi)
        {
            var chain = Chain();
            var recipe = _gui.m_selectedRecipe.Recipe;
            if (chain == null || !recipe || _gui.m_selectedRecipe.ItemData != null) return false; // chains craft q1 only
            if (_cellsEpoch != _stockEpoch || _cellsRecipe != recipe || _cellsMulti != multi)
            {
                _cellsEpoch = _stockEpoch;
                _cellsRecipe = recipe;
                _cellsMulti = multi;
                _chainCells.Clear();
                _producers.Clear();
                _cellsTarget = CraftingMath.StockOf(player.HaveRequirements(recipe, false, 1, multi), chain.CanCraft(recipe, multi));
            }
            if (_cellsTarget == CraftingMath.Stock.Chain) return true;
            if (_chainCells.TryGetValue((name, shortBy), out var ok)) return ok;
            if (_producers.Count == 0) Producers(player);
            ok = false;
            if (_producers.TryGetValue(name, out var list))
                foreach (var r in list)
                {
                    var n = CraftingMath.CraftsFor(shortBy, r.m_amount);
                    if (ok = player.HaveRequirements(r, false, 1, n) || chain.CanCraft(r, n)) break;
                }
            return _chainCells[(name, shortBy)] = ok;
        }

        // Recipes craftable here: vanilla's list source (UpdateCraftingPanel :1138) at this station (:2697), no upgrader.
        private void Producers(Player player)
        {
            var station = player.GetCurrentCraftingStation();
            if (station && station.m_upgrader) return;
            _known.Clear();
            player.GetAvailableRecipes(ref _known);
            foreach (var r in _known)
            {
                if (!r || !r.m_item || r.m_noCraftOnlyUpgrade || !player.RequiredCraftingStation(r, 1, true)) continue;
                var itemName = r.m_item.m_itemData.m_shared.m_name;
                if (!_producers.TryGetValue(itemName, out var list)) _producers[itemName] = list = new List<Recipe>();
                list.Add(r);
            }
        }

        private bool IsRequirementCell(Transform t)
        {
            var list = _gui.m_recipeRequirementList;
            if (list == null) return false;
            foreach (var go in list)
                if (go && go.transform == t) return true;
            return false;
        }

        private CraftingMath.Stock CellShown(GameObject cell) => _cellShown.TryGetValue(cell, out var m) ? m : CraftingMath.Stock.Have;

        // ---------------------------------------------------------------- requirement cells (no vanilla paging)

        // SetupRequirementList prefix: at least as many cells as the recipe has resources, so vanilla's paging
        // (InventoryGui.cs:1665-1668: num3 = ceil(count / cells)) is always one page. Cells are clones of the first
        // (same children names: ValheimPlus' SetupRequirement prefix and vanilla Find res_icon / res_name / res_amount).
        public void EnsureRequirementCells(int needed)
        {
            var list = _gui.m_recipeRequirementList;
            if (list == null || list.Length == 0 || !list[0] || list.Length >= needed) return;
            var grown = new GameObject[needed];
            Array.Copy(list, grown, list.Length);
            var source = list[list.Length - 1] ? list[list.Length - 1] : list[0];
            for (var i = list.Length; i < needed; i++)
            {
                var clone = Instantiate(source, source.transform.parent, false);
                clone.name = "res_bkg (" + i + ")";
                clone.transform.SetSiblingIndex(grown[i - 1].transform.GetSiblingIndex() + 1);
                InventoryGui.HideRequirement(clone.transform);
                grown[i] = clone;
            }
            _gui.m_recipeRequirementList = grown;
            ScreenRegistry.Restyle(_crafting);
        }

        // ---------------------------------------------------------------- per frame

        // InventoryGui.Update postfix: state only; geometry in LateUpdate.
        public void Frame()
        {
            if (!InventoryGui.IsVisible() || !_crafting.gameObject.activeInHierarchy)
            {
                // Closed: the host stays active, fades out with the screen and is parked with it (InventorySkin.Park gates
                // RuneSkinInventory, its parent). Deactivating it here dropped the crafting frame the frame Hide ran (before
                // the 0.15 s fade) and re-enabled its graphics in the next open frame (Apply). Only a crafting panel that
                // left the hierarchy takes its frame with it.
                if (_host && _host.gameObject.activeSelf && !_crafting.gameObject.activeInHierarchy) _host.gameObject.SetActive(false);
                _wasFullWindow = false;
                _applyDirty = true;
                return;
            }
            if (FullWindow.Any)
            {
                _wasFullWindow = true;
                return;
            }
            if (_wasFullWindow)
            {
                _wasFullWindow = false;
                _layout = null;
                _applyDirty = true;
            }
            _frameReady = true;
        }

        private void LateUpdate()
        {
            if (!_frameReady) return;
            _frameReady = false;
            var inv = InventorySkin.Instance;
            if (!inv || !_canvas || !InventoryGui.IsVisible()) return;
            // The docked crafting column (follows the inventory block) plus the window's own offset (its RuneWindowHeader).
            var box = inv.CraftingBox;
            if (box.IsEmpty) return;
            box = Restyle.WindowMove.Place(Restyle.WindowMove.Crafting, box, _canvas);
            Collect();
            ReadTokens();
            var i = _in;
            i.Panel = box;
            i.Scale = inv.SkinScaleValue;
            i.CapInset = CapInset();
            i.WindowHeaderH = Restyle.WindowHeaderMath.HeaderHeight(ThemeTokens.GetFloat("size.win.header", 40f), inv.SkinScaleValue);
            var hash = Hash(i);
            if (_layout == null || hash != _hash)
            {
                _hash = hash;
                _layout = CraftingMath.Compute(i, _t);
                _tabOffset = _layout.Tabs.First;
                _catOffset = _layout.Categories.First;
                _subOffset = _layout.SubCategories.First;
                _applyDirty = true;
            }
            var browserUp = ItemBrowser.BrowserPanel.Up;
            var progress = _gui.m_craftProgressPanel && _gui.m_craftProgressPanel.gameObject.activeSelf;
            if (!browserUp && AmountShown()) MaxAmount();
            var key = ApplyKey(hash, browserUp, progress);
            if (_applyDirty || key != _applyKey)
            {
                _applyDirty = false;
                _applyKey = key;
                Apply(_layout, box);
                return;
            }
            // Pin over vanilla's Animator without re-running header / controls / detail placement.
            if (!_host.gameObject.activeSelf) _host.gameObject.SetActive(true);
            Geo.Place(_canvas, _host, box);
            Geo.SetScale(_crafting, 1f);
            Geo.Place(_canvas, _crafting, box);
            if (browserUp) PlaceBrowser(_layout);
            else
            {
                if (RowDataDue()) RowViews(_gui.m_availableRecipes, false);
                if (_chain && _chain.gameObject.activeInHierarchy) Chain(_layout);
            }
        }

        private int ApplyKey(int hash, bool browserUp, bool progress)
        {
            var sel = _gui.m_selectedRecipe;
            var rows = _gui.m_availableRecipes;
            var station = Station();
            var net = Network();
            var level = _gui.m_craftingStationLevelRoot;
            var rl = RecipeList();
            var dr = _crafting.Find("Decription");
            var desc = _gui.m_recipeDecription;
            var queueKey = 0;
            if (progress || _queue.Running)
                unchecked { queueKey = (((_queue.Running ? 1 : 0) + (_gui.m_multiCrafting ? 2 : 0)) * 31 + _queue.Done) * 31 + _queue.Total * 13 + _gui.m_multiCraftAmount; }
            var state = new CraftingMath.ApplyState
            {
                LayoutHash = hash,
                WindowMoveRevision = Restyle.WindowMove.Revision,
                RecipeId = sel.Recipe ? sel.Recipe.GetInstanceID() : 0,
                ItemKey = sel.ItemData != null ? sel.ItemData.GetHashCode() ^ (sel.ItemData.m_quality * 17) : 0,
                Max = _max,
                Want = _want,
                Flags = (progress ? 1 : 0) + (browserUp ? 2 : 0) + (_gui.InCraftTab() ? 4 : 0) +
                    (_rowsRebuilt ? 8 : 0) + (_amountField && _amountField.isFocused ? 16 : 0) +
                    (_gui.m_variantButton && _gui.m_variantButton.gameObject.activeSelf ? 32 : 0) +
                    (_gui.m_craftButton && _gui.m_craftButton.interactable ? 64 : 0),
                QueueKey = queueKey,
                TabSelMask = _tabSelMask,
                RowCount = rows.Count,
                FirstRowId = rows.Count > 0 && rows[0].InterfaceElement ? rows[0].InterfaceElement.GetInstanceID() : 0,
                StationId = station ? station.GetInstanceID() : 0,
                StationDetached = station && net != null && net.IsDetached(station) ? 1 : 0,
                LevelShown = level && level.gameObject.activeInHierarchy ? 1 : 0,
                LevelTextHash = _gui.m_craftingStationLevel && !string.IsNullOrEmpty(_gui.m_craftingStationLevel.text)
                    ? StringComparer.Ordinal.GetHashCode(_gui.m_craftingStationLevel.text) : 0,
                ViewKey = View() is Morgott.Core.ICraftingAvailability view
                    ? (int)view.Sort | ((int)view.Show << 4) | (view.Descending ? 64 : 0) | (view.NewOnly ? 128 : 0) | (view.ControlsShown ? 256 : 0) : 0,
                PanelsMask = (rl && rl.gameObject.activeSelf ? 1 : 0) + (dr && dr.gameObject.activeSelf ? 2 : 0),
                DescChanged = desc && !ReferenceEquals(desc.text, _descText),
                LanguageHash = StringComparer.Ordinal.GetHashCode(Words.Language ?? ""),
                ThemeRevision = ThemeTokens.Revision,
            };
            return CraftingMath.ApplyKey(in state);
        }

        private void Collect()
        {
            _tabs.Clear();
            var selMask = 0;
            var bit = 1;
            var tabs = TabsRoot();
            // Index loops: foreach over a Transform allocates an enumerator per call (per frame here).
            if (tabs)
                for (var n = 0; n < tabs.childCount; n++)
                {
                    var c = tabs.GetChild(n);
                    if (c.gameObject.activeSelf && c.TryGetComponent<Button>(out var b))
                    {
                        _tabs.Add((RectTransform)c);
                        if (!b.interactable) selMask |= bit;
                        bit <<= 1;
                    }
                }
            _cats.Clear();
            var filter = Filter();
            var catRoot = filter ? filter.Find("Tabs") : null;
            if (catRoot)
                for (var n = 0; n < catRoot.childCount; n++)
                {
                    var c = catRoot.GetChild(n);
                    if (c.gameObject.activeSelf && c.TryGetComponent<Button>(out var b))
                    {
                        _cats.Add((RectTransform)c);
                        if (!b.interactable) selMask |= bit;
                        bit <<= 1;
                    }
                }
            _subs.Clear();
            var subRoot = filter ? filter.Find(Morgott.Core.Contracts.CraftSubs) : null;
            if (subRoot && subRoot.gameObject.activeSelf)
                for (var n = 0; n < subRoot.childCount; n++)
                {
                    var c = subRoot.GetChild(n);
                    if (c.gameObject.activeSelf && c.TryGetComponent<Button>(out var b))
                    {
                        _subs.Add((RectTransform)c);
                        if (!b.interactable) selMask |= bit;
                        bit <<= 1;
                    }
                }
            _tabSelMask = selMask;
            _reqActive.Clear();
            var list = _gui.m_recipeRequirementList;
            if (list != null)
                for (var n = 0; n < list.Length; n++)
                {
                    var icon = list[n] ? list[n].transform.Find("res_icon") : null;
                    if (icon && icon.gameObject.activeSelf) _reqActive.Add(n);
                }
            var i = _in;
            i.Tabs = _tabs.Count;
            i.Categories = _cats.Count;
            i.SubCategories = _subs.Count;
            i.Search = filter && filter.Find(Morgott.Core.Contracts.CraftSearchPath);
            i.Requirements = _reqActive.Count + (_gui.m_minStationLevelIcon && _gui.m_minStationLevelIcon.gameObject.activeSelf ? 1 : 0);
            // Round repair button only while something can be repaired (vanilla UpdateRepair: interactable); otherwise
            // the craft button takes the whole row (mockup-1: no empty socket beside it).
            i.Repair = RepairShown();
            i.CraftType = _gui.m_itemCraftType && _gui.m_itemCraftType.gameObject.activeSelf;
            i.Quality = _gui.m_qualityPanel && _gui.m_qualityPanel.gameObject.activeSelf;
            i.Network = CanToggleNetwork(Network(), Station());
            i.Controls = i.Search && View() is Morgott.Core.ICraftingAvailability view && view.ControlsShown;
            i.StatLines = StatLines();
            i.ChainH = ChainNeed();
            i.TabOffset = _tabOffset;
            i.CategoryOffset = _catOffset;
            i.SubCategoryOffset = _subOffset;
        }

        private static int Hash(CraftingInput i)
        {
            unchecked
            {
                var h = i.Panel.X.GetHashCode() * 31 + i.Panel.Y.GetHashCode();
                h = h * 31 + i.Panel.W.GetHashCode();
                h = h * 31 + i.Panel.H.GetHashCode();
                h = h * 31 + i.Scale.GetHashCode();
                h = h * 31 + i.CapInset.GetHashCode();
                h = h * 31 + i.WindowHeaderH.GetHashCode();
                h = h * 31 + i.Tabs;
                h = h * 31 + i.Categories * 7 + i.Requirements * 101;
                h = h * 31 + (i.Search ? 1 : 0) + (i.Repair ? 2 : 0) + (i.CraftType ? 4 : 0) + (i.Quality ? 8 : 0) + (i.Network ? 16 : 0) + (i.Controls ? 32 : 0);
                h = h * 31 + i.StatLines;
                h = h * 31 + (int)i.ChainH;
                h = h * 31 + i.TabOffset * 13 + i.CategoryOffset;
                h = h * 31 + i.SubCategories * 17 + i.SubCategoryOffset;
                h = h * 31 + ThemeTokens.Revision;
                return h;
            }
        }

        private float CapInset() => PanelDecor.KeepOut(_host, _canvas);

        private int _tokensRevision = -1;

        // Theme sizes change only with the theme (runeskin_reload / watcher): read once per revision, not per frame.
        private void ReadTokens()
        {
            if (_tokensRevision == ThemeTokens.Revision) return;
            _tokensRevision = ThemeTokens.Revision;
            float F(string token, float fallback) => ThemeTokens.GetFloat(token, fallback);
            var t = _t;
            t.Pad = F("size.craft.pad", t.Pad); t.Gap = F("size.craft.gap", t.Gap); t.HeaderH = F("size.craft.header", t.HeaderH);
            t.TabH = F("size.craft.tab.h", t.TabH); t.TabW = F("size.craft.tab.w", t.TabW); t.TabMinW = F("size.craft.tab.min", t.TabMinW);
            t.NetworkH = F("size.craft.network", t.NetworkH);
            t.ArrowW = F("size.craft.arrow", t.ArrowW); t.CategoryH = F("size.craft.category", t.CategoryH); t.SubCategoryH = F("size.craft.subcategory", t.SubCategoryH); t.SearchH = F("size.craft.search", t.SearchH); t.ControlsH = F("size.craft.controls", t.ControlsH);
            t.ListShare = F("share.craft.list", t.ListShare); t.ListMinW = F("size.craft.list.min", t.ListMinW); t.RowH = F("size.craft.row", t.RowH); t.ScrollbarW = F("size.craft.scrollbar", t.ScrollbarW);
            t.TitleH = F("size.craft.title", t.TitleH); t.CraftTypeH = F("size.craft.crafttype", t.CraftTypeH); t.IconH = F("size.craft.icon", t.IconH);
            t.QualityH = F("size.craft.quality", t.QualityH); t.DescriptionMinH = F("size.craft.description.min", t.DescriptionMinH);
            t.ReqW = F("size.craft.req.w", t.ReqW); t.ReqH = F("size.craft.req.h", t.ReqH); t.ReqMinW = F("size.craft.req.min", t.ReqMinW);
            t.ReqMaxRows = F("size.craft.req.rows", t.ReqMaxRows); t.ButtonH = F("size.craft.button", t.ButtonH); t.StatRowH = F("size.craft.stat.row", t.StatRowH); t.WellPad = F("size.craft.well.pad", t.WellPad);
        }

        // ---------------------------------------------------------------- placement

        private void Apply(CraftingLayout o, Box box)
        {
            if (!_host.gameObject.activeSelf) _host.gameObject.SetActive(true);
            Geo.Place(_canvas, _host, box);
            Geo.SetScale(_crafting, 1f); // M2 fitted the vanilla panel by scale; the column now has its own layout
            Geo.Place(_canvas, _crafting, box);

            Header(o);
            Tabs(o);
            if (!ItemBrowser.BrowserPanel.Up)
            {
                NetworkRow(o);
                Categories(o);
                Controls(o);
                List(o);
                Detail(o);
                Buttons(o);
            }
            else
            {
                // Skip laying out hidden crafting controls / list / detail while the item browser covers the body;
                // ensure any own overlay controls are hidden on the transition frame.
                if (_ctl && _ctl.gameObject.activeSelf) { GamepadGroup(false); _ctl.gameObject.SetActive(false); }
                _catArrows.Show(_canvas, NoRow);
                _subArrows.Show(_canvas, NoRow);
            }
            // Our ITEMS tab hides Crafting/RecipeList and Crafting/Decription while it is up (BrowserPanel.SetBody): the
            // wells behind them follow, so neither well nor their column seam shows under the browser.
            var recipeList = RecipeList();
            var detailRoot = _crafting.Find("Decription");
            WellShown(_listWell, !recipeList || recipeList.gameObject.activeSelf);
            WellShown(_detailWell, !detailRoot || detailRoot.gameObject.activeSelf);
            // The browser sits on the window glass, no well (mockups 2026-11-04 04/05).
            if (ItemBrowser.BrowserPanel.Up) PlaceBrowser(o);
        }

        private void PlaceBrowser(CraftingLayout o)
        {
            var top = o.Search.IsEmpty ? o.List.Y : o.Search.Y;
            var area = new Box(o.List.X, top, o.Detail.Right - o.List.X, o.ButtonRow.Bottom - top);
            // Mockup A: the browser spans ~6 % more than the craft columns (into the frame margin), ~8 px inner margin.
            var pad = area.W * 0.015f;
            area = new Box(area.X - area.W * 0.03f, area.Y, area.W * 1.06f, area.H);
            ItemBrowser.BrowserPanel.Instance.Place(_canvas, new Box(area.X + pad, area.Y + pad, area.W - 2f * pad, area.H - 2f * pad));
        }

        private static void WellShown(Image well, bool on)
        {
            if (!well) return;
            var want = on && well.GetComponent<SkinMark>() is SkinMark m && m.Outcome == Outcome.Styled;
            if (well.enabled != want) well.enabled = want;
        }


        // The window's one header (RuneWindowHeader: drag / double-click reset, position persisted): station icon in the
        // icon slot, the station name centred (rune face, mirrored from m_craftingStationName), the level star in the aux
        // slot - the same band, plate and title as every other window.
        // Closed, behind the spawn's loading screen (InventorySkin.PrewarmHeaders): the header built by the same idempotent
        // Ensure Header calls each open frame, so the first open only fills and places it.
        public void PrewarmHeader()
        {
            if (_crafting) Restyle.RuneWindowHeader.Ensure(_crafting, Restyle.WindowMove.Crafting);
        }

        private void Header(CraftingLayout o)
        {
            var header = Restyle.RuneWindowHeader.Ensure(_crafting, Restyle.WindowMove.Crafting);
            if (!header) return;
            header.Frame = PanelDecor.Of(_host);
            if (_gui.m_craftingStationName) header.Adopt(_gui.m_craftingStationName, "$ui_win_crafting");
            else header.Fallback("$ui_win_crafting").Text("$ui_win_crafting");
            var icon = _gui.m_craftingStationIcon && _gui.m_craftingStationIcon.gameObject.activeInHierarchy && _gui.m_craftingStationIcon.sprite ? _gui.m_craftingStationIcon : null;
            var level = _gui.m_craftingStationLevelRoot;
            var levelOn = level && level.gameObject.activeInHierarchy;
            // Star at least big enough for a readable digit (floor.text.number.px on screen): the shared header's aux slot
            // alone (0.8 x size.win.header) left a ~8 px digit box at 720p, shorter than one line at the auto-size floor,
            // and TMP's Ellipsis overflow dropped the only line - the star showed no level.
            var floor = ThemeTokens.GetFloat("floor.text.number.px", 14f) / Mathf.Max(0.01f, _rootCanvas ? _rootCanvas.scaleFactor : 1f);
            header.Place(_canvas, o.Header, icon, levelOn ? CraftingMath.LevelSide(o.Header.H * Restyle.WindowHeaderMath.IconShare, floor) : 0f);
            if (icon) icon.preserveAspect = true;
            if (levelOn)
            {
                var b = CraftingMath.LevelBadge(header.AuxBox, floor, out var size);
                Geo.Place(_canvas, level, b);
                if (_gui.m_craftingStationLevel) LevelDigit(_gui.m_craftingStationLevel, b, size);
            }
        }

        // Digit centred on the star (its round recess: centre (76,75) of 150x144 = the middle), a fixed size that never
        // auto-shrinks and an overflow mode that never drops the line (vanilla sets only the text, InventoryGui.cs:1480).
        private void LevelDigit(TMP_Text digit, Box star, float size)
        {
            Geo.Place(_canvas, digit.rectTransform, star);
            if (digit.alignment != TextAlignmentOptions.Center) digit.alignment = TextAlignmentOptions.Center;
            if (digit.textWrappingMode != TextWrappingModes.NoWrap) digit.textWrappingMode = TextWrappingModes.NoWrap;
            if (digit.overflowMode != TextOverflowModes.Overflow) digit.overflowMode = TextOverflowModes.Overflow;
            if (digit.enableAutoSizing) digit.enableAutoSizing = false;
            if (Mathf.Abs(digit.fontSize - size) > 0.1f) digit.fontSize = size;
        }
        private void Tabs(CraftingLayout o)
        {
            var root = TabsRoot();
            if (root) Geo.Place(_canvas, root, o.TabRow.IsEmpty ? new Box(o.Content.X, o.Content.Y, o.Content.W, 1f) : o.TabRow);
            var size = ThemeTokens.GetFloat("size.craft.font.tab", 18f) * _in.Scale;
            for (var n = 0; n < _tabs.Count; n++)
            {
                var tab = _tabs[n];
                var cell = n < o.Tabs.Cells.Length ? o.Tabs.Cells[n] : default;
                if (!Visible(tab, cell)) continue;
                Geo.Place(_canvas, tab, cell);
                foreach (var c in Children.Of(tab))
                {
                    if (NameCache.Of(c) == "Text" && c is RectTransform tr && c.TryGetComponent<TMP_Text>(out var label))
                    {
                        Geo.Place(_canvas, tr, cell);
                        Label(label, TextAlignmentOptions.Center, size, upper: true);
                    }
                    else if (NameCache.Of(c) == "Selected" && c.TryGetComponent<Image>(out var sel) && sel.enabled) sel.enabled = false;
                }
            }
            _tabArrows.Show(_canvas, o.Tabs);
        }

        // ---------------------------------------------------------------- station network checkbox

        // "In the station network" row under the mode tabs (approved mockup bench-net-toggle, 2026-11-16): checked = this
        // station shares chests / chains with the stations whose zones overlap it (Core IStationNetwork, owner Morgott.Patcher).
        private RectTransform _net;
        private Image _netBox, _netCheck;
        private TMP_Text _netLabel;

        private static Morgott.Core.IStationNetwork Network() =>
            Morgott.Core.Services.TryGet<Morgott.Core.IStationNetwork>(out var n) ? n : null;

        private static CraftingStation Station() => Player.m_localPlayer ? Player.m_localPlayer.GetCurrentCraftingStation() : null;

        private static bool CanToggleNetwork(Morgott.Core.IStationNetwork net, CraftingStation station) =>
            CraftingMath.ShowNetworkToggle(net != null, station, net is Morgott.Core.IStationZoneInfo z && station ? z.IsZone(station) : (bool?)null);

        private void BuildNetwork()
        {
            _net = (RectTransform)new GameObject(Prefix + "Network", typeof(RectTransform)).transform;
            _net.SetParent(_crafting, false);
            _netBox = new GameObject("Box", typeof(RectTransform)).AddComponent<Image>();
            _netBox.rectTransform.SetParent(_net, false);
            var box = DollCell.Mark(_netBox, "toggle.box", "station network checkbox box");
            box.Outcome = Restyler.Apply(_netBox, box, ThemeTokens.Role(box.Role)) ? Outcome.Styled : Outcome.Degraded;
            _netBox.raycastTarget = true;
            _netCheck = new GameObject("Check", typeof(RectTransform)).AddComponent<Image>();
            _netCheck.rectTransform.SetParent(_netBox.rectTransform, false);
            Stretch(_netCheck.rectTransform);
            _netCheck.raycastTarget = false;
            var check = DollCell.Mark(_netCheck, "craft.network.check", "station network check mark (gold)");
            check.Outcome = Restyler.Apply(_netCheck, check, ThemeTokens.Role(check.Role)) ? Outcome.Styled : Outcome.Degraded;
            _netLabel = NewText("Label", _net, "$ui_craft_network", "text.body");
            OwnFit.Claim(_netLabel); // NetworkRow places and sizes it; keep TextInset off (detached station hides _netCheck so TextInset.Row wrote negative margin.x)
            _netLabel.raycastTarget = true; // the whole row toggles
            var button = _net.gameObject.AddComponent<Button>();
            button.targetGraphic = _netBox;
            button.transition = Selectable.Transition.None;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() =>
            {
                var station = Station();
                var net = Network();
                if (CanToggleNetwork(net, station) && net.SetDetached(station, !net.IsDetached(station))) StockChanged();
            });
            var tip = _net.gameObject.AddComponent<UITooltip>();
            var list = _gui.m_recipeRequirementList;
            tip.m_tooltipPrefab = list != null && list.Length > 0 && list[0] && list[0].TryGetComponent<UITooltip>(out var reqTip) ? reqTip.m_tooltipPrefab : null;
            tip.m_topic = "$ui_craft_network_tip_title";
            tip.m_text = "$ui_craft_network_tip";
        }

        private void NetworkRow(CraftingLayout o)
        {
            if (o.NetworkRow.IsEmpty)
            {
                if (_net && _net.gameObject.activeSelf) _net.gameObject.SetActive(false);
                return;
            }
            if (!_net) BuildNetwork();
            if (!_net.gameObject.activeSelf) _net.gameObject.SetActive(true);
            var row = o.NetworkRow;
            var side = row.H;
            Geo.Place(_canvas, _net, row);
            Geo.Place(_canvas, _netBox.rectTransform, new Box(row.X, row.Y, side, side));
            var gap = side * 0.4f;
            Geo.Place(_canvas, _netLabel.rectTransform, new Box(row.X + side + gap, row.Y, Mathf.Max(0f, row.W - side - gap), side));
            var text = Words.Get("$ui_craft_network");
            if (_netLabel.text != text) _netLabel.text = text;
            Label(_netLabel, TextAlignmentOptions.Left, ThemeTokens.GetFloat("size.craft.font.tab", 18f) * _in.Scale);
            var station = Station();
            var on = station && Network() is Morgott.Core.IStationNetwork n && !n.IsDetached(station);
            if (_netCheck.enabled == on) return;
            _netCheck.enabled = on;
            StockChanged(); // other stations' chests joined / left: chain verdicts of the cells are stale (also a remote toggle)
        }

        private static readonly RowFit NoRow = new RowFit(); // read only: no row, no arrows

        private void Categories(CraftingLayout o)
        {
            var filter = Filter();
            if (!filter)
            {
                _catArrows.Show(_canvas, NoRow);
                _subArrows.Show(_canvas, NoRow);
                return;
            }
            var tabsRoot = filter.Find("Tabs") as RectTransform;
            if (tabsRoot && !o.CategoryRow.IsEmpty) Geo.Place(_canvas, tabsRoot, o.CategoryRow);
            FilterTabs(_cats, o.Categories, _catArrows);
            // Sub-group row (MT_CraftSub_<group>: skill / slot / ammo icon from CraftingFilter, "All" gets the kit glyph).
            var subRoot = filter.Find(Morgott.Core.Contracts.CraftSubs) as RectTransform;
            if (subRoot && !o.SubCategoryRow.IsEmpty) Geo.Place(_canvas, subRoot, o.SubCategoryRow);
            FilterTabs(_subs, o.SubCategories, _subArrows);
            SearchField(o, filter.Find("Search") as RectTransform);
        }

        // One CraftingFilter tab row: square cells, kit glyph or the filter's own icon / label, scroll arrows.
        private void FilterTabs(List<RectTransform> tabs, RowFit fit, RowArrows arrows)
        {
            for (var n = 0; n < tabs.Count; n++)
            {
                var tab = tabs[n];
                var cell = n < fit.Cells.Length ? fit.Cells[n] : default;
                if (!Visible(tab, cell)) continue;
                Geo.Place(_canvas, tab, cell);
                var inner = CraftingMath.Inset(cell, cell.W * 0.19f, cell.H * 0.19f);
                var glyph = CategoryGlyph(tab, inner);
                foreach (var c in Children.Of(tab))
                {
                    if (!(c is RectTransform rt)) continue;
                    if (glyph && (NameCache.Of(c) == Morgott.Core.Contracts.CraftIcon || NameCache.Of(c) == "Text"))
                    {
                        // The kit glyph replaces CraftingFilter's item icon / "All" text (mockup: one glyph family).
                        if (c.TryGetComponent<Graphic>(out var g) && g.enabled) g.enabled = false;
                        continue;
                    }
                    if (NameCache.Of(c) == Morgott.Core.Contracts.CraftIcon) Geo.Place(_canvas, rt, inner);
                    else if (NameCache.Of(c) == "Text" && c.TryGetComponent<TMP_Text>(out var label))
                    {
                        Geo.Place(_canvas, rt, cell);
                        if (label.margin != Vector4.zero) label.margin = Vector4.zero;
                        Label(label, TextAlignmentOptions.Center, cell.H * 0.36f);
                    }
                    else if (NameCache.Of(c) == "Selected" && c.TryGetComponent<Image>(out var sel) && sel.enabled) sel.enabled = false;
                }
            }
            arrows.Show(_canvas, fit);
        }

        private void SearchField(CraftingLayout o, RectTransform search)
        {
            var field = search ? search.Find(Morgott.Core.Contracts.CraftSearch) as RectTransform : null;
            if (search && !o.Search.IsEmpty) Geo.Place(_canvas, search, o.Search);
            if (field && !o.Search.IsEmpty)
            {
                Geo.Place(_canvas, field, o.Search);
                // Text area starts right of the magnifier recess (field_search: text from x 100 of 184 at height 76).
                SearchGlyph(field, new Box(o.Search.X + o.Search.H * 0.22f, o.Search.Y + o.Search.H * 0.2f, o.Search.H * 0.6f, o.Search.H * 0.6f));
                var area = field.Find("Text Area") as RectTransform;
                if (area) Geo.Place(_canvas, area, new Box(o.Search.X + o.Search.H * 1.25f, o.Search.Y + 4f, Mathf.Max(1f, o.Search.W - o.Search.H * 1.25f - 8f), Mathf.Max(1f, o.Search.H - 8f)));
            }
        }

        private Image _searchGlyph;

        // Magnifier in the search field's left recess (field_search + glyph_search), own image under the field.
        private void SearchGlyph(RectTransform field, Box b)
        {
            if (!_searchGlyph)
            {
                _searchGlyph = new GameObject(Prefix + "SearchGlyph", typeof(RectTransform)).AddComponent<Image>();
                _searchGlyph.rectTransform.SetParent(field, false);
                _searchGlyph.raycastTarget = false;
                var mark = DollCell.Mark(_searchGlyph, "craft.glyph.search", "search field magnifier");
                mark.Outcome = Restyler.Apply(_searchGlyph, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
                _searchGlyph.enabled = mark.Outcome == Outcome.Styled;
            }
            Geo.Place(_canvas, _searchGlyph.rectTransform, b);
        }

        // CraftingFilter category (MT_CraftTab_<Category>) -> kit glyph glyph_cat_*; categories without a kit glyph keep
        // CraftingFilter's item icon. Tint: selected (vanilla-style interactable off) text_active, else text_body.
        private static readonly Dictionary<string, string> CategoryGlyphs = new Dictionary<string, string>
        {
            ["All"] = "all",
            ["Tools"] = "tools",
            ["Ammo"] = "ammo",
            ["Melee"] = "weapons",
            ["Ranged"] = "ranged",
            ["Magic"] = "magic",
            ["Armor"] = "armor",
            ["Accessories"] = "utility",
            ["Food"] = "food",
            ["Meads"] = "meads",
            ["Materials"] = "materials",
        };

        private readonly Dictionary<RectTransform, string> _catKeys = new Dictionary<RectTransform, string>();

        private Image CategoryGlyph(RectTransform tab, Box inner)
        {
            // Glyph role suffix per tab object, cached (name + Substring allocated two strings per tab per frame; CraftingFilter
            // keeps one tab object per group, never renamed). Categories: CategoryGlyphs. Sub groups: "All" = the category
            // glyph, MT_CraftSub_<Group> = glyph_sub_<group> when the theme has it (vanilla kinds); others (modded skills)
            // keep CraftingFilter's skill / item icon.
            if (!_catKeys.TryGetValue(tab, out var key))
            {
                var tabName = NameCache.Of(tab);
                if (tabName.StartsWith(Morgott.Core.Contracts.CraftTabPrefix, StringComparison.Ordinal))
                    key = CategoryGlyphs.TryGetValue(tabName.Substring(Morgott.Core.Contracts.CraftTabPrefix.Length), out var k) ? "cat." + k : null;
                else if (tabName.StartsWith(Morgott.Core.Contracts.CraftSubPrefix, StringComparison.Ordinal))
                {
                    var group = tabName.Substring(Morgott.Core.Contracts.CraftSubPrefix.Length);
                    key = group == "All" ? "cat.all" : "sub." + group.ToLowerInvariant();
                    if (ThemeTokens.Role("craft.glyph." + key) == null) key = null;
                }
                _catKeys[tab] = key;
            }
            if (key == null) return null;
            var t = tab.Find(Prefix + "Glyph");
            Image image;
            if (!t)
            {
                image = new GameObject(Prefix + "Glyph", typeof(RectTransform)).AddComponent<Image>();
                image.rectTransform.SetParent(tab, false);
                image.raycastTarget = false;
                var mark = DollCell.Mark(image, "craft.glyph." + key, "CraftingFilter category / sub-group glyph");
                mark.Outcome = Restyler.Apply(image, mark, ThemeTokens.Role(mark.Role)) ? Outcome.Styled : Outcome.Degraded;
                image.enabled = mark.Outcome == Outcome.Styled;
            }
            else image = t.GetComponent<Image>();
            if (!image.enabled) return null;
            Geo.Place(_canvas, image.rectTransform, inner);
            var button = tab.GetComponent<Button>();
            var want = ThemeTokens.GetColor(button && !button.interactable ? "color.text.active" : "color.text.body", Color.white);
            if (image.color != want) image.color = want;
            return image;
        }

        // Shown cells at scale 1; scrolled-out cells collapse to scale 0 (stay active: mods keep their references).
        private static bool Visible(RectTransform rt, Box cell)
        {
            var on = !cell.IsEmpty;
            Geo.SetScale(rt, on ? 1f : 0f);
            return on;
        }

        private void List(CraftingLayout o)
        {
            var list = RecipeList();
            if (!list) return;
            Geo.Place(_canvas, list, o.List);
            Geo.Place(_canvas, _listWell.rectTransform, o.List);
            var view = ListView();
            if (view) Geo.Place(_canvas, view, o.ListView);
            if (_gui.m_recipeListScroll) Geo.Place(_canvas, (RectTransform)_gui.m_recipeListScroll.transform, o.ListScrollbar);
            Rows(o);
        }

        // Recipe rows: pitch = size.craft.row via the field AddRecipeToList lays rows out with (m_recipeListSpace,
        // InventoryGui.cs:1341); the template carries the row geometry so every new row inherits it; existing rows are
        // moved once when the pitch or the row set changes; the scroll content keeps at least the view height
        // (m_recipeListBaseSize, :1212) so a short list never scrolls.
        private void Rows(CraftingLayout o)
        {
            var pitch = o.RowPitch;
            var rows = _gui.m_availableRecipes;
            var first = rows.Count > 0 && rows[0].InterfaceElement ? rows[0].InterfaceElement.GetInstanceID() : 0;
            var rebuilt = _rowsRebuilt || rows.Count != _rowCount || first != _rowFirst;
            var changed = rebuilt || !Mathf.Approximately(pitch, _rowPitch) || _rowsTheme != ThemeTokens.Revision;
            if (!changed)
            {
                if (RowDataDue()) RowViews(rows, false); // counts / NEW / selection changed without a list rebuild
                return;
            }
            _rowsRebuilt = false;
            _rowPitch = pitch;
            _rowCount = rows.Count;
            _rowFirst = first;
            _rowsTheme = ThemeTokens.Revision;
            _gui.m_recipeListSpace = pitch;
            var view = ListView();
            if (view) _gui.m_recipeListBaseSize = view.rect.height;
            if (_gui.m_recipeElementPrefab) StyleRow((RectTransform)_gui.m_recipeElementPrefab.transform, pitch, false);
            var subs = View() is Morgott.Core.ICraftingAvailability craftView && craftView.ControlsShown;
            for (var n = 0; n < rows.Count; n++)
            {
                var e = rows[n].InterfaceElement;
                if (!e) continue;
                var rt = (RectTransform)e.transform;
                StyleRow(rt, pitch, SubLine(rows[n], subs));
                rt.anchoredPosition = new Vector2(0f, -n * pitch);
            }
            if (_gui.m_recipeListRoot)
                _gui.m_recipeListRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(_gui.m_recipeListBaseSize, rows.Count * pitch));
            // Per-row role (craftable / unavailable) on the new rows only: vanilla re-instantiates every row on each Show
            // (InventoryGui.UpdateRecipeList), and a full pass over the crafting root (~870 graphics, run 20261027-151010:
            // 22 full passes logged over the open / close cycles) ran in the open frame.
            if (rebuilt)
            {
                RestyleRows(rows);
                ChainRows(rows);
            }
            RowViews(rows, rebuilt); // after StyleRow (name box) and the row restyle (text colours)
            // Content bounds changed after vanilla SetRecipe may have centred the selection: reveal it once more.
            var sel = _gui.GetSelectedRecipeIndex();
            if (_gui.m_recipeEnsureVisible && sel >= 0 && sel < rows.Count && rows[sel].InterfaceElement)
                _gui.m_recipeEnsureVisible.CenterOnItem((RectTransform)rows[sel].InterfaceElement.transform);
        }

        // InventoryGui.UpdateRecipeList (InventoryGui.cs:1150-1157) destroys and re-instantiates every row from
        // m_recipeElementPrefab, which the root pass styled at attach: each clone carries the template's marks (Style keeps
        // a same-role, same-revision mark and only ensures its layout components), so the per-row state left is the strip's
        // craftable / unavailable role. Classified with the rows' own context (RowContext), not the whole root's.
        // Rows a pool kept (MorgottTweaks [RecipeListReuse]) keep their marks: only rows not styled yet, or styled for the
        // other CanCraft state, are restyled (987 rows under `nocost`: the whole pass took ~250 ms per rebuild, run
        // 20261103-191416-2). A theme change restyles all (StyledRows cleared).
        private readonly Dictionary<GameObject, CraftingMath.Stock> _styledRows = new Dictionary<GameObject, CraftingMath.Stock>();
        private readonly List<InventoryGui.RecipeDataPair> _restyle = new List<InventoryGui.RecipeDataPair>();
        private readonly List<GameObject> _deadRows = new List<GameObject>();
        private int _styledTheme = -1;
        private bool _rowsRebuilt;

        public void RowsRebuilt()
        {
            _rowsRebuilt = true;
            _canCraft.Clear(); // a kept row's CanCraft may have changed (CanCraft map below)
            _canCraftFrame = -1;
        }

        private void RestyleRows(List<InventoryGui.RecipeDataPair> rows)
        {
            var rev = ThemeTokens.Revision;
            if (_styledTheme != rev)
            {
                _styledTheme = rev;
                _styledRows.Clear();
            }
            if (_styledRows.Count > Math.Max(512, rows.Count * 2))
            {
                _deadRows.Clear();
                foreach (var kv in _styledRows) if (!kv.Key) _deadRows.Add(kv.Key);
                for (var i = 0; i < _deadRows.Count; i++) _styledRows.Remove(_deadRows[i]);
                _deadRows.Clear();
            }
            var report = Diagnostics.SkinDiagnostics.Get(ScreenId);
            if (report != null && report.Root != _crafting) report = null;
            var roleHave = ThemeTokens.Role("craft.row");
            var roleMiss = ThemeTokens.Role("craft.row.unavailable");
            var roleSel = ThemeTokens.Role("craft.row.selected");
            var roleText = ThemeTokens.Role(CraftingMath.RowTextRole);
            var ensured = false;

            _restyle.Clear();
            for (var n = 0; n < rows.Count; n++)
            {
                var e = rows[n].InterfaceElement;
                if (!e) continue;
                var row = e.transform;
                var now = RowStock(row);
                if (_styledRows.TryGetValue(e, out var prev))
                {
                    if (prev != now)
                    {
                        _styledRows[e] = now;
                        if ((prev != CraftingMath.Stock.Missing) != (now != CraftingMath.Stock.Missing))
                        {
                            var bkg = row.Find("bkg");
                            if (bkg && bkg.TryGetComponent<Image>(out var bkgImg))
                            {
                                var canCraft = now != CraftingMath.Stock.Missing;
                                var roleName = canCraft ? "craft.row" : "craft.row.unavailable";
                                ApplyRowGraphic(bkgImg, roleName, canCraft ? roleHave : roleMiss, CraftingMath.RowImageReason("bkg", true, false), rev, report);
                            }
                        }
                    }
                    continue;
                }
                _restyle.Add(rows[n]);
            }
            if (_restyle.Count == 0) return;
            for (var n = 0; n < _restyle.Count; n++)
            {
                var e = _restyle[n].InterfaceElement;
                if (!e) continue;
                var row = e.transform;
                var now = RowStock(row);
                var canCraft = now != CraftingMath.Stock.Missing;
                var rowBtn = row.GetComponent<Button>();
                _rowGraphics.Clear();
                row.GetComponentsInChildren(true, _rowGraphics);
                for (var j = 0; j < _rowGraphics.Count; j++)
                {
                    var g = _rowGraphics[j];
                    if (!g) continue;
                    if (g is Image image)
                    {
                        if (image.TryGetComponent<SkinMark>(out var im) && im.Internal) continue;
                        var t = image.transform;
                        var child = t.parent == row;
                        var objName = NameCache.Of(t);
                        var target = rowBtn ? rowBtn.targetGraphic == image : image.GetComponentInParent<Button>(true) is Button b && b.targetGraphic == image;
                        var roleName = CraftingMath.RowImageRole(objName, child, target, canCraft);
                        var reason = CraftingMath.RowImageReason(objName, child, target);
                        if (roleName == "content")
                        {
                            if (im) { Restyler.Revert(im); im.Role = "content"; im.Outcome = Outcome.Content; im.Reason = reason; }
                            report?.Append(image, _crafting, new Classification { Role = "content", Outcome = Outcome.Content, Reason = reason });
                            continue;
                        }
                        if (!ensured) { ThemeTokens.EnsureFontFallbacks(); ensured = true; }
                        var resolved = roleName == "craft.row" ? roleHave : roleName == "craft.row.unavailable" ? roleMiss : roleName == "craft.row.selected" ? roleSel : ThemeTokens.Role(roleName);
                        ApplyRowGraphic(image, roleName, resolved, reason, rev, report);
                    }
                    else if (g is TMP_Text text)
                    {
                        if (!ensured) { ThemeTokens.EnsureFontFallbacks(); ensured = true; }
                        ApplyRowGraphic(text, CraftingMath.RowTextRole, roleText, RowTextReason, rev, report);
                    }
                    else if (!(g is TMP_SubMeshUI))
                    {
                        var reason = g.GetType().Name + " (input caret / mod graphic, kept)";
                        if (g.TryGetComponent<SkinMark>(out var gm) && !gm.Internal) { Restyler.Revert(gm); gm.Role = "content"; gm.Outcome = Outcome.Content; gm.Reason = reason; }
                        report?.Append(g, _crafting, new Classification { Role = "content", Outcome = Outcome.Content, Reason = reason });
                    }
                }
                _styledRows[e] = now;
            }
            _rowGraphics.Clear();
            _restyle.Clear();
        }

        private void ApplyRowGraphic(Graphic g, string roleName, ResolvedRole resolved, string reason, int rev, Diagnostics.ScreenReport report)
        {
            var mark = g.GetComponent<SkinMark>();
            if (mark)
            {
                if (!mark.IsOwnMark) mark.BoundInstance = g.gameObject.GetInstanceID();
                if (mark.Role == roleName && mark.ThemeRevision == rev && mark.Outcome == Outcome.Styled)
                {
                    report?.Append(g, _crafting, new Classification { Role = roleName, Outcome = Outcome.Styled, Reason = mark.Reason });
                    return;
                }
            }
            if (resolved == null)
            {
                report?.Append(g, _crafting, Classification.Unknown($"role '{roleName}' not in theme ({reason})"));
                return;
            }
            if (!mark)
            {
                mark = g.gameObject.AddComponent<SkinMark>();
                mark.BoundInstance = g.gameObject.GetInstanceID();
                mark.OriginalSprite = g is Image img && img.sprite ? img.sprite.name : null;
                mark.hideFlags = HideFlags.HideInInspector;
            }
            mark.Role = roleName;
            mark.Reason = reason;
            var applied = Restyler.Apply(g, mark, resolved);
            mark.Outcome = applied ? Outcome.Styled : Outcome.Degraded;
            if (!applied) mark.Reason = $"{reason}; asset missing for '{resolved.SpriteToken ?? resolved.FontToken}'";
            report?.Append(g, _crafting, new Classification { Role = roleName, Outcome = mark.Outcome, Reason = mark.Reason });
        }

        // A chain-craftable row gets vanilla's craftable look (AddRecipeToList :1352 icon, :1360 name: white), which every
        // rebuild resets to the unavailable one on reused rows.
        private void ChainRows(List<InventoryGui.RecipeDataPair> rows)
        {
            for (var n = 0; n < rows.Count; n++)
            {
                var r = rows[n];
                if (!r.InterfaceElement || RowStock(r.InterfaceElement.transform) != CraftingMath.Stock.Chain) continue;
                var t = r.InterfaceElement.transform;
                if (t.Find("icon") is Transform icon && icon.TryGetComponent<Image>(out var image) && image.color != Color.white) image.color = Color.white;
                if (t.Find("name") is Transform name && name.TryGetComponent<TMP_Text>(out var text) && text.color != Color.white) text.color = Color.white;
            }
        }

        // nameBoxOwned: RowViews places the name right after (sub-line rows). Writing the full-row box here first moved
        // every name twice per rebuild: each of the ~1070 auto-sized names and its TextInset re-measured
        // (run 20261122-234635 nocost-spike: TMP 6920 GenerateTextMesh calls, 2029 TextInset.Apply in one rebuild).
        private void StyleRow(RectTransform row, float pitch, bool nameBoxOwned)
        {
            var h = pitch - 2f;
            var top = new Vector2(0f, 1f);
            if (row.anchorMin != top) row.anchorMin = top;
            if (row.anchorMax != Vector2.one) row.anchorMax = Vector2.one;
            var pivot = new Vector2(0.5f, 1f);
            if (row.pivot != pivot) row.pivot = pivot;
            var size = new Vector2(0f, h);
            if (row.sizeDelta != size) row.sizeDelta = size;
            var icon = h - 10f;
            var font = ThemeTokens.GetFloat("size.craft.font.row", 16f) * _in.Scale;
            foreach (var c in Children.Of(row))
            {
                if (!(c is RectTransform rt)) continue;
                switch (NameCache.Of(c))
                {
                    case "bkg":
                    case "selected":
                        Anchors(rt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                        break;
                    case "icon":
                    case "magicItemIconBG":
                        Anchors(rt, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(8f, -icon / 2f), new Vector2(8f + icon, icon / 2f));
                        break;
                    case "name":
                        // Right column only while the quality level shows (upgrade tab); else the name takes the row
                        // (long names were cut at the fit floor, batch G).
                        var quality = row.Find("QualityLevel");
                        if (!nameBoxOwned) Anchors(rt, Vector2.zero, Vector2.one, new Vector2(icon + 16f, 2f), new Vector2(quality && quality.gameObject.activeSelf ? -30f : -6f, -2f));
                        if (c.TryGetComponent<TMP_Text>(out var name))
                        {
                            if (name.alignment != TextAlignmentOptions.MidlineLeft) name.alignment = TextAlignmentOptions.MidlineLeft;
                            if (name.textWrappingMode != TextWrappingModes.Normal) name.textWrappingMode = TextWrappingModes.Normal;
                            if (name.overflowMode != TextOverflowModes.Ellipsis) name.overflowMode = TextOverflowModes.Ellipsis;
                            if (!name.enableAutoSizing) name.enableAutoSizing = true;
                            if (!Mathf.Approximately(name.fontSizeMax, font)) name.fontSizeMax = font;
                            if (!Mathf.Approximately(name.fontSizeMin, Mathf.Min(font, 12f))) name.fontSizeMin = Mathf.Min(font, 12f); // mockup column width: at the floor 20 names per list ellipsized (m3-layout, run 20261107-021204)
                        }
                        break;
                    case "QualityLevel":
                        Anchors(rt, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-28f, -12f), new Vector2(-6f, 12f));
                        break;
                    case "Durability":
                        Anchors(rt, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(icon + 16f, 4f), new Vector2(-30f, 8f));
                        break;
                }
            }
        }

        private static void Anchors(RectTransform rt, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax)
        {
            if (rt.anchorMin != min) rt.anchorMin = min;
            if (rt.anchorMax != max) rt.anchorMax = max;
            if (rt.offsetMin != offMin) rt.offsetMin = offMin;
            if (rt.offsetMax != offMax) rt.offsetMax = offMax;
        }

        private void Detail(CraftingLayout o)
        {
            var detail = _crafting.Find("Decription") as RectTransform;
            if (!detail) return;
            Geo.Place(_canvas, detail, o.Detail);
            Geo.Place(_canvas, _detailWell.rectTransform, o.Detail);
            var k = _in.Scale;
            if (_gui.m_recipeName)
            {
                Geo.Place(_canvas, _gui.m_recipeName.rectTransform, o.DetailTitle);
                Label(_gui.m_recipeName, TextAlignmentOptions.MidlineLeft, ThemeTokens.GetFloat("size.craft.font.title", 22f) * k, upper: true);
            }
            if (_gui.m_itemCraftType && !o.CraftType.IsEmpty)
            {
                Geo.Place(_canvas, _gui.m_itemCraftType.rectTransform, o.CraftType);
                Label(_gui.m_itemCraftType, TextAlignmentOptions.MidlineLeft, ThemeTokens.GetFloat("size.craft.font.body", 16f) * k);
            }
            if (_gui.m_variantButton && _gui.m_variantButton.gameObject.activeSelf)
            {
                var w = 96f * k;
                Geo.Place(_canvas, (RectTransform)_gui.m_variantButton.transform, new Box(o.Detail.Right - w - 10f * k, o.Icon.Y, w, 28f * k));
            }
            if (_gui.m_qualityPanel && !o.Quality.IsEmpty) Geo.Place(_canvas, (RectTransform)_gui.m_qualityPanel, o.Quality);
            RequirementGrid(o);
            if (_gui.m_recipeIcon)
            {
                var icon = _gui.m_recipeIcon.rectTransform;
                PlaceKeep(_gui.m_recipeIcon, o.Icon, true);
                var bg = icon.parent ? icon.parent.Find("magicItemIconBG") as RectTransform : null;
                if (bg) Geo.Place(_canvas, bg, o.Icon);
            }
            Chain(o);
            StatTable(o.Stats);
            DescriptionView(o.Description, k);
        }

        // ---------------------------------------------------------------- description scroll

        private const string DescView = Prefix + "DescView";
        private RectTransform _descView;
        private ScrollRect _descScroll;
        private string _descText;
        private float _descWidth = -1f, _descSize = -1f, _lineSize = -1f, _lineFirst, _linePitch;
        private TMP_FontAsset _lineFont;

        // Long descriptions (Epic Loot, mod items) scroll inside their box instead of shrinking to micro text or being
        // cut: the description text (m_recipeDecription, same object and name) moves into an own clipped view with a
        // vertical ScrollRect; its height = its preferred height at the view width. Nothing finds it by path
        // (RecipeChains reads its corners for x only: the view keeps the detail column's x).
        private void DescriptionView(Box b, float k)
        {
            var d = _gui.m_recipeDecription;
            if (!d) return;
            var detail = _crafting.Find("Decription");
            if (!_descView && detail)
            {
                var go = new GameObject(DescView, typeof(RectTransform));
                _descView = (RectTransform)go.transform;
                _descView.SetParent(detail, false);
                _descView.SetSiblingIndex(d.transform.GetSiblingIndex());
                var hit = go.AddComponent<Image>();
                hit.color = Color.clear; // wheel / drag hit area, draws nothing
                go.AddComponent<RectMask2D>();
                _descScroll = go.AddComponent<ScrollRect>();
                _descScroll.horizontal = false;
                _descScroll.vertical = true;
                _descScroll.movementType = ScrollRect.MovementType.Clamped;
                _descScroll.inertia = false;
                _descScroll.viewport = _descView;
                d.rectTransform.SetParent(_descView, false);
                _descScroll.content = d.rectTransform;
                var rt = d.rectTransform;
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(0f, 10f);
                rt.localScale = Vector3.one;
            }
            if (!_descView) { Geo.Place(_canvas, d.rectTransform, b); return; }
            if (b.H < 1f) b = new Box(b.X, b.Y, b.W, 1f);
            var size = ThemeTokens.GetFloat("size.craft.font.body", 16f) * k;
            if (d.enableAutoSizing) d.enableAutoSizing = false;
            if (Mathf.Abs(d.fontSize - size) > 0.1f) d.fontSize = size;
            // The view ends on a line boundary: the leftover room cut the next line in half over the stat table (food recipes:
            // the box is what the stat table leaves, no multiple of the line pitch; prod report 2026-11-23).
            if (Mathf.Abs(size - _lineSize) > 0.1f || d.font != _lineFont)
            {
                _lineSize = size;
                _lineFont = d.font;
                _lineFirst = d.GetPreferredValues("A", 10000f, 0f).y - d.margin.w; // top margin + one line (no bottom margin)
                _linePitch = d.GetPreferredValues("A\nA", 10000f, 0f).y - d.margin.w - _lineFirst;
            }
            // TMP-local -> canvas units (the box is in canvas units).
            var toCanvas = d.rectTransform.lossyScale.y / Mathf.Max(Geo.WorldPerUnit(_canvas), 1e-6f);
            b = new Box(b.X, b.Y, b.W, CraftingMath.WholeLines(b.H, _lineFirst * toCanvas, _linePitch * toCanvas));
            Geo.Place(_canvas, _descView, b);
            if (d.alignment != TextAlignmentOptions.TopLeft) d.alignment = TextAlignmentOptions.TopLeft;
            if (d.textWrappingMode != TextWrappingModes.Normal) d.textWrappingMode = TextWrappingModes.Normal;
            if (d.overflowMode != TextOverflowModes.Overflow) d.overflowMode = TextOverflowModes.Overflow;
            var width = _descView.rect.width;
            if (!ReferenceEquals(d.text, _descText) || Mathf.Abs(width - _descWidth) > 0.5f || Mathf.Abs(size - _descSize) > 0.1f)
            {
                var newText = !ReferenceEquals(d.text, _descText);
                _descText = d.text;
                _descWidth = width;
                _descSize = size;
                var h = Mathf.Max(d.GetPreferredValues(d.text ?? "", width, 0f).y + 4f, 1f);
                d.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, h);
                if (newText) _descScroll.verticalNormalizedPosition = 1f; // a new recipe starts at the top
            }
        }

        // ---------------------------------------------------------------- RecipeChains box

        // MorgottTweaks RecipeChains "missing" box (MT_ChainTree): it docks itself above the highest requirement cell
        // at the description's x / width and sizes its height to the whole tree (RecipeChainsUi.DockInDetail). Here:
        // its height is capped (size.craft.chain.max, and never over the description's minimum), the tree text scrolls
        // inside it (ScrollRect on the box, viewport = the text area above its chain button), and the description ends
        // above it. Returns the box's canvas rect (empty when it is hidden).
        private RectTransform _chain, _chainView, _chainText, _chainButton;
        private TMP_Text _chainTree;
        private RectMask2D _chainMask;
        private string _chainPrefText;
        private float _chainPrefW = -1f, _chainPrefH;

        private bool ResolveChain()
        {
            if (!_chain)
            {
                _chain = _crafting.Find(Morgott.Core.Contracts.ChainTree) as RectTransform;
                _chainText = null;
                _chainTree = null;
                _chainButton = null;
                _chainMask = null;
            }
            if (!_chain || !_chain.gameObject.activeInHierarchy) return false;
            if (!_chainText) _chainText = _chain.Find("Text") as RectTransform;
            if (_chainText && !_chainTree) _chainText.TryGetComponent(out _chainTree);
            if (!_chainButton) _chainButton = _chain.Find(Morgott.Core.Contracts.ChainCraftButton) as RectTransform;
            if (!_chainMask) _chain.TryGetComponent(out _chainMask);
            return true;
        }

        private float ChainPreferredHeight()
        {
            if (!_chainTree || !_chainText) return 0f;
            var txt = _chainTree.text;
            var w = _chainText.rect.width;
            if (ReferenceEquals(txt, _chainPrefText) && Mathf.Abs(w - _chainPrefW) < 0.5f) return _chainPrefH;
            _chainPrefText = txt;
            _chainPrefW = w;
            _chainPrefH = _chainTree.preferredHeight;
            return _chainPrefH;
        }

        // Place _chain using bottom-left anchor & pivot (Vector2.zero) matching RecipeChainsUi.DockInDetail so neither
        // flips the other's anchor/pivot every frame.
        private void PlaceChain(Box target)
        {
            var parent = _chain.parent as RectTransform;
            if (!parent) { Geo.Place(_canvas, _chain, target); return; }
            var cr = _canvas.rect;
            var worldBL = _canvas.TransformPoint(new Vector3(cr.xMin + target.X, cr.yMax - target.Bottom, 0f));
            var worldTR = _canvas.TransformPoint(new Vector3(cr.xMin + target.Right, cr.yMax - target.Y, 0f));
            var localBL = parent.InverseTransformPoint(worldBL);
            var localTR = parent.InverseTransformPoint(worldTR);
            var pr = parent.rect;
            var pos = new Vector2(localBL.x - pr.xMin, localBL.y - pr.yMin);
            var size = new Vector2(Mathf.Max(0f, localTR.x - localBL.x), Mathf.Max(0f, localTR.y - localBL.y));
            if (_chain.anchorMin != Vector2.zero || _chain.anchorMax != Vector2.zero) _chain.anchorMin = _chain.anchorMax = Vector2.zero;
            if (_chain.pivot != Vector2.zero) _chain.pivot = Vector2.zero;
            if ((_chain.anchoredPosition - pos).sqrMagnitude > 0.25f) _chain.anchoredPosition = pos;
            if ((_chain.sizeDelta - size).sqrMagnitude > 0.25f) _chain.sizeDelta = size;
        }

        private Box Chain(CraftingLayout o)
        {
            if (!ResolveChain()) return default;
            var k = _in.Scale;
            var box = Geo.BoxOf(_canvas, _chain);
            var unit = Geo.WorldPerUnit(_canvas) / Mathf.Max(_chain.lossyScale.y, 1e-6f);
            // Reserved: exactly the layout's box (RecipeChainsUi sizes it to the description's last line, which now ends
            // above the stat table: it collapsed). Else (first frame) capped at its own height as before.
            if (!o.Chain.IsEmpty)
            {
                PlaceChain(o.Chain);
                box = o.Chain;
            }
            else
            {
                var h = CraftingMath.ChainHeight(box.H, box.Bottom, (o.Icon.IsEmpty ? o.Description.Y : o.Icon.Bottom) + ThemeTokens.GetFloat("size.craft.description.min", 48f) * k,
                    ThemeTokens.GetFloat("size.craft.chain.max", 150f) * k, ThemeTokens.GetFloat("size.craft.chain.min", 72f) * k);
                if (box.H > h + 0.5f)
                {
                    _chain.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, h * unit);
                    box = Geo.BoxOf(_canvas, _chain);
                }
            }
            // The tree text is the scroll content: its full height (RecipeChainsUi cut it to the box it gave).
            if (_chainText && _chainTree)
            {
                var want = Mathf.Max(ChainPreferredHeight(), 1f);
                if (Mathf.Abs(_chainText.rect.height - want) > 0.5f) _chainText.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, want);
            }
            ChainScroll(box);
            return box;
        }

        // The box RecipeChainsUi would draw for its whole tree (canvas units, at most size.craft.chain.max): its chrome
        // (box minus text area, as RecipeChainsUi wrote both this frame) plus the text's preferred height.
        private float ChainNeed()
        {
            if (!ResolveChain() || !_chainText || !_chainTree) return 0f;
            // Canvas units from the text's own scale (no feedback through the box sizes RecipeChainsUi and we both write);
            // chrome = RecipeChainsUi's pads above / below the text (size.craft.chain.pad, its Pad 10 x 2).
            var perUnit = Mathf.Max(Geo.WorldPerUnit(_canvas), 1e-6f);
            var need = Mathf.Round(ChainPreferredHeight() * _chainText.lossyScale.y / perUnit + ThemeTokens.GetFloat("size.craft.chain.pad", 20f) * _chain.lossyScale.y / perUnit);
            return Mathf.Min(need, ThemeTokens.GetFloat("size.craft.chain.max", 150f) * _in.Scale);
        }

        private void ChainScroll(Box box)
        {
            if (!_chainText) return;
            if (!_chainView)
            {
                _chainView = (RectTransform)new GameObject(Prefix + "ChainView", typeof(RectTransform)).transform;
                _chainView.SetParent(_chain, false);
                _chainView.SetAsFirstSibling();
                if (!_chainMask) _chainMask = _chain.GetComponent<RectMask2D>() ?? _chain.gameObject.AddComponent<RectMask2D>();
                var sr = _chain.GetComponent<ScrollRect>() ?? _chain.gameObject.AddComponent<ScrollRect>();
                sr.horizontal = false;
                sr.vertical = true;
                sr.movementType = ScrollRect.MovementType.Clamped;
                sr.inertia = false;
                sr.viewport = _chainView;
                sr.content = _chainText;
            }
            // Viewport = the text area inside the box's pads (size.craft.chain.pad, RecipeChainsUi Pad x 2), down to the chain
            // button (or the bottom pad). The clip is the box's RectMask2D inset to it: the text is the box's child, not the
            // viewport's, and a mask at the box edge drew the tree over the frame (run 20261116-155947 "x Морковь x2").
            var pad = ThemeTokens.GetFloat("size.craft.chain.pad", 20f) * 0.5f * _in.Scale;
            var bottom = box.Bottom - pad;
            if (_chainButton && _chainButton.gameObject.activeSelf) bottom = Mathf.Min(bottom, Geo.BoxOf(_canvas, _chainButton).Y);
            var view = new Box(box.X, box.Y + pad, box.W, Mathf.Max(1f, bottom - box.Y - pad));
            // Whole lines only (no half line at the edge, run 20261116-163644): the tree's line pitch from its own text.
            if (_chainTree && _chainTree.textInfo != null && _chainTree.textInfo.lineCount > 0)
            {
                var line = ChainPreferredHeight() / _chainTree.textInfo.lineCount * _chainText.lossyScale.y / Mathf.Max(Geo.WorldPerUnit(_canvas), 1e-6f);
                if (line > 1f && view.H >= line) view = new Box(view.X, view.Y, view.W, Mathf.Floor(view.H / line + 0.01f) * line);
            }
            Geo.Place(_canvas, _chainView, view);
            if (_chainMask)
            {
                var unit = Geo.WorldPerUnit(_canvas) / Mathf.Max(_chain.lossyScale.y, 1e-6f);
                var clip = new Vector4(0f, (box.Bottom - view.Bottom) * unit, 0f, (view.Y - box.Y) * unit);
                if ((_chainMask.padding - clip).sqrMagnitude > 0.01f) _chainMask.padding = clip;
            }
        }

        private void RequirementGrid(CraftingLayout o)
        {
            var parent = Requirements();
            if (!parent) return;
            if (!o.Requirements.IsEmpty) Geo.Place(_canvas, parent, o.Requirements);
            var list = _gui.m_recipeRequirementList;
            if (list.Length != _reqCells)
            {
                _reqCells = list.Length;
                foreach (var go in list) if (go) StyleSocket((RectTransform)go.transform);
            }
            var slot = 0;
            for (var n = 0; n < list.Length; n++)
            {
                var go = list[n];
                if (!go) continue;
                var shown = _reqActive.Contains(n);
                // Unused cells leave the hierarchy (RecipeChains docks above the highest ACTIVE cell).
                if (go.activeSelf != shown) go.SetActive(shown);
                if (!shown || slot >= o.RequirementCells.Length) continue;
                // The socket art fills the whole cell (label strip, icon face, count band), so RecipeChains, which
                // docks above the highest active cell, never covers a label.
                Geo.Place(_canvas, (RectTransform)go.transform, o.RequirementCells[slot++]);
                SocketState(go);
                FitName(go.transform, o.RequirementCells[slot - 1]);
            }
            var min = _gui.m_minStationLevelIcon;
            var levelSocket = min ? min.transform.parent as RectTransform : null;
            if (levelSocket == Requirements()) levelSocket = null;
            var levelShown = min && min.gameObject.activeSelf && slot < o.RequirementCells.Length;
            // The "level" socket image (vanilla parent of MinLevel, restyled craft.socket) stays active when vanilla
            // hides only MinLevel (recipe without a station level, InventoryGui.cs:1554): unplaced, it showed as an
            // empty tile at its old spot over the first material cell (user screenshot 2026-10-22). Hidden with it.
            if (levelSocket) Geo.SetScale(levelSocket, levelShown ? 1f : 0f);
            if (levelShown)
            {
                // Station level requirement: a socket like the materials (its "level" parent), the station's own icon
                // (MinLevel) in the face, the level digit (level_text) in the count band.
                var cell = o.RequirementCells[slot];
                var socket = levelSocket;
                if (socket)
                {
                    OwnFit.ClaimCell(socket);
                    Geo.Place(_canvas, socket, cell);
                }
                if (_gui.m_craftingStationIcon && _gui.m_craftingStationIcon.sprite && min.sprite != _gui.m_craftingStationIcon.sprite) min.sprite = _gui.m_craftingStationIcon.sprite;
                if (min.type != Image.Type.Simple) min.type = Image.Type.Simple;
                if (!min.preserveAspect) min.preserveAspect = true;
                Geo.Place(_canvas, min.rectTransform, new Box(cell.X + cell.W * 0.2f, cell.Y + cell.H * 0.12f, cell.W * 0.6f, cell.H * 0.54f));
                if (_gui.m_minStationLevelText)
                {
                    Geo.Place(_canvas, _gui.m_minStationLevelText.rectTransform, new Box(cell.X, cell.Y + cell.H * 0.72f, cell.W, cell.H * 0.26f));
                    Label(_gui.m_minStationLevelText, TextAlignmentOptions.Center, ThemeTokens.GetFloat("size.craft.font.amount", 16f) * _in.Scale);
                }
            }
        }
        // Socket internals (socket_req art: clear glass face, count band along the bottom, 9-sliced to the cell): label
        // along the top of the face, icon under it, amount centred in the band. Anchored to the cell, so clones inherit it.
        private void StyleSocket(RectTransform cell)
        {
            var k = _in.Scale;
            // Left click = the material's item browser page; the socket image is the hit target (UITooltip hover too).
            OwnFit.ClaimCell(cell); // StyleSocket owns res_name / res_icon / res_amount placement: keep CellFit off it
            if (!cell.TryGetComponent<ReqCellClick>(out _)) cell.gameObject.AddComponent<ReqCellClick>();
            if (cell.TryGetComponent<Image>(out var socket) && !socket.raycastTarget) socket.raycastTarget = true;
            foreach (var c in Children.Of(cell))
            {
                if (!(c is RectTransform rt)) continue;
                switch (NameCache.Of(c))
                {
                    case "res_name":
                        Anchors(rt, new Vector2(0.06f, 0.67f), new Vector2(0.94f, 0.98f), Vector2.zero, Vector2.zero);
                        if (c.TryGetComponent<TMP_Text>(out var n))
                        {
                            // Size and lines from FitName (one line shrinking to the min token, then two lines).
                            OwnFit.Claim(n);
                            if (n.alignment != TextAlignmentOptions.Center) n.alignment = TextAlignmentOptions.Center;
                            if (n.overflowMode != TextOverflowModes.Ellipsis) n.overflowMode = TextOverflowModes.Ellipsis;
                            if (n.enableAutoSizing) n.enableAutoSizing = false;
                            if (n.maxVisibleLines != 2) n.maxVisibleLines = 2;
                            _nameFit.Remove(n);
                        }
                        break;
                    case "res_icon":
                        Anchors(rt, new Vector2(0.15f, 0.26f), new Vector2(0.85f, 0.69f), Vector2.zero, Vector2.zero); // icon ~18% larger (Codex r2)
                        if (c.TryGetComponent<Image>(out var i) && !i.preserveAspect) i.preserveAspect = true;
                        break;
                    case "res_amount":
                        Anchors(rt, new Vector2(0.05f, 0.02f), new Vector2(0.95f, 0.02f + CraftingMath.AmountBand), Vector2.zero, Vector2.zero);
                        // One line that always draws (Label's Ellipsis drops a line taller than its band: "0/1" vanished
                        // at 82-unit cells, run 20261116-163644).
                        if (c.TryGetComponent<TMP_Text>(out var a))
                        {
                            OwnFit.Claim(a);
                            _amountFit.Remove(a);
                            StatText(a, TextAlignmentOptions.Center, ThemeTokens.GetFloat("size.craft.font.amount", 16f) * k);
                        }
                        break;
                }
            }
        }

        private struct NameFitState
        {
            public string Text;
            public float W, H, Max;
        }

        private readonly Dictionary<TMP_Text, NameFitState> _nameFit = new Dictionary<TMP_Text, NameFitState>();

        // Material name above the icon (0.10.2, user screenshot 2026-10-22: "...анина" / "Одуванчи..." clipped): one
        // line auto-sized from size.craft.font.label down to the readable floor (Readable.ShrinkFloor), then two lines at the best
        // word split (LabelFit.NameSize), always inside the name box of the socket. Measured only when the text or the
        // box changes (vanilla rewrites the same text every frame).
        private void FitName(Transform cell, Box box)
        {
            var t = cell.Find("res_name");
            if (box.IsEmpty || !t || !t.TryGetComponent<TMP_Text>(out var n) || !n.gameObject.activeInHierarchy) return;
            var text = n.text;
            var r = n.rectTransform.rect;
            var w = r.width - n.margin.x - n.margin.z;
            var h = r.height - n.margin.y - n.margin.w;
            var max = ThemeTokens.GetFloat("size.craft.font.label", 13f) * _in.Scale;
            if (_nameFit.TryGetValue(n, out var was) && string.Equals(was.Text, text, StringComparison.Ordinal) &&
                Mathf.Abs(was.W - w) < 0.1f && Mathf.Abs(was.H - h) < 0.1f && Mathf.Abs(was.Max - max) < 0.01f) return;
            _nameFit[n] = new NameFitState { Text = text, W = w, H = h, Max = max };
            if (string.IsNullOrEmpty(text) || w <= 1f || h <= 1f) return;
            MeasureName(n, text, w, h, max);
        }

        private sealed class NameMeasurer
        {
            private TMP_Text _n;
            private string _text;
            private float _unit;

            public void Set(TMP_Text n, string text, float unit) { _n = n; _text = text; _unit = unit; }
            public void Clear() { _n = null; _text = null; }
            public float Width(int i, int j) => _n.GetPreferredValues(_text.Substring(i, j - i), float.PositiveInfinity, float.PositiveInfinity).x / _unit;
        }

        private static readonly NameMeasurer SharedNameMeasurer = new NameMeasurer();
        private static readonly Func<int, int, float> SharedNameWidth = SharedNameMeasurer.Width;

        private static void MeasureName(TMP_Text n, string text, float w, float h, float max)
        {
            var min = Readable.ShrinkFloor(n, max);
            if (n.enableAutoSizing) n.enableAutoSizing = false;
            var unit = Mathf.Max(0.01f, n.fontSize);
            var one = n.GetPreferredValues(text, float.PositiveInfinity, float.PositiveInfinity);
            var lineH = one.y / unit;
            var oneW = one.x / unit;
            SharedNameMeasurer.Set(n, text, unit);
            var split = LabelFit.BestSplit(text, SharedNameWidth, out var twoW);
            SharedNameMeasurer.Clear();
            // Two-line names set tight (theme size.craft.label.spacing, TMP em/100): the socket's name band is short.
            var spacing = split > 0 ? ThemeTokens.GetFloat("size.craft.label.spacing", -22f) : 0f;
            if (!Mathf.Approximately(n.lineSpacing, spacing)) n.lineSpacing = spacing;
            var twoH = split > 0 ? n.GetPreferredValues(text.Substring(0, split) + "\n" + text.Substring(split + 1), float.PositiveInfinity, float.PositiveInfinity).y / unit * 1.04f : 0f;
            var size = LabelFit.NameSize(max, min, w, h, lineH, oneW, twoW, out var lines, twoH);
            n.fontSize = size;
            if (lines == 1 && !Mathf.Approximately(n.lineSpacing, 0f)) n.lineSpacing = 0f;
            var wrap = lines == 2 ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            if (n.textWrappingMode != wrap) n.textWrappingMode = wrap;
        }

        private struct AmountFitState
        {
            public string Text;
            public float W, Base, Size;
            public int Theme;
        }

        private readonly Dictionary<TMP_Text, AmountFitState> _amountFit = new Dictionary<TMP_Text, AmountFitState>();

        private float AmountSize(TMP_Text text)
        {
            var baseSize = ThemeTokens.GetFloat("size.craft.font.amount", 16f) * _in.Scale;
            var r = text.rectTransform.rect;
            var w = r.width - text.margin.x - text.margin.z;
            var s = text.text;
            var rev = ThemeTokens.Revision;
            if (_amountFit.TryGetValue(text, out var was) && was.Theme == rev &&
                string.Equals(was.Text, s, StringComparison.Ordinal) &&
                Mathf.Abs(was.W - w) < 0.1f && Mathf.Abs(was.Base - baseSize) < 0.01f)
                return was.Size;
            var size = baseSize;
            if (!string.IsNullOrEmpty(s) && w > 1f)
            {
                var cur = text.fontSize;
                var prefAtBase = cur > 0.01f
                    ? text.GetPreferredValues(s, float.PositiveInfinity, float.PositiveInfinity).x * (baseSize / cur)
                    : 0f;
                size = CraftingMath.AmountFontSize(baseSize, prefAtBase, w, 9f * _in.Scale);
            }
            _amountFit[text] = new AmountFitState { Text = s, W = w, Base = baseSize, Size = size, Theme = rev };
            return size;
        }

        // Requirement stock (CraftingMath.Stock). ValheimPlus' SetupRequirement replacement (CraftFromChest: counts nearby
        // chests) writes "have/need" and overwrites res_amount.color / fontSize every frame; vanilla overwrites color too.
        // Called right after SetupRequirement and from RequirementGrid so color and size stay steady with zero flicker.
        private void SocketState(GameObject cell, AmountGuard guard = default)
        {
            var player = Player.m_localPlayer;
            if (!player || !_cellReq.TryGetValue(cell, out var req)) return;
            if (!_cellAmount.TryGetValue(cell, out var text) || !text)
            {
                var amount = cell.transform.Find("res_amount");
                if (!amount || !amount.TryGetComponent(out text)) return;
                _cellAmount[cell] = text;
            }
            if (!CraftingMath.TryParseHaveNeed(text.text, out var have, out var need))
            {
                have = player.GetInventory().CountItems(req.Name);
                need = req.Need;
            }
            var enough = have >= need || ZoneSystem.instance && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoCraftCost);
            var stock = CraftingMath.StockOf(enough, !enough && CellChain(player, req.Name, need - have, req.Multi));
            var wantSize = AmountSize(text);
            var wantColor = ThemeTokens.GetColor(CraftingMath.CellTextColor(stock), text.color);
            // If ValheimPlus' SetupRequirement prefix overwrote fontSize/color on an unchanged cell, restore the pre-call
            // TMP fields directly and cancel the redundant CanvasUpdateRegistry rebuild instead of ping-ponging every frame.
            if (guard.Text == text && !guard.WasDirty &&
                string.Equals(text.text, guard.String, StringComparison.Ordinal) &&
                Mathf.Abs(guard.Size - wantSize) <= 0.1f && guard.Color == wantColor &&
                text.alignment == TextAlignmentOptions.Center &&
                text.textWrappingMode == TextWrappingModes.NoWrap &&
                text.overflowMode == TextOverflowModes.Overflow && !text.enableAutoSizing)
            {
                text.m_fontSize = guard.Size;
                text.m_fontSizeBase = guard.Size;
                text.m_fontColor = guard.Color;
                text.m_havePropertiesChanged = false;
                text.m_isLayoutDirty = false;
                text.m_isPreferredWidthDirty = guard.PrefWDirty;
                text.m_isPreferredHeightDirty = guard.PrefHDirty;
                CanvasUpdateRegistry.UnRegisterCanvasElementForRebuild(text);
            }
            else
            {
                StatText(text, TextAlignmentOptions.Center, wantSize);
                if (text.color != wantColor) text.color = wantColor;
            }
            if (CellShown(cell) == stock) return;
            _cellShown[cell] = stock;
            if (!cell.TryGetComponent<Image>(out var socket)) return;
            var role = CraftingMath.SocketRole(stock);
            var mark = socket.GetComponent<SkinMark>();
            if (!mark || mark.Role == role) return;
            mark.Role = role;
            mark.Outcome = Restyler.Apply(socket, mark, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
        }

        private void Buttons(CraftingLayout o)
        {
            var panel = _gui.m_craftButton ? _gui.m_craftButton.transform.parent as RectTransform : null;
            if (panel && panel != _crafting)
            {
                var progress = _gui.m_craftProgressPanel && _gui.m_craftProgressPanel.gameObject.activeSelf;
                var stepper = !progress && AmountShown();
                var row = CraftingMath.ActionRow(o.Craft, stepper, o.Craft.H * 0.1f,
                    innerShare: ThemeTokens.GetFloat("share.craft.step.gap", 0.8f));
                Geo.Place(_canvas, panel, o.Craft);
                Geo.Place(_canvas, (RectTransform)_gui.m_craftButton.transform, row.Button);
                if (_gui.m_craftProgressPanel) Geo.Place(_canvas, (RectTransform)_gui.m_craftProgressPanel, o.Craft);
                var label = CraftLabel();
                if (label)
                {
                    Geo.Place(_canvas, label.rectTransform, row.Button);
                    Label(label, TextAlignmentOptions.Center, o.Craft.H * 0.42f, upper: true);
                    Condense(label, squeeze: false); // PlateLabelFit sets its margins in the label's local units: no x-scale; fit = font step-down
                    CraftGlyph(label, row.Button);
                }
                Amount(row, stepper);
                ProgressCue(row);
            }
            var repair = _gui.m_repairButton;
            if (repair && repair.gameObject.activeSelf) Geo.SetScale(repair.transform, o.Repair.IsEmpty ? 0f : 1f);
            if (repair && repair.gameObject.activeSelf && !o.Repair.IsEmpty)
            {
                var rt = (RectTransform)repair.transform;
                Geo.Place(_canvas, rt, o.Repair);
                foreach (var c in Children.Of(rt))
                {
                    if (!(c is RectTransform cr)) continue;
                    if (NameCache.Of(c) == "Image")
                    {
                        Geo.Place(_canvas, cr, CraftingMath.Inset(o.Repair, o.Repair.W * 0.27f, o.Repair.H * 0.27f));
                        if (c.TryGetComponent<Image>(out var gi))
                        {
                            if (!gi.enabled) gi.enabled = true;
                            if (!Mathf.Approximately(gi.canvasRenderer.GetAlpha(), 1f)) gi.canvasRenderer.SetAlpha(1f);
                        }
                    }
                    else if (NameCache.Of(c) == "Glow") Geo.Place(_canvas, cr, CraftingMath.Inset(o.Repair, -o.Repair.W * 0.08f, -o.Repair.H * 0.08f));
                }
            }
        }

        // Vanilla CraftCancelButton/Text (prefab text 'Button'): the cancel cue.
        private TMP_Text CancelLabel()
        {
            var cancel = _gui.m_craftCancelButton;
            var t = cancel ? cancel.transform.Find("Text") : null;
            return t ? t.GetComponent<TMP_Text>() : null;
        }

        // Craft progress state (approved mockup craft-progress.png, right). UpdateRecipe (InventoryGui.cs:1611-1625) swaps
        // m_craftButton for m_craftProgressPanel while m_craftTimer >= 0. Bar = the vanilla GuiBar m_craftProgressBar in the
        // craft row kit (bkg -> craft_bar_trough, bar -> teal craft_bar_fill) inside craft_bar_frame, its width given back to GuiBar
        // through its own SetWidth (GuiBar.cs, m_width cached in Awake). State text centred on the bar: the panel's own text
        // (vanilla token from Localization.textMeshStrings, Localization.cs:303-311) + " k/N" while the craft queue runs
        // (" x N" for a vanilla multi-craft started elsewhere, e.g. a recipe chain batch), bold body face
        // with the theme outline. Cancel: the vanilla m_craftCancelButton itself, moved beside the bar and plated like the
        // craft button (role craft.button); its onClick stays vanilla's OnCraftCancelPressed (:2008).
        private int _stateRevision = -1;
        private string _stateWord, _stateText;
        private (int, int) _stateKey;

        private void ProgressCue(CraftRow r)
        {
            var panel = _gui.m_craftProgressPanel;
            if (!panel || !panel.gameObject.activeInHierarchy) return;
            var frameBox = r.Bar;
            var share = Mathf.Clamp(ThemeTokens.GetFloat("share.craft.progress.bar", 0.9f), 0.3f, 1f);
            frameBox = new Box(frameBox.X, frameBox.Y + frameBox.H * (1f - share) / 2f, frameBox.W, frameBox.H * share);
            var trough = frameBox;
            var capW = 0f;
            if (_progressFrame && _progressFrame.enabled)
            {
                Geo.Place(_canvas, _progressFrame.rectTransform, frameBox);
                trough = FrameInset(frameBox, out capW);
            }
            var bar = _gui.m_craftProgressBar;
            if (bar)
            {
                var root = (RectTransform)bar.transform;
                Geo.Place(_canvas, root, trough);
                var bkg = root.Find("bkg") as RectTransform;
                if (bkg) Geo.Place(_canvas, bkg, trough);
                if (bar.m_bar && (Mathf.Abs(trough.X - _troughBox.X) > 0.05f || Mathf.Abs(trough.W - _troughBox.W) > 0.05f ||
                                  Mathf.Abs(trough.Y - _troughBox.Y) > 0.05f || Mathf.Abs(trough.H - _troughBox.H) > 0.05f))
                {
                    _troughBox = trough;
                    var fill = bar.m_bar;
                    fill.pivot = new Vector2(0f, 0.5f);
                    // A defined strip inside the trough (approved mockup): inset share.craft.progress.fill.inset of its height.
                    var fin = trough.H * Mathf.Clamp(ThemeTokens.GetFloat("share.craft.progress.fill.inset", 0.08f), 0f, 0.4f);
                    var strip = new Box(trough.X + fin * 0.5f, trough.Y + fin, Mathf.Max(0f, trough.W - fin), Mathf.Max(0f, trough.H - 2f * fin));
                    Geo.Place(_canvas, fill, strip);
                    bar.SetWidth(fill.sizeDelta.x); // GuiBar scales this width by the progress in its LateUpdate
                    if (fill.TryGetComponent<Image>(out var fi)) bar.m_originalColor = fi.color;
                }
            }
            TMP_Text state = null;
            for (var n = 0; n < panel.childCount; n++)
                if (panel.GetChild(n).TryGetComponent<TMP_Text>(out var s)) { state = s; break; }
            if (state)
            {
                if (_stateRevision != ThemeTokens.Revision && WorldHud.TextLook.Apply(state, "font.body.bold", "craftstate"))
                {
                    _stateRevision = ThemeTokens.Revision;
                    state.color = ThemeTokens.GetColor("color.text.body", state.color);
                }
                if (state.raycastTarget) state.raycastTarget = false;
                Geo.Place(_canvas, state.rectTransform, new Box(frameBox.X + capW, frameBox.Y, Mathf.Max(0f, frameBox.W - 2f * capW), frameBox.H));
                state.margin = Vector4.zero;
                Label(state, TextAlignmentOptions.Center, r.Bar.H * 0.28f, upper: true);
                Condense(state);

                if (Localization.instance.textMeshStrings.TryGetValue(state, out var token))
                {
                    // Rebuilt only when its parts change (the concat + Localize allocated every frame).
                    // suffix key: queue step (done, total), else the vanilla multi-craft amount, else none
                    var key = _queue.Running ? (_queue.Done, _queue.Total) : _gui.m_multiCrafting ? (-1, _gui.m_multiCraftAmount) : (-2, 0);
                    var word = Words.Get(token);
                    if (!ReferenceEquals(word, _stateWord) || key != _stateKey || _stateText == null)
                    {
                        _stateWord = word;
                        _stateKey = key;
                        _stateText = word + (_queue.Running ? " " + _queue.Step : key.Item1 == -1 ? " x " + key.Item2 : "");
                    }
                    if (state.text != _stateText) state.text = _stateText;
                }
            }
            var cancel = _gui.m_craftCancelButton;
            if (!cancel) return;
            Geo.Place(_canvas, (RectTransform)cancel.transform, r.Cancel);
            var cancelLabel = CancelLabel();
            if (!cancelLabel) return;
            if (!cancelLabel.gameObject.activeSelf) cancelLabel.gameObject.SetActive(true);
            if (!cancelLabel.enabled) cancelLabel.enabled = true;
            var cancelText = Words.Get("$menu_cancel");
            if (cancelLabel.text != cancelText) cancelLabel.text = cancelText;
            if (cancelLabel.raycastTarget) cancelLabel.raycastTarget = false;
            SameFace(cancelLabel);
            var body = ThemeTokens.GetColor("color.text.body", cancelLabel.color);
            if (cancelLabel.color != body) cancelLabel.color = body;
            Geo.Place(_canvas, cancelLabel.rectTransform, r.Cancel);
            cancelLabel.margin = Vector4.zero;
            Label(cancelLabel, TextAlignmentOptions.Center, r.Cancel.H * 0.3f, upper: true);
            Condense(cancelLabel);
        }

        // Trough box inside the frame (craft_bar_frame: T/B border = the full sprite height, so it is drawn at its own
        // height; the pixelsPerUnitMultiplier makes the sprite exactly the frame's height). The trough fills the window
        // (share.craft.progress.inset of the height from top / bottom) and runs on under the end ornaments to
        // share.craft.progress.cap x height; capW = the ornament (border.x) for the text span.
        private Box FrameInset(Box frame, out float capW)
        {
            var insetY = frame.H * Mathf.Clamp(ThemeTokens.GetFloat("share.craft.progress.inset", 0.19f), 0.02f, 0.45f);
            var insetX = Mathf.Min(frame.H * Mathf.Clamp(ThemeTokens.GetFloat("share.craft.progress.cap", 0.35f), 0f, 2f), frame.W * 0.3f);
            var sprite = _progressFrame.sprite;
            var spriteH = sprite ? sprite.rect.height : 0f;
            capW = sprite && spriteH > 0f ? Mathf.Min(frame.H * Mathf.Max(sprite.border.x, sprite.border.z) / spriteH, frame.W * 0.3f) : insetX;
            var localH = _progressFrame.rectTransform.rect.height;
            if (sprite && spriteH > 0f && localH > 0f && _rootCanvas)
            {
                var mult = spriteH * _rootCanvas.referencePixelsPerUnit / (sprite.pixelsPerUnit * localH);
                if (Mathf.Abs(_progressFrame.pixelsPerUnitMultiplier - mult) > 0.001f) _progressFrame.pixelsPerUnitMultiplier = mult;
            }
            return CraftingMath.Inset(frame, insetX, insetY);
        }
        // Craft-row labels condensed like the approved mockup's caps: tighter tracking (size.craft.label.tracking, TMP
        // em/100) and, on the centred margin-less labels (state text, cancel), a horizontal glyph scale
        // (share.craft.label.condense on the label's localScale.x; Geo.Place sizes the rect in that scale). The craft
        // label keeps scale 1: PlateLabelFit writes its margins (span right of the anvil) in the label's local units, so a
        // scaled label would sit off-centre in that span (layout check button-skew).
        private static void Condense(TMP_Text t, bool squeeze = true)
        {
            if (!t) return;
            var spacing = ThemeTokens.GetFloat("size.craft.label.tracking", -1f);
            if (!Mathf.Approximately(t.characterSpacing, spacing)) t.characterSpacing = spacing;
            var sx = squeeze ? Mathf.Clamp(ThemeTokens.GetFloat("share.craft.label.condense", 0.88f), 0.6f, 1f) : 1f;
            var s = t.rectTransform.localScale;
            if (!Mathf.Approximately(s.x, sx)) t.rectTransform.localScale = new Vector3(sx, s.y, s.z);
        }
        // The craft button label's face (font asset + material + style) on another label: one face for every craft-row text.
        private void SameFace(TMP_Text t)
        {
            var src = CraftLabel();
            if (!src || !t) return;
            if (t.font != src.font) t.font = src.font;
            if (t.fontSharedMaterial != src.fontSharedMaterial) t.fontSharedMaterial = src.fontSharedMaterial;
            if (t.fontStyle != src.fontStyle) t.fontStyle = src.fontStyle;
        }

        // ---------------------------------------------------------------- craft amount

        private bool AmountShown() =>
            _minus && _gui.m_selectedRecipe.Recipe && _gui.m_selectedRecipe.ItemData == null && _gui.InCraftTab();

        private void ShowAmount(bool on)
        {
            if (_minus) Shown(_minus, on);
            if (_plus) Shown(_plus, on);
            if (_amountField) Shown(_amountField, on);
        }


        private void StepGlyph(Button b, Box box, float side)
        {
            var t = b.transform.Find("Glyph");
            if (!t || !t.TryGetComponent<Image>(out var glyph) || !glyph.enabled) return;
            Geo.Place(_canvas, glyph.rectTransform, new Box(box.X + (box.W - side) / 2f, box.Y + (box.H - side) / 2f, side, side));
        }

        private void Amount(CraftRow r, bool shown)
        {
            if (!_minus || !_plus || !_amountField) return;
            ShowAmount(shown);
            if (!shown) return;
            var max = MaxAmount();
            _amount = CraftingMath.ClampAmount(_want, max);
            Geo.Place(_canvas, (RectTransform)_minus.transform, r.Minus);
            Geo.Place(_canvas, (RectTransform)_plus.transform, r.Plus);
            Geo.Place(_canvas, (RectTransform)_amountField.transform, r.Field);
            if (_minus.interactable != _amount > 1) _minus.interactable = _amount > 1;
            if (_plus.interactable != _amount < max) _plus.interactable = _amount < max;
            // Step glyphs: one side (share.craft.step.glyph of the step height, mockup: the bars ~0.28 h), centred.
            var side = r.Minus.H * Mathf.Clamp(ThemeTokens.GetFloat("share.craft.step.glyph", 0.4f), 0.1f, 0.9f);
            StepGlyph(_minus, r.Minus, side);
            StepGlyph(_plus, r.Plus, side);
            if (_amountText)
            {
                SameFace(_amountText);
                Label(_amountText, TextAlignmentOptions.Center, r.Button.H * 0.3f);
            }
            if (!_amountField.isFocused)
            {
                // formatted only when the amount or the field text changed (ToString allocated every frame)
                if (_amount != _amountWritten || !ReferenceEquals(_amountField.text, _amountShown))
                {
                    _amountWritten = _amount;
                    var s = _amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (_amountField.text != s) _amountField.SetTextWithoutNotify(s);
                    _amountShown = _amountField.text;
                }
            }
        }

        private void SetAmount(int n)
        {
            _want = _amount = CraftingMath.ClampAmount(n, MaxAmount());
            if (_amountField) _amountField.SetTextWithoutNotify(_amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Arm();
        }

        // Most the player can craft of the selected recipe now (requirements incl. chests and chains, room for the result;
        // rules: Morgott.Patcher), at most size.craft.amount.max; 1 without that service.
        public int MaxAmount()
        {
            var recipe = _gui.m_selectedRecipe.Recipe;
            var player = Player.m_localPlayer;
            if (!recipe || !player) return 1;
            if (recipe == _maxRecipe && _maxEpoch == _stockEpoch && Time.unscaledTime < _maxAt) return _max;
            _maxRecipe = recipe;
            _maxEpoch = _stockEpoch;
            _maxAt = Time.unscaledTime + 0.25f;
            // The rules live with the owner (Core ICraftingAvailability, Morgott.Patcher): stepper, row counts and Craft agree.
            var view = View();
            _max = view != null ? view.GetMaxCrafts(recipe, 1, CountCap()) : 1;
            return _max;
        }

        // UpdateRecipe / OnCraftPressed prefix: a stepper amount > 1 arms vanilla's own multi-craft (m_multiCraftAmount +
        // m_touchMultiCrafting, the touch long-press arm, :2045), so the label, the requirement check and the craft all take
        // N through vanilla code. Amount 1 / upgrade / other tabs: vanilla's own m_multiCraftAmount back (Shift = vanilla).
        public void Arm()
        {
            if (_amount > 1 && AmountShown())
            {
                if (_gui.m_multiCraftAmount != _amount) _gui.m_multiCraftAmount = _amount;
                _gui.m_touchMultiCrafting = true;
                _amountOwned = true;
            }
            else if (_amountOwned)
            {
                _amountOwned = false;
                if (_vanillaMulti > 0) _gui.m_multiCraftAmount = _vanillaMulti;
                _gui.m_touchMultiCrafting = false;
            }
        }

        // Craft queue (2026-11-08 user bug: vanilla multi-craft = one m_multiCraftDuration timer, then DoCrafting makes all
        // N at once, InventoryGui.cs:1632, :1803-1926). A press vanilla would multi-craft (stepper N, Shift, touch; :2075)
        // runs as N single crafts through vanilla's own path: OnCraftPressed with m_multiCraftAmount 1 (CanAddItem :2080,
        // timer, start effects), the timer in UpdateRecipe (:1619-1647, m_craftDuration), DoCrafting (requirements, consume,
        // skill, done effects). The next craft starts in the UpdateRecipe postfix right after DoCrafting reset the timer;
        // a timer back at -1 without our DoCrafting (cancel :2024, Hide :1067) ends the queue, nothing left is consumed.
        private readonly CraftRun _queue = new CraftRun();
        private Recipe _queueRecipe;
        private int _pressMulti, _before;
        private bool _restarting, _judged, _crafted, _refused;

        public CraftRun Queue => _queue;

        // OnCraftPressed prefix (after Arm): a multi-armed press crafts one item; PressPostfix queues the rest.
        public void PressPrefix()
        {
            _pressMulti = 0;
            if (_gui.m_selectedRecipe.ItemData != null || !_gui.m_selectedRecipe.Recipe) return;
            if (!_restarting && !ZInput.GetButton("AltPlace") && !ZInput.GetButton("JoyLStick") && !_gui.m_touchMultiCrafting) return;
            _pressMulti = _gui.m_multiCraftAmount;
            _gui.m_multiCraftAmount = 1;
        }

        public void PressPostfix()
        {
            var n = _pressMulti;
            _pressMulti = 0;
            if (n > 0)
            {
                _gui.m_multiCraftAmount = n;
                _gui.m_multiCrafting = false;
            }
            if (_restarting)
            {
                if (_gui.m_craftTimer < 0f) StopQueue("next craft refused");
                return;
            }
            _queue.Stop();
            if (n <= 1 || _gui.m_craftTimer != 0f) return;
            _queue.Start(n, _gui.m_craftVariant);
            _queueRecipe = _gui.m_craftRecipe;
            Plugin.Log.LogInfo($"[Morgott.UI] craft queue: {_queueRecipe.name} x{n.ToString(CultureInfo.InvariantCulture)}");
        }

        // DoCrafting prefix / postfix: did this craft of the queue add the item.
        public void CraftPrefix(Player player)
        {
            if (!_queue.Running || _gui.m_craftRecipe != _queueRecipe || !player) return;
            _before = player.GetInventory().CountItems(_queueRecipe.m_item.m_itemData.m_shared.m_name, -1, matchWorldLevel: false);
            _judged = true;
            _crafted = _refused = false;
        }

        public void CraftPostfix(Player player)
        {
            if (!_judged || !player) return;
            _crafted = player.GetInventory().CountItems(_queueRecipe.m_item.m_itemData.m_shared.m_name, -1, matchWorldLevel: false) > _before;
            _refused = !_crafted && Short(player, _queueRecipe);
        }

        // UpdateRecipe postfix. A waiting unit (resources pending) is re-checked every frame, the timer is idle meanwhile.
        public void QueueTick()
        {
            if (!_queue.Running) return;
            if (_judged)
            {
                _judged = false;
                if (_queue.Finished(_crafted, _refused)) NextCraft();
                else Plugin.Log.LogInfo($"[Morgott.UI] craft queue ended: {_queue.Done.ToString(CultureInfo.InvariantCulture)}/{_queue.Total.ToString(CultureInfo.InvariantCulture)} crafted");
                return;
            }
            if (_queue.Waiting) NextCraft();
            else if (_gui.m_craftTimer < 0f) StopQueue("cancelled");
        }

        // InventoryGui.Hide postfix: a closed panel ends the queue (Hide :1067 resets the timer, but a waiting unit has none).
        public void QueueClosed() => StopQueue("closed");

        private static bool Short(Player player, Recipe recipe) =>
            !player.NoCostCheat() && !(ZoneSystem.instance && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoCraftCost)) &&
            !player.HaveRequirements(recipe, false, 1);

        private void NextCraft()
        {
            var player = Player.m_localPlayer;
            var recipe = _queueRecipe;
            var station = player ? player.GetCurrentCraftingStation() : null;
            var why = !player ? "no player"
                : _gui.m_selectedRecipe.Recipe != recipe || _gui.m_selectedRecipe.ItemData != null ? "selection changed"
                : !_queue.SameVariant(_gui.m_selectedVariant) ? "variant changed"
                : null;
            if (why == null && Short(player, recipe))
            {
                if (_queue.Wait(Time.unscaledTime)) return; // maybe pending (SafeTake claim): QueueTick retries
                why = "out of resources";
            }
            if (why == null && recipe.GetRequiredStation(1) && !(station && station.CheckUsable(player, showMessage: true))) why = "station unusable";
            if (why == "out of resources") player.Message(MessageHud.MessageType.Center, "$msg_missingrequirement");
            if (why != null)
            {
                StopQueue(why);
                return;
            }
            // Next single craft at amount 1 for every OnCraftPressed prefix (Morgott.Patcher RecipeChains runs before ours and
            // would read the full N, see the inputs left short and start an N-target chain on top of the queue).
            _queue.Pressed();
            var multi = _gui.m_multiCraftAmount;
            _restarting = true;
            _gui.m_multiCraftAmount = 1;
            try { _gui.OnCraftPressed(); }
            finally
            {
                _restarting = false;
                _gui.m_multiCraftAmount = multi;
            }
        }

        private void StopQueue(string why)
        {
            if (!_queue.Running) return;
            _queue.Stop();
            Plugin.Log.LogInfo($"[Morgott.UI] craft queue stopped at {_queue.Done.ToString(CultureInfo.InvariantCulture)}/{_queue.Total.ToString(CultureInfo.InvariantCulture)}: {why}");
        }

        // Glyph at the button's left (craft in the craft tab, upgrade otherwise) and the label in the span right of it
        // (approved mockup craft-progress.png, idle: pad 0.18 h | anvil 0.58 h | 0.21 h | text | 0.21 h; pads tightened to
        // 0.12 / 0.13 so RU "СОЗДАТЬ X 99" fits the 257-unit live row at the 16 px floor).
        // Root cause of 0.24.0 / 0.25.0 "anvil over the first letter": the glyph was placed from the label's
        // preferredWidth (clamped to the left edge for a wide label) while PlateLabelFit decided the glyph's side from
        // the drawn text bounds; a text already drawn under the glyph's centre made it no obstacle, so the label kept
        // centring over the whole plate (a stable overlap once d8a8cfc dropped the 0.88 condense). Now the glyph box is
        // fixed by the button alone and handed to PlateLabelFit as its lead: the text area starts gap after the glyph,
        // one line, auto-size steps the font down to fit (no x-scale: margins stay in the label's local units).
        private void CraftGlyph(TMP_Text label, Box b)
        {
            if (!_craftGlyph) return;
            var mark = _craftGlyph.GetComponent<SkinMark>();
            var role = _gui.InCraftTab() ? "craft.glyph.craft" : "craft.glyph.upgrade";
            if (mark && mark.Role != role)
            {
                mark.Role = role;
                mark.Outcome = Restyler.Apply(_craftGlyph, mark, ThemeTokens.Role(role)) ? Outcome.Styled : Outcome.Degraded;
                _craftGlyph.enabled = mark.Outcome == Outcome.Styled;
            }
            var lead = CraftingMath.LeadGlyph(b, ThemeTokens.GetFloat("share.craft.glyph.pad", 0.12f), ThemeTokens.GetFloat("share.craft.glyph.size", 0.58f));
            if (_craftGlyph.enabled) Geo.Place(_canvas, _craftGlyph.rectTransform, lead);
            // One pad on both sides of the text (share.craft.label.pad x h): centred in the span right of the glyph
            // (layout check button-skew measures the text's gaps to that span; the mockup's 0.16 / 0.26 averaged).
            var pad = ThemeTokens.GetFloat("share.craft.label.pad", 0.13f);
            if (label.TryGetComponent<PlateLabelFit>(out var fit) && !fit.Reverted)
                fit.Lead(_craftGlyph.enabled ? _craftGlyph : null, pad, pad, singleLine: true);
        }

        // Places a graphic keeping its aspect (icons).
        private void PlaceKeep(Image image, Box b, bool keep)
        {
            if (!image) return;
            if (keep && !image.preserveAspect) image.preserveAspect = true;
            Geo.Place(_canvas, image.rectTransform, b);
        }

        private void PlaceKeep(RectTransform rt, Box b, bool keep)
        {
            if (rt.TryGetComponent<Image>(out var image)) PlaceKeep(image, b, keep);
            else Geo.Place(_canvas, rt, b);
        }

        // One label: alignment, single line with ellipsis, auto-size between the floor and `size` (canvas units).
        private void Label(TMP_Text label, TextAlignmentOptions align, float size, bool upper = false)
        {
            if (label.alignment != align) label.alignment = align;
            if (label.textWrappingMode != TextWrappingModes.NoWrap) label.textWrappingMode = TextWrappingModes.NoWrap;
            if (label.overflowMode != TextOverflowModes.Ellipsis) label.overflowMode = TextOverflowModes.Ellipsis;
            if (upper && (label.fontStyle & FontStyles.UpperCase) != FontStyles.UpperCase) label.fontStyle |= FontStyles.UpperCase;
            var floor = Readable.ShrinkFloor(label, size);
            if (!label.enableAutoSizing || Mathf.Abs(label.fontSizeMax - size) > 0.1f || Mathf.Abs(label.fontSizeMin - floor) > 0.1f)
            {
                label.fontSizeMax = size;
                label.fontSizeMin = floor;
                label.enableAutoSizing = true;
            }
        }
    }
}
