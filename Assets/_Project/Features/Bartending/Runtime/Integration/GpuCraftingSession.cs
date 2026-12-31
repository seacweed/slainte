using System;
using System.Collections;
using System.Collections.Generic;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Slainte.Shared.Display;

namespace Slainte.Bartending
{
    // Canvas 출력은 기존 뷰포트를 사용하고 제조는 GPU 원본 런타임에 위임한다.
    // 주문/보상을 소유하지 않으며 유효한 잔의 조성만 한 번 제출한다.
    public sealed partial class GpuCraftingSession : MonoBehaviour
    {
        public FluidExperimentRuntimeRig Rig { get; private set; }
        public BartendingViewport Viewport { get; private set; }
        public CraftingSupplyService Supply { get; private set; }
        public bool Ready => activeForCrafting && modulesReady && Rig != null && Rig.Ready
            && !closing && !suspended && CanShowDispenser;
        public bool IsPrepared => modulesReady && Rig != null && Rig.Ready && !closing;
        public string FailureReason { get; private set; }
        public event Action ReadyChanged;
        public event Action<CocktailComposition> Submitted;
        public event Action<string> QuestHandedOver;
        private QuestItemDef quest;

        internal void SetMenu(SectorRecipeData policy, QuestItemDef target)
        {
            quest = target;
            Supply.SetMenu(policy, target);
            overlay.AllowHandoverWithoutPortrait = target != null;
        }

        private bool CanPresent(FluidExperimentBody held) =>
            held != null && (quest != null ? Supply.IsHeldQuest(held, quest) : held.kind == LabItemKind.Glass);

        public event Action<string> SubmissionRejected;
        private BartendingInteractionOverlay overlay;
        private CraftingDispenserPresentation dispenserPresentation;
        private CraftingReturnPreview returnPreview;
        private Func<bool> shouldShowDispenser;
        private bool CanShowDispenser => shouldShowDispenser?.Invoke() ?? true;
        private RectTransform tableAnchor;
        private Transform sceneBackdropRoot;
        private Camera worldCamera, sourceCamera;
        private int sourceCameraMask;
        private bool closing, submitted, suspended, modulesReady, activeForCrafting;
        private readonly Dictionary<Rigidbody2D, bool> simulatedBodies = new Dictionary<Rigidbody2D, bool>();
        private readonly List<Rigidbody2D> suspensionScratch = new List<Rigidbody2D>();
        private readonly List<Collider2D> pointerHits = new List<Collider2D>();
        // 페이드 첫 프레임의 제조 진입 끊김이 연출 시간을 한 번에 소모하지 않게 한다.
        private const float MaxFadeDeltaSeconds = .05f;
        private RawImage viewportOutput;
        private CanvasGroup overlayFade;
        private RectTransform outputLayer, gameAreaRect;
        private Coroutine outputFadeRoutine;
        private float outputFadeDuration;
        private bool teardownPending;
        private RectTransform zoomRoot, viewportRect, overlayRect;
        private Vector3 zoomStartPosition, viewportStartPosition, overlayStartPosition;
        private Vector2 viewportRestPosition, overlayRestPosition;
        private float zoomStartScale;
        private bool followingBackdrop;

