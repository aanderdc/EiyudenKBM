using System;
using System.Collections.Generic;
using FieldStage.UI;
using HarmonyLib;
using UI.Title;
using UnityEngine;
using UnityEngine.InputSystem;

namespace EiyudenKBM
{
    /// <summary>
    /// Precision Mouse UI controller for Eiyuden Chronicle's custom uGUI menus:
    /// - Title Screen (UI.Title.SelectState / TitleCanvas)
    /// - DialogSelector (Pause/SystemMenu, OptionMenu root, Confirmations, Yes/No)
    /// - OptionSecondaryMenu (Options toggles, selectors, sliders with exact control zones)
    /// - OptionMenu integration: injects bilingual "Keyboard & Mouse Controls" button with live language refresh
    /// - ScrollList (Save/Load, Inventory, Shops, WorldMap, Help, etc.) with viewport/mask clipping & EnableUpdate guard
    /// - MainMenu carousel arrows
    /// </summary>
    internal static class MouseUIController
    {
        private static int _allowMouseConfirmFrame = -1;
        private static Vector2 _lastHoverMousePos;
        private static int _lastHoverCheckFrame = -1;
        private static bool _mouseMovedThisFrame;

        // Track OptionMenu instances where we injected the KBM Controls button (for live EN/ES label refresh)
        private static readonly Dictionary<int, SelectorButton> InjectedOptionButtons = new();

        public static bool MouseMovedThisFrame => _mouseMovedThisFrame;

        public static bool ShouldAllowMouseClickConfirmThisFrame()
        {
            return _allowMouseConfirmFrame == Time.frameCount;
        }

        public static void AllowMouseConfirmThisFrame()
        {
            _allowMouseConfirmFrame = Time.frameCount;
        }

        public static void UpdateMouseMovementCache()
        {
            if (_lastHoverCheckFrame == Time.frameCount) return;
            _lastHoverCheckFrame = Time.frameCount;

            Vector2 pos = KeyBindingSystem.GetMousePosition();
            _mouseMovedThisFrame = (pos - _lastHoverMousePos).sqrMagnitude > 0.5f;
            if (_mouseMovedThisFrame)
                _lastHoverMousePos = pos;
        }

        public static bool HasDialogSafe()
        {
            try
            {
                return UIManager.Instance != null && UIManager.HasDialog();
            }
            catch
            {
                return false;
            }
        }

        public static bool IsLeftClickPressed()
        {
            if (CursorManager.JustRegainedFocusThisFrame)
                return false;
            var mouse = Mouse.current;
            return mouse != null && mouse.leftButton.wasPressedThisFrame;
        }

        public static bool HitTestComponent(Component comp, Vector2 screenPos, out RectTransform hitRect)
        {
            hitRect = null;
            if (HitboxUtility.TryGetVisualScreenRect(comp, out Rect r, out RectTransform rt))
            {
                if (r.Contains(screenPos))
                {
                    hitRect = rt;
                    return true;
                }
            }
            return false;
        }

