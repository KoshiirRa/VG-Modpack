using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace WingCommander.Runtime;

/// <summary>
/// Shrinks the skill-tree badge row of <c>CaptainSkillTree</c> so a 10th badge fits without clipping.
/// Works with a horizontal/vertical layout group (scales badges and lets the group account for scale) or a
/// grid (shrinks the cell). It never enlarges anything, so with 9 badges vanilla layout is unchanged.
/// </summary>
internal static class BadgeLayoutFitter
{
    public static void Fit(Transform container)
    {
        if (!(container is RectTransform rect)) return;
        var children = new List<RectTransform>();
        foreach (Transform child in rect)
            if (child.gameObject.activeSelf && child is RectTransform rt) children.Add(rt);
        int n = children.Count;
        if (n == 0) return;

        Canvas.ForceUpdateCanvases();

        if (rect.TryGetComponent(out GridLayoutGroup grid))
        {
            FitGrid(rect, grid, n);
            return;
        }

        if (rect.TryGetComponent(out HorizontalOrVerticalLayoutGroup group))
        {
            FitLinear(rect, group, children);
            return;
        }

        Plugin.Debug("Badge container has no layout group; badge layout left unchanged.");
    }

    private static float Available(RectTransform rect, bool horizontal, RectOffset padding)
    {
        float own = horizontal ? rect.rect.width : rect.rect.height;
        // A content size fitter grows the container itself; the real limit is then its parent.
        if (rect.TryGetComponent(out ContentSizeFitter fitter) && rect.parent is RectTransform parent)
        {
            bool grows = horizontal ? fitter.horizontalFit != ContentSizeFitter.FitMode.Unconstrained
                                    : fitter.verticalFit != ContentSizeFitter.FitMode.Unconstrained;
            if (grows) own = horizontal ? parent.rect.width : parent.rect.height;
        }
        float pad = padding == null ? 0f : (horizontal ? padding.horizontal : padding.vertical);
        return own - pad;
    }

    private static void FitLinear(RectTransform rect, HorizontalOrVerticalLayoutGroup group, List<RectTransform> children)
    {
        bool horizontal = group is HorizontalLayoutGroup;
        float available = Available(rect, horizontal, group.padding);
        if (available <= 0f) return;

        float total = 0f;
        foreach (var child in children)
        {
            bool controls = horizontal ? group.childControlWidth : group.childControlHeight;
            float size = controls
                ? (horizontal ? LayoutUtility.GetPreferredWidth(child) : LayoutUtility.GetPreferredHeight(child))
                : (horizontal ? child.rect.width : child.rect.height);
            total += size;
        }
        float spacing = group.spacing * (children.Count - 1);
        if (total + spacing <= available + 0.5f) return;

        // First give up spacing, then scale the badges down uniformly.
        if (children.Count > 1 && group.spacing > 0f)
        {
            group.spacing = Mathf.Max(0f, (available - total) / (children.Count - 1));
            spacing = group.spacing * (children.Count - 1);
        }
        if (total + spacing > available + 0.5f && total > 0f)
        {
            float factor = Mathf.Clamp((available - spacing) / total, 0.5f, 1f);
            if (horizontal) group.childScaleWidth = true;
            else group.childScaleHeight = true;
            foreach (var child in children)
                child.localScale = new Vector3(factor, factor, 1f);
        }
        LayoutRebuilder.MarkLayoutForRebuild(rect);
        Plugin.Debug($"Fitted {children.Count} skill tree badges into {available:0}px.");
    }

    private static void FitGrid(RectTransform rect, GridLayoutGroup grid, int n)
    {
        bool horizontal = grid.startAxis == GridLayoutGroup.Axis.Horizontal;
        float available = Available(rect, horizontal, grid.padding);
        if (available <= 0f) return;

        Vector2 cell = grid.cellSize;
        Vector2 gap = grid.spacing;
        float cellAlong = horizontal ? cell.x : cell.y;
        float gapAlong = horizontal ? gap.x : gap.y;
        int perLine = grid.constraint == GridLayoutGroup.Constraint.Flexible
            ? Mathf.Max(1, Mathf.FloorToInt((available + gapAlong) / (cellAlong + gapAlong)))
            : grid.constraintCount;
        // Only act when the vanilla badges filled one line exactly and ours would wrap onto a new one.
        // A grid that already wraps the vanilla badges has room for more lines by design.
        if (perLine >= n || perLine < n - 1) return;

        // Keep all badges on one line, as vanilla does with 9.
        float fitted = Mathf.Max(cellAlong * 0.5f, (available - gapAlong * (n - 1)) / n);
        float ratio = fitted / cellAlong;
        grid.cellSize = horizontal ? new Vector2(fitted, cell.y * ratio) : new Vector2(cell.x * ratio, fitted);
        if (grid.constraint != GridLayoutGroup.Constraint.Flexible) grid.constraintCount = n;
        LayoutRebuilder.MarkLayoutForRebuild(rect);
        Plugin.Debug($"Fitted {n} skill tree badges into a {available:0}px grid line.");
    }
}
