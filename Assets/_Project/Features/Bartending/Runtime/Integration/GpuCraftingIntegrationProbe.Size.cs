#if UNITY_EDITOR
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private void CheckSizePreview(GpuCraftingSession session, LiquorBottleDef stock, Rect area)
        {
            var supply = session.Supply;
            var rig = session.Rig;
            var liquid = rig.Liquid;
            float initial = supply.DeployedScale;
            float radius = liquid.Radius;
            float initialIce = rig.World.SpawnedIceScale;
            Vector2 screen = Slainte.Shared.Display.GameAspect.GameScreenRect.center;
            var tools = FindFirstObjectByType<ToolSelectionUI>();
            const string id = "glass_highball";
            Require(tools.TryGetShelfWorldSize(id, out var shelf), "Highball slot missing.");
            Require(bootstrap.TryPickUpCabinetItem(id, screen, out string reason), reason);
            var glass = rig.Interactor.Held;
            Vector3 scale = glass.transform.localScale;
            float capacity = glass.capacityMl;
            liquid.ResetSimulation();
            Require(Mathf.Approximately(liquid.Fill(glass, stock.item, 10), 10), "Could not fill preview glass.");
            void Resize(float value)
            {
                Require(session.TrySetDeployedScale(value), $"Preview rejected {value}.");
                float ratio = value / initial;
                Require(Vector3.Distance(glass.transform.localScale, scale * ratio) < .0001f
                    && Mathf.Abs(liquid.Radius - radius * ratio) < .0001f
                    && Mathf.Abs(rig.World.SpawnedIceScale - initialIce * ratio) < .0001f
                    && glass.capacityMl == capacity && supply.DefaultScale == initial
                    && tools.TryGetShelfWorldSize(id, out var current) && current == shelf,
                    "Preview changed capacity, shelf size or defaults, or lost scale sync.");
            }
            void CheckFill()
            {
                for (int i = 0; i < 6; i++) rig.World.TickLiquid(.02f);
                liquid.ReadbackNow();
                Require(Mathf.Abs(liquid.VolumeIn(glass.Id) - 10) < .001f, "Resizing lost liquid.");
            }
            Resize(1);
            CheckFill();
            Resize(1.5f);
            CheckFill();
            Require(supply.TryReturnTool(out reason), reason);
            Resize(1.13f);
            GameProgress.Instance.SetBottleAmount(stock.InventoryId, stock.unitVolume * 2);
            Require(supply.TryTake(stock, area.center, true, out reason), reason);
            var bottle = rig.Interactor.Held;
            var expected = bottle.transform.localScale / 1.13f;
            float amount = bottle.remainingMl;
            Resize(1.44f);
            Require(Vector3.Distance(bottle.transform.localScale, expected * 1.44f) < .0001f
                && amount == bottle.remainingMl, "Bottle supply changed during preview.");
            Require(supply.TryReturnIngredient(out reason), reason);
            Require(bootstrap.TryPickUpCabinetItem(id, screen, out reason), reason);
            Require(rig.Interactor.Held == glass, "Preview replaced the stored glass.");
            CheckFill();
            Resize(initial);
            CheckFill();
            liquid.ResetSimulation();
            float table = rig.environment.table.bounds.max.y;
            glass.SetHeldPose(new Vector2(0, table + glass.Position.y - glass.SolidBounds.min.y + .02f), 0);
            glass.ApplyHeldPose();
            rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            Physics2D.SyncTransforms();
            float bottom = glass.SolidBounds.min.y;
            Require(Mathf.Abs(bottom - table) < .08f, "Preview test glass is not on the table.");
            Resize(1.5f);
            Require(Mathf.Abs(glass.SolidBounds.min.y - bottom) < .005f, "Scale preview sank a resting glass.");
            Resize(initial);
            Require(Mathf.Abs(glass.SolidBounds.min.y - bottom) < .005f
                && rig.Interactor.Pick(glass, glass.Position), "Restoring the scale moved a resting glass.");
            Checks.Add("table support preserved while scaling a resting glass");
            Require(supply.TryReturnTool(out reason), reason);
            Checks.Add("Editor size preview 100/150/113/144% and reset: held, stored and restored glass retains 10 ml, bottle stock and shelf unchanged");
        }
    }
}
#endif
