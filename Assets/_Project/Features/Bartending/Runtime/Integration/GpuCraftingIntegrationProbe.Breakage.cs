#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckCabinetBreakage(GpuCraftingSession session)
        {
            var rig = session.Rig;
            var table = rig.environment.table.bounds;
            var top = rig.environment.topBoundary.bounds.min.y;
            var screen = Slainte.Shared.Display.GameAspect.GameScreenRect.center;
            var slots = FindFirstObjectByType<ToolSelectionUI>().GetComponentsInChildren<ToolSlotUI>(true);
            var wait = new WaitForFixedUpdate();
            var ids = new[] { "glass_highball", "glass_rock", "glass_martini", "glass_hurricane" };
            for (int n = 0; n < ids.Length; n++)
            {
                string id = ids[n];
                var slot = slots.FirstOrDefault(s => s.DefinitionId == id);
                Require(slot != null && slot.IsAvailable, id + " missing from the live cabinet.");
                Require(bootstrap.TryPickUpCabinetItem(id, screen, out string reason), reason);
                var body = rig.Interactor.Held;
                uint oldId = body.Id;
                var glass = body.GetComponent<FluidExperimentBreakableGlass>();
                Require(!slot.IsAvailable && glass != null, id + " was not checked out.");
                rig.Interactor.ReleaseWithVelocity(Vector2.zero);
                float x = table.center.x + (n - 1.5f) * table.size.x * .16f;
                body.Teleport(new Vector2(x, table.max.y + 2), 0);
                Physics2D.SyncTransforms();
                float height = Mathf.Min(4.5f, top - table.max.y - body.SolidBounds.size.y - .1f);
                Require(height > 2.25f, $"Not enough room for {id} drop: {height:F2}");
                if (n == 0)
                {
                    rig.PrepareDrop(body, .15f, Vector2.zero, 0);
                    for (int i = 0; i < 25; i++) yield return wait;
                    Require(!glass.IsBroken && !slot.IsAvailable, "Short drop unexpectedly broke or restocked the glass.");
                }
                int previous = rig.World.GlassShards.Count;
                bool filled = n == ids.Length - 1;
                rig.PrepareDrop(body, height, Vector2.zero, filled ? 10 : 0);
                if (filled)
                {
                    for (int i = 0; i < 3; i++) yield return wait;
                    rig.Liquid.ReadbackNow();
                    Require(Mathf.Abs(rig.Liquid.VolumeIn(oldId) - 10) < .001f, "Missing contents in the drop fixture.");
                }
                for (int i = 0; i < 150 && !glass.IsBroken; i++) yield return wait;
                Require(glass.IsBroken && !body.gameObject.activeSelf,
                    $"{id} did not break from {height:F2} m, speed {glass.LastImpactSpeed:F2}, impulse {glass.LastImpactImpulse:F2}.");
                int contacts = rig.World.GlassShards.Count - previous;
                bool available = slot.IsAvailable;
                bool picked = bootstrap.TryPickUpCabinetItem(id, screen, out reason);
                Checks.Add($"{id} drop {height:F2} m, {glass.profile.shards.Length} shards, native={contacts}, available={available}, refill={picked}");
                Require(contacts == 0 && rig.World.ShardLiquidProxies.Count == 0, "Debris registered for collision.");
                var pieces = rig.World.GetComponentsInChildren<SpriteRenderer>()
                    .Where(s => s.name == "Falling glass" && s.enabled && s.sprite != null).ToArray();
                Require(pieces.Length >= glass.profile.shards.Length &&
                    pieces.All(s => s.GetComponent<Rigidbody2D>() == null && s.GetComponent<Collider2D>() == null),
                    id + " did not produce collision-free artwork.");
                Require(available && picked && !slot.IsAvailable, id + " refill unavailable: " + reason);
                var fresh = rig.Interactor.Held;
                if (filled)
                {
                    yield return wait;
                    rig.Liquid.ReadbackNow();
                    Require(rig.Liquid.VolumeIn(oldId) == 0 && rig.Liquid.VolumeIn(fresh.Id) == 0,
                        "Broken glass or its refill retained spilled contents.");
                    Checks.Add("10 ml in the falling hurricane glass, no stale liquid ownership after break and refill");
                }
                Require(fresh.Id != oldId && !fresh.GetComponent<FluidExperimentBreakableGlass>().IsBroken
                    && fresh.isActiveAndEnabled && fresh.IsHeld && rig.Liquid.IngredientsIn(fresh.Id).Count == 0,
                    id + " refill did not receive a fresh, empty vessel ID.");
                Require(session.Supply.TryReturnTool(out reason), reason);
                if (n == 0)
                {
                    for (int i = 0; i < 60 && !pieces.Any(s => s.transform.position.y < table.min.y); i++)
                        yield return wait;
                    Require(pieces.Any(s => s.transform.position.y < table.min.y), "Glass debris stayed on the worktop.");
                }
            }
            for (int i = 0; i < 170 && rig.World.GetComponentsInChildren<SpriteRenderer>().Any(s => s.name == "Falling glass"); i++)
                yield return wait;
            Require(!rig.World.GetComponentsInChildren<SpriteRenderer>().Any(s => s.name == "Falling glass"),
                "Glass debris did not retire.");
            Checks.Add("short drop preserved glass, high drops refilled all cabinet slots and debris drained through the table");
        }
    }
}
#endif
