using Morgott.Core;
using Morgott.UI.Api;
using System.Collections.Generic;
using Morgott.UI.GameScreens;
using Morgott.UI.InfoScreens;
using Morgott.UI.InventoryScreen;
using Morgott.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace Morgott.UI.PlayerHud
{
    // The bottom HUD panel, mockup bottom-hud-center-v2 (user approved 2026-10-26). The frame is the mockup's own
    // food 3 / potion 4 row (Codex clean, art\src\kit\panel_row.png) cut into full-height column slices and laid edge to
    // edge by StripMath: centre = left end | hotbar run | one ability slice per ability cell | right end; each wing =
    // inner cap | one segment per slot (growing outward) | round end medallion. Hotbar = player inventory row 0 in 8
    // cells, abilities 0..2 from the Morgott.UI.API ability registry (guardian power, Epic Loot set skill), food = one
    // socket per food slot of the live capacity (eaten foods in reading order, the rest empty), potions 0..N (capacity list "potions" = MorgottTweaks PotionSlotCount, else
    // the active EAQS quick cells). Counts are polled every frame (pull providers, cheap) and the geometry is recomputed
    // only when one of them or the screen / config changed (LayoutKey); every cell write is change-only, cells are
    // pooled, nothing allocates per frame.
    public sealed class HudStrip
    {
        public const int HotbarCells = 8;

        private readonly HudArt _art;
        private readonly RectTransform _root, _back;
        private RectTransform _front;
        // frame pieces: StripBack/WingLeft {Seg*, Inner, End}, StripBack/WingRight {...}, StripBack/Centre {BlockLeft,
        // Hotbar, Ability*, BlockRight}
        private readonly RectTransform _wingL, _wingR, _centre;
        private readonly Image _innerL, _innerR, _endL, _endR, _blockL, _hotbarArt, _blockR;
        private readonly List<Image> _segL = new List<Image>(4), _segR = new List<Image>(4), _abilityArt = new List<Image>(2);

        // Frame tint: the pieces are the mockup's own pixels (white = untinted).
        public const string FrameTint = "color.hud.panel.frame";

        private readonly StripCell[] _hotbar = new StripCell[HotbarCells];
        private readonly List<StripCell> _food = new List<StripCell>(5), _potions = new List<StripCell>(6), _abilities = new List<StripCell>(2);
        private readonly List<EaqsBridge.QuickInfo> _quick = new List<EaqsBridge.QuickInfo>(6);
        private StripInput[] _potionInput = new StripInput[6];
        private float _quickReadAt;
        private int _quickRevision;

        // Valid ability slots this frame: provider index + state.
        private readonly int[] _abilityIndex = new int[4];
        private readonly AbilitySlotState[] _abilityState = new AbilitySlotState[4];

        public int FoodCount { get; private set; }
        public int PotionCount { get; private set; }
        public int AbilityCount { get; private set; }
        public StripMath.Layout L;

        public HudStrip(HudArt art, RectTransform root)
        {
            _art = art;
            _root = root;
            _back = HudArt.Rect("StripBack", root);
            // Draw order: wings, then the centre; the bars follow (HudCluster), then the cells (BuildFront). The slices
            // butt edge to edge, so the order only matters at their anti-aliased silhouettes.
            _wingL = HudArt.Rect("WingLeft", _back);
            _wingR = HudArt.Rect("WingRight", _back);
            _innerL = Piece("Inner", _wingL, "sprite.hud.panel.food.in");
            _endL = Piece("End", _wingL, "sprite.hud.panel.food.end");
            _innerR = Piece("Inner", _wingR, "sprite.hud.panel.potion.in");
            _endR = Piece("End", _wingR, "sprite.hud.panel.potion.end");
            _centre = HudArt.Rect("Centre", _back);
            _blockL = Piece("BlockLeft", _centre, "sprite.hud.panel.block.l");
            _hotbarArt = Piece("Hotbar", _centre, "sprite.hud.panel.hotbar");
            _blockR = Piece("BlockRight", _centre, "sprite.hud.panel.block.r");
        }

        private Image Piece(string name, Transform parent, string token)
        {
            var img = _art.Image(name, parent, token, FrameTint, Image.Type.Simple);
            return img;
        }

        // Cells over the bars and panels: created after the bar views (sibling order = draw order).
        public void BuildFront()
        {
            _front = HudArt.Rect("StripCells", _root);
            for (var i = 0; i < HotbarCells; i++)
            {
                _hotbar[i] = new StripCell(_art, _front, "Hotbar" + i, CellKind.Hotbar);
                var input = _hotbar[i].Root.gameObject.AddComponent<StripInput>();
                input.Hotbar = i;
            }
            StripInput.FillTooltip = TooltipFor;
        }

        public void SetActive(bool on)
        {
            if (_back.gameObject.activeSelf != on) _back.gameObject.SetActive(on);
            if (_front && _front.gameObject.activeSelf != on) _front.gameObject.SetActive(on);
        }

        // ---- counts ----------------------------------------------------------------------------------------------

        public void Counts(Player p)
        {
            // One food cell per food SLOT of the current capacity, empty ones as bare sockets (user 2026-10-26 spec
            // correction: 0 eaten = 3 empty sockets, never a vanished wing). Capacity = the "food" capacity list, else
            // Morgott.Power's Core IPlayerStatsInfo.FoodSlots (4th slot gem), else vanilla Player.m_maxFoods 3
            // (Player.cs:330); never fewer cells than eaten foods.
            // Morgott.Power belt on (BeltBridge): both wings = its cells (IBeltApi.Capacity, food cells = the food cap, so the
            // eaten foods always fit); EAQS quick slots are off then (belt replaces them, Codex 2026-10-29).
            _belt = BeltBridge.On;
            FoodCount = _belt ? StripMath.WingSlots(BeltBridge.Capacity(p, BeltMath.Food), p.GetFoods().Count)
                : StripMath.WingSlots(FoodCapacity(p), p.GetFoods().Count);
            if (Time.unscaledTime >= _quickReadAt)
            {
                _quickReadAt = Time.unscaledTime + 2f; // EAQS slot set changes only with its config / equipment
                var before = _quick.Count;
                EaqsBridge.ReadQuick(_quick);
                if (_quick.Count != before) _quickRevision++;
            }
            // Potion cells = MorgottTweaks PotionSlotCount (capacity list "potions"), clamped to EAQS's quick cells; without
            // the provider, EAQS's own quick slot count.
            PotionCount = _belt ? BeltBridge.Capacity(p, BeltMath.Potion)
                : Providers.TryCapacity("potions", p, out var pc) && pc.Valid ? Mathf.Clamp(pc.Count, 0, _quick.Count > 0 ? _quick.Count : 6) : ActiveQuick();
            // 1..2 ability cells (mockup hud-4M3): the guardian power and the equipped Epic Loot set skill; only valid
            // slots take a cell, the block closes its width around them.
            var max = Mathf.Clamp((int)ThemeTokens.GetFloat("count.hud.ability.max", 2f), 0, _abilityIndex.Length);
            var n = 0;
            for (var i = 0; i < Providers.AbilitySlotCount && n < max; i++)
            {
                if (!Providers.TryAbility(i, p, out var s, out _)) continue;
                _abilityIndex[n] = i;
                _abilityState[n] = s;
                n++;
            }
            AbilityCount = n;
        }

        private static int FoodCapacity(Player p)
        {
            if (Providers.TryCapacity("food", p, out var c) && c.Valid) return c.Count;
            return InfoScreens.StatsSources.FoodSlots(p);
        }

        private int ActiveQuick()
        {
            var n = 0;
            for (var i = 0; i < _quick.Count; i++) if (_quick[i].Active) n++;
            return n;
        }

        public int LayoutKey()
        {
            unchecked
            {
                var h = FoodCount;
                h = h * 31 + PotionCount;
                h = h * 31 + AbilityCount;
                h = h * 31 + _quickRevision;
                return h;
            }
        }


        // ---- layout ----------------------------------------------------------------------------------------------

        // Panel art geometry (theme size.hud.panel.*, art px = mockup 1080p px of the row; measured on panel_row.png).
        private static float P(string name, float fallback) => ThemeTokens.GetFloat("size.hud.panel." + name, fallback);

        private static StripMath.WingArt WingArt(string side, int arts) => new StripMath.WingArt
        {
            InnerW = P(side + ".in.w", 0f),
            SegW = P(side + ".seg.w", 0f),
            EndW = P(side + ".end.w", 0f),
            SlotY = P(side + ".slot.y", 0f),
            EndJoint = P(side + ".end.joint", 0f),
            Arts = arts
        };

        public StripMath.Input Input(float width)
        {
            var cell = ThemeTokens.GetFloat("size.hud.strip.cell", 85f);
            return new StripMath.Input
            {
                Width = width,
                Unit = P("unit", 85f / 70f),
                CenterDX = ThemeTokens.GetFloat("size.hud.strip.center.dx", 0f),
                H = P("h", 162f),
                EndLW = P("block.l.w", 0f),
                HotbarW = P("hotbar.w", 0f),
                AbilityW = P("ability.w", 0f),
                EndRW = P("block.r.w", 0f),
                // every hotbar cell is the inventory slot (HudCluster maps size.hud.strip.cell onto it)
                Cell = cell,
                CellH = cell,
                AbilityCell = ThemeTokens.GetFloat("size.hud.strip.ability.cell", cell),
                HotbarC0 = P("hotbar.c0", 0f),
                HotbarPitch = P("hotbar.pitch", 0f),
                AbilityC = P("ability.c", 0f),
                CellsCY = P("cells.cy", 0f),
                BarsL = P("bars.l", 0f),
                BarsR = P("bars.r", 0f),
                BarsB = P("bars.b", 0f),
                BarsT = P("bars.t", 0f),
                WingTop = P("wing.top", 0f),
                FoodArt = WingArt("food", (int)ThemeTokens.GetFloat("count.hud.panel.food.arts", 1f)),
                PotionArt = WingArt("potion", (int)ThemeTokens.GetFloat("count.hud.panel.potion.arts", 1f)),
                FoodCell = ThemeTokens.GetFloat("size.hud.strip.food.size", cell),
                PotionCell = ThemeTokens.GetFloat("size.hud.strip.potion.size", cell),
                // the food disc sits above the timer band (StripCell.Size): half the band above the cell centre
                FoodLift = ThemeTokens.GetFloat("size.hud.strip.food.size", cell) * Mathf.Clamp(ThemeTokens.GetFloat("share.hud.strip.timer.band", 0.27f), 0f, 0.5f) / 2f,
                WingMax = (int)ThemeTokens.GetFloat("count.hud.strip.wing.max", 0f),
                Hotbar = HotbarCells,
                Abilities = AbilityCount,
                Food = FoodCount,
                Potions = PotionCount
            };
        }

        public void Apply(in StripMath.Layout l, in StripMath.Input i)
        {
            L = l;
            Frame(l, i);
            for (var n = 0; n < HotbarCells; n++)
            {
                var c = _hotbar[n];
                c.Size(i.Cell, i.CellH, ThemeTokens.GetFloat("size.hud.strip.dur", 10f), false);
                c.Place(StripMath.CellX(l.HotbarX, n, i.Cell, l.Gap), l.CellsY);
            }
            Pool(_abilities, AbilityCount, "Ability", CellKind.Hotbar);
            for (var n = 0; n < AbilityCount; n++)
            {
                var c = _abilities[n];
                var ac = i.AbilityCell;
                c.Size(ac, ac, 0f, false);
                c.Place(l.AbilityLeft(n, ac), l.CellsY - (ac - i.CellH) / 2f); // centred on the hotbar row
                c.Root.GetComponent<StripInput>().Ability = _abilityIndex[n];
            }
            Pool(_food, l.FoodShown, "Food", CellKind.Food);
            for (var n = 0; n < l.FoodShown; n++)
            {
                _food[n].Size(l.FoodCell, 0f, true);
                _food[n].Place(l.FoodLeft(n), l.FoodY);
            }
            Pool(_potions, l.PotionShown, "Potion", CellKind.Potion);
            for (var n = 0; n < l.PotionShown; n++)
            {
                _potions[n].Size(l.PotionCell, l.PotionH, 0f, false);
                _potions[n].Place(l.PotionLeft(n), l.PotionY);
                _potions[n].Key(n < _quick.Count ? EaqsKey(_quick[n].Key) : null);
            }
        }

        // Frame slices on their StripMath boxes; a wing without slots is not drawn at all.
        private void Frame(in StripMath.Layout l, in StripMath.Input i)
        {
            _lap = P("lap", 0f) * l.Unit;
            Box(_centre, l.CenterX, 0f, l.CenterW, l.Height);
            Place(_blockL, Local(l.EndL, l.CenterX));
            Place(_hotbarArt, Local(l.Hotbar, l.CenterX));
            Place(_blockR, Local(l.EndR, l.CenterX));
            while (_abilityArt.Count < AbilityCount)
            {
                var a = Piece("Ability" + _abilityArt.Count, _centre, "sprite.hud.panel.ability");
                a.transform.SetSiblingIndex(_blockR.transform.GetSiblingIndex());
                _abilityArt.Add(a);
            }
            for (var n = 0; n < _abilityArt.Count; n++)
            {
                Show(_abilityArt[n], n < AbilityCount);
                if (n < AbilityCount) Place(_abilityArt[n], new StripMath.Box(l.AbilityX0 + n * l.AbilitySliceW - l.CenterX, 0f, l.AbilitySliceW, l.Height));
            }
            WingPieces(l.WingL, l.WingH, _wingL, _innerL, _endL, _segL, "sprite.hud.panel.food.seg", i.FoodArt.Arts);
            WingPieces(l.WingR, l.WingH, _wingR, _innerR, _endR, _segR, "sprite.hud.panel.potion.seg", i.PotionArt.Arts);
        }

        // Composed wing: inner cap, segments (pooled, each with its row slice StripMath.SegArt), end medallion.
        private void WingPieces(in StripMath.WingRun r, float top, RectTransform box, Image inner, Image end, List<Image> segs, string segToken, int arts)
        {
            var on = r.Slots > 0;
            if (box.gameObject.activeSelf != on) box.gameObject.SetActive(on);
            if (!on) return;
            // the box = the wing's drawn extent (up to the end medallion's top); the full-height slices reach past it
            Box(box, r.X, 0f, r.Right - r.X, top);
            Place(inner, Local(r.Inner, r.X));
            Place(end, Local(r.End, r.X));
            while (segs.Count < r.Slots)
            {
                var s = Piece("Seg" + segs.Count, box, segToken + "0");
                s.transform.SetSiblingIndex(0); // under the caps
                segs.Add(s);
            }
            for (var k = 0; k < segs.Count; k++)
            {
                Show(segs[k], k < r.Slots);
                if (k >= r.Slots) continue;
                var token = segToken + StripMath.SegArt(k, r.Slots, arts);
                var sprite = ThemeTokens.GetSprite(token);
                if (sprite && segs[k].sprite != sprite) segs[k].sprite = sprite;
                Place(segs[k], Local(r.Seg(k), r.X));
            }
        }

        private static StripMath.Box Local(in StripMath.Box b, float x0) => new StripMath.Box(b.X - x0, b.Y, b.W, b.H);

        // Each slice carries size.hud.panel.lap art px of its neighbours on both sides (cuts.json panel_*): drawn that much
        // wider, so the bilinear edge texel of one slice lies over the next one's opaque art (run 20261026-145708: 1 px
        // background seams at every slice joint).
        private float _lap;

        private void Place(Image img, in StripMath.Box b) => Box(img.rectTransform, b.X - _lap, b.Y, b.W + 2f * _lap, b.H);

        private static void Show(Image img, bool on)
        {
            on = on && img.sprite;
            if (img.gameObject.activeSelf != on) img.gameObject.SetActive(on);
        }

        private static string EaqsKey(string text) => string.IsNullOrEmpty(text) ? null : EpicLootBridge.Label(text);

        private StripCell MakeAbility(int n)
        {
            var c = new StripCell(_art, _front, "Ability" + n, CellKind.Hotbar);
            c.Root.gameObject.AddComponent<StripInput>();
            return c;
        }

        private void Pool(List<StripCell> list, int n, string name, CellKind kind)
        {
            while (list.Count < n)
            {
                var c = name == "Ability" ? MakeAbility(list.Count) : new StripCell(_art, _front, name + list.Count, kind);
                // Press / drop on a potion cell = on its EAQS quick cell (StripInput; cell set by Fill). An empty potion
                // slot keeps its cell (capacity, drop target, key label) with no placeholder art (Codex call 2026-10-26).
                if (name == "Potion") c.Root.gameObject.AddComponent<StripInput>().Potion = list.Count;
                if (name == "Food") c.Root.gameObject.AddComponent<StripInput>().Food = list.Count; // hover: tooltip only
                list.Add(c);
            }
            for (var i = 0; i < list.Count; i++) list[i].SetActive(i < n);
        }

        // ---- per-frame content -----------------------------------------------------------------------------------

        public void Fill(Player p, HotkeyBar mainBar, HotkeyBar quickBar)
        {
            var inv = p.GetInventory();
            var pad = ZInput.IsGamepadActive();
            var selected = pad && mainBar ? mainBar.m_selected : -1;
            for (var i = 0; i < HotbarCells; i++)
            {
                var c = _hotbar[i];
                var item = i < inv.GetWidth() ? inv.GetItemAt(i, 0) : null;
                c.Key(pad ? null : KeyLabel(i));
                ItemCell(c, p, item, i == selected);
            }
            var quickSel = pad && quickBar && !_belt ? quickBar.m_selected : -1;
            if (_belt) BeltPotions(p, pad);
            else QuickPotions(p, inv, quickSel);
            if (_belt) BeltFood(p, pad);
            else FoodCells(p);
            for (var i = 0; i < AbilityCount; i++) AbilityFill(_abilities[i], _abilityState[i]);
            Hovers(pad, selected, quickSel);
        }

        // Potion cells = EAQS quick cells (no MorgottTweaks belt).
        private void QuickPotions(Player p, Inventory inv, int quickSel)
        {
            for (var i = 0; i < L.PotionShown && i < _potions.Count; i++)
            {
                var item = i < _quick.Count ? inv.GetItemAt(_quick[i].Pos.x, _quick[i].Pos.y) : null;
                if (_potionInput.Length < _potions.Count) System.Array.Resize(ref _potionInput, _potions.Count);
                var input = _potionInput[i] ? _potionInput[i] : _potionInput[i] = _potions[i].Root.GetComponent<StripInput>();
                if (input)
                {
                    input.HasCell = i < _quick.Count;
                    if (input.HasCell) input.Cell = _quick[i].Pos;
                }
                ItemCell(_potions[i], p, item, i == quickSel);
                _potions[i].Durability(-1f, false);
            }
        }

        // ---- hover: frame + item tooltip ---------------------------------------------------------------------

        // Hover frame on the hovered cell (pointer, or the gamepad hotbar / quick cursor while the inventory is open:
        // HotkeyBar keeps its cursor in play, InventoryGrid shows its gamepad selection only in the open GUI) and its
        // tooltip refreshed every frame like InventoryGrid.UpdateGui does for the hovered element (InventoryGrid.cs:361-364).
        private void Hovers(bool pad, int selected, int quickSel)
        {
            var open = InventoryGui.IsVisible();
            for (var i = 0; i < HotbarCells; i++) Hover(_hotbar[i], pad && open && i == selected);
            var p = _belt && pad && open ? Player.m_localPlayer : null;
            for (var i = 0; i < _potions.Count && i < L.PotionShown; i++)
                Hover(_potions[i], pad && open && (p ? BeltFocus(p, BeltMath.Potion, i) : !_belt && i == quickSel));
            for (var i = 0; i < _food.Count && i < L.FoodShown; i++) Hover(_food[i], p && BeltFocus(p, BeltMath.Food, i));
            for (var i = 0; i < _abilities.Count && i < AbilityCount; i++) Hover(_abilities[i], false);
        }

        private void Hover(StripCell c, bool padFocus)
        {
            var input = c.Input ? c.Input : c.Input = c.Root.GetComponent<StripInput>();
            if (!input) return;
            EnsureTooltip(input, c);
            var on = input.Hovered || padFocus;
            c.Hover(on);
            if (on && input.Tooltip) TooltipFor(input);
        }

        // The grid element's own tooltip prefab (InventoryElement.m_tooltip.m_tooltipPrefab, as InventorySkin reads it),
        // so the strip tooltip is the same instance kind TooltipAdapter restyles and lifts.
        private static GameObject _tooltipPrefab;

        // A bar hit area's tooltip (StripInput.Pool), made on its first hover: same prefab as the cells, no gamepad focus object
        // (the gamepad reads the same reserve parts in the stats window breakdown).
        public static void EnsurePoolTooltip(StripInput input) => EnsureTooltip(input, null);

        private static void EnsureTooltip(StripInput input, StripCell c)
        {
            if (input.Tooltip) return;
            if (!_tooltipPrefab)
            {
                var gui = InventoryGui.instance;
                var element = gui && gui.m_playerGrid && gui.m_playerGrid.m_elementPrefab ? gui.m_playerGrid.m_elementPrefab.GetComponent<InventoryElement>() : null;
                _tooltipPrefab = element && element.m_tooltip ? element.m_tooltip.m_tooltipPrefab : null;
                if (!_tooltipPrefab) return;
            }
            var tip = input.gameObject.AddComponent<UITooltip>();
            tip.m_tooltipPrefab = _tooltipPrefab;
            if (c != null) tip.m_gamepadFocusObject = c.HoverObject; // gamepad: shown while the cell's hover frame is (UITooltip.LateUpdate)
            input.Tooltip = tip;
        }

        // Topic / text of a cell's tooltip; false (cleared) for an empty cell.
        private bool TooltipFor(StripInput input)
        {
            var p = Player.m_localPlayer;
            var tip = input.Tooltip;
            if (!tip) return false;
            string topic = "", text = "";
            if (p && input.Pool != null)
            {
                ReserveTooltip(p, input.Pool, ref topic, ref text);
                tip.Set(topic, text);
                return text.Length > 0;
            }
            if (p && _belt && (input.Potion >= 0 || input.Food >= 0))
            {
                // Belt cell: MT's own localized tooltip (name x count, auto state, mouse help, key, auto rule).
                var kind = input.Potion >= 0 ? BeltMath.Potion : BeltMath.Food;
                var index = input.Potion >= 0 ? input.Potion : input.Food;
                var has = BeltBridge.TryGet(p, kind, index, out var cell);
                topic = has ? cell.ItemName ?? "" : "";
                text = BeltBridge.Tooltip(kind, index);
                // a running food first (MT keeps the cell's Player.Food; vanilla CanEat allows one food per name)
                Player.Food food = null;
                if (has && kind == BeltMath.Food && cell.Active)
                {
                    var foods = p.GetFoods();
                    for (var i = 0; i < foods.Count; i++)
                    {
                        if (foods[i].m_item?.m_shared.m_name == cell.ActiveName) { food = foods[i]; break; }
                    }
                }
                if (food != null)
                {
                    topic = cell.ActiveName;
                    text = FoodTip(food) + (text.Length > 0 ? "\n\n" + text : "");
                }
                tip.Set(topic, text);
                return topic.Length > 0 || text.Length > 0;
            }
            if (p)
            {
                ItemDrop.ItemData item = null;
                var inv = p.GetInventory();
                if (input.Hotbar >= 0) item = input.Hotbar < inv.GetWidth() ? inv.GetItemAt(input.Hotbar, 0) : null;
                else if (input.Potion >= 0) item = input.Potion < _quick.Count ? inv.GetItemAt(_quick[input.Potion].Pos.x, _quick[input.Potion].Pos.y) : null;
                else if (input.Food >= 0)
                {
                    var foods = p.GetFoods();
                    if (input.Food < foods.Count && foods[input.Food].m_item != null)
                    {
                        topic = foods[input.Food].m_item.m_shared.m_name;
                        text = FoodTip(foods[input.Food]);
                    }
                }
                else if (input.Ability >= 0 && Providers.AbilityId(input.Ability) == "guardian.power")
                {
                    // the guardian power: its status effect's name + tooltip (vanilla TextsDialog.AddActiveEffects style)
                    p.GetGuardianPowerHUD(out var se, out _);
                    if (se)
                    {
                        topic = se.m_name;
                        text = se.GetTooltipString();
                    }
                }
                if (item != null)
                {
                    topic = item.m_shared.m_name;
                    text = item.GetTooltip();
                }
            }
            tip.Set(topic, text);
            return topic.Length > 0 || text.Length > 0;
        }
        // A running food: current / max pools, regen per second, time left (m_time drains by Game.m_foodRate per second,
        // Player.cs:2427), then its consume status effect (Hearthcraft infused dishes / creams) as vanilla lists one.
        private static string FoodTip(Player.Food food)
        {
            var s = food.m_item.m_shared;
            var text = HudMath.FoodText(food.m_health, s.m_food, food.m_stamina, s.m_foodStamina, food.m_eitr, s.m_foodEitr,
                StatsMath.FoodRegenPerSecond(s.m_foodRegen), Mathf.Max(0f, food.m_time) / Mathf.Max(Game.m_foodRate, 1e-4f),
                "$ui_stats_per_second",
                ActiveEffectsPage.Hex("color.hud.edge.health", new Color(1f, 0.5f, 0.5f)),
                ActiveEffectsPage.Hex("color.hud.edge.stamina", new Color(1f, 1f, 0.5f)),
                ActiveEffectsPage.Hex("color.hud.edge.eitr", new Color(0.56f, 0.56f, 1f)),
                ActiveEffectsPage.Hex("color.text.ember", new Color(1f, 0.55f, 0.2f)));
            var se = s.m_consumeStatusEffect;
            return se ? text + $"\n\n<color={ActiveEffectsPage.Hex("color.text.active", new Color(0.91f, 0.71f, 0.29f))}>{se.m_name}</color>\n{se.GetTooltipString()}" : text;
        }

        // Reserve parts of a pool (ResourceState from the providers, MorgottTweaks auras / summons): nothing (empty text)
        // while nothing is reserved or the provider's state is stale (its Available off the game's current max).
        private static void ReserveTooltip(Player p, string pool, ref string topic, ref string text)
        {
            var isEs = pool == ResourcePools.EnergyShield;
            if (!Providers.TryResource(pool, p, isEs, out var s) || !HudMath.ReserveShown(s.ReservedAuras, s.ReservedSummons)) return;
            if (!isEs)
            {
                var gameMax = pool == ResourcePools.Health ? p.GetMaxHealth() : pool == ResourcePools.Stamina ? p.GetMaxStamina() : p.GetMaxEitr();
                if (Mathf.Abs(s.Available - gameMax) > 0.5f + 0.01f * gameMax) return;
            }
            var loc = Localization.instance;
            string L(string key) => loc != null ? loc.Localize(key) : key;
            topic = L(isEs ? "$ui_stats_es" : pool == ResourcePools.Health ? "$ui_stats_health" : pool == ResourcePools.Stamina ? "$ui_stats_stamina" : "$ui_stats_eitr");
            text = HudMath.ReserveText(s.Available, s.Max, s.ReservedAuras, s.ReservedSummons,
                L("$ui_reserve_available"), L("$ui_reserve_auras"), L("$ui_reserve_summons"));
        }

        private static readonly string[] Digits = { "1", "2", "3", "4", "5", "6", "7", "8" };
        private static string KeyLabel(int i) => i < Digits.Length ? Digits[i] : null;

        private static void ItemCell(StripCell c, Player p, ItemDrop.ItemData item, bool selected, bool belt = false)
        {
            c.Empty(item == null);
            if (item == null)
            {
                if (!belt)
                {
                    c.Icon(null, Color.white);
                    c.Count(0);
                    c.Glow(selected);
                }
                c.Rim(false, default);
                c.Durability(-1f, false);
                MagazinePips.Hide(c.Root);
                return;
            }
            Magazine(c, item);
            if (!belt)
            {
                c.Icon(item.GetIcon(), Color.white);
                c.Count(item.m_shared.m_maxStackSize > 1 ? item.m_stack : 0);
                // Selection = teal glow outside the cell: equipped / queued for equip, or the gamepad's hotbar cursor.
                c.Glow(selected || item.m_equipped || p.IsEquipActionQueued(item));
            }
            if (!ReferenceEquals(c.RarityItem, item) || Time.unscaledTime >= c.RarityAt)
            {
                c.RarityItem = item;
                c.RarityAt = Time.unscaledTime + 5f; // Epic Loot rebuilds its magic data per read (allocates): rarely
                c.RarityMagic = EpicLootBridge.Rarity(item, out c.RarityColor);
            }
            c.Rim(c.RarityMagic, c.RarityColor);
            var dur = item.m_shared.m_useDurability && item.m_durability < item.GetMaxDurability();
            c.Durability(dur ? item.GetDurabilityPercentage() : -1f, dur && item.m_durability <= 0f);
        }

        // Crossbow magazine dots (MagazinePips): the strip's durability pill hangs under the cell, so the row sits where an
        // inventory cell of this size has its pill (InventoryMath.Cell, the grid's own tokens) - same look in both places.
        private static void Magazine(StripCell c, ItemDrop.ItemData item)
        {
            if (!MagazinePips.IsCandidate(item))
            {
                MagazinePips.Hide(c.Root);
                return;
            }
            var r = c.Root.rect;
            var dur = InventoryScreen.InventoryMath.Cell(r.width, r.height, InventoryScreen.GridCellLook.Tokens).Durability;
            MagazinePips.Apply(c.Root, item, dur.X, dur.Y, Mathf.Abs(c.Root.lossyScale.y));
        }

        // ---- belt cells (MorgottTweaks Belt, BeltBridge), user-delegated pick with Codex 2026-10-29: mockup
        // docs\mockups\belt\a-wings-extended.png (A 8/10 vs B 5/10). Per cell: stored icon + count; Active = draining ring
        // (food gold, potion teal) + "12m" / "45s" timer, a different active item in the centre with the stack as "xN";
        // Auto = soft teal glow + "A" pip top-right (the glow never replaces the ring); cooldown = grey sector; Blocked =
        // icon alpha 0.45, ring / glow off, pip kept; GearGranted = gem at 12 o'clock; potion key top-left ("Alt+1"). ----

        private bool _belt;
        private BeltSlotState _cell;

        private void BeltPotions(Player p, bool pad)
        {
            for (var i = 0; i < L.PotionShown && i < _potions.Count; i++)
            {
                var c = _potions[i];
                var has = BeltBridge.TryGet(p, BeltMath.Potion, i, out _cell);
                if (_potionInput.Length < _potions.Count) System.Array.Resize(ref _potionInput, _potions.Count);
                var input = _potionInput[i] ? _potionInput[i] : _potionInput[i] = c.Root.GetComponent<StripInput>();
                if (input) input.HasCell = false; // presses go to the belt (StripInput.BeltCell), never to a grid cell
                ItemCell(c, p, has ? _cell.Item : null, false, belt: true); // count / glow: BeltState (no per-frame flip)
                c.Durability(-1f, false);
                var capturing = BeltRebind.IsCapturingSlot(BeltMath.Potion, i);
                c.Capturing(capturing);
                // < 48 px wide (Codex compare): no key label in the HUD, the tooltip carries it; capture "..." always shows
                c.Key(capturing ? "..." : pad || !has || c.PixelWidth < 48f ? null : _cell.HotkeyLabel);
                BeltState(c, has, "color.hud.belt.ring.potion");
            }
        }

        private void BeltFood(Player p, bool pad)
        {
            for (var i = 0; i < L.FoodShown && i < _food.Count; i++)
            {
                var c = _food[i];
                var has = BeltBridge.TryGet(p, BeltMath.Food, i, out _cell);
                c.Empty(!has || (!_cell.Icon && !_cell.ActiveIcon));
                var capturing = BeltRebind.IsCapturingSlot(BeltMath.Food, i);
                c.Capturing(capturing);
                c.Key(capturing ? "..." : pad || !has || c.PixelWidth < 48f ? null : _cell.HotkeyLabel); // FoodKey1..5 (unbound by default = "")
                BeltState(c, has, "color.hud.belt.ring.food");
            }
        }

        // The shared state layer of a belt cell (_cell = its snapshot).
        private void BeltState(StripCell c, bool has, string ringToken)
        {
            c.TimerSuffix(true);
            if (!has)
            {
                c.Icon(null, Color.white);
                c.Ring(-1f, default);
                c.Timer(-1f, true);
                c.Sweep(0f);
                c.Glow(false);
                c.Pip(false);
                c.Gem(false);
                return;
            }
            // the stored item's icon while stocked; the running effect's icon only once the stack is gone (Codex compare:
            // the status icon over a stocked cell read as a different item); count = the stored stack, 1 included, like the
            // hotbar's amount (vanilla HotkeyBar: any stackable; run 20261121-224313: the last mead showed no count)
            var icon = _cell.Icon ? _cell.Icon : _cell.Active ? _cell.ActiveIcon : null;
            var blocked = _cell.Blocked;
            c.Icon(icon, blocked ? ThemeTokens.GetColor("color.hud.belt.blocked", new Color(1f, 1f, 1f, 0.45f)) : Color.white);
            c.Count(_cell.Item != null && _cell.Item.m_shared.m_maxStackSize > 1 ? _cell.Count : 0); // = the hotbar's gate
            var active = _cell.Active && !blocked;
            c.Ring(active ? Mathf.Max(0f, BeltMath.Fraction(_cell.ActiveRemaining, _cell.ActiveTotal)) : -1f,
                ThemeTokens.GetColor(ringToken, Color.cyan));
            c.Timer(_cell.Active ? _cell.ActiveRemaining : -1f, true);
            c.SweepTint(ThemeTokens.GetColor("color.hud.belt.cooldown", new Color(0.35f, 0.39f, 0.42f, 0.65f)));
            c.Sweep(BeltMath.Cooldown(_cell.CooldownRemaining, _cell.CooldownTotal));
            // auto marks only on a cell with something in it (run 20261029-025439: food auto defaults ON, so every empty
            // food socket glowed with an "A"; mockup A marks the stocked auto cell only)
            var stocked = _cell.Count > 0 || _cell.Active;
            c.Glow(_cell.Auto && stocked && !blocked);
            c.Pip(_cell.Auto && stocked);
            c.Gem(_cell.GearGranted && _cell.Unlocked);
        }
        // Gamepad focus of the belt row (BeltPad) on cell (kind, i).
        private static bool BeltFocus(Player p, int kind, int i) => BeltPad.Cell(p, out var k, out var n) && k == kind && n == i;

        private void FoodCells(Player p)
        {
            var foods = p.GetFoods();
            var ring = ThemeTokens.GetColor("color.hud.strip.food.ring", Color.white);
            for (var i = 0; i < L.FoodShown && i < _food.Count; i++)
            {
                var c = _food[i];
                var food = i < foods.Count ? foods[i] : null;
                var has = food != null && food.m_item != null;
                c.Empty(!has);
                if (!has)
                {
                    c.Icon(null, Color.white);
                    c.Ring(-1f, ring);
                    c.Timer(-1f, true);
                    continue;
                }
                // Pulses when it can be eaten again (Hud.cs:1028-1031); ring = time left / burn time; timer on its arc.
                var tint = food.CanEatAgain() ? new Color(1f, 1f, 1f, 0.7f + Mathf.Sin(Time.time * 5f) * 0.3f) : Color.white;
                c.Icon(food.m_item.GetIcon(), tint);
                var burn = food.m_item.m_shared.m_foodBurnTime;
                c.Ring(burn > 0f ? Mathf.Clamp01(food.m_time / burn) : 0f, ring);
                c.Timer(food.m_time / Game.m_foodRate, true);
            }
        }

        // Ability cell (mockup hud-4M3 F / G cells): icon, key top-left, cooldown = cyan arc running out + dimmed icon,
        // active effect = ring.
        private static void AbilityFill(StripCell c, in AbilitySlotState s)
        {
            c.Empty(false);
            var cooling = s.CooldownLeft > 0f;
            c.Icon(s.Icon, cooling ? ThemeTokens.GetColor("color.hud.gp.cooldown", new Color(1f, 1f, 1f, 0.45f)) : Color.white);
            c.Key(s.Key);
            c.Sweep(0f);
            var active = s.ActiveLeft > 0f;
            var arc = cooling && s.CooldownTotal > 0f ? 1f - Mathf.Clamp01(s.CooldownLeft / s.CooldownTotal)
                : active && s.ActiveTotal > 0f ? Mathf.Clamp01(s.ActiveLeft / s.ActiveTotal) : -1f;
            c.Ring(arc, ThemeTokens.GetColor("color.hud.glyph", Color.cyan));
            c.Timer(cooling ? s.CooldownLeft : active ? s.ActiveLeft : -1f, false);
            c.Glow(false);
        }

        // Potion cell i as a box of the strip root (inventory EAQS quick cells sit on it while the inventory is open).
        public bool PotionBox(int i, out Vector2 bottomLeft, out float side)
        {
            bottomLeft = default;
            side = 0f;
            if (i < 0 || i >= L.PotionShown) return false;
            bottomLeft = new Vector2(L.PotionLeft(i), L.PotionY);
            side = Mathf.Min(L.PotionCell, L.PotionH);
            return true;
        }

        // Visible potion cell i (shown cells only): the EAQS quick cell of the open inventory is placed exactly over it.
        public RectTransform PotionRect(int i) => i >= 0 && i < L.PotionShown && i < _potions.Count && _potions[i] != null && _potions[i].Root.gameObject.activeInHierarchy ? _potions[i].Root : null;

        public RectTransform HotbarRect(int i) => i >= 0 && i < HotbarCells && _hotbar[i] != null ? _hotbar[i].Root : null;

        // Box with its bottom-left at (x, y) in the parent's units.
        private static void Box(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            if (rt.pivot != Vector2.zero) rt.pivot = Vector2.zero;
            var p = new Vector2(x, y);
            var s = new Vector2(Mathf.Max(0f, w), Mathf.Max(0f, h));
            if (rt.anchoredPosition != p) rt.anchoredPosition = p;
            if (rt.sizeDelta != s) rt.sizeDelta = s;
        }
    }
}
