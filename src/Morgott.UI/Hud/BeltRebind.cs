using System;
using HarmonyLib;
using Morgott.UI.Ownership;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Morgott.UI.PlayerHud
{
    // Runtime controller for inline Belt hotkey rebinding (MMB or Shift+RMB on an unlocked belt cell while inventory is open).
    // Reads input via ZInput.GetKeyDown/GetKey (matching Morgott.Power KeyInput 1:1) so every ZInput-mapped keyboard key and
    // Mouse0..Mouse4 works under Unity's New Input System while GUIManager.BlockInput + a full-screen raycast shield +
    // BeltRebindInputGate keep Esc/Tab/E/I/1..8/Chat/Terminal.m_binds and LMB/RMB UI clicks suppressed through the cancel frame.
    internal static class BeltRebind
    {
        private const string PromptKey = "$ui_belt_rebind_prompt";
        private const float PromptRefreshSeconds = 3f;

        private static readonly BeltRebindState State = new BeltRebindState();
        private static readonly Func<KeyCode, bool> KeyDown = static k => ZInput.GetKeyDown(k, false);
        private static readonly Func<KeyCode, bool> KeyHeld = static k => ZInput.GetKey(k, false);
        private static bool _capturingApi;
        private static bool _inputBlocked;
        private static bool _promptShown;
        private static float _promptAt;
        private static GameObject _shield;

        public static bool IsCapturing => State.Active;
        public static bool BlocksFrame(int frame) => State.BlocksFrame(frame);
        public static bool IsCapturingSlot(int kind, int index) => State.IsCapturingSlot(kind, index);

        public static void Begin(int kind, int index)
        {
            if (!BeltBridge.CanRebind) return;
            State.Begin(kind, index, Time.frameCount);
            SetCapturingApi(true);
            BlockInput(true);
            SetClickShield(true);
            ShowPrompt();
        }

        // Called from HudCluster.Update.
        public static void Tick()
        {
            if (!State.Active) return;
            var p = Player.m_localPlayer;
            var open = InventoryGui.IsVisible() && p && !p.IsDead() && !p.InCutscene() && !p.IsTeleporting();
            var hasInput = ZInput.instance != null;
            var res = State.ProcessFrame(Time.frameCount, open,
                hasInput ? KeyDown : null,
                hasInput ? KeyHeld : null);
            switch (res.Outcome)
            {
                case BeltRebindOutcome.Bound:
                    BeltBridge.SetHotkey(res.Kind, res.Index, res.MainKey, res.Modifiers);
                    HidePrompt();
                    break;
                case BeltRebindOutcome.Cleared:
                    BeltBridge.ClearHotkey(res.Kind, res.Index);
                    HidePrompt();
                    break;
                case BeltRebindOutcome.Cancelled:
                    HidePrompt();
                    break;
                case BeltRebindOutcome.Aborted:
                    ReleaseLocks();
                    HidePrompt();
                    break;
                case BeltRebindOutcome.Waiting:
                    if (_promptShown && Time.unscaledTime - _promptAt >= PromptRefreshSeconds) ShowPrompt();
                    break;
            }
        }

        // Called from HudCluster.LateUpdate (after all Update methods ran on this frame, so releasing IsCapturing/BlockInput
        // here prevents same-frame key leakage into Player.Update / BeltRuntime / InventoryGui.Update).
        public static void AfterUpdate()
        {
            if (State.Active)
            {
                var p = Player.m_localPlayer;
                if (!InventoryGui.IsVisible() || !p || p.IsDead() || p.InCutscene() || p.IsTeleporting())
                    CancelImmediate();
                return;
            }
            if (_capturingApi || _inputBlocked || (_shield && _shield.activeSelf)) ReleaseLocks();
        }

        public static void CancelImmediate()
        {
            if (State.Active) State.Abort(Time.frameCount);
            ReleaseLocks();
            HidePrompt();
        }

        private static void ReleaseLocks()
        {
            SetCapturingApi(false);
            BlockInput(false);
            SetClickShield(false);
        }

        // Transparent full-screen raycast catcher active during capture and through the end of the cancel frame (released in LateUpdate),
        // so LMB/RMB cancel clicks never reach InventoryGrid, InventoryGui buttons, or belt cells underneath.
        private static void SetClickShield(bool on)
        {
            if (on)
            {
                if (!_shield)
                {
                    _shield = new GameObject("RuneSkin_BeltRebindShield", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
                    var canvas = _shield.GetComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = short.MaxValue - 1;
                    var hitGo = new GameObject("Catch", typeof(RectTransform), typeof(HitArea), typeof(ClickCatcher));
                    var rt = (RectTransform)hitGo.transform;
                    rt.SetParent(_shield.transform, false);
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = rt.offsetMax = Vector2.zero;
                    var area = hitGo.GetComponent<HitArea>();
                    area.color = Color.clear;
                    area.raycastTarget = true;
                }
                if (!_shield.activeSelf) _shield.SetActive(true);
            }
            else if (_shield && _shield.activeSelf)
            {
                _shield.SetActive(false);
            }
        }

        private sealed class ClickCatcher : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
        {
            public void OnPointerDown(PointerEventData eventData) => eventData?.Use();
            public void OnPointerUp(PointerEventData eventData) => eventData?.Use();
            public void OnPointerClick(PointerEventData eventData) => eventData?.Use();
        }

        private static void SetCapturingApi(bool on)
        {
            if (_capturingApi == on) return;
            _capturingApi = on;
            BeltBridge.SetCapturing(on);
        }

        private static void BlockInput(bool on)
        {
            if (_inputBlocked == on) return;
            _inputBlocked = on;
            Jotunn.Managers.GUIManager.BlockInput(on);
        }

        private static void ShowPrompt()
        {
            if (!MessageHud.instance) return;
            MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, PromptKey, log: false);
            _promptShown = true;
            _promptAt = Time.unscaledTime;
        }

        private static void HidePrompt()
        {
            if (!_promptShown) return;
            _promptShown = false;
            if (MessageHud.instance && MessageHud.instance.m_messageCenterText)
                MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, "", log: false);
        }
    }

    // Blocks inventory close, pause menu, chat/minimap and player hotbar input during capture and on the frame capture ends.
    [HarmonyPatch]
    internal static class BeltRebindInputGate
    {
        private static bool Prepare() => OwnershipRegistry.IsOwned(OwnershipRegistry.Hud);

        [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Update)), HarmonyPrefix, HarmonyPriority(Priority.First + 1)]
        private static bool InventoryGui_Update_Prefix()
        {
            if (!BeltRebind.BlocksFrame(Time.frameCount)) return true;
            var p = Player.m_localPlayer;
            if (!p || p.IsDead() || p.InCutscene() || p.IsTeleporting())
            {
                BeltRebind.CancelImmediate();
                return true;
            }
            ZInput.ResetButtonStatus("Inventory");
            ZInput.ResetButtonStatus("Use");
            ZInput.ResetButtonStatus("JoyButtonB");
            ZInput.ResetButtonStatus("JoyButtonY");
            return false;
        }

        [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Hide)), HarmonyPostfix]
        private static void InventoryGui_Hide_Postfix()
        {
            if (BeltRebind.IsCapturing) BeltRebind.CancelImmediate();
        }

        [HarmonyPatch(typeof(Menu), "Update"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool Menu_Update_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);

        // Chat.Update executes Terminal.m_binds regardless of Minimap.InTextInput or GUIManager.BlockInput (Chat.cs:225).
        [HarmonyPatch(typeof(Chat), nameof(Chat.Update)), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool Chat_Update_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);

        // Console.Update reads its own F5 toggle directly (Console.cs:44); pause it while capturing a keybind.
        [HarmonyPatch(typeof(global::Console), "Update"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool Console_Update_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.InTextInput)), HarmonyPostfix]
        private static void Minimap_InTextInput_Postfix(ref bool __result)
        {
            if (BeltRebind.BlocksFrame(Time.frameCount)) __result = true;
        }

        [HarmonyPatch(typeof(Player), "TakeInput"), HarmonyPostfix]
        private static void Player_TakeInput_Postfix(ref bool __result)
        {
            if (BeltRebind.BlocksFrame(Time.frameCount)) __result = false;
        }

        [HarmonyPatch(typeof(PlayerController), "TakeInput"), HarmonyPostfix]
        private static void Controller_TakeInput_Postfix(ref bool __result)
        {
            if (BeltRebind.BlocksFrame(Time.frameCount)) __result = false;
        }

        [HarmonyPatch(typeof(InventoryGrid), "OnLeftDown"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool InventoryGrid_OnLeftDown_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);

        [HarmonyPatch(typeof(InventoryGrid), "OnRightDown"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool InventoryGrid_OnRightDown_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);

        [HarmonyPatch(typeof(InventoryGrid), "OnLeftClick"), HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool InventoryGrid_OnLeftClick_Prefix() => !BeltRebind.BlocksFrame(Time.frameCount);
    }
}
