using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Morgott.Core;
using Morgott.UI.PlayerHud;
using UnityEngine;
using Xunit;

namespace Morgott.UI.Tests
{
    public class BeltRebindTests
    {
        [Fact]
        public void TriggerClickMatchesMmbAndShiftRmbOnly()
        {
            Assert.True(BeltRebindMath.IsRebindClick(2, shiftHeld: false));
            Assert.True(BeltRebindMath.IsRebindClick(2, shiftHeld: true));
            Assert.True(BeltRebindMath.IsRebindClick(1, shiftHeld: true));
            Assert.False(BeltRebindMath.IsRebindClick(1, shiftHeld: false));
            Assert.False(BeltRebindMath.IsRebindClick(0, shiftHeld: false));
            Assert.False(BeltRebindMath.IsRebindClick(0, shiftHeld: true));
            Assert.False(BeltRebindMath.IsRebindClick(-1, shiftHeld: true));
        }

        [Fact]
        public void StartFrameSkipsTriggerButtonSoMmbOrShiftRmbDoesNotSelfCaptureOrCancel()
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 1, frame: 10);
            Assert.True(s.Active);
            Assert.True(s.IsCapturingSlot(BeltMath.Potion, 1));
            Assert.False(s.IsCapturingSlot(BeltMath.Food, 1));
            Assert.True(s.BlocksFrame(10));

            // Same frame as Begin: Mouse2 (MMB) and Mouse1 (Shift+RMB) must not bind or cancel.
            var mmb = s.ProcessFrame(10, inventoryVisible: true, k => k == KeyCode.Mouse2, _ => false);
            Assert.Equal(BeltRebindOutcome.Waiting, mmb.Outcome);
            Assert.True(s.Active);

