using Slainte.Shared.Display;
using UnityEngine;

namespace Slainte.Bartending
{
    // 진열대에는 위치 기준점만 남긴다. 실제 이름·분류·재고·가격은 하나의 레이어에서
    // 그리므로 행 마스크와 다른 슬롯의 그리기 순서가 글자를 가리지 않는다.
    internal sealed class ShelfHoverLabelAnchor : MonoBehaviour
    {
        private const string LayerName = "ShelfHoverLabels";
        private RectTransform layer;
        private RectTransform gameArea;
        private RectTransform recipePanel;
        private CanvasGroup visibility;
        internal RectTransform Labels { get; private set; }

        internal static ShelfHoverLabelAnchor Create(RectTransform labels, RectTransform shelf)
        {
            var anchor = (RectTransform)new GameObject("HoverLabelAnchor", typeof(RectTransform)).transform;
            anchor.gameObject.SetActive(false);
            anchor.gameObject.layer = labels.gameObject.layer;
            anchor.SetParent(labels.parent, false);
            anchor.anchorMin = labels.anchorMin;
            anchor.anchorMax = labels.anchorMax;
            anchor.pivot = labels.pivot;
            anchor.anchoredPosition3D = labels.anchoredPosition3D;

            var instance = anchor.gameObject.AddComponent<ShelfHoverLabelAnchor>();
            instance.layer = GetOrCreateLayer(shelf);
            instance.gameArea = GameAspect.FindGameAreaRect(shelf) ?? shelf;
            instance.recipePanel = shelf.Find("RecipeBookPanel/RecipeBookUI") as RectTransform;
            instance.Labels = labels;
            instance.visibility = labels.gameObject.AddComponent<CanvasGroup>();
            labels.SetParent(instance.layer, false);
            labels.anchorMin = labels.anchorMax = new Vector2(.5f, .5f);
            return instance;
        }

        private static RectTransform GetOrCreateLayer(RectTransform shelf)
        {
            if (shelf.Find(LayerName) is RectTransform existing)
                return existing;

            var root = new GameObject(LayerName, typeof(RectTransform), typeof(CanvasGroup));
            root.layer = shelf.gameObject.layer;
            var group = root.GetComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            group.interactable = false;
            var rect = (RectTransform)root.transform;
            rect.SetParent(shelf, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            // 실제 잔과 술병 위, 주문서와 도감 아래에 둔다. 별도 정렬 캔버스는 만들지 않는다.
            var output = shelf.Find("CraftingOutputLayer") ?? shelf.Find("CraftingSpace");
            if (output != null)
                rect.SetSiblingIndex(output.GetSiblingIndex() + 1);
            return rect;
        }

        private void OnEnable()
        {
            Labels.gameObject.SetActive(true);
            FollowSlot();
            // 재고 아이콘과 가격에 따라 달라지는 레이아웃까지 확정된 뒤 경계를 계산한다.
            Canvas.willRenderCanvases += FollowSlot;
        }

        private void OnDisable()
        {
            Canvas.willRenderCanvases -= FollowSlot;
            if (Labels != null)
                Labels.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (Labels != null)
                Destroy(Labels.gameObject);
        }

        private void FollowSlot()
        {
            if (Labels == null || layer == null || gameArea == null)
                return;

            // 공통 부모의 투명도는 이미 상속된다. 그 아래 줄과 슬롯의 페이드만 전달한다.
            float alpha = 1f;
            for (var node = transform.parent; node != null && node != layer.parent; node = node.parent)
                if (node.TryGetComponent(out CanvasGroup group) && group.isActiveAndEnabled)
                    alpha *= group.alpha;
            if (visibility.alpha != alpha)
                visibility.alpha = alpha;

            Vector2 low = layer.InverseTransformPoint(gameArea.TransformPoint(gameArea.rect.min));
            Vector2 high = layer.InverseTransformPoint(gameArea.TransformPoint(gameArea.rect.max));
            Vector2 size = Labels.rect.size;
            // 슬롯 자체의 확대·축소가 글자 크기를 바꾸지 않게 한다.
            float scale = Mathf.Min(1f, Mathf.Min((high.x - low.x) / Mathf.Max(1f, size.x),
                (high.y - low.y) / Mathf.Max(1f, size.y)));
            Labels.localScale = Vector3.one * scale;
            size *= scale;
            Vector2 minPivot = low + Vector2.Scale(Labels.pivot, size);
            Vector2 maxPivot = high - size + Vector2.Scale(Labels.pivot, size);
            Vector2 point = layer.InverseTransformPoint(transform.position);
            point.x = Mathf.Clamp(point.x, minPivot.x, maxPivot.x);
            point.y = Mathf.Clamp(point.y, minPivot.y, maxPivot.y);
            // The open book hangs above the glasses. Use the space below its lower
            // edge, or move alongside it when a taller icon needs more headroom.
            if (recipePanel != null && recipePanel.gameObject.activeInHierarchy)
            {
                var bottomRight = layer.InverseTransformPoint(recipePanel.TransformPoint(
                    new Vector2(recipePanel.rect.xMax, recipePanel.rect.yMin)));
                float side = bottomRight.x + 6f + size.x * Labels.pivot.x;
                float below = bottomRight.y - 6f - size.y * (1f - Labels.pivot.y);
                if (point.x < side && point.y > below)
                {
                    // Keep the name centred over the glass in the small gap under
                    // the open book. Taller custom layouts use the free space beside it.
                    const float clearance = 57f;
                    float available = bottomRight.y - 6f - point.y + clearance;
                    if (available >= size.y * .7f)
                    {
                        float fit = Mathf.Min(1f, available / Mathf.Max(1f, size.y));
                        Labels.localScale = Vector3.one * (scale * fit);
                        point.y = Mathf.Max(minPivot.y, bottomRight.y - 6f - size.y * fit * (1f - Labels.pivot.y));
                    }
                    else point.x = Mathf.Min(side, maxPivot.x);
                }
            }
            Labels.localPosition = point;
        }
    }
}
