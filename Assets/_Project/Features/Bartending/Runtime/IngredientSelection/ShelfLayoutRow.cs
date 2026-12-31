using System;
using System.Collections.Generic;
using Slainte.Content;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    [Serializable]
    public struct ShelfPlacement
    {
        public string id;
        public float scale;
        public Vector2 offset;
        public float gapAfter;

        public ShelfPlacement(string id)
        {
            this.id = id;
            scale = 1;
            offset = Vector2.zero;
            gapAfter = 0;
        }

        public bool IsDefault => scale == 1 && offset == Vector2.zero && gapAfter == 0;

        public static ShelfPlacement Find(IReadOnlyList<ShelfPlacement> values, string id)
        {
            if (values != null)
                for (int i = 0; i < values.Count; i++)
                    if (string.Equals(values[i].id, id, StringComparison.OrdinalIgnoreCase))
                        return values[i];
            return new ShelfPlacement(id);
        }

        // A negative gap may overlap the transparent margins. Keep the slot centres ordered.
        public float ExtraGap(float scaledWidth, float spacing) =>
            Mathf.Max(gapAfter, 8f - scaledWidth - spacing);
    }

    // Layout and pointer bounds move together. Never scale the physical prefab from this transform.
    public sealed class ShelfLayoutRow : HorizontalLayoutGroup
    {
        private readonly Dictionary<RectTransform, ShelfPlacement> placements = new();
#if UNITY_EDITOR
        private static ShelfPlacement[] preview;
        public static void Preview(ShelfPlacement[] values)
        {
            preview = values;
            foreach (var row in FindObjectsByType<ShelfLayoutRow>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                row.LoadPlacements();
        }
#endif
        internal void LoadPlacements()
        {
            ShelfPlacement[] values = null;
#if UNITY_EDITOR
            values = preview;
#endif
            if (values == null)
            {
                var settings = Resources.Load<BusinessBartendingSettings>(ProjectResourcePaths.BartendingSettings);
                if (settings != null && settings.gpuCrafting != null) values = settings.gpuCrafting.shelfLayout;
            }
            placements.Clear();
            childScaleWidth = childScaleHeight = true;
            foreach (RectTransform child in transform)
            {
                if (!child.TryGetComponent<SelectionSlotUI>(out var slot)) continue;
                string id = slot is ToolSlotUI tool ? tool.DefinitionId : (slot as IngredientSlotUI)?.Definition?.InventoryId;
                var placement = ShelfPlacement.Find(values, id);
                child.localScale = new Vector3(placement.scale, placement.scale, 1);
                if (!placement.IsDefault) placements[child] = placement;
            }
            SetDirty();
        }

        private float Gap(RectTransform child) => placements.TryGetValue(child, out var value)
            ? value.ExtraGap(child.rect.width * value.scale, spacing) : 0;

        public override void SetLayoutHorizontal()
        {
            base.SetLayoutHorizontal();
            if (placements.Count == 0) return;
            float totalGap = 0;
            for (int i = 0; i + 1 < rectChildren.Count; i++) totalGap += Gap(rectChildren[i]);
            float x = -totalGap * GetAlignmentOnAxis(0);
            foreach (RectTransform child in rectChildren)
            {
                placements.TryGetValue(child, out var value);
                child.anchoredPosition += Vector2.right * (x + value.offset.x);
                x += Gap(child);
            }
        }

        public override void SetLayoutVertical()
        {
            base.SetLayoutVertical();
            if (placements.Count == 0) return;
            foreach (RectTransform child in rectChildren)
                if (placements.TryGetValue(child, out var value))
                    child.anchoredPosition += Vector2.up * value.offset.y;
        }
    }
}
