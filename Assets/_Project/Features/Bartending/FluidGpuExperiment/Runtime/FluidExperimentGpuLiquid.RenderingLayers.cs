using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed partial class FluidExperimentGpuLiquid
    {
        private sealed class OwnedLiquidLayer
        {
            public RenderTexture texture;
            public MeshRenderer renderer;
            public MaterialPropertyBlock properties = new MaterialPropertyBlock();
            public int lastCompositedFrame = -1;
        }
        // Retain only rendering resources; body, liquid and inventory state still reset per order.
        private const int MaxCachedLiquidLayers = 4;
        private readonly Stack<OwnedLiquidLayer> cachedLiquidLayers = new Stack<OwnedLiquidLayer>(MaxCachedLiquidLayers);
        private readonly Dictionary<uint, OwnedLiquidLayer> ownedLiquidLayers = new Dictionary<uint, OwnedLiquidLayer>();
        private readonly HashSet<OwnedLiquidLayer> fadingLiquidLayers = new HashSet<OwnedLiquidLayer>();
        private readonly List<uint> liquidLayerOwners = new List<uint>();
        private readonly List<uint> removedLiquidLayers = new List<uint>();
        private uint returnPreviewOwner;
        private Vector2 returnPreviewPivot;
        private float returnPreviewScale = 1, returnPreviewShade;

        internal void SetReturnPreview(uint owner, Vector2 pivot, float scale, float shade)
        {
            returnPreviewOwner = owner;
            returnPreviewPivot = pivot;
            returnPreviewScale = scale;
            returnPreviewShade = shade;
        }

        // Keep the last composited surface for the visual fade after normal storage has suspended the contents.
        internal Action<float> DetachReturnLiquid(uint owner)
        {
            if (!ownedLiquidLayers.TryGetValue(owner, out var layer) || layer.renderer == null
                || layer.texture == null || layer.lastCompositedFrame < 0 || layer.lastCompositedFrame != LastRenderedSurfaceFrame
                || Time.frameCount - layer.lastCompositedFrame > 1) return null;

            ownedLiquidLayers.Remove(owner);
            fadingLiquidLayers.Add(layer);
            layer.properties.SetFloat("_ReturnShade", owner == returnPreviewOwner ? returnPreviewShade : 0f);
            layer.renderer.SetPropertyBlock(layer.properties);
            return opacity =>
            {
                if (opacity <= 0f)
                {
                    if (fadingLiquidLayers.Remove(layer)) CacheLiquidLayer(layer);
                    return;
                }
                if (layer.renderer == null) return;
                layer.properties.SetFloat("_ReturnOpacity", opacity);
                layer.renderer.SetPropertyBlock(layer.properties);
            };
        }

        private void HideOwnedLiquidLayers()
        {
            if (world != null) world.ClearSpoonSurfaces();
            foreach (var layer in ownedLiquidLayers.Values) if (layer.renderer != null) layer.renderer.forceRenderingOff = true;
            foreach (var layer in fadingLiquidLayers) if (layer.renderer != null) layer.renderer.forceRenderingOff = true;
        }

        private void ShowFadingLiquidLayers(Camera camera, Matrix4x4 surfaceWorldToClip)
        {
            foreach (var layer in fadingLiquidLayers)
            {
                if (layer.renderer == null) continue;
                SetLiquidLayerProjection(camera, layer.properties, surfaceWorldToClip);
                layer.renderer.SetPropertyBlock(layer.properties);
                layer.renderer.forceRenderingOff = false;
            }
        }
        private void PrepareLiquidLayers()
        {
            liquidLayerOwners.Clear(); liquidLayerOwners.Add(0);
            if (world.ObjectSortingActive)
                foreach (var vessel in world.Items)
                    if (vessel != null && vessel.IsVessel && vessel.isActiveAndEnabled && vessel.Body.simulated)
                        liquidLayerOwners.Add(vessel.Id);
            removedLiquidLayers.Clear();
            foreach (uint owner in ownedLiquidLayers.Keys) if (!liquidLayerOwners.Contains(owner)) removedLiquidLayers.Add(owner);
            foreach (uint owner in removedLiquidLayers)
            {
                var layer = ownedLiquidLayers[owner];
                ownedLiquidLayers.Remove(owner);
                CacheLiquidLayer(layer);
            }
        }

        private void CacheLiquidLayer(OwnedLiquidLayer layer)
        {
            if (layer.renderer != null) layer.renderer.forceRenderingOff = true;
            layer.lastCompositedFrame = -1;
            if (cachedLiquidLayers.Count < MaxCachedLiquidLayers) cachedLiquidLayers.Push(layer);
            else DestroyLiquidLayer(layer);
        }
        private OwnedLiquidLayer GetLiquidLayer(uint owner)
        {
            if (!ownedLiquidLayers.TryGetValue(owner, out var layer))
            {
                layer = cachedLiquidLayers.Count > 0 ? cachedLiquidLayers.Pop() : new OwnedLiquidLayer();
                ownedLiquidLayers.Add(owner, layer);
            }
            if (layer.renderer == null)
            {
                var output = new GameObject("FluidExperiment Liquid Owner " + owner) { layer = world.itemLayer, hideFlags = HideFlags.DontSave };
                output.transform.SetParent(transform, false);
                output.AddComponent<MeshFilter>().sharedMesh = surfaceQuad;
                layer.renderer = output.AddComponent<MeshRenderer>();
                layer.renderer.sharedMaterial = surfaceDisplayMaterial;
                layer.renderer.shadowCastingMode = ShadowCastingMode.Off; layer.renderer.receiveShadows = false;
                layer.renderer.forceRenderingOff = true;
            }
            if (layer.texture == null || layer.texture.width != surfaceComposite.width || layer.texture.height != surfaceComposite.height || !layer.texture.IsCreated())
            {
                if (layer.texture != null) { layer.texture.Release(); Destroy(layer.texture); }
                layer.lastCompositedFrame = -1;
                layer.texture = CreateSurfaceTarget("Owner " + owner, surfaceComposite.width, surfaceComposite.height, RenderTextureFormat.ARGBHalf);
            }
            return layer;
        }
        private void SetLiquidLayerOutput(Camera camera, MeshRenderer renderer, MaterialPropertyBlock properties,
            RenderTexture texture, uint owner, Matrix4x4 surfaceWorldToClip)
        {
            properties.SetTexture("_SurfaceTex", texture);
            properties.SetVector("_SurfaceTex_TexelSize", new Vector4(1f / texture.width, 1f / texture.height, texture.width, texture.height));
            SetLiquidLayerProjection(camera, properties, surfaceWorldToClip);
            properties.SetFloat("_HighlightStrength", settings.surfaceHighlightStrength);
            properties.SetFloat("_HighlightWidth", settings.surfaceHighlightWidth);
            properties.SetFloat("_RimStrength", settings.polishLiquidAppearance ? settings.surfaceRimStrength : 0);
            properties.SetFloat("_LowerEdgeShade", settings.polishLiquidAppearance ? settings.surfaceLowerEdgeShade : 0);
            bool previewingReturn = owner != 0 && owner == returnPreviewOwner;
            properties.SetFloat("_ReturnShade", previewingReturn ? returnPreviewShade : 0f);
            properties.SetFloat("_ReturnOpacity", 1f);
            renderer.SetPropertyBlock(properties);
            if (world.ObjectSortingActive && world.TryGetLiquidVisualOrder(owner, out int layer, out int order))
            { renderer.sortingLayerID = layer; renderer.sortingOrder = order; }
            else { renderer.sortingLayerID = 0; renderer.sortingOrder = 0; }
            float distance = Mathf.Abs(Vector3.Dot(-camera.transform.position, camera.transform.forward));
            Vector3 center = camera.ViewportToWorldPoint(new Vector3(.5f, .5f, distance));
            Vector3 bottomLeft = camera.ViewportToWorldPoint(new Vector3(0, 0, distance));
            Vector3 topRight = camera.ViewportToWorldPoint(new Vector3(1, 1, distance));
            float scale = previewingReturn ? returnPreviewScale : 1f;
            // Scale the composited liquid with the preview art. Particle coordinates and collision stay in world space.
            if (scale != 1f)
            {
                center.x = Mathf.Lerp(returnPreviewPivot.x, center.x, scale);
                center.y = Mathf.Lerp(returnPreviewPivot.y, center.y, scale);
            }
            renderer.transform.SetPositionAndRotation(center, camera.transform.rotation);
            renderer.transform.localScale = new Vector3(Vector3.Dot(topRight - bottomLeft, camera.transform.right) * .5f * scale,
                Vector3.Dot(topRight - bottomLeft, camera.transform.up) * .5f * scale, 1);
            renderer.forceRenderingOff = false;
            if (owner != 0) world.BindSpoonSurface(owner, texture, renderer.transform);
        }
        private static void SetLiquidLayerProjection(Camera camera, MaterialPropertyBlock properties, Matrix4x4 surfaceWorldToClip)
        {
            // Offscreen presentation shares the projection that generated its texture.
            properties.SetMatrix("_SurfaceWorldToClip", surfaceWorldToClip);
            properties.SetFloat("_UseSurfaceProjection", camera.targetTexture != null ? 1f : 0f);
        }
        private static void ReleaseLiquidLayerTarget(OwnedLiquidLayer layer)
        {
            if (layer.texture == null) return;
            layer.texture.Release(); Destroy(layer.texture); layer.texture = null;
        }
        private static void DestroyLiquidLayer(OwnedLiquidLayer layer)
        {
            ReleaseLiquidLayerTarget(layer);
            if (layer.renderer != null) { layer.renderer.forceRenderingOff = true; Destroy(layer.renderer.gameObject); }
        }
        private void ReleaseOwnedLiquidTargets()
        {
            foreach (var layer in ownedLiquidLayers.Values) ReleaseLiquidLayerTarget(layer);
            foreach (var layer in cachedLiquidLayers) ReleaseLiquidLayerTarget(layer);
        }
        private void DisposeOwnedLiquidLayers()
        {
            if (world != null) world.ClearSpoonSurfaces();
            foreach (var layer in ownedLiquidLayers.Values) DestroyLiquidLayer(layer);
            foreach (var layer in cachedLiquidLayers) DestroyLiquidLayer(layer);
            foreach (var layer in fadingLiquidLayers) DestroyLiquidLayer(layer);
            ownedLiquidLayers.Clear(); cachedLiquidLayers.Clear();
            fadingLiquidLayers.Clear();
            liquidLayerOwners.Clear(); removedLiquidLayers.Clear();
        }
    }
}
