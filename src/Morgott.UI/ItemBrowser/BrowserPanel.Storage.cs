using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Morgott.Core;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Morgott.UI.ItemBrowser
{
    // STORAGE tab (approved mockup D:\tmp\cx-storage\network-storage-v2.png): the grid of this panel in storage mode, fed by
    // Core INetworkStorage (owner Morgott.Patcher) - network line, "All" + categories, cells with the network count, take
    // bar. The tab exists only while the current station is in a network (StoreTick).
    public sealed partial class BrowserPanel
    {
        public const string StoreTabName = "MorgottStorageTab";
        private const float StoreAllW = 52f, BarH = 104f, BarBtnH = 40f;

        private Button _storeTab;
        private bool _storage, _busy, _dropAmount;
        private List<StorageEntry> _stock = new List<StorageEntry>(), _tmp = new List<StorageEntry>();
        private List<StorageEntry> _rows = new List<StorageEntry>(); // grid cells in storage mode, parallel to _results
        private int _chests, _netStations, _amount = -1, _barStack = 1, _barMax;
        private float _stockNext;
        private CraftingStation _stockStation;
        private StorageEntry _sel;

        private TMP_Text _netLine, _barName, _barFree, _barKeys, _amountText, _stackLabel, _takeLabel, _allLabel;
        private Image _selHalo, _selRim, _barRule, _barIcon, _amountBack, _takeHalo;
        private TMP_InputField _amountField;
        private Button _bStack, _bMinus, _bPlus, _bTake, _bAll;
        private TMP_Text _minusLabel, _plusLabel;

        private void BuildStore(Transform g)
        {
            _netLine = Txt(g, "NetworkLine", "text.body", TextAlignmentOptions.Left);
            _selHalo = Img(g, "SelectedHalo", "ib.halo"); // built before the cells: drawn behind them
            _selRim = Img(g, "SelectedRim", "ib.rim"); // raised over the cells when placed (LayoutGrid)
            _barRule = Img(g, "TakeRule", "ib.rule");
            _barIcon = Img(g, "TakeIcon", "content");
            _barName = Txt(g, "TakeName", "text.body", TextAlignmentOptions.Left);
            _barFree = Txt(g, "FreeSlots", "text.muted", TextAlignmentOptions.Right);
            _barKeys = Txt(g, "TakeKeys", "text.muted", TextAlignmentOptions.Left, FontStyles.Italic);
            _bStack = Btn(g, "TakeStack", "ib.square", out _stackLabel, () => { DropAmountFocus(); _amount = _barStack; _dirty = true; });
            _bMinus = Btn(g, "TakeMinus", "ib.square", out _minusLabel, () => StepAmount(-1));
            _amountBack = Img(g, "TakeAmount", "ib.square", true);
            _amountField = BuildAmountField(_amountBack, out _amountText);
            _bPlus = Btn(g, "TakePlus", "ib.square", out _plusLabel, () => StepAmount(1));
            _takeHalo = Img(g, "TakeHalo", "ib.halo");
            _bTake = Btn(g, "Take", "ib.square", out _takeLabel, TakeFromBar, "text.ember");
            _bAll = Btn(g, "TakeAll", "ib.square", out _allLabel, () => { DropAmountFocus(); Take(_barMax); });
            foreach (var c in new Component[] { _bStack, _bMinus, _amountBack, _bPlus, _bTake, _bAll }) c.gameObject.AddComponent<CanvasGroup>();
        }

        private sealed class AmountInputField : TMP_InputField
        {
            public override void LateUpdate()
            {
                // TMP's deferred activation re-selects the field even after a forced drop or interactable = false.
                if (!isFocused && (!IsInteractable() || !EventSystem.current || EventSystem.current.currentSelectedGameObject != gameObject)) return;
                base.LateUpdate();
            }
        }

        private TMP_InputField BuildAmountField(Image back, out TMP_Text text)
        {
            // Inactive while adding TMP_InputField so textViewport/textComponent exist before TMP's first OnEnable creates the caret.
            back.gameObject.SetActive(false);
            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            area.SetParent(back.rectTransform, false);
            area.anchorMin = new Vector2(0.08f, 0.08f);
            area.anchorMax = new Vector2(0.92f, 0.92f);
            area.offsetMin = area.offsetMax = Vector2.zero;
            text = Txt(area, "Text", "text.body", TextAlignmentOptions.Center);
            text.overflowMode = TextOverflowModes.Overflow;
            var trt = text.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = trt.offsetMax = Vector2.zero;
            var f = back.gameObject.AddComponent<AmountInputField>();
            f.textViewport = area;
            f.textComponent = text;
            f.targetGraphic = back;
            f.transition = Selectable.Transition.None;
            f.navigation = new Navigation { mode = Navigation.Mode.None };
            f.contentType = TMP_InputField.ContentType.Custom;
            f.characterValidation = TMP_InputField.CharacterValidation.Digit;
            f.characterLimit = 0;
            f.onFocusSelectAll = true;
            f.onSelect.AddListener(_ => _dirty = true);
            f.onValueChanged.AddListener(_ => _dirty = true);
            f.onEndEdit.AddListener(CommitAmount);
            return f;
        }

        private void CommitAmount(string s)
        {
            if (_dropAmount) return;
            _amount = StorageMath.ParseAmount(s, _amount, _barMax, _barMax);
            _dirty = true;
        }

        private void DropAmountFocus()
        {
            if (!_amountField) return;
            var selected = EventSystem.current && EventSystem.current.currentSelectedGameObject == _amountField.gameObject;
            if (!_amountField.isFocused && !selected) return;
            _dropAmount = true;
            try { if (_amountField.isFocused) _amountField.DeactivateInputField(); }
            finally { _dropAmount = false; }
            if (EventSystem.current && EventSystem.current.currentSelectedGameObject == _amountField.gameObject)
                EventSystem.current.SetSelectedGameObject(null);
        }

        private void StepAmount(int delta)
        {
            if (_amountField && _amountField.isFocused) { CommitAmount(_amountField.text); DropAmountFocus(); }
            _amount = StorageMath.Clamp(_amount + delta, _barMax, _barMax);
            _dirty = true;
        }

        private void TakeFromBar()
        {
            if (_amountField && _amountField.isFocused) { CommitAmount(_amountField.text); DropAmountFocus(); }
            Take(_amount);
        }

        // Every 2 s while the inventory is open (at once on a station change or tab open): tab visibility uses a
        // lightweight Stock(station, null) availability check while closed; full item scan runs ONLY while the Storage tab is open.
        private void StoreTick()
        {
            var station = Player.m_localPlayer ? Player.m_localPlayer.GetCurrentCraftingStation() : null;
            if (Time.unscaledTime < _stockNext && station == _stockStation) return;
            _stockNext = Time.unscaledTime + 2f;
            if (station != _stockStation) DropAmountFocus();
            _stockStation = station;
            var open = _up && _storage;
            INetworkStorage net = null;
            var hasNet = station && Services.TryGet<INetworkStorage>(out net) && net != null;
            if (!open)
            {
                var available = hasNet && net.Stock(station, null, out _, out _);
                if (_storeTab.gameObject.activeSelf != available) _storeTab.gameObject.SetActive(available);
                return;
            }
            _tmp.Clear();
            var on = hasNet && net.Stock(station, _tmp, out _chests, out _netStations);
            if (_storeTab.gameObject.activeSelf != on) _storeTab.gameObject.SetActive(on);
            if (!on)
            {
                Close();
                return;
            }
            // Changed stock only (keys + counts + chests): new entries, rows rebuilt, selection re-found by Key. Unchanged =
            // the grid stays, only the texts (network line, free slots) refresh.
            if (!StorageMath.Same(_stock, _tmp, s => s.Key, s => StorageMath.Sig(s.Count, s.Chests)))
            {
                (_stock, _tmp) = (_tmp, _stock);
                _resultsGen = -1;
            }
            _dirty = true;
        }

        private static string PrefabOf(StorageEntry s) => s.Item.m_dropPrefab ? s.Item.m_dropPrefab.name : null;

        private string[] _storeWords;
        private int _storeCat;

        private bool ShownCurrent(StorageEntry s) => Shown(s, _storeWords, _storeCat);
        private static string StoreItemName(StorageEntry s) => L(s.Item.m_shared.m_name);
        private static int StoreItemQuality(StorageEntry s) => s.Item.m_quality;

        // Storage rows straight from the stock: every stored item is shown, also ones the item index hides or lacks; search
        // and category read the item itself (localized name, prefab, mod), a cell's Entry is built from it.
        private List<Entry> StoreResults(int cat)
        {
            _storeWords = BrowserIndex.Words(_query);
            _storeCat = cat;
            _rows = StorageMath.Rows(_stock, ShownCurrent, StoreItemName, StoreItemQuality);
            var list = new List<Entry>(_rows.Count);
            foreach (var s in _rows) list.Add(new Entry { Id = PrefabOf(s) ?? s.Item.m_shared.m_name, Name = s.Item.m_shared.m_name, Type = EntryType.Item });
            return list;
        }

        private bool _nullWarned;

        private bool Shown(StorageEntry s, string[] words, int cat)
        {
            if (s.Item == null)
            {
                if (!_nullWarned) Plugin.Log.LogWarning("[Morgott.UI] STORAGE: network stock entry without an item skipped");
                _nullWarned = true;
                return false;
            }
            var sh = s.Item.m_shared;
            if (cat >= 0 && (int)PageModel.Categorize(sh.m_itemType, sh.m_skillType, sh.m_buildPieces, sh.m_food, sh.m_foodStamina, sh.m_foodEitr, sh.m_consumeStatusEffect, sh.m_ammoType) != cat) return false;
            var id = PrefabOf(s) ?? "";
            var mod = Browser.Index.Entries.TryGetValue(id, out var e) ? e.Mod : null;
            return BrowserIndex.Matches(words, BrowserIndex.NoTags(L(sh.m_name)).ToLowerInvariant() + GemWords(e), id.ToLowerInvariant(), (mod ?? "valheim").ToLowerInvariant() + " " + (Browser.ModName(mod) ?? "").ToLowerInvariant());
        }

        private void Select(StorageEntry entry)
        {
            DropAmountFocus();
            _sel = entry;
            _amount = -1; // a full stack
            _dirty = true;
        }

        private void Take(int amount)
        {
            var station = _stockStation;
            if (_busy || _sel == null || amount <= 0 || !station || !Services.TryGet<INetworkStorage>(out var net)) return;
            _busy = true;
            _dirty = true;
            net.Withdraw(station, _sel, amount, _ =>
            {
                _busy = false;
                _stockNext = 0f; // re-Stock next frame
                _dirty = true;
            });
        }

        // Grid RMB: selects the cell and takes at once by the ITEMS tab modifiers, through the same Withdraw as "Take".
        private void TakeClick(StorageEntry entry)
        {
            if (entry == null || _busy) return;
            Select(entry);
            var mode = ClickMode();
            var room = Room(entry.Item, out var stack, out _);
            var n = StorageMath.ClickAmount(mode == Browser.TakeMode.Stack, mode == Browser.TakeMode.Materials, stack, entry.Count, room);
            if (n == 0) { Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "$msg_noroom"); return; }
            Take(n);
        }

        private static string Lang => Theme.Words.Language;

        private void NetLine()
        {
            Put(_netLine, 0f, 0f, UnitW, 28f);
            Fit(_netLine, string.Format(L("$ib_store_net"), _chests.ToString(CultureInfo.InvariantCulture), L("$ib_store_chest_" + StorageMath.Form(_chests, Lang).ToString(CultureInfo.InvariantCulture)), _netStations.ToString(CultureInfo.InvariantCulture), L("$ib_store_station_" + StorageMath.Form(_netStations, Lang).ToString(CultureInfo.InvariantCulture))), 20f);
        }

        // Inventory room for the item in units: free slots + partial stacks it would really join (quality included, which
        // vanilla FindFreeStackSpace ignores).
        private static int Room(ItemDrop.ItemData item, out int stack, out int free)
        {
            stack = 1;
            free = 0;
            var inv = Player.m_localPlayer ? Player.m_localPlayer.GetInventory() : null;
            if (inv == null) return 0;
            free = inv.GetEmptySlots();
            if (item == null) return 0;
            stack = Mathf.Max(1, item.m_shared.m_maxStackSize);
            return StorageMath.Room(free, stack, item.m_shared.m_name, item.m_quality, item.m_worldLevel,
                inv.GetAllItems().Select(i => (i.m_shared.m_name, i.m_quality, i.m_worldLevel, i.m_stack)));
        }

        // Take bar under the grid; returns the grid's bottom (mockup units).
        private float StoreBar(float h)
        {
            // Selection keeps its identity across re-Stock (new entry objects): found again by Key among the shown rows, else the
            // first row; searched in the whole stock, a selection the search / category hid stayed in the bar (run 20261121-034726).
            var keep = StorageMath.Pick(_rows, _sel?.Key, s => s.Key);
            if (keep != null) _sel = keep;
            else Select(_rows.Count > 0 ? _rows[0] : null);
            var stock = _sel?.Count ?? 0;
            var room = Room(_sel?.Item, out _barStack, out var free);
            if (_amount < 0) _amount = _barStack;
            _amount = StorageMath.Clamp(_amount, stock, room);
            _barMax = StorageMath.Max(stock, room);
            var live = !_busy && _barMax > 0;

            var top = h - BarH;
            Put(_barRule, 0f, top, UnitW, 2f);
            if (_sel != null)
            {
                Put(_barIcon, 4f, top + 10f, 28f, 28f);
                SetSprite(_barIcon, _sel.Item.GetIcon());
                Put(_barName, 40f, top + 10f, 300f, 28f);
                Fit(_barName, $"{L(_sel.Item.m_shared.m_name)} — {StorageMath.Count(stock)} · {StorageMath.InChests(_sel.Chests, Lang, L)}", 20f);
            }
            else { Off(_barIcon); Off(_barName); }
            Put(_barFree, 330f, top + 10f, UnitW - 330f, 28f);
            Fit(_barFree, string.Format(L("$ib_store_free"), free.ToString(CultureInfo.InvariantCulture), L("$ib_store_slot_" + StorageMath.Form(free, Lang).ToString(CultureInfo.InvariantCulture))), 18f);
            // Grid take keys: fixed mouse button + modifiers (no binding to read), labels Latin (memory key-hints-english).
            Put(_barKeys, 4f, top + 38f, UnitW - 4f, 22f);
            Fit(_barKeys, string.Format(L("$ib_store_keys"), "RMB", "Shift+RMB", "Ctrl+RMB"), 16f);

            var y = h - BarBtnH - 2f;
            Put(_takeHalo, 336f, y - 8f, 118f, BarBtnH + 16f);
            StoreBtn(_bTake, _takeLabel, L("$ib_store_take"), live, 344f, y, 102f);
            if (_sel != null && StorageMath.IsSingleItem(_sel.Count))
            {
                // One item: just "Take" (amount 1), the take button keeps its mockup place.
                DropAmountFocus();
                foreach (var c in new Component[] { _bStack, _bMinus, _amountBack, _bPlus, _bAll }) Off(c);
                return top - 4f;
            }
            if (!live) DropAmountFocus();
            if (_amountField.interactable != live) _amountField.interactable = live;
            var shown = _amountField.isFocused ? StorageMath.ParseAmount(_amountField.text, _amount, stock, room) : _amount;
            StoreBtn(_bStack, _stackLabel, string.Format(L("$ib_store_stack"), _barStack.ToString(CultureInfo.InvariantCulture)), live, 10f, y, 113f);
            StoreBtn(_bMinus, _minusLabel, "−", live && shown > 1, 144f, y, 36f);
            Put(_amountBack, 191f, y, 85f, BarBtnH);
            PlateFit(_amountBack, 1.6f);
            SetLive(_amountBack, live);
            FontSize(_amountText, 20f);
            if (!_amountField.isFocused)
            {
                var s = _amount.ToString(CultureInfo.InvariantCulture);
                if (_amountField.text != s) _amountField.SetTextWithoutNotify(s);
                if (_amountText.rectTransform.anchoredPosition != Vector2.zero) _amountText.rectTransform.anchoredPosition = Vector2.zero;
            }
            StoreBtn(_bPlus, _plusLabel, "+", live && shown < _barMax, 288f, y, 36f);
            StoreBtn(_bAll, _allLabel, L("$ib_store_all"), live, 466f, y, 81f);
            return top - 4f;
        }

        // Dimmed and click-dead when off: a not-interactable ib.square draws the selected plate, so the state is alpha.
        private void StoreBtn(Button b, TMP_Text label, string text, bool live, float x, float y, float w)
        {
            Square(b, false, x, y, w, BarBtnH);
            Put(label, x + 3f, y, w - 6f, BarBtnH);
            Fit(label, text, 20f);
            SetLive(b, live);
        }

        private static void SetLive(Component c, bool live)
        {
            var group = c.GetComponent<CanvasGroup>();
            var alpha = live ? 1f : 0.45f;
            if (!Mathf.Approximately(group.alpha, alpha)) group.alpha = alpha;
            if (group.blocksRaycasts != live) group.blocksRaycasts = live;
        }

        // Storage widgets off in the items mode / on the item page.
        private void StoreOff()
        {
            DropAmountFocus();
            foreach (var c in new Component[] { _netLine, _selHalo, _selRim, _barRule, _barIcon, _barName, _barFree, _barKeys, _bStack, _bMinus, _amountBack, _bPlus, _takeHalo, _bTake, _bAll }) Off(c);
        }
    }
}
