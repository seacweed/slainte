#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        // Run with -mixQA. Real bottle and glass transfers, no overlapping Fill calls.
        private IEnumerator CheckLayering(GpuCraftingSession session, Rect area, ItemDef juice)
        {
            var rig = session.Rig;
            var world = rig.World;
            var input = rig.Interactor;
            var gpu = rig.Liquid;
            var cotton = rig.catalog.entries.First(e => e?.ingredient?.id == "item_1006");
            var bottleTemplate = cotton.prefab.GetComponent<FluidExperimentBody>();
            var rock = session.Supply.FindBody(LabItemKind.Glass, "rock");
            var spoonTemplate = session.Supply.FindBody(LabItemKind.Spoon);
            var left = rig.Spawn(rock, area.center, scale: session.Supply.GetShelfScale(rock, "glass_rock"));
            var right = rig.Spawn(rock, area.center, scale: session.Supply.GetShelfScale(rock, "glass_rock"));
            var spoon = rig.Spawn(spoonTemplate, area.center, scale: session.Supply.GetShelfScale(spoonTemplate, "tool_bar_spoon"));
            var bottom = rig.environment.table.bounds.max.y + left.Position.y - left.SolidBounds.min.y + .02f;
            var origin = new Vector2(area.center.x, bottom);
            var suspended = world.SimulationSuspended;

            void Step(int n)
            {
                for (int k = 0; k < n; k++) world.TickLiquid(.02f);
            }
            void Stir(FluidExperimentBody vessel, int ticks)
            {
                void Tip(float x, float y)
                {
                    input.MoveHeld(vessel.LocalToWorld(new Vector2(x, y)));
                    spoon.ApplyHeldPose();
                }
                gpu.ReadbackNow();
                Tip(0, 1.1f);
                Step(5);
                Tip(0, -1.55f);
                Step(6);
                spoon.SetSpoonContactEnabled(true);
                Step(4);
                for (int k = 0; k < ticks; k++)
                {
                    Tip(.1f * Mathf.Sin(k * .18f), -1.55f);
                    Step(1);
                    if (k % 10 == 9) gpu.ReadbackNow();
                }
                gpu.ReadbackNow();
                Require(world.Cocktails.StirPercent(vessel) == 100, $"Layering fixture {ticks} ticks: stir={world.Cocktails.StirPercent(vessel)} ml={gpu.VolumeIn(vessel.Id)} active={world.Cocktails.HasActiveSpoon(vessel)} flags={world.Cocktails.CompletedTechniquesIn(vessel)}");
                spoon.SetSpoonContactEnabled(false);
                Tip(0, 2);
                Step(8);
            }
            void PourBottle()
            {
                var bottle = rig.Spawn(bottleTemplate, area.center, scale: session.Supply.GetShelfScale(bottleTemplate, cotton.ingredient.id));
                try
                {
                    bottle.SetHeld(true);
                    bottle.SetHeldPose(area.center, 180);
                    bottle.ApplyHeldPose();
                    bottle.SynchronizeHistory();
                    var lip = right.LocalToWorld(right.collisionProfile.mouth) + Vector2.up * .35f;
                    bottle.SetHeldPose(bottle.Position + lip - bottle.NozzleAt(1), 180);
                    bottle.ApplyHeldPose();
                    bottle.SynchronizeHistory();
                    bottle.ResetSupply(40, 0);
                    Step(110);
                    Require(bottle.remainingMl == 0, "Bottle did not emit 40 ml.");
                }
                finally
                {
                    bottle.gameObject.SetActive(false);
                    Destroy(bottle.gameObject);
                }
            }
            void PourGlass()
            {
                var rim = right.LocalToWorld((right.LiquidInteriorPath.First() + right.LiquidInteriorPath.Last()) * .5f);
                var mouth = (left.LiquidInteriorPath.First() + left.LiquidInteriorPath.Last()) * .5f;
                var start = left.Position;
                var lift = rim + Vector2.up * 1.1f - left.PointAt(mouth, Vector2.zero, 0);
                for (int k = 1; k <= 72; k++)
                {
                    float t = Mathf.SmoothStep(0, 1, (k - 36) / 36f), angle = 140 * t;
                    var pos = rim + Vector2.up * Mathf.Lerp(1.1f, .27f, t) - left.PointAt(mouth, Vector2.zero, angle);
                    left.SetHeldPose(k <= 36 ? Vector2.Lerp(start, lift, Mathf.SmoothStep(0, 1, k / 36f)) : pos, angle);
                    left.ApplyHeldPose();
                    Step(1);
                }
                Step(100);
                left.Teleport(origin + Vector2.left * 2, 0);
                Step(120);
            }
            double Spread()
            {
                gpu.ReadbackNow();
                var indices = Enumerable.Range(0, gpu.Snapshot.Length)
                    .Where(i => gpu.Snapshot[i].Active != 0 && gpu.Snapshot[i].VesselId == right.Id)
                    .OrderBy(i => gpu.Snapshot[i].Position.y).ToArray();
                int portion = indices.Length / 4;
                // This fixture emits the same size drops, and the two channels sum to one.
                int channel = Enumerable.Range(0, gpu.IngredientStride)
                    .First(c => indices.Any(i => gpu.CompositionSnapshot[i * gpu.IngredientStride + c] > .01f));
                double Fraction(int i) => gpu.CompositionSnapshot[i * gpu.IngredientStride + channel];
                return Math.Abs(indices.Take(portion).Average(Fraction) - indices.Skip(indices.Length - portion).Average(Fraction));
            }

            try
            {
                Require(input.Pick(spoon, spoon.LocalToWorld(spoon.SpoonTipLocal)), "Spoon not picked.");
                foreach (var scenario in new[] { "plain", "stirred", "transfer", "bothStirred", "stirShake" })
                {
                    world.SimulationSuspended = false;
                    gpu.ResetSimulation();
                    left.SetHeld(true);
                    right.SetHeld(true);
                    left.Teleport(origin + Vector2.left * 2, 0);
                    right.Teleport(origin + Vector2.right * 2, 0);
                    bool transfer = scenario == "transfer";
                    bool combine = scenario == "bothStirred" || scenario == "stirShake";
                    var first = transfer ? left : right;
                    Require(gpu.Fill(first, juice, 40) == 40, "Missing base liquid.");
                    Step(90);
                    if (scenario != "plain") Stir(first, 125);
                    if (combine)
                    {
                        Require(gpu.Fill(left, cotton.ingredient, 40) == 40, "Missing second liquid.");
                        Step(90);
                        if (scenario == "bothStirred") Stir(left, 125);
                        else Require(gpu.MarkCocktailTechnique(left, CocktailTechnique.Shake, false, true), "Shake history fixture.");
                    }
                    if (combine || transfer) PourGlass();
                    if (!combine) PourBottle();
                    Step(35);
                    double gap = Spread();
                    double baseMl = gpu.IngredientVolumeIn(right.Id, juice);
                    double addedMl = gpu.IngredientVolumeIn(right.Id, cotton.ingredient);
                    // The wide rock-glass pour splits over the rim. Account for outflow in the
                    // ledger, then compare the liquid actually received before and after re-stirring.
                    double minBase = transfer ? 15 : 39.99;
                    double minAdded = combine ? 15 : 39.99;
                    Require(baseMl >= minBase && addedMl >= minAdded && Math.Abs(gpu.Ledger.Total.ConservationErrorMl) < .01,
                        $"{scenario} transfer or ledger mismatch {baseMl}/{addedMl}");
                    Step(500);
                    double resting = Spread();
                    var flags = world.Cocktails.CompletedTechniquesIn(right);
                    Require(flags.HasFlag(CocktailTechnique.Stir) == (scenario == "bothStirred")
                        && !flags.HasFlag(CocktailTechnique.Shake), $"{scenario} inherited flags {flags}");
                    Stir(right, 200);
                    double final = Spread();
                    Checks.Add($"{scenario} ml={baseMl:F3}+{addedMl:F3} outsideReceiver={80 - baseMl - addedMl:F3} top-bottom gap={gap:P2} after10s={resting:P2} flags={flags} restir={final:P2}");
                    Require(final < .02 && gpu.CocktailMixtureUniform(right, .08f)
                        && Math.Abs(baseMl - gpu.IngredientVolumeIn(right.Id, juice)) < .001
                        && Math.Abs(addedMl - gpu.IngredientVolumeIn(right.Id, cotton.ingredient)) < .001,
                        scenario + " re-stir concentration or volume mismatch.");
                    world.SimulationSuspended = true;
                    yield return null;
                }
            }
            finally
            {
                input.ReleaseWithVelocity(Vector2.zero);
                gpu.ResetSimulation();
                foreach (var body in new[] { left, right, spoon })
                {
                    body.gameObject.SetActive(false);
                    Destroy(body.gameObject);
                }
                world.SimulationSuspended = suspended;
            }
        }
    }
}
#endif
