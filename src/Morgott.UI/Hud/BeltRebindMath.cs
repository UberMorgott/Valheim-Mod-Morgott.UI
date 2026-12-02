using System;
using System.Collections.Generic;
using UnityEngine;

namespace Morgott.UI.PlayerHud
{
    public enum BeltRebindOutcome
    {
        None,
        Waiting,
        Bound,
        Cleared,
        Cancelled,
        Aborted,
    }

    public struct BeltRebindResult
    {
        public BeltRebindOutcome Outcome;
        public int Kind;
        public int Index;
        public KeyCode MainKey;
        public KeyCode[] Modifiers;
    }

    // Pure key-capture rules and state machine for inline Belt hotkey rebinding (no Unity runtime calls).
    public static class BeltRebindMath
    {
        // Trigger: MMB (button 2) or Shift+RMB (button 1 + Shift).
        public static bool IsRebindClick(int button, bool shiftHeld) =>
            button == 2 || (button == 1 && shiftHeld);

        // Held modifiers recorded alongside a captured main key (deterministic order).
        public static readonly KeyCode[] ModifierKeys =
        {
            KeyCode.LeftAlt,
            KeyCode.RightAlt,
            KeyCode.LeftControl,
            KeyCode.RightControl,
            KeyCode.LeftShift,
            KeyCode.RightShift,
        };

        private static readonly KeyCode[] CancelKeys =
        {
            KeyCode.Escape,
            KeyCode.Mouse0,
            KeyCode.Mouse1,
        };

        private static readonly KeyCode[] ClearKeys =
        {
            KeyCode.Backspace,
            KeyCode.Delete,
        };

        // Exact bindable subset supported by Valheim's ZInput.GetKeyDown/GetKey (Mouse2..Mouse4 + ZInput.s_keyCodeToKeyMap minus None/cancel/clear/modifiers);
        // polling any unmapped KeyCode causes ZInput.TryGetKeyStateLowLevel -> Keyboard.current[Key.None] to throw ArgumentOutOfRangeException.
        private static readonly KeyCode[] BindableKeys =
        {
            KeyCode.Mouse2, KeyCode.Mouse3, KeyCode.Mouse4,
            KeyCode.Space, KeyCode.Tab, KeyCode.Return, KeyCode.Pause,
            KeyCode.Keypad0, KeyCode.Keypad1, KeyCode.Keypad2, KeyCode.Keypad3, KeyCode.Keypad4,
            KeyCode.Keypad5, KeyCode.Keypad6, KeyCode.Keypad7, KeyCode.Keypad8, KeyCode.Keypad9,
            KeyCode.KeypadPeriod, KeyCode.KeypadDivide, KeyCode.KeypadMultiply, KeyCode.KeypadMinus,
            KeyCode.KeypadPlus, KeyCode.KeypadEnter, KeyCode.KeypadEquals,
            KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.RightArrow, KeyCode.LeftArrow,
            KeyCode.Insert, KeyCode.Home, KeyCode.End, KeyCode.PageUp, KeyCode.PageDown,
            KeyCode.F1, KeyCode.F2, KeyCode.F3, KeyCode.F4, KeyCode.F5, KeyCode.F6,
            KeyCode.F7, KeyCode.F8, KeyCode.F9, KeyCode.F10, KeyCode.F11, KeyCode.F12,
            KeyCode.Alpha0, KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4,
            KeyCode.Alpha5, KeyCode.Alpha6, KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9,
            KeyCode.Quote, KeyCode.Comma, KeyCode.Minus, KeyCode.Period, KeyCode.Slash,
            KeyCode.Semicolon, KeyCode.Equals, KeyCode.LeftBracket, KeyCode.Backslash,
            KeyCode.RightBracket, KeyCode.BackQuote,
            KeyCode.A, KeyCode.B, KeyCode.C, KeyCode.D, KeyCode.E, KeyCode.F, KeyCode.G,
            KeyCode.H, KeyCode.I, KeyCode.J, KeyCode.K, KeyCode.L, KeyCode.M, KeyCode.N,
            KeyCode.O, KeyCode.P, KeyCode.Q, KeyCode.R, KeyCode.S, KeyCode.T, KeyCode.U,
            KeyCode.V, KeyCode.W, KeyCode.X, KeyCode.Y, KeyCode.Z,
            KeyCode.Numlock, KeyCode.CapsLock, KeyCode.ScrollLock, KeyCode.Print, KeyCode.Menu,
        };

        private static readonly HashSet<KeyCode> BindableSet = new HashSet<KeyCode>(BindableKeys);

