#if UNITY_EDITOR
using System.Collections;
using System.IO;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckShakeRendering(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string log = "Logs/ShakeRendering.txt";
            Directory.CreateDirectory("Logs");
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            var camera = rig.inputCamera;
            var target = camera.targetTexture;
            var prefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "tool_cobbler_shaker"));
            var profile = shaker.collisionProfile;
            bool suspended = world.SimulationSuspended;
            float oldAlpha = liquid.ImprovedSurfaceInterpolationOverride;
            var block = new MaterialPropertyBlock();
            RenderTexture owner = null;
            Matrix4x4 display = default;
            Vector3 pivot = default;
            float fraction = 0;
            int frame = -1, samples = 0, worst = 0, failures = 0;
            File.WriteAllText(log, $"Camera {target.width}x{target.height}, scale={shaker.transform.lossyScale.x:F4}\n");

            // Capture the *rendered* body matrix here. By the next coroutine update,
            // Unity may have completed another fixed tick or interpolated a falling body.
            void RememberFrame(ScriptableRenderContext context, Camera rendered)
            {
                if (rendered != camera) return;
                display = shaker.transform.worldToLocalMatrix;
                pivot = camera.WorldToViewportPoint(shaker.transform.position);
                fraction = liquid.ImprovedSurfaceInterpolation;
                frame = Time.frameCount;
                owner = null;
                if (!world.TryGetLiquidVisualOrder(shaker.Id, out int layer, out int order)) return;
                foreach (var renderer in liquid.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer.forceRenderingOff || renderer.sortingLayerID != layer || renderer.sortingOrder != order) continue;
                    renderer.GetPropertyBlock(block);
                    if (block.GetTexture("_SurfaceTex") is RenderTexture texture) { owner = texture; break; }
                }
            }
            // Include the actual exterior wall and lid, with a one-texel tolerance
            // for edge coverage, not a broad rectangular sprite bounding box.
            bool Inside(Vector2 p, Vector2[] path, float tolerance)
            {
                bool inside = false;
                var a = path[path.Length - 1];
                foreach (var b in path)
                {
                    Vector2 edge = b - a;
                    float t = Mathf.Clamp01(Vector2.Dot(p - a, edge) / Mathf.Max(1e-9f, edge.sqrMagnitude));
                    if ((p - a - t * edge).sqrMagnitude <= tolerance * tolerance) return true;
                    if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + edge.x * (p.y - a.y) / edge.y) inside = !inside;
                    a = b;
                }
                return inside;
            }
            Texture2D Crop(RenderTexture surface, out RectInt region)
            {
                int extent = Mathf.CeilToInt(3 * Mathf.Abs(shaker.transform.lossyScale.x) * surface.height / (2 * camera.orthographicSize));
                int cx = Mathf.RoundToInt(pivot.x * surface.width), cy = Mathf.RoundToInt(pivot.y * surface.height);
                int x = Mathf.Max(0, cx - extent), y = Mathf.Max(0, cy - extent);
                region = new RectInt(x, y, Mathf.Min(surface.width, cx + extent) - x, Mathf.Min(surface.height, cy + extent) - y);
                var pixels = new Texture2D(region.width, region.height, TextureFormat.RGBA32, false);
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = surface;
                    pixels.ReadPixels(new Rect(x, y, region.width, region.height), 0, 0);
                    pixels.Apply();
                }
                finally { RenderTexture.active = old; }
                return pixels;
            }
            void Scan(string label)
            {
                Require(owner != null && frame == liquid.LastRenderedSurfaceFrame, "Missing shaker liquid render layer: " + label);
                var mask = Crop(owner, out var area);
                var shot = Crop(target, out var scene);
                try
                {
                    var colors = mask.GetPixels32();
                    var composed = shot.GetPixels32();
                    Vector2 Local(float x, float y) => display.MultiplyPoint3x4(camera.ViewportToWorldPoint(
                        new Vector3((area.x + x + .5f) / owner.width, (area.y + y + .5f) / owner.height, pivot.z)));
                    var origin = Local(0, 0);
                    var dx = Local(1, 0) - origin;
                    var dy = Local(0, 1) - origin;
                    float margin = Mathf.Max(dx.magnitude, dy.magnitude);
                    int outside = 0, visible = 0, count = 0;
                    for (int i = 0; i < colors.Length; i++)
                    {
                        if (colors[i].a < 48) continue;
                        count++;
                        int x = i % area.width, y = i / area.width;
                        Vector2 p = origin + dx * x + dy * y;
                        if (Inside(p, profile.interior, margin) || Inside(p, profile.solids[0].points, margin)
                            || Inside(p, profile.lid, margin)) continue;
                        outside++;
                        // Color is only checked where this specific shaker contributed
                        // liquid. A red bottle or background sprite cannot trigger a leak.
                        var uv = new Vector3(((area.x + x + .5f) * target.width / owner.width - scene.x) / scene.width,
                            ((area.y + y + .5f) * target.height / owner.height - scene.y) / scene.height);
                        if (HasOrangeLiquidNear(composed, scene.width, scene.height, uv, 1)) visible++;
                    }
                    liquid.ReadbackNow();
                    float ml = liquid.VolumeIn(shaker.Id);
                    int escaped = liquid.Snapshot.Count(p => p.Active != 0 && p.VesselId != shaker.Id);
                    File.AppendAllText(log, $"{label} frame={frame} alpha={fraction:F3} ownerPixels={count} outside={outside} "
                        + $"visibleOutside={visible} ml={ml:F2} escaped={escaped}\n");
                    if (count == 0 || outside > 0 || escaped != 0 || Mathf.Abs(ml - 60) > .01f) failures++;
                    if (samples++ == 0 || outside > worst || label == "reverse" || label == "fall-2")
                    {
                        string file = outside > worst ? "worst" : label + "-" + Mathf.RoundToInt(fraction * 100);
                        File.WriteAllBytes($"Logs/ShakeRendering-{file}.png", shot.EncodeToPNG());
                    }
                    worst = Mathf.Max(worst, outside);
                }
                finally { Destroy(mask); Destroy(shot); }
            }
            try
            {
                RenderPipelineManager.endCameraRendering += RememberFrame;
                liquid.ResetSimulation();
                shaker.SetHeld(true);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                Require(liquid.Fill(shaker, juice.item, 60) > 59.99f, "Cannot fill open shaker.");
                world.SimulationSuspended = false;
                for (int i = 0; i < 80; i++) world.TickLiquid(.02f);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                for (int i = 0; i < 5; i++) world.TickLiquid(.02f);
                foreach (var pose in new[]
                {
                    ("still", 0f, 0f, 0f), ("slow", .025f, .012f, 0f),
                    ("fast", .31f, .08f, 0f), ("reverse", -.31f, -.08f, 0f),
                    ("up", -.31f, .4f, 0f), ("down", -.31f, -.22f, 0f),
                    ("rotate", -.16f, .08f, 28f), ("turnBack", .14f, .16f, -24f),
                    ("upright", 0f, .3f, 0f)
                })
                {
                    shaker.SetHeldPose(rect.center + new Vector2(pose.Item2, pose.Item3), pose.Item4);
                    shaker.ApplyHeldPose();
                    world.SimulationSuspended = false;
                    world.TickLiquid(.02f);
                    world.SimulationSuspended = true;
                    foreach (float alpha in new[] { 0f, .5f, 1f })
                    {
                        liquid.ImprovedSurfaceInterpolationOverride = alpha;
                        yield return null;
                        Scan(pose.Item1);
                    }
                }
                // A released shaker uses native Rigidbody interpolation. Let real physics and
                // camera frames advance together here instead of overriding just one clock.
                liquid.ImprovedSurfaceInterpolationOverride = -1;
                shaker.SetHeld(false);
                shaker.Body.linearVelocity = new Vector2(2, -5);
                world.SimulationSuspended = false;
                for (int i = 0; i < 6; i++)
                {
                    yield return null;
                    Scan("fall-" + i);
                }
                string summary = $"shaker {samples} rendered poses, max {worst} liquid texels outside, {failures} failed frames";
                File.AppendAllText(log, summary + "\n");
                Require(failures == 0, summary);
                Checks.Add(summary);
            }
            finally
            {
                RenderPipelineManager.endCameraRendering -= RememberFrame;
                liquid.ImprovedSurfaceInterpolationOverride = oldAlpha;
                shaker.gameObject.SetActive(false);
                Destroy(shaker.gameObject);
                liquid.ResetSimulation();
                world.SimulationSuspended = suspended;
            }
        }
    }
}
#endif
