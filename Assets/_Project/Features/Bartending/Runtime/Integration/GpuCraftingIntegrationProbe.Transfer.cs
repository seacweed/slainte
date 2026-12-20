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
        private IEnumerator CheckPhysicsTransfer(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string log = "Logs/PhysicsTransfer.txt";
            Directory.CreateDirectory("Logs");
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            bool suspended = world.SimulationSuspended;
            int failures = 0;
            File.WriteAllText(log, $"Scale={session.Supply.DeployedScale:F2} radius={liquid.Radius:F4}\n");
            void Log(string line) => File.AppendAllText(log, line + "\n");
            Vector2 Rim(FluidExperimentBody body)
            {
                var path = body.LiquidInteriorPath;
                return (path[0] + path[path.Length - 1]) * .5f;
            }
            FluidExperimentBody Spawn(FluidExperimentBody prefab, string id, float x)
            {
                var body = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, id));
                // Fix the bench position for repeatable targeting. Held changes only
                // on pickup so the real receiver and bottle collision policies apply.
                body.Body.bodyType = RigidbodyType2D.Kinematic;
                body.Teleport(new Vector2(x, rig.environment.table.bounds.max.y + body.Position.y - body.SolidBounds.min.y + .02f), 0);
                return body;
            }
            void Tick(int count)
            {
                world.SimulationSuspended = false;
                for (int i = 0; i < count; i++) world.TickLiquid(.02f);
                world.SimulationSuspended = true;
            }
            foreach (var kind in new[] { LabItemKind.Jigger, LabItemKind.Shaker })
            foreach (bool fixedPivot in new[] { false, true })
            foreach (int dose in fixedPivot && kind == LabItemKind.Jigger ? new[] { 16, 8 } : new[] { 16 })
            foreach (int sign in new[] { 1, -1 })
            {
                liquid.ResetSimulation();
                string id = kind == LabItemKind.Jigger ? "tool_jigger" : "tool_cobbler_shaker";
                var source = Spawn(session.Supply.FindBody(kind), id, rect.center.x + sign * 1.6f);
                var receiver = Spawn(session.Supply.FindBody(LabItemKind.Glass, "rock"), "glass_rock", rect.center.x);
                var prefab = rig.catalog.entries.First(e => e?.ingredient != null && e.ingredient.id == juice.item.id)
                    .prefab.GetComponent<FluidExperimentBody>();
                var bottle = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, juice.item.id));
                try
                {
                    string mode = fixedPivot ? "fixed170" : "centered140";
                    Log($"{kind} direction={sign} {mode} dose={dose}");
                    if (kind == LabItemKind.Shaker) source.SetShakerClosure(FluidExperimentShakerClosure.Open);
                    // Actual emitter, metered supply, no Fill, transfer API or particle edits.
                    bottle.ResetSupply(dose, 0);
                    bottle.SetHeld(true);
                    float angle = Vector2.SignedAngle(bottle.ExitDirectionLocal, Vector2.down);
                    void Pose(FluidExperimentBody body, Vector2 pos, float tilt)
                    {
                        body.SetHeldPose(pos, tilt);
                        body.ApplyHeldPose();
                    }
                    Pose(bottle, bottle.Position, angle);
                    // NozzleAt uses the captured tick angle, not the live Rigidbody angle.
                    bottle.SynchronizeHistory();
                    Vector2 nozzle = source.LocalToWorld(Rim(source)) + Vector2.up * .24f;
                    Pose(bottle, bottle.Position + nozzle - bottle.NozzleAt(1), angle);
                    bottle.SynchronizeHistory();
                    Physics2D.SyncTransforms();
                    Log($"bottle nozzle error={(bottle.NozzleAt(1) - nozzle).magnitude:F4}");
                    Tick(90);
                    float emitted = dose - bottle.remainingMl;
                    bottle.gameObject.SetActive(false);
                    void Report(string phase)
                    {
                        liquid.ReadbackNow();
                        var ledger = liquid.Ledger.Total;
                        float free = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == 0).Sum(p => p.VolumeMl);
                        Log($"{phase} emitted={emitted:F2} source={liquid.VolumeIn(source.Id):F2} received={liquid.VolumeIn(receiver.Id):F2} "
                            + $"free={free:F2} retired={ledger.RetiredMl:F2} generated={ledger.GeneratedMl:F2} "
                            + $"pending={ledger.GpuPendingMl:F2} error={ledger.ConservationErrorMl:F4}");
                    }
                    Report("supplied");
                    if (kind == LabItemKind.Shaker)
                    {
                        source.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                        Tick(8);
                        Report("sealed");
                        source.SetShakerClosure(FluidExperimentShakerClosure.Straining);
                        Tick(8);
                        Report("straining");
                    }
                    float filled = liquid.VolumeIn(source.Id);
                    float initial = liquid.VolumeIn(receiver.Id);
                    var left = receiver.LocalToWorld(receiver.LiquidInteriorPath.First());
                    var right = receiver.LocalToWorld(receiver.LiquidInteriorPath.Last());
                    Vector2 rim = (left + right) * .5f;
                    float halfWidth = Mathf.Abs(left.x - right.x) * .5f;
                    var input = rig.Interactor;
                    if (fixedPivot) Require(input.Pick(source, source.Position), "Transfer tool pickup failed.");
                    else source.SetHeld(true);
                    Vector2 outlet = Rim(source);
                    Vector2 start = source.Position;
                    Vector2 lift = rim + Vector2.up * 1.1f - source.PointAt(outlet, Vector2.zero, 0);
                    if (fixedPivot)
                    {
                        Vector2 anchor = rim + Vector2.up * .27f
                            - source.PointAt(outlet - source.rotationPivotLocal, Vector2.zero, sign * 170f);
                        lift = anchor - source.PointAt(source.rotationPivotLocal, Vector2.zero, 0);
                    }
                    // Particle slots are stable because all bottle emissions have stopped.
                    // Compare source-local mouth crossing with receiver-world crossing.
                    var previous = liquid.Snapshot.Select(p => p.Position).ToArray();
                    var owner = liquid.Snapshot.Select(p => p.VesselId).ToArray();
                    var local = liquid.Snapshot.Select(p => p.VesselId == source.Id ? source.WorldToLocal(p.Position) : Vector2.zero).ToArray();
                    var crossed = new bool[previous.Length];
                    var fromTool = owner.Select(idInSlot => idInSlot == source.Id).ToArray();
                    float lipHalf = Vector2.Distance(source.LiquidInteriorPath.First(), source.LiquidInteriorPath.Last()) * .5f;
                    int exits = 0, suspect = 0, hits = 0, grazes = 0, misses = 0, caught = 0, lost = 0;
                    float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
                    void Trace()
                    {
                        liquid.ReadbackNow();
                        var particles = liquid.Snapshot;
                        for (int i = 0; i < particles.Length; i++)
                        {
                            var p = particles[i];
                            if (p.Active == 0) continue;
                            var a = previous[i];
                            var b = previous[i] = p.Position;
                            uint was = owner[i];
                            owner[i] = p.VesselId;
                            if (was == source.Id || p.VesselId == source.Id)
                            {
                                var prior = local[i];
                                var now = local[i] = source.WorldToLocal(b);
                                if (was == source.Id && p.VesselId != source.Id)
                                {
                                    exits++;
                                    float x = Mathf.Lerp(prior.x, now.x, Mathf.InverseLerp(prior.y, now.y, outlet.y));
                                    if (now.y < outlet.y - .001f || Mathf.Abs(x - outlet.x) > lipHalf + .001f)
                                    {
                                        if (suspect++ < 3) Log($"  check exit slot={i} local={prior.ToString("F3")} -> {now.ToString("F3")} lip={outlet.ToString("F3")}");
                                    }
                                }
                            }
                            // Exclude drops already spilled by the bottle before lifting the tool.
                            if (p.VesselId == source.Id) fromTool[i] = true;
                            if (!fromTool[i]) continue;
                            if (p.VesselId == receiver.Id && was != receiver.Id) caught++;
                            if (p.VesselId != receiver.Id && was == receiver.Id) lost++;
                            if (crossed[i] || p.VesselId == source.Id || a.y <= rim.y || b.y > rim.y) continue;
                            float offset = Mathf.Lerp(a.x, b.x, (a.y - rim.y) / (a.y - b.y)) - rim.x;
                            if (Mathf.Abs(offset) <= halfWidth - liquid.Radius) hits++;
                            else if (Mathf.Abs(offset) <= halfWidth + liquid.Radius) grazes++;
                            else misses++;
                            minX = Mathf.Min(minX, offset);
                            maxX = Mathf.Max(maxX, offset);
                            crossed[i] = true;
                        }
                    }
                    for (int i = 1; i <= 36; i++)
                    {
                        Pose(source, Vector2.Lerp(start, lift, Mathf.SmoothStep(0, 1, i / 36f)), 0);
                        Tick(1);
                        Trace();
                    }
                    Report("lift");
                    Log($"lift exits={exits} suspect={suspect}");
                    float beforeTilt = liquid.VolumeIn(source.Id);
                    if (fixedPivot) input.BeginRotation();
                    for (int i = 1; i <= 36; i++)
                    {
                        float t = Mathf.SmoothStep(0, 1, i / 36f);
                        if (fixedPivot)
                        {
                            input.RotateBy(sign * 170 * t - source.HeldAngle);
                            source.ApplyHeldPose();
                        }
                        else
                        {
                            float tilt = sign * 140 * t;
                            Vector2 goal = rim + Vector2.up * Mathf.Lerp(1.1f, .27f, t);
                            Pose(source, goal - source.PointAt(outlet, Vector2.zero, tilt), tilt);
                        }
                        Tick(1);
                        Trace();
                    }
                    Report("tilted");
                    for (int i = 0; i < 20; i++) { Tick(1); Trace(); }
                    for (int i = 0; i < 15; i++) { Tick(4); Trace(); }
                    Report("settled");
                    var total = liquid.Ledger.Total;
                    float received = liquid.VolumeIn(receiver.Id);
                    float residual = liquid.VolumeIn(source.Id);
                    var aim = source.LocalToWorld(outlet) - rim;
                    string span = hits + grazes + misses == 0 ? "none" : $"[{minX:F3},{maxX:F3}]";
                    Log($"outlet={aim.ToString("F3")} rimHalf={halfWidth:F3} exits={exits} suspect={suspect} "
                        + $"crossingX={span} inside={hits} edge={grazes} outside={misses} caught={caught} lost={lost}");
                    if (residual > 0)
                        Log("remaining local: " + string.Join(" ", liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == source.Id)
                            .Take(5).Select(p => source.WorldToLocal(p.Position).ToString("F3"))));
                    // 16 ml intentionally challenges the small jigger. The 8 ml measure
                    // and the fully inverted strainer must deliver the entire dose.
                    bool fullDose = fixedPivot && (dose == 8 || kind == LabItemKind.Shaker);
                    bool ok = Mathf.Abs(emitted - dose) < .01f && filled > 1 && initial < .01f && beforeTilt > 1
                        && residual + 1 < beforeTilt && received > 1 && caught > 0 && lost == 0 && suspect == 0
                        && (!fullDose || (Mathf.Abs(filled - dose) < .01f && Mathf.Abs(received - dose) < .01f))
                        && System.Math.Abs(liquid.IngredientVolumeIn(receiver.Id, juice.item) - received) < .01
                        && System.Math.Abs(total.GeneratedMl - emitted) < .01 && System.Math.Abs(total.ConservationErrorMl) < .01;
                    if (!ok) failures++;
                    Log($"{(ok ? "PASS" : "FAIL")} {kind} {sign} {mode} {dose}ml: {filled:F1} -> {beforeTilt:F1} -> {received:F1} ml");
                }
                finally
                {
                    if (rig.Interactor.Held == source) rig.Interactor.ReleaseWithVelocity(Vector2.zero);
                    foreach (var body in new[] { bottle, source, receiver })
                    {
                        body.gameObject.SetActive(false);
                        Destroy(body.gameObject);
                    }
                    liquid.ResetSimulation();
                    world.SimulationSuspended = suspended;
                }
                yield return null;
            }
            Require(failures == 0, $"Vessel transfer failed in {failures} cases. See {log}");
            Checks.Add("Bottle to jigger/strainer to rocks glass, both tilt directions, ingredient and volume ledger");
        }
    }
}
#endif
