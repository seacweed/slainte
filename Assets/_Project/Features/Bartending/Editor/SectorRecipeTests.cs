using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Slainte.Bartending.EditorTools
{
    public static class SectorRecipeTests
    {
        public static void Run()
        {
            var items = ItemDefCatalog.LoadFromResources();
            var data = SectorRecipeData.Load(items);
            var recipes = data.Recipes;
            var source = new[] { "Ingredients", "Recipes", "Mixes" }
                .Select(n => Resources.Load<TextAsset>(SectorRecipeData.Root + n).text).ToArray();
            var normalized = SectorRecipeImporter.Normalize(source);
            var roundTrip = SectorRecipeData.Parse(items, normalized[0], normalized[1], normalized[2]);
            Require(roundTrip.Recipes.Count == 18 && roundTrip.Recipes.Recipes.Count(r => r.appearsInRecipeBook) == 10,
                "CSV round trip lost entries.");
            Require(data.Resolve(true, CocktailOrderType.RecipeOrder, "rec_1004", null, out var mapped)
                && mapped == "rec_018" && !data.Resolve(false, CocktailOrderType.RecipeOrder, "rec_1004", null, out _)
                && !data.Resolve(true, CocktailOrderType.RecipeOrder, "rec_1012", null, out _)
                && data.Resolve(true, CocktailOrderType.TasteOrder, null, new[] { "무맛_Neutral" }, out _),
                "Chapter routing failed.");
            Require(recipes.Count == 18 && recipes.OrderableCount == 18, "Expected 18 orderable recipes.");
            Require(recipes.Recipes.Count(r => r.appearsInRecipeBook) == 10, "Expected 10 visible recipes.");

            string[] spirits = { "item_1012", "item_1010", "item_1011", "item_1009" };
            const string cotton = "item_1006";
            foreach (var id in spirits.Append(cotton))
                Require(items.TryGet(id, out var asset) && asset != null && data.ContainsItem(id),
                    "Missing canonical ingredient " + id);
            Require(items.ItemsById.Keys.Count(data.ContainsItem) == 5 && !data.ContainsItem("item_1001")
                && !data.IsUnlimited("item_1001"), "Sector ingredient scope leaked.");

            // Build the expected combinations independently of the recipe definitions.
            var expected = new HashSet<(string item, int ml, bool ice)>();
            foreach (var spirit in spirits)
                foreach (int ml in new[] { 30, 60 })
                    foreach (bool ice in new[] { false, true })
                        expected.Add((spirit, ml, ice));

            var evaluator = new CocktailEvaluator(recipes);
            foreach (var recipe in recipes.Recipes)
            {
                string id = recipe.id;
                Require(recipe.glassId == "rock" && recipe.iceRequirement != IceRequirement.Any,
                    id + " invalid serving style.");
                Require(recipe.tasteTags.Count == 1 && recipe.moodTags.Count == 1, id + " tag count.");
                foreach (var ingredient in recipe.ingredients)
                    Require(data.ContainsItem(ingredient.ingredientId)
                        && items.TryGet(ingredient.ingredientId, out var item)
                        && item != null && item == ingredient.item, id + " ingredient reference.");

                if (recipe.requiredTechnique == CocktailTechnique.Build)
                {
                    Require(recipe.ingredients.Count == 1, id + " build ingredient count.");
                    var part = recipe.ingredients[0];
                    Require((part.targetMl == 30 || part.targetMl == 60)
                        && expected.Remove((part.ingredientId, (int)part.targetMl, recipe.iceRequirement == IceRequirement.Required)),
                        id + " duplicate or unknown build.");
                    Require(recipe.appearsInRecipeBook == (part.targetMl == 30), id + " double visibility.");
                }
                else
                {
                    Require(recipe.requiredTechnique == CocktailTechnique.Stir && recipe.appearsInRecipeBook
                        && recipe.iceRequirement == IceRequirement.Required && recipe.ingredients.Count == 2
                        && recipe.ingredients.All(p => p.targetMl == 30)
                        && recipe.ingredients.Any(p => p.ingredientId == cotton), id + " stir specification.");
                    var drink = Mix(recipe);
                    drink.SetServingStyle("rock", false);
                    Require(!evaluator.EvaluateRecipe(id, drink).iceValid, id + " accepted without ice.");
                    Require(!evaluator.EvaluateRecipe(id, Mix(recipe, false)).techniqueValid,
                        id + " accepted without stirring.");
                }
                CheckOrder(recipes, recipe);
            }

            Require(expected.Count == 0, "Missing build combinations.");
            foreach (var id in new[] { "rec_015", "rec_016" })
                Require(recipes.TryGet(id, out var breeze) && breeze.ingredients.Count == 1
                    && breeze.ingredients[0].ingredientId == "item_1009" && breeze.ingredients[0].targetMl == 60,
                    id + " Breeze double must contain 60 ml.");
            Require(recipes.TryGet("rec_017", out var lady) && lady.ingredients.Any(p => p.ingredientId == "item_1009")
                && recipes.TryGet("rec_018", out var lord) && lord.ingredients.Any(p => p.ingredientId == "item_1010"),
                "God Lady or God Lord mapping.");

            var original = CocktailRecipeDataLoader.LoadFromResources(items);
            Require(original.Count == 21 && !original.TryGet("rec_001", out _) && !recipes.TryGet("rec_1001", out _),
                "Catalogs must be isolated.");
            Require(original.TryGet("rec_1004", out var oldLord) && oldLord.requiredTechnique == CocktailTechnique.Shake,
                "Legacy God Lord changed.");
            CheckOrder(original, oldLord);
            Debug.Log("[SectorTests] PASS 18 exact orders, 16 builds, 2 iced stirs, 10 visible, 8 hidden, 5 canonical ingredients, 21 legacy recipes and legacy order.");
        }

        private static CocktailComposition Mix(CocktailRecipe recipe, bool useTechnique = true)
        {
            var drink = new CocktailComposition();
            foreach (var part in recipe.ingredients)
                drink.Add(part.item, part.targetMl);
            drink.SetServingStyle("rock", recipe.iceRequirement == IceRequirement.Required);
            if (useTechnique) drink.RecordTechnique(recipe.requiredTechnique);
            drink.RecordShakenWithIce(recipe.shakeIceRequirement == IceRequirement.Required);
            return drink;
        }

        private static void CheckOrder(CocktailRecipeCatalog catalog, CocktailRecipe recipe)
        {
            var order = new CocktailOrderGenerator(catalog, null).GenerateRecipeOrder(recipe.id);
            var result = new CocktailOrderEvaluator(new CocktailEvaluator(catalog)).Evaluate(order, Mix(recipe));
            Require(order != null && result.isSuccess && result.outcome == CocktailOrderEvaluationOutcome.Good
                && result.detectedRecipeResult?.matchedRecipe?.id == recipe.id,
                recipe.id + " detection or order grade " + result.outcome);
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException("[SectorTests] " + message);
        }
    }
}
