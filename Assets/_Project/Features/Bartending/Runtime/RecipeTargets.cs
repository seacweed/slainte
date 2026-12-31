using System;
using System.Collections.Generic;

namespace Slainte.Bartending
{
    // The same string field is used by customer assets, episode nodes and CSV exports.
    public static class RecipeTargets
    {
        public static string[] Split(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
            var ids = value.Split('|');
            for (int i = 0; i < ids.Length; i++) ids[i] = ids[i].Trim();
            return ids;
        }

        public static bool TryResolve(CocktailRecipeCatalog catalog, string value, out CocktailRecipe[] recipes)
        {
            recipes = Array.Empty<CocktailRecipe>();
            var ids = Split(value);
            if (catalog == null || ids.Length == 0) return false;
            var selected = new List<CocktailRecipe>();
            foreach (string id in ids)
            {
                if (!catalog.TryGet(id, out var recipe) || !recipe.isOrderable) return false;
                if (selected.Contains(recipe)) return false;
                selected.Add(recipe);
            }
            recipes = selected.ToArray();
            return true;
        }
    }
}
