#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckSectorOrder(GpuCraftingSession session)
        {
            yield return null;
            var shelf = FindFirstObjectByType<IngredientSelectionUI>(FindObjectsInactive.Include);
            var book = FindFirstObjectByType<RecipeSearchUI>(FindObjectsInactive.Include);
            var slots = shelf.GetComponentsInChildren<IngredientSlotUI>(true);
            Require(slots.Length == 5 && slots.Select(s => s.Definition.InventoryId).Distinct().Count() == 5,
                "Sector shelf count " + slots.Length);
            Require(book != null && book.BookRecipes.Count == 10
                && book.BookRecipes.All(r => r.appearsInRecipeBook && !r.displayName.Contains("더블")),
                "Unexpected sector menu.");
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var input = (TMP_InputField)typeof(RecipeSearchUI).GetField("searchInputField", flags).GetValue(book);
            var search = (Button)typeof(RecipeSearchUI).GetField("searchButton", flags).GetValue(book);
            foreach (var (query, count) in new[] { ("더블", 0), ("바하", 2), ("Breeze", 2), ("갓로드", 1) })
            {
                input.text = query;
                search.onClick.Invoke();
                Require(book.SearchResults.Count == count, "Recipe search: " + query + " " + book.SearchResults.Count);
                yield return null;
            }
            book.ShowMain();
            Require(book.SearchResults.Count == 0 && session.Ready, "Recipe search did not close.");
            Checks.Add("Sector0 live order, 5 bottles, 10 visible recipes, 4 Korean and English searches, 0 doubles");
        }
    }
}
#endif