        public void Initialize(BusinessBartendingSettings settings, RectTransform counter,
            RectTransform viewportParent, RectTransform floorAnchor, CharacterStage characters,
            Func<string, Vector2> shelfWorldSize = null, RectTransform backdropZoomRoot = null,
            BartendingLayoutBindings layout = null, Func<bool> shouldShowDispenser = null)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.Initialize);
            zoomRoot = backdropZoomRoot;
            if (settings.gpuCrafting == null || settings.gpuCrafting.runtimePrefab == null)
                throw new InvalidOperationException("GPU crafting settings and runtime prefab must be assigned.");
            this.shouldShowDispenser = shouldShowDispenser;
            // 설정을 먼저 주입한다. 활성 프리팹의 Awake가 카메라 없는 상태로 실행되지 않게 한다.
            var root = FluidExperimentObjectFactory.CreateInactive(settings.gpuCrafting.runtimePrefab.gameObject, transform, "GpuCraftingRuntime");
            Rig = root.GetComponent<FluidExperimentRuntimeRig>();
            Rig.world.itemLayer = Mathf.Clamp(settings.renderLayer, 8, 31);
            Rig.world.DispenserIceOnly = true;
            Rig.world.KeepBottlePivotAtTopBoundary = true;
            Rig.world.LiquidPassesThroughScreenEdges = true;
            worldCamera = BartendingSessionBuilder.CreateWorldCamera(transform, settings, Rig.world.itemLayer);
            Rig.inputCamera = worldCamera;
            Rig.seedLiquids = false;
            Rig.enablePointerInput = true;
            var envObject = new GameObject("GameCraftingEnvironment");
            envObject.transform.SetParent(root.transform, false);
            Rig.environment = envObject.AddComponent<FluidExperimentEnvironmentBinding>();
            Rig.environment.tableHoldsLiquid = false;
            var gameArea = GameAspect.FindGameAreaRect(counter);
            // 주문서와 도감은 배경 카메라의 자식이다. 제조 출력과 라벨만 제작 공간 바로 위에 둔다.
            if (gameArea != null && zoomRoot != null && viewportParent != null && viewportParent.parent == zoomRoot)
            {
                gameAreaRect = gameArea;
                outputLayer = (RectTransform)new GameObject("CraftingOutputLayer", typeof(RectTransform)).transform;
                outputLayer.SetParent(zoomRoot, false);
                outputLayer.SetSiblingIndex(viewportParent.GetSiblingIndex() + 1);
                SyncOutputLayer();
                Canvas.preWillRenderCanvases += SyncOutputLayer;
            }
            Viewport = BartendingSessionBuilder.CreateViewport(counter, worldCamera, settings, true, null,
                outputLayer != null ? outputLayer : gameArea != null ? gameArea : viewportParent);
            if (gameArea != null && outputLayer == null)
            {
                Transform backdrop = counter;
                while (backdrop.parent != null && backdrop.parent != gameArea) backdrop = backdrop.parent;
                if (backdrop.parent == gameArea) Viewport.transform.SetSiblingIndex(backdrop.GetSiblingIndex() + 1);
            }
            Viewport.SetInputRegistration(false);
            Viewport.SetOutputVisible(false);
            sceneBackdropRoot = counter.parent;
            tableAnchor = floorAnchor != null ? floorAnchor : counter;
            TableFloorOffsetPixels = ClampTableFloorOffsetPixels(settings.gpuCrafting.tableFloorOffsetPixels);
            BuildEnvironment(settings.gpuCrafting.tableThickness, viewportParent != null ? viewportParent : counter.parent as RectTransform);
            // Production ice displaces liquid as well as sampling its buoyancy and drag.
            Rig.iceLiquidMode = FluidExperimentIceLiquidMode.Colliding;
            Rig.ApplyConfiguration();
            Rig.Liquid.CalmGlassSurfaceExperiment = Array.IndexOf(Environment.GetCommandLineArgs(), "-slainte-calm-glass-surface") >= 0;
            Rig.World.GameplaySfxEnabled = true;
            Rig.world.Cocktails.showControls = false;
            Rig.world.Cocktails.panelOpen = false;
            Rig.interactor.ScreenToWorldOverride = screen =>
                Viewport != null && Viewport.TryMapPointerToWorldWhileSuspended(screen, out var point)
                    ? (Vector2)point : Rig.interactor.LastWorldPointer;
            Rig.interactor.WorldToScreenOverride = point => BartendingViewport.GetPointerScreenPosition(worldCamera, point);
            Rig.interactor.IsScreenPointValid = screen =>
                CanShowDispenser && Viewport != null && Viewport.TryMapPointerToWorldWhileSuspended(screen, out _);
            Rig.interactor.ConsumePrimaryClick = ConsumePrimaryClick;
            Rig.interactor.IgnoreUiHit = IsNonBlockingSceneGraphic;
            Supply = new CraftingSupplyService(Rig, settings.gpuCrafting, shelfWorldSize);
            returnPreview = new CraftingReturnPreview(transform, Rig.World);
            Supply.ReturnStarted += returnPreview.CaptureReturn;
            Supply.ReturnFinished += OnItemReturnFinished;
            // The cabinet glasses share one authored sprite frame. Scale the runtime
            // fluid lengths with that frame so a smaller display still holds the same ml.
            ApplyLiquidScale(Supply.GetShelfScale(Supply.FindBody(LabItemKind.Glass, "rock"), "glass_rock"));
#if UNITY_EDITOR
            Rig.Liquid.PreviewGridReserve = Supply.DeployedScale;
#endif
            overlay = BartendingInteractionOverlay.Create(Viewport, worldCamera, null, null, settings);
            overlay.BindGpuWorld(Rig.World);
            overlay.ConfigureServingTarget(characters, counter, false);
            overlay.gameObject.SetActive(false);
            outputFadeDuration = Mathf.Max(0f, settings.gpuCrafting.craftingFadeDuration);
            viewportOutput = Viewport.GetComponent<RawImage>();
            overlayFade = overlay.gameObject.AddComponent<CanvasGroup>();
            viewportRect = (RectTransform)Viewport.transform;
            overlayRect = (RectTransform)overlay.transform;
            SetOutputAlpha(0f);
            sourceCamera = Camera.main;
            if (sourceCamera != null && sourceCamera != worldCamera)
            {
                sourceCameraMask = sourceCamera.cullingMask;
                sourceCamera.cullingMask &= ~(1 << Rig.world.itemLayer);
            }
            root.SetActive(true);
            Rig.Interactor.InputSuspended = true;
            StartCoroutine(WaitForReady(settings.gpuCrafting, gameArea, layout));
        }

        // 리그의 확대와 이동을 상쇄해 입력 좌표와 출력 해상도는 16:9 게임 영역에 고정한다.
        // 퇴장 페이드는 기존처럼 이 레이어 안의 뷰포트와 라벨에 한 번만 적용한다.
        private void SyncOutputLayer()
        {
            if (outputLayer == null || gameAreaRect == null || zoomRoot == null) return;
            var scale = zoomRoot.lossyScale;
            if (Mathf.Approximately(scale.x, 0f) || Mathf.Approximately(scale.y, 0f)) return;
            var targetScale = gameAreaRect.lossyScale;
            var area = gameAreaRect.rect;
            outputLayer.sizeDelta = area.size;
            outputLayer.localScale = new Vector3(targetScale.x / scale.x, targetScale.y / scale.y, 1f);
            outputLayer.position = gameAreaRect.TransformPoint(area.center);
        }

        private void ApplyLiquidScale(float scale)
        {
            Rig.Liquid.settings.gpuLiquidParticleRadius = Rig.liquidSettings.gpuLiquidParticleRadius * scale;
            Rig.Liquid.settings.referenceSmoothingRadius = Rig.liquidSettings.referenceSmoothingRadius * scale;
            Rig.Liquid.settings.improvedAreaPerMl = Rig.liquidSettings.improvedAreaPerMl * scale * scale;
            Rig.World.SpawnedIceScale = scale;
        }

        public const float MinTableFloorOffsetPixels = -GameAspect.ReferenceHeight * .25f;
        public const float MaxTableFloorOffsetPixels = GameAspect.ReferenceHeight * .25f;
        public float TableFloorOffsetPixels { get; private set; }
        public float TableFloorWorldY { get; private set; }

        public static float ClampTableFloorOffsetPixels(float pixels) => float.IsFinite(pixels)
            ? Mathf.Clamp(pixels, MinTableFloorOffsetPixels, MaxTableFloorOffsetPixels) : 0f;

        private void BuildEnvironment(float thickness, RectTransform layout)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.Environment);
            Canvas.ForceUpdateCanvases();
            if (!Viewport.TryGetWorldRect(out var worldRect) || layout == null
                || layout.rect.width <= 0 || layout.rect.height <= 0)
                throw new InvalidOperationException("The Canvas crafting area could not be mapped into the GPU world.");
            // Read the authored table position in its layout frame, independent of a
            // dialogue zoom that may still be active while the GPU session is prepared.
            Vector3 local = layout.InverseTransformPoint(tableAnchor.TransformPoint(tableAnchor.rect.center));
            float floorY = Mathf.LerpUnclamped(worldRect.yMin, worldRect.yMax,
                (local.y - layout.rect.yMin) / layout.rect.height);
            // Only the solid worktop moves. The backdrop, liquid drain and shelf keep their authored positions.
            float unitsPerPixel = worldRect.height / GameAspect.ReferenceHeight;
