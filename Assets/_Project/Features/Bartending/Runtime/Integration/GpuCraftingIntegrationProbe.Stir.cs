#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Content;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckStirProgress(GpuCraftingSession session, ItemDef ingredient, Rect rect)
        {
            var rig = session.Rig;
            var world = rig.World;
            var input = rig.Interactor;
            var liquid = rig.Liquid;
            var overlay = FindFirstObjectByType<BartendingInteractionOverlay>();
            var rock = session.Supply.FindBody(LabItemKind.Glass, "rock");
            var barSpoon = session.Supply.FindBody(LabItemKind.Spoon);
            var glass = rig.Spawn(rock, rect.center, scale: session.Supply.GetShelfScale(rock, "glass_rock"));
            var spoon = rig.Spawn(barSpoon, rect.center + Vector2.up, scale: session.Supply.GetShelfScale(barSpoon, "tool_bar_spoon"));
            var shakerPrefab = session.Supply.FindBody(LabItemKind.Shaker);
            var shaker = rig.Spawn(shakerPrefab, rect.center + Vector2.right * 2,
                scale: session.Supply.GetShelfScale(shakerPrefab, "tool_cobbler_shaker"));
            var required = overlay.RequiredTechniques;
            var originalShakeIce = overlay.ShakeIceRequirement;
            FluidExperimentBody ice = null;
            var recipe = new CocktailRecipe
            {
                id = "test_dual", requiredTechnique = CocktailRecipeCsvLoader.ParseTechnique("스터 + 셰이킹")
            };
            recipe.ingredients.Add(new CocktailRecipeIngredient { item = ingredient, targetMl = 40, toleranceMl = 5 });
            var catalog = new CocktailRecipeCatalog();
            catalog.Add(recipe);
            var evaluator = new CocktailEvaluator(catalog);
            var both = CocktailTechnique.Stir | CocktailTechnique.Shake;
            bool suspended = world.SimulationSuspended;
            // Freeze physics between samples while LateUpdate refreshes the actual overlay.
            void Tick(int steps, FluidExperimentBody stir = null, bool shake = false, int offset = 0)
            {
                world.SimulationSuspended = false;
                var origin = shaker.Position;
                for (int i = 0; i < steps; ++i)
                {
                    if (stir != null)
                    {
                        float x = .1f * Mathf.Sin((offset + i) * .18f);
                        input.MoveHeld(stir.LocalToWorld(new Vector2(x, stir == glass ? -1.55f : -1.42f)));
                        spoon.ApplyHeldPose();
                    }
                    if (shake)
                    {
                        shaker.SetHeldPose(origin + Vector2.right * (i % 2 == 0 ? .045f : -.045f), 0);
                        shaker.ApplyHeldPose();
                    }
                    world.TickLiquid(.02f);
                }
                world.SimulationSuspended = true;
                liquid.ReadbackNow();
            }

            void Expect(int progress)
            {
                Require(overlay.TryGetGpuVesselContentsText(glass, out string text)
                    && text.Contains($"40 / {glass.capacityMl:0.#} ml"), "Missing rock glass volume: " + text);
                Require(progress < 0 ? !text.Contains("스터") : text.Contains($"스터</b>  {progress}%"),
                    $"Expected stir {progress}%, got '{text}'.");
            }

            void ExpectBoth(FluidExperimentBody vessel, int stir, int shake, bool valid)
            {
                Require(overlay.TryGetGpuVesselContentsText(vessel, out var text)
                    && text.Contains($"스터</b>  {stir}%") && text.Contains($"셰이킹</b>  {shake}%"),
                    $"Expected stir {stir}% and shake {shake}%, got '{text}'.");
                var label = overlay.GetComponentsInChildren<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.text == text);
                Require(label != null, "Combined label is not active.");
                label.ForceMeshUpdate();
                var bounds = label.textBounds.size;
                var rectSize = label.rectTransform.rect.size;
                Require(label.textInfo.lineCount == text.Count(c => c == '\n') + 1 && bounds.x <= rectSize.x + 1
                    && bounds.y <= rectSize.y + 1, $"Combined label wrapped or clipped: {bounds} versus {rectSize}.");
                Require(liquid.TryBuildCocktailComposition(vessel, world.Cocktails.ItemCatalog, out var composition, out var error), error);
                var result = evaluator.EvaluateRecipe(recipe.id, composition);
                Require(result.techniqueValid == valid && result.isSuccess == valid,
                    $"Combined recipe expected {valid}, got {result.isSuccess}: {result.failureReason}");
            }

            try
            {
                Require(recipe.requiredTechnique == both && CocktailRecipeCsvLoader.ParseTechnique("Shake+Stir") == both
                    && CocktailRecipeCsvLoader.ParseTechnique("셰이킹_Shake / 스터_Stir") == both
                    && CocktailRecipeCsvLoader.ParseTechnique("스터") == CocktailTechnique.Stir
                    && CocktailRecipeCsvLoader.ParseTechnique("셰이킹") == CocktailTechnique.Shake
                    && CocktailRecipeCsvLoader.ParseTechnique("빌드") == CocktailTechnique.Build,
                    "Incorrect recipe technique parsing.");
                shaker.SetHeld(true);
                glass.SetHeld(true);
                liquid.ResetSimulation();
                Require(liquid.Fill(glass, ingredient, 40) == 40, "Stir fixture fill failed.");
                Tick(50);
                Require(input.Pick(spoon, spoon.LocalToWorld(spoon.SpoonTipLocal)), "Cannot pick up the bar spoon.");
                yield return new WaitForSecondsRealtime(.15f);
                Expect(-1);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, glass);
                Require(spoon.SpoonLiquidVessel == glass, "Spoon missed the rock glass.");
                yield return new WaitForSecondsRealtime(.15f);
                Expect(0);
                Tick(20, glass);
                int middle = world.Cocktails.StirPercent(glass);
                Require(middle > 0 && middle < 100,
                    $"Expected partial stir progress, got {middle}%.");
                yield return new WaitForSecondsRealtime(.15f);
                Expect(middle);
                // Waiting and removing the spoon must freeze the same in-progress batch.
                Tick(150);
                world.Cocktails.ObserveTechniques(0);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(middle);
                spoon.SetSpoonContactEnabled(false);
                input.MoveHeld(glass.Position + Vector2.up);
                spoon.ApplyHeldPose();
                Tick(50);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(-1);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, glass);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(middle);

                // Pause again during the uniformity hold. One tick cannot count the whole pause.
                int phase = 1;
                while (world.Cocktails.StirPercent(glass) < 89 && phase < 48)
                    Tick(1, glass, offset: phase++);
                int nearEnd = world.Cocktails.StirPercent(glass);
                Require(nearEnd >= 89 && nearEnd < 96, $"Unexpected uniformity progress: {nearEnd}%.");
                Tick(100);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(nearEnd);
                Tick(2, glass, offset: phase);
                int resumed = world.Cocktails.StirPercent(glass);
                Require(resumed >= nearEnd && resumed < 100, $"Pause advanced stir: {nearEnd}% -> {resumed}%.");
                Tick(20, glass, offset: phase + 2);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(100);
                Require(liquid.VolumeIn(glass.Id) > 0 && liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == glass.Id)
                    .All(p => (p.TechniqueFlags & (uint)CocktailTechnique.Stir) != 0), "Stir label and GPU flags disagree.");
                spoon.SetSpoonContactEnabled(false);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(-1);
                Checks.Add($"stir label 0 -> {middle}% -> idle 3s, remove/reinsert after 1s: {middle}% -> "
                    + $"{nearEnd}% held 2s -> {resumed}% after 2 ticks -> 100% with GPU flags, volume retained");

                // Keep the same vessel, GPU generation, ingredient and volume. Do not
                // query progress while empty: idle observation must end the old batch.
                input.MoveHeld(glass.Position + Vector2.up);
                spoon.ApplyHeldPose();
                Tick(5);
                Require(liquid.TryTransferContents(glass.Id, liquid.SnapshotRevision, out _)
                    && liquid.VolumeIn(glass.Id) == 0, "Could not drain the stirred glass.");
                Tick(8);
                Require(liquid.Fill(glass, ingredient, 40) == 40, "Same-ingredient refill failed.");
                Tick(55);
                Tick(1, glass);
                spoon.SetSpoonContactEnabled(true);
                Tick(3);
                yield return new WaitForSecondsRealtime(.15f);
                Expect(0);
                Require(world.Cocktails.StirPercent(glass) == 0, "Refill restored the previous stir timer.");
                Tick(15, glass);
                int refilled = world.Cocktails.StirPercent(glass);
                Require(refilled > 0 && refilled < 40 && world.Cocktails.CompletedTechniquesIn(glass) == CocktailTechnique.None,
                    $"New 40 ml inherited stir history: {refilled}%.");
                yield return new WaitForSecondsRealtime(.15f);
                Expect(refilled);
                Checks.Add($"stirred 40 ml -> empty -> same 40 ml: 0% then {refilled}% after 15 ticks, no GPU completion");
                spoon.SetSpoonContactEnabled(false);
                bootstrap.SetRecipeTechniques(recipe.requiredTechnique);
                liquid.ResetSimulation();
                Require(liquid.Fill(glass, ingredient, 40) == 40, "Second ingredient fixture fill failed.");
                Tick(50);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, glass);
                // Adding an untreated ingredient during a pause invalidates the partial batch.
                Tick(20, glass);
                int beforeAddition = world.Cocktails.StirPercent(glass);
                Require(beforeAddition > 0 && beforeAddition < 100, "No partial progress before adding the second ingredient.");
                spoon.SetSpoonContactEnabled(false);
                input.MoveHeld(glass.Position + Vector2.up);
                spoon.ApplyHeldPose();
                Tick(25);
                Require(world.Cocktails.StirPercent(glass) == beforeAddition, "Pause lost stir progress before the addition.");
                var cotton = rig.catalog.entries.First(e => e?.ingredient?.id == "item_1006").ingredient;
                // Fill starts at the bottom and can spawn inside the existing liquid.
                // Add the second ingredient above the free surface, as in a pour.
                float surfaceY = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == glass.Id)
                    .Max(p => p.Position.y);
                for (int i = 0; i < 10; ++i)
                {
                    var drop = new Vector2(glass.Position.x + (i - 4.5f) * 1.75f * liquid.Radius,
                        surfaceY + 3 * liquid.Radius);
                    Require(liquid.TryEmit(drop, Vector2.zero, cotton, .5f, glass.Id), "Missing second ingredient.");
                }
                Tick(40);
                Require(liquid.IngredientVolumeIn(glass.Id, cotton) > 4.99 && liquid.VolumeIn(glass.Id) == 45,
                    $"Expected 40+5 ml before stirring, got {liquid.VolumeIn(glass.Id)} ml.");
                spoon.SetSpoonContactEnabled(true);
                Tick(1, glass);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(glass, 0, 0, false);
                Tick(8, glass);
                int restart = world.Cocktails.StirPercent(glass);
                Require(restart > 0 && restart < beforeAddition, "Stale stir progress after adding another ingredient.");
                Checks.Add($"paused at {beforeAddition}% -> add 5 ml Cotton -> 0% on reinsertion -> {restart}% after resuming");
                Tick(110, glass, offset: 8);
                Require(liquid.VolumeIn(glass.Id) == 45 && liquid.CocktailMixtureUniform(glass, .08f),
                    $"Expected 45 ml of uniform mixture after stirring, got {liquid.VolumeIn(glass.Id)} ml.");
                Require(world.Cocktails.StirPercent(glass) == 100,
                    $"Stir remained at {world.Cocktails.StirPercent(glass)}% after adding the second ingredient.");

                // Seed both ingredients at every depth so distance, not the initial layer,
                // determines which particles can exchange the most in the first few ticks.
                spoon.SetSpoonContactEnabled(false);
                liquid.ResetSimulation();
                var scale = glass.transform.lossyScale;
                float dx = liquid.Radius * 1.75f / Mathf.Abs(scale.x), dy = liquid.Radius * 1.75f / Mathf.Abs(scale.y);
                int seeded = 0;
                foreach (Rect region in glass.contentRegions)
                for (float y = region.yMin + dy; y < region.yMax - dy && seeded < 140; y += dy)
                for (float x = region.xMin + dx; x < region.xMax - dx && seeded < 140; x += dx)
                {
                    var point = new Vector2(x, y);
                    if (!glass.ContainsLiquidDisk(point, liquid.Radius)) continue;
                    Require(liquid.TryEmit(glass.LocalToWorld(point), Vector2.zero,
                        seeded % 2 == 0 ? ingredient : cotton, .5f, glass.Id), "Local stirring fixture fill failed.");
                    seeded++;
                }
                Require(seeded == 140, "Insufficient room for local stirring fixture.");
                Tick(70);
                Tick(1, glass);
                spoon.SetSpoonContactEnabled(true);
                Tick(5);
                Require(world.Cocktails.TryGetStirContact(spoon, glass, .02f, out _, out var wetPoint, out _),
                    "Missing wet spoon contact.");
                var ranked = Enumerable.Range(0, liquid.Snapshot.Length)
                    .Where(i => liquid.Snapshot[i].Active != 0 && liquid.Snapshot[i].VesselId == glass.Id)
                    .OrderBy(i => (liquid.Snapshot[i].Position - wetPoint).sqrMagnitude).ToArray();
                Require(ranked.Length == seeded, "Local stirring fixture lost particles.");
                var before = (float[])liquid.CompositionSnapshot.Clone();
                Tick(3, glass, offset: 1);
                float Change(int slot)
                {
                    float total = 0;
                    int first = slot * liquid.IngredientStride;
                    for (int i = first; i < first + liquid.IngredientStride; ++i)
                        total += Mathf.Abs(before[i] - liquid.CompositionSnapshot[i]);
                    return total * .5f;
                }
                float near = ranked.Take(seeded / 4).Average(Change);
                float far = ranked.Skip(seeded * 3 / 4).Average(Change);
                Require(near > .01f && near > 2 * far, $"Stir did not spread from spoon: near={near}, far={far}.");
                Tick(110, glass, offset: 4);
                Require(world.Cocktails.StirPercent(glass) == 100 && liquid.CocktailMixtureUniform(glass, .08f)
                    && System.Math.Abs(liquid.IngredientVolumeIn(glass.Id, ingredient) - 35) < .001
                    && System.Math.Abs(liquid.IngredientVolumeIn(glass.Id, cotton) - 35) < .001,
                    "Local stir did not finish or conserve the two ingredients.");
                Checks.Add($"local stir near={near:F4} far={far:F4} after 3 ticks, uniform at 35+35 ml");

                spoon.SetSpoonContactEnabled(false);
                liquid.ResetSimulation();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Require(liquid.Fill(shaker, ingredient, 40) == 40, "Combined fixture fill failed.");
                Tick(50);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 0, 0, false);
                Tick(65, shake: true);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 0, 100, false);

                // Transfer the shaken liquid through the actual strainer into an empty serving glass.
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Straining);
                glass.SetHeld(false);
                glass.Body.bodyType = RigidbodyType2D.Kinematic;
                glass.Teleport(new Vector2(rect.center.x, rig.environment.table.bounds.max.y
                    + glass.Position.y - glass.SolidBounds.min.y + .02f), 0);
                Tick(8);
                var rim = glass.LocalToWorld((glass.LiquidInteriorPath.First() + glass.LiquidInteriorPath.Last()) * .5f);
                var mouth = (shaker.LiquidInteriorPath.First() + shaker.LiquidInteriorPath.Last()) * .5f;
                var start = shaker.Position;
                var lift = rim + Vector2.up * 1.1f - shaker.PointAt(mouth, Vector2.zero, 0);
                world.SimulationSuspended = false;
                for (int step = 1; step <= 72; step++)
                {
                    float t = Mathf.SmoothStep(0, 1, (step - 36) / 36f);
                    float angle = 140 * t;
                    var target = rim + Vector2.up * Mathf.Lerp(1.1f, .27f, t) - shaker.PointAt(mouth, Vector2.zero, angle);
                    shaker.SetHeldPose(step <= 36 ? Vector2.Lerp(start, lift, Mathf.SmoothStep(0, 1, step / 36f)) : target, angle);
                    shaker.ApplyHeldPose();
                    world.TickLiquid(.02f);
                }
                Tick(100);
                shaker.Teleport(rect.center + Vector2.right * 2, 0);
                // Let droplets still in flight settle before timing the next technique.
                Tick(120);
                float received = liquid.VolumeIn(glass.Id);
                Require(received >= 35, $"Not enough shaken liquid reached the glass: {received} ml.");
                glass.SetHeld(true);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, glass);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(glass, 0, 100, false);
                // Sample at 0.2 s intervals, matching the runtime readback cadence.
                int partial = 0;
                for (int i = 0; i < 6 && partial == 0; ++i)
                {
                    Tick(10, glass);
                    Require(world.Cocktails.HasActiveSpoon(glass), "Lost contact with the serving glass.");
                    partial = world.Cocktails.StirPercent(glass);
                }
                Require(partial > 0 && partial < 100, $"Missing stir progress after shaking {received} ml: {partial}%.");
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(glass, partial, 100, false);
                // A trailing drop can join the glass and restart the current stir window.
                Tick(120, glass);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(glass, 100, 100, true);
                float finished = liquid.VolumeIn(glass.Id);
                Require(liquid.Fill(glass, ingredient, 5) == 5, "Fresh liquid missing.");
                Tick(10);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(glass, 0, 0, false);
                Checks.Add($"shake -> pour -> stir: {partial}% and shake 100%, both complete at {finished:0.#} ml, fresh 5 ml resets both");

                spoon.SetSpoonContactEnabled(false);
                liquid.ResetSimulation();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                Require(liquid.Fill(shaker, ingredient, 40) == 40, "Open shaker fill failed.");
                Tick(50);
                spoon.SetSpoonContactEnabled(true);
                Tick(20, shaker);
                int beforeCap = world.Cocktails.StirPercent(shaker);
                Require(beforeCap > 0 && beforeCap < 100, "Open shaker stir progress missing.");
                spoon.SetSpoonContactEnabled(false);
                input.MoveHeld(shaker.Position + Vector2.up);
                spoon.ApplyHeldPose();
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Tick(30);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, beforeCap, 0, false);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, shaker);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, beforeCap, 0, false);
                Tick(80, shaker);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 100, 0, false);
                spoon.SetSpoonContactEnabled(false);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Tick(20, shake: true);
                int shakeMiddle = world.Cocktails.ShakePercent(shaker);
                Require(shakeMiddle > 0 && shakeMiddle < 100, "Missing shake progress after stirring.");
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 100, shakeMiddle, false);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                spoon.SetSpoonContactEnabled(true);
                Tick(1, shaker);
                Tick(75);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 100, shakeMiddle, false);
                spoon.SetSpoonContactEnabled(false);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Tick(35, shake: true);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectBoth(shaker, 100, 100, true);
                Checks.Add($"stir -> shake: {beforeCap}% preserved through closing/reopening, stir 100% and shake {shakeMiddle}% preserved while using spoon, both 100%, combined recipe and TMP layout validated");

                liquid.ResetSimulation();
                Require(liquid.Fill(shaker, ingredient, 40) == 40, "Shake pause fixture fill failed.");
                Tick(55);
                Tick(46, shake: true);
                int paused = world.Cocktails.ShakePercent(shaker);
                Require(paused >= 85 && paused < 100, $"Unexpected progress before short pause: {paused}%.");
                Tick(25);
                for (int i = 0; i < 10; ++i)
                {
                    shaker.SetHeldPose(shaker.Position + Vector2.left * .06f, 0);
                    shaker.ApplyHeldPose();
                    Tick(1);
                }
                Require(world.Cocktails.ShakePercent(shaker) == paused
                    && world.Cocktails.CompletedTechniquesIn(shaker) == CocktailTechnique.None,
                    "One-way motion after a 0.5 second pause earned a shake.");
                Tick(12, shake: true);
                Require(world.Cocktails.ShakePercent(shaker) == 100
                    && world.Cocktails.CompletedTechniquesIn(shaker) == CocktailTechnique.Shake,
                    "Reversing after the pause failed to resume earned shake progress.");
                Checks.Add($"shake {paused}% -> 0.5 s idle -> 10 one-way ticks: {paused}% -> resumed swing: 100%");

                // Use a single known ingredient to isolate the order's shake-ice
                // requirement from glass, serving ice and unrelated recipe criteria.
                var iceRecipe = new CocktailRecipe { id = "test_ice_shake", requiredTechnique = CocktailTechnique.Shake,
                    shakeIceRequirement = IceRequirement.Required };
                iceRecipe.ingredients.Add(new CocktailRecipeIngredient { item = ingredient, targetMl = 40, toleranceMl = 5 });
                catalog.Add(iceRecipe);
                var order = new GeneratedCocktailOrder { requestedRecipe = iceRecipe };
                Require(order.ShakeIceRequirement == IceRequirement.Required, "Order lost the shake-ice rule.");
                order.acceptedRecipes = new[] { iceRecipe, recipe };
                Require(order.ShakeIceRequirement == IceRequirement.Any, "Alternative accepts dry shaking.");
                order.acceptedRecipes = new[] { iceRecipe, new CocktailRecipe { requiredTechnique = CocktailTechnique.Stir } };
                Require(order.ShakeIceRequirement == IceRequirement.Required, "Stir alternative masked shake-ice rule.");
                bootstrap.SetRecipeTechniques(order.RequiredTechniques, order.ShakeIceRequirement);
                void ExpectIceShake(int percent, bool hasIce)
                {
                    Require(overlay.TryGetGpuVesselContentsText(shaker, out var text)
                        && text.Contains($"셰이킹</b>  {percent}%"), $"Expected ice shake {percent}%, got '{text}'.");
                    Require(liquid.TryBuildCocktailComposition(shaker, world.Cocktails.ItemCatalog,
                        out var composition, out var error), error);
                    var result = evaluator.EvaluateRecipe(iceRecipe.id, composition);
                    Require(composition.HasIce == hasIce && result.techniqueValid && result.ingredientsValid
                        && result.shakeIceValid == (percent == 100) && result.isSuccess == (percent == 100),
                        $"Shake label, ice and evaluation disagree: {percent}%, {result.failureReason}");
                }
                yield return new WaitForSecondsRealtime(.15f);
                ExpectIceShake(0, false);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Open);
                shaker.SetHeld(false);
                ice = rig.Spawn(session.Supply.FindBody(LabItemKind.Ice), shaker.LocalToWorld(shaker.contentRegions[0].center));
                Physics2D.SyncTransforms();
                world.RefreshIceContainment();
                shaker.SetHeld(true);
                shaker.SetShakerClosure(FluidExperimentShakerClosure.Closed);
                Tick(3);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectIceShake(0, true);
                Tick(18, shake: true);
                int withIce = world.Cocktails.ShakePercent(shaker);
                Require(withIce > 0 && withIce < 100, "Expected partial re-shake with ice.");
                yield return new WaitForSecondsRealtime(.15f);
                ExpectIceShake(withIce, true);
                Tick(60, shake: true);
                yield return new WaitForSecondsRealtime(.15f);
                ExpectIceShake(100, true);
                Checks.Add($"ice-required shake: dry 0%, added ice 0%, 18 ticks {withIce}%, finished 100%, evaluation agrees");
            }
            finally
            {
                bootstrap.SetRecipeTechniques(required, originalShakeIce);
                if (ice != null) { ice.gameObject.SetActive(false); Destroy(ice.gameObject); }
                shaker.gameObject.SetActive(false);
                Destroy(shaker.gameObject);
                if (input.Held == spoon) input.ReleaseWithVelocity(Vector2.zero);
                spoon.gameObject.SetActive(false);
                glass.gameObject.SetActive(false);
                Destroy(spoon.gameObject);
                Destroy(glass.gameObject);
                liquid.ResetSimulation();
                world.SimulationSuspended = suspended;
            }
        }
    }
}
#endif
