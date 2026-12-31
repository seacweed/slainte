#if UNITY_EDITOR
using System.Collections;
using Slainte.Business;
using System.Linq;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingIntegrationProbe
    {
        private IEnumerator CheckSectorOrder(GpuCraftingSession session,
            System.Func<BusinessOrderSessionResult> completed, int money, int sales)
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
            var bootstrap = FindFirstObjectByType<BusinessBartendingBootstrap>();
            var dialogue = FindFirstObjectByType<DialogueController>();
            var items = ItemDefCatalog.LoadFromResources();
            var settings = Resources.Load<BusinessOrderFlowSettings>(BusinessOrderFlowSettings.ResourcePath);
            var screen = new Vector2(Screen.width, Screen.height) / 2;
            void Serve(string id, int ml)
            {
                Require(items.TryGet(id, out var ingredient), id);
                Require(bootstrap.TryPickUpCabinetItem("glass_rock", screen, out string reason), reason);
                var glass = session.Rig.Interactor.Held;
                // Episode checks use the bridge's submission API without a spawned customer.
                if (completed() == null) PlaceInServingArea(session, glass);
                Require(session.Rig.Liquid.Fill(glass, ingredient, ml) == ml, "Incomplete sector fill");
                session.Rig.World.TickLiquid(.02f);
                Require(session.TrySubmit(glass, out reason), reason);
                Require(!session.TrySubmit(glass, out _), "Sector duplicate sale.");
            }
            Serve("item_1010", 30);
            float deadline = Time.realtimeSinceStartup + 30;
            while (completed() == null && Time.realtimeSinceStartup < deadline)
            {
                if (dialogue.IsOpen) dialogue.Advance();
                yield return null;
            }
            var result = completed();
            var progress = GameProgress.Instance;
            Require(result != null && result.grade == OrderEvaluationGrade.Good && result.servedRecipeId == "rec_005"
                && result.baseRevenue == settings.goodMoneyReward && result.strangeCoinDelta == 0
                && progress.CurrentMoney == money + result.PaymentAmount && progress.DayDrinkSalesCount == sales + 1
                && progress.GetDayDrinkSales().Last().servedRecipeId == "rec_005", "Wrong sector answer, payment or sale");
            Checks.Add($"Second answer {result.servedRecipeId}, base {result.baseRevenue}, tip {result.tipAmount}, recorded once");
            yield return null;
            foreach (int ml in new[] { 60, 15 })
            {
                var node = new EpisodeNode { craftingOrderTarget = "rec_001|rec_009", craftingPaymentEnabled = true };
                Require(EpisodeCraftingBridge.TryBuildRequest(node, "sector-" + ml, out var request), "Episode conversion");
                BusinessOrderSessionResult paid = null;
                Require(flow.StartEpisodeOrder(request, value => paid = value), "Sector episode unavailable");
                deadline = Time.realtimeSinceStartup + 30;
                while (!bootstrap.IsSessionReady && Time.realtimeSinceStartup < deadline) yield return null;
                session = bootstrap.ActiveSession;
                int before = progress.CurrentMoney;
                int count = progress.DayDrinkSalesCount;
                Serve("item_1012", ml);
                var expected = ml == 60 ? CraftingJobResult.Over : CraftingJobResult.Under;
                Require(paid != null && EpisodeCraftingResultMapper.Map(paid) == expected
                    && paid.baseRevenue == settings.midMoneyReward && progress.CurrentMoney == before + paid.PaymentAmount
                    && progress.DayDrinkSalesCount == count + 1, $"Episode {expected} failed.");
                Checks.Add($"Episode {ml}ml {expected}, base {paid.baseRevenue}, paid once");
                yield return null;
            }
        }
    }
}
#endif
