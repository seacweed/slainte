using System;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    // 게임의 제작 공간 설정만 보유한다. 물리 수치와 셰이더는 원본 GPU 런타임이 소유한다.
    [CreateAssetMenu(menuName = "Bartending/GPU Crafting Settings")]
    public sealed class GpuCraftingSettings : ScriptableObject
    {
        [Serializable]
        public struct GarnishBinding
        {
            public string inventoryId;
            public FluidExperimentBody prefab;
        }

        public FluidExperimentRuntimeRig runtimePrefab;
        public GarnishBinding[] garnishes = Array.Empty<GarnishBinding>();
        [Tooltip("Height multiplier when taking a bottle, glass or tool off the shelf. Inventory volumes stay unchanged.")]
        [Range(1f, 1.5f)] public float deployedScale = 1.25f;
        [HideInInspector] public ShelfPlacement[] shelfLayout = Array.Empty<ShelfPlacement>();
        [HideInInspector] public float tableFloorOffsetPixels;
        public float tableThickness = .25f;
        public Vector2 dispenserViewportPosition = new Vector2(.88f, .64f);
        [Tooltip("Seconds used to fade the whole crafting view in and out. Zero switches instantly.")]
        [Min(0f)] public float craftingFadeDuration = .3f;
    }
}
