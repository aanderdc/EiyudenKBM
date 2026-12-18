using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace EiyudenKBM
{
    /// <summary>
    /// Minimal, well-scoped Harmony patches on InputManager:
    /// - Adds rebindable Keyboard + Mouse (LMB/RMB/MMB/Mouse4/Mouse5) actions per InputActionMode without removing originals.
    /// - Fixes InputManager.CheckDevice() so Keyboard/Mouse <-> Gamepad switching works seamlessly even with a controller plugged in.
    /// - Adds Mouse Wheel navigation in UI menus/lists (and Shift+Wheel for tabs).
    /// </summary>
    internal static class InputPatches
    {
        private static int _lastWheelMoveFrame = -1;
        private static InputCrossStatus.MoveDir _pendingWheelDir = InputCrossStatus.MoveDir.None;
        private static int _lastSyntheticTabFrame = -1;
        private static InputActionMode _pendingSyntheticTabMode = InputActionMode.Ignore;
        private static int _queuedSyntheticSteps = 0;
        private static InputActionMode _queuedSyntheticMode = InputActionMode.Ignore;
        private static int _nextSyntheticStepFrame = -1;

        private static bool _preferKeyboardIcons = true;
        private static int _lastDeviceCheckFrame = -1;

        public static void RequestSyntheticAction(InputActionMode mode)
        {
            if (mode == InputActionMode.Ignore) return;
            _pendingSyntheticTabMode = mode;
            _lastSyntheticTabFrame = Time.frameCount;
            _queuedSyntheticSteps = 0;
        }

        /// <summary>
        /// Queues multiple spaced synthetic action pulses (e.g. clicking a tab or carousel icon 2-3 slots away).
        /// </summary>
        public static void QueueSyntheticActionSteps(InputActionMode mode, int steps)
        {
            if (mode == InputActionMode.Ignore || steps <= 0) return;
            steps = Math.Min(steps, 8);
            _pendingSyntheticTabMode = mode;
            _lastSyntheticTabFrame = Time.frameCount;
            if (steps > 1)
            {
                _queuedSyntheticMode = mode;
                _queuedSyntheticSteps = steps - 1;
                _nextSyntheticStepFrame = Time.frameCount + 3;
            }
            else
            {
                _queuedSyntheticSteps = 0;
            }
        }

        public static void RequestSyntheticLeftMove(InputCrossStatus.MoveDir dir)
        {
            if (dir == InputCrossStatus.MoveDir.None) return;
            _pendingWheelDir = dir;
            _lastWheelMoveFrame = Time.frameCount;
        }

        public static void UpdateWheelState()
        {
            if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                return;

            // Pump queued multi-step synthetic actions (spaced 3 frames apart so transitions never drop steps)
            if (_queuedSyntheticSteps > 0 && Time.frameCount >= _nextSyntheticStepFrame)
            {
                _pendingSyntheticTabMode = _queuedSyntheticMode;
                _lastSyntheticTabFrame = Time.frameCount;
                _queuedSyntheticSteps--;
                _nextSyntheticStepFrame = Time.frameCount + 3;
            }

            float scrollY = KeyBindingSystem.GetMouseScrollY();
            if (Mathf.Abs(scrollY) < 0.01f)
                return;

            // When Mouse Wheel is zooming the Area Map (UIMap), don't hijack it as a list scroll
            if (CameraAndMapPatches.ShouldWheelZoomMapThisFrame())
                return;

            if (Plugin.Settings.ShiftWheelSwitchTabs.Value && KeyBindingSystem.IsAnyShiftPressed())
            {
                _pendingSyntheticTabMode = scrollY > 0f ? InputActionMode.UISelectL : InputActionMode.UISelectR;
                _lastSyntheticTabFrame = Time.frameCount;
                return;
            }

            if (Plugin.Settings.MouseWheelScrollLists.Value && CursorManager.IsUIActiveRecently)
            {
                _pendingWheelDir = scrollY > 0f ? InputCrossStatus.MoveDir.Up : InputCrossStatus.MoveDir.Down;
                _lastWheelMoveFrame = Time.frameCount;
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckAction))]
        private static class Patch_CheckAction
        {
            [HarmonyPrefix]
            private static bool Prefix(
                InputActionMode mode,
                InputCheckMode checkMode,
                string seCueSheetName,
                string overrideSEName,
                ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                        return true;

                    // Completely block game input while our Settings/Rebind overlay is open
                    if (SettingsRebindUI.IsOpen || SettingsRebindUI.ClosedThisFrame)
                    {
                        __result = false;
                        return false;
                    }

                    // 1) Synthetic action from clicking carousel pills, tabs, KeyHelp bar, or Shift+Wheel
                    if (checkMode == InputCheckMode.Trigger && _lastSyntheticTabFrame == Time.frameCount && SyntheticMatches(mode, _pendingSyntheticTabMode))
                    {
                        _lastSyntheticTabFrame = -1;
                        PlayActionSE(mode, seCueSheetName, overrideSEName);
                        __result = true;
                        return false;
                    }

                    // 2) Evaluate configured custom bindings for this InputActionMode
                    if (EvaluateCustomBinding(mode, checkMode))
                    {
                        PlayActionSE(mode, seCueSheetName, overrideSEName);
                        __result = true;
                        return false;
                    }

                    // 3) If KeepOriginalBindings == false, block vanilla keyboard while keeping gamepad alive
                    if (!Plugin.Settings.KeepOriginalBindings.Value && InputManager.DeviceType == InputManager.InputDeviceType.Keyboard)
                    {
                        // Keep AnyButton working on title screen
                        if (mode != InputActionMode.UIAnyButton)
                        {
                            __result = false;
                            return false;
                        }
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("InputPatches.CheckAction", ex);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckLeftMoveAction))]
        private static class Patch_CheckLeftMoveAction
        {
            [HarmonyPrefix]
            private static bool Prefix(
                ref InputCrossStatus.MoveDir dir,
                ref int count,
                ref bool repeated,
                string seCueSheetName,
                string overrideSEName,
                ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                        return true;

                    if (SettingsRebindUI.IsOpen || SettingsRebindUI.ClosedThisFrame)
                    {
                        dir = InputCrossStatus.MoveDir.None;
                        count = 0;
                        repeated = false;
                        __result = false;
                        return false;
                    }

                    if (_lastWheelMoveFrame == Time.frameCount && _pendingWheelDir != InputCrossStatus.MoveDir.None)
                    {
                        dir = _pendingWheelDir;
                        count = 1;
                        repeated = false;
                        _lastWheelMoveFrame = -1;
                        _pendingWheelDir = InputCrossStatus.MoveDir.None;

                        string se = string.IsNullOrEmpty(overrideSEName) ? "SE_sys_0002" : overrideSEName;
                        InputManager.PlayInputSE(seCueSheetName, se);
                        __result = true;
                        return false;
                    }

                    return true;
                }
                catch
                {
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckSystemUILeftMove),
            new Type[] { typeof(InputCrossStatus.MoveDir), typeof(int), typeof(bool) },
            new ArgumentType[] { ArgumentType.Out, ArgumentType.Out, ArgumentType.Out })]
        private static class Patch_CheckSystemUILeftMove
        {
            [HarmonyPrefix]
            private static bool Prefix(
                ref InputCrossStatus.MoveDir dir,
                ref int count,
                ref bool repeated,
                ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                        return true;

                    if (SettingsRebindUI.IsOpen || SettingsRebindUI.ClosedThisFrame)
                    {
                        dir = InputCrossStatus.MoveDir.None;
                        count = 0;
                        repeated = false;
                        __result = false;
                        return false;
                    }

                    if (_lastWheelMoveFrame == Time.frameCount && _pendingWheelDir != InputCrossStatus.MoveDir.None)
                    {
                        dir = _pendingWheelDir;
                        count = 1;
                        repeated = false;
                        _lastWheelMoveFrame = -1;
                        _pendingWheelDir = InputCrossStatus.MoveDir.None;
                        __result = true;
                        return false;
                    }

                    return true;
                }
                catch
                {
                    return true;
                }
            }
        }

        /// <summary>
        /// Fixes the vanilla bug in InputManager.CheckDevice() where having any controller plugged in
        /// locks DeviceType to the controller forever. Now switches cleanly between Keyboard/Mouse and Gamepad.
        /// </summary>
        [HarmonyPatch(typeof(InputManager), "CheckDevice")]
        private static class Patch_CheckDevice
        {
            [HarmonyPostfix]
            private static void Postfix(InputManager __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || __instance == null)
                        return;

                    if (_lastDeviceCheckFrame != Time.frameCount)
                    {
                        _lastDeviceCheckFrame = Time.frameCount;

                        // Check if any gamepad control was meaningfully actuated
                        bool gamepadUsed = false;
                        var pads = Gamepad.all;
                        if (pads != null)
                        {
                            for (int i = 0; i < pads.Count; i++)
                            {
                                var pad = pads[i];
                                if (pad != null && InputControlExtensions.IsActuated(pad, 0.25f))
                                {
                                    gamepadUsed = true;
                                    break;
                                }
                            }
                        }

                        if (gamepadUsed)
                        {
                            _preferKeyboardIcons = false;
                        }
                        else if (KeyBindingSystem.AnyKeyboardOrMouseActivity())
                        {
                            _preferKeyboardIcons = true;
                        }
                    }

                    if (_preferKeyboardIcons)
                    {
                        __instance._deviceType = InputManager.InputDeviceType.Keyboard;
                    }
                }
                catch { }
            }
        }

        private static bool EvaluateCustomBinding(InputActionMode mode, InputCheckMode checkMode)
        {
            var s = Plugin.Settings;
            switch (mode)
            {
                case InputActionMode.UIDecide:
                case InputActionMode.SystemUIDecide:
                case InputActionMode.WarDecide:
                {
                    // Non-MouseLeft tokens (e.g., Space, Mouse4, etc.) work anywhere in UI
                    if (KeyBindingSystem.CheckTokenList(s.ConfirmTokens, checkMode, allowMouseLeft: false))
                        return true;

                    // MouseLeft confirms ONLY when clicking a valid UI item (or "click anywhere" screen)
                    if (checkMode == InputCheckMode.Trigger
                        && MouseUIController.ShouldAllowMouseClickConfirmThisFrame()
                        && HasToken(s.ConfirmTokens, "MouseLeft"))
                    {
                        return KeyBindingSystem.CheckToken("MouseLeft", InputCheckMode.Trigger, allowMouseLeft: true);
                    }
                    return false;
                }

                case InputActionMode.UICancel:
                case InputActionMode.SystemUICancel:
                case InputActionMode.WarCancel:
                {
                    if (checkMode == InputCheckMode.Hold)
                    {
                        // Used by UIScenarioSkip (hold to skip cutscene)
                        return KeyBindingSystem.CheckTokenList(s.DialogSkipHoldTokens, InputCheckMode.Hold, allowMouseLeft: false);
                    }
                    return KeyBindingSystem.CheckTokenList(s.CancelTokens, checkMode, allowMouseLeft: false);
                }

                case InputActionMode.UIAnyButton:
                {
                    if (checkMode == InputCheckMode.Trigger && !CursorManager.JustRegainedFocusThisFrame)
                    {
                        if (KeyBindingSystem.CheckToken("MouseLeft", InputCheckMode.Trigger, true))
                            return true;
                        if (KeyBindingSystem.CheckTokenList(s.ConfirmTokens, InputCheckMode.Trigger, true))
                            return true;
                    }
                    return false;
                }

                case InputActionMode.PlayerCheck:
                {
                    // In field exploration: Space, F, or MouseLeft (only when no UI is open, cooldown elapsed, and window wasn't just focused)
                    bool allowMouse = !CursorManager.IsPostUICooldownActive && !CursorManager.JustRegainedFocusThisFrame;
                    return KeyBindingSystem.CheckTokenList(s.InteractTokens, checkMode, allowMouseLeft: allowMouse);
                }

                case InputActionMode.PlayerWalk:
                    return KeyBindingSystem.CheckTokenList(s.WalkToggleHoldTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.MenuOpen:
                    return KeyBindingSystem.CheckTokenList(s.MainMenuTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.MapOpen:
                    return KeyBindingSystem.CheckTokenList(s.WorldMapTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UIOption:
                {
                    // Inside active UI/menus/shops (which also poll UIOption), ignore Escape so it ONLY fires UICancel
                    // and never double-triggers both Cancel + UIOption on the same press. Non-Escape keys (e.g. P) still work!
                    if (CursorManager.IsUIActiveRecently)
                        return CheckTokenListExcludingEscape(s.PauseSystemMenuTokens, checkMode);

                    return KeyBindingSystem.CheckTokenList(s.PauseSystemMenuTokens, checkMode, allowMouseLeft: false);
                }

                case InputActionMode.UISelectL:
                case InputActionMode.WarAngerGauge:
                    return KeyBindingSystem.CheckTokenList(s.TabPrevLBTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UISelectR:
                case InputActionMode.WarMoraleGauge:
                    return KeyBindingSystem.CheckTokenList(s.TabNextRBTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UISelectL2:
                    return KeyBindingSystem.CheckTokenList(s.SectionPrevLTTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UISelectR2:
                    return KeyBindingSystem.CheckTokenList(s.SectionNextRTTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UISelectL3:
                    return KeyBindingSystem.CheckTokenList(s.SortFilterLSTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UISelectR3:
                    return KeyBindingSystem.CheckTokenList(s.SecondaryActionRSTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UIAutoEquip:
                case InputActionMode.WarCorpsDetail:
                    return KeyBindingSystem.CheckTokenList(s.AuxActionXTokens, checkMode, allowMouseLeft: false);

                case InputActionMode.UIStatusChange:
                case InputActionMode.UIMapSwitching:
                case InputActionMode.WarBattleStart:
                case InputActionMode.WarCorpsEdit:
                case InputActionMode.WarCorpsEditComplete:
                    return KeyBindingSystem.CheckTokenList(s.DetailsViewYTokens, checkMode, allowMouseLeft: false);

                default:
                    return false;
            }
        }

        private static bool SyntheticMatches(InputActionMode requested, InputActionMode pending)
        {
            if (requested == pending) return true;
            if (pending == InputActionMode.UIDecide && (requested == InputActionMode.SystemUIDecide || requested == InputActionMode.WarDecide)) return true;
            if (pending == InputActionMode.UICancel && (requested == InputActionMode.SystemUICancel || requested == InputActionMode.WarCancel)) return true;
            if (pending == InputActionMode.UIStatusChange && requested == InputActionMode.UIMapSwitching) return true;
            return false;
        }

        private static bool CheckTokenListExcludingEscape(IReadOnlyList<string> tokens, InputCheckMode checkMode)
        {
            if (tokens == null) return false;
            for (int i = 0; i < tokens.Count; i++)
            {
                string t = tokens[i];
                if (t.Equals("Escape", StringComparison.OrdinalIgnoreCase) || t.Equals("Esc", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (KeyBindingSystem.CheckToken(t, checkMode, allowMouseLeft: false))
                    return true;
            }
            return false;
        }

        private static bool HasToken(List<string> tokens, string needle)
        {
            if (tokens == null) return false;
            for (int i = 0; i < tokens.Count; i++)
                if (tokens[i].Equals(needle, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static void PlayActionSE(InputActionMode mode, string seCueSheetName, string overrideSEName)
        {
            try
            {
                if (!string.IsNullOrEmpty(overrideSEName))
                {
                    InputManager.PlayInputSE(seCueSheetName, overrideSEName);
                    return;
                }
                var delayed = InputManager.GetDelayedSE(mode);
                if (delayed.IsValid)
                    delayed.Play();
            }
            catch { }
        }
    }
}
