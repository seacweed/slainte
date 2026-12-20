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
        private IEnumerator CheckPhysicsShakeEnergy(GpuCraftingSession session, LiquorBottleDef juice, Rect rect)
        {
            const string log = "Logs/PhysicsShakeEnergy.txt";
            const float dt = .02f, ml = 40;
            var rig = session.Rig;
            var world = rig.World;
            var liquid = rig.Liquid;
            var prefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(prefab, rect.center, scale: session.Supply.GetShelfScale(prefab, "tool_cobbler_shaker"));
            bool suspended = world.SimulationSuspended;
            float relativeLimit = liquid.settings.gpuLiquidClosedVesselMaximumRelativeSpeed;
            float globalLimit = liquid.settings.gpuLiquidMaximumSpeed;
            Directory.CreateDirectory("Logs");
            File.WriteAllText(log, $"dt={dt:F3} volume={ml}ml relativeLimit={relativeLimit} worldLimit={globalLimit}\n");
            int violations = 0, volumeLoss = 0, worldViolations = 0;
            void Tick()
            {
                world.SimulationSuspended = false;
                world.TickLiquid(dt);
                world.SimulationSuspended = true;
            }
            // Compare against rigid motion at each particle, including angular velocity.
            // For one ingredient, volume weighting equals mass weighting.
            float Window(string label, int steps, float amplitude, bool reverse = false, float turn = 0)
            {
                double totalSquare = 0, worldSquare = 0;
                float wallPeak = 0, peak = 0, worldPeak = 0, finalRms = 0, worstRms = 0;
                int over = 0, worldOver = 0;
                for (int i = 1; i <= steps; i++)
                {
                    float wave = reverse ? (i == steps ? 0 : (i % 2 == 0 ? -1 : 1))
                        : Mathf.Sin(i * Mathf.PI / 5f);
                    Vector2 before = shaker.Position;
                    float oldAngle = shaker.HeldAngle;
                    shaker.SetHeldPose(rect.center + new Vector2(.8f, .6f) * (wave * amplitude), wave * turn);
                    shaker.ApplyHeldPose();
                    Tick();
                    Vector2 center = shaker.Position;
                    Vector2 translation = (center - before) / dt;
                    float omega = (shaker.HeldAngle - oldAngle) * Mathf.Deg2Rad / dt;
                    liquid.ReadbackNow();
                    float retained = 0, square = 0;
                    foreach (var p in liquid.Snapshot)
                    {
                        if (p.Active == 0 || p.VesselId != shaker.Id) continue;
                        Vector2 arm = p.Position - center;
                        Vector2 wall = translation + omega * new Vector2(-arm.y, arm.x);
                        wallPeak = Mathf.Max(wallPeak, wall.magnitude);
                        float rel = (p.Velocity - wall).magnitude;
                        float speed = p.Velocity.magnitude;
                        Require(float.IsFinite(rel) && float.IsFinite(speed) && float.IsFinite(p.Position.sqrMagnitude),
                            "Nonfinite shaker particle during " + label);
                        if (rel > relativeLimit + .01f) over++;
                        if (speed > Mathf.Max(wall.magnitude, globalLimit) + .01f) worldOver++;
                        retained += p.VolumeMl;
                        peak = Mathf.Max(peak, rel);
                        worldPeak = Mathf.Max(worldPeak, speed);
                        square += p.VolumeMl * rel * rel;
                        worldSquare += p.VolumeMl * speed * speed;
                    }
                    if (Mathf.Abs(retained - ml) > .01f || Mathf.Abs(liquid.SnapshotTotalMl - ml) > .01f) volumeLoss++;
                    totalSquare += square;
                    finalRms = Mathf.Sqrt(square / ml);
                    worstRms = Mathf.Max(worstRms, finalRms);
                }
                violations += over;
                worldViolations += worldOver;
                float meanSquare = (float)(totalSquare / (ml * steps));
                File.AppendAllText(log, $"{label} ticks={steps} wallPeak={wallPeak:F3} relRMS={Mathf.Sqrt(meanSquare):F4} "
                    + $"relPeak={peak:F4} worstRMS={worstRms:F4} endRMS={finalRms:F4} meanKEperMass={.5f * meanSquare:F4} "
                    + $"worldRMS={Mathf.Sqrt((float)(worldSquare / (ml * steps))):F3} worldPeak={worldPeak:F3} "
                    + $"over={over} worldOver={worldOver} volumeErrors={volumeLoss}\n");
                return meanSquare;
            }
            try
            {
                liquid.ResetSimulation();
                shaker.SetHeld(true);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                Require(Mathf.Abs(liquid.Fill(shaker, juice.item, ml) - ml) < .01f, "Cannot fill energy test shaker.");
                for (int i = 0; i < 75; i++) Tick();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                for (int i = 0; i < 25; i++) Tick();
                float idle = Window("idle", 10, 0);
                float first = Window("cycles-1", 50, .25f);
                Window("cycles-2", 50, .25f);
                float last = Window("cycles-3", 50, .25f);
                yield return null;
                Window("rotating", 20, .16f, turn: 14);
                Window("fast-cycles", 20, 1.1f);
                Window("reversal", 12, .31f, true);
                Window("coast", 25, 0);
                for (int i = 0; i < 65; i++) Tick();
                float rest = Window("rest", 10, 0);
                Require(volumeLoss == 0 && violations == 0 && worldViolations == 0,
                    $"Shake energy: relative overshoots={violations}, world overshoots={worldViolations}, volume mismatches={volumeLoss}.");
                Require(first > idle && last < 2 * first && rest < Mathf.Max(.25f, idle * 4),
                    $"Shake energy failed to respond or dissipate: idle={idle}, first={first}, last={last}, rest={rest}.");
                Checks.Add("sealed shaker relative speed, repeated cycles, fast reversal and rest with 40 ml retained");
                File.AppendAllText(log, "PASS\n");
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
