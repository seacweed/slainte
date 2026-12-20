#if UNITY_EDITOR
using System.Linq;
using System.Reflection;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private void CheckProductionControls(GpuCraftingSession session, LiquorBottleDef stock, Rect area)
        {
            Canvas.ForceUpdateCanvases();
            var slots = FindFirstObjectByType<ToolSelectionUI>().GetComponentsInChildren<ToolSlotUI>();
            Require(slots.Length == 7, $"Expected four glasses and three tools, found {slots.Length}.");
            foreach (var slot in slots)
            {
                var rect = (RectTransform)slot.transform;
                var camera = BartendingViewport.GetCanvasCamera(rect);
                Vector2 ScreenPoint(float height) => RectTransformUtility.WorldToScreenPoint(camera,
                    rect.TransformPoint(new Vector2(rect.rect.center.x, rect.rect.yMin + height * rect.rect.height)));
                var image = slot.GetComponent<Image>();
                // 진열 하단은 슬롯 루트 밖이다. GraphicRaycaster가 검사하는 경계와 필터 모두 적용한다.
                bool HitsSlot(float height)
                {
                    var point = ScreenPoint(height);
                    return RectTransformUtility.RectangleContainsScreenPoint(rect, point, camera)
                        && image.Raycast(point, camera);
                }
                Require(image != null && image.raycastTarget && HitsSlot(.56f) && HitsSlot(.08f) && !HitsSlot(-.08f),
                    $"Shelf hit bounds disagree with the visible slot at {slot.name} ({ScreenPoint(-.08f)}, {ScreenPoint(.08f)}, {ScreenPoint(.56f)}).");
            }
            Checks.Add($"Visible shelf hits, hidden lower band rejected on {slots.Length} glass/tool slots");

            GameProgress.Instance.SetBottleAmount(stock.InventoryId, stock.unitVolume * 2);
            Require(session.Supply.TryTake(stock, area.center, true, out var reason), reason);
            var input = session.Rig.Interactor;
            var bottle = input.Held;
            var grip = (BoxCollider2D)bottle.pickCollider;
            var prefab = session.Rig.catalog.entries.First(e => e?.ingredient != null && e.ingredient.id == stock.item.id)
                .prefab.GetComponent<FluidExperimentBody>();
            Require(Mathf.Abs(bottle.rotationPivotLocal.y - Mathf.Lerp(grip.offset.y, prefab.rotationPivotLocal.y, .5f)) < .0001f
                && bottle.rotationPivotLocal.y < prefab.rotationPivotLocal.y, "Bottle grip did not move down.");
            Require(bottle.Contains(bottle.LocalToWorld(grip.offset))
                && !bottle.Contains(bottle.LocalToWorld(grip.offset + grip.size * .45f)),
                "Tropical Juice must accept its body and reject the empty upper corner.");
            Vector2 pivot = input.RotationPointerWorld;
            float drift = 0;
            for (int i = 0; i < 20; i++)
            {
                input.BeginRotation();
                input.RotateBy((i % 2 == 0 ? 1 : -1) * 108);
                bottle.ApplyHeldPose();
                if (i % 3 == 0)
                {
                    input.ReleaseWithVelocity(Vector2.zero);
                    Require(input.PickAt(pivot) && input.Held == bottle, "Rapid pivot re-pick failed.");
                }
                else
                {
                    input.EndRotation(input.RotationPointerWorld);
                    input.AdvanceUprightReturn(input.uprightReturnDuration * .35f, pivot);
                    if (i % 2 == 0)
                    {
                        input.BeginRotation();
                        input.RotateBy(-28);
                        input.EndRotation(input.RotationPointerWorld);
                    }
                    input.AdvanceUprightReturn(input.uprightReturnDuration, pivot);
                }
                drift = Mathf.Max(drift, Vector2.Distance(input.RotationPointerWorld, pivot));
            }
            Require(drift < .001f, $"Rapid bottle rotations or re-picks drifted {drift}.");
            Checks.Add($"Tropical Juice pivot y {prefab.rotationPivotLocal.y:F3} -> {bottle.rotationPivotLocal.y:F3}, silhouette hit, max drift {drift:F6} in 20 cycles");

            // Simulate OS acknowledgements without touching the user's cursor.
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(FluidExperimentInteractor);
            var advance = type.GetMethod("AdvancePointerHandoff", hidden);
            void Feed(Vector2 screen, Vector2 delta) => advance.Invoke(input, new object[] { screen, delta });
            void Capture() => type.GetProperty("PointerCaptured").SetValue(input, true);
            input.BeginRotation();
            Capture();
            input.RotateBy(110);
            input.EndRotation(input.RotationPointerWorld);
            var target = input.LogicalPointerScreen;
            Vector2 stale = target + new Vector2(64, 48);
            type.GetField("pointerHandoffStarted", hidden).SetValue(input, Time.unscaledTime - .5f);
            for (int i = 0; i < 4; i++) Feed(stale, Vector2.zero);
            Require(input.PointerHandoffPending && Vector2.Distance(target, input.LogicalPointerScreen) < .01f,
                "Adopted a stale OS cursor during return.");
            input.AdvanceUprightReturn(.07f, pivot);
            type.GetMethod("Sample", hidden).Invoke(input, new object[] { Time.unscaledTime + .07f });
            input.EstimateRelease(out var speed, out var spin);
            Require(speed.magnitude < .001f && Mathf.Abs(spin) < .001f, "Automatic return injected a throw.");
            var rounded = new Vector2(Mathf.Round(target.x), Mathf.Round(target.y));
            Feed(rounded, rounded - stale);
            Feed(rounded, Vector2.zero);
            Feed(rounded, Vector2.zero);
            Require(!input.PointerHandoffPending && Vector2.Distance(target, input.LogicalPointerScreen) < 1,
                "Replayed a warp as drag motion.");
            input.AdvanceUprightReturn(1, input.LastWorldPointer);
            Require(Vector2.Distance(input.RotationPointerWorld, pivot) < .001f, "Acknowledging a pixel warp moved the bottle.");
            input.BeginRotation();
            Capture();
            Require(session.Supply.TryReturnIngredient(out reason), reason);
            Require(input.PointerHandoffPending && !input.PointerCaptured, "Storage bypassed cursor handoff.");
            Feed(input.LogicalPointerScreen, Vector2.zero);
            Require(!input.PointerHandoffPending && input.Held == null, "Cursor remained captured after storage.");
            Checks.Add("Synthetic stale, rounded, warp-delta and shelf-return cursor events, no automatic throw");
        }
    }
}
#endif
