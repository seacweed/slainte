#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckShakerAssembly(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string log = "Logs/ShakerAssembly.txt";
            Directory.CreateDirectory("Logs");
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            var camera = rig.inputCamera;
            var target = camera.targetTexture;
            var prefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "tool_cobbler_shaker"));
            var cap = shaker.ShakerCap;
            var strainer = shaker.ShakerStrainer;
            var errors = new List<string>();
            bool suspended = world.SimulationSuspended;
            float scale = Mathf.Abs(shaker.transform.lossyScale.y);
            File.WriteAllText(log, $"Scale={scale:F4}, local radius={liquid.Radius / scale:F4}, target={target.width}x{target.height}\n");
            void Log(string line) => File.AppendAllText(log, line + "\n");
            void Check(bool pass, string message)
            {
                if (pass) return;
                errors.Add(message);
                Log("FAIL " + message);
            }
            void Tick(int count)
            {
                world.SimulationSuspended = false;
                for (int i = 0; i < count; i++) world.TickLiquid(.02f);
                world.SimulationSuspended = true;
            }
            // Reach closure via the same part pickup/drop path as a drag, not by forcing flags.
            void MovePart(FluidExperimentShakerPart part, bool attach, FluidExperimentShakerClosure expected)
            {
                shaker.SetHeld(false);
                Require(part.TryPickUp(part.Position), $"Cannot pick up {part.Role}.");
                Vector2 offset = part == cap ? Vector2.left : Vector2.right;
                part.MoveToPointer(shaker.LocalToWorld(part.HomeLocalPosition + (attach ? Vector2.zero : offset * 1.6f)));
                bool snapped = part.TryAttach();
                if (!snapped) part.Release(Vector2.zero);
                Log($"{part.Role} attached={snapped}, closure={shaker.ShakerClosure}");
                Require(snapped == attach && shaker.ShakerClosure == expected && shaker.sealedVessel == shaker.HasCap,
                    "Unexpected shaker assembly state.");
                shaker.SetHeld(true);
            }
            // A particle center may be below the lid even though its radius overlaps the seal.
            var lid = shaker.collisionProfile.lid;
            float radius = liquid.Radius / scale;
            int Measure(int ml, string phase, bool settled = false)
            {
                liquid.ReadbackNow();
                var points = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == shaker.Id)
                    .Select(p => shaker.WorldToLocal(p.Position)).ToArray();
                var top = points.Where(p => p.y > -.25f || (Mathf.Abs(p.x) > .45f && p.y > -.35f)).ToArray();
                int inside = !shaker.HasCap ? 0 : points.Count(p =>
                    FluidExperimentCollisionProfile.Contains(lid, p)
                    || FluidExperimentCollisionProfile.EdgeDistance(lid, p) < radius - .001f);
                float center = points.Where(p => Mathf.Abs(p.x) < .2f).Select(p => p.y).DefaultIfEmpty(-2).Max();
                float side = points.Where(p => Mathf.Abs(p.x) >= .2f).Select(p => p.y).DefaultIfEmpty(-2).Max();
                float low = points.Select(p => p.y).DefaultIfEmpty(-2).Min();
                float volume = liquid.VolumeIn(shaker.Id);
                Log($"{ml}ml {phase} retained={volume:F2} n={points.Length} low={low:F3} centerTop={center:F3} sideTop={side:F3} "
                    + $"lid={inside} seam={top.Length} " + string.Join(" ", top.Take(5).Select(p => p.ToString("F3"))));
                Check(Mathf.Abs(volume - ml) < .01f && Mathf.Abs(liquid.SnapshotTotalMl - ml) < .01f,
                    $"{ml}ml {phase} volume mismatch.");
                if (settled)
                {
                    Check(top.Length == 0, $"{ml}ml {phase} liquid trapped in assembly.");
                    // Test for stuck liquid immediately. Allow the free surface to
                    // settle after the boundary changes before testing its height.
                    if (phase != "uncapped" && phase != "reopened")
                        Check(center > -2 && side > -2 && Mathf.Abs(side - center) <= 4 * radius,
                            $"{ml}ml {phase} free surface uneven.");
                }
                return inside;
            }
            // Compare the same pixels of the stationary closed shaker before/after shaking.
            Color32[] Capture(int ml, string phase)
            {
                Vector2 Pixel(Vector2 local) => Vector2.Scale(camera.WorldToViewportPoint(shaker.LocalToWorld(local)),
                    new Vector2(target.width, target.height));
                Vector2 from = Pixel(new Vector2(-.85f, -1.84f)), to = Pixel(new Vector2(.85f, 1.05f));
                int width = Mathf.Clamp(Mathf.RoundToInt(to.x - from.x), 1, target.width);
                int height = Mathf.Clamp(Mathf.RoundToInt(to.y - from.y), 1, target.height);
                int x = Mathf.Clamp(Mathf.RoundToInt(from.x), 0, target.width - width);
                int y = Mathf.Clamp(Mathf.RoundToInt(from.y), 0, target.height - height);
                var shot = new Texture2D(width, height, TextureFormat.RGBA32, false);
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    shot.ReadPixels(new Rect(x, y, width, height), 0, 0);
                    shot.Apply();
                    File.WriteAllBytes($"Logs/ShakerAssembly-{ml}-{phase}.png", shot.EncodeToPNG());
                    var pixels = shot.GetPixels32();
                    Check(pixels.Any(c => c.a > 32 && c.r > c.b * 1.25f), $"{ml}ml {phase} juice not visible.");
                    int start = Mathf.Clamp(Mathf.RoundToInt(Pixel(Vector2.down * .33f).y) - y, 0, height);
                    int end = Mathf.Clamp(Mathf.RoundToInt(Pixel(Vector2.up * .12f).y) - y, start, height);
                    return pixels.Skip(start * width).Take((end - start) * width).ToArray();
                }
                finally { RenderTexture.active = previous; Destroy(shot); }
            }
            try
            {
                foreach (int ml in new[] { 40, 60 })
                {
                    liquid.ResetSimulation();
                    MovePart(cap, false, FluidExperimentShakerClosure.Straining);
                    MovePart(strainer, false, FluidExperimentShakerClosure.Open);
                    Check(Mathf.Abs(liquid.Fill(shaker, juice.item, ml) - ml) < .01f, "Open fill failed.");
                    Tick(75);
                    Measure(ml, "open", true);
                    MovePart(strainer, true, FluidExperimentShakerClosure.Straining);
                    Tick(5);
                    Measure(ml, "strainer");
                    MovePart(cap, true, FluidExperimentShakerClosure.Closed);
                    Tick(5);
                    Measure(ml, "closed");
                    for (int i = 0; i < 4; i++) yield return null;
                    var before = Capture(ml, "closed");
                    int peak = 0;
                    for (int i = 1; i <= 100; i++)
                    {
                        float swing = Mathf.Sin(i * Mathf.PI / 5f);
                        Vector2 motion = i <= 50 ? new Vector2(.16f, 1.1f) : new Vector2(1.1f, .16f);
                        shaker.SetHeldPose(rect.center + motion * swing, 0);
                        shaker.ApplyHeldPose();
                        Tick(1);
                        if (i % 2 == 0) peak = Mathf.Max(peak, Measure(ml, $"shake-{i}"));
                    }
                    int progress = world.Cocktails.ShakePercent(shaker);
                    Log($"{ml}ml progress={progress}% peakLid={peak}");
                    Check(progress == 100 && liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == shaker.Id)
                        .All(p => (p.TechniqueFlags & (uint)CocktailTechnique.Shake) != 0), $"{ml}ml shake incomplete.");
                    Check(peak == 0, $"{ml}ml entered lid while shaking.");
                    Tick(100);
                    Measure(ml, "settled", true);
                    for (int i = 0; i < 4; i++) yield return null;
                    var after = Capture(ml, "settled");
                    int changed = before.Zip(after, (a, b) => b.r > b.b * 1.25f && b.r > a.r + 20).Count(v => v);
                    Log($"{ml}ml settled seam new orange pixels={changed}/{after.Length}");
                    Check(before.Length > 0 && before.Length == after.Length && changed == 0, $"{ml}ml seam render changed.");
                    MovePart(cap, false, FluidExperimentShakerClosure.Straining);
                    Tick(1);
                    Measure(ml, "uncapped", true);
                    MovePart(strainer, false, FluidExperimentShakerClosure.Open);
                    Tick(1);
                    Measure(ml, "reopened", true);
                    Tick(50);
                    Measure(ml, "open+1s", true);
                    for (int i = 0; i < 4; i++) yield return null;
                    Capture(ml, "reopened");
                    MovePart(strainer, true, FluidExperimentShakerClosure.Straining);
                    MovePart(cap, true, FluidExperimentShakerClosure.Closed);
                    Tick(5);
                    Measure(ml, "reassembled", true);
                }
                Require(errors.Count == 0, "Shaker assembly: " + string.Join("; ", errors));
                Checks.Add("shaker 40/60 ml drag-assembled, shaken to 100%, settled, reopened and reassembled without trapped particles or seam pixels");
                Log("PASS " + Checks.Last());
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
