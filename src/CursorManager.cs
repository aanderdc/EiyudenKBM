using System;
using UnityEngine;

namespace EiyudenKBM
{
    /// <summary>
    /// Ensures the mouse cursor is ALWAYS visible and unlocked in menus, title, dialogs, battle, and rebind UI,
    /// and follows FieldCursorMode during exploration without ever getting trapped or lost on alt-tab/scene load.
    /// </summary>
    internal static class CursorManager
    {
        private static float _lastMouseMoveTime;
        private static Vector2 _lastMousePos;
        private static int _lastUiActiveFrame = -100;
        private static int _uiClosedCooldownUntilFrame = -100;
        private static int _focusRestoredFrame = -100;
        private static bool _wasUiActiveLastFrame;

        /// <summary>
        /// Called by active UI panels (Title, DialogSelector, ScrollList, OptionMenu, Battle, Dialog, etc.)
        /// to notify that an interactive UI is currently on screen.
        /// </summary>
        public static void MarkUIActiveThisFrame()
        {
            _lastUiActiveFrame = Time.frameCount;
        }

        /// <summary>
        /// Explicitly extends the post-UI cooldown (e.g., when closing SettingsRebindUI) so stray
        /// MouseLeft/MouseRight clicks never bleed into field interact or camera drag.
        /// </summary>
        public static void MarkUIClosedThisFrame()
        {
            _uiClosedCooldownUntilFrame = Math.Max(_uiClosedCooldownUntilFrame, Time.frameCount + 6);
        }

        public static bool IsUIActiveRecently => (Time.frameCount - _lastUiActiveFrame) <= 3 || SettingsRebindUI.IsOpen;

        /// <summary>
        /// True while any UI is active OR for a brief ~6-frame cooldown right after a UI closes.
        /// Prevents closing a menu/dialog with LMB/RMB from triggering field interact or camera drag.
        /// </summary>
        public static bool IsPostUICooldownActive =>
            IsUIActiveRecently || Time.frameCount <= _uiClosedCooldownUntilFrame;

        /// <summary>
        /// True for 2 frames right after the game window regains OS focus (Alt-Tab / clicking back into window).
        /// </summary>
        public static bool JustRegainedFocusThisFrame =>
            (Time.frameCount - _focusRestoredFrame) <= 1;

        public static void Update()
        {
            try
            {
                if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                    return;

                bool uiNow = IsUIActiveRecently;
                if (_wasUiActiveLastFrame && !uiNow)
                {
                    _uiClosedCooldownUntilFrame = Math.Max(_uiClosedCooldownUntilFrame, Time.frameCount + 6);
                }
                _wasUiActiveLastFrame = uiNow;

                // Never trap cursor
                if (Cursor.lockState != CursorLockMode.None)
                    Cursor.lockState = CursorLockMode.None;

                Vector2 pos = KeyBindingSystem.GetMousePosition();
                if ((pos - _lastMousePos).sqrMagnitude > 1.0f)
                {
                    _lastMousePos = pos;
                    _lastMouseMoveTime = Time.unscaledTime;
                }

                // Always visible in UI, title, menus, battle, dialogs, or when our Settings Rebind UI is open
                if (IsUIActiveRecently)
                {
                    if (!Cursor.visible) Cursor.visible = true;
                    return;
                }

                // In exploration (field): respect configured cursor behavior
                switch (Plugin.Settings.FieldCursorMode.Value)
                {
                    case FieldCursorBehavior.AlwaysVisible:
                        if (!Cursor.visible) Cursor.visible = true;
                        break;

                    case FieldCursorBehavior.AlwaysHiddenInField:
                        if (Cursor.visible) Cursor.visible = false;
                        break;

                    case FieldCursorBehavior.AutoHideInField:
                    default:
                        float elapsed = Time.unscaledTime - _lastMouseMoveTime;
                        bool shouldShow = elapsed < Math.Max(0.3f, Plugin.Settings.AutoHideDelaySeconds.Value);
                        if (Cursor.visible != shouldShow)
                            Cursor.visible = shouldShow;
                        break;
                }
            }
            catch (Exception ex)
            {
                Plugin.LogErrorThrottled("CursorManager.Update", ex);
            }
        }

        public static void OnFocusRestored()
        {
            try
            {
                _focusRestoredFrame = Time.frameCount;
                Cursor.lockState = CursorLockMode.None;
                _lastMouseMoveTime = Time.unscaledTime;
                if (IsUIActiveRecently) Cursor.visible = true;
            }
            catch { }
        }
    }
}