        public static Camera ResolveCanvasCamera(Transform t)
        {
            try
            {
                if (t == null) return null;
                var canvas = t.GetComponentInParent<Canvas>();
                if (canvas != null)
                {
                    var root = canvas.rootCanvas != null ? canvas.rootCanvas : canvas;
                    if (root.renderMode == RenderMode.ScreenSpaceOverlay)
                        return null;
                    if (root.worldCamera != null)
                        return root.worldCamera;
                }
                if (UIManager.Instance != null && UIManager.UICamera != null)
                    return UIManager.UICamera;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Refreshes the injected "Keyboard & Mouse Controls" button label immediately when language changes in-game.
        /// </summary>
        public static void RefreshInjectedOptionLabels()
        {
            try
            {
                if (InjectedOptionButtons.Count == 0) return;
                string newLabel = Loc.OptionsMenuButtonText;
                List<int> stale = null;
                foreach (var kv in InjectedOptionButtons)
                {
                    var btn = kv.Value;
                    if (btn == null || btn.gameObject == null)
                    {
                        stale ??= new List<int>();
                        stale.Add(kv.Key);
                        continue;
                    }
                    if (btn._text != null)
                        btn._text.text = newLabel;
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                        InjectedOptionButtons.Remove(stale[i]);
                }
            }
            catch { }
        }

        // =========================================================================
        // 1. TITLE SCREEN (UI.Title.SelectState)
        // =========================================================================
        [HarmonyPatch(typeof(SelectState), "PhaseUpdate")]
        private static class Patch_TitleSelectState
        {
            [HarmonyPrefix]
            private static void Prefix(SelectState __instance, IContext context)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    UpdateMouseMovementCache();

                    if (__instance == null || context == null) return;

                    var phase = __instance._phase.Active;

                    // "Press Any Button" phase: clicking anywhere triggers UIAnyButton
                    if (phase == SelectState.PhaseType.FirstMenu)
                    {
                        if (IsLeftClickPressed())
                            AllowMouseConfirmThisFrame();
                        return;
                    }

                    if (phase != SelectState.PhaseType.Select)
                        return;

                    // If a confirmation dialog (e.g. Quit Confirm) or Options menu is open on top, don't hit-test Title buttons behind it
                    if (HasDialogSafe())
                        return;

                    var titleCanvas = context.UITitle?.TryCast<TitleCanvas>();
                    if (titleCanvas == null) return;

                    var infos = titleCanvas.ContentInfos;
                    if (infos == null || infos.Length == 0) return;

                    bool clicked = IsLeftClickPressed();
                    if (!_mouseMovedThisFrame && !clicked && !HitboxUtility.IsDebugOverlayActive)
                        return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    int current = __instance._indexSequencer.Current;

                    int hitIdx = HitboxUtility.FindBestHit(
                        infos.Length,
                        i =>
                        {
                            var info = infos[i];
                            if (info == null || !info.IsActive || !info.IsEnable) return null;
                            return info._contentButton;
                        },
                        mousePos,
                        current,
                        out _,
                        out _,
                        debugTag: "Title");

                    if (hitIdx >= 0 && (_mouseMovedThisFrame || clicked))
                    {
                        if (hitIdx != current)
                        {
                            if (current >= 0 && current < infos.Length && infos[current] != null)
                                infos[current].Select(false);

                            var seq = __instance._indexSequencer;
                            seq.Reset(hitIdx, current);
                            __instance._indexSequencer = seq;

                            infos[hitIdx].Select(true);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }

                        if (clicked)
                            AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MouseUI.Title", ex);
                }
            }
        }

        // =========================================================================
        // 2. DIALOG SELECTOR (SystemMenu / Pause, OptionMenu root, Confirmations)
        // =========================================================================
        [HarmonyPatch(typeof(DialogSelector), "Update")]
        private static class Patch_DialogSelector
        {
            [HarmonyPrefix]
            private static void Prefix(DialogSelector __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsActive)
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    UpdateMouseMovementCache();

                    bool clicked = IsLeftClickPressed();
                    if (!_mouseMovedThisFrame && !clicked && !HitboxUtility.IsDebugOverlayActive)
                        return;

                    var buttons = __instance._buttonList;
                    if (buttons == null || buttons.Count == 0) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    int current = __instance._cursor;

                    int hitIdx = HitboxUtility.FindBestHit(
                        buttons.Count,
                        i =>
                        {
                            var btn = buttons[i];
                            if (btn == null || !btn.gameObject.activeInHierarchy) return null;
                            if (!btn.IsEnable || !btn.Selectable) return null;
                            return btn;
                        },
                        mousePos,
                        current,
                        out _,
                        out _,
                        debugTag: "Dlg");

                    if (hitIdx >= 0 && (_mouseMovedThisFrame || clicked))
                    {
                        if (hitIdx != current)
                        {
                            __instance.SetCursor(hitIdx);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }

                        if (clicked)
                            AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MouseUI.DialogSelector", ex);
                }
            }
        }

        // =========================================================================
        // 3. OPTION MENU — INJECT "Keyboard & Mouse Controls" IN SETTINGS
        // =========================================================================
        [HarmonyPatch(typeof(OptionMenu), "BeginRoot")]
        private static class Patch_OptionMenu_BeginRoot
        {
            [HarmonyPostfix]
            private static void Postfix(OptionMenu __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || __instance == null)
                        return;

