#if UNITY_EDITOR
using System.Collections;
using System.IO;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckPhysicsMotion(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string log = "Logs/PhysicsMotion.txt";
            const float dt = .02f;
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            bool suspended = world.SimulationSuspended;
            Directory.CreateDirectory("Logs");
            File.WriteAllText(log, $"dt={dt} radius={liquid.Radius} shear={liquid.settings.cohesiveShearViscosity} tension={liquid.settings.cohesiveSurfaceTension}\n");
            foreach (string id in new[] { "highball", "rock", "martini", "hurricane" })
            foreach (float speed in new[] { 1f, 3f })
            {
                var prefab = session.Supply.FindBody(LabItemKind.Glass, id);
                var glass = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "glass_" + id));
                try
                {
                    glass.SetHeld(true);
                    world.SimulationSuspended = false;
                    liquid.ResetSimulation();
                    float sent = liquid.Fill(glass, juice.item, 20);
                    for (int i = 0; i < 100; i++) world.TickLiquid(dt);
                    liquid.ReadbackNow();
                    float initial = liquid.VolumeIn(glass.Id), top = float.MinValue;
                    foreach (var p in liquid.Snapshot)
                        if (p.Active != 0 && p.VesselId == glass.Id) top = Mathf.Max(top, p.Position.y);
                    Require(Mathf.Abs(sent - 20) < .01f && Mathf.Abs(initial - sent) < .01f, id + " prefill failed.");
                    float rise = 0, up = 0, rms = 0, viscosity = 0, compression = 0;
                    float x = 0;
                    for (int step = 0; step < 118; step++)
                    {
                        float vx = step < 14 ? speed : step < 42 ? -speed : 0;
                        x += vx * dt;
                        glass.SetHeldPose(rect.center + Vector2.right * x, 0);
                        glass.ApplyHeldPose();
                        world.TickLiquid(dt);
                        liquid.ReadbackNow();
                        float sum = 0;
                        foreach (var p in liquid.Snapshot)
                        {
                            if (p.Active == 0 || p.VesselId != glass.Id) continue;
                            if (!float.IsFinite(p.Position.sqrMagnitude + p.Velocity.sqrMagnitude))
                                throw new System.InvalidOperationException(id + " nonfinite motion.");
                            rise = Mathf.Max(rise, p.Position.y - top);
                            up = Mathf.Max(up, p.Velocity.y);
                            sum += p.VolumeMl * (p.Velocity - Vector2.right * vx).sqrMagnitude;
                        }
                        rms = Mathf.Max(rms, Mathf.Sqrt(sum / initial));
                        if (step % 4 == 2)
                            foreach (var d in liquid.ReadCohesiveDiagnostics())
                            {
                                viscosity = Mathf.Max(viscosity, d.w);
                                compression = Mathf.Max(compression, d.y);
                            }
                    }
                    float kept = liquid.VolumeIn(glass.Id);
                    File.AppendAllText(log, $"{id} speed={speed} sent={sent:F2} kept={kept:F2} rise={rise:F3} up={up:F3} relRMSpeak={rms:F3} materialDV={viscosity:F4} compression={compression:F4}\n");
                    // A reversal is allowed to spill, particularly over a shallow rim.
                    // Retain a visible wave while catching jets faster than the reversal.
                    Require(kept >= initial * (speed == 1 ? 1 : .8f) - .01f
                        && System.Math.Abs(liquid.Ledger.Total.ConservationErrorMl) < .01,
                        id + " excessive loss on reversal.");
                    Require(rise > liquid.Radius && up < 2 * Mathf.Max(1.5f, speed)
                        && viscosity > 0 && float.IsFinite(compression), id + " unexpected motion or material response.");
                    Require(Mathf.Abs(glass.Position.x - rect.center.x - x) < .001f,
                        id + " motion fixture drifted.");
                }
                finally
                {
                    glass.gameObject.SetActive(false);
                    Destroy(glass.gameObject);
                    liquid.ResetSimulation();
                    world.SimulationSuspended = suspended;
                }
                yield return null;
            }
            Checks.Add("held glass acceleration, reversal and stop with liquid readback across four shapes");
        }
    }
}
#endif
