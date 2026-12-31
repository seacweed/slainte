#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Slainte.Bartending.FluidGpuExperiment;
using Slainte.Business;
using Slainte.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace Slainte.Bartending
{
    // 에디터 검증 전용. 실제 영업 씬을 사용하되 저장은 억제하고 시작 전 진행 상태로 복원한다.
    [DefaultExecutionOrder(-30000)]
    public sealed partial class GpuCraftingIntegrationProbe : MonoBehaviour
    {
        public bool Done { get; private set; }
        public bool manualInspection;
        public bool Passed { get; private set; }
        public string Failure { get; private set; }
        public readonly List<string> Checks = new List<string>();
        private BusinessFlowBootstrap flow;
        private BusinessBartendingBootstrap bootstrap;
        private PlaytestProgressIsolation isolation;
        private BusinessOrderFlowSettings testSettings;
        private bool measuringEntry;
        private bool captureEntryFrameDetails;
        private const int EntryFrameDetailLimit = 4096;
        private readonly List<float> entryFrameTimes = new List<float>();
        private readonly List<float> craftingEntryFrameTimes = new List<float>();
        private readonly List<string> entryFrameDetails = new List<string>();
        private GameModeManager observedMode;
        private bool injectRenderClip;

        private void ApplyForeignRenderState(ScriptableRenderContext context, Camera camera)
        {
            if (!injectRenderClip || camera.name != "BartendingCamera") return;
            // 다른 카메라/에디터 패스가 남긴 작은 scissor 상태를 재현한다. 액체 합성은 이 상태에 의존하면 안 된다.
            using (var commands = new CommandBuffer())
            {
                commands.EnableScissorRect(new Rect(camera.pixelWidth * .35f, camera.pixelHeight * .35f,
                    camera.pixelWidth * .3f, camera.pixelHeight * .3f));
                context.ExecuteCommandBuffer(commands);
            }
        }

        private void Update()
        {
            if (measuringEntry)
            {
                float ms = Time.unscaledDeltaTime * 1000;
                entryFrameTimes.Add(ms);
                if (observedMode != null && observedMode.CurrentMode == GameMode.CraftingMode) craftingEntryFrameTimes.Add(ms);
                if (captureEntryFrameDetails && entryFrameDetails.Count < EntryFrameDetailLimit)
                    entryFrameDetails.Add($"{Time.frameCount},{ms:0.###},{observedMode?.CurrentMode},{flow?.OrderSessionController?.State}");
            }
        }

        private void Awake()
        {
            captureEntryFrameDetails = Environment.GetEnvironmentVariable("SLAINTE_CRAFTING_FRAME_TRACE") == "1";
            RenderPipelineManager.beginCameraRendering += ApplyForeignRenderState;
            observedMode = FindFirstObjectByType<GameModeManager>();
            isolation = PlaytestProgressIsolation.Attach(gameObject);
            flow = FindFirstObjectByType<BusinessFlowBootstrap>();
            if (flow == null) flow = gameObject.AddComponent<BusinessFlowBootstrap>();
            testSettings = Instantiate(BusinessOrderFlowSettings.LoadDefault());
            testSettings.autoStart = false;
            Require(flow.TryOverrideSettingsBeforeInitialization(testSettings), "Flow settings must be injected before initialization.");
        }

        private IEnumerator Start()
        {
            var tests = RunChecks();
            while (true)
            {
                bool more;
                try { more = tests.MoveNext(); }
                catch (Exception error)
                {
                    Failure = error + "\nCompleted checks:\n" + string.Join("\n", Checks);
                    Done = true;
                    Debug.LogException(error, this);
                    yield break;
                }
                if (!more) break;
                yield return tests.Current;
            }
            Passed = true;
            Done = true;
            isolation.RestoreNow();
            Debug.Log("[GpuCraftingIntegration] PASS: " + string.Join("; ", Checks));
        }

        private IEnumerator RunChecks()
        {
            float deadline = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < deadline && (!flow.IsRuntimeReady || !isolation.IsReady)) yield return null;
            Require(flow.IsRuntimeReady && isolation.IsReady, "Scene services did not initialize.");
            // 실제 사용자는 시작 페이드가 끝난 뒤 조작한다. 전환용 BlackScreen은 올바른 입력 차단 UI다.
            deadline = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < deadline && SceneTransitionManager.Instance != null
                && SceneTransitionManager.Instance.fadeCanvasGroup != null
                && SceneTransitionManager.Instance.fadeCanvasGroup.blocksRaycasts) yield return null;
            Require(SceneTransitionManager.Instance == null || SceneTransitionManager.Instance.fadeCanvasGroup == null
                || !SceneTransitionManager.Instance.fadeCanvasGroup.blocksRaycasts, "The initial scene fade did not complete.");
            bootstrap = FindFirstObjectByType<BusinessBartendingBootstrap>();
            Require(bootstrap != null, "Canvas manufacturing bootstrap missing.");
            var items = ItemDefCatalog.LoadFromResources();
            var recipes = CocktailRecipeDataLoader.LoadDefault(items);
            var visitDatabase = CustomerVisitDatabase.LoadDefault();
            var authoredOrder = visitDatabase.visits.Where(v => v != null)
                .SelectMany(v => v.orders.Where(o => o?.order != null).Select(o => new { visit = v, order = o.order }))
                .FirstOrDefault(candidate => candidate.order.orderType == CocktailOrderType.RecipeOrder
                    && recipes.TryGet(candidate.order.requestedRecipeId, out var definition)
                    && definition.isOrderable && (definition.requiredTechnique & (CocktailTechnique.Stir | CocktailTechnique.Shake)) == 0);
            Require(authoredOrder != null, "An authored customer/build recipe order is needed for the integration fixture.");
            recipes.TryGet(authoredOrder.order.requestedRecipeId, out var recipe);
            var dialogue = FindFirstObjectByType<DialogueController>();
            if (!manualInspection)
            {
                var dispenserFade = CheckDispenserDialogueFade(dialogue);
                while (dispenserFade.MoveNext()) yield return dispenserFade.Current;
            }

            BusinessOrderSessionResult result = null;
            var request = new OrderSessionRequest
            {
                sessionId = "gpu-integration-business", owner = OrderSessionOwner.Business,
                customerOrderKey = authoredOrder.order.key, customerVisitKey = authoredOrder.visit.visitKey,
                requestedRecipeId = recipe.id, presentOrder = true, presentFeedback = true,
                paymentCurrency = authoredOrder.order.paymentCurrency,
                applyProgressRewards = true, recordSale = true, clearCustomerOnComplete = true
            };
            bool sectorCheck = Array.IndexOf(Environment.GetCommandLineArgs(), "-sectorCheck") >= 0;
            bool questCheck = Array.IndexOf(Environment.GetCommandLineArgs(), "-questCheck") >= 0;
            if (sectorCheck)
            {
                GameProgress.Instance.SetCurrentChapter("Sector0");
                request.requestedRecipeId = "rec_001|rec_005";
            }
            else if (questCheck)
                request.requestedRecipeId = "quest_bottle";
            else if (!manualInspection)
            {
                // This suite needs the complete finite-stock shelf, including tropical juice.
                // Do not inherit a player's Sector0 chapter in this isolated legacy fixture.
                GameProgress.Instance.SetCurrentChapter(string.Empty);
            }
            int moneyBefore = GameProgress.Instance.CurrentMoney;
            int salesBefore = GameProgress.Instance.DayDrinkSalesCount;
            measuringEntry = !manualInspection;
            Require(flow.OrderSessionController.BeginOrder(request, value => result = value), "Business order was rejected.");
            deadline = Time.realtimeSinceStartup + (manualInspection ? 600 : 30);
            while (Time.realtimeSinceStartup < deadline && !bootstrap.IsSessionReady)
            {
                if (!manualInspection && flow.OrderSessionController.State == BusinessOrderSessionState.PresentingOrder && dialogue.IsOpen)
                    dialogue.Advance();
                yield return null;
            }
            Require(bootstrap.IsSessionReady, "GPU session did not become ready.");
            Checks.Add("authored customer arrival/order dialogue enters GPU crafting");
            var session = bootstrap.ActiveSession;
            if (questCheck)
            {
                var checks = CheckHandover(bootstrap, () => result, moneyBefore, salesBefore);
                while (checks.MoveNext()) yield return checks.Current;
                yield break;
            }
            if (sectorCheck)
            {
                var checks = CheckSectorOrder(session, () => result, moneyBefore, salesBefore);
                while (checks.MoveNext()) yield return checks.Current;
                yield break;
            }
            var firstRig = session.Rig;
            var firstTarget = session.Rig.inputCamera.targetTexture;
            if (manualInspection)
            {
                deadline = Time.realtimeSinceStartup + 600;
                while (Time.realtimeSinceStartup < deadline && result == null) yield return null;
                Require(result != null && result.outcome == OrderSessionOutcome.Served && !result.technicalFailure,
                    "Native UI inspection did not complete a submitted order.");
                Checks.Add("native UI order/selection/serving/customer feedback completed: " + result.grade);
                yield break;
            }
            for (int i = 0; i < 12; i++) yield return null;
            measuringEntry = false;
            entryFrameTimes.Sort();
            string entryTiming = $"entry frames: max={entryFrameTimes.Last():0.##} ms, p95={entryFrameTimes[(int)((entryFrameTimes.Count - 1) * .95f)]:0.##} ms";
            if (craftingEntryFrameTimes.Count > 0) entryTiming += $"; crafting-mode max={craftingEntryFrameTimes.Max():0.##} ms";
            System.IO.Directory.CreateDirectory("PlaytestEvidence/GpuCraftingIntegration20261104/TransitionRecheck");
            System.IO.File.WriteAllText("PlaytestEvidence/GpuCraftingIntegration20261104/TransitionRecheck/entry-timing.txt", entryTiming);
            if (captureEntryFrameDetails)
                System.IO.File.WriteAllLines("PlaytestEvidence/GpuCraftingIntegration20261104/TransitionRecheck/entry-frames.csv", entryFrameDetails);
            Checks.Add(entryTiming);
            session.Rig.Interactor.InputSuspended = true; // 재현 중 실제 마우스가 객체를 건드리지 않게 한다.
            session.Rig.Interactor.enabled = false; // 카메라 전환 완료가 InputSuspended를 풀어도 고정 입력에 OS 포인터가 섞이지 않게 한다.
            Require(session.GetComponentsInChildren<LiquidPool>().Length == 0
                && session.GetComponentsInChildren<GpuLiquidSystem>().Length == 0, "Legacy manufacturing was instantiated.");
            Checks.Add("GPU-only runtime in the authored Canvas");

            Require(BartendingViewport.TryGetInputScreenRect(out var screenRect), "Viewport rectangle missing.");
            var gameRect = Slainte.Shared.Display.GameAspect.GameScreenRect;
            Require(Vector2.Distance(screenRect.min, gameRect.min) < 1
                && Vector2.Distance(screenRect.max, gameRect.max) < 1, "Manufacturing does not fill the complete game area.");
            var front = FindFirstObjectByType<FrontCameraRig>().FrontWorld;
            Vector3 originalScale = front.localScale;
            Vector2 originalPosition = front.anchoredPosition;
            front.localScale *= 1.2f;
            front.anchoredPosition += new Vector2(80, 30);
            Canvas.ForceUpdateCanvases();
            bool staysFullScreen = BartendingViewport.TryGetInputScreenRect(out var zoomedRect)
                && Vector2.Distance(zoomedRect.min, gameRect.min) < 1
                && Vector2.Distance(zoomedRect.max, gameRect.max) < 1;
            front.localScale = originalScale;
            front.anchoredPosition = originalPosition;
            Canvas.ForceUpdateCanvases();
            Require(staysFullScreen, "Backdrop zoom or pan resized the manufacturing area.");
            Checks.Add("manufacturing fills the complete game area independently of backdrop zoom/pan");
            Require(session.Viewport.TryGetWorldRect(out var worldRect) && worldRect.width > 0 && worldRect.height > 0,
                "Full viewport geometry must include its maximum edges.");
            var screen = screenRect.center;
            Require(!session.Rig.Interactor.IsPointerBlocked(screen), "Passive scene graphics block manufacturing input. "
                + session.Rig.Interactor.DescribePointerBlockers(screen));
            Require(BartendingViewport.TryGetPointerWorldPosition(null, screen, out var world), "Canvas pointer mapping failed.");
            Require(Vector2.Distance(screen, BartendingViewport.GetPointerScreenPosition(null, world)) < 1, "Viewport round trip drifted.");
            Checks.Add("Canvas/world pointer round trip");
            CheckIceOnlyDispenser(session, worldRect);
            var shopCatalog = Resources.Load<LiquorShopCatalog>(ProjectResourcePaths.BartendingShopCatalog);
            var stock = shopCatalog != null ? shopCatalog.bottles.FirstOrDefault(d => d != null && d.item != null) : null;
            Require(stock != null, "Bottle inventory definition missing.");
            var tropicalJuice = shopCatalog.bottles.FirstOrDefault(d => d?.item != null && d.item.id == "item_1001");
            Require(tropicalJuice != null, "Tropical Juice is missing from the production shelf.");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-mixQA") >= 0)
            {
                var layeringTests = CheckLayering(session, worldRect, tropicalJuice.item);
                while (layeringTests.MoveNext()) yield return layeringTests.Current;
                yield break;
            }
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-physicsAudit") >= 0)
            {
                var failures = new System.Collections.Generic.List<string>();
                foreach (var check in new[] { CheckPhysicsMotion(session, tropicalJuice, worldRect),
                    CheckPhysicsTransfer(session, tropicalJuice, worldRect), CheckPhysicsIce(session, tropicalJuice, worldRect),
                    CheckPhysicsShakeEnergy(session, tropicalJuice, worldRect) })
                {
                    while (true)
                    {
                        try { if (!check.MoveNext()) break; }
                        catch (System.Exception e) { failures.Add(e.ToString()); break; }
                        yield return check.Current;
                    }
                }
                Require(failures.Count == 0, string.Join("\n", failures));
                yield break;
            }
            CheckLiquidScreenEdges(session, tropicalJuice.item);
            var breaks = CheckCabinetBreakage(session);
            while (breaks.MoveNext()) yield return breaks.Current;
            CheckSizePreview(session, tropicalJuice, worldRect);
            CheckProductionControls(session, tropicalJuice, worldRect);
            CheckSpoonSpin(session, worldRect);
            var stirProgress = CheckStirProgress(session, tropicalJuice.item, worldRect);
            while (stirProgress.MoveNext()) yield return stirProgress.Current;
            var shakerReview = CheckShakerReview(session, tropicalJuice, worldRect);
            while (shakerReview.MoveNext()) yield return shakerReview.Current;
            var glassSurfaces = CheckGlassSurfaces(session, worldRect);
            while (glassSurfaces.MoveNext()) yield return glassSurfaces.Current;
            var assembly = CheckShakerAssembly(session, tropicalJuice, worldRect);
            while (assembly.MoveNext()) yield return assembly.Current;
            var shakeFrames = CheckShakeRendering(session, tropicalJuice, worldRect);
            while (shakeFrames.MoveNext()) yield return shakeFrames.Current;
            var coverage = CheckLiquidRenderCoverage(session, tropicalJuice);
            while (coverage.MoveNext()) yield return coverage.Current;

            var shelfAndFalls = CheckShelfSizesAndFalls(session, shopCatalog);
            while (shelfAndFalls.MoveNext()) yield return shelfAndFalls.Current;
            var sharedReturnArea = CheckSharedReturnArea(session, stock);
            while (sharedReturnArea.MoveNext()) yield return sharedReturnArea.Current;
            GameProgress.Instance.SetBottleAmount(stock.InventoryId, stock.unitVolume * 2);
            float totalBefore = session.Supply.GetTotalAmount(stock);
            Require(bootstrap.TryTakeFromShelf(stock, screen, out var reason), reason);
            var bottle = session.Rig.Interactor.Held;
            Require(bottle != null && bottle.kind == LabItemKind.Bottle, "Shelf did not supply a GPU bottle.");
            Require(Mathf.Abs(session.Supply.GetTotalAmount(stock) - totalBefore) < .001f, "Taking a bottle changed total stock.");
            Require(Mathf.Abs(bottle.remainingMl - totalBefore) < .01f, "The deployed bottle does not hold the full stock.");
            Require(session.Supply.IsBottleDeployed(stock) && Mathf.Abs(session.Supply.GetShelfAmount(stock) - totalBefore) < .01f,
                "The deployed bottle hid its stock from the shelf.");
            session.Rig.Interactor.BeginRotation();
            session.Rig.Interactor.RotateBy(110);
            bottle.ApplyHeldPose();
            float remainingBefore = bottle.remainingMl;
            // 방출은 각도 이력 캡처를 포함한 실제 월드 틱으로 재현한다.
            for (int i = 0; i < 25; i++) session.Rig.World.TickLiquid(.02f);
            float used = remainingBefore - bottle.remainingMl;
            Require(used > 0, "Bottle emission did not consume stock.");
            Require(Mathf.Abs(session.Supply.GetTotalAmount(stock) - (totalBefore - used)) < .01f, "Stock was not updated during emission.");
            session.Supply.SynchronizeConsumption();
            Require(Mathf.Abs(session.Supply.GetTotalAmount(stock) - (totalBefore - used)) < .01f, "GPU emission and total stock differ.");
            Require(bootstrap.TryReturnHeldBottleToShelf(out reason), reason);
            Require(Mathf.Abs(session.Supply.GetShelfAmount(stock) - (totalBefore - used)) < .01f, "Bottle return changed stock.");
            session.Supply.AddDeliveredBottle(stock);
            Require(Mathf.Abs(session.Supply.GetTotalAmount(stock) - Mathf.Min(stock.MaxAmount, totalBefore - used + stock.unitVolume)) < .01f, "Delivery stock differs.");
            Checks.Add("bottle supply/emission/return/delivery stock");

            var glassId = "glass_" + recipe.glassId;
            Require(bootstrap.TryPickUpCabinetItem(glassId, screen, out reason), reason);
            var glass = session.Rig.Interactor.Held;
            Require(glass != null && glass.kind == LabItemKind.Glass, "Cabinet did not supply a GPU glass.");
            var interaction = CheckBottleGlassInteraction(session, glass, stock);
            while (interaction.MoveNext()) yield return interaction.Current;
            var lowerSweep = CheckHeldGlassAtLowerEdge(session, glass);
            while (lowerSweep.MoveNext()) yield return lowerSweep.Current;
            var ingredient = recipe.ingredients[0].item;
            Require(session.Rig.Liquid.Fill(glass, ingredient, 5) > 0, "Storage fixture fill failed.");
            session.Rig.World.TickLiquid(.02f);
            session.Rig.Liquid.ReadbackNow();
            int filledFrame = Time.frameCount;
            while (session.Rig.Liquid.LastRenderedSurfaceFrame < filledFrame && Time.frameCount - filledFrame < 30)
                yield return null;
            uint originalId = glass.Id;
            double originalMl = session.Rig.Liquid.IngredientsIn(glass.Id).Values.Sum();
            var layers = (IDictionary)typeof(FluidExperimentGpuLiquid).GetField("ownedLiquidLayers", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(session.Rig.Liquid);
            object renderedLayer = layers[originalId];
            var liquidArt = renderedLayer?.GetType().GetField("renderer").GetValue(renderedLayer) as MeshRenderer;
            Require(liquidArt != null && originalMl > 0, "Filled glass did not have a rendered liquid layer to fade.");
            session.UpdateReturnPreview(screen, .18f);
            Require(session.Supply.TryReturnTool(out reason), reason);
            Require(glass.IsStored && !glass.gameObject.activeSelf, "Tool was not stored.");
            Require(!layers.Contains(originalId), "Stored glass did not detach its rendered liquid layer.");
            CheckReturnedArtFade(session, screen, liquidArt);
            Require(bootstrap.TryPickUpCabinetItem(glassId, screen, out reason), reason);
            Require(session.Rig.Interactor.Held == glass && glass.Id == originalId, "Restoring the glass changed its identity.");
            Require(BartendingViewport.TryGetPointerWorldPosition(null, screen, out var restoredPoint)
                && Vector2.Distance(glass.Position, restoredPoint) < .01f,
                $"Restored glass missed its pointer: body={glass.Position}, expected={restoredPoint}.");
            session.Rig.Liquid.ReadbackNow();
            Require(Math.Abs(session.Rig.Liquid.IngredientsIn(glass.Id).Values.Sum() - originalMl) < .01, "Storage lost contents.");
            Checks.Add("filled glass fades its retained liquid surface while storage/restoration preserves identity and ml");

            session.Rig.Liquid.ResetSimulation();
            Vector2 servingScreen = PlaceInServingArea(session, glass);
            foreach (var part in recipe.ingredients)
                Require(Math.Abs(session.Rig.Liquid.Fill(glass, part.item, part.targetMl) - part.targetMl) < .01, "Recipe fixture did not fit the glass.");
            Require(!session.TrySubmit(glass, out _), "Unprocessed GPU spawns were submitted.");
            session.Rig.World.TickLiquid(.02f);
            AddRequiredIce(session, glass, recipe);
            var renderedBefore = session.Rig.Liquid.RenderedSurfaceFrames;
            for (int i = 0; i < 8; i++) yield return null;
            Require(session.Rig.Liquid.RenderedSurfaceFrames > renderedBefore
                && string.IsNullOrEmpty(session.Rig.Liquid.SurfaceRenderingError), "GPU liquid was not rendered through the game camera.");
            Checks.Add("GPU surface rendered through the production RenderTexture camera");
            System.IO.Directory.CreateDirectory("PlaytestEvidence/GpuCraftingIntegration20261104/ProductionRecheck");
            ScreenCapture.CaptureScreenshot("PlaytestEvidence/GpuCraftingIntegration20261104/ProductionRecheck/production-good-cocktail.png");
            yield return null;
            var dispenser = session.Rig.World.Dispenser;
            Require(session.Rig.Interactor.ConsumePrimaryClick(servingScreen), "The serving click was not consumed. "
                + $"held={session.Rig.Interactor.Held}, position={glass.Position}, target={glass.TargetPosition}, screen={servingScreen}; "
                + session.Rig.Interactor.DescribePointerBlockers(servingScreen));
            deadline = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < deadline && result == null)
            {
                if (dialogue.IsOpen) dialogue.Advance();
                yield return null;
            }
            Require(result != null && result.outcome == OrderSessionOutcome.Served && !result.technicalFailure, "GPU result did not reach the business order.");
            Require(result.grade == OrderEvaluationGrade.Good, "The exact GPU recipe was not graded Good.");
            Require(GameProgress.Instance.CurrentMoney == moneyBefore + result.moneyDelta
                && GameProgress.Instance.DayDrinkSalesCount == salesBefore + 1, "Business payment/sale was not applied exactly once.");
            Require(!session.TrySubmit(glass, out _), "Duplicate submission was accepted.");
            Checks.Add("serving-area input/evaluation/customer feedback/payment/duplicate guard");
            yield return null;
            Require(bootstrap.ActiveSession == null && BartendingViewport.Active == null, "Manufacturing teardown leaked its viewport.");
            Require(bootstrap.IsGpuPrepared && firstRig.Ready && firstTarget.IsCreated(), "Standby released prepared GPU resources.");

            result = null;
            var node = new EpisodeNode { craftingOrderTarget = recipe.id, craftingPaymentEnabled = false };
            Require(EpisodeCraftingBridge.TryBuildRequest(node, "gpu-integration-episode", out var episodeRequest), "Episode request conversion failed.");
            Require(flow.StartEpisodeOrder(episodeRequest, value => result = value), "Episode manufacturing did not start.");
            deadline = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < deadline && !bootstrap.IsSessionReady) yield return null;
            Require(bootstrap.IsSessionReady, "The second GPU session did not initialize.");
            session = bootstrap.ActiveSession;
            Require(session.Rig == firstRig && session.Rig.inputCamera.targetTexture == firstTarget,
                "Repeated crafting reallocated its GPU rig or viewport target.");
            Require(dispenser.Mode == FluidExperimentDispenserMode.Ice && !dispenser.IsDispensing
                && dispenser.bodyRenderer.sprite == dispenser.iceSprite,
                "The reused hose did not reset to idle ice mode for the next order.");
            Checks.Add("the hose starts the next order in idle ice mode");
            Checks.Add("prepared GPU rig/RenderTexture reused across business and episode sessions");
            session.Rig.Interactor.InputSuspended = true;
            session.Rig.Interactor.enabled = false;
            Require(bootstrap.TryPickUpCabinetItem(glassId, screen, out reason), reason);
            glass = session.Rig.Interactor.Held;
            foreach (var part in recipe.ingredients) session.Rig.Liquid.Fill(glass, part.item, part.targetMl);
            session.Rig.World.TickLiquid(.02f);
            AddRequiredIce(session, glass, recipe);
            int episodeMoney = GameProgress.Instance.CurrentMoney;
            Require(session.TrySubmit(glass, out reason), reason);
            Require(result != null && EpisodeCraftingResultMapper.Map(result) == CraftingJobResult.Good, "Episode result mapping failed.");
            Require(GameProgress.Instance.CurrentMoney == episodeMoney, "An unpaid episode granted business payment.");
            yield return null;
            Require(bootstrap.ActiveSession == null, "Episode teardown left a GPU session.");
            Checks.Add("episode request/result mapping and repeated session teardown");
        }

        // 호출 횟수만으로 화면 잘림을 놓치지 않도록 실제 카메라 출력의 아홉 위치에서 알파를 읽는다.
        // Exercise the production supply entrypoints so the Canvas measurements reach
        // the same instances players pick up.
        private IEnumerator CheckShelfSizesAndFalls(GpuCraftingSession session, LiquorShopCatalog catalog)
        {
            var ingredients = FindFirstObjectByType<IngredientSelectionUI>();
            var tools = FindFirstObjectByType<ToolSelectionUI>();
            BartendingViewport.TryGetInputScreenRect(out var screen);
            int bottles = 0, cabinetItems = 0;
            var details = new List<string>();
            void CheckHeight(FluidExperimentBody body, Vector2 expected, string id)
            {
                body.ApplyHeldPose();
                Physics2D.SyncTransforms();
                var renderer = BartendingNativeSpriteSizer.FindReferenceRenderer(body.gameObject);
                float height = renderer.bounds.size.y;
                float target = expected.y * session.Supply.DeployedScale;
                Require(Mathf.Abs(height - target) < .005f, $"Deployed size mismatch for {id}: {height} vs {target}.");
                if (body.kind == LabItemKind.Bottle && body.pickCollider is BoxCollider2D grip)
                    Require(body.Contains(body.LocalToWorld(grip.offset))
                        && !body.Contains(body.LocalToWorld(grip.offset + grip.size * .45f)),
                        $"Bottle hit test missed its grip or accepted the empty upper corner of {id}.");
                if (body.kind == LabItemKind.Glass)
                    Require(body.GetComponentsInChildren<SpriteRenderer>().Count(r => Mathf.Approximately(r.color.a, .6f)) == 2,
                        $"Glass tint layers not applied on {id}.");
                if (body.kind == LabItemKind.Shaker)
                    Require(Mathf.Approximately(body.shakerStrainerArt.color.a, 1), "The strainer must be opaque.");
                details.Add($"{id}: shelf={expected}, deployedHeight={height:0.####}, scale={body.transform.localScale}");
            }
            foreach (var definition in catalog.bottles)
            {
                if (definition == null || definition is GarnishDef
                    || !ingredients.TryGetShelfWorldSize(definition.InventoryId, out var expected)) continue;
                GameProgress.Instance.SetBottleAmount(definition.InventoryId, definition.unitVolume * 2);
                Require(bootstrap.TryTakeFromShelf(definition, screen.center, out var reason), reason);
                CheckHeight(session.Rig.Interactor.Held, expected, definition.InventoryId);
                Require(bootstrap.TryReturnHeldBottleToShelf(out reason), reason);
                bottles++;
            }
            var cabinet = Resources.Load<ToolCabinetCatalog>(ProjectResourcePaths.BartendingToolCabinetCatalog);
            var ids = cabinet.glasses.Where(d => d != null).Select(d => d.StableId)
                .Concat(cabinet.tools.Where(d => d != null).Select(d => d.StableId));
            var labels = FindFirstObjectByType<BartendingInteractionOverlay>();
            Require(labels != null, "GPU vessel contents overlay is missing.");
            foreach (string id in ids)
            {
                if (!tools.TryGetShelfWorldSize(id, out var expected)) continue;
                Require(bootstrap.TryPickUpCabinetItem(id, screen.center, out var reason), reason);
                var body = session.Rig.Interactor.Held;
                CheckHeight(body, expected, id);
                bool isGlass = cabinet.TryGetGlass(id, out var glassDefinition);
                if (isGlass)
                    Require(body.kind == LabItemKind.Glass && Mathf.Approximately(body.capacityMl, glassDefinition.capacityMl),
                        $"GPU glass capacity differs from its cabinet definition: {id}.");
                bool hasContentsLabel = isGlass || body.kind is LabItemKind.Jigger or LabItemKind.Shaker;
                void CheckContentsLabel(float amount)
                {
                    string expectedMl = isGlass ? $"{amount:0.#} / {glassDefinition.capacityMl:0.#} ml" : $"{amount:0.#} ml";
                    Require(labels.TryGetGpuVesselContentsText(body, out var text)
                        && (isGlass ? text == expectedMl : text.EndsWith(expectedMl, StringComparison.Ordinal)),
                        $"GPU contents label for {id} was '{text}', expected '{expectedMl}'.");
                }
                if (hasContentsLabel)
                {
                    var labelIngredient = catalog.bottles.First(d => d != null && d.item != null).item;
                    session.Rig.Liquid.ResetSimulation();
                    float expectedTotal = 0;
                    for (int sample = 0; sample < 2; sample++)
                    {
                        const float amount = .5f;
                        float filled = session.Rig.Liquid.Fill(body, labelIngredient, amount);
                        Require(Mathf.Abs(filled - amount) < .001f, $"Volume label fixture did not fit {id}: {filled} ml.");
                        expectedTotal += amount;
                        session.Rig.World.TickLiquid(.02f);
                        session.Rig.Liquid.ReadbackNow();
                        yield return new WaitForSecondsRealtime(.15f);
                        CheckContentsLabel(expectedTotal);
                    }
                    session.Rig.Liquid.ResetSimulation();
                    session.Rig.World.TickLiquid(.02f);
                    session.Rig.Liquid.ReadbackNow();
                    yield return new WaitForSecondsRealtime(.15f);
                    CheckContentsLabel(0);
                }
                Vector3 scale = body.transform.localScale;
                Require(session.Supply.TryReturnTool(out reason), reason);
                if (hasContentsLabel)
                {
                    yield return new WaitForSecondsRealtime(.15f);
                    Require(!labels.TryGetGpuVesselContentsText(body, out _), $"Stored GPU vessel {id} retained its volume label.");
                }
                Require(bootstrap.TryPickUpCabinetItem(id, screen.center, out reason), reason);
                Require(session.Rig.Interactor.Held == body && body.transform.localScale == scale, "Cabinet restore changed scale or identity.");
                if (hasContentsLabel)
                {
                    yield return new WaitForSecondsRealtime(.15f);
                    CheckContentsLabel(0);
                    Checks.Add(id + " live contents label updates 0.5 -> 1 -> 0 ml and follows storage/restoration");
                }
                Require(session.Supply.TryReturnTool(out reason), reason);
                cabinetItems++;
            }
            Require(bottles > 0 && cabinetItems == 7, $"Shelf coverage incomplete: {bottles} bottles, {cabinetItems} cabinet items.");
            session.Rig.Liquid.ResetSimulation();
            float floor = session.Rig.environment.table.bounds.max.y;
            var ingredient = catalog.bottles.First(d => d != null && d.item != null).item;
            var point = new Vector2(0, floor + .7f);
            for (int i = 0; i < 4; i++)
                Require(session.Rig.Liquid.TryEmit(point + Vector2.right * i * .08f, Vector2.zero,
                    ingredient, session.Rig.Liquid.ParticleVolumeMl, 0), "Spill fixture emission failed.");
            var ice = session.Rig.Spawn(session.Rig.World.Dispenser.icePrefab, point + Vector2.right * 2);
            ice.MarkPlaced();
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
            session.Rig.Liquid.ReadbackNow();
            Require(session.Rig.Liquid.Snapshot.Any(p => p.Active != 0 && p.Position.y < floor - .1f),
                "Spilled liquid did not fall through the table.");
            Require(ice != null && ice.Position.y < floor - .1f, "Loose ice did not fall through the table.");
            for (int i = 0; i < 100; i++) yield return new WaitForFixedUpdate();
            yield return null;
            session.Rig.Liquid.ReadbackNow();
            Require(session.Rig.Liquid.SnapshotTotalMl < .001f, "Offscreen spill did not drain.");
            Require(ice == null, "Offscreen loose ice was not retired.");
            const string folder = "PlaytestEvidence/GpuCraftingIntegration20261104/ShelfAndFalls20261108/";
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.WriteAllLines(folder + "shelf-sizes.txt", details);
            Checks.Add($"scale {session.Supply.DeployedScale:P0} for {bottles} bottles and {cabinetItems} tools/glasses; glass and strainer opacity, restore scale stable; liquid/ice cross table and retire below bounds");
        }

        private void CheckLiquidScreenEdges(GpuCraftingSession session, ItemDef ingredient)
        {
            var rig = session.Rig;
            var liquid = rig.Liquid;
            var env = rig.environment;
            float left = env.leftBoundary.bounds.max.x;
            float right = env.rightBoundary.bounds.min.x;
            float top = env.topBoundary.bounds.min.y;
            float midX = env.topBoundary.bounds.center.x;
            float midY = env.leftBoundary.bounds.center.y;
            float ml = liquid.ParticleVolumeMl;
            liquid.ResetSimulation();
            try
            {
                Require(liquid.TryEmit(new Vector2(left + .25f, midY), Vector2.left * 8f, ingredient, ml, 0)
                    && liquid.TryEmit(new Vector2(right - .25f, midY), Vector2.right * 8f, ingredient, ml, 0)
                    && liquid.TryEmit(new Vector2(midX, top - .25f), Vector2.up * 8f, ingredient, ml, 0),
                    "Could not emit screen-edge test liquid.");
                for (int i = 0; i < 6; i++) rig.World.TickLiquid(.02f);
                liquid.ReadbackNow();
                var free = liquid.Snapshot.Where(p => p.Active != 0 && p.VesselId == 0).ToArray();
                Require(free.Length == 3 && Mathf.Abs(liquid.SnapshotTotalMl - 3 * ml) < .001f,
                    "Screen edges removed liquid before it could leave the viewport.");
                float beyondLeft = left - free.Min(p => p.Position.x);
                float beyondRight = free.Max(p => p.Position.x) - right;
                float beyondTop = free.Max(p => p.Position.y) - top;
                string distances = $"outside viewport: left={beyondLeft:F3}, right={beyondRight:F3}, top={beyondTop:F3}";
                Require(beyondLeft > .1f && beyondRight > .1f && beyondTop > .1f, "Liquid hit screen bounds. " + distances);
                for (int i = 0; i < 194; i++) rig.World.TickLiquid(.02f);
                liquid.ReadbackNow();
                var ledger = liquid.Ledger.Total;
                Require(liquid.SnapshotTotalMl < .001f && Math.Abs(ledger.RetiredMl - 3 * ml) < .001
                    && Math.Abs(ledger.ConservationErrorMl) < .001, "Offscreen liquid was not fully retired.");
                Checks.Add($"free liquid {distances}, retired={ledger.RetiredMl:F2} ml");
            }
            finally { liquid.ResetSimulation(); }

            // 화면 벽을 액체에서 제외해도, 들고 있는 잔은 모서리에 멈추고 내용물을 유지해야 한다.
            var prefab = session.Supply.FindBody(LabItemKind.Glass, "rock");
            var glass = rig.Spawn(prefab, new Vector2(midX, midY),
                scale: session.Supply.GetShelfScale(prefab, "glass_rock"));
            try
            {
                glass.SetHeld(true);
                foreach (float x in new[] { left - 1f, right + 1f })
                {
                    glass.SetHeldPose(new Vector2(x, top + 1f), 0);
                    glass.ApplyHeldPose();
                    Physics2D.SyncTransforms();
                    var bounds = glass.SolidBounds;
                    float gap = x < left ? bounds.min.x - left : right - bounds.max.x;
                    Require(Mathf.Abs(gap) < .03f && Mathf.Abs(bounds.max.y - top) < .03f,
                        $"Held glass missed the screen boundary: side={gap:F3}, top={top - bounds.max.y:F3}");
                }
                glass.SynchronizeHistory();
                Require(Mathf.Abs(liquid.Fill(glass, ingredient, 10f) - 10f) < .01f, "Edge glass fill failed.");
                for (int i = 0; i < 40; i++) rig.World.TickLiquid(.02f);
                liquid.ReadbackNow();
                Require(Mathf.Abs(liquid.VolumeIn(glass.Id) - 10f) < .01f, "Glass lost liquid at the screen edge.");
                Checks.Add("held glass constrained at both top corners, 10 ml retained at the edge");
            }
            finally
            {
                glass.gameObject.SetActive(false);
                Destroy(glass.gameObject);
                liquid.ResetSimulation();
            }
        }

        private void CheckIceOnlyDispenser(GpuCraftingSession session, Rect worldRect)
        {
            var world = session.Rig.World;
            var dispenser = world.Dispenser;
            var interactor = session.Rig.Interactor;
            Require(dispenser != null, "Production hose is missing.");
            foreach (Vector2 modeButton in new[] { dispenser.IceButtonWorld, dispenser.HotButtonWorld })
            {
                Require(interactor.PickAt(modeButton) && interactor.HeldDispenser == null
                    && interactor.Held == null && dispenser.State == FluidExperimentDispenserState.Docked
                    && dispenser.Mode == FluidExperimentDispenserMode.Ice && dispenser.bodyRenderer.sprite == dispenser.iceSprite,
                    "A mode button changed the ice-only hose or picked up an item.");
            }

            var existingItems = new HashSet<FluidExperimentBody>(world.Items);
            Physics2D.SyncTransforms();
            Require(interactor.PickAt(dispenser.Body.LocalToWorld(Vector2.zero)) && interactor.HeldDispenser == dispenser,
                "The ice-only hose could not be picked up by its handle.");
            try
            {
                float floorY = session.Rig.environment.table.bounds.max.y;
                interactor.MoveHeld(new Vector2(worldRect.center.x, Mathf.Lerp(floorY, worldRect.yMax, .68f)));
                Physics2D.SyncTransforms();
                float remaining = dispenser.RemainingMl;
                int count = dispenser.SpawnedIceCount;
                dispenser.SetDispensing(true);
                dispenser.Tick(Mathf.Max(.02f, dispenser.iceInterval));
                Require(dispenser.SpawnedIceCount == count + 1 && Mathf.Approximately(dispenser.RemainingMl, remaining - 10f)
                    && world.Items.Count(item => item != null && item.kind == LabItemKind.Ice && !existingItems.Contains(item)) == 1,
                    "The held hose did not release exactly one ice cube: " + dispenser.BlockedReason);
            }
            finally
            {
                interactor.ReleaseWithVelocity(Vector2.zero);
                foreach (var item in world.Items.Where(item => item != null && item.kind == LabItemKind.Ice && !existingItems.Contains(item)).ToArray())
                {
                    item.gameObject.SetActive(false);
                    Destroy(item.gameObject);
                }
                dispenser.ResetDispenser();
            }
            Checks.Add("ice-only hose consumes both mode-button clicks and dispenses ice when held");
        }

        private IEnumerator CheckDispenserDialogueFade(DialogueController dialogue)
        {
            float deadline = Time.realtimeSinceStartup + 10;
            while (!bootstrap.IsGpuPrepared && Time.realtimeSinceStartup < deadline) yield return null;
            Require(bootstrap.IsGpuPrepared, "The docked dispenser was not prepared.");
            var session = FindFirstObjectByType<GpuCraftingSession>();
            var dock = session.Viewport.transform.Find("DockedDispenser");
            Require(dock != null, "The dispenser is missing its idle view.");
            var dispenser = session.Rig.World.Dispenser;
            var handle = dock.Find("Handle")?.GetComponent<UnityEngine.UI.Image>();
            Require(dispenser != null && dispenser.Mode == FluidExperimentDispenserMode.Ice && !dispenser.IsDispensing
                && dispenser.bodyRenderer.sprite == dispenser.iceSprite && handle != null && handle.sprite == dispenser.iceSprite,
                "The prepared hose did not show idle ice mode.");
            var orderTicket = FindFirstObjectByType<OrderTicketUI>();
            var output = session.Viewport.transform;
            while (output.parent != null && orderTicket != null && !orderTicket.transform.IsChildOf(output.parent))
                output = output.parent;
            var viewportParent = output.parent;
            var orderLayer = orderTicket != null ? orderTicket.transform : null;
            while (orderLayer != null && orderLayer.parent != null && orderLayer.parent != viewportParent)
                orderLayer = orderLayer.parent;
            Require(orderLayer != null && orderLayer.parent == viewportParent
                && viewportParent != null && orderLayer.GetSiblingIndex() > output.GetSiblingIndex(),
                "The dispenser must render behind the order ticket.");
            var group = dock.GetComponent<CanvasGroup>();
            Require(!group.blocksRaycasts && !session.Rig.inputCamera.enabled, "The idle hose must not own input or a running GPU camera.");
            deadline = Time.realtimeSinceStartup + 3;
            while (group.alpha < .999f && Time.realtimeSinceStartup < deadline) yield return null;
            Canvas.ForceUpdateCanvases();
            Require(group.alpha >= .999f && handle.canvasRenderer.GetInheritedAlpha() >= .999f,
                "The hose did not appear in the full bar view.");

            dialogue.ShowSingleLine("회귀 검사", "호스 페이드", Color.white);
            bool passedThroughFade = false;
            deadline = Time.realtimeSinceStartup + 3;
            while (group.alpha > .001f && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                passedThroughFade |= group.alpha > .001f && group.alpha < .999f;
            }
            Require(passedThroughFade && group.alpha <= .001f, "The hose did not fade away during dialogue.");
            dialogue.HideImmediate();
            deadline = Time.realtimeSinceStartup + 3;
            while (group.alpha < .999f && Time.realtimeSinceStartup < deadline) yield return null;
            Canvas.ForceUpdateCanvases();
            Require(group.alpha >= .999f && handle.canvasRenderer.GetInheritedAlpha() >= .999f,
                "The hose did not return after dialogue closed.");
            Checks.Add($"docked hose fades behind the order ticket with the GPU camera off ({Screen.width}x{Screen.height})");
        }

        private IEnumerator CheckSharedReturnArea(GpuCraftingSession session, LiquorBottleDef stock)
        {
            var settings = Resources.Load<BusinessBartendingSettings>(ProjectResourcePaths.BartendingSettings);
            Rect area = Slainte.Shared.Display.GameAspect.NormalizedToScreenRect(settings.shelfReturnAreaNormalized);
            var bindings = FindFirstObjectByType<BartendingLayoutBindings>();
            var authoredArea = bindings != null ? bindings.ShelfReturnArea : null;
            if (authoredArea != null)
            {
                var corners = new Vector3[4];
                authoredArea.GetWorldCorners(corners);
                var camera = BartendingViewport.GetCanvasCamera(authoredArea);
                var min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                var max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
                area = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
            var ingredients = FindFirstObjectByType<IngredientSelectionUI>();
            var tools = FindFirstObjectByType<ToolSelectionUI>();
            Require(ingredients.ContainsReturnPoint(area.center) && tools.ContainsReturnPoint(area.center),
                "Bottle and tool returns do not share the configured rectangle.");
            foreach (var point in new[] { new Vector2(area.center.x, area.yMin - 5),
                new Vector2(area.center.x, area.yMax + 5), new Vector2(area.xMin - 5, area.center.y) })
                Require(!ingredients.ContainsReturnPoint(point) && !tools.ContainsReturnPoint(point),
                    "Return accepted outside the shared rectangle.");
            BartendingViewport.TryGetInputScreenRect(out var screen);
            GameProgress.Instance.SetBottleAmount(stock.InventoryId, stock.unitVolume * 2);
            Require(bootstrap.TryTakeFromShelf(stock, screen.center, out var reason), reason);
            var bottle = session.Rig.Interactor.Held;
            var slot = ingredients.GetComponentsInChildren<IngredientSlotUI>(true)
                .FirstOrDefault(candidate => candidate.Definition == stock);
            Require(slot != null && slot.IsCheckedOut && !slot.IsDepleted,
                "A stocked bottle slot did not switch to its checked-out state.");
            session.Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            Require(!bootstrap.TryTakeFromShelf(stock, screen.center, out _)
                && !bootstrap.TryPlaceBottleFromShelf(stock, out _), "The same bottle was taken twice.");
            bottle.remainingMl = 0;
            session.Supply.SynchronizeConsumption();
            Require(slot.IsCheckedOut && slot.IsDepleted, "Empty deployed bottle lost its slot state.");
            session.Supply.AddDeliveredBottle(stock);
            session.Supply.SynchronizeConsumption();
            Require(slot.IsCheckedOut && !slot.IsDepleted
                && Mathf.Abs(bottle.remainingMl - stock.unitVolume) < .01f
                && Mathf.Abs(session.Supply.GetTotalAmount(stock) - bottle.remainingMl) < .01f
                && !bootstrap.TryTakeFromShelf(stock, screen.center, out _),
                "Delivery to an empty deployed bottle desynchronized the slot, bottle or inventory.");
            Checks.Add("empty deployed bottle refills in place without duplicate checkout or stock loss");
            Require(session.Rig.Interactor.Pick(bottle, bottle.Position), "The checked-out bottle could not be picked up again.");
            var above = new Vector2(area.center.x, area.yMax + 5);
            CheckHeldReturnSprite(session, area.center, above);
            Require(!BottleReturnZones.TryReturnHeldBottle(above)
                && session.Rig.Interactor.Held != null, "Bottle returned above the rectangle.");
            session.UpdateReturnPreview(area.center, .18f);
            Require(session.Rig.Interactor.ConsumePrimaryClick(area.center) && session.Rig.Interactor.Held == null
                && !slot.IsCheckedOut,
                "Bottle did not return inside the rectangle.");
            CheckReturnedArtFade(session, above);
            Checks.Add("stocked bottle blocks a second checkout and restores its slot on return");
            yield return null;
            Require(bootstrap.TryPickUpCabinetItem("tool_jigger", screen.center, out reason), reason);
            var below = new Vector2(area.center.x, area.yMin - 5);
            CheckHeldReturnSprite(session, area.center, below);
            Require(!ToolReturnZones.TryReturnHeldItem(below,
                () => session.Supply.TryReturnTool(out _)) && session.Rig.Interactor.Held != null,
                "Tool returned below the rectangle.");
            Require(session.Rig.Interactor.ConsumePrimaryClick(area.center)
                && session.Rig.Interactor.Held == null, "Tool did not return inside the rectangle.");
            CheckReturnedArtFade(session, below);
            Require(bootstrap.TryPickUpCabinetItem("glass_rock", screen.center, out reason), reason);
            CheckHeldReturnSprite(session, area.center, below);
            var glass = session.Rig.Interactor.Held;
            Require(session.Rig.Interactor.ConsumePrimaryClick(area.center) && glass.IsStored,
                "Glass was not stored immediately on return.");
            CheckReturnedArtFade(session, below);
            Checks.Add("held bottle, tool and glass animate their original art to 86 percent scale and 40 percent black, reverse on exit, and fade after return");
            Checks.Add("one shared shelf return rectangle; bottles/tools return inside and remain held outside");
        }

        private static SpriteRenderer[] VisibleReturnCopies(GpuCraftingSession session)
            => session.GetComponentsInChildren<SpriteRenderer>()
                .Where(renderer => renderer.name == "ShelfReturnPreview" && !renderer.forceRenderingOff).ToArray();

        private static void CheckHeldReturnSprite(GpuCraftingSession session, Vector2 inside, Vector2 outside)
        {
            session.UpdateReturnPreview(outside, .18f);
            var held = session.Rig.Interactor.Held;
            Require(held != null, "The return artwork fixture is incomplete.");
            var originalArt = held.GetComponentsInChildren<SpriteRenderer>()
                .Where(renderer => renderer.enabled && renderer.sprite != null && !renderer.forceRenderingOff).ToArray();
            Require(originalArt.Length > 0, "Held item has no original artwork.");
            var reference = originalArt[0];
            float originalHeight = reference.transform.TransformVector(Vector3.up * reference.sprite.bounds.size.y).magnitude;
            Vector3 bodyScale = held.transform.localScale;
            Color originalColor = reference.color;

            session.UpdateReturnPreview(inside, .09f);
            var preview = VisibleReturnCopies(session);
            var copy = preview.FirstOrDefault(renderer => renderer.sprite == reference.sprite);
            Require(copy != null && preview.Length == originalArt.Length && originalArt.All(renderer => renderer.forceRenderingOff),
                "The hold preview lost part of the original artwork.");
            float ScaledHeight() => copy.transform.TransformVector(Vector3.up * copy.sprite.bounds.size.y).magnitude / originalHeight;
            Require(Mathf.Abs(ScaledHeight() - .93f) < .001f && Mathf.Approximately(copy.color.r, originalColor.r * .8f),
                "The first half of preview did not interpolate the size and black coverage.");
            session.UpdateReturnPreview(inside, .09f);
            Require(Mathf.Abs(ScaledHeight() - .86f) < .001f && Mathf.Approximately(copy.color.r, originalColor.r * .6f)
                && Mathf.Approximately(copy.color.a, originalColor.a) && held.transform.localScale == bodyScale,
                "The preview did not reach 86 percent and 40 percent black with original opacity and body scale.");
            session.UpdateReturnPreview(outside, .09f);
            Require(!copy.forceRenderingOff && Mathf.Abs(ScaledHeight() - .93f) < .001f,
                "Leaving the return area did not animate the held artwork back.");
            session.UpdateReturnPreview(outside, .09f);
            Require(copy.forceRenderingOff && originalArt.All(renderer => !renderer.forceRenderingOff),
                "The reverse preview did not restore the held artwork.");
        }

        private static void CheckReturnedArtFade(GpuCraftingSession session, Vector2 outside, MeshRenderer liquidArt = null)
        {
            var artwork = VisibleReturnCopies(session);
            Require(artwork.Length > 0, "Successful return did not leave a fading copy.");
            float opacity = artwork[0].color.a;
            session.UpdateReturnPreview(outside, .09f);
            Require(!artwork[0].forceRenderingOff && Mathf.Approximately(artwork[0].color.a, opacity * .5f),
                "The returned artwork did not fade out gradually.");
            if (liquidArt != null)
            {
                var properties = new MaterialPropertyBlock();
                liquidArt.GetPropertyBlock(properties);
                Require(Mathf.Approximately(properties.GetFloat("_ReturnOpacity"), .5f),
                    "The stored glass' last rendered liquid did not fade with the artwork.");
            }
            session.UpdateReturnPreview(outside, .09f);
            Require(artwork.All(renderer => renderer.forceRenderingOff), "The return fade did not clear its artwork.");
            Require(liquidArt == null || liquidArt.forceRenderingOff, "The return fade did not clear the detached liquid layer.");
        }

        private IEnumerator CheckLiquidRenderCoverage(GpuCraftingSession session, LiquorBottleDef tropicalJuice)
        {
            session.Viewport.TryGetWorldRect(out var rect);
            var liquid = session.Rig.Liquid;
            liquid.ResetSimulation();
            var ingredient = session.Rig.catalog.entries.First(e => e?.ingredient != null).ingredient;
            var points = new List<Vector2>();
            foreach (float y in new[] { .22f, .57f, .84f })
            foreach (float x in new[] { .17f, .53f, .81f })
            {
                Vector2 p = new Vector2(Mathf.Lerp(rect.xMin, rect.xMax, x), Mathf.Lerp(rect.yMin, rect.yMax, y));
                points.Add(p);
            }
            var camera = session.Rig.inputCamera;
            var originalTarget = camera.targetTexture;
            var image = session.Viewport.GetComponent<UnityEngine.UI.RawImage>();
            var originalImage = image.texture;
            var largerTarget = new RenderTexture(2560, 1440, 24, RenderTextureFormat.ARGB32);
            largerTarget.Create();
            camera.targetTexture = largerTarget;
            image.texture = largerTarget;
            injectRenderClip = true;
            var target = camera.targetTexture;
            var pixels = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            string folder = "PlaytestEvidence/GpuCraftingIntegration20261104/TransitionRecheck/";
            var details = new List<string>();
            int visible = 0;
            foreach (Vector2 p in points)
            {
                // 한 위치씩 그려 반전된 대칭 격자가 우연히 통과하는 것도 막는다.
                liquid.ResetSimulation();
                for (int i = 0; i < 4; i++)
                    Require(liquid.TryEmit(p + new Vector2((i % 2) * .04f, (i / 2) * .04f), Vector2.zero, ingredient, liquid.ParticleVolumeMl, 0),
                        "Render-coverage particle emission failed.");
                session.Rig.World.SimulationSuspended = false;
                session.Rig.World.TickLiquid(.02f);
                session.Rig.World.SimulationSuspended = true;
                for (int i = 0; i < 8; i++) yield return null;
                var previous = RenderTexture.active;
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                pixels.Apply();
                RenderTexture.active = previous;
                var uv = camera.WorldToViewportPoint(p);
                int cx = Mathf.RoundToInt(uv.x * target.width), cy = Mathf.RoundToInt(uv.y * target.height);
                int radius = Mathf.CeilToInt(target.height * .018f);
                int count = 0;
                for (int y = Mathf.Max(0, cy - radius); y < Mathf.Min(target.height, cy + radius); y++)
                for (int x = Mathf.Max(0, cx - radius); x < Mathf.Min(target.width, cx + radius); x++)
                {
                    var color = pixels.GetPixel(x, y);
                    if (color.a > .05f && color.r > color.b * 1.2f) count++;
                }
                if (count > 0) visible++;
                details.Add($"uv=({uv.x:0.##},{uv.y:0.##}), opaquePixels={count}");
                if (count == 0 || details.Count == points.Count)
                    System.IO.File.WriteAllBytes(folder + $"liquid-coverage-{details.Count}.png", pixels.EncodeToPNG());
            }
            var renderPrefab = session.Supply.FindBody(LabItemKind.Glass, "rock");
            var renderGlass = session.Rig.Spawn(renderPrefab, Vector2.zero,
                scale: session.Supply.GetShelfScale(renderPrefab, "glass_rock"));
            renderGlass.SetHeld(true);
            foreach (Vector2 p in points)
            {
                liquid.ResetSimulation();
                renderGlass.Teleport(p, 0);
                renderGlass.transform.SetPositionAndRotation(p, Quaternion.identity);
                Physics2D.SyncTransforms();
                Require(liquid.Fill(renderGlass, ingredient, 40) > 0, "Owned render-coverage fill failed.");
                session.Rig.World.SimulationSuspended = false;
                session.Rig.World.TickLiquid(.02f);
                session.Rig.World.SimulationSuspended = true;
                for (int i = 0; i < 8; i++) yield return null;
                var previous = RenderTexture.active;
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                pixels.Apply();
                RenderTexture.active = previous;
                var uv = camera.WorldToViewportPoint(p);
                int cx = Mathf.RoundToInt(uv.x * target.width), cy = Mathf.RoundToInt(uv.y * target.height);
                int radius = Mathf.CeilToInt(target.height * .12f), count = 0;
                for (int y = Mathf.Max(0, cy - radius); y < Mathf.Min(target.height, cy + radius); y++)
                for (int x = Mathf.Max(0, cx - radius); x < Mathf.Min(target.width, cx + radius); x++)
                {
                    var color = pixels.GetPixel(x, y);
                    if (color.a > .05f && color.r > color.b * 1.2f) count++;
                }
                if (count > 0) visible++;
                details.Add($"owned uv=({uv.x:0.##},{uv.y:0.##}), liquidPixels={count}");
                if (count == 0) System.IO.File.WriteAllBytes(folder + $"owned-coverage-{details.Count}.png", pixels.EncodeToPNG());
            }
            renderGlass.gameObject.SetActive(false);
            Destroy(renderGlass.gameObject);
            var highPour = CheckHeldBottleAtUpperEdge(session, tropicalJuice, rect, pixels);
            while (highPour.MoveNext()) yield return highPour.Current;
            Destroy(pixels);
            injectRenderClip = false;
            camera.targetTexture = originalTarget;
            image.texture = originalImage;
            largerTarget.Release();
            Destroy(largerTarget);
            session.Rig.World.SimulationSuspended = false;
            liquid.ResetSimulation();
            System.IO.File.WriteAllLines(folder + "liquid-coverage.txt", details);
            Require(visible == points.Count * 2, $"Liquid render coverage clipped: {visible}/{points.Count * 2}. " + string.Join("; ", details));
            Checks.Add("actual free/owned liquid alpha present separately at all 9 QHD viewport positions");
        }

        private IEnumerator CheckHeldBottleAtUpperEdge(GpuCraftingSession session, LiquorBottleDef stock,
            Rect area, Texture2D pixels)
        {
            var world = session.Rig.World;
            var liquid = session.Rig.Liquid;
            var input = session.Rig.Interactor;
            var camera = session.Rig.inputCamera;
            bool inputWasEnabled = input.enabled;
            input.enabled = false;
            liquid.ResetSimulation();
            GameProgress.Instance.SetBottleAmount(stock.InventoryId, stock.unitVolume * 2);
            Require(session.Supply.TryTake(stock, area.center, true, out var reason), reason);
            var bottle = input.Held;
            input.MoveHeld(new Vector2(area.center.x, area.yMax));
            bottle.ApplyHeldPose();
            input.BeginRotation();
            Vector2 pivot = input.RotationPointerWorld;
            float maximumDrift = 0;
            foreach (float turn in new[] { 95f, 30f, 30f, -60f })
            {
                input.RotateBy(turn);
                bottle.ApplyHeldPose();
                maximumDrift = Mathf.Max(maximumDrift, Vector2.Distance(pivot, input.RotationPointerWorld));
            }

            bottle.SynchronizeHistory();
            float startingAmount = bottle.remainingMl;
            world.SimulationSuspended = false;
            for (int i = 0; i < 55; i++) yield return new WaitForFixedUpdate();
            world.SimulationSuspended = true;
            // Compare against the rendered end of the same tick as the particle readback.
            float interpolationOverride = liquid.ImprovedSurfaceInterpolationOverride;
            liquid.ImprovedSurfaceInterpolationOverride = 1;
            for (int i = 0; i < 4; i++) yield return null;
            liquid.ReadbackNow();

            var previous = RenderTexture.active;
            RenderTexture.active = camera.targetTexture;
            pixels.ReadPixels(new Rect(0, 0, pixels.width, pixels.height), 0, 0);
            pixels.Apply();
            RenderTexture.active = previous;
            liquid.ImprovedSurfaceInterpolationOverride = interpolationOverride;
            var colors = pixels.GetPixels32();
            float upperSampleLimit = camera.WorldToViewportPoint(bottle.NozzleAt(1)).y - .012f;
            int nearTop = 0, middle = 0;
            int drawnNearTop = 0, drawnMiddle = 0;
            foreach (var particle in liquid.Snapshot)
            {
                if (particle.Active == 0 || particle.VesselId != 0) continue;
                Vector3 uv = camera.WorldToViewportPoint(particle.Position);
                if (uv.x < .05f || uv.x > .95f || uv.y > upperSampleLimit || uv.y < .25f) continue;
                bool upper = uv.y >= .75f;
                bool drawn = HasOrangeLiquidNear(colors, pixels.width, pixels.height, uv, 10);
                if (upper) { nearTop++; if (drawn) drawnNearTop++; }
                else { middle++; if (drawn) drawnMiddle++; }
            }

            input.EndRotation(input.RotationPointerWorld);
            for (int i = 0; i < 12; i++)
            {
                input.AdvanceUprightReturn(.02f, pivot);
                maximumDrift = Mathf.Max(maximumDrift, Vector2.Distance(pivot, input.RotationPointerWorld));
            }
            float emitted = startingAmount - bottle.remainingMl;
            Require(session.Supply.TryReturnIngredient(out reason), reason);
            input.enabled = inputWasEnabled;
            Checks.Add($"high Tropical Juice pour: pivot drift {maximumDrift:F4}, {emitted:F1} ml emitted, "
                + $"upper liquid {drawnNearTop}/{nearTop}, middle liquid {drawnMiddle}/{middle}");
            Require(maximumDrift < .005f, "Holding a bottle at the top moved its rotation pivot.");
            Require(emitted > 10 && nearTop >= 3 && middle >= 5 && drawnNearTop * 5 >= nearTop * 4 && drawnMiddle * 5 >= middle * 4,
                "A steady high pour lost visible liquid near actual free particles.");
        }

        private static bool HasOrangeLiquidNear(Color32[] pixels, int width, int height, Vector3 uv, int radius)
        {
            int cx = Mathf.RoundToInt(uv.x * width), cy = Mathf.RoundToInt(uv.y * height);
            for (int y = Mathf.Max(0, cy - radius); y < Mathf.Min(height, cy + radius); y++)
            for (int x = Mathf.Max(0, cx - radius); x < Mathf.Min(width, cx + radius); x++)
            {
                Color32 c = pixels[y * width + x];
                if (c.a > 16 && c.r > c.g + 20 && c.g > c.b + 12) return true;
            }
            return false;
        }

        // 조성 직접 주입과 구분한다. 실제 병 emitter와 native 물리/GPU 틱만으로 잔에 들어오는 양을 검사한다.
        private IEnumerator CheckBottleGlassInteraction(GpuCraftingSession session, FluidExperimentBody glass, LiquorBottleDef stock)
        {
            session.Rig.Liquid.ResetSimulation();
            var input = session.Rig.Interactor;
            float floor = session.Rig.environment.table.bounds.max.y;
            float bottomOffset = glass.Position.y - glass.SolidBounds.min.y;
            glass.SetHeldPose(new Vector2(0, floor + bottomOffset + .02f), 0);
            glass.ApplyHeldPose();
            input.ReleaseWithVelocity(Vector2.zero);
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
            Require(Mathf.Abs(glass.SolidBounds.min.y - floor) < .15f, "The released glass did not rest on the Canvas-mapped table.");
            float stockBefore = session.Supply.GetTotalAmount(stock);
            Require(session.Supply.TryTake(stock, glass.Position + new Vector2(2, 4), true, out var reason), reason);
            var bottle = input.Held;
            bottle.SetHeldPose(bottle.Position, 130);
            bottle.ApplyHeldPose();
            bottle.SynchronizeHistory();
            // 주둥이를 잔 입구 바로 위에 둔다. 이동 이력으로 인한 순간 분출은 고정 입력에서 제외한다.
            var nozzle = bottle.NozzleAt(1);
            var desiredNozzle = new Vector2(glass.SolidBounds.center.x + .15f, glass.SolidBounds.max.y + .15f);
            bottle.SetHeldPose(bottle.Position + desiredNozzle - nozzle, 130);
            bottle.ApplyHeldPose();
            bottle.SynchronizeHistory();
            Physics2D.SyncTransforms();
            foreach (var a in bottle.solidColliders)
            foreach (var b in glass.solidColliders)
                if (a != null && b != null && a.enabled && b.enabled)
                    Require(Physics2D.GetIgnoreCollision(a, b), "Held bottle must retain the original GPU overlap policy.");
            float remainingBefore = bottle.remainingMl;
            for (int i = 0; i < 50; i++)
            {
                yield return new WaitForFixedUpdate();
                if (i == 35)
                {
                    System.IO.Directory.CreateDirectory("PlaytestEvidence/GpuCraftingIntegration20261104/ProductionRecheck");
                    ScreenCapture.CaptureScreenshot("PlaytestEvidence/GpuCraftingIntegration20261104/ProductionRecheck/production-physical-pour.png");
                    yield return null;
                }
            }
            float emitted = remainingBefore - bottle.remainingMl;
            bottle.SetHeldPose(bottle.Position, 0);
            bottle.ApplyHeldPose();
            bottle.SynchronizeHistory();
            for (int i = 0; i < 100; i++) yield return new WaitForFixedUpdate();
            session.Rig.Liquid.ReadbackNow();
            double received = session.Rig.Liquid.IngredientsIn(glass.Id).Values.Sum();
            Require(emitted > 0 && received > 0, $"Bottle-to-glass transfer failed: emitted={emitted}, received={received}.");
            Require(Math.Abs(session.Supply.GetTotalAmount(stock) - (stockBefore - emitted)) < .01,
                "Physical pouring and stock consumption differ.");
            Require(session.Rig.Liquid.TryBuildCocktailComposition(glass, session.Rig.World.Cocktails.ItemCatalog, out var composition, out reason), reason);
            Require(composition != null && Math.Abs(composition.TotalVolumeMl - received) < .01
                && Math.Abs(composition.GetVolume(bottle.ingredient) - received) < .01,
                "Physical poured amount/ingredient identity were unavailable to submission.");
            Checks.Add($"physical bottle-to-glass pour without Fill: emitted {emitted:0.###} ml, received {received:0.###} ml");
            input.ReleaseWithVelocity(Vector2.zero);
            foreach (var a in bottle.solidColliders)
            foreach (var b in glass.solidColliders)
                if (a != null && b != null && a.enabled && b.enabled)
                    Require(!Physics2D.GetIgnoreCollision(a, b), "Released bottle/glass solid contacts were not restored.");
            Require(input.Pick(bottle, bottle.Position), "The poured bottle could not be picked again.");
            bottle.SetHeldPose(glass.SolidBounds.center, 0);
            bottle.ApplyHeldPose();
            Physics2D.SyncTransforms();
            Require(input.Drop(glass.SolidBounds.center) && input.Held == glass,
                "Dropping a held bottle over the glass did not preserve the original item-swap interaction.");
            input.ReleaseWithVelocity(Vector2.zero);
            Require(input.Pick(bottle, bottle.Position), "The swapped bottle could not be picked again.");
            Require(session.Supply.TryReturnIngredient(out reason), reason);
            Require(input.Pick(glass, glass.Position), "The physically filled glass could not be picked up.");
            Checks.Add("bottle/glass held overlap policy, release contacts, overlapping item swap and filled-glass pickup");
        }

        // 한 번 부은 잔을 실제 집기 입력과 물리 틱으로 움직인다. 고정 위치 재충전으로 바닥 겹침을 숨기지 않는다.
        private IEnumerator CheckHeldGlassAtLowerEdge(GpuCraftingSession session, FluidExperimentBody glass)
        {
            var liquid = session.Rig.Liquid;
            var input = session.Rig.Interactor;
            var table = session.Rig.environment.table.bounds;
            var camera = session.Rig.inputCamera;
            var target = camera.targetTexture;
            var pixels = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            Require(session.Viewport.TryGetWorldRect(out var viewport), "Lower-edge viewport mapping failed.");
            // 잔 위쪽을 잡고 화면 하단까지 움직이면 손이 뷰포트 안에 있어도 잔 바닥은 밖으로 나갈 수 있다.
            Vector2 grabPoint = new Vector2(glass.Position.x, glass.SolidBounds.max.y - .15f);
            input.ReleaseWithVelocity(Vector2.zero);
            Require(input.Pick(glass, grabPoint), "Lower-edge upper grab failed.");
            float grabOffset = grabPoint.y - glass.Position.y;
            float bottomOffset = glass.Position.y - glass.SolidBounds.min.y;
            liquid.ReadbackNow();
            double initialMl = liquid.IngredientsIn(glass.Id).Values.Sum();
            var rows = new List<string>();
            var counts = new List<int>();
            bool clampToTable = session.Rig.World.HeldVesselFloor != null;
            bool clearOfTable = true, reachedShelf = false, visibleWhenInFrame = true;
            int fullSamples = 0;
            bool retainedVolume = true;
            try
            {
                foreach (float clearance in new[] { .30f, .08f, -.10f, -.32f, -.55f, -.8f, -1.05f, -1.30f, -1.55f, -2f, float.NegativeInfinity, .30f })
                {
                    float targetY = Mathf.Max(viewport.yMin + .02f, table.max.y + bottomOffset + clearance + grabOffset);
                    while (Mathf.Abs(targetY - input.LastWorldPointer.y) > .001f)
                    {
                        float nextY = Mathf.MoveTowards(input.LastWorldPointer.y, targetY, .02f);
                        input.MoveHeld(new Vector2(input.LastWorldPointer.x, nextY));
                        yield return new WaitForFixedUpdate();
                    }
                    // The first pickup splashes liquid up the walls. At the same height the
                    // initial area settles from 47 pixels at tick 12 to 30 at tick 60.
                    // Use still liquid as the reference, retaining the fast checks during the drag.
                    int settleTicks = counts.Count == 0 ? 60 : 12;
                    for (int i = 0; i < settleTicks; i++) yield return new WaitForFixedUpdate();
                    yield return null;
                    yield return null;
                    liquid.ReadbackNow();
                    double ml = liquid.IngredientsIn(glass.Id).Values.Sum();
                    retainedVolume &= Math.Abs(ml - initialMl) < .01;
                    var bounds = glass.SolidBounds;
                    float actualClearance = bounds.min.y - table.max.y;
                    clearOfTable &= actualClearance >= -.005f;
                    var min = camera.WorldToViewportPoint(bounds.min);
                    var max = camera.WorldToViewportPoint(bounds.max);
                    var previous = RenderTexture.active;
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    pixels.Apply();
                    RenderTexture.active = previous;
                    int visible = 0;
                    for (int y = Mathf.Max(0, Mathf.FloorToInt(min.y * target.height)); y < Mathf.Min(target.height, Mathf.CeilToInt(max.y * target.height)); y++)
                    for (int x = Mathf.Max(0, Mathf.FloorToInt(min.x * target.width)); x < Mathf.Min(target.width, Mathf.CeilToInt(max.x * target.width)); x++)
                    {
                        var pixel = pixels.GetPixel(x, y);
                        if (pixel.a > .05f && pixel.r > pixel.b * 1.2f) visible++;
                    }
                    // 반납할 때 잔은 화면 밖으로 나갈 수 있다. 화면 안에서는 종전과 동일한 픽셀 검사를 유지한다.
                    if (min.x >= 0 && min.y >= 0 && max.x <= 1 && max.y <= 1)
                    {
                        fullSamples++;
                        visibleWhenInFrame &= visible > 0 && (counts.Count == 0 || 2 * visible >= counts[0]);
                    }
                    var pointer = BartendingViewport.GetPointerScreenPosition(camera, input.LastWorldPointer);
                    reachedShelf |= actualClearance < -.1f && bootstrap.ContainsShelfReturnPoint(pointer);
                    counts.Add(visible);
                    rows.Add($"ticks={settleTicks}, requested={clearance:0.00}, actual={actualClearance:0.000}, screenY={camera.WorldToViewportPoint(input.LastWorldPointer).y:0.000}, volume={ml:0.###} ml, liquidPixels={visible}");
                }
            }
            finally { Destroy(pixels); }
            string folder = "PlaytestEvidence/GpuCraftingIntegration20261104/LowerEdgeRecheck";
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.WriteAllLines(folder + "/held-glass-sweep.txt", rows);
            Require(initialMl > 0 && retainedVolume &&
                fullSamples >= counts.Count - 1 && visibleWhenInFrame && counts[0] > 0 && 2 * counts.Last() >= counts[0]
                && (clampToTable ? clearOfTable && fullSamples == counts.Count : reachedShelf),
                "Held glass lower-edge regression: " + string.Join(" | ", rows));
            Checks.Add($"held glass lower edge: volume retained in {counts.Count} samples, rendering checked in {fullSamples} fully visible samples and on return, shelf reached={reachedShelf}");
        }

        private static Vector2 PlaceInServingArea(GpuCraftingSession session, FluidExperimentBody glass)
        {
            var target = FindFirstObjectByType<BartendingInteractionOverlay>();
            Require(target != null && target.TryGetServeTargetScreenRect(out _), "The actual customer's serving area is unavailable.");
            target.TryGetServeTargetScreenRect(out var rect);
            Require(BartendingViewport.TryGetPointerWorldPosition(null, rect.center, out var position), "Serving-area coordinates are outside the viewport.");
            session.Rig.Interactor.MoveHeld(position);
            glass.ApplyHeldPose();
            Physics2D.SyncTransforms();
            return rect.center;
        }

        private static void AddRequiredIce(GpuCraftingSession session, FluidExperimentBody glass, CocktailRecipe recipe)
        {
            if (IceRequirementRules.ResolvePresenceRule(recipe.iceRequirement, recipe.requiredIceCount) != IceRequirement.Required) return;
            // 고정 판정 입력을 만드는 구간이다. 집힌 잔의 입구 통과 규칙을 우회해 물리 통과를 주장하지 않는다.
            session.Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            var prefab = session.Supply.FindBody(LabItemKind.Ice);
            for (int i = 0; i < Mathf.Max(1, recipe.requiredIceCount); i++)
                session.Rig.Spawn(prefab, glass.LocalToWorld(glass.contentRegions[0].center) + Vector2.up * (.1f * i));
            Physics2D.SyncTransforms();
            session.Rig.World.RefreshIceContainment();
            Require(session.Rig.Interactor.Pick(glass, glass.Position), "Fixture glass could not be picked up again.");
        }

        private static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException(reason); }

        private void OnDestroy()
        {
            RenderPipelineManager.beginCameraRendering -= ApplyForeignRenderState;
            if (testSettings != null) Destroy(testSettings);
        }
    }
}
#endif
