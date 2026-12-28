#if UNITY_EDITOR
using System.Collections;
using System.IO;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private static float PourCotton(GpuCraftingSession session, FluidExperimentBody vessel,
            Rect rect, int ml, System.Action tick)
        {
            var rig = session.Rig;
            var cotton = rig.catalog.entries.First(e => e?.ingredient != null && e.ingredient.id == "item_1006")
                .prefab.GetComponent<FluidExperimentBody>();
            var bottle = rig.Spawn(cotton, rect.center, scale: session.Supply.GetShelfScale(cotton, "item_1006"));
            try
            {
                bottle.SetHeld(true);
                bottle.SetHeldPose(rect.center, 180);
                bottle.ApplyHeldPose();
                bottle.SynchronizeHistory();
                Vector2 lip = vessel.LocalToWorld(vessel.collisionProfile.mouth) + Vector2.up * .35f;
                bottle.SetHeldPose(bottle.Position + lip - bottle.NozzleAt(1), 180);
                bottle.ApplyHeldPose();
                bottle.SynchronizeHistory();
                bottle.ResetSupply(ml, 0);
                for (int step = 0; step < 105; step++) tick();
                return ml - bottle.remainingMl;
            }
            finally
            {
                bottle.gameObject.SetActive(false);
                Destroy(bottle.gameObject);
            }
        }

        // Exercise the real nozzle and ownership path. Filling the glass directly
        // would skip the jet that can drive particles into rows up the walls.
        private IEnumerator CheckGlassSurfaces(GpuCraftingSession session, Rect rect)
        {
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            bool suspended = world.SimulationSuspended;
            bool sfx = world.GameplaySfxEnabled;
            world.GameplaySfxEnabled = false;
            try
            {
                foreach (string id in new[] { "highball", "rock", "martini", "hurricane" })
                {
                    var prefab = session.Supply.FindBody(LabItemKind.Glass, id);
                    var glass = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "glass_" + id));
                    try
                    {
                        glass.SetHeld(true);
                        liquid.ResetSimulation();
                        int ml = id == "rock" || id == "highball" ? 40 : 20;
                        world.SimulationSuspended = false;
                        int ticks = 0, samples = 0;
                        float wallRise = 0;
                        float sent = PourCotton(session, glass, rect, ml, () =>
                        {
                            world.TickLiquid(.02f);
                            // The central jet can hollow out a highball yet leave a flat
                            // surface by the time the original settled check runs.
                            if (id != "highball" || ++ticks % 5 != 0 || ticks > 100) return;
                            liquid.ReadbackNow();
                            if (liquid.VolumeIn(glass.Id) < 15) return;
                            // Discard fast falling drops. Sample the second highest
                            // center in each band so a single splash cannot fail the test.
                            var bulk = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == glass.Id
                                    && p.Velocity.y > -1.5f)
                                .Select(p => p.Position).OrderByDescending(p => p.y).ToArray();
                            if (bulk.Length < 6) return;
                            float width = (bulk.Max(p => p.x) - bulk.Min(p => p.x)) / 6;
                            float mouth = glass.LocalToWorld(glass.collisionProfile.mouth).x;
                            var mid = bulk.Where(p => Mathf.Abs(p.x - mouth) < width).Take(2).ToArray();
                            var lhs = bulk.Where(p => p.x <= mouth - width).Take(2).ToArray();
                            var rhs = bulk.Where(p => p.x >= mouth + width).Take(2).ToArray();
                            if (mid.Length < 2 || lhs.Length < 2 || rhs.Length < 2) return;
                            wallRise += Mathf.Max(0, Mathf.Max(lhs[1].y, rhs[1].y) - mid[1].y) / (2 * liquid.Radius);
                            samples++;
                        });
                        if (id == "highball")
                        {
                            Require(samples >= 8, $"Only {samples} usable highball samples during pour.");
                            float mean = wallRise / samples;
                            Require(mean < 2.25f, $"Highball wall rise during pour: {mean:F2} diameters.");
                            Checks.Add($"highball pouring: mean wall rise {mean:F2} diameters in {samples} samples");
                        }
                        for (int step = 0; step < 100; ++step) world.TickLiquid(.02f);
                        liquid.ReadbackNow();
                        float retained = liquid.VolumeIn(glass.Id);
                        var points = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == glass.Id)
                            .Select(p => glass.WorldToLocal(p.Position)).ToArray();
                        Require(Mathf.Abs(sent - ml) < .01f && Mathf.Abs(retained - sent) < .01f && points.Length > 0,
                            $"{id} lost liquid: sent {sent}, retained {retained} ml.");
                        // Split the occupied width into thirds about the mouth so that a
                        // narrow V-shaped martini and a wide rock glass are both sampled.
                        float band = (points.Max(p => p.x) - points.Min(p => p.x)) / 6;
                        float x = glass.collisionProfile.mouth.x;
                        Require(band > 0 && points.Any(p => Mathf.Abs(p.x - x) < band)
                            && points.Any(p => p.x <= x - band) && points.Any(p => p.x >= x + band),
                            $"{id} missing liquid in one of the three surface bands.");
                        float center = points.Where(p => Mathf.Abs(p.x - x) < band).Max(p => p.y);
                        float left = points.Where(p => p.x <= x - band).Max(p => p.y);
                        float right = points.Where(p => p.x >= x + band).Max(p => p.y);
                        float diameter = 2 * liquid.Radius / Mathf.Abs(glass.transform.lossyScale.y);
                        string report = $"{id} Cotton {retained:F1} ml, left and right above center {(left - center) / diameter:F2}, {(right - center) / diameter:F2} particle diameters";
                        Require(Mathf.Max(left, right) - center <= 2 * diameter, "Wall accumulation: " + report);
                        Checks.Add(report);
                    }
                    finally
                    {
                        glass.gameObject.SetActive(false);
                        Destroy(glass.gameObject);
                    }
                    world.SimulationSuspended = true;
                    yield return null;
                }
            }
            finally
            {
                world.SimulationSuspended = suspended;
                world.GameplaySfxEnabled = sfx;
                liquid.ResetSimulation();
            }
        }

        private IEnumerator CheckShakerReview(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            var prefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "tool_cobbler_shaker"));
            var camera = rig.inputCamera;
            var target = camera.targetTexture;
            bool suspended = world.SimulationSuspended;
            const string log = "Logs/ShakerReview.txt";
            Directory.CreateDirectory("Logs");
            File.WriteAllText(log, $"Scale={shaker.transform.lossyScale.x:F3} radius={liquid.Radius:F4}\n");
            shaker.SetHeld(true);
            shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
            void Tick()
            {
                world.SimulationSuspended = false;
                world.TickLiquid(.02f);
                world.SimulationSuspended = true;
            }
            try
            {
                foreach (int ml in new[] { 20, 40, 50 })
                {
                    liquid.ResetSimulation();
                    float filled = ml == 40 ? PourCotton(session, shaker, rect, ml, Tick)
                        : liquid.Fill(shaker, juice.item, ml);
                    for (int step = 0; step < 100; ++step) Tick();
                    liquid.ReadbackNow();
                    for (int i = 0; i < 5; i++) yield return null;
                    var points = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == shaker.Id)
                        .Select(p => shaker.WorldToLocal(p.Position)).ToArray();
                    var middle = points.Where(p => Mathf.Abs(p.x) < .2f).ToArray();
                    var edges = points.Where(p => Mathf.Abs(p.x) >= .2f).ToArray();
                    float peak = points.Length == 0 ? -2 : points.Max(p => p.y);
                    float center = middle.Length == 0 ? -2 : middle.Max(p => p.y);
                    float edge = edges.Length == 0 ? -2 : edges.Max(p => p.y);
                    var report = $"Open shaker {ml} ml: fill={filled:F1}, retained={liquid.VolumeIn(shaker.Id):F1}, particles={points.Length}, center={middle.Length}, peak={peak:F3}, centerTop={center:F3}, edgeTop={edge:F3}";
                    Checks.Add(report);
                    File.AppendAllText(log, report + "\n");
                    var uv = camera.WorldToViewportPoint(shaker.Position);
                    int width = Mathf.Min(360, target.width), height = Mathf.Min(460, target.height);
                    var shot = new Texture2D(width, height, TextureFormat.RGBA32, false);
                    var previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        shot.ReadPixels(new Rect(Mathf.Clamp(Mathf.RoundToInt(uv.x * target.width) - width / 2, 0, target.width - width),
                            Mathf.Clamp(Mathf.RoundToInt(uv.y * target.height) - height / 2, 0, target.height - height), width, height), 0, 0);
                        shot.Apply();
                        if (ml == 40) File.WriteAllBytes($"Logs/ShakerReview-{ml}.png", shot.EncodeToPNG());
                    }
                    finally { RenderTexture.active = previous; Destroy(shot); }
                    Require(Mathf.Abs(filled - ml) < .01f && Mathf.Abs(liquid.VolumeIn(shaker.Id) - filled) < .01f,
                        "Shaker fill lost volume. " + report);
                    // Compare the settled free surface against two particle diameters, in local space.
                    float tolerance = 4 * liquid.Radius / Mathf.Abs(shaker.transform.lossyScale.y);
                    Require(middle.Length > 0 && edges.Length > 0 && Mathf.Abs(edge - center) <= tolerance,
                        "Shaker liquid remained piled along the walls. " + report);
                }
                var overlay = FindFirstObjectByType<BartendingInteractionOverlay>();
                Require(overlay != null && world.Cocktails != null, "Missing shaker overlay or technique tracker.");
                void ExpectLabel(int percentage)
                {
                    Require(overlay.TryGetGpuVesselContentsText(shaker, out string text), "Missing shaker label.");
                    File.AppendAllText(log, $"Shake {percentage}%: {text.Replace('\n',' ')}\n");
                    Require(percentage < 0 ? !text.Contains("셰이킹") : text.Contains($"셰이킹</b>  {percentage}%"),
                        "Incorrect shaker progress: " + text);
                }
                void Move(int steps)
                {
                    for (int i = 0; i < steps; i++)
                    {
                        shaker.SetHeldPose(rect.center + Vector2.right * (i % 2 == 0 ? .045f : -.045f), 0);
                        shaker.ApplyHeldPose();
                        Tick();
                    }
                }
                liquid.ResetSimulation();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Require(liquid.Fill(shaker, juice.item, 10) >= 9.99f, "Cannot fill shaker for shake test.");
                Tick();
                liquid.ReadbackNow();
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(0);
                Move(18);
                int progress = world.Cocktails.ShakePercent(shaker);
                Require(progress > 0 && progress < 100, $"Unexpected shake progress: {progress}%.");
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(progress);
                for (int i = 0; i < 150; i++) Tick();
                world.Cocktails.ObserveTechniques(0);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(progress);
                Move(12);
                int resumed = world.Cocktails.ShakePercent(shaker);
                Require(resumed > progress && resumed < 100, $"Shake did not resume: {progress}% -> {resumed}%.");

                // Even a quick release must start a new stroke without losing the batch.
                shaker.SetHeld(false);
                Tick();
                shaker.SetHeld(true);
                Move(1);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(resumed);
                Move(18);
                int nearEnd = world.Cocktails.ShakePercent(shaker);
                Require(nearEnd >= 85 && nearEnd < 100, $"Unexpected shake progress before second pause: {nearEnd}%.");
                for (int i = 0; i < 100; ++i) Tick();
                for (int i = 0; i < 10; ++i)
                {
                    shaker.SetHeldPose(shaker.Position + Vector2.right * .06f, 0);
                    shaker.ApplyHeldPose();
                    Tick();
                }
                liquid.ReadbackNow();
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(nearEnd);
                Require((world.Cocktails.CompletedTechniquesIn(shaker) & CocktailTechnique.Shake) == 0,
                    "One-way travel after a pause incorrectly completed shaking.");
                Move(12);
                liquid.ReadbackNow();
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(100);
                Require(liquid.VolumeIn(shaker.Id) > 0 && liquid.Snapshot
                    .Where(p => p.Active != 0 && p.VesselId == shaker.Id)
                    .All(p => (p.TechniqueFlags & (uint)CocktailTechnique.Shake) != 0),
                    "Shake display reached 100% without marking the liquid.");
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(-1);
                Checks.Add($"shaker label 0 -> {progress}% held 3s -> {resumed}% retained on re-grip -> "
                    + $"{nearEnd}% held 2s and during one-way travel -> 100% with GPU shake flags, hidden when open");

                liquid.ResetSimulation();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Require(world.Cocktails.ShakePercent(shaker) == 0, "Stale shake progress after simulation reset.");
                Require(liquid.Fill(shaker, juice.item, 10) >= 9.99f, "Cannot refill shaker for ingredient test.");
                Tick();
                Move(18);
                int beforeAddition = world.Cocktails.ShakePercent(shaker);
                Require(beforeAddition > 0 && beforeAddition < 100, "Missing partial shake before refill.");
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                Tick();
                Require(world.Cocktails.ShakePercent(shaker) == beforeAddition, "Opening lost partial shake progress.");
                Require(liquid.Fill(shaker, juice.item, 5) >= 4.99f, "Missing fresh liquid in shaker.");
                Tick();
                liquid.ReadbackNow();
                Require(liquid.VolumeIn(shaker.Id) >= 14.99f, "Fresh liquid did not enter the shaker.");
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(0);
                Move(8);
                int restarted = world.Cocktails.ShakePercent(shaker);
                Require(restarted > 0 && restarted < beforeAddition, "Stale partial shake after adding fresh liquid.");
                yield return new WaitForSecondsRealtime(.15f);
                ExpectLabel(restarted);
                Checks.Add($"shake paused at {beforeAddition}% -> add 5 ml -> 0% -> {restarted}% after resuming");
            }
            finally
            {
                shaker.gameObject.SetActive(false);
                Destroy(shaker.gameObject);
                liquid.ResetSimulation();
                world.SimulationSuspended = suspended;
            }
        }
    }
}
#endif