        public static bool IsModifier(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                case KeyCode.LeftCommand:
                case KeyCode.RightCommand:
                case KeyCode.LeftWindows:
                case KeyCode.RightWindows:
                case KeyCode.AltGr:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsCancelKey(KeyCode key) =>
            key == KeyCode.Escape || key == KeyCode.Mouse0 || key == KeyCode.Mouse1;

        public static bool IsClearKey(KeyCode key) =>
            key == KeyCode.Backspace || key == KeyCode.Delete;

        public static bool IsBindableKey(KeyCode key) => BindableSet.Contains(key);

        public static KeyCode PollKeyDown(Func<KeyCode, bool> keyDown)
        {
            if (keyDown == null) return KeyCode.None;
            for (var i = 0; i < CancelKeys.Length; i++)
                if (keyDown(CancelKeys[i])) return CancelKeys[i];
            for (var i = 0; i < ClearKeys.Length; i++)
                if (keyDown(ClearKeys[i])) return ClearKeys[i];
            for (var i = 0; i < BindableKeys.Length; i++)
                if (keyDown(BindableKeys[i])) return BindableKeys[i];
            return KeyCode.None;
        }

        public static KeyCode[] CollectModifiers(Func<KeyCode, bool> keyHeld)
        {
            if (keyHeld == null) return Array.Empty<KeyCode>();
            var count = 0;
            for (var i = 0; i < ModifierKeys.Length; i++)
                if (keyHeld(ModifierKeys[i])) count++;
            if (count == 0) return Array.Empty<KeyCode>();
            var result = new KeyCode[count];
            var n = 0;
            for (var i = 0; i < ModifierKeys.Length; i++)
                if (keyHeld(ModifierKeys[i])) result[n++] = ModifierKeys[i];
            return result;
        }
    }

    public sealed class BeltRebindState
    {
        public bool Active { get; private set; }
        public int Kind { get; private set; }
        public int Index { get; private set; }
        public int StartFrame { get; private set; } = -1;
        public int EndedFrame { get; private set; } = -1;

        public bool IsCapturingSlot(int kind, int index) => Active && Kind == kind && Index == index;

        // True while actively capturing AND for the rest of the frame capture ended (so Esc/Tab/E/I never leak).
        public bool BlocksFrame(int frame) => Active || (EndedFrame >= 0 && EndedFrame == frame);

        public void Begin(int kind, int index, int frame)
        {
            Active = true;
            Kind = kind;
            Index = index;
            StartFrame = frame;
        }

        public BeltRebindResult Abort(int frame)
        {
            if (!Active) return default;
            var res = new BeltRebindResult { Outcome = BeltRebindOutcome.Aborted, Kind = Kind, Index = Index };
            Active = false;
            EndedFrame = frame;
            return res;
        }

        public BeltRebindResult ProcessFrame(int frame, bool inventoryVisible, Func<KeyCode, bool> keyDown, Func<KeyCode, bool> keyHeld)
        {
            if (!Active) return default;
            if (!inventoryVisible) return Abort(frame);
            if (frame == StartFrame) return new BeltRebindResult { Outcome = BeltRebindOutcome.Waiting, Kind = Kind, Index = Index };
            var key = BeltRebindMath.PollKeyDown(keyDown);
            if (key == KeyCode.None) return new BeltRebindResult { Outcome = BeltRebindOutcome.Waiting, Kind = Kind, Index = Index };
            return ProcessKey(frame, key, BeltRebindMath.CollectModifiers(keyHeld));
        }

        public BeltRebindResult ProcessFrame(int frame, bool inventoryVisible, KeyCode pressedKey, KeyCode[] heldModifiers)
        {
            if (!Active) return default;
            if (!inventoryVisible) return Abort(frame);
            if (frame == StartFrame) return new BeltRebindResult { Outcome = BeltRebindOutcome.Waiting, Kind = Kind, Index = Index };
            if (pressedKey == KeyCode.None || BeltRebindMath.IsModifier(pressedKey))
                return new BeltRebindResult { Outcome = BeltRebindOutcome.Waiting, Kind = Kind, Index = Index };
            return ProcessKey(frame, pressedKey, FilterModifiers(heldModifiers));
        }

        private BeltRebindResult ProcessKey(int frame, KeyCode key, KeyCode[] modifiers)
        {
            var res = new BeltRebindResult { Kind = Kind, Index = Index };
            if (BeltRebindMath.IsCancelKey(key))
            {
                Active = false;
                EndedFrame = frame;
                res.Outcome = BeltRebindOutcome.Cancelled;
                return res;
            }
            if (BeltRebindMath.IsClearKey(key))
            {
                Active = false;
                EndedFrame = frame;
                res.Outcome = BeltRebindOutcome.Cleared;
                return res;
            }
            if (!BeltRebindMath.IsBindableKey(key))
            {
                res.Outcome = BeltRebindOutcome.Waiting;
                return res;
            }
            Active = false;
            EndedFrame = frame;
            res.Outcome = BeltRebindOutcome.Bound;
            res.MainKey = key;
            res.Modifiers = modifiers ?? Array.Empty<KeyCode>();
            return res;
        }

        private static KeyCode[] FilterModifiers(KeyCode[] raw)
        {
            if (raw == null || raw.Length == 0) return Array.Empty<KeyCode>();
            var count = 0;
            for (var i = 0; i < raw.Length; i++)
                if (BeltRebindMath.IsModifier(raw[i])) count++;
            if (count == 0) return Array.Empty<KeyCode>();
            var filtered = new KeyCode[count];
            var n = 0;
            for (var i = 0; i < raw.Length; i++)
                if (BeltRebindMath.IsModifier(raw[i])) filtered[n++] = raw[i];
            return filtered;
        }
    }
}
