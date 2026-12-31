using System;
using Slainte.Business;
using UnityEngine;
using Outcome = Slainte.Bartending.CocktailOrderEvaluationOutcome;

namespace Slainte.Bartending.EditorTools
{
    public static class SectorOrderTests
    {
        public static void Run()
        {
            var items = ItemDefCatalog.LoadFromResources();
            var sector = SectorRecipeData.Load(items);
            var generator = new CocktailOrderGenerator(sector.Recipes, null);
            var evaluator = new CocktailOrderEvaluator(new CocktailEvaluator(sector.Recipes));
            int checks = 0;
            const string beatha = "item_1012", johnny = "item_1010", burnham = "item_1011", breeze = "item_1009";
            const string whiskey = "rec_001|rec_005|rec_009";

            CocktailComposition Pour(string itemId, float ml, bool ice = false, string glass = "rock")
            {
                Require(items.TryGet(itemId, out var item) && item != null, "Missing test ingredient " + itemId);
                var drink = new CocktailComposition();
                drink.Add(item, ml);
                drink.SetServingStyle(glass, ice);
                return drink;
            }

            void Check(string ids, CocktailComposition drink, Outcome expected, string answer = null)
            {
                var order = generator.GenerateRecipeOrder(ids);
                Require(order != null, "No order for " + ids);
                var result = evaluator.Evaluate(order, drink);
                string label = $"{ids} {drink.TotalVolumeMl}ml {drink.GlassId} ice={drink.HasIce}";
                Require(result.outcome == expected, $"{label} expected {expected}, got {result.outcome}");
                if (answer != null)
                    Require(result.requestedRecipeResult?.matchedRecipe?.id == answer, label + " wrong answer selected.");
                if (expected == Outcome.Over || expected == Outcome.Under)
                {
                    var grade = OrderEvaluationGrader.Resolve(result, null);
                    Require(grade == OrderEvaluationGrade.Mid, label + " wrong payment grade.");
                    var session = new BusinessOrderSessionResult
                    {
                        accepted = true, outcome = OrderSessionOutcome.Served, grade = grade, evaluation = result
                    };
                    var job = expected == Outcome.Over ? CraftingJobResult.Over : CraftingJobResult.Under;
                    Require(EpisodeCraftingResultMapper.Map(session) == job, label + " wrong episode result.");
                }
                checks++;
            }

            foreach (int ml in new[] { 15, 19, 20, 30, 40, 41, 49, 50, 60 })
                Check("rec_001", Pour(beatha, ml), ml < 20 ? Outcome.Under : ml > 40 ? Outcome.Over : Outcome.Good);
            foreach (int ml in new[] { 30, 40, 49, 50, 60, 70, 71 })
                Check("rec_003", Pour(beatha, ml), ml < 50 ? Outcome.Under : ml > 70 ? Outcome.Over : Outcome.Good);
            Check("rec_002", Pour(beatha, 60, true), Outcome.Over);
            Check("rec_004", Pour(beatha, 30, true), Outcome.Under);
            Check("rec_001", Pour(johnny, 30), Outcome.MidWrongMenu);
            Check("rec_001", Pour(johnny, 60), Outcome.MidWrongMenu);
            Check("rec_001", Pour(beatha, 30, true), Outcome.MidIce);
            Check("rec_002", Pour(beatha, 30), Outcome.MidIce);
            Check("rec_001", Pour(beatha, 30, false, "martini"), Outcome.MidGlass);
            Check("rec_001", Pour(beatha, 30, true, "martini"), Outcome.MidIceGlass);
            Check("rec_001", Pour(beatha, 30, false, "invalid"), Outcome.Bad);
            Check("rec_001", Pour(beatha, 0), Outcome.Bad);

            Require(!generator.CanGenerateOrder("rec_001|rec_missing")
                && generator.GenerateRecipeOrder("rec_001|rec_missing") == null, "Unknown answer silently accepted.");
            foreach (string ids in new[] { whiskey, "rec_009|rec_005|rec_001" })
            {
                Check(ids, Pour(beatha, 30), Outcome.Good, "rec_001");
                Check(ids, Pour(johnny, 30), Outcome.Good, "rec_005");
                Check(ids, Pour(burnham, 30), Outcome.Good, "rec_009");
                Check(ids, Pour(breeze, 30), Outcome.MidWrongMenu);
                Check(ids, Pour(johnny, 60), Outcome.Over, "rec_005");
                Check(ids, Pour(burnham, 15), Outcome.Under, "rec_009");
                Check(ids, Pour(johnny, 30, true), Outcome.MidIce, "rec_005");
            }
            Check("rec_001|rec_003", Pour(beatha, 60), Outcome.Good, "rec_003");
            Check("rec_003|rec_001", Pour(beatha, 30), Outcome.Good, "rec_001");
            Check("rec_001|rec_002", Pour(beatha, 30, true), Outcome.Good, "rec_002");
            Check("rec_001|rec_015", Pour(breeze, 60), Outcome.Good, "rec_015");

            Require(items.TryGet("item_1006", out var cotton), "Missing Cotton");
            foreach (int ml in new[] { 15, 30, 45 })
            {
                var drink = Pour(breeze, ml, true);
                drink.Add(cotton, 30);
                drink.RecordTechnique(CocktailTechnique.Stir);
                Check("rec_017", drink, ml == 30 ? Outcome.Good : Outcome.Bad);
            }

            var node = new EpisodeNode { craftingOrderTarget = whiskey, requiresCrafting = true };
            Require(EpisodeCraftingBridge.TryBuildRequest(node, "sector-test", out var request)
                && request.owner == OrderSessionOwner.Episode, "Episode order request missing.");
            var episode = generator.GenerateOrder(request.orderType, request.requestedRecipeId, request.requestedTags);
            Require(episode != null && evaluator.Evaluate(episode, Pour(burnham, 30)).outcome == Outcome.Good,
                "Episode lost the third answer.");
            var taste = generator.GenerateOrder(CocktailOrderType.TasteOrder, "", new[] { "씁쓸함_Bitterness" });
            var mood = generator.GenerateOrder(CocktailOrderType.MoodOrder, "", new[] { "포근한" });
            Require(evaluator.Evaluate(taste, Pour(beatha, 30)).outcome == Outcome.Good
                && evaluator.Evaluate(mood, Pour(beatha, 30)).outcome == Outcome.Good
                && evaluator.Evaluate(taste, Pour(breeze, 30)).outcome == Outcome.MidWrongMenu,
                "Tag order regression.");
            var legacy = CocktailRecipeDataLoader.LoadFromResources(items);
            var original = new CocktailOrderGenerator(legacy, null).GenerateRecipeOrder("rec_1018");
            Require(new CocktailOrderEvaluator(new CocktailEvaluator(legacy)).Evaluate(original, Pour(beatha, 30))
                .outcome == Outcome.Good, "Legacy single order regression.");
            Debug.Log($"[SectorOrderTests] PASS {checks} recipe cases plus invalid ID, episode, taste, mood and legacy orders.");
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("[SectorOrderTests] " + message);
        }
    }
}
