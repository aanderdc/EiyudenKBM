using System;
using Battle;
using Battle.Command;
using Battle.UI;
using HarmonyLib;
using MasterData;
using UnityEngine;

namespace EiyudenKBM
{
    /// <summary>
    /// Full Turn-Based Battle Mouse + Number Shortcuts (1-6):
    /// - Tracks the active UICommandSelect instance via OnEnable/OnDisable (non-generic, 100% IL2CPP-safe).
    /// - Hooks Battle.UI.InputUtility.Poll() to translate mouse hover/click and 1-6 shortcuts into native
    ///   Battle.UI.InputPollResult objects, preserving 100% of game animations, SE, and target markers.
    /// - Precision best-fit hitboxes across Main Commands, Unit Commands/Skills/Items/Combos, Confirmations,
    ///   AND direct Enemy/Ally Target List hover & click selection!
    /// - Hover is strictly gated on mouse movement so keyboard/gamepad navigation never snaps back to a parked cursor.
    /// </summary>
    internal static class BattlePatches
    {
        private static UICommandSelect _activeCommandSelect;
        private static int _queuedSubmitFrame = -1;

        // Smooth step-tracking for UITargetSelectPresenter (handles skipped/dead targets safely with zero infinite loops)
        private static int _desiredTargetIndex = -1;
        private static bool _desiredTargetSubmit;
        private static int _lastObservedTargetIndex = -1;
        private static int _targetStepAttempts;
        private static int _lastHandlerInstanceId;

        [HarmonyPatch(typeof(UICommandSelect), "OnEnable")]
        private static class Patch_UICommandSelect_OnEnable
        {
            [HarmonyPostfix]
            private static void Postfix(UICommandSelect __instance)
            {
                _activeCommandSelect = __instance;
                ResetTargetTracking();
            }
        }

        [HarmonyPatch(typeof(UICommandSelect), "OnDisable")]
        private static class Patch_UICommandSelect_OnDisable
        {
            [HarmonyPostfix]
            private static void Postfix(UICommandSelect __instance)
            {
                if (_activeCommandSelect == __instance)
                {
                    _activeCommandSelect = null;
                    ResetTargetTracking();
                }
            }
        }

        private static void ResetTargetTracking()
        {
            _desiredTargetIndex = -1;
            _desiredTargetSubmit = false;
            _lastObservedTargetIndex = -1;
            _targetStepAttempts = 0;
        }

        [HarmonyPatch(typeof(InputUtility), nameof(InputUtility.Poll))]
        private static class Patch_BattleInputUtility_Poll
        {
            [HarmonyPrefix]
            private static bool Prefix(ref InputPollResult __result)
            {
                try
                {
                    if (Plugin.Settings == null || !Plugin.Settings.Enabled.Value)
                        return true;

                    if (SettingsRebindUI.IsOpen || SettingsRebindUI.ClosedThisFrame)
                    {
                        __result = default;
                        return false;
                    }

                    CursorManager.MarkUIActiveThisFrame();
                    MouseUIController.UpdateMouseMovementCache();

                    if (_activeCommandSelect == null || !_activeCommandSelect.IsOpen || !_activeCommandSelect.Interactable)
                        return true;

                    // Queued submit after a click or number-key moved focus on the previous frame
                    if (_queuedSubmitFrame == Time.frameCount)
                    {
                        _queuedSubmitFrame = -1;
                        __result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                        return false;
                    }

                    var topHandler = _activeCommandSelect.TopHandler;
                    if (topHandler == null) return true;

                    // Detect handler transitions (e.g. Command -> Target Select) to clear stale target tracking
                    var topObj = topHandler.TryCast<UnityEngine.Object>();
                    int handlerId = topObj != null ? topObj.GetInstanceID() : 0;
                    if (handlerId != _lastHandlerInstanceId)
                    {
                        _lastHandlerInstanceId = handlerId;
                        ResetTargetTracking();
                    }

                    bool clicked = MouseUIController.IsLeftClickPressed();
                    bool moved = MouseUIController.MouseMovedThisFrame;
                    Vector2 mousePos = KeyBindingSystem.GetMousePosition();

                    // 1) Main Command Select (Fight / Auto / Escape / Support)
                    var mainCmd = topHandler.TryCast<UIMainCommandSelect>();
                    if (mainCmd != null)
                    {
                        if (TryHandleSelectableArray(mainCmd._items, mainCmd._indexSequencer.Current, mousePos, moved, clicked, out __result))
                            return false;
                        return true;
                    }

                    // 2) Unit Command Select / Skill / Linked (Hero Combo) / Item / Situation Panels (all inherit UICommandPanaelBase!)
                    var panel = topHandler.TryCast<UICommandPanaelBase>();
                    if (panel != null)
                    {
                        if (TryHandlePoolList(panel._items, panel._indexSequencer.Current, mousePos, moved, clicked, out __result))
                            return false;
                        return true;
                    }

                    // 3) Battle Confirm Window (Yes / No)
                    var confirmWin = topHandler.TryCast<UIConfirmWindow>();
                    if (confirmWin != null && confirmWin._items != null)
                    {
                        if (TryHandleConfirmItems(confirmWin._items, confirmWin._indexSequencer.Current, mousePos, moved, clicked, out __result))
                            return false;
                        return true;
                    }

                    // 4) Target Select Presenter (Enemies / Gimmicks / Allies)
                    var targetPresenter = topHandler.TryCast<UITargetSelectPresenter>();
                    if (targetPresenter != null)
                    {
                        if (TryHandleTargetSelect(targetPresenter, _activeCommandSelect._operation, mousePos, moved, clicked, out __result))
                            return false;
                        return true;
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Plugin.LogErrorThrottled("BattlePatches.Poll", ex);
                    return true;
                }
            }
        }

