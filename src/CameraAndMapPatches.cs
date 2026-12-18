using System;
using FieldStage.UI;
using FieldStage.UI.Map;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace EiyudenKBM
{
    /// <summary>
    /// Exploration camera control (Mouse Drag + Q/E keys) and FULL interactive Map / World Map controls:
    /// - MapWindow top carousel ([World] / [Map] / [Story]) clickable directly.
    /// - UIMap & UIWorldMap: Left-click drag to pan inside viewport, Mouse Wheel to zoom,
    ///   clickable zoom +/- & slider, clickable pan arrows, clickable floor-switch arrows.
    /// - WorldMapScrollList: click ANY World Map region/town icon directly on the map to select/teleport,
    ///   plus clickable page arrows!
    /// </summary>
    internal static class CameraAndMapPatches
    {
        private static int _lastMapActiveFrame = -100;
        private static int _lastAreaMapActiveFrame = -100;
        private static int _lastWorldMapActiveFrame = -100;
        private static bool _mouseOverMapViewport;
        private static bool _mouseOverMapControl;
        private static Vector3 _syntheticMapScroll;
        private static int _syntheticMapScrollFrame = -1;
        private static float _syntheticMapZoom;
        private static int _syntheticMapZoomFrame = -1;
        private static Vector3 _syntheticMapFloorSwitch;
        private static int _syntheticMapFloorSwitchFrame = -1;

        private static bool IsMapOpenRecently => (Time.frameCount - _lastMapActiveFrame) <= 3;

        /// <summary>
        /// True when the Area Map (UIMap) or World Map canvas (not the town ScrollList) is open under the cursor,
        /// so Mouse Wheel zooms the map smoothly instead of firing list scroll.
        /// </summary>
        public static bool ShouldWheelZoomMapThisFrame()
        {
            bool areaActive = (Time.frameCount - _lastAreaMapActiveFrame) <= 3;
            bool worldActive = (Time.frameCount - _lastWorldMapActiveFrame) <= 3;
            return (areaActive || worldActive) && _mouseOverMapViewport;
        }

        [HarmonyPatch(typeof(InputManager), "get_RightMoveValue")]
        private static class Patch_RightMoveValue
        {
            [HarmonyPostfix]
            private static void Postfix(ref Vector2 __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                        return;

                    if (SettingsRebindUI.IsOpen || CursorManager.IsPostUICooldownActive || CursorManager.JustRegainedFocusThisFrame)
                        return;

                    var s = Plugin.Settings;
                    Vector2 extra = Vector2.zero;

                    string dragBtn = s.MouseDragCameraButton.Value;
                    if (!string.IsNullOrWhiteSpace(dragBtn) && !dragBtn.Equals("None", StringComparison.OrdinalIgnoreCase))
                    {
                        if (KeyBindingSystem.CheckToken(dragBtn, InputCheckMode.Hold, allowMouseLeft: true))
                        {
                            Vector2 delta = KeyBindingSystem.GetMouseDelta();
                            if (delta.sqrMagnitude > 0.001f)
                            {
                                float sx = s.MouseCameraSensitivityX.Value * 0.10f * (s.InvertMouseCameraX.Value ? -1f : 1f);
                                float sy = s.MouseCameraSensitivityY.Value * 0.10f * (s.InvertMouseCameraY.Value ? -1f : 1f);
                                extra.x += Mathf.Clamp(delta.x * sx, -1.5f, 1.5f);
                                extra.y += Mathf.Clamp(delta.y * sy, -1.5f, 1.5f);
                            }
                        }
                    }

                    if (KeyBindingSystem.CheckToken(s.FieldCameraLeftKey.Value, InputCheckMode.Hold, allowMouseLeft: false))
                        extra.x -= 1.0f;
                    if (KeyBindingSystem.CheckToken(s.FieldCameraRightKey.Value, InputCheckMode.Hold, allowMouseLeft: false))
                        extra.x += 1.0f;

                    if (extra.sqrMagnitude > 0.0001f)
                    {
                        __result = new Vector2(
                            Mathf.Clamp(__result.x + extra.x, -1.5f, 1.5f),
                            Mathf.Clamp(__result.y + extra.y, -1.5f, 1.5f));
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("CameraPatches.RightMoveValue", ex);
                }
            }
        }

        // =========================================================================
        // 1. MAP WINDOW TOP CAROUSEL ([World] / [Map] / [Story])
        // =========================================================================
        [HarmonyPatch(typeof(MapWindow), "Update")]
        private static class Patch_MapWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(MapWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance._isOpen)
                        return;

                    _lastMapActiveFrame = Time.frameCount;
                    CursorManager.MarkUIActiveThisFrame();

                    if (!__instance._useCarusel || __instance.isLockMap || MouseUIController.HasDialogSafe())
                        return;

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    Component leftTarget = MouseUIController.ResolveCarouselPill(__instance._leftMenu?._text);
                    if (leftTarget != null && HitboxUtility.TryGetVisualScreenRect(leftTarget, out Rect leftRect, out _))
                    {
                        bool hitL = leftRect.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(leftRect, hitL, false, "MapL");
                        if (clicked && hitL)
                        {
                            InputPatches.RequestSyntheticAction(InputActionMode.UISelectL2);
                            return;
                        }
                    }

                    Component rightTarget = MouseUIController.ResolveCarouselPill(__instance._rightMenu?._text);
                    if (rightTarget != null && HitboxUtility.TryGetVisualScreenRect(rightTarget, out Rect rightRect, out _))
                    {
                        bool hitR = rightRect.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(rightRect, hitR, false, "MapR");
                        if (clicked && hitR)
                        {
                            InputPatches.RequestSyntheticAction(InputActionMode.UISelectR2);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("MapWindow.Update", ex);
                }
            }
        }

        // =========================================================================
        // 2. AREA MAP (UIMap) — Clickable Zoom +/-/Slider, Pan Arrows, Floor Switch
        // =========================================================================
        [HarmonyPatch(typeof(UIMap), "FixedUpdate")]
        private static class Patch_UIMap_FixedUpdate
        {
            [HarmonyPrefix]
            private static void Prefix(UIMap __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.gameObject.activeInHierarchy || !__instance._isInput)
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    _lastMapActiveFrame = Time.frameCount;
                    _lastAreaMapActiveFrame = Time.frameCount;
                    CursorManager.MarkUIActiveThisFrame();

                    HandleMapControls(__instance._mask, __instance._scaleSlider, __instance._scrollArrows, __instance._swichingArrows);
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("UIMap.FixedUpdate", ex);
                }
            }
        }

        // =========================================================================
        // 3. WORLD MAP (UIWorldMap) — Zoom +/-/Slider, Pan Arrows, Viewport Tracking
        // =========================================================================
        [HarmonyPatch(typeof(UIWorldMap), "FixedUpdate")]
        private static class Patch_UIWorldMap_FixedUpdate
        {
            [HarmonyPrefix]
            private static void Prefix(UIWorldMap __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.gameObject.activeInHierarchy)
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    _lastMapActiveFrame = Time.frameCount;
                    _lastWorldMapActiveFrame = Time.frameCount;
                    CursorManager.MarkUIActiveThisFrame();

                    HandleMapControls(__instance._mask, __instance._scaleSlider, __instance._scrollArrows, null);
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("UIWorldMap.FixedUpdate", ex);
                }
            }
        }

        // =========================================================================
        // 4. WORLD MAP LOCATIONS & PAGE ARROWS (WorldMapScrollList)
        // =========================================================================
        [HarmonyPatch(typeof(WorldMapScrollList), "Update")]
        private static class Patch_WorldMapScrollList_Update
        {
            [HarmonyPrefix]
            private static void Prefix(WorldMapScrollList __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.gameObject.activeInHierarchy || !__instance._isInput || __instance.IsLock || MouseUIController.HasDialogSafe())
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    _lastMapActiveFrame = Time.frameCount;
                    _lastWorldMapActiveFrame = Time.frameCount;
                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!clicked && !moved && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    // A) Clickable Page Arrows (_pageArrows[0] = prev, _pageArrows[1] = next)
                    var pageArrows = __instance._pageArrows;
                    if (pageArrows != null && pageArrows.Count >= 2 && (clicked || debug))
                    {
                        for (int a = 0; a < Math.Min(pageArrows.Count, 2); a++)
                        {
                            var arrow = pageArrows[a];
                            if (arrow == null || !arrow.gameObject.activeInHierarchy) continue;
                            if (HitboxUtility.TryGetVisualScreenRect(arrow, out Rect ar, out _))
                            {
                                bool hit = ar.Contains(mousePos);
                                if (debug) HitboxUtility.RecordDebugBox(ar, hit, false, a == 0 ? "WMPrev" : "WMNext");
                                if (clicked && hit)
                                {
                                    var dir = a == 0 ? InputCrossStatus.MoveDir.Left : InputCrossStatus.MoveDir.Right;
                                    __instance.PageMove(dir, 1);
                                    InputManager.PlayInputSE("system", "SE_sys_0002");
                                    return;
                                }
                            }
                        }
                    }

                    // B) Clickable World Map Location Pins (_areaIcon / _areaPos) directly on the map!
                    var iconListObj = __instance._areaIcon != null ? __instance._areaIcon : __instance._areaPos;
                    var icons = iconListObj?.IconList;
                    if (icons != null && icons.Count > 0)
                    {
                        int hitIconIdx = HitboxUtility.FindBestHit(
                            icons.Count,
                            i =>
                            {
                                var ic = icons[i];
                                if (ic == null || !ic.gameObject.activeInHierarchy) return null;
                                return ic.Image != null ? (Component)ic.Image : ic;
                            },
                            mousePos,
                            -1,
                            out _,
                            out _,
                            debugTag: "WMPin");

                        if (hitIconIdx >= 0 && (moved || clicked))
                        {
                            int areaId = icons[hitIconIdx].AreaId;
                            if (TrySelectWorldMapArea(__instance, areaId))
                            {
                                if (clicked)
                                    MouseUIController.AllowMouseConfirmThisFrame();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("WorldMapScrollList.Update", ex);
                }
            }
        }

        private static bool TrySelectWorldMapArea(WorldMapScrollList list, int areaId)
        {
            // 1) Check currently visible page first
            var items = list._itemList;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var wmItem = items[i]?.TryCast<WorldMapListItem>();
                    if (wmItem != null && wmItem.Master != null && wmItem.Master.Id == areaId)
                    {
                        if (i != list._selectIndex)
                        {
                            list.SelectItem(i);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }
                        return true;
                    }
                }
            }

            // 2) Check other pages in _itemDict so clicking any town pin on the map jumps straight to its page!
            var dict = list._itemDict;
            if (dict != null)
            {
                for (int page = 0; page < list._pageMax; page++)
                {
                    if (!dict.ContainsKey(page)) continue;
                    var pageItems = dict[page];
                    if (pageItems == null) continue;
                    for (int i = 0; i < pageItems.Count; i++)
                    {
                        var wmItem = pageItems[i]?.TryCast<WorldMapListItem>();
                        if (wmItem != null && wmItem.Master != null && wmItem.Master.Id == areaId)
                        {
                            list._pageIndex = page;
                            list.ShowItems(page);
                            list.SelectItem(i);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static void HandleMapControls(
            RectTransform mask,
            UIMap.ScaleSlider scaleSlider,
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<UIMap.ScrollArrow> scrollArrows,
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<UIMap.ScrollArrow> switchingArrows)
        {
            Vector2 mousePos = KeyBindingSystem.GetMousePosition();
            var mouse = Mouse.current;
            bool held = mouse != null && mouse.leftButton.isPressed && !CursorManager.JustRegainedFocusThisFrame;
            bool clicked = MouseUIController.IsLeftClickPressed();
            bool debug = HitboxUtility.IsDebugOverlayActive;

            _mouseOverMapViewport = false;
            _mouseOverMapControl = false;

            if (mask != null && HitboxUtility.TryGetVisualScreenRect(mask, out Rect maskRect, out _, expandToChildren: false))
            {
                _mouseOverMapViewport = maskRect.Contains(mousePos);
            }

            // 1) Scale Slider (+ / - icons and Slider bar)
            if (scaleSlider != null)
            {
                if (scaleSlider.PlusIcon != null && HitboxUtility.TryGetVisualScreenRect(scaleSlider.PlusIcon, out Rect plusR, out _))
                {
                    bool hit = plusR.Contains(mousePos);
                    if (debug) HitboxUtility.RecordDebugBox(plusR, hit, false, "Zoom+");
                    if (hit)
                    {
                        _mouseOverMapControl = true;
                        if (held)
                        {
                            _syntheticMapZoom = 1.0f;
                            _syntheticMapZoomFrame = Time.frameCount;
                        }
                    }
                }

                if (scaleSlider.MinusIcon != null && HitboxUtility.TryGetVisualScreenRect(scaleSlider.MinusIcon, out Rect minusR, out _))
                {
                    bool hit = minusR.Contains(mousePos);
                    if (debug) HitboxUtility.RecordDebugBox(minusR, hit, false, "Zoom-");
                    if (hit)
                    {
                        _mouseOverMapControl = true;
                        if (held)
                        {
                            _syntheticMapZoom = -1.0f;
                            _syntheticMapZoomFrame = Time.frameCount;
                        }
                    }
                }

                if (!_mouseOverMapControl && scaleSlider.Slider != null
                    && HitboxUtility.TryGetVisualScreenRect(scaleSlider.Slider, out Rect slR, out _))
                {
                    bool hit = slR.Contains(mousePos);
                    if (debug) HitboxUtility.RecordDebugBox(slR, hit, false, "ZoomBar");
                    if (hit)
                    {
                        _mouseOverMapControl = true;
                        if (held)
                        {
                            // Compare cursor position along slider to current normalized value
                            float target = slR.height > slR.width
                                ? Mathf.Clamp01((mousePos.y - slR.yMin) / Mathf.Max(1f, slR.height))
                                : Mathf.Clamp01((mousePos.x - slR.xMin) / Mathf.Max(1f, slR.width));
                            float cur = scaleSlider.Slider.normalizedValue;
                            float diff = target - cur;
                            if (Mathf.Abs(diff) > 0.03f)
                            {
                                _syntheticMapZoom = diff > 0f ? 1.0f : -1.0f;
                                _syntheticMapZoomFrame = Time.frameCount;
                            }
                        }
                    }
                }
            }

            // 2) Scroll Arrows (hold to pan in direction)
            if (scrollArrows != null)
            {
                for (int i = 0; i < scrollArrows.Length; i++)
                {
                    var sa = scrollArrows[i];
                    if (sa == null || sa.Arrow == null || !sa.Arrow.gameObject.activeInHierarchy) continue;
                    if (HitboxUtility.TryGetVisualScreenRect(sa.Arrow, out Rect ar, out _))
                    {
                        bool hit = ar.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(ar, hit, false, $"Pan{sa.Direction}");
                        if (hit)
                        {
                            _mouseOverMapControl = true;
                            if (held)
                            {
                                Vector3 v = sa.Direction switch
                                {
                                    UIMap.ScrollDirection.Up => new Vector3(0, 1f, 0),
                                    UIMap.ScrollDirection.Down => new Vector3(0, -1f, 0),
                                    UIMap.ScrollDirection.Left => new Vector3(-1f, 0, 0),
                                    UIMap.ScrollDirection.Right => new Vector3(1f, 0, 0),
                                    _ => Vector3.zero
                                };
                                _syntheticMapScroll = v;
                                _syntheticMapScrollFrame = Time.frameCount;
                            }
                        }
                    }
                }
            }

            // 3) Floor-Switching Arrows (_swichingArrows — click to switch dungeon/castle floors)
            if (switchingArrows != null)
            {
                for (int i = 0; i < switchingArrows.Length; i++)
                {
                    var sw = switchingArrows[i];
                    if (sw == null || sw.Arrow == null || !sw.Arrow.gameObject.activeInHierarchy) continue;
                    if (HitboxUtility.TryGetVisualScreenRect(sw.Arrow, out Rect ar, out _))
                    {
                        bool hit = ar.Contains(mousePos);
                        if (debug) HitboxUtility.RecordDebugBox(ar, hit, false, $"Flr{sw.Direction}");
                        if (hit)
                        {
                            _mouseOverMapControl = true;
                            if (clicked)
                            {
                                Vector3 v = sw.Direction switch
                                {
                                    UIMap.ScrollDirection.Up => new Vector3(0, 1f, 0),
                                    UIMap.ScrollDirection.Down => new Vector3(0, -1f, 0),
                                    UIMap.ScrollDirection.Left => new Vector3(-1f, 0, 0),
                                    UIMap.ScrollDirection.Right => new Vector3(1f, 0, 0),
                                    _ => Vector3.zero
                                };
                                _syntheticMapFloorSwitch = v;
                                _syntheticMapFloorSwitchFrame = Time.frameCount;
                            }
                        }
                    }
                }
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckMapScroll))]
        private static class Patch_CheckMapScroll
        {
            [HarmonyPostfix]
            private static void Postfix(ref Vector3 axis, ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (!IsMapOpenRecently) return;

                    Vector3 extra = Vector3.zero;

                    // Synthetic pan from holding clickable map arrows
                    if ((Time.frameCount - _syntheticMapScrollFrame) <= 1)
                        extra += _syntheticMapScroll;

                    // Drag map with MouseLeft (only when inside viewport and NOT dragging a slider/arrow/button)
                    var mouse = Mouse.current;
                    if (mouse != null && mouse.leftButton.isPressed && !_mouseOverMapControl && _mouseOverMapViewport)
                    {
                        Vector2 delta = mouse.delta.ReadValue();
                        if (delta.sqrMagnitude > 0.25f)
                        {
                            extra.x -= Mathf.Clamp(delta.x * 0.14f, -2.5f, 2.5f);
                            extra.y -= Mathf.Clamp(delta.y * 0.14f, -2.5f, 2.5f);
                        }
                    }

                    // WASD panning in map
                    var kb = Keyboard.current;
                    if (kb != null)
                    {
                        if (kb.aKey.isPressed) extra.x -= 1f;
                        if (kb.dKey.isPressed) extra.x += 1f;
                        if (kb.sKey.isPressed) extra.y -= 1f;
                        if (kb.wKey.isPressed) extra.y += 1f;
                    }

                    if (extra.sqrMagnitude > 0.001f)
                    {
                        axis += extra;
                        __result = true;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckMapZoom))]
        private static class Patch_CheckMapZoom
        {
            [HarmonyPostfix]
            private static void Postfix(ref Vector3 axis, ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (!IsMapOpenRecently) return;

                    float z = 0f;

                    // 1) Clickable zoom +/- & slider
                    if ((Time.frameCount - _syntheticMapZoomFrame) <= 1)
                        z += _syntheticMapZoom;

                    // 2) Mouse Wheel Zoom when hovering map viewport!
                    if (ShouldWheelZoomMapThisFrame())
                    {
                        float scrollY = KeyBindingSystem.GetMouseScrollY();
                        if (Mathf.Abs(scrollY) > 0.01f)
                            z += scrollY > 0f ? 2.5f : -2.5f;
                    }

                    // 3) Keyboard +/- zoom
                    var kb = Keyboard.current;
                    if (kb != null)
                    {
                        if (kb.equalsKey.isPressed || kb.numpadPlusKey.isPressed) z += 1f;
                        if (kb.minusKey.isPressed || kb.numpadMinusKey.isPressed) z -= 1f;
                    }

                    if (Mathf.Abs(z) > 0.01f)
                    {
                        axis.y += z;
                        __result = true;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(InputManager), nameof(InputManager.CheckMapSwiching))]
        private static class Patch_CheckMapSwiching
        {
            [HarmonyPostfix]
            private static void Postfix(ref Vector3 axis, ref bool __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (!IsMapOpenRecently) return;

                    if ((Time.frameCount - _syntheticMapFloorSwitchFrame) <= 1)
                    {
                        axis += _syntheticMapFloorSwitch;
                        _syntheticMapFloorSwitchFrame = -10;
                        __result = true;
                    }
                }
                catch { }
            }
        }
    }
}
