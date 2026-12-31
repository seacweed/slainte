using System;
using System.Collections.Generic;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    // 총재고는 GameProgress, 꺼낸 객체는 이 세션이 소유한다. 생성/반납은 예약만 바꾸고 소비만 총량에서 뺀다.
    // 술은 재료당 한 병만 꺼내며, 그 병이 전체 재고를 담아 재고가 0이 될 때까지 끊기지 않고 나온다.
    public sealed partial class CraftingSupplyService
    {
        private sealed class Supply
        {
            public FluidExperimentBody body;
            public LiquorBottleDef definition;
            public float remaining;
            public bool garnish;
            public bool consumed;
            public bool unlimited;
        }

        private sealed class CabinetEntry
        {
            public FluidExperimentBody prefab;
            public FluidExperimentBody instance;
            public FluidExperimentBreakableGlass glass;
            public ToolDef tool;
            public bool Available => instance == null || instance.IsStored || (glass != null && glass.IsBroken);
        }

        private SectorRecipeData sector;
        private QuestItemDef quest;

        private readonly FluidExperimentRuntimeRig rig;
        private readonly GpuCraftingSettings settings;
        private readonly Func<string, Vector2> shelfWorldSize;
        private readonly List<Supply> supplies = new List<Supply>();
        private readonly Dictionary<string, CabinetEntry> cabinet = new Dictionary<string, CabinetEntry>(StringComparer.OrdinalIgnoreCase);
        public event Action<string> StockChanged;
        public event Action<string, bool> ToolAvailabilityChanged;
        internal event Action<FluidExperimentBody> ReturnStarted;
        internal event Action<FluidExperimentBody, bool> ReturnFinished;
        public int DeployedCount => supplies.Count;
        public float DefaultScale => Mathf.Clamp(settings.deployedScale, 1f, 1.5f);
        public float DeployedScale { get; private set; }

        public CraftingSupplyService(FluidExperimentRuntimeRig runtime, GpuCraftingSettings configuration,
            Func<string, Vector2> getShelfWorldSize = null)
        {
            rig = runtime;
            settings = configuration;
            DeployedScale = DefaultScale;
            shelfWorldSize = getShelfWorldSize;
        }

        public void SetMenu(SectorRecipeData sector, QuestItemDef quest)
        {
            this.sector = sector;
            this.quest = quest;
        }

        private bool Unlimited(LiquorBottleDef definition) =>
            definition != null && definition is not GarnishDef && definition is not QuestItemDef
            && sector?.IsUnlimited(definition.InventoryId) == true;

        public bool IsHeldQuest(FluidExperimentBody body, QuestItemDef target)
        {
            if (target == null || quest != target || !target.canHandOver || body == null
                || body.kind != LabItemKind.QuestItem || !body.IsHeld || rig.Interactor.Held != body) return false;
            int index = FindHeldSupplyIndex();
            return index >= 0 && supplies[index].definition == target;
        }

        public float GetTotalAmount(LiquorBottleDef definition)
        {
            if (definition == null) return 0;
            if (definition is QuestItemDef) return definition == quest ? 1 : 0;
            if (Unlimited(definition)) return float.IsFinite(definition.unitVolume) && definition.unitVolume > 0
                ? definition.unitVolume : 700f;
            return GameProgress.Instance != null
                ? GameProgress.Instance.EnsureBottleAmount(definition.InventoryId, definition.DefaultAmount)
                : Mathf.Max(0, definition.DefaultAmount);
        }

        public float GetShelfAmount(LiquorBottleDef definition)
        {
            SynchronizeConsumption();
            float amount = GetTotalAmount(definition);
            if (definition == null) return 0;
            // 꺼낸 병은 재고 전체를 나타내므로 빼면 병을 꺼내는 순간 품절로 보인다. 가니쉬만 개수를 뺀다.
            foreach (var supply in supplies)
                if (supply.garnish && supply.definition.InventoryId == definition.InventoryId && supply.body != null)
                    amount -= supply.consumed ? 0 : 1;
            return Mathf.Max(0, amount);
        }

        public bool IsBottleDeployed(LiquorBottleDef definition) => FindDeployedBottle(definition) != null;

        public bool IsBottleCheckedOut(LiquorBottleDef definition) => IsBottleDeployed(definition);

        private Supply FindDeployedBottle(LiquorBottleDef definition)
        {
            if (definition == null || definition is GarnishDef) return null;
            foreach (var supply in supplies)
                if (!supply.garnish && supply.body != null && supply.definition.InventoryId == definition.InventoryId)
                    return supply;
            return null;
        }

        public void AddDeliveredBottle(LiquorBottleDef definition)
        {
            if (definition == null || definition is QuestItemDef || Unlimited(definition)
                || GameProgress.Instance == null) return;
            SynchronizeConsumption();
            float before = GetTotalAmount(definition);
            float after = Mathf.Min(definition.MaxAmount, before + Mathf.Max(0, definition.unitVolume));
            GameProgress.Instance.SetBottleAmount(definition.InventoryId, after);
            // 나와 있는 병에도 같은 양을 더한다. 기준값까지 함께 올려야 배송분이 소비로 집계되지 않는다.
            var deployed = FindDeployedBottle(definition);
            if (deployed != null)
            {
                deployed.body.remainingMl += after - before;
                deployed.remaining += after - before;
            }
            StockChanged?.Invoke(definition.InventoryId);
        }

        public bool TryTake(LiquorBottleDef definition, Vector2 position, bool pickUp, out string failure)
        {
            failure = string.Empty;
            if (definition == null || HasHeldItem()) { failure = "The ingredient is missing or another item is held."; return false; }
            // 슬롯이 이미 꺼낸 상태로 표시되므로 정상적인 클릭이다. 경고 없이 무시되도록 사유를 비워 둔다.
            if (IsBottleDeployed(definition)) return false;
            var prop = definition as QuestItemDef;
            if (prop != null && (prop != quest || prop.item != null)) { failure = "This quest item is not available."; return false; }
            FluidExperimentBody prefab = prop == null ? FindIngredientPrefab(definition) : null;
            if (prop == null && prefab == null) { failure = "No GPU prefab is mapped to " + definition.InventoryId; return false; }
            bool garnish = definition is GarnishDef;
            float shelf = GetShelfAmount(definition);
            float amount = garnish ? (shelf >= 1 ? 1 : 0) : shelf;
            if (amount <= 0) { failure = "This ingredient is out of stock."; return false; }
            FluidExperimentBody body;
            if (prop != null)
            {
                body = SpawnQuest(prop, position);
                if (body == null) { failure = "Invalid quest item sprite, height or collider."; return false; }
            }
            else
            {
                body = garnish ? rig.Spawn(prefab, position) : SpawnSized(prefab, definition.InventoryId, position);
                if (!garnish) body.ResetSupply(amount, body.iceStock);
            }
            if (pickUp && !rig.Interactor.Pick(body, position))
            {
                body.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(body.gameObject);
                failure = "The GPU item could not be picked up.";
                return false;
            }
            supplies.Add(new Supply
            {
                body = body, definition = definition, remaining = amount,
                garnish = garnish, unlimited = Unlimited(definition)
            });
            body.SupplyChanged += HandleSupplyChanged;
            body.Placed += HandleSupplyChanged;
            StockChanged?.Invoke(definition.InventoryId);
            return true;
        }

        private FluidExperimentBody SpawnQuest(QuestItemDef prop, Vector2 position)
        {
            Sprite sprite = prop.GetBarSprite() ?? prop.GetShelfSprite();
            Rect area = prop.colliderNormalized;
            if (sprite == null || sprite.bounds.size.y <= 0 || !float.IsFinite(prop.worldHeight)
                || prop.worldHeight <= 0 || !(area.width > 0 && area.height > 0
                && area.xMin >= 0 && area.yMin >= 0 && area.xMax <= 1 && area.yMax <= 1)) return null;

            // Configure the template before Awake. Spawn handles layer assignment,
            // world registration and cleanup on an order reset just like other items.
            var template = new GameObject("Quest " + prop.InventoryId);
            template.SetActive(false);
            try
            {
                template.AddComponent<SpriteRenderer>().sprite = sprite;
                var box = template.AddComponent<BoxCollider2D>();
                Vector2 extent = sprite.bounds.size;
                box.offset = (Vector2)sprite.bounds.min + Vector2.Scale(extent, area.center);
                box.size = Vector2.Scale(extent, area.size);
                var body = template.AddComponent<FluidExperimentBody>();
                body.kind = LabItemKind.QuestItem;
                body.displayName = prop.displayName;
                body.remainingMl = body.capacityMl = body.pourMlPerSecond = 0;
                body.iceStock = 0;
                body.pickCollider = box;
                body.solidColliders = new Collider2D[] { box };
                Vector2 min = box.offset - box.size * .5f, max = box.offset + box.size * .5f;
                body.wallClosed = true;
                body.liquidWall = new[] { min, new Vector2(max.x, min.y), max, new Vector2(min.x, max.y) };
                return rig.Spawn(body, position, scale: prop.worldHeight / extent.y);
            }
            finally { UnityEngine.Object.Destroy(template); }
        }

        // Size the complete instance once. Restoring a stored tool must not scale it again.
        private FluidExperimentBody SpawnSized(FluidExperimentBody prefab, string id, Vector2 position)
        {
            var body = rig.Spawn(prefab, position, scale: GetShelfScale(prefab, id));
            if (body.kind == LabItemKind.Bottle && body.pickCollider is BoxCollider2D grip)
                body.rotationPivotLocal.y = Mathf.Lerp(grip.offset.y, body.rotationPivotLocal.y, .5f);
            return body;
        }

        internal float GetShelfScale(FluidExperimentBody prefab, string id)
        {
            Vector2 target = shelfWorldSize != null ? shelfWorldSize(id) : Vector2.zero;
            var renderer = BartendingNativeSpriteSizer.FindReferenceRenderer(prefab.gameObject);
            float height = renderer != null
                ? renderer.transform.TransformVector(Vector3.up * renderer.sprite.bounds.size.y).magnitude : 0;
            float baseScale = target.y > 0 && height > .0001f ? target.y / height : 1;
            return baseScale * DeployedScale;
        }

        private FluidExperimentBody FindIngredientPrefab(LiquorBottleDef definition)
        {
            if (definition is GarnishDef)
            {
                foreach (var binding in settings.garnishes)
                    if (binding.inventoryId == definition.InventoryId) return binding.prefab;
                return null;
            }
            foreach (var entry in rig.catalog.entries)
                if (entry != null && entry.ingredient != null && entry.ingredient.id == definition.InventoryId
                    && entry.prefab != null && entry.prefab.TryGetComponent(out FluidExperimentBody body)
                    && body.kind == LabItemKind.Bottle) return body;
            return null;
        }

        public void PrepareCabinet(ToolCabinetCatalog catalog)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.CabinetPrepare);
            if (catalog == null) return;
            // Prefab resolution belongs to scene preparation. Only deployed state
            // changes between orders; resolving the same catalog again can load
            // glass artwork and breakage dependencies on the first visible entry.
            if (cabinet.Count == 0)
            {
                foreach (var glass in catalog.glasses)
                    if (glass != null)
                        AddCabinet(glass.StableId, FindBody(LabItemKind.Glass, glass.glassId));
                foreach (var tool in catalog.tools)
                    if (tool != null)
                    {
                        LabItemKind? kind = tool.kind switch
                        {
                            ToolKind.Jigger => LabItemKind.Jigger,
                            ToolKind.CobblerShaker => LabItemKind.Shaker,
                            ToolKind.BarSpoon => LabItemKind.Spoon,
                            ToolKind.IceBucket => LabItemKind.IceBucket,
                            _ => null
                        };
                        if (kind.HasValue) AddCabinet(tool.StableId, FindBody(kind.Value), tool);
                    }
            }
            foreach (var entry in cabinet)
                ToolAvailabilityChanged?.Invoke(entry.Key, entry.Value.Available);
        }

        private void AddCabinet(string id, FluidExperimentBody prefab, ToolDef tool = null)
        {
            if (prefab == null) { Debug.LogError("[GpuCrafting] Missing cabinet mapping: " + id); return; }
            cabinet.Add(id, new CabinetEntry { prefab = prefab, tool = tool });
            if (prefab.TryGetComponent(out FluidExperimentBreakableGlass glass) && glass.profile != null)
                rig.World.PrepareFallingShards(glass.profile);
        }

        public FluidExperimentBody FindBody(LabItemKind kind, string glassId = null)
        {
            foreach (var entry in rig.catalog.entries)
                if (entry?.prefab != null && entry.prefab.TryGetComponent(out FluidExperimentBody body)
                    && body.kind == kind && (glassId == null || body.servingGlassId == glassId)) return body;
            return null;
        }

        public bool HasHeldItem() => rig.Interactor.Held != null || rig.Interactor.HeldPart != null || rig.Interactor.HeldDispenser != null;

        public bool TryTakeTool(string id, Vector2 position, out string failure)
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.TakeTool);
            failure = string.Empty;
            if (HasHeldItem()) { failure = "들고 있는 물건을 내려놓은 뒤 도구를 꺼내 주세요."; return false; }
            if (!cabinet.TryGetValue(id, out var entry)) { failure = "술장에 등록되지 않은 도구입니다. (" + id + ")"; return false; }
            // 복원 시 액체도 같은 위치로 옮기므로, 집기 전에 시뮬레이션 경계 안의 위치로 맞춘다.
            // 게임 세션은 바닥 높이 제한을 두지 않으므로(GpuCraftingSession) 술장 위치 그대로 꺼내진다.
            bool refill = entry.glass != null && entry.glass.IsBroken;
            var tool = entry.instance != null ? entry.instance : entry.prefab;
            Vector2 pickupPosition = tool.IsVessel
                ? rig.World.ConstrainHeldPosition(tool, position, refill ? 0 : tool.Angle)
                : position;
            if (entry.instance == null)
            {
                entry.instance = SpawnSized(entry.prefab, id, pickupPosition);
                if (entry.instance.kind == LabItemKind.Spoon)
                    BarSpoonSpin.Attach(entry.instance, entry.tool.stateSprites);
                if (entry.instance.TryGetComponent(out entry.glass))
                    entry.glass.Broken += HandleGlassBroken;
            }
            else if (refill)
            {
                // OnDisable released the old vessel's contents. Enabling the empty
                // shell registers a fresh world ID, unlike restoring a stored drink.
                entry.instance.Teleport(pickupPosition, 0);
                entry.instance.transform.SetPositionAndRotation(pickupPosition, Quaternion.identity);
                entry.glass.RestoreIntact();
            }
            else if (!entry.instance.IsStored || !entry.instance.TryRestore(pickupPosition))
            { failure = "이미 꺼낸 도구이거나 내용물이 아직 갱신 중입니다."; return false; }
            if (!rig.Interactor.Pick(entry.instance, position)) { failure = "도구를 집을 수 없습니다."; return false; }
            ToolAvailabilityChanged?.Invoke(id, false);
            return true;
        }

        // 조립할 수 있는 위치에서는 수동 조립을 우선한다. 부품만 술장에 놓으면 본체 수납을 안내한다.
        public bool IsHeldTool() => rig.Interactor.HeldPart != null
            ? !rig.Interactor.HeldPart.CanAttach() : FindHeldToolId() != null;

        private void HandleGlassBroken(FluidExperimentBreakableGlass glass)
        {
            foreach (var pair in cabinet)
            {
                if (pair.Value.glass != glass) continue;
                ToolAvailabilityChanged?.Invoke(pair.Key, true);
                return;
            }
        }

        private string FindHeldToolId()
        {
            var held = rig.Interactor.Held;
            if (held == null) return null;
            foreach (var pair in cabinet)
                if (pair.Value.instance == held) return pair.Key;
            return null;
        }

        internal bool CanReturnHeldTool() => FindHeldToolId() != null && CheckToolReturn(rig.Interactor.Held, out _);

        private bool CheckToolReturn(FluidExperimentBody held, out string failure)
        {
            failure = string.Empty;
            if (!held.CanCollectShakerParts)
            { failure = "이 셰이커의 캡과 스트레이너를 회수할 수 없습니다."; return false; }
            if (!rig.Liquid.CanSuspendContents)
            { failure = "액체가 들어가는 중입니다. 잠시 후 다시 수납해 주세요."; return false; }
            return true;
        }

        public bool TryReturnTool(out string failure)
        {
            failure = string.Empty;
            string id = FindHeldToolId();
            var held = rig.Interactor.Held;
            if (id == null)
            {
                failure = rig.Interactor.HeldPart != null
                    ? "셰이커 본체를 술장에 넣으면 캡과 스트레이너도 함께 수납됩니다."
                    : "수납할 도구를 먼저 집어 주세요.";
                return false;
            }
            if (!CheckToolReturn(held, out failure)) return false;
            ReturnStarted?.Invoke(held);
            rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            rig.World.RefreshIceContainment();
            bool stored = held.TryStore();
            ReturnFinished?.Invoke(held, stored);
            if (!stored) { failure = "도구를 수납할 수 없습니다."; return false; }
            ToolAvailabilityChanged?.Invoke(id, true);
            return true;
        }

        internal bool CanReturnHeldIngredient() => FindHeldSupplyIndex() >= 0;

        private int FindHeldSupplyIndex()
        {
            var held = rig.Interactor.Held;
            if (held != null)
                for (int i = 0; i < supplies.Count; i++)
                    if (supplies[i].body == held && !supplies[i].consumed) return i;
            return -1;
        }

        public bool TryReturnIngredient(out string failure)
        {
            failure = string.Empty;
            SynchronizeConsumption();
            int index = FindHeldSupplyIndex();
            if (index < 0) return false;
            var held = rig.Interactor.Held;
            var supply = supplies[index];
            supplies.RemoveAt(index); // 반환용 해제는 가니쉬 사용으로 집계하지 않는다.
            held.SupplyChanged -= HandleSupplyChanged;
            held.Placed -= HandleSupplyChanged;
            ReturnStarted?.Invoke(held);
            rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            held.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(held.gameObject);
            ReturnFinished?.Invoke(held, true);
            StockChanged?.Invoke(supply.definition.InventoryId);
            return true;
        }

        public void SynchronizeConsumption()
        {
            // 병 객체가 사라졌다고 남은 양을 소비로 치면 그 술의 전체 재고가 한 번에 없어진다.
            // 알림은 루프 뒤로 미룬다. 수신자가 이 메서드를 다시 호출해도 목록 순회가 깨지지 않게 한다.
            List<string> lostBottles = null;
            for (int i = supplies.Count - 1; i >= 0; i--)
            {
                if (supplies[i].garnish || supplies[i].body != null) continue;
                (lostBottles ??= new List<string>()).Add(supplies[i].definition.InventoryId);
                supplies.RemoveAt(i);
            }
            foreach (var supply in supplies)
            {
                if (supply.consumed || supply.definition is QuestItemDef) continue;
                if (supply.unlimited)
                {
                    // SupplyChanged runs just after emission. Do not reset the stream,
                    // pour credit, or the player's saved stock between physics ticks.
                    supply.body.remainingMl = supply.remaining;
                    continue;
                }
                float current = supply.garnish
                    ? (supply.body != null && supply.body.CanBePicked ? 1 : 0)
                    : Mathf.Max(0, supply.body.remainingMl);
                float consumed = Mathf.Max(0, supply.remaining - current);
                supply.remaining = current;
                if (supply.garnish && current == 0) supply.consumed = true;
                if (consumed <= 0) continue;
                if (GameProgress.Instance != null)
                    GameProgress.Instance.SetBottleAmount(supply.definition.InventoryId,
                        Mathf.Max(0, GetTotalAmount(supply.definition) - consumed));
                StockChanged?.Invoke(supply.definition.InventoryId);
            }
            if (lostBottles == null) return;
            foreach (string id in lostBottles) StockChanged?.Invoke(id);
        }

        private void HandleSupplyChanged(FluidExperimentBody body) => SynchronizeConsumption();

        public void Finish()
        {
            using var measurement = Slainte.Bartending.GpuCraftingDiagnostics.Measure(Slainte.Bartending.GpuCraftingDiagnostics.Stage.SupplyFinish);
            SynchronizeConsumption();
            var ids = new HashSet<string>();
            foreach (var supply in supplies)
            {
                ids.Add(supply.definition.InventoryId);
                if (supply.body != null)
                {
                    supply.body.SupplyChanged -= HandleSupplyChanged;
                    supply.body.Placed -= HandleSupplyChanged;
                }
            }
            supplies.Clear();
            foreach (var entry in cabinet.Values)
            {
                if (entry.glass != null) entry.glass.Broken -= HandleGlassBroken;
                entry.glass = null;
                entry.instance = null;
            }
            foreach (string id in ids) StockChanged?.Invoke(id);
        }
    }
}
