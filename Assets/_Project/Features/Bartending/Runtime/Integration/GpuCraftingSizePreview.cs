#if UNITY_EDITOR
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    public sealed partial class GpuCraftingSession
    {
        // Only the separate EditorWindow can change a running session's scale.
        public bool TrySetDeployedScale(float multiplier)
        {
            if (!Ready || !float.IsFinite(multiplier)) return false;
            var input = Rig.Interactor;
            if (input.Rotating || input.Returning || input.HeldPart != null || input.HeldDispenser != null) return false;
            multiplier = Mathf.Clamp(multiplier, 1, 1.5f);
            if (Mathf.Approximately(multiplier, Supply.DeployedScale)) return true;
            float ratio = multiplier / Supply.DeployedScale;
            float previous = Rig.World.SpawnedIceScale;
            ApplyLiquidScale(previous * ratio);
            if (!Rig.Liquid.TryRefreshPreviewGrid())
            {
                ApplyLiquidScale(previous);
                return false;
            }
            Supply.ResizePreview(multiplier);
            Physics2D.SyncTransforms();
            input.RebasePreviewGrip();
            return true;
        }
    }

    public sealed partial class CraftingSupplyService
    {
        internal void ResizePreview(float multiplier)
        {
            float ratio = multiplier / DeployedScale;
            DeployedScale = multiplier;
            // 반납 드래그는 바닥을 통과해도, 테이블에 놓인 물체의 배율은 바닥을 기준으로 바꾼다.
            var table = rig.environment != null ? rig.environment.table : rig.World.HeldVesselFloor;
            foreach (var supply in supplies)
                if (!supply.garnish && supply.body != null)
                    supply.body.ResizePreview(ratio, table);
            foreach (var entry in cabinet.Values)
                if (entry.instance != null)
                    entry.instance.ResizePreview(ratio, table);
            foreach (var item in rig.World.GetComponentsInChildren<FluidExperimentBody>(true))
            {
                if (item == null || item.kind != LabItemKind.Ice || item.World != rig.World) continue;
                item.transform.localScale *= ratio;
                item.AppliedWorldIceScale = rig.World.SpawnedIceScale;
            }
        }
    }
}

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed partial class FluidExperimentInteractor
    {
        internal void RebasePreviewGrip()
        {
            if (Held == null) return;
            grabLocal = Held.WorldToLocal(lastPointer);
            samples.Clear();
        }
    }

    public sealed partial class FluidExperimentBody
    {
        internal void ResizePreview(float ratio, BoxCollider2D support)
        {
            if (IsHeld) ApplyHeldPose();
            Vector2 from = Position, to = from;
            if (!IsStored && !IsHeld && isActiveAndEnabled && support != null)
            {
                float bottom = SolidBounds.min.y;
                float table = support.bounds.max.y;
                if (Mathf.Abs(table - bottom) < .08f)
                    to.y += (from.y - bottom) * (ratio - 1);
            }
            transform.localScale *= ratio;
            if (ShakerStrainer != null && !ShakerStrainer.IsAttached) ShakerStrainer.transform.localScale *= ratio;
            if (ShakerCap != null && !ShakerCap.IsAttached) ShakerCap.transform.localScale *= ratio;
            if (!IsStored && !isActiveAndEnabled) return; // broken cabinet glass
            if (IsHeld)
            {
                SetHeldPose(to, HeldAngle);
                to = TargetPosition;
            }
            if (!IsStored) Body.position = to;
            SynchronizeHistory();
            if (!IsVessel) return;
            World.Liquid.ResizePreviewContents(Id, from, to, ratio);
            void MoveSolid(FluidExperimentBody solid)
            {
                Vector2 position = to + (solid.Position - from) * ratio;
                solid.Body.position = position;
                if (solid.IsStored) solid.transform.position = new Vector3(position.x, position.y, solid.transform.position.z);
                solid.hasIcePosition = false;
                solid.SynchronizeHistory();
            }
            if (IsStored)
            {
                foreach (var solid in storedContents) if (solid != null) MoveSolid(solid);
            }
            else
            {
                foreach (var solid in World.Items)
                    if (solid != null && solid.ContainingVessel == this && !solid.IsHeld) MoveSolid(solid);
            }
        }
    }

    public sealed partial class FluidExperimentGpuLiquid
    {
        internal float PreviewGridReserve = 1;

        internal bool TryRefreshPreviewGrid()
        {
            var size = settings.gpuLiquidWorldMax - settings.gpuLiquidWorldMin;
            int width = Mathf.CeilToInt(size.x / SolverSmoothingRadius);
            int height = Mathf.CeilToInt(size.y / SolverSmoothingRadius);
            if (width * height > gridHeadBuffer.count) return false;
            gridWidth = width;
            gridHeight = height;
            gridCellCount = width * height;
            simulationShader.SetInt("_GridWidth", width);
            simulationShader.SetInt("_GridHeight", height);
            simulationShader.SetInt("_GridCellCount", gridCellCount);
            simulationShader.SetFloat("_ParticleRadius", Mathf.Max(.01f, Radius));
            simulationShader.SetFloat("_SmoothingRadius", SolverSmoothingRadius);
            properties.SetFloat("_Radius", Radius * 1.3f);
            return true;
        }

        internal void ResizePreviewContents(uint owner, Vector2 from, Vector2 to, float ratio)
        {
            // The pickup kernel applies a 2x2 similarity transform to both position histories
            // and velocity. A diagonal matrix preserves local motion and all ml/ingredient data.
            liquidStateVersion++;
            simulationShader.SetInt("_TransformTargetVessel", unchecked((int)owner));
            simulationShader.SetVector("_PickupFrom", from);
            simulationShader.SetVector("_PickupTo", to);
            simulationShader.SetVector("_PickupRotation", new Vector2(ratio, 0));
            DispatchForCount(pickupContentsKernel, particleCapacity);
            for (int i = 0; i < pendingSpawnCount; i++)
            {
                if (spawnCommands[i].VesselId != owner) continue;
                spawnCommands[i].Position = to + (spawnCommands[i].Position - from) * ratio;
                spawnCommands[i].Velocity *= ratio;
            }
            InvalidateImprovedSurfaceHistory(owner);
            InvalidateSolidFlowSnapshot();
        }
    }
}
#endif