        private static bool TryHandleSelectableArray(
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<SelectableItem> items,
            int currentIdx,
            Vector2 mousePos,
            bool moved,
            bool clicked,
            out InputPollResult result)
        {
            result = default;
            if (items == null || items.Length == 0) return false;

            // Number shortcuts 1-6
            if (Plugin.Settings.BattleNumberShortcuts.Value)
            {
                int num = DialogPatches.CheckNumberKeyPressed(Math.Min(items.Length, 6));
                if (num >= 0 && num < items.Length && items[num] != null && items[num].gameObject.activeInHierarchy)
                {
                    return ProduceMoveOrSubmit(currentIdx, num, submitAfterMove: true, out result);
                }
            }

            if (!moved && !clicked && !HitboxUtility.IsDebugOverlayActive)
                return false;

            int hitIdx = HitboxUtility.FindBestHit(
                items.Length,
                i =>
                {
                    var item = items[i];
                    if (item == null || !item.gameObject.activeInHierarchy) return null;
                    return item.Button != null ? (Component)item.Button : item;
                },
                mousePos,
                currentIdx,
                out _,
                out _,
                debugTag: "BMain");

            if (hitIdx >= 0 && (moved || clicked))
            {
                if (clicked)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: true, out result);

                if (hitIdx != currentIdx)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: false, out result);
            }

            return false;
        }

