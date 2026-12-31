#if UNITY_EDITOR
using System.Collections.Generic;
using Slainte.Shared.Display;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingSession
    {
        private float tableFloorOriginY, tableFloorUnitsPerPixel;
        private float? pendingTableFloorRestore, proposedTableFloorY;
        private float nextTableFloorRetry;
        private readonly List<Collider2D> tableFloorHits = new();
        private Image tableFloorGuide, proposedTableFloorGuide;

        // Always derive the position from the original anchor, including when undoing a preview.
        public bool TryPreviewTableFloor(float pixels, out string reason)
        {
            reason = string.Empty;
            if (!float.IsFinite(pixels))
            {
                reason = "테이블 바닥 높이에 유효한 숫자를 입력해 주세요.";
                return false;
            }
            pendingTableFloorRestore = null;
            if (!Ready || Rig.environment == null || Rig.environment.table == null)
            {
                reason = "제조 화면이 활성화된 후 바닥 높이를 변경할 수 있습니다.";
                return false;
            }

            pixels = ClampTableFloorOffsetPixels(pixels);
            var table = Rig.environment.table;
            float targetY = tableFloorOriginY + pixels * tableFloorUnitsPerPixel;
            if (pixels != TableFloorOffsetPixels)
            {
                if (!CanMoveTableFloor(table, targetY, out reason))
                {
                    proposedTableFloorY = targetY;
                    RefreshTableFloorGuides();
                    return false;
                }
                Vector3 position = table.transform.position;
                position.y = targetY - table.size.y * .5f;
                table.transform.position = position;
                Physics2D.SyncTransforms();
                TableFloorWorldY = targetY;
                TableFloorOffsetPixels = pixels;
            }
            proposedTableFloorY = null;
            RefreshTableFloorGuides();
            return true;
        }

        private bool CanMoveTableFloor(BoxCollider2D table, float targetY, out string reason)
        {
            reason = "들고 있는 물체를 놓거나 수납한 후 바닥 높이를 변경해 주세요.";
            var input = Rig.Interactor;
            if (input.Held != null || input.HeldPart != null || input.HeldDispenser != null
                || input.Rotating || input.Returning) return false;
            // A scripted pickup can also bypass the pointer interactor.
            foreach (var item in Rig.World.Items)
                if (item != null && (item.IsHeld || (item.ShakerCap != null && item.ShakerCap.IsHeld)
                    || (item.ShakerStrainer != null && item.ShakerStrainer.IsHeld))) return false;

            // Check the entire sweep, including supports resting just above the old surface
            // and detached shaker parts. Never teleport a body, wake a stack or drop a glass.
            Physics2D.SyncTransforms();
            Bounds bounds = table.bounds;
            float distance = targetY - TableFloorWorldY;
            var center = (Vector2)bounds.center + Vector2.up * (distance * .5f);
            float margin = Mathf.Max(.02f, 2f * Physics2D.defaultContactOffset);
            var size = new Vector2(bounds.size.x, bounds.size.y + Mathf.Abs(distance) + margin * 2f);
            Physics2D.OverlapBox(center, size, 0f, ContactFilter2D.noFilter, tableFloorHits);
            foreach (var hit in tableFloorHits)
            {
                if (hit == null || hit.isTrigger || hit.attachedRigidbody == null
                    || !hit.transform.IsChildOf(Rig.transform) || Physics2D.GetIgnoreCollision(table, hit)) continue;
                reason = "테이블 위나 이동 경로에 물체가 있습니다. 수납 후 다시 적용해 주세요.";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        // Closing the window must not force the floor through an item. A new explicit
        // preview supersedes this request, otherwise retry when the worktop is clear.
        public void RestoreTableFloorPreview(float pixels)
        {
            if (closing || !float.IsFinite(pixels)) return;
            if (!TryPreviewTableFloor(pixels, out _))
            {
                pendingTableFloorRestore = pixels;
                nextTableFloorRetry = Time.unscaledTime + .2f;
            }
        }

        private void RetryTableFloorRestore()
        {
            if (Ready && Time.unscaledTime >= nextTableFloorRetry)
                RestoreTableFloorPreview(pendingTableFloorRestore.Value);
        }

        public void SetTableFloorGuideVisible(bool visible)
        {
            if (visible && viewportRect != null && tableFloorGuide == null)
            {
                tableFloorGuide = CreateTableFloorGuide("Table floor", new Color(.2f, 1f, .85f));
                proposedTableFloorGuide = CreateTableFloorGuide("Pending table floor", new Color(1f, .6f, .1f));
            }
            if (tableFloorGuide == null || tableFloorGuide.gameObject.activeSelf == visible) return;
            tableFloorGuide.gameObject.SetActive(visible);
            if (visible) RefreshTableFloorGuides();
            else proposedTableFloorGuide.gameObject.SetActive(false);
        }

        private Image CreateTableFloorGuide(string label, Color color)
        {
            var line = new GameObject(label, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            line.gameObject.SetActive(false);
            line.rectTransform.SetParent(viewportRect, false);
            line.raycastTarget = false;
            line.color = color;
            return line;
        }

        private void RefreshTableFloorGuides()
        {
            if (tableFloorGuide == null || !tableFloorGuide.gameObject.activeSelf) return;
            Place(tableFloorGuide.rectTransform, TableFloorWorldY);
            proposedTableFloorGuide.gameObject.SetActive(proposedTableFloorY.HasValue);
            if (proposedTableFloorY.HasValue) Place(proposedTableFloorGuide.rectTransform, proposedTableFloorY.Value);

            void Place(RectTransform line, float worldY)
            {
                float y = worldCamera.WorldToViewportPoint(new Vector3(0f, worldY, 0f)).y;
                float halfHeight = 1.5f / GameAspect.ReferenceHeight;
                line.anchorMin = new Vector2(0f, y - halfHeight);
                line.anchorMax = new Vector2(1f, y + halfHeight);
                line.offsetMin = line.offsetMax = Vector2.zero;
            }
        }
    }
}
#endif
