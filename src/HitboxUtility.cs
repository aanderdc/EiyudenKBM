using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EiyudenKBM
{
    /// <summary>
    /// Precision screen-space UI hitbox calculator for Eiyuden Chronicle's uGUI panels:
    /// - Computes accurate visual bounding boxes from root RectTransform + bounded active child Image/TMP_Text graphics
    ///   (avoiding zero-size pivot roots AND ignoring oversized backdrops / UIParticle glows).
    /// - Validates ancestor CanvasGroup visibility (alpha > 0.05, respecting ignoreParentGroups) so faded/hidden panels
    ///   never intercept mouse hover or clicks.
    /// - Clips hitboxes against explicit ScrollRect viewports and all active ancestor RectMask2D / Mask rects so
    ///   scrolled-out items are never clickable outside their container.
    /// - Resolves overlapping slanted JRPG buttons via best-fit scoring (closest normalized center distance, then smallest area).
    /// - Optional visual hitbox debug overlay (Settings -> DebugShowHitboxes or Ctrl+F9) for pixel-level verification.
    /// </summary>
    internal static class HitboxUtility
    {
        // CRITICAL (IL2CPP): MUST be Il2CppStructArray<Vector3> (not managed Vector3[])!
        // Passing a managed Vector3[] to RectTransform.GetWorldCorners() triggers an implicit copy to a temporary
        // IL2CPP array, discarding the written corners and leaving the managed array all zeros.
        private static Il2CppStructArray<Vector3> _cornersCache;

        // Visual hitbox debug records (collected per frame ONLY when DebugShowHitboxes is enabled)
        private struct DebugBox
        {
            public Rect ScreenRect;
            public bool IsHit;
            public bool IsSelected;
            public string Label;
        }

        private static readonly List<DebugBox> DebugBoxes = new(64);
        private static int _debugFrame = -1;
        private static Texture2D _texWhite;
        private static GUIStyle _debugLabelStyle;

        public static bool IsDebugOverlayActive =>
            Plugin.Settings != null && Plugin.Settings.DebugShowHitboxes.Value;

        public static void BeginFrameIfNeeded()
        {
            if (_debugFrame != Time.frameCount)
            {
                _debugFrame = Time.frameCount;
                DebugBoxes.Clear();
            }
        }

        public static void RecordDebugBox(Rect screenRect, bool isHit, bool isSelected, string label = null)
        {
            if (!IsDebugOverlayActive) return;
            BeginFrameIfNeeded();
            if (DebugBoxes.Count < 128)
            {
                DebugBoxes.Add(new DebugBox
                {
                    ScreenRect = screenRect,
                    IsHit = isHit,
                    IsSelected = isSelected,
                    Label = label
                });
            }
        }

        /// <summary>
        /// Walks up the Transform hierarchy and verifies no ancestor CanvasGroup hides this element (alpha <= 0.05).
        /// </summary>
        public static bool IsCanvasGroupVisible(Transform t)
        {
            if (t == null) return false;
            Transform cur = t;
            int depth = 0;
            while (cur != null && depth++ < 24)
            {
                var cg = cur.GetComponent<CanvasGroup>();
                if (cg != null)
                {
                    if (cg.alpha <= 0.05f)
                        return false;
                    if (cg.ignoreParentGroups)
                        break;
                }
                cur = cur.parent;
            }
            return true;
        }

        /// <summary>
        /// Computes the screen-space (bottom-left origin, matching Mouse.current.position) bounding rect of a RectTransform.
        /// </summary>
        public static bool TryGetRectTransformScreenRect(RectTransform rt, Camera cam, out Rect screenRect)
        {
            screenRect = default;
            if (rt == null) return false;

            if (_cornersCache == null)
                _cornersCache = new Il2CppStructArray<Vector3>(4);

            rt.GetWorldCorners(_cornersCache);

            float minX = float.MaxValue;
            float minY = float.MaxValue;
            float maxX = float.MinValue;
            float maxY = float.MinValue;

            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, _cornersCache[i]);
                if (float.IsNaN(sp.x) || float.IsNaN(sp.y) || float.IsInfinity(sp.x) || float.IsInfinity(sp.y))
                    return false;
                if (sp.x < minX) minX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y > maxY) maxY = sp.y;
            }

            float w = maxX - minX;
            float h = maxY - minY;
            if (w <= 0.5f || h <= 0.5f)
                return false;

            screenRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
            return true;
        }

        /// <summary>
        /// Computes the accurate, visibility-checked, mask-clipped visual screen rect for a UI component.
        /// </summary>
        public static bool TryGetVisualScreenRect(
            Component comp,
            out Rect screenRect,
            out RectTransform rootRect,
            RectTransform explicitClipViewport = null,
            bool expandToChildren = true,
            Vector2? proximityHint = null)
        {
            screenRect = default;
            rootRect = null;

            if (comp == null) return false;
            var go = comp.gameObject;
            if (go == null || !go.activeInHierarchy) return false;

            var rt = comp.transform.TryCast<RectTransform>();
            if (rt == null) return false;

            if (!IsCanvasGroupVisible(rt))
                return false;

            Camera cam = MouseUIController.ResolveCanvasCamera(rt);
            float maxReasonableW = Screen.width * 0.82f;
            float maxReasonableH = Screen.height * 0.55f;

            bool hasRoot = TryGetRectTransformScreenRect(rt, cam, out Rect rootScreen);
            bool rootHealthy = hasRoot
                && rootScreen.width >= 20f
                && rootScreen.height >= 16f
                && rootScreen.width <= maxReasonableW
                && rootScreen.height <= maxReasonableH;

            Rect combined = rootScreen;
            bool hasCombined = rootHealthy;

            // Fast-path: when root is already well-sized and cursor isn't near it (and debug overlay is off),
            // skip expensive GetComponentsInChildren<Graphic> scans for far-away list rows.
            bool shouldScanChildren = expandToChildren;
            if (shouldScanChildren && rootHealthy && proximityHint.HasValue && !IsDebugOverlayActive)
            {
                Vector2 p = proximityHint.Value;
                if (p.x < rootScreen.xMin - 160f || p.x > rootScreen.xMax + 160f
                    || p.y < rootScreen.yMin - 60f || p.y > rootScreen.yMax + 60f)
                {
                    shouldScanChildren = false;
                }
            }

            if (shouldScanChildren)
            {
                // Inspect active child Image & TMP_Text visuals (explicitly excluding UIParticle / invisible overlays)
                var graphics = go.GetComponentsInChildren<Graphic>(false);
                if (graphics != null && graphics.Length > 0)
                {
                    float gMinX = float.MaxValue, gMinY = float.MaxValue;
                    float gMaxX = float.MinValue, gMaxY = float.MinValue;
                    bool hasGraphics = false;

                    int count = Math.Min(graphics.Length, 24);
                    for (int i = 0; i < count; i++)
                    {
                        var g = graphics[i];
                        if (g == null || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                        if (g.color.a <= 0.03f) continue;

                        // Only trust Image (background plates/icons) and TMP_Text (labels); skip UIParticle/effects
                        var img = g.TryCast<Image>();
                        var tmp = img == null ? g.TryCast<TMP_Text>() : null;
                        if (img == null && tmp == null) continue;
                        if (tmp != null && string.IsNullOrEmpty(tmp.text)) continue;

                        var grt = g.rectTransform;
                        if (grt == null) continue;

                        if (!TryGetRectTransformScreenRect(grt, cam, out Rect gr)) continue;
                        if (gr.width < 6f || gr.height < 6f) continue;
                        if (gr.width > maxReasonableW || gr.height > maxReasonableH) continue;

                        if (gr.xMin < gMinX) gMinX = gr.xMin;
                        if (gr.yMin < gMinY) gMinY = gr.yMin;
                        if (gr.xMax > gMaxX) gMaxX = gr.xMax;
                        if (gr.yMax > gMaxY) gMaxY = gr.yMax;
                        hasGraphics = true;
                    }

                    if (hasGraphics)
                    {
                        Rect gRect = Rect.MinMaxRect(gMinX, gMinY, gMaxX, gMaxY);
                        if (!hasCombined)
                        {
                            combined = gRect;
                            hasCombined = true;
                        }
                        else
                        {
                            // Keep vertical bounds tight if root already has a clean row height,
                            // while allowing horizontal expansion (e.g. wide label/plate extending past narrow root)
                            // and slight vertical expansion only if root was unusually thin (< 28px).
                            float xMin = Mathf.Min(combined.xMin, gRect.xMin);
                            float xMax = Mathf.Max(combined.xMax, gRect.xMax);
                            float yMin = combined.yMin;
                            float yMax = combined.yMax;

                            if (combined.height < 28f && gRect.height <= combined.height * 2.5f)
                            {
                                yMin = Mathf.Min(yMin, gRect.yMin);
                                yMax = Mathf.Max(yMax, gRect.yMax);
                            }

                            Rect merged = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
                            if (merged.width <= maxReasonableW && merged.height <= maxReasonableH)
                                combined = merged;
                        }
                    }
                }
            }

            if (!hasCombined)
            {
                if (!hasRoot) return false;
                combined = rootScreen;
            }

            // Clip to screen bounds
            if (!IntersectRect(combined, new Rect(0f, 0f, Screen.width, Screen.height), out combined))
                return false;

            // Clip to explicit ScrollRect viewport (if provided)
            if (explicitClipViewport != null)
            {
                Camera vpCam = MouseUIController.ResolveCanvasCamera(explicitClipViewport);
                if (TryGetRectTransformScreenRect(explicitClipViewport, vpCam, out Rect vpRect))
                {
                    if (!IntersectRect(combined, vpRect, out combined))
                        return false;
                }
            }

            // Clip to any active ancestor RectMask2D or enabled Mask
            if (!ClipToAncestorMasks(rt.parent, cam, ref combined))
                return false;

            if (combined.width < 4f || combined.height < 4f)
                return false;

            screenRect = combined;
            rootRect = rt;
            return true;
        }

        private static bool ClipToAncestorMasks(Transform startParent, Camera fallbackCam, ref Rect rect)
        {
            Transform cur = startParent;
            int depth = 0;
            while (cur != null && depth++ < 16)
            {
                var rMask = cur.GetComponent<RectMask2D>();
                bool hasMask = rMask != null && rMask.enabled;
                if (!hasMask)
                {
                    var mask = cur.GetComponent<Mask>();
                    hasMask = mask != null && mask.enabled;
                }

                if (hasMask)
                {
                    var mrt = cur.TryCast<RectTransform>();
                    if (mrt != null)
                    {
                        Camera mCam = MouseUIController.ResolveCanvasCamera(mrt) ?? fallbackCam;
                        if (TryGetRectTransformScreenRect(mrt, mCam, out Rect maskRect))
                        {
                            if (!IntersectRect(rect, maskRect, out rect))
                                return false;
                        }
                    }
                }

                cur = cur.parent;
            }
            return true;
        }

        private static bool IntersectRect(Rect a, Rect b, out Rect result)
        {
            float xMin = Mathf.Max(a.xMin, b.xMin);
            float yMin = Mathf.Max(a.yMin, b.yMin);
            float xMax = Mathf.Min(a.xMax, b.xMax);
            float yMax = Mathf.Min(a.yMax, b.yMax);
            if (xMax <= xMin || yMax <= yMin)
            {
                result = default;
                return false;
            }
            result = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return true;
        }

        /// <summary>
        /// Computes a normalized best-fit score for a hit point inside a rect (0 = dead center, ~2 = corner).
        /// Smaller score wins when adjacent buttons overlap slightly.
        /// </summary>
        public static float ComputeHitScore(Rect rect, Vector2 screenPos)
        {
            float hw = Mathf.Max(1f, rect.width * 0.5f);
            float hh = Mathf.Max(1f, rect.height * 0.5f);
            float dx = (screenPos.x - rect.center.x) / hw;
            float dy = (screenPos.y - rect.center.y) / hh;
            // Weight vertical distance slightly higher (most JRPG menus are stacked vertical rows)
            return dx * dx * 0.75f + dy * dy * 1.25f;
        }

        /// <summary>
        /// Evaluates a list of candidates via callback and picks the single best-fit hit under mousePos.
        /// Also records debug rectangles when DebugShowHitboxes is active.
        /// </summary>
        public static int FindBestHit(
            int count,
            Func<int, Component> getCandidate,
            Vector2 mousePos,
            int currentSelectedIndex,
            out Rect bestRect,
            out RectTransform bestRootRect,
            RectTransform explicitClipViewport = null,
            bool expandToChildren = true,
            string debugTag = null)
        {
            bestRect = default;
            bestRootRect = null;
            if (count <= 0) return -1;

            bool debug = IsDebugOverlayActive;
            int bestIdx = -1;
            float bestScore = float.MaxValue;
            float bestArea = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                Component c = getCandidate(i);
                if (c == null) continue;

                if (!TryGetVisualScreenRect(c, out Rect r, out RectTransform rt, explicitClipViewport, expandToChildren, mousePos))
                    continue;

                bool contains = r.Contains(mousePos);
                if (contains)
                {
                    float score = ComputeHitScore(r, mousePos);
                    float area = r.width * r.height;
                    if (score < bestScore - 0.02f || (Mathf.Abs(score - bestScore) <= 0.02f && area < bestArea))
                    {
                        bestIdx = i;
                        bestScore = score;
                        bestArea = area;
                        bestRect = r;
                        bestRootRect = rt;
                    }
                }

                if (debug)
                {
                    RecordDebugBox(r, contains, i == currentSelectedIndex, debugTag != null ? $"{debugTag}[{i}]" : $"#{i}");
                }
            }

            return bestIdx;
        }

        /// <summary>
        /// Optional wireframe hitbox debug overlay drawn in OnGUI (only active if DebugShowHitboxes == true).
        /// Green = active hitbox, Cyan = currently selected item, Gold = mouse hit.
        /// </summary>
        public static void OnGUI()
        {
            if (!IsDebugOverlayActive)
                return;

            if (Time.frameCount - _debugFrame > 2)
            {
                DebugBoxes.Clear();
                return;
            }

            if (DebugBoxes.Count == 0)
                return;

            try
            {
                if (_texWhite == null)
                {
                    _texWhite = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _texWhite.SetPixel(0, 0, Color.white);
                    _texWhite.Apply();
                    _texWhite.hideFlags = HideFlags.HideAndDontSave;
                }

                if (_debugLabelStyle == null)
                {
                    _debugLabelStyle = new GUIStyle(GUI.skin.label)
                    {
                        fontSize = 11,
                        fontStyle = FontStyle.Bold
                    };
                    _debugLabelStyle.normal.textColor = Color.white;
                }

                float sh = Screen.height;
                Color prevColor = GUI.color;

                for (int i = 0; i < DebugBoxes.Count; i++)
                {
                    var b = DebugBoxes[i];
                    Rect guiRect = new Rect(
                        b.ScreenRect.xMin,
                        sh - b.ScreenRect.yMax,
                        b.ScreenRect.width,
                        b.ScreenRect.height);

                    Color col = b.IsHit
                        ? new Color(1f, 0.85f, 0.15f, 0.95f)
                        : (b.IsSelected ? new Color(0.20f, 0.85f, 1.0f, 0.85f) : new Color(0.20f, 0.95f, 0.35f, 0.65f));

                    DrawRectOutline(guiRect, 2f, col);

                    if (!string.IsNullOrEmpty(b.Label))
                    {
                        GUI.color = col;
                        GUI.Label(new Rect(guiRect.x + 3f, guiRect.y + 1f, 120f, 16f), b.Label, _debugLabelStyle);
                    }
                }

                // Draw mouse crosshair
                Vector2 mp = KeyBindingSystem.GetMousePosition();
                float mx = mp.x;
                float my = sh - mp.y;
                GUI.color = Color.red;
                GUI.DrawTexture(new Rect(mx - 6, my - 1, 13, 2), _texWhite);
                GUI.DrawTexture(new Rect(mx - 1, my - 6, 2, 13), _texWhite);

                GUI.color = prevColor;
            }
            catch (Exception ex)
            {
                Plugin.LogErrorThrottled("HitboxUtility.OnGUI", ex);
            }
        }

        private static void DrawRectOutline(Rect r, float thickness, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(new Rect(r.xMin, r.yMin, r.width, thickness), _texWhite);
            GUI.DrawTexture(new Rect(r.xMin, r.yMax - thickness, r.width, thickness), _texWhite);
            GUI.DrawTexture(new Rect(r.xMin, r.yMin, thickness, r.height), _texWhite);
            GUI.DrawTexture(new Rect(r.xMax - thickness, r.yMin, thickness, r.height), _texWhite);
        }
    }
}