                    CursorManager.MarkUIActiveThisFrame();

                    int id = __instance.GetInstanceID();
                    var selector = __instance._rootSelector;
                    var list = __instance._activeMenuItemTypeList;
                    if (selector == null || list == null) return;

                    if (!InjectedOptionButtons.ContainsKey(id))
                    {
                        var buttons = selector._buttonList;
                        if (buttons != null && buttons.Count == list.Count)
                        {
                            selector.AddButton(Loc.OptionsMenuButtonText, null, "system", "SE_sys_0000");
                            SelectorButton addedBtn = (selector._buttonList != null && selector._buttonList.Count > list.Count)
                                ? selector._buttonList[list.Count]
                                : null;
                            InjectedOptionButtons[id] = addedBtn;
                            Plugin.Logger?.LogInfo("[OptionMenu] Added KBM settings button: '" + Loc.OptionsMenuButtonText + "' (index=" + list.Count + ").");
                        }
                    }
                    else
                    {
                        RefreshInjectedOptionLabels();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Logger?.LogWarning("[OptionMenu.BeginRoot] " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(OptionMenu), "OnDisable")]
        private static class Patch_OptionMenu_OnDisable
        {
            [HarmonyPostfix]
            private static void Postfix(OptionMenu __instance)
            {
                if (__instance != null)
                    InjectedOptionButtons.Remove(__instance.GetInstanceID());
            }
        }

