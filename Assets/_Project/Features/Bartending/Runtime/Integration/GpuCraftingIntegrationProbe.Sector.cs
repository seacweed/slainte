#if UNITY_EDITOR
using System.Collections;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Business;
using System.Linq;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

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
            Require(!bootstrap.TryTakeFromShelf(QuestItemDef.Load("quest_bottle"), screen, out _),
                "Quest item available outside its episode.");
            var inventory = GameProgress.Instance;
            var sectorBottles = slots.Select(slot => slot.Definition).ToArray();
            var unlock = settings.deliveryUnlockEpisodeId;
            inventory.MarkEpisodeCompleted(unlock);
            var deliveryService = new BottleDeliveryService(null, () => 1);
            deliveryService.SetAvailable(true, "");
            Require(!settings.IsDeliveryUnlocked(inventory) && slots.All(s => !SectorShopPolicy.CanSell(s.Definition)
                && !deliveryService.GetOffer(s.Definition, true).Show), "Sector0 shop or delivery gate.");
            foreach (var slot in slots)
            {
                var stock = slot.Definition;
                inventory.SetBottleAmount(stock.InventoryId, 0);
                shelf.RefreshSlot(slot);
                Require(slot.IsUnlimited && !slot.IsDepleted && !slot.IsCheckedOut, stock.id + " not unlimited");
                Require(bootstrap.TryTakeFromShelf(stock, screen, out string reason), reason);
                var bottle = session.Rig.Interactor.Held;
                Require(slot.IsCheckedOut && !slot.IsDepleted && !bootstrap.TryTakeFromShelf(stock, screen, out _),
                    stock.id + " checkout");
                int emissions = 0;
                void OnEmission(FluidExperimentBody _) => emissions++;
                bottle.SupplyChanged += OnEmission;
                session.Rig.Interactor.BeginRotation();
                session.Rig.Interactor.RotateBy(110);
                bottle.ApplyHeldPose();
                for (int i = 0; i < 25; i++) session.Rig.World.TickLiquid(.02f);
                bottle.SupplyChanged -= OnEmission;
                Require(emissions > 1 && Mathf.Approximately(bottle.remainingMl, stock.unitVolume),
                    $"{stock.id} supply on emission {emissions}: {bottle.remainingMl} / {stock.unitVolume}");
                bottle.remainingMl = 0;
                session.Supply.SynchronizeConsumption();
                Require(bottle.remainingMl > 0 && bootstrap.TryReturnHeldBottleToShelf(out reason), reason);
                session.Supply.AddDeliveredBottle(stock);
                Require(inventory.GetBottleAmount(stock.InventoryId, -1) == 0 && !slot.IsCheckedOut
                    && !slot.IsDepleted && bootstrap.GetShelfAmount(stock) > 0, stock.id + " save mutated");
            }
            Checks.Add("All 5 zero-stock bottles: repeated GPU emission, refill, checkout, return, no saved-stock change");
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

            var handover = new EpisodeNode { craftingOrderTarget = "quest_bottle", craftingPaymentEnabled = true };
            Require(EpisodeCraftingBridge.TryBuildRequest(handover, "handover", out var transfer), "Quest conversion");
            BusinessOrderSessionResult delivery = null;
            Require(flow.StartEpisodeOrder(transfer, value => delivery = value), "Quest episode unavailable");
            deadline = Time.realtimeSinceStartup + 30;
            while (!bootstrap.IsSessionReady && Time.realtimeSinceStartup < deadline) yield return null;
            var test = CheckHandover(bootstrap, () => delivery, progress.CurrentMoney, progress.DayDrinkSalesCount);
            while (test.MoveNext()) yield return test.Current;
            inventory.SetCurrentChapter("Sector1");
            Require(settings.IsDeliveryUnlocked(inventory) && sectorBottles.All(SectorShopPolicy.CanSell)
                && !SectorShopPolicy.CanSell(QuestItemDef.Load("quest_bottle")), "Later chapter shop or delivery gate.");
            Checks.Add("Sector0 shop and delivery locked despite completed unlock, later chapter restores both");
        }

        private IEnumerator CheckHandover(BusinessBartendingBootstrap bootstrap,
            System.Func<BusinessOrderSessionResult> completed, int money, int sales)
        {
            yield return null;
            var session = bootstrap.ActiveSession;
            Require(session != null && session.Ready, "Handover session unavailable.");
            var shelf = FindFirstObjectByType<IngredientSelectionUI>(FindObjectsInactive.Include);
            var quest = QuestItemDef.Load("quest_bottle");
            var slot = shelf.GetComponentsInChildren<IngredientSlotUI>(true).Single(s => s.Definition == quest);
            var progress = GameProgress.Instance;
            int reputation = progress.Reputation;
            var screen = new Vector2(Screen.width, Screen.height) / 2;
            Require(quest != null && slot.isActiveAndEnabled && !slot.IsCheckedOut && !slot.IsDepleted,
                "Quest unavailable on active shelf.");
            var ticket = FindFirstObjectByType<OrderTicketUI>(FindObjectsInactive.Include);
            Require(ticket != null && ticket.GetComponentsInChildren<TMP_Text>(true)
                .Any(label => label.text.Contains(quest.displayName) && label.text.Contains("건네주세요")),
                "The drink memo did not switch to the handover item.");
            Require(bootstrap.TryPickUpCabinetItem("glass_rock", screen, out string reason), reason);
            Require(!session.TrySubmit(session.Rig.Interactor.Held, out _) && completed() == null,
                "A glass bypassed a required handover.");
            Require(session.Supply.TryReturnTool(out reason), reason);
            var pointer = new PointerEventData(EventSystem.current) { position = screen };
            slot.OnPointerEnter(pointer);
            Require(slot.HoverLabels != null && slot.HoverLabels.gameObject.activeInHierarchy
                && slot.HoverLabels.GetComponentsInChildren<TMP_Text>(true)
                    .Any(label => label.text == quest.displayName), "Missing quest hover name.");
            slot.OnPointerExit(pointer);
            Require(!slot.HoverLabels.gameObject.activeSelf, "Quest hover stuck.");
            shelf.OnSlotClicked(slot, screen);
            var input = session.Rig.Interactor;
            var body = input.Held;
            Require(body != null && session.Supply.IsHeldQuest(body, quest) && body.ingredient == null
                && slot.IsCheckedOut && body.Body != null && body.pickCollider.enabled,
                "Quest pickup, collision or checkout failed.");
            float top = body.Position.y;
            input.ReleaseWithVelocity(Vector2.zero);
            Require(!bootstrap.TryTakeFromShelf(quest, screen, out _) && !session.TrySubmit(body, out _),
                "Duplicate or unheld quest submitted.");
            float deadline = Time.realtimeSinceStartup + 3f;
            float table = session.Rig.environment.table.bounds.max.y;
            while (Time.realtimeSinceStartup < deadline && body != null
                && (body.SolidBounds.min.y > table + .08f || body.Body.linearVelocity.sqrMagnitude > .05f))
                yield return null;
            Require(body != null && body.Position.y < top && !body.IsHeld
                && Mathf.Abs(body.SolidBounds.min.y - table) < .08f && body.Body.linearVelocity.sqrMagnitude <= .05f,
                $"Quest did not settle on the table. initial {top}, bottom {body?.SolidBounds.min.y}, table {table}");
            Require(input.Pick(body, body.Position), "Quest could not be picked up from the table.");
            Require(bootstrap.TryReturnHeldBottleToShelf(out reason) && !slot.IsCheckedOut, "Quest return " + reason);
            Require(bootstrap.TryTakeFromShelf(quest, screen, out reason), reason);
            body = input.Held;
            var target = PlaceInServingArea(session, body);
            Require(input.ConsumePrimaryClick(target), "Quest serving click not handled.");
            var result = completed();
            Require(result != null && result.accepted && !result.technicalFailure && result.handedOverItemId == quest.id
                && result.evaluation == null && result.PaymentAmount == 0 && progress.CurrentMoney == money
                && progress.DayDrinkSalesCount == sales && progress.Reputation == reputation
                && progress.GetBottleAmount(quest.id, -1) == -1 && !session.TrySubmit(body, out _)
                && EpisodeCraftingResultMapper.Map(result) == CraftingJobResult.Good,
                "Handover changed evaluation, payment, inventory, sale or reputation.");
            yield return null;
            Require(!shelf.GetComponentsInChildren<IngredientSlotUI>(true).Any(s => s.Definition == quest),
                "Quest item leaked to next session.");
            Checks.Add("Quest shelf and hover, wrong glass blocked, pickup, table collision, re-grab, return, click handover once, no payment, stock or rating");
        }
    }
}
#endif
