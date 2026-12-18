using System;
using System.Collections.Generic;
using FieldStage.UI;
using HarmonyLib;
using UnityEngine;

namespace EiyudenKBM
{
    /// <summary>
    /// Comprehensive direct mouse hover & click support across ALL remaining in-game menus,
    /// tabs, popups, character grids, equipment/rune slots, formation, tactics, blacksmith,
    /// HQ party organization, and the universal bottom KeyHelpMenu bar.
    /// Every class, field, enum, and method here was verified directly in dump.cs.
    /// </summary>
    internal static class FullMenuMousePatches
    {
        // Lightweight active registries populated by Harmony hooks (zero FindObjectsOfType per frame!)
        private static readonly List<UIListTabs> ActiveListTabs = new(8);
        private static readonly List<RestaurantTab> ActiveRestaurantTabs = new(4);
        private static readonly List<UISelector> ActiveSelectors = new(8);

        private static void RegisterUnique<T>(List<T> list, T item) where T : UnityEngine.Object
        {
            if (item == null) return;
            int id = item.GetInstanceID();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null) { list.RemoveAt(i); continue; }
                if (list[i].GetInstanceID() == id) return;
            }
            if (list.Count < 16) list.Add(item);
        }

        public static bool IsAnySelectorActive()
        {
            for (int i = ActiveSelectors.Count - 1; i >= 0; i--)
            {
                var s = ActiveSelectors[i];
                if (s == null) { ActiveSelectors.RemoveAt(i); continue; }
                if (s.gameObject.activeInHierarchy && s.IsActive)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Called once per frame from KBMRuntimeHost.Update().
        /// Handles tracked PopupSelectors, SimplePopupSelectors, NumberSelectors, UIListTabs, and RestaurantTabs.
        /// </summary>
        public static void UpdateFrame()
        {
            try
            {
                if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                    return;

                bool clicked = MouseUIController.IsLeftClickPressed();
                bool debug = HitboxUtility.IsDebugOverlayActive;
                MouseUIController.UpdateMouseMovementCache();
                bool moved = MouseUIController.MouseMovedThisFrame;
                Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                // 1) Active UISelector popups (PopupSelector, SimplePopupSelector, NumberSelector)
                bool anySelectorOpen = false;
                for (int i = ActiveSelectors.Count - 1; i >= 0; i--)
                {
                    var sel = ActiveSelectors[i];
                    if (sel == null) { ActiveSelectors.RemoveAt(i); continue; }
                    if (!sel.gameObject.activeInHierarchy || !sel.IsActive || sel.IsPlaying) continue;
                    if (!HitboxUtility.IsCanvasGroupVisible(sel.transform)) continue;

                    anySelectorOpen = true;
                    CursorManager.MarkUIActiveThisFrame();

                    var pop = sel.TryCast<PopupSelector>();
                    if (pop != null)
                    {
                        HandlePopupSelector(pop, mousePos, moved, clicked, debug);
                        continue;
                    }

                    var spop = sel.TryCast<SimplePopupSelector>();
                    if (spop != null)
                    {
                        HandleSimplePopupSelector(spop, mousePos, moved, clicked, debug);
                        continue;
                    }

                    var num = sel.TryCast<NumberSelector>();
                    if (num != null)
                    {
                        HandleNumberSelector(num, mousePos, clicked, debug);
                    }
                }

                // 2) Universal clickable tabs (UIListTabs & RestaurantTab) — only when no modal dialog/popup is blocking
                if (!anySelectorOpen && (clicked || debug) && !MouseUIController.HasDialogSafe())
                {
                    HandleActiveListTabs(mousePos, clicked, debug);
                    HandleActiveRestaurantTabs(mousePos, clicked, debug);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogErrorThrottled("FullMenuMouse.UpdateFrame", ex);
            }
        }

        // =========================================================================
        // 1. UNIVERSAL CLICKABLE KEY-HELP BAR (KeyHelpMenu -> every KeyHelpUnit!)
        //    Makes [G] Sort, [T] Switch View, [R] Auto-Equip, [T] Toggle Map Icons,
        //    [SPC] Confirm, [ESC] Back, [Q]/[E], etc. directly clickable everywhere!
        // =========================================================================
        [HarmonyPatch(typeof(KeyHelpMenu), "Update")]
        private static class Patch_KeyHelpMenu_Update
        {
            [HarmonyPrefix]
            private static void Prefix(KeyHelpMenu __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.gameObject.activeInHierarchy)
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!clicked && !debug) return;

                    var items = __instance._keyHelpItems;
                    if (items == null || items.Count == 0) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    int hitIdx = HitboxUtility.FindBestHit(
                        items.Count,
                        i =>
                        {
                            var it = items[i];
                            var u = it?._keyHelpUnit;
                            if (u == null || !u.gameObject.activeInHierarchy) return null;
                            if (ResolveKeyHelpActionMode(u) == InputActionMode.Ignore) return null;
                            return u;
                        },
                        mousePos,
                        -1,
                        out _,
                        out _,
                        debugTag: "KeyHelp");

                    if (hitIdx >= 0 && clicked)
                    {
                        var unit = items[hitIdx]?._keyHelpUnit;
                        var mode = ResolveKeyHelpActionMode(unit);
                        if (mode != InputActionMode.Ignore)
                        {
                            InputPatches.RequestSyntheticAction(mode);
                            if (mode == InputActionMode.UIDecide || mode == InputActionMode.SystemUIDecide)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.KeyHelpMenu", ex);
                }
            }
        }

        private static InputActionMode ResolveKeyHelpActionMode(KeyHelpUnit unit)
        {
            if (unit == null) return InputActionMode.Ignore;
            if (unit._inputActionMode != InputActionMode.Ignore)
                return unit._inputActionMode;

            var iconData = unit._iconData;
            if (iconData == null) return InputActionMode.Ignore;

            return iconData.InputButtonType switch
            {
                InputButtonType.A or InputButtonType.Sys_A => InputActionMode.UIDecide,
                InputButtonType.B or InputButtonType.Sys_B => InputActionMode.UICancel,
                InputButtonType.X => InputActionMode.UIAutoEquip,
                InputButtonType.Y => InputActionMode.UIStatusChange,
                InputButtonType.LB => InputActionMode.UISelectL,
                InputButtonType.RB => InputActionMode.UISelectR,
                InputButtonType.LT => InputActionMode.UISelectL2,
                InputButtonType.RT => InputActionMode.UISelectR2,
                InputButtonType.LS => InputActionMode.UISelectL3,
                InputButtonType.RS => InputActionMode.UISelectR3,
                InputButtonType.Menu => InputActionMode.UIOption,
                _ => InputActionMode.Ignore
            };
        }

        // =========================================================================
        // 2. UNIVERSAL TABS (UIListTabs & RestaurantTab)
        // =========================================================================
        [HarmonyPatch(typeof(UIListTabs), nameof(UIListTabs.Initialize))]
        private static class Patch_UIListTabs_Initialize
        {
            [HarmonyPostfix]
            private static void Postfix(UIListTabs __instance) => RegisterUnique(ActiveListTabs, __instance);
        }

        [HarmonyPatch(typeof(UIListTabs), nameof(UIListTabs.ChangeTab))]
        private static class Patch_UIListTabs_ChangeTab
        {
            [HarmonyPostfix]
            private static void Postfix(UIListTabs __instance) => RegisterUnique(ActiveListTabs, __instance);
        }

        [HarmonyPatch(typeof(RestaurantTab), "UpdateActiveTab")]
        private static class Patch_RestaurantTab_UpdateActiveTab
        {
            [HarmonyPostfix]
            private static void Postfix(RestaurantTab __instance) => RegisterUnique(ActiveRestaurantTabs, __instance);
        }

        private static void HandleActiveListTabs(Vector2 mousePos, bool clicked, bool debug)
        {
            for (int t = ActiveListTabs.Count - 1; t >= 0; t--)
            {
                var tabStrip = ActiveListTabs[t];
                if (tabStrip == null) { ActiveListTabs.RemoveAt(t); continue; }
                if (!tabStrip.gameObject.activeInHierarchy || !HitboxUtility.IsCanvasGroupVisible(tabStrip.transform))
                    continue;

                var tabs = tabStrip.Tabs;
                if (tabs == null || tabs.Length <= 1) continue;

                // Collect active visible tabs in order
                var activeTabs = new List<UIListTab>(tabs.Length);
                int curPos = -1;
                for (int i = 0; i < tabs.Length; i++)
                {
                    var tb = tabs[i];
                    if (tb == null || !tb.gameObject.activeInHierarchy) continue;
                    if (tb.TabType == tabStrip.CurrentTab)
                        curPos = activeTabs.Count;
                    activeTabs.Add(tb);
                }

                if (activeTabs.Count <= 1 || curPos < 0) continue;

                int hitPos = HitboxUtility.FindBestHit(
                    activeTabs.Count,
                    i => activeTabs[i],
                    mousePos,
                    curPos,
                    out _,
                    out _,
                    debugTag: "Tab");

                if (hitPos >= 0 && clicked && hitPos != curPos)
                {
                    int n = activeTabs.Count;
                    int rightSteps = (hitPos - curPos + n) % n;
                    int leftSteps = (curPos - hitPos + n) % n;
                    if (rightSteps <= leftSteps)
                        InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectR, rightSteps);
                    else
                        InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectL, leftSteps);
                    return;
                }
            }
        }

        private static void HandleActiveRestaurantTabs(Vector2 mousePos, bool clicked, bool debug)
        {
            for (int t = ActiveRestaurantTabs.Count - 1; t >= 0; t--)
            {
                var rt = ActiveRestaurantTabs[t];
                if (rt == null) { ActiveRestaurantTabs.RemoveAt(t); continue; }
                if (!rt.gameObject.activeInHierarchy || !HitboxUtility.IsCanvasGroupVisible(rt.transform))
                    continue;

                var tabs = rt._tabs;
                if (tabs == null || tabs.Count <= 1) continue;

                int curIdx = rt.TabIndex;
                int hitIdx = HitboxUtility.FindBestHit(
                    tabs.Count,
                    i =>
                    {
                        var tb = tabs[i];
                        if (tb == null || !tb.Enable) return null;
                        if (tb._text != null && tb._text.gameObject.activeInHierarchy)
                            return tb._text.transform.parent != null ? (Component)tb._text.transform.parent : tb._text;
                        return null;
                    },
                    mousePos,
                    curIdx,
                    out _,
                    out _,
                    debugTag: "RTab");

                if (hitIdx >= 0 && clicked && hitIdx != curIdx)
                {
                    int n = tabs.Count;
                    int rightSteps = (hitIdx - curIdx + n) % n;
                    int leftSteps = (curIdx - hitIdx + n) % n;
                    if (rightSteps <= leftSteps)
                        InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectR, rightSteps);
                    else
                        InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectL, leftSteps);
                    return;
                }
            }
        }

        // =========================================================================
        // 3. POPUPS & QUANTITY SELECTORS (UISelector: PopupSelector, SimplePopupSelector, NumberSelector)
        // =========================================================================
        [HarmonyPatch(typeof(UISelector), nameof(UISelector.Open))]
        private static class Patch_UISelector_Open
        {
            [HarmonyPostfix]
            private static void Postfix(UISelector __instance) => RegisterUnique(ActiveSelectors, __instance);
        }

        private static void HandlePopupSelector(PopupSelector pop, Vector2 mousePos, bool moved, bool clicked, bool debug)
        {
            if (!moved && !clicked && !debug) return;

            var candidates = new List<(Component comp, PopupSelector.Select sel)>(3);
            if (pop._leftParam != null && pop._leftText != null && pop._leftText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._leftText), PopupSelector.Select.Left));
            if (pop._rightParam != null && pop._rightText != null && pop._rightText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._rightText), PopupSelector.Select.Right));
            if (pop._centerParam != null && pop._centerText != null && pop._centerText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._centerText), PopupSelector.Select.Center));

            if (candidates.Count == 0) return;

            int curIdx = candidates.FindIndex(c => c.sel == pop._select);
            int hitIdx = HitboxUtility.FindBestHit(
                candidates.Count,
                i => candidates[i].comp,
                mousePos,
                curIdx,
                out _,
                out _,
                debugTag: "Pop");

            if (hitIdx >= 0 && (moved || clicked))
            {
                var targetSel = candidates[hitIdx].sel;
                if (pop._select != targetSel)
                {
                    pop.SetButton(targetSel);
                    InputManager.PlayInputSE("system", "SE_sys_0002");
                }
                if (clicked)
                    MouseUIController.AllowMouseConfirmThisFrame();
            }
        }

        private static void HandleSimplePopupSelector(SimplePopupSelector pop, Vector2 mousePos, bool moved, bool clicked, bool debug)
        {
            if (!moved && !clicked && !debug) return;

            var candidates = new List<(Component comp, SimplePopupSelector.Select sel)>(3);
            if (pop._leftParam != null && pop._leftText != null && pop._leftText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._leftText), SimplePopupSelector.Select.Left));
            if (pop._rightParam != null && pop._rightText != null && pop._rightText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._rightText), SimplePopupSelector.Select.Right));
            if (pop._centerParam != null && pop._centerText != null && pop._centerText.gameObject.activeInHierarchy)
                candidates.Add((ResolveTextButtonTarget(pop._centerText), SimplePopupSelector.Select.Center));

            if (candidates.Count == 0) return;

            int curIdx = candidates.FindIndex(c => c.sel == pop._select);
            int hitIdx = HitboxUtility.FindBestHit(
                candidates.Count,
                i => candidates[i].comp,
                mousePos,
                curIdx,
                out _,
                out _,
                debugTag: "SPop");

            if (hitIdx >= 0 && (moved || clicked))
            {
                var targetSel = candidates[hitIdx].sel;
                if (pop._select != targetSel)
                {
                    pop.SetButton(targetSel);
                    InputManager.PlayInputSE("system", "SE_sys_0002");
                }
                if (clicked)
                    MouseUIController.AllowMouseConfirmThisFrame();
            }
        }

        private static void HandleNumberSelector(NumberSelector num, Vector2 mousePos, bool clicked, bool debug)
        {
            if (!clicked && !debug) return;

            Component target = num._pivot != null ? (Component)num._pivot : num;
            if (HitboxUtility.TryGetVisualScreenRect(target, out Rect r, out _))
            {
                bool hit = r.Contains(mousePos);
                if (debug) HitboxUtility.RecordDebugBox(r, hit, true, "NumSel");
                if (clicked && hit)
                {
                    // Left 22% decrements, Right 22% increments, Center 56% confirms quantity!
                    float normX = (mousePos.x - r.xMin) / Mathf.Max(1f, r.width);
                    if (normX < 0.22f)
                        InputPatches.RequestSyntheticLeftMove(InputCrossStatus.MoveDir.Left);
                    else if (normX > 0.78f)
                        InputPatches.RequestSyntheticLeftMove(InputCrossStatus.MoveDir.Right);
                    else
                        MouseUIController.AllowMouseConfirmThisFrame();
                }
            }
        }

        private static Component ResolveTextButtonTarget(TMPro.TMP_Text txt)
        {
            if (txt == null) return null;
            var p = txt.transform.parent;
            if (p != null && p.TryCast<RectTransform>() != null)
            {
                if (HitboxUtility.TryGetRectTransformScreenRect(p.TryCast<RectTransform>(), MouseUIController.ResolveCanvasCamera(p), out Rect pr))
                {
                    if (pr.width > 30f && pr.width < Screen.width * 0.35f && pr.height > 18f && pr.height < 120f)
                        return p;
                }
            }
            return txt;
        }

        // =========================================================================
        // 4. SELECT LIST WINDOW (Generic non-ScrollList selection menus)
        // =========================================================================
        [HarmonyPatch(typeof(SelectListWindow), "Update")]
        private static class Patch_SelectListWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(SelectListWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.Interactable || __instance._lockInput || MouseUIController.HasDialogSafe())
                        return;

                    if (!HitboxUtility.IsCanvasGroupVisible(__instance.transform))
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    var list = __instance._list;
                    if (list == null || list.Count == 0) return;

                    int count = __instance._max > 0 ? Math.Min(__instance._max, list.Count) : list.Count;
                    int current = __instance.SelectedIndex;
                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    int hitIdx = HitboxUtility.FindBestHit(
                        count,
                        i =>
                        {
                            var it = list[i];
                            return (it != null && it.gameObject.activeInHierarchy) ? it : null;
                        },
                        mousePos,
                        current,
                        out _,
                        out _,
                        debugTag: "SelWin");

                    if (hitIdx >= 0 && (moved || clicked))
                    {
                        if (hitIdx != current)
                        {
                            __instance.ForceChangeIndex(hitIdx);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }
                        if (clicked)
                            MouseUIController.AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.SelectListWindow", ex);
                }
            }
        }

        // =========================================================================
        // 5. PARTY FORMATION WINDOW (Grupo — 6-slot Front/Rear/Support/Accompany)
        // =========================================================================
        [HarmonyPatch(typeof(PartyFormationWindow), "Update")]
        private static class Patch_PartyFormationWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(PartyFormationWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    var sub = __instance._subState;
                    if (sub != PartyFormationWindow.SubState.SelectBefore && sub != PartyFormationWindow.SubState.SelectAfter)
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    var sets = __instance._activeCharaSetList;
                    if (sets == null || sets.Count == 0) return;

                    bool isMain = sub == PartyFormationWindow.SubState.SelectBefore;
                    int current = isMain ? __instance._selectBeforeIndex : __instance._selectAfterIndex;
                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    int hitIdx = HitboxUtility.FindBestHit(
                        sets.Count,
                        i =>
                        {
                            var cs = sets[i];
                            if (cs == null || !cs.Selectable || cs.Chara == null || !cs.Chara.gameObject.activeInHierarchy)
                                return null;
                            return cs.Chara;
                        },
                        mousePos,
                        current,
                        out _,
                        out _,
                        debugTag: "Form");

                    if (hitIdx >= 0 && (moved || clicked))
                    {
                        if (hitIdx != current)
                        {
                            __instance.MoveCursor(hitIdx, isMain);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }
                        if (clicked)
                            MouseUIController.AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.PartyFormation", ex);
                }
            }
        }

        // =========================================================================
        // 6. EQUIPMENT WINDOW (Equipo — Character Cards + Equipped Slot List)
        // =========================================================================
        [HarmonyPatch(typeof(EquipmentWindow), "Update")]
        private static class Patch_EquipmentWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(EquipmentWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || __instance.IsPlaying || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    var sub = __instance._subState;

                    if (sub == EquipmentWindow.SubState.CharaSelect)
                    {
                        var charas = __instance._charaStatusList;
                        if (charas == null || charas.Count == 0) return;
                        int current = __instance._charaSelectIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            charas.Count,
                            i => (charas[i] != null && charas[i].gameObject.activeInHierarchy) ? charas[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "EqCh");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.MoveCursor(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                    else if (sub == EquipmentWindow.SubState.EquippedSelect)
                    {
                        var slots = __instance._equipedItemList;
                        if (slots == null || slots.Count == 0) return;
                        int current = __instance._equippedSelectIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            slots.Count,
                            i => (slots[i] != null && slots[i].gameObject.activeInHierarchy) ? slots[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "EqSlot");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.MoveCursorEquippeditem(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.Equipment", ex);
                }
            }
        }

        // =========================================================================
        // 7. INVENTORY TARGET SELECTION (Objeto — Select Party Member to Heal/Buff)
        // =========================================================================
        [HarmonyPatch(typeof(InventoryItemScrollList), "Update")]
        private static class Patch_InventoryItemScrollList_Update
        {
            [HarmonyPrefix]
            private static void Prefix(InventoryItemScrollList __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || !__instance.IsTargeting || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    var root = __instance._uiCharaStatusRoot;
                    var charas = root?._charaStatusList;
                    if (charas == null || charas.Count == 0) return;

                    int current = __instance._charaStatusIndex;
                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    int hitIdx = HitboxUtility.FindBestHit(
                        charas.Count,
                        i => (charas[i] != null && charas[i].gameObject.activeInHierarchy) ? charas[i] : null,
                        mousePos,
                        current,
                        out _,
                        out _,
                        debugTag: "InvTgt");

                    if (hitIdx >= 0 && (moved || clicked))
                    {
                        if (hitIdx != current)
                        {
                            __instance.SetTargetIndex(hitIdx);
                            InputManager.PlayInputSE("system", "SE_sys_0002");
                        }
                        if (clicked)
                            MouseUIController.AllowMouseConfirmThisFrame();
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.InventoryTarget", ex);
                }
            }
        }

        // =========================================================================
        // 8. USE MAGIC (Magia — Caster Portrait Strip + Arrows + Target Hero Cards)
        // =========================================================================
        [HarmonyPatch(typeof(UseMagic), "Update")]
        private static class Patch_UseMagic_Update
        {
            [HarmonyPrefix]
            private static void Prefix(UseMagic __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    var sub = __instance._subState;

                    if (sub == UseMagic.SubState.SelecSkill && (clicked || debug))
                    {
                        HandleCharaStripClick(__instance._activeIconList, __instance._index, __instance._charaChangerArrowL, __instance._charaChangerArrowR, mousePos, clicked, debug, "MagCh");
                    }
                    else if (sub == UseMagic.SubState.SelectTarget)
                    {
                        var charas = __instance._uiCharaStatusRoot?._charaStatusList;
                        if (charas == null || charas.Count == 0) return;
                        int current = __instance._targetIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            charas.Count,
                            i => (charas[i] != null && charas[i].gameObject.activeInHierarchy) ? charas[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "MagTgt");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance._targetIndex = hitIdx;
                                __instance._partyTargetSelectionSkill?.SetIndex(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.UseMagic", ex);
                }
            }
        }

        // =========================================================================
        // 9. CHARACTER STATUS WINDOW (Estado — Rune Slots + View Mode / Hero Switch)
        // =========================================================================
        [HarmonyPatch(typeof(CharaStatusWindow), "Update")]
        private static class Patch_CharaStatusWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(CharaStatusWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || __instance.IsPlaying || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    if (__instance._viewMode == CharaStatusWindow.ViewMode.Rune)
                    {
                        var slots = __instance._equipedItemList;
                        if (slots != null && slots.Count > 0)
                        {
                            int current = __instance._equippedSelectIndex;
                            int hitIdx = HitboxUtility.FindBestHit(
                                slots.Count,
                                i => (slots[i] != null && slots[i].gameObject.activeInHierarchy) ? slots[i] : null,
                                mousePos,
                                current,
                                out _,
                                out _,
                                debugTag: "StRune");

                            if (hitIdx >= 0 && (moved || clicked))
                            {
                                if (hitIdx != current)
                                {
                                    __instance.MoveCursorEquippeditem(hitIdx);
                                    InputManager.PlayInputSE("system", "SE_sys_0002");
                                }
                                if (clicked)
                                    MouseUIController.AllowMouseConfirmThisFrame();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.CharaStatus", ex);
                }
            }
        }

        // =========================================================================
        // 10. TACTICS / AUTO-AI (Táctica — Hero Portraits + Major Policies + Edit Strips)
        // =========================================================================
        [HarmonyPatch(typeof(MenuAutoAi), "Update")]
        private static class Patch_MenuAutoAi_Update
        {
            [HarmonyPrefix]
            private static void Prefix(MenuAutoAi __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    var sub = __instance._subState;

                    // Clickable hero portrait strip (switches character via Left/Right steps)
                    if (sub == MenuAutoAi.SubState.SelectMajorItem && (clicked || debug))
                    {
                        if (HandleCharaStripClick(__instance._charaIconList, __instance._charaIndex, null, null, mousePos, clicked, debug, "AiCh", useLeftRightMove: true))
                            return;
                    }

                    if (sub == MenuAutoAi.SubState.SelectMajorItem)
                    {
                        var list = __instance._majorSelectList;
                        if (list == null || list.Count == 0) return;
                        int current = __instance._majorIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            list.Count,
                            i =>
                            {
                                var p = list[i];
                                return (p != null && p._item != null && p._item.gameObject.activeInHierarchy) ? p._item : null;
                            },
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "AiMaj");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance._majorIndex = hitIdx;
                                __instance.RefleshMajorIndex();
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                    else if (sub == MenuAutoAi.SubState.StripEdit)
                    {
                        var editList = __instance._editSelectList;
                        if (editList == null || editList.Count == 0) return;
                        int current = __instance._editIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            editList.Count,
                            i =>
                            {
                                var p = editList[i];
                                return (p != null && p._item != null && p._item.gameObject.activeInHierarchy) ? p._item : null;
                            },
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "AiEd");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.UpdateEditCursor(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.MenuAutoAi", ex);
                }
            }
        }

        // =========================================================================
        // 11. RUNE SHOP EQUIPMENT (UIRuneShopEquipment — Chara Cards + Rune Slots)
        // =========================================================================
        [HarmonyPatch(typeof(UIRuneShopEquipment), "Update")]
        private static class Patch_UIRuneShopEquipment_Update
        {
            [HarmonyPrefix]
            private static void Prefix(UIRuneShopEquipment __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    var sub = __instance._subState;

                    if (sub == UIRuneShopEquipment.SubState.CharaSelect)
                    {
                        var charas = __instance._charaStatusList;
                        if (charas == null || charas.Count == 0) return;
                        int current = __instance._charaSelectIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            charas.Count,
                            i => (charas[i] != null && charas[i].gameObject.activeInHierarchy) ? charas[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "RnCh");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.MoveCursor(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                    else if (sub == UIRuneShopEquipment.SubState.EquippedSelect)
                    {
                        var slots = __instance._equipedItemList;
                        if (slots == null || slots.Count == 0) return;
                        int current = __instance._equippedSelectIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            slots.Count,
                            i => (slots[i] != null && slots[i].gameObject.activeInHierarchy) ? slots[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "RnSlot");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.MoveCursorEquippeditem(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.RuneShopEquip", ex);
                }
            }
        }

        // =========================================================================
        // 12. BLACKSMITH (BlackSmithWindow — Hero Strip & Arrows)
        // =========================================================================
        [HarmonyPatch(typeof(BlackSmithWindow), "Update")]
        private static class Patch_BlackSmithWindow_Update
        {
            [HarmonyPrefix]
            private static void Prefix(BlackSmithWindow __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    CursorManager.MarkUIActiveThisFrame();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();
                    HandleCharaStripClick(__instance._charaIconList, __instance._index, __instance._charaChangerArrowL, __instance._charaChangerArrowR, mousePos, clicked, debug, "SmCh");
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.BlackSmith", ex);
                }
            }
        }

        // =========================================================================
        // 13. HQ / INN PARTY ORGANIZATION (PartyOrganization — Active Slots + Roster Grid)
        // =========================================================================
        [HarmonyPatch(typeof(PartyOrganization), "Update")]
        private static class Patch_PartyOrganization_Update
        {
            [HarmonyPrefix]
            private static void Prefix(PartyOrganization __instance)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value || SettingsRebindUI.IsOpen)
                        return;

                    if (__instance == null || !__instance.IsOpen || MouseUIController.HasDialogSafe())
                        return;

                    var sub = __instance._subState;
                    if (sub != PartyOrganization.SubState.PartySelect && sub != PartyOrganization.SubState.UnitListSelect)
                        return;

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    bool debug = HitboxUtility.IsDebugOverlayActive;
                    if (!moved && !clicked && !debug) return;

                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    if (sub == PartyOrganization.SubState.PartySelect)
                    {
                        var partyIcons = __instance._partyIconList;
                        if (partyIcons == null || partyIcons.Count == 0) return;
                        int current = __instance._cursorBeforeIndex;

                        int hitIdx = HitboxUtility.FindBestHit(
                            partyIcons.Count,
                            i => (partyIcons[i] != null && partyIcons[i].gameObject.activeInHierarchy) ? partyIcons[i] : null,
                            mousePos,
                            current,
                            out _,
                            out _,
                            debugTag: "OrgP");

                        if (hitIdx >= 0 && (moved || clicked))
                        {
                            if (hitIdx != current)
                            {
                                __instance.MoveCursorBefore(hitIdx);
                                InputManager.PlayInputSE("system", "SE_sys_0002");
                            }
                            if (clicked)
                                MouseUIController.AllowMouseConfirmThisFrame();
                        }
                    }
                    else if (sub == PartyOrganization.SubState.UnitListSelect)
                    {
                        // Check Party slots first
                        var partyIcons = __instance._partyIconList;
                        if (partyIcons != null && partyIcons.Count > 0)
                        {
                            int curParty = __instance._selectPlace == PartyOrganization.SelectPlace.Party ? __instance.CursorAfterIndex : -1;
                            int hitP = HitboxUtility.FindBestHit(
                                partyIcons.Count,
                                i => (partyIcons[i] != null && partyIcons[i].gameObject.activeInHierarchy) ? partyIcons[i] : null,
                                mousePos,
                                curParty,
                                out _,
                                out _,
                                debugTag: "OrgP2");

                            if (hitP >= 0 && (moved || clicked))
                            {
                                if (__instance._selectPlace != PartyOrganization.SelectPlace.Party)
                                    __instance.ChangeSelectPlace(PartyOrganization.SelectPlace.Party);
                                if (hitP != __instance.CursorAfterIndex)
                                {
                                    __instance.MoveCursorAfter(hitP);
                                    InputManager.PlayInputSE("system", "SE_sys_0002");
                                }
                                if (clicked)
                                    MouseUIController.AllowMouseConfirmThisFrame();
                                return;
                            }
                        }

                        // Check Candidate roster grid icons
                        var units = __instance._unitActiveIconList;
                        var scrollViewport = __instance._candidateScrollList?.ScrollRect?.viewport;
                        if (units != null && units.Count > 0)
                        {
                            int curUnit = __instance._selectPlace == PartyOrganization.SelectPlace.UnitList ? __instance.CursorAfterIndex : -1;
                            int hitU = HitboxUtility.FindBestHit(
                                units.Count,
                                i => (units[i] != null && units[i].gameObject.activeInHierarchy) ? units[i] : null,
                                mousePos,
                                curUnit,
                                out _,
                                out _,
                                explicitClipViewport: scrollViewport,
                                debugTag: "OrgU");

                            if (hitU >= 0 && (moved || clicked))
                            {
                                if (__instance._selectPlace != PartyOrganization.SelectPlace.UnitList)
                                    __instance.ChangeSelectPlace(PartyOrganization.SelectPlace.UnitList);
                                if (hitU != __instance.CursorAfterIndex)
                                {
                                    __instance.MoveCursorAfter(hitU);
                                    InputManager.PlayInputSE("system", "SE_sys_0002");
                                }
                                if (clicked)
                                    MouseUIController.AllowMouseConfirmThisFrame();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("FullMenu.PartyOrg", ex);
                }
            }
        }

        // Shared helper for clickable character portrait strips (UseMagic, BlackSmithWindow, MenuAutoAi)
        private static bool HandleCharaStripClick(
            Il2CppSystem.Collections.Generic.List<PartyOrganizationCharaIcon> icons,
            int currentIdx,
            GameObject arrowL,
            GameObject arrowR,
            Vector2 mousePos,
            bool clicked,
            bool debug,
            string tag,
            bool useLeftRightMove = false)
        {
            if (arrowL != null && arrowL.activeInHierarchy && HitboxUtility.TryGetVisualScreenRect(arrowL.transform, out Rect lRect, out _))
            {
                bool hit = lRect.Contains(mousePos);
                if (debug) HitboxUtility.RecordDebugBox(lRect, hit, false, tag + "L");
                if (clicked && hit)
                {
                    if (useLeftRightMove) InputPatches.RequestSyntheticLeftMove(InputCrossStatus.MoveDir.Left);
                    else InputPatches.RequestSyntheticAction(InputActionMode.UISelectL);
                    return true;
                }
            }

            if (arrowR != null && arrowR.activeInHierarchy && HitboxUtility.TryGetVisualScreenRect(arrowR.transform, out Rect rRect, out _))
            {
                bool hit = rRect.Contains(mousePos);
                if (debug) HitboxUtility.RecordDebugBox(rRect, hit, false, tag + "R");
                if (clicked && hit)
                {
                    if (useLeftRightMove) InputPatches.RequestSyntheticLeftMove(InputCrossStatus.MoveDir.Right);
                    else InputPatches.RequestSyntheticAction(InputActionMode.UISelectR);
                    return true;
                }
            }

            if (icons != null && icons.Count > 1)
            {
                var active = new List<PartyOrganizationCharaIcon>(icons.Count);
                for (int i = 0; i < icons.Count; i++)
                {
                    if (icons[i] != null && icons[i].gameObject.activeInHierarchy)
                        active.Add(icons[i]);
                }
                if (active.Count <= 1) return false;

                int hitIdx = HitboxUtility.FindBestHit(
                    active.Count,
                    i => active[i],
                    mousePos,
                    currentIdx,
                    out _,
                    out _,
                    debugTag: tag);

                if (hitIdx >= 0 && clicked && hitIdx != currentIdx)
                {
                    int n = active.Count;
                    int rightSteps = (hitIdx - currentIdx + n) % n;
                    int leftSteps = (currentIdx - hitIdx + n) % n;
                    if (useLeftRightMove)
                    {
                        InputPatches.RequestSyntheticLeftMove(rightSteps <= leftSteps
                            ? InputCrossStatus.MoveDir.Right
                            : InputCrossStatus.MoveDir.Left);
                    }
                    else
                    {
                        if (rightSteps <= leftSteps)
                            InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectR, rightSteps);
                        else
                            InputPatches.QueueSyntheticActionSteps(InputActionMode.UISelectL, leftSteps);
                    }
                    return true;
                }
            }
            return false;
        }
    }
}