        [HarmonyPatch(typeof(OptionMenu), "OnMovedRoot")]
        private static class Patch_OptionMenu_OnMovedRoot
        {
            [HarmonyPrefix]
            private static bool Prefix(OptionMenu __instance, int index)
            {
                try
                {
                    if (__instance == null || __instance._activeMenuItemTypeList == null)
                        return true;

                    // Prevent ArgumentOutOfRangeException when hovering/selecting our injected button
                    if (index >= __instance._activeMenuItemTypeList.Count)
                    {
                        __instance._rootLastIndex = index;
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

        [HarmonyPatch(typeof(OptionMenu), "UpdateRoot")]
        private static class Patch_OptionMenu_UpdateRoot
        {
            [HarmonyPrefix]
            private static bool Prefix(OptionMenu __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || __instance == null)
                        return true;

                    CursorManager.MarkUIActiveThisFrame();

                    if (SettingsRebindUI.IsOpen)
                        return false;

                    var selector = __instance._rootSelector;
                    var list = __instance._activeMenuItemTypeList;
                    if (selector == null || list == null) return true;

                    int customIndex = list.Count;
                    if (selector.IsDecided && selector.Index == customIndex)
                    {
                        selector.CancelDecided();
                        SettingsRebindUI.Open(() =>
                        {
                            try
                            {
                                RefreshInjectedOptionLabels();
                                if (selector != null && selector.gameObject != null && selector.gameObject.activeInHierarchy)
                                    selector.SetCursor(customIndex);
                            }
                            catch { }
                        });
                        return false;
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Plugin.Logger?.LogWarning("[OptionMenu.UpdateRoot] " + ex.Message);
                    return true;
                }
            }
        }

        // =========================================================================
        // 4. OPTION SECONDARY MENU (Toggles, Selectors, Sliders + Title Difficulty Menu)
        // =========================================================================
        [HarmonyPatch(typeof(OptionSecondaryMenu), nameof(OptionSecondaryMenu.OnUpdate))]
        private static class Patch_OptionSecondaryMenu
        {
            [HarmonyPrefix]
            private static void Prefix(OptionSecondaryMenu __instance) => HandleOptionSecondaryMenu(__instance);
        }

        [HarmonyPatch(typeof(OptionSecondaryMenu), nameof(OptionSecondaryMenu.OnUpdateTitleOnly))]
        private static class Patch_OptionSecondaryMenu_TitleOnly
        {
            [HarmonyPrefix]
            private static void Prefix(OptionSecondaryMenu __instance) => HandleOptionSecondaryMenu(__instance);
        }

        private static void HandleOptionSecondaryMenu(OptionSecondaryMenu __instance)
        {
            try
            {
                if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                    return;

                    if (__instance == null || __instance.IsLock)
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    UpdateMouseMovementCache();

                    bool clicked = IsLeftClickPressed();
                    if (!_mouseMovedThisFrame && !clicked && !HitboxUtility.IsDebugOverlayActive)
                        return;

                    var items = __instance._itemList;
                    if (items == null || items.Count == 0) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    int current = __instance._selectedIndex;

                    int hitIdx = HitboxUtility.FindBestHit(
                        items.Count,
                        i =>
                        {
                            var item = items[i];
                            if (item == null || !item.gameObject.activeInHierarchy) return null;
                            if (item._normalListItemBase != null && item._normalListItemBase.activeInHierarchy)
                                return item._normalListItemBase.transform;
                            return item;
                        },
                        mousePos,
                        current,
                        out Rect hitScreenRect,
                        out _,
                        debugTag: "OptSec");

                    if (hitIdx >= 0 && (_mouseMovedThisFrame || clicked))
                    {
                        var item = items[hitIdx];
                        if (hitIdx != current)
                        {
                            if (current >= 0 && current < items.Count && items[current] != null)
                                items[current].SetActive(false);

                            __instance._selectedIndex = hitIdx;
                            item.SetActive(true);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }

                        if (clicked)
                        {
                            if (item.Type == OptionSecondaryMenuItem.SecondaryMenuItemType.Toggle)
                            {
                                __instance.ChangeValue(1, false, false);
                            }
                            else if (item.Type == OptionSecondaryMenuItem.SecondaryMenuItemType.Select)
                            {
                                int delta = 1;
                                if (item._normalSelectionSet != null
                                    && HitboxUtility.TryGetVisualScreenRect(item._normalSelectionSet.transform, out Rect selRect, out _))
                                {
                                    // Click left half of selector widget -> previous (-1); right half or row title -> next (+1)
                                    if (selRect.Contains(mousePos))
                                        delta = mousePos.x >= selRect.center.x ? 1 : -1;
                                }
                                else if (hitScreenRect.width > 1f)
                                {
                                    float normX = (mousePos.x - hitScreenRect.xMin) / hitScreenRect.width;
                                    delta = normX >= 0.65f ? 1 : -1;
                                }
                                __instance.ChangeValue(delta, false, false);
                            }
                            else if (item.Type == OptionSecondaryMenuItem.SecondaryMenuItemType.Slider)
                            {
                                int delta = 1;
                                Component sliderZone = item._normalSliderBar != null
                                    ? (Component)item._normalSliderBar
                                    : (item._normalSliderSet != null ? (Component)item._normalSliderSet.transform : null);

                                if (sliderZone != null
                                    && HitboxUtility.TryGetVisualScreenRect(sliderZone, out Rect barRect, out _))
                                {
                                    delta = mousePos.x >= barRect.center.x ? 1 : -1;
                                }
                                else if (hitScreenRect.width > 1f)
                                {
                                    float normX = (mousePos.x - hitScreenRect.xMin) / hitScreenRect.width;
                                    delta = normX >= 0.65f ? 1 : -1;
                                }
                                __instance.ChangeValue(delta, false, false);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MouseUI.OptionSecondary", ex);
                }
        }

        // =========================================================================
        // 5. SCROLL LIST (Save/Load, Inventory, Shops, WorldMap, Help, etc.)
        // =========================================================================
        [HarmonyPatch(typeof(ScrollList), "OnUpdate")]
        private static class Patch_ScrollList
        {
            [HarmonyPrefix]
            private static void Prefix(ScrollList __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.EnableUpdate || !__instance.HasItem || __instance._isCursorMoving || HasDialogSafe())
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    UpdateMouseMovementCache();

                    bool clicked = IsLeftClickPressed();
                    if (!_mouseMovedThisFrame && !clicked && !HitboxUtility.IsDebugOverlayActive)
                        return;

                    var items = __instance._itemList;
                    if (items == null || items.Count == 0) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    var viewport = __instance.ScrollRect != null ? __instance.ScrollRect.viewport : null;
                    int current = __instance._selectIndex;

                    int hitIdx = HitboxUtility.FindBestHit(
                        items.Count,
                        i =>
                        {
                            var item = items[i];
                            return (item != null && item.gameObject.activeInHierarchy) ? item : null;
                        },
                        mousePos,
                        current,
                        out _,
                        out _,
                        explicitClipViewport: viewport,
                        debugTag: "List");

                    if (hitIdx >= 0 && (_mouseMovedThisFrame || clicked))
                    {
                        if (hitIdx != current)
                        {
                            __instance.SelectItem(hitIdx);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }

                        if (clicked)
                            AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MouseUI.ScrollList", ex);
                }
            }
        }

        // =========================================================================
        // 6. MAIN MENU CAROUSEL (Click left/right pills OR any visible outer section icon)
        // =========================================================================
        [HarmonyPatch(typeof(MainMenu), "Update")]
        private static class Patch_MainMenu
        {
            [HarmonyPrefix]
            private static void Prefix(MainMenu __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance._isOpen)
                        return;

                    CursorManager.MarkUIActiveThisFrame();

                    if (__instance.isLockMainMenu || HasDialogSafe())
                        return;

                    bool clicked = IsLeftClickPressed();
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    // 1) Left / Right top carousel pills (use parent container when available for full pill hitbox)
                    Component leftTarget = ResolveCarouselPill(__instance._leftMenu?._text);
                    if (leftTarget != null && HitboxUtility.TryGetVisualScreenRect(leftTarget, out Rect leftRect, out _))
                    {
                        bool hitLeft = leftRect.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(leftRect, hitLeft, false, "MenuL");
                        if (clicked && hitLeft)
                        {
                            InputPatches.RequestSyntheticAction(InputActionMode.UISelectL2);
                            return;
                        }
                    }

                    Component rightTarget = ResolveCarouselPill(__instance._rightMenu?._text);
                    if (rightTarget != null && HitboxUtility.TryGetVisualScreenRect(rightTarget, out Rect rightRect, out _))
                    {
                        bool hitRight = rightRect.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(rightRect, hitRight, false, "MenuR");
                        if (clicked && hitRight)
                        {
                            InputPatches.RequestSyntheticAction(InputActionMode.UISelectR2);
                            return;
                        }
                    }

                    // 2) Outer visible carousel section icons (step smoothly toward any clicked section icon!)
                    var items = __instance._menuItemList;
                    var carousel = __instance._carousel;
                    if (items != null && items.Count > 2 && carousel != null)
                    {
                        int center = carousel.CenterIndex;
                        int n = items.Count;
                        for (int i = 0; i < n; i++)
                        {
                            var mi = items[i];
                            if (mi == null || mi.Icon == null || !mi.Icon.gameObject.activeInHierarchy) continue;
                            if (i == center) continue;

                            if (HitboxUtility.TryGetVisualScreenRect(mi.Icon, out Rect iconRect, out _))
                            {
                                bool hit = iconRect.Contains(mousePos);
                                if (debug) HitboxUtility.RecordDebugBox(iconRect, hit, false, $"MIcon[{i}]");
                                if (clicked && hit)
                                {
                                    // Determine left vs right relative to screen center
                                    bool isRightSide = iconRect.center.x > Screen.width * 0.5f;
                                    int dist = Math.Min(Math.Abs(i - center), n - Math.Abs(i - center));
                                    if (dist < 1) dist = 1;
                                    InputPatches.QueueSyntheticActionSteps(
                                        isRightSide ? InputActionMode.UISelectR2 : InputActionMode.UISelectL2,
                                        Math.Min(dist, 3));
                                    return;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MouseUI.MainMenu", ex);
                }
            }
        }

        internal static Component ResolveCarouselPill(TMPro.TextMeshProUGUI txt)
        {
            if (txt == null || !txt.gameObject.activeInHierarchy) return null;
            var parent = txt.transform.parent;
            if (parent != null && parent.TryCast<RectTransform>() != null && parent.gameObject.activeInHierarchy)
            {
                if (HitboxUtility.TryGetRectTransformScreenRect(parent.TryCast<RectTransform>(), ResolveCanvasCamera(parent), out Rect pr))
                {
                    if (pr.width > 40f && pr.width < Screen.width * 0.35f && pr.height > 20f && pr.height < 140f)
                        return parent;
                }
            }
            return txt;
        }
    }
}
