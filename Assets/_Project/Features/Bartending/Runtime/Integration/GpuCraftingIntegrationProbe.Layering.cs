#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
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
            var temporaryItems = new List<ItemDef>();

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
                world.SimulationSuspended = false;
                gpu.ResetSimulation();
                long surfaceFrames = gpu.RenderedSurfaceFrames;
                Step(3);
                gpu.ReadbackNow();
                yield return null;
                yield return null;
                Require(gpu.ActiveCount == 0 && gpu.SnapshotTotalMl == 0 && gpu.Ledger.Total.ConservationErrorMl == 0
                    && gpu.LastSubsteps == Mathf.Clamp(gpu.settings.gpuLiquidSubsteps, 1, 16)
                    && gpu.RenderedSurfaceFrames == surfaceFrames, "Unexpected work or stale liquid after reset.");
                bool simulated = right.Body.simulated;
                session.SetSuspended(true);
                try
                {
                    Require(!right.Body.simulated && world.SimulationSuspended, "Suspended glass still simulated.");
                }
                finally { session.SetSuspended(false); }
                Require(right.Body.simulated == simulated && !world.SimulationSuspended, "Glass did not resume.");
                Checks.Add("No empty composites before first emission; empty readback, substeps and pause/resume intact");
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

                // ResetSimulation clears particles but retains the registered channel order.
                // Inspect it in this editor-only probe so a preloaded channel cannot silently
                // turn the three-channel tail test into a four-channel test.
                var registered = gpu.RegisteredIngredients;
                Require(registered.Count <= 3, "Unexpected initial GPU channel registry.");
                int stride = gpu.IngredientStride;
                var items = registered.Concat(world.Cocktails.ItemCatalog.ItemsById.Values.OrderBy(item => item.id))
                    .Distinct().Take(stride).ToList();
                while (items.Count < stride)
                {
                    var clone = Instantiate(juice);
                    temporaryItems.Add(clone);
                    clone.id = $"mix_qa_{items.Count}";
                    clone.hideFlags = HideFlags.HideAndDontSave;
                    items.Add(clone);
                }
                foreach (int count in new[] { 3, 4, 5, 8, stride }.Where(n => n <= stride).Distinct())
                {
                    world.SimulationSuspended = false;
                    gpu.ResetSimulation();
                    var expected = new double[count];
                    var scale = right.transform.lossyScale;
                    float dx = gpu.Radius * 1.75f / Mathf.Abs(scale.x), dy = gpu.Radius * 1.75f / Mathf.Abs(scale.y);
                    int drops = 0;
                    // Seed separated patches once, using the production fill spacing.
                    // Unequal masses catch asymmetric exchanges even when ratios sum to one.
                    foreach (Rect region in right.contentRegions)
                    for (float y = region.yMin + dy; y < region.yMax - dy && drops < 128; y += dy)
                    for (float x = region.xMin + dx; x < region.xMax - dx && drops < 128; x += dx)
                    {
                        var point = new Vector2(x, y);
                        if (!right.ContainsLiquidDisk(point, gpu.Radius)) continue;
                        int channel = (drops / 4) % count;
                        float ml = drops % 7 == 0 ? .25f : .5f;
                        Require(gpu.TryEmit(right.LocalToWorld(point), Vector2.zero, items[channel], ml, right.Id),
                            $"Mix {count} could not emit channel {channel}.");
                        expected[channel] += ml;
                        drops++;
                    }
                    Require(drops == 128 && registered.Count == count && expected.All(ml => ml > 0),
                        $"Mix channel coverage {registered.Count}/{count}, drops={drops}.");
                    double CheckChannels(string phase)
                    {
                        gpu.ReadbackNow();
                        double error = expected.Select((ml, c) => Math.Abs(gpu.IngredientVolumeIn(right.Id, items[c]) - ml)).Max();
                        Require(Math.Abs(gpu.VolumeIn(right.Id) - expected.Sum()) < .001 && error < .001
                            && Math.Abs(gpu.Ledger.Total.ConservationErrorMl) < .01,
                            $"Mix {count} {phase}: volume={gpu.VolumeIn(right.Id)}, max channel error={error} ml.");
                        for (int i = 0; i < gpu.Snapshot.Length; ++i)
                        {
                            if (gpu.Snapshot[i].Active == 0 || gpu.Snapshot[i].VesselId != right.Id) continue;
                            double sum = 0;
                            for (int c = 0; c < stride; ++c)
                            {
                                float ratio = gpu.CompositionSnapshot[i * stride + c];
                                Require(ratio >= -.00001f && (c < count || ratio == 0f),
                                    $"Mix {count} {phase}: invalid slot {i}, channel {c}={ratio}.");
                                sum += ratio;
                            }
                            Require(Math.Abs(sum - 1) < .001, $"Mix {count} {phase}: slot {i} sum={sum}.");
                        }
                        return error;
                    }
                    Step(1);
                    gpu.ReadbackNow();
                    Require(gpu.VolumeIn(right.Id) > 0 && !gpu.CocktailMixtureUniform(right, .08f),
                        $"Mix {count}: missing initial separation.");
                    Step(54);
                    double restingError = CheckChannels("passive");
                    Stir(right, 145);
                    double finalError = CheckChannels("stirred");
                    Require(gpu.CocktailMixtureUniform(right, .08f), $"Mix {count}: not uniform after stirring.");
                    Checks.Add($"mix channels={count}/{stride}, 0.25+0.5 ml drops, total={expected.Sum()} ml, "
                        + $"max ml error passive={restingError:G4} stirred={finalError:G4}, uniform, unused lanes zero");
                    world.SimulationSuspended = true;
                    yield return null;
                }
            }
            finally
            {
                input.ReleaseWithVelocity(Vector2.zero);
                gpu.ResetSimulation();
                foreach (var item in temporaryItems) Destroy(item);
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