        private static bool TryHandlePoolList(
            IconSelectableItemPoolList pool,
            int currentIdx,
            Vector2 mousePos,
            bool moved,
            bool clicked,
            out InputPollResult result)
        {
            result = default;
            if (pool == null) return false;
            int count = pool.Count;
            if (count <= 0) return false;

            // Number shortcuts 1-6
            if (Plugin.Settings.BattleNumberShortcuts.Value)
            {
                int num = DialogPatches.CheckNumberKeyPressed(Math.Min(count, 6));
                if (num >= 0 && num < count)
                {
                    var item = pool[num];
                    if (item != null && item.gameObject.activeInHierarchy)
                        return ProduceMoveOrSubmit(currentIdx, num, submitAfterMove: true, out result);
                }
            }

            if (!moved && !clicked && !HitboxUtility.IsDebugOverlayActive)
                return false;

            int hitIdx = HitboxUtility.FindBestHit(
                count,
                i =>
                {
                    var item = pool[i];
                    if (item == null || !item.gameObject.activeInHierarchy) return null;
                    return item.Button != null ? (Component)item.Button : item;
                },
                mousePos,
                currentIdx,
                out _,
                out _,
                debugTag: "BCmd");

            if (hitIdx >= 0 && (moved || clicked))
            {
                if (clicked)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: true, out result);

                if (hitIdx != currentIdx)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: false, out result);
            }

            return false;
        }

        private static bool TryHandleConfirmItems(
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<UIConfirmWindow.ConfirmItem> items,
            int currentIdx,
            Vector2 mousePos,
            bool moved,
            bool clicked,
            out InputPollResult result)
        {
            result = default;
            if (items == null || items.Length == 0) return false;

            if (!moved && !clicked && !HitboxUtility.IsDebugOverlayActive)
                return false;

            int hitIdx = HitboxUtility.FindBestHit(
                items.Length,
                i =>
                {
                    var ci = items[i];
                    if (ci == null || ci.Item == null || !ci.Item.gameObject.activeInHierarchy) return null;
                    return ci.Item.Button != null ? (Component)ci.Item.Button : ci.Item;
                },
                mousePos,
                currentIdx,
                out _,
                out _,
                debugTag: "BCfm");

            if (hitIdx >= 0 && (moved || clicked))
            {
                if (clicked)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: true, out result);

                if (hitIdx != currentIdx)
                    return ProduceMoveOrSubmit(currentIdx, hitIdx, submitAfterMove: false, out result);
            }

            return false;
        }

        private static bool TryHandleTargetSelect(
            UITargetSelectPresenter presenter,
            ICommandSelectOperation operation,
            Vector2 mousePos,
            bool moved,
            bool clicked,
            out InputPollResult result)
        {
            result = default;

            // 1) Mouse wheel always cycles targets / areas / lines smoothly
            float scrollY = KeyBindingSystem.GetMouseScrollY();
            if (Plugin.Settings.MouseWheelScrollLists.Value && Mathf.Abs(scrollY) > 0.01f)
            {
                ResetTargetTracking();
                var order = scrollY > 0f ? InputMoveOrder.Previous : InputMoveOrder.Next;
                var move = new InputMoveResult(order, 1, false);
                result = new InputPollResult(InputPollResultType.Move, InputManager.GetUILeftMoveDelayedSE(), ref move);
                return true;
            }

            // 2) Direct Enemy / Ally UI item hover & click when selecting a single target
            if (operation != null && presenter._provisionalRangeType == ProvisionalRangeType.Single)
            {
                CommandTargetType targetType = presenter._targetSelectState.RootTargetType;
                int currentIdx = -1;
                int itemCount = 0;
                Func<int, Component> getItem = null;
                string tag = null;

                if (targetType == CommandTargetType.Target && presenter._targetList != null && operation.TargetProvisionalState != null)
                {
                    currentIdx = operation.TargetProvisionalState.SingleIndex;
                    var tList = presenter._targetList;
                    itemCount = tList.Count;
                    tag = "BEnemy";
                    getItem = i =>
                    {
                        var item = tList[i];
                        if (item == null || !item.gameObject.activeInHierarchy) return null;
                        if (item.Button != null && !item.Button.interactable) return null;
                        return item;
                    };
                }
                else if (targetType == CommandTargetType.Player && presenter._unitList != null && operation.PlayerProvisionalState != null)
                {
                    currentIdx = operation.PlayerProvisionalState.SingleIndex;
                    var uList = presenter._unitList;
                    itemCount = uList.Count;
                    tag = "BAlly";
                    getItem = i =>
                    {
                        var item = uList[i];
                        if (item == null || !item.gameObject.activeInHierarchy) return null;
                        if (item.Button != null && !item.Button.interactable) return null;
                        return item;
                    };
                }

                if (itemCount > 0 && getItem != null)
                {
                    bool shouldCheckMouse = moved || clicked || HitboxUtility.IsDebugOverlayActive;
                    int hitIdx = -1;
                    if (shouldCheckMouse)
                    {
                        hitIdx = HitboxUtility.FindBestHit(
                            itemCount,
                            getItem,
                            mousePos,
                            currentIdx,
                            out _,
                            out _,
                            debugTag: tag);
                    }

                    if (hitIdx >= 0 && (moved || clicked))
                    {
                        if (hitIdx == currentIdx)
                        {
                            ResetTargetTracking();
                            if (clicked)
                            {
                                result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                                return true;
                            }
                            return false;
                        }

                        _desiredTargetIndex = hitIdx;
                        _desiredTargetSubmit = clicked;
                        _lastObservedTargetIndex = currentIdx;
                        _targetStepAttempts = 0;
                    }
                    else if (clicked)
                    {
                        // User clicked on the 3D battlefield outside the list UI -> confirm current highlighted target
                        ResetTargetTracking();
                        result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                        return true;
                    }

                    // Advance 1 step per frame toward _desiredTargetIndex (guaranteed safe even if intermediate slots are dead/skipped)
                    if (_desiredTargetIndex >= 0)
                    {
                        if (currentIdx == _desiredTargetIndex)
                        {
                            bool submitNow = _desiredTargetSubmit;
                            ResetTargetTracking();
                            if (submitNow)
                            {
                                result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                                return true;
                            }
                            return false;
                        }

                        // Safety stop: if we tried stepping >= itemCount+1 times or wrapped past without landing on an unreachable index, stop cleanly
                        if (_targetStepAttempts > 0 && currentIdx == _lastObservedTargetIndex)
                        {
                            ResetTargetTracking();
                            return false;
                        }
                        if (_targetStepAttempts >= Math.Max(itemCount + 1, 8))
                        {
                            ResetTargetTracking();
                            return false;
                        }

                        _lastObservedTargetIndex = currentIdx;
                        _targetStepAttempts++;

                        int diff = _desiredTargetIndex - currentIdx;
                        var order = diff > 0 ? InputMoveOrder.Next : InputMoveOrder.Previous;
                        var move = new InputMoveResult(order, 1, false);
                        result = new InputPollResult(InputPollResultType.Move, InputManager.GetUILeftMoveDelayedSE(), ref move);
                        return true;
                    }

                    return false;
                }
            }

            // 3) Overall / Area / Line / Self targets: Left-click confirms cleanly
            if (clicked)
            {
                result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                return true;
            }

            return false;
        }

        private static bool ProduceMoveOrSubmit(int currentIdx, int targetIdx, bool submitAfterMove, out InputPollResult result)
        {
            int diff = targetIdx - currentIdx;
            if (diff == 0)
            {
                if (submitAfterMove)
                {
                    result = new InputPollResult(InputPollResultType.Submit, InputManager.GetUIDecideDelayedSE());
                    return true;
                }
                result = default;
                return false;
            }

            if (submitAfterMove)
                _queuedSubmitFrame = Time.frameCount + 1;

            var order = diff > 0 ? InputMoveOrder.Next : InputMoveOrder.Previous;
            var move = new InputMoveResult(order, Math.Abs(diff), false);
            result = new InputPollResult(InputPollResultType.Move, InputManager.GetUILeftMoveDelayedSE(), ref move);
            return true;
        }
    }
}
