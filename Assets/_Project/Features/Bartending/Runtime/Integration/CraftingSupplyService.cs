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
        }

        private sealed class CabinetEntry
        {
            public FluidExperimentBody prefab;
            public FluidExperimentBody instance;
            public FluidExperimentBreakableGlass glass;
            public bool Available => instance == null || instance.IsStored || (glass != null && glass.IsBroken);
        }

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
        // 연습 제조에서는 끈다. 병의 남은 양은 줄지만 저장되는 총재고는 그대로 둔다.
        public bool ConsumesStock { get; set; } = true;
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

        public float GetTotalAmount(LiquorBottleDef definition)
        {
            if (definition == null) return 0;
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

        // 꺼낸 병·잔·도구가 손에서 떠나 제조대에 있는지. 반납·파손된 것은 놓인 것으로 치지 않는다.
        public bool IsItemPlaced(string id)
        {
            FluidExperimentBody body = null;
            if (cabinet.TryGetValue(id, out var entry))
            {
                if (!entry.Available) body = entry.instance;
            }
            else
            {
                foreach (var supply in supplies)
                    if (supply.body != null && string.Equals(supply.definition.InventoryId, id, StringComparison.OrdinalIgnoreCase))
                        body = supply.body;
            }
            return body != null && body.isActiveAndEnabled && !body.IsHeld && !body.IsStored;
        }

        public void AddDeliveredBottle(LiquorBottleDef definition)
        {
            if (definition == null || GameProgress.Instance == null) return;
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
            FluidExperimentBody prefab = FindIngredientPrefab(definition);
            if (prefab == null) { failure = "No GPU prefab is mapped to " + definition.InventoryId; return false; }
            bool garnish = definition is GarnishDef;
            float shelf = GetShelfAmount(definition);
            float amount = garnish ? (shelf >= 1 ? 1 : 0) : shelf;
            if (amount <= 0) { failure = "This ingredient is out of stock."; return false; }
            var body = garnish ? rig.Spawn(prefab, position) : SpawnSized(prefab, definition.InventoryId, position);
            if (!garnish) body.ResetSupply(amount, body.iceStock);
            if (pickUp && !rig.Interactor.Pick(body, position))
            {
                body.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(body.gameObject);
                failure = "The GPU item could not be picked up.";
                return false;
            }
            supplies.Add(new Supply { body = body, definition = definition, remaining = amount, garnish = garnish });
            body.SupplyChanged += HandleSupplyChanged;
            body.Placed += HandleSupplyChanged;
            StockChanged?.Invoke(definition.InventoryId);
            return true;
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
                        if (kind.HasValue) AddCabinet(tool.StableId, FindBody(kind.Value));
                    }
            }
            foreach (var entry in cabinet)
                ToolAvailabilityChanged?.Invoke(entry.Key, entry.Value.Available);
        }

        private void AddCabinet(string id, FluidExperimentBody prefab)
        {
            if (prefab == null) { Debug.LogError("[GpuCrafting] Missing cabinet mapping: " + id); return; }
            cabinet.Add(id, new CabinetEntry { prefab = prefab });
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
            if (HasHeldItem()) { failure = "Put down the item already held before taking a tool."; return false; }
            if (!cabinet.TryGetValue(id, out var entry)) { failure = "No GPU cabinet mapping is ready for " + id; return false; }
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
            { failure = "This tool is already deployed or its contents are still updating."; return false; }
            if (!rig.Interactor.Pick(entry.instance, position)) { failure = "The GPU tool could not be picked up."; return false; }
            ToolAvailabilityChanged?.Invoke(id, false);
            return true;
        }

        public bool IsHeldTool() => FindHeldToolId() != null;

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

        internal bool CanReturnHeldTool() => IsHeldTool() && CheckToolReturn(rig.Interactor.Held, out _);

        private bool CheckToolReturn(FluidExperimentBody held, out string failure)
        {
            failure = string.Empty;
            if (held.kind == LabItemKind.Shaker && (!held.HasCap || !held.HasStrainer))
            { failure = "Reassemble the shaker before returning it."; return false; }
            if (!rig.Liquid.CanSuspendContents)
            { failure = "Wait for the next liquid tick before returning this tool."; return false; }
            return true;
        }

        public bool TryReturnTool(out string failure)
        {
            failure = string.Empty;
            string id = FindHeldToolId();
            var held = rig.Interactor.Held;
            if (id == null || !CheckToolReturn(held, out failure)) return false;
            ReturnStarted?.Invoke(held);
            rig.Interactor.ReleaseWithVelocity(Vector2.zero);
            rig.World.RefreshIceContainment();
            bool stored = held.TryStore();
            ReturnFinished?.Invoke(held, stored);
            if (!stored) { failure = "The tool could not be stored."; return false; }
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
            int index = FindHeldSupplyIndex();
            if (index < 0) return false;
            var held = rig.Interactor.Held;
            var supply = supplies[index];
            SynchronizeConsumption();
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
                if (supply.consumed) continue;
                float current = supply.garnish
                    ? (supply.body != null && supply.body.CanBePicked ? 1 : 0)
                    : Mathf.Max(0, supply.body.remainingMl);
                float consumed = Mathf.Max(0, supply.remaining - current);
                supply.remaining = current;
                if (supply.garnish && current == 0) supply.consumed = true;
                if (consumed <= 0) continue;
                if (ConsumesStock && GameProgress.Instance != null)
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
