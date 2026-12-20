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
        // Match the dispenser's initial velocity and alternating spin, while
        // keeping the release point fixed and the session's ice stock intact.
        private static FluidExperimentBody DropProbeIce(FluidExperimentRuntimeRig rig, Vector2 position, int index)
        {
            var dispenser = rig.World.Dispenser;
            var cube = rig.Spawn(dispenser.icePrefab, position);
            cube.MarkPlaced();
            cube.Teleport(position, 0);
            cube.Body.linearVelocity = Vector2.down * Mathf.Max(.1f, dispenser.exitSpeed);
            cube.Body.angularVelocity = index % 2 == 0 ? 18 : -18;
            return cube;
        }

        private IEnumerator CheckPhysicsIce(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string file = "Logs/PhysicsIce.txt";
            Directory.CreateDirectory("Logs");
            var rig = session.Rig;
            var world = rig.World;
            var gpu = rig.Liquid;
            var original = gpu.iceLiquidMode;
            bool suspended = world.SimulationSuspended;
            var lines = new List<string> { $"production={original} scale={session.Supply.DeployedScale:F2} radius={gpu.Radius:F4} dt={Time.fixedDeltaTime:F4} exit={world.Dispenser.exitSpeed:F3}" };
            var wait = new WaitForFixedUpdate();
            var prefab = session.Supply.FindBody(LabItemKind.Glass, "highball");
            var alternate = original == FluidExperimentIceLiquidMode.Colliding
                ? FluidExperimentIceLiquidMode.NonColliding : FluidExperimentIceLiquidMode.Colliding;
            var failures = new List<string>();
            foreach (var mode in new[] { original, alternate })
            {
                var cubes = new List<FluidExperimentBody>();
                var cup = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "glass_highball"));
                try
                {
                    world.SimulationSuspended = false;
                    gpu.ResetSimulation();
                    gpu.iceLiquidMode = mode;
                    cup.Body.bodyType = RigidbodyType2D.Kinematic;
                    cup.Teleport(new Vector2(rect.center.x, rig.environment.table.bounds.max.y +
                        cup.Position.y - cup.SolidBounds.min.y + .03f), 0);
                    Physics2D.SyncTransforms();
                    Vector2[] contour = cup.LiquidInteriorPath;
                    Vector2 lip = cup.LocalToWorld((contour[0] + contour[contour.Length - 1]) * .5f);
                    var filled = gpu.Fill(cup, juice.item, 80);
                    for (int i = 0; i < 40; i++) yield return wait;
                    gpu.ReadbackNow();
                    var before = gpu.VolumeIn(cup.Id);
                    float level = gpu.Snapshot.Where(p => p.Active != 0 && p.VesselId == cup.Id)
                        .Select(p => p.Position.y).DefaultIfEmpty(cup.SolidBounds.min.y).Max();
                    lines.Add($"mode={mode} queued={filled:F2} initial={before:F2} liquidY={level:F3} lipY={lip.y:F3} bounds={cup.SolidBounds.size}");
                    Require(before > 0, "Empty highball in ice probe.");
                    float wall = 0, pair = 0, speed = 0, lateSpeed = 0, fluidSpeed = 0, rise = 0;
                    int contacts = 0, wallContacts = 0, maxInside = 0, inside = 0, invalid = 0;
                    float minRetained = before;
                    double maxLedgerError = 0;
                    for (int frame = 0; frame < 160; frame++)
                    {
                        if (frame % 22 == 0 && frame < 66)
                        {
                            var cube = DropProbeIce(rig, lip + Vector2.up * .65f +
                                Vector2.right * (cubes.Count - 1) * .055f, cubes.Count);
                            cubes.Add(cube);
                            lines.Add($"drop={frame} scale={cube.transform.lossyScale} size={cube.IceBuoyancyBounds.size}");
                        }
                        yield return wait;
                        float current = 0;
                        for (int i = 0; i < cubes.Count; i++)
                        {
                            var ice = cubes[i];
                            if (ice == null) continue;
                            float v = ice.Body.linearVelocity.magnitude;
                            if (float.IsNaN(v) || float.IsInfinity(v)) invalid++;
                            current = Mathf.Max(current, v);
                            foreach (var a in ice.solidColliders)
                            for (int j = -1; j < i; j++)
                            {
                                var other = j < 0 ? cup : cubes[j];
                                if (other == null) continue;
                                foreach (var b in other.solidColliders)
                                {
                                    if (!a.enabled || !b.enabled || a.isTrigger || b.isTrigger) continue;
                                    var d = a.Distance(b);
                                    if (!d.isValid) continue;
                                    if (j < 0)
                                    {
                                        wall = Mathf.Max(wall, -d.distance);
                                        if (a.IsTouching(b)) wallContacts++;
                                    }
                                    else
                                    {
                                        pair = Mathf.Max(pair, -d.distance);
                                        if (a.IsTouching(b)) contacts++;
                                    }
                                }
                            }
                        }
                        speed = Mathf.Max(speed, current);
                        if (frame >= 130) lateSpeed = Mathf.Max(lateSpeed, current);
                        if (frame % 4 != 3) continue;
                        gpu.ReadbackNow();
                        minRetained = Mathf.Min(minRetained, gpu.VolumeIn(cup.Id));
                        maxLedgerError = System.Math.Max(maxLedgerError, System.Math.Abs(gpu.Ledger.Total.ConservationErrorMl));
                        inside = 0;
                        float high = level;
                        foreach (var p in gpu.Snapshot)
                        {
                            if (p.Active == 0) continue;
                            high = Mathf.Max(high, p.Position.y);
                            float v = p.Velocity.magnitude;
                            if (float.IsNaN(v) || float.IsInfinity(v)) invalid++;
                            fluidSpeed = Mathf.Max(fluidSpeed, v);
                            foreach (var ice in cubes)
                                if (ice != null && ice.solidColliders[0].OverlapPoint(p.Position)) { inside++; break; }
                        }
                        rise = Mathf.Max(rise, high - level);
                        maxInside = Mathf.Max(maxInside, inside);
                        if (frame < 80 || frame % 20 == 19)
                            lines.Add($"tick={frame + 1} v={current:F3} highY={high:F3} inside={inside} ml={gpu.VolumeIn(cup.Id):F2} y=" +
                                string.Join(",", cubes.Select(c => c == null ? "gone" : c.Position.y.ToString("F3"))));
                    }
                    int retained = cubes.Count(c => c != null && c.ContainingVesselId == cup.Id);
                    foreach (var cube in cubes)
                    {
                        if (cube == null) continue;
                        bool wet = gpu.TrySampleGarnishFlow(cube, out var flow, out float submerged);
                        lines.Add($"end y={cube.Position.y:F3} wet={wet} submerged={submerged:F3} " +
                            $"flow={flow.magnitude:F3} slip={(flow - cube.Body.linearVelocity).magnitude:F3}");
                    }
                    lines.Add($"summary {mode} retained={retained}/3 ml={before:F2}->{gpu.VolumeIn(cup.Id):F2} total={gpu.SnapshotTotalMl:F2} " +
                        $"minInCup={minRetained:F2} retired={gpu.Ledger.Total.RetiredMl:F2} maxLedgerError={maxLedgerError:F4} " +
                        $"wallContacts={wallContacts} pairContacts={contacts} wallDepth={wall:F4} pairDepth={pair:F4} " +
                        $"insidePeak={maxInside} insideEnd={inside} peakSpeed={speed:F3} lateSpeed={lateSpeed:F3} fluidSpeed={fluidSpeed:F3} rise={rise:F3} invalid={invalid}");
                    Require(invalid == 0 && maxLedgerError < .01, "Non-finite ice motion or liquid volume mismatch.");
                    if (mode == original)
                    {
                        if (mode != FluidExperimentIceLiquidMode.Colliding || maxInside > 0)
                            failures.Add($"Liquid crossed production ice: mode={mode}, peak={maxInside}, end={inside}.");
                        if (Mathf.Abs(before - 80) > .01f || Mathf.Abs(gpu.VolumeIn(cup.Id) - before) > .01f ||
                            Mathf.Abs(gpu.SnapshotTotalMl - before) > .01f)
                            failures.Add("Highball did not retain the 80 ml charge.");
                        if (retained != 3 || contacts == 0 || rise <= gpu.Radius || lateSpeed >= speed)
                            failures.Add("Expected three retained cubes, mutual contact, displaced surface and decaying speed.");
                    }
                }
                finally
                {
                    foreach (var body in cubes.Append(cup))
                    {
                        if (body == null) continue;
                        body.gameObject.SetActive(false);
                        Destroy(body.gameObject);
                    }
                    gpu.ResetSimulation();
                    gpu.iceLiquidMode = original;
                    world.SimulationSuspended = suspended;
                    File.WriteAllLines(file, lines);
                }
                yield return null;
            }
            var assembly = CheckIceShaker(session, juice, rect, lines);
            while (assembly.MoveNext()) yield return assembly.Current;
            Require(failures.Count == 0, string.Join(" ", failures) + " See " + file);
            Checks.Add("Three dispenser-speed ice cubes displaced liquid without particle penetration or loss of the 80 ml charge");
        }

        // Use the normal fixed-step loop here. Calling TickLiquid alone would leave
        // the rigid ice frozen while the GPU responds to the moving shaker.
        private IEnumerator CheckIceShaker(GpuCraftingSession session, LiquorBottleDef juice, Rect rect, List<string> lines)
        {
            const int ml = 40;
            var rig = session.Rig;
            var world = rig.World;
            var gpu = rig.Liquid;
            bool suspended = world.SimulationSuspended;
            var wait = new WaitForFixedUpdate();
            var prefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "tool_cobbler_shaker"));
            var cubes = new List<FluidExperimentBody>();
            float peakIce = 0, peakLiquid = 0, maxError = 0;
            int escaped = 0, inside = 0, lastOverlap = 0, diagnostics = 0;
            void Move(FluidExperimentShakerPart part, bool attach, FluidExperimentShakerClosure closure)
            {
                Require(part.TryPickUp(part.Position), "Ice shaker pickup failed: " + part.Role);
                Vector2 side = part == shaker.ShakerCap ? Vector2.left : Vector2.right;
                part.MoveToPointer(shaker.LocalToWorld(part.HomeLocalPosition + (attach ? Vector2.zero : 1.6f * side)));
                bool attached = part.TryAttach();
                if (!attached) part.Release(Vector2.zero);
                Require(attached == attach && shaker.ShakerClosure == closure, "Ice shaker closure failed: " + closure);
            }
            void Sample(string phase, bool record = true)
            {
                gpu.ReadbackNow();
                int retained = cubes.Count(c => c != null && c.ContainingVesselId == shaker.Id);
                int overlap = 0;
                float speed = 0;
                foreach (var p in gpu.Snapshot)
                {
                    if (p.Active == 0 || p.VesselId != shaker.Id) continue;
                    speed = Mathf.Max(speed, p.Velocity.magnitude);
                    foreach (var ice in cubes)
                    {
                        if (ice == null || !ice.solidColliders[0].OverlapPoint(p.Position)) continue;
                        overlap++;
                        if (diagnostics++ < 10)
                        {
                            var hull = ice.collisionProfile.solids[0].points;
                            var local = ice.WorldToLocal(p.Position);
                            float depth = FluidExperimentCollisionProfile.EdgeDistance(hull, local) * Mathf.Abs(ice.transform.lossyScale.x);
                            float wall = FluidExperimentCollisionProfile.EdgeDistance(shaker.LiquidInteriorPath,
                                shaker.WorldToLocal(p.Position)) * Mathf.Abs(shaker.transform.lossyScale.x);
                            lines.Add($"{phase} overlap polygon={FluidExperimentCollisionProfile.Contains(hull, local)} depth={depth:F4} wall={wall:F4} iceLocal={local:F3}");
                        }
                        break;
                    }
                }
                float volume = gpu.VolumeIn(shaker.Id);
                maxError = Mathf.Max(maxError, Mathf.Max(Mathf.Abs(volume - ml), Mathf.Abs(gpu.SnapshotTotalMl - ml)));
                peakLiquid = Mathf.Max(peakLiquid, speed);
                inside = Mathf.Max(inside, overlap);
                lastOverlap = overlap;
                if (retained != cubes.Count) escaped++;
                if (record || overlap > 0)
                    lines.Add($"shaker {phase} {shaker.ShakerClosure} ml={volume:F2} retained={retained}/2 inside={overlap} liquidSpeed={speed:F3}");
            }
            try
            {
                gpu.ResetSimulation();
                world.SimulationSuspended = false;
                shaker.Body.bodyType = RigidbodyType2D.Kinematic;
                Move(shaker.ShakerCap, false, FluidExperimentShakerClosure.Straining);
                Move(shaker.ShakerStrainer, false, FluidExperimentShakerClosure.Open);
                Require(Mathf.Abs(gpu.Fill(shaker, juice.item, ml) - ml) < .01f, "Ice shaker fill failed.");
                for (int i = 0; i < 40; i++) yield return wait;
                var path = shaker.LiquidInteriorPath;
                Vector2 lip = shaker.LocalToWorld((path[0] + path[path.Length - 1]) * .5f);
                for (int i = 0; i < 2; i++)
                {
                    cubes.Add(DropProbeIce(rig, lip + Vector2.up * .45f, i));
                    for (int step = 0; step < 32; step++) yield return wait;
                }
                Sample("loaded");
                Move(shaker.ShakerStrainer, true, FluidExperimentShakerClosure.Straining);
                yield return wait;
                Sample("strained");
                Move(shaker.ShakerCap, true, FluidExperimentShakerClosure.Closed);
                shaker.SetHeld(true);
                Vector2 center = shaker.Position;
                for (int tick = 1; tick <= 110; tick++)
                {
                    float wave = tick <= 60 ? Mathf.Sin(tick * Mathf.PI / 5f) : 0;
                    shaker.SetHeldPose(center + new Vector2(.20f, .15f) * wave, 0);
                    yield return wait;
                    foreach (var ice in cubes)
                        if (ice != null) peakIce = Mathf.Max(peakIce, ice.Body.linearVelocity.magnitude);
                    Sample("tick-" + tick, tick % 5 == 0);
                }
                shaker.SetHeld(false);
                shaker.Body.bodyType = RigidbodyType2D.Kinematic;
                Move(shaker.ShakerCap, false, FluidExperimentShakerClosure.Straining);
                Move(shaker.ShakerStrainer, false, FluidExperimentShakerClosure.Open);
                for (int step = 0; step < 10; step++) yield return wait;
                Sample("reopened");
                lines.Add($"shaker summary {gpu.iceLiquidMode} maxMlError={maxError:F3} outsideSamples={escaped} " +
                    $"insidePeak={inside} insideEnd={lastOverlap} iceSpeed={peakIce:F3} liquidSpeed={peakLiquid:F3}");
                Require(escaped == 0 && maxError < .01f && inside == 0 && float.IsFinite(peakIce) && float.IsFinite(peakLiquid),
                    "Ice shaker containment, velocity or volume failed. See Logs/PhysicsIce.txt");
                Checks.Add("Shaker with two ice cubes retained 40 ml through assembly, six cycles and reopening");
            }
            finally
            {
                foreach (var body in cubes.Append(shaker))
                {
                    if (body == null) continue;
                    body.gameObject.SetActive(false);
                    Destroy(body.gameObject);
                }
                gpu.ResetSimulation();
                world.SimulationSuspended = suspended;
                File.WriteAllLines("Logs/PhysicsIce.txt", lines);
            }
            yield return null;
        }
    }
}
#endif