#if UNITY_EDITOR
            tableFloorOriginY = floorY;
            tableFloorUnitsPerPixel = unitsPerPixel;
#endif
            if (TableFloorOffsetPixels != 0f) floorY += TableFloorOffsetPixels * unitsPerPixel;
            TableFloorWorldY = floorY;
            Vector2 center = worldRect.center;
            Vector2 size = worldRect.size;
            thickness = Mathf.Max(.05f, thickness);
            BoxCollider2D Box(string label, Vector2 position, Vector2 dimensions)
            {
                var obj = new GameObject(label);
                obj.layer = Rig.world.itemLayer;
                obj.transform.SetParent(Rig.environment.transform, false);
                obj.transform.position = position;
                var collider = obj.AddComponent<BoxCollider2D>();
                collider.size = dimensions;
                return collider;
            }
            var env = Rig.environment;
            env.table = Box("Table", new Vector2(center.x, floorY - thickness * .5f), new Vector2(size.x + 2, thickness));
            // 술장이 제조 테이블 아래에 있어, 들고 있는 물체는 바닥 아래로 내려가 반납 영역을 클릭할 수 있어야 한다.
            // 게임 테이블은 액체를 받치지 않고(tableHoldsLiquid=false) 들고 있는 동안 바닥 충돌도 꺼지므로
            // HeldVesselFloor 높이 제한을 걸지 않는다. 반납 영역 밖에서 놓으면 TryResolveRelease가 바닥 위로 올린다.
            Rig.World.HeldVesselFloor = null;
            env.leftBoundary = Box("LeftBoundary", new Vector2(center.x - size.x * .5f - .25f, center.y), new Vector2(.5f, size.y + 2));
            env.rightBoundary = Box("RightBoundary", new Vector2(center.x + size.x * .5f + .25f, center.y), new Vector2(.5f, size.y + 2));
            env.topBoundary = Box("TopBoundary", new Vector2(center.x, center.y + size.y * .5f + .25f), new Vector2(size.x + 2, .5f));
            // 고체 바닥만 native 접촉에 넣는다. 세로 경계를 LiftAboveFloor가 바닥으로 오인하지 않게 한다.
            env.solidFloors = new Collider2D[] { env.table };
        }

        private IEnumerator WaitForReady(GpuCraftingSettings settings, RectTransform gameArea, BartendingLayoutBindings layout)
        {
            yield return null; // World.Start가 실제 GPU 초기화를 수행한 다음 알린다.
            if (Rig == null || !Rig.Ready)
            {
                FailureReason = Rig != null ? Rig.Status : "GPU runtime missing";
                Debug.LogError("[GpuCrafting] " + FailureReason);
                yield break;
            }
            // 원본 실험 씬의 절대 좌표 대신 현재 Canvas의 비율 좌표로 배치한다.
            var dispenser = Rig.World.Dispenser;
            if (dispenser != null && Viewport.TryGetWorldRect(out var rect))
            {
                var dock = layout != null
                    ? layout.GetDockPosition(gameArea, settings.dispenserViewportPosition) : settings.dispenserViewportPosition;
                var top = new Vector2(Mathf.Clamp01(dock.x), 1f - .04f / rect.height);
                var anchor = layout != null ? layout.GetHoseAnchor(gameArea, top) : top;
                var requested = Rect.NormalizedToPoint(rect, new Vector2(Mathf.Clamp01(anchor.x), Mathf.Clamp01(dock.y)));
                dispenser.dockPosition = Rig.World.ConstrainHeldPosition(dispenser.Body, requested, 0, .04f);
                dispenser.hoseAnchor = new Vector2(dispenser.dockPosition.x, Mathf.Lerp(rect.yMin, rect.yMax, anchor.y));
                dispenser.ResetDispenser();
                if (dispenser.bodyRenderer != null && dispenser.Hose != null)
                    dispenserPresentation = new CraftingDispenserPresentation(dispenser, worldCamera, (RectTransform)Viewport.transform);
            }
            // 첫 compute/surface 할당도 손님 주문 단계에서 끝낸다. 제조 진입 시 GPU 자원을 다시 만들지 않는다.
            Rig.Liquid.PrepareBreakSplash();
            for (int i = 0; i < 3 && !closing; i++) yield return new WaitForFixedUpdate();
            yield return null;
            if (closing) yield break;
            modulesReady = true;
            if (activeForCrafting)
            {
                dispenserPresentation?.Update(CanShowDispenser, true, 0);
                Viewport.SetOutputVisible(true);
                ReadyChanged?.Invoke();
            }
            else
            {
                SetSuspended(true);
                worldCamera.enabled = false;
                Rig.Interactor.enabled = false;
            }
        }

        internal void SetRecipeTechniques(CocktailTechnique required, IceRequirement shakeIce)
        {
            overlay.RequiredTechniques = required;
            overlay.ShakeIceRequirement = shakeIce;
        }

        public void BeginCrafting()
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.Begin);
            if (closing || activeForCrafting) return;
            // 페이드 아웃 중 재진입해도 이전 주문의 물체가 새 주문에 남으면 안 된다.
            CompletePendingTeardown();
            activeForCrafting = true;
            submitted = false;
            worldCamera.enabled = true;
            Viewport.SetInputRegistration(true);
            dispenserPresentation?.Update(CanShowDispenser, true, 0);
            Viewport.SetOutputVisible(modulesReady);
            SetRecipeTechniques(CocktailTechnique.None, IceRequirement.Any);
            overlay.gameObject.SetActive(true);
            SetSuspended(false);
            Rig.Interactor.enabled = true;
            Rig.Interactor.InputSuspended = false;
            StartOutputFade(1f, false);
            if (modulesReady) ReadyChanged?.Invoke();
        }

        // 입력과 재고는 즉시 확정하고 화면은 멈춘 채 남긴다. 물체를 먼저 지우면 제조 화면이
        // 함께 사라지지 않으므로, 내용물 정리와 출력 종료는 페이드가 끝난 뒤에 수행한다.
        // GPU 버퍼/카메라 출력은 같은 BusinessScene 안에서 재사용한다.
        public void EndCrafting()
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.End);
            if (!activeForCrafting || closing) return;
            dispenserPresentation?.CaptureClosingPose();
            returnPreview.Clear();
            activeForCrafting = false;
            Supply?.Finish();
            Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            SetSuspended(true);
            Rig.Interactor.enabled = false;
            Viewport.SetInputRegistration(false);
            overlay.SetExternalServingHeld(false);
            teardownPending = true;
            BeginBackdropFollow();
            StartOutputFade(0f, true);
        }

        // 제조 뷰포트는 평소 대화 확대의 영향을 받지 않는다. 페이드 아웃 중에는 배경과 함께
        // 확대되어야 어색하지 않으므로, 입력이 끊긴 이 구간에서만 배경 변환을 복사한다.
        private void BeginBackdropFollow()
        {
            if (zoomRoot == null || Mathf.Approximately(zoomRoot.localScale.x, 0f)) return;
            followingBackdrop = true;
            zoomStartPosition = zoomRoot.position;
            zoomStartScale = zoomRoot.localScale.x;
            viewportStartPosition = viewportRect.position;
            overlayStartPosition = overlayRect.position;
            viewportRestPosition = viewportRect.anchoredPosition;
            overlayRestPosition = overlayRect.anchoredPosition;
            Viewport.SetRenderSizeLocked(true);
            // 라벨 위치 계산은 활성 뷰포트 기준이라 여기서 멈추고, 오버레이 전체 변환으로 함께 움직인다.
            overlay.enabled = false;
        }

        private void ApplyBackdropFollow()
        {
            if (!followingBackdrop) return;
            SyncOutputLayer();
            // 배경 원점 기준 상대 위치를 같은 비율로 늘리면 계층이 달라도 배경의 같은 지점에 머문다.
            float scale = zoomRoot.localScale.x / zoomStartScale;
            FollowBackdrop(viewportRect, viewportStartPosition, scale);
            FollowBackdrop(overlayRect, overlayStartPosition, scale);
        }

        private void FollowBackdrop(RectTransform rect, Vector3 startPosition, float scale)
        {
            rect.localScale = new Vector3(scale, scale, 1f);
            rect.position = zoomRoot.position + (startPosition - zoomStartPosition) * scale;
        }

        private void EndBackdropFollow()
        {
            if (!followingBackdrop) return;
            followingBackdrop = false;
            viewportRect.localScale = Vector3.one;
            overlayRect.localScale = Vector3.one;
            viewportRect.anchoredPosition = viewportRestPosition;
            overlayRect.anchoredPosition = overlayRestPosition;
            Viewport.SetRenderSizeLocked(false);
            overlay.enabled = true;
        }

        private void CompletePendingTeardown()
        {
            if (!teardownPending) return;
            teardownPending = false;
            StopOutputFade();
            EndBackdropFollow();
            // 정지된 Rigidbody에 위치를 넣으면 재활성화 때 예전 위치로 돌아갈 수 있어
            // 같은 프레임 안에서 정지를 풀고 기존 순서대로 리셋한 뒤 다시 정지한다.
            SetSuspended(false);
            if (Rig.Ready)
            {
                foreach (var body in Rig.GetComponentsInChildren<FluidExperimentBody>(true))
                    if (body.IsStored) Destroy(body.gameObject);
                Rig.ResetRig();
            }
            SetSuspended(true);
            worldCamera.enabled = false;
            Viewport.SetOutputVisible(false);
            dispenserPresentation?.Update(CanShowDispenser, false, 0);
            overlay.gameObject.SetActive(false);
            SetOutputAlpha(0f);
        }

        private void StartOutputFade(float target, bool teardownWhenDone)
        {
            StopOutputFade();
            if (outputFadeDuration <= 0f || !isActiveAndEnabled)
            {
                SetOutputAlpha(target);
                if (teardownWhenDone) CompletePendingTeardown();
                return;
            }
            outputFadeRoutine = StartCoroutine(FadeOutput(target, teardownWhenDone));
        }

        private void StopOutputFade()
        {
            if (outputFadeRoutine == null) return;
            StopCoroutine(outputFadeRoutine);
            outputFadeRoutine = null;
        }

        // 뷰포트와 라벨 오버레이를 같은 알파로 움직인다. 현재 알파에서 출발해 중간에 방향이 바뀌어도 튀지 않는다.
        private IEnumerator FadeOutput(float target, bool teardownWhenDone)
        {
            float alpha = viewportOutput.color.a;
            while (!Mathf.Approximately(alpha, target))
            {
                alpha = Mathf.MoveTowards(alpha, target,
                    Mathf.Min(Time.unscaledDeltaTime, MaxFadeDeltaSeconds) / outputFadeDuration);
                SetOutputAlpha(alpha);
                ApplyBackdropFollow();
                yield return null;
            }
            outputFadeRoutine = null;
            if (teardownWhenDone) CompletePendingTeardown();
        }

        private void SetOutputAlpha(float alpha)
        {
            // 대기 호스는 자식 이미지이므로 카메라 출력만 페이드한다.
            Color color = viewportOutput.color;
            color.a = alpha;
            viewportOutput.color = color;
            overlayFade.alpha = alpha;
        }

        private void LateUpdate()
        {
            if (Rig == null || closing) return;
            bool canShow = CanShowDispenser;
            dispenserPresentation?.Update(canShow, (activeForCrafting || teardownPending) && modulesReady, Time.unscaledDeltaTime);
            if (!activeForCrafting) return;
#if UNITY_EDITOR
            if (pendingTableFloorRestore.HasValue) RetryTableFloorRestore();
#endif
            if (!canShow && Rig.Interactor.HeldDispenser != null)
                Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            CleanupFallenIce();
            if (suspended) SuspendNewBodies();
            Supply?.SynchronizeConsumption();
            var held = Rig.Interactor.Held;
            UpdateReturnPreview(Rig.Interactor.DisplayedPointerScreen, Time.unscaledDeltaTime);
            overlay?.SetExternalServingHeld(Ready && CanPresent(held));
        }

        // Ice outside vessels already ignores the native table. Retire it after it
        // leaves the liquid simulation too, so repeated dispensing stays bounded.
        private void CleanupFallenIce()
        {
            if (!Rig.Ready) return;
            for (int i = Rig.World.Items.Count - 1; i >= 0; i--)
            {
                var body = Rig.World.Items[i];
                if (body == null || body.kind != LabItemKind.Ice || body.IsHeld || body.ContainingVessel != null
                    || body.SolidBounds.max.y >= Rig.Liquid.settings.gpuLiquidWorldMin.y) continue;
                body.gameObject.SetActive(false);
                Destroy(body.gameObject);
            }
        }

        private bool IsShelfClickBlocked(Vector2 screen)
            => Rig.Interactor.IsPointerBlocked(screen, hit => hit.GetComponentInParent<SelectionSlotUI>() != null);

        internal void UpdateReturnPreview(Vector2 screen, float deltaTime)
        {
            var held = Rig.Interactor.Held;
            bool canReturn = Ready && !submitted && held != null
                && ((BottleReturnZones.Contains(screen) && Supply.CanReturnHeldIngredient())
                    || (ToolReturnZones.Contains(screen) && Supply.CanReturnHeldTool()))
                && !IsShelfClickBlocked(screen);
            returnPreview.Update(held, canReturn, deltaTime);
        }

        private void OnItemReturnFinished(FluidExperimentBody body, bool succeeded)
        {
            returnPreview.FinishReturn(body, succeeded);
            if (succeeded) SlainteSfx.Play("sfx_return");
        }

        private bool ConsumePrimaryClick(Vector2 screen)
        {
            if (!Ready || submitted) return true;
            // 반납 영역만 선택 UI를 통과시킨다. 도감/주문서/다른 팝업 클릭은 제출로 새면 안 된다.
            if (IsShelfClickBlocked(screen)) return false;
            if (BottleReturnZones.TryReturnHeldBottle(screen)) return true;
            if (Supply.IsHeldTool() && ToolReturnZones.TryReturnHeldItem(screen, () =>
                {
                    if (!Supply.TryReturnTool(out string reason) && !string.IsNullOrEmpty(reason))
                        SubmissionRejected?.Invoke(reason);
                    return true;
                })) return true;
            if (Rig.Interactor.IsPointerBlocked(screen)) return false;
            var held = Rig.Interactor.Held;
            if (!CanPresent(held) || overlay == null
                || !overlay.TryGetServeTargetScreenRect(out var rect)
                || !rect.Contains(BartendingViewport.GetPointerScreenPosition(worldCamera, held.Position))) return false;
            TrySubmit(held, out _);
            return true;
        }

        private bool IsNonBlockingSceneGraphic(GameObject hit)
        {
            if (hit.GetComponentInParent<SelectionSlotUI>() != null)
                return IsPointerOverItem(Rig.Interactor.LogicalPointerScreen);
            if (hit.GetComponentInParent<RecipeBookUI>() != null || hit.GetComponentInParent<OrderTicketUI>() != null
                || hit.GetComponentInParent<Selectable>() != null) return false;
            // 기존 Canvas 배경의 RaycastTarget 값은 건드리지 않는다. 조작 핸들러가 있는 UI는 보존한다.
            foreach (var behaviour in hit.GetComponentsInParent<MonoBehaviour>())
                if (behaviour != null && behaviour.isActiveAndEnabled && behaviour is IEventSystemHandler) return false;
            return sceneBackdropRoot != null && hit.transform.IsChildOf(sceneBackdropRoot);
        }

        public bool TrySubmit(FluidExperimentBody glass, out string failure)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.Submit);
            failure = string.Empty;
            if (!Ready || submitted || !CanPresent(glass) || glass.World != Rig.World
                || glass != Rig.Interactor.Held || !glass.isActiveAndEnabled)
            { failure = quest != null ? "요청받은 물건을 들어 주세요." : "This glass cannot be submitted."; return false; }
            if (quest != null)
            {
                string id = quest.id;
                submitted = true;
                Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
                QuestHandedOver?.Invoke(id);
                return true;
            }
            if (string.IsNullOrEmpty(glass.servingGlassId)
                || (glass.TryGetComponent(out FluidExperimentBreakableGlass breakable) && breakable.IsBroken))
            { failure = "This glass cannot be submitted."; return false; }
            if (!Rig.Liquid.TryBuildCocktailComposition(glass, Rig.World.Cocktails.ItemCatalog, out var composition, out failure))
            { SubmissionRejected?.Invoke(failure); return false; }
            // 같은 입력의 재전송을 막는다. 완료 콜백은 동기적으로 세션을 종료할 수 있다.
            submitted = true;
            Supply.SynchronizeConsumption();
            Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            Submitted?.Invoke(composition);
            return true;
        }

        public bool IsPointerOverItem(Vector2 screen)
        {
            if (!Ready || !Viewport.TryMapPointerToWorldWhileSuspended(screen, out var position)) return false;
            pointerHits.Clear();
            int count = Physics2D.OverlapPoint(position, ContactFilter2D.noFilter, pointerHits);
            for (int i = 0; i < count; i++)
            {
                var body = pointerHits[i] != null ? pointerHits[i].GetComponentInParent<FluidExperimentBody>() : null;
                if (body != null && body.World == Rig.World
                    && (body.kind != LabItemKind.Bottle || body.Contains(position))) return true;
            }
            return false;
        }

        private void SuspendNewBodies()
        {
            // Bodies can be added while suspended. Capture their initial state only once.
            Rig.GetComponentsInChildren(false, suspensionScratch);
            foreach (var body in suspensionScratch)
                if (!simulatedBodies.ContainsKey(body))
                { simulatedBodies.Add(body, body.simulated); body.simulated = false; }
        }

        public void SetSuspended(bool value)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.Suspend);
            if (Rig == null || suspended == value) return;
            suspended = value;
            Rig.World.SimulationSuspended = value;
            Rig.Interactor.InputSuspended = value;
            Viewport.SetInputSuspended(value);
            if (value)
            {
                simulatedBodies.Clear();
                SuspendNewBodies();
            }
            else
            {
                foreach (var pair in simulatedBodies) if (pair.Key != null) pair.Key.simulated = pair.Value;
                simulatedBodies.Clear();
                suspensionScratch.Clear();
                Rig.Interactor.RebaseAfterViewTransition();
            }
        }

        public void Close()
        {
            if (closing) return;
            closing = true;
            Canvas.preWillRenderCanvases -= SyncOutputLayer;
            StopOutputFade(); // 곧 파괴될 뷰포트를 페이드가 다시 건드리지 않게 한다.
            returnPreview?.Clear();
            Supply?.Finish(); // 컨트롤러 비활성화 전에 사용량을 확정한다.
            if (Rig != null && Rig.Interactor != null) Rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            if (Viewport != null) { Viewport.gameObject.SetActive(false); Destroy(Viewport.gameObject); }
            if (overlay != null) { overlay.gameObject.SetActive(false); Destroy(overlay.gameObject); }
            if (outputLayer != null) Destroy(outputLayer.gameObject);
            if (sourceCamera != null) sourceCamera.cullingMask = sourceCameraMask;
            if (Rig != null) Rig.gameObject.SetActive(false);
        }

        private void OnDestroy() => Close();
    }
}