            var rmb = s.ProcessFrame(10, inventoryVisible: true, k => k == KeyCode.Mouse1, k => k == KeyCode.LeftShift);
            Assert.Equal(BeltRebindOutcome.Waiting, rmb.Outcome);
            Assert.True(s.Active);
        }

        [Fact]
        public void EscapeCancelsCaptureAndKeepsSameFrameBlockOnly()
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Food, 2, frame: 20);

            var res = s.ProcessFrame(21, inventoryVisible: true, k => k == KeyCode.Escape, _ => false);
            Assert.Equal(BeltRebindOutcome.Cancelled, res.Outcome);
            Assert.Equal(BeltMath.Food, res.Kind);
            Assert.Equal(2, res.Index);
            Assert.False(s.Active);
            Assert.False(s.IsCapturingSlot(BeltMath.Food, 2));
            Assert.True(s.BlocksFrame(21));
            Assert.False(s.BlocksFrame(22));
        }

        [Theory]
        [InlineData(KeyCode.Backspace)]
        [InlineData(KeyCode.Delete)]
        public void BackspaceAndDeleteClearHotkey(KeyCode clearKey)
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 0, frame: 30);

            var probe = new KeyProbe(clearKey);
            var res = s.ProcessFrame(31, inventoryVisible: true, probe.IsDown, NoKey);
            Assert.Equal(BeltRebindOutcome.Cleared, res.Outcome);
            Assert.Equal(BeltMath.Potion, res.Kind);
            Assert.Equal(0, res.Index);
            Assert.False(s.Active);
            Assert.True(s.BlocksFrame(31));
            Assert.False(s.BlocksFrame(32));
        }

        [Fact]
        public void ModifierAloneKeepsWaitingThenCapturesModifiersPlusMainKey()
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 3, frame: 40);

            // Pressing LeftAlt alone does not finish capture.
            var wait = s.ProcessFrame(41, inventoryVisible: true, k => k == KeyCode.LeftAlt, k => k == KeyCode.LeftAlt);
            Assert.Equal(BeltRebindOutcome.Waiting, wait.Outcome);
            Assert.True(s.Active);

            // Pressing Alpha4 while LeftAlt + LeftControl are held binds both modifiers + Alpha4.
            var bound = s.ProcessFrame(42, inventoryVisible: true,
                k => k == KeyCode.Alpha4,
                k => k == KeyCode.LeftAlt || k == KeyCode.LeftControl);
            Assert.Equal(BeltRebindOutcome.Bound, bound.Outcome);
            Assert.Equal(BeltMath.Potion, bound.Kind);
            Assert.Equal(3, bound.Index);
            Assert.Equal(KeyCode.Alpha4, bound.MainKey);
            Assert.Equal(new[] { KeyCode.LeftAlt, KeyCode.LeftControl }, bound.Modifiers);
            Assert.False(s.Active);
            Assert.True(s.BlocksFrame(42));
            Assert.False(s.BlocksFrame(43));
        }

        [Theory]
        [InlineData(KeyCode.Mouse2)]
        [InlineData(KeyCode.Mouse3)]
        [InlineData(KeyCode.Mouse4)]
        public void Mouse2ThroughMouse4CaptureCleanly(KeyCode button)
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Food, 0, frame: 50);

            var probe = new KeyProbe(button);
            var res = s.ProcessFrame(51, inventoryVisible: true, probe.IsDown, NoKey);
            Assert.Equal(BeltRebindOutcome.Bound, res.Outcome);
            Assert.Equal(button, res.MainKey);
            Assert.Empty(res.Modifiers);
            Assert.False(s.Active);
        }

        [Theory]
        [InlineData(KeyCode.Mouse5)]
        [InlineData(KeyCode.Mouse6)]
        [InlineData(KeyCode.Clear)]
        [InlineData(KeyCode.Exclaim)]
        [InlineData(KeyCode.F13)]
        [InlineData(KeyCode.Break)]
        public void UnmappedZInputKeysAreRejectedAndNeverPolled(KeyCode key)
        {
            Assert.False(BeltRebindMath.IsBindableKey(key));
            var probe = new KeyProbe(key);
            Assert.Equal(KeyCode.None, BeltRebindMath.PollKeyDown(probe.RecordAndIsDown));
            Assert.DoesNotContain(key, probe.Polled);

            var s = new BeltRebindState();
            s.Begin(BeltMath.Food, 0, frame: 55);
            var res = s.ProcessFrame(56, inventoryVisible: true, probe.IsDown, NoKey);
            Assert.Equal(BeltRebindOutcome.Waiting, res.Outcome);
            Assert.True(s.Active);
        }

        [Fact]
        public void NullInputDelegatesKeepWaitingWithoutThrowing()
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 0, frame: 58);

            var res = s.ProcessFrame(59, inventoryVisible: true, keyDown: null, keyHeld: null);
            Assert.Equal(BeltRebindOutcome.Waiting, res.Outcome);
            Assert.True(s.Active);
        }

        [Theory]
        [InlineData(KeyCode.Mouse0)]
        [InlineData(KeyCode.Mouse1)]
        public void Mouse0AndMouse1CancelSoPlayerIsNeverTrapped(KeyCode button)
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 2, frame: 60);

            var probe = new KeyProbe(button);
            var res = s.ProcessFrame(61, inventoryVisible: true, probe.IsDown, NoKey);
            Assert.Equal(BeltRebindOutcome.Cancelled, res.Outcome);
            Assert.False(s.Active);
            Assert.True(s.BlocksFrame(61));
            Assert.False(s.BlocksFrame(62));
        }

        [Fact]
        public void InventoryCloseAbortsCapture()
        {
            var s = new BeltRebindState();
            s.Begin(BeltMath.Potion, 4, frame: 70);

            var res = s.ProcessFrame(71, inventoryVisible: false, k => k == KeyCode.F, _ => false);
            Assert.Equal(BeltRebindOutcome.Aborted, res.Outcome);
            Assert.False(s.Active);
            Assert.True(s.BlocksFrame(71));
            Assert.False(s.BlocksFrame(72));
        }

        [Fact]
        public void RebindPromptExistsInEnglishAndRussian()
        {
            foreach (var lang in new[] { "English", "Russian" })
            {
                using var stream = typeof(BeltRebindTests).Assembly.GetManifestResourceStream($"Morgott.UI.Translations.{lang}.json");
                Assert.NotNull(stream);
                using var reader = new StreamReader(stream);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
                Assert.NotNull(dict);
                Assert.True(dict.TryGetValue("ui_belt_rebind_prompt", out var value) && !string.IsNullOrWhiteSpace(value),
                    $"{lang}.json missing ui_belt_rebind_prompt");
            }
        }

        private static bool NoKey(KeyCode _) => false;

        private sealed class KeyProbe
        {
            private readonly KeyCode _target;
            public readonly HashSet<KeyCode> Polled = new HashSet<KeyCode>();

            public KeyProbe(KeyCode target) => _target = target;

            public bool IsDown(KeyCode k) => k == _target;

            public bool RecordAndIsDown(KeyCode k)
            {
                Polled.Add(k);
                return k == _target;
            }
        }
    }

    [Collection(nameof(Services))]
    public class BeltKeybindBridgeTests
    {
        [Fact]
        public void BeltBridgeForwardsKeybindCallsToCoreApi()
        {
            var fake = new FakeKeybindApi();
            Assert.True(Services.Register<IBeltKeybindApi>(fake));
            try
            {
                Assert.True(BeltBridge.CanRebind);
                BeltBridge.SetCapturing(true);
                Assert.True(fake.IsCapturing);

                Assert.True(BeltBridge.SetHotkey(BeltMath.Potion, 2, KeyCode.Mouse3, new[] { KeyCode.LeftShift }));
                Assert.Equal(BeltKind.Potion, fake.LastKind);
                Assert.Equal(2, fake.LastIndex);
                Assert.Equal(KeyCode.Mouse3, fake.LastKey);
                Assert.Equal(new[] { KeyCode.LeftShift }, fake.LastModifiers);

                Assert.True(BeltBridge.ClearHotkey(BeltMath.Food, 1));
                Assert.Equal(BeltKind.Food, fake.ClearedKind);
                Assert.Equal(1, fake.ClearedIndex);

                BeltBridge.SetCapturing(false);
                Assert.False(fake.IsCapturing);
            }
            finally { Services.Unregister<IBeltKeybindApi>(fake); }
            Assert.False(BeltBridge.CanRebind);
        }

        [Fact]
        public void SetOrClearHotkeyThrowingDoesNotDeadlockSetCapturingFalse()
        {
            var fake = new ThrowingKeybindApi();
            Assert.True(Services.Register<IBeltKeybindApi>(fake));
            try
            {
                BeltBridge.SetCapturing(true);
                Assert.True(fake.IsCapturing);

                Assert.False(BeltBridge.SetHotkey(BeltMath.Potion, 0, KeyCode.F, null));
                Assert.False(BeltBridge.ClearHotkey(BeltMath.Potion, 0));
                Assert.True(BeltBridge.CanRebind);

                BeltBridge.SetCapturing(false);
                Assert.False(fake.IsCapturing);
            }
            finally { Services.Unregister<IBeltKeybindApi>(fake); }
        }

        private sealed class ThrowingKeybindApi : IBeltKeybindApi
        {
            public bool IsCapturing { get; set; }
            public void SetHotkey(BeltKind kind, int index, KeyCode mainKey, KeyCode[] modifiers) => throw new InvalidOperationException("boom");
            public void ClearHotkey(BeltKind kind, int index) => throw new InvalidOperationException("boom");
            public void ResetHotkey(BeltKind kind, int index) => throw new InvalidOperationException("boom");
        }

        private sealed class FakeKeybindApi : IBeltKeybindApi
        {
            public bool IsCapturing { get; set; }
            public BeltKind LastKind;
            public int LastIndex = -1;
            public KeyCode LastKey;
            public KeyCode[] LastModifiers;
            public BeltKind ClearedKind;
            public int ClearedIndex = -1;

            public void SetHotkey(BeltKind kind, int index, KeyCode mainKey, KeyCode[] modifiers)
            {
                LastKind = kind;
                LastIndex = index;
                LastKey = mainKey;
                LastModifiers = modifiers;
            }

            public void ClearHotkey(BeltKind kind, int index)
            {
                ClearedKind = kind;
                ClearedIndex = index;
            }

            public void ResetHotkey(BeltKind kind, int index) { }
        }
    }
}
