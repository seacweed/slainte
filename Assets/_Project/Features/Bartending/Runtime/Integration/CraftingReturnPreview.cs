using System;
using System.Collections.Generic;
using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    // Draw scaled copies so the held body's collider, grip and liquid volume keep their authored size.
    internal sealed class CraftingReturnPreview
    {
        private const float PreviewScale = .86f;
        private const float BlackCoverage = .4f;
        private const float Duration = .18f;
        private readonly Transform parent;
        private readonly FluidExperimentWorld world;
        private readonly List<SpriteRenderer> scratch = new List<SpriteRenderer>();
        private readonly List<SpriteRenderer> originals = new List<SpriteRenderer>();
        private readonly List<SpriteRenderer> copies = new List<SpriteRenderer>();
        private readonly Stack<SpriteRenderer> availableCopies = new Stack<SpriteRenderer>();
        private readonly List<ReturnFade> fades = new List<ReturnFade>();
        private FluidExperimentBody previewBody;
        private float progress;

        private sealed class ReturnFade
        {
            public float progress;
            public (SpriteRenderer art, Color color)[] sprites;
            public Action<float> setLiquidOpacity;
        }

        public CraftingReturnPreview(Transform parent, FluidExperimentWorld world)
        {
            this.parent = parent;
            this.world = world;
        }

        public void Update(FluidExperimentBody held, bool inZone, float deltaTime)
        {
            UpdateFades(deltaTime);
            if (previewBody != held)
            {
                ClearPreview();
                previewBody = held;
            }
            if (held == null) return;

            progress = Mathf.MoveTowards(progress, inZone ? 1f : 0f, deltaTime / Duration);
            if (progress > 0f) DrawHeld(held);
            else if (copies.Count > 0) ClearPreview();
        }

        public void CaptureReturn(FluidExperimentBody body)
        {
            if (previewBody != body)
            {
                ClearPreview();
                previewBody = body;
            }
            DrawHeld(body);
        }

        public void FinishReturn(FluidExperimentBody body, bool succeeded)
        {
            if (!succeeded)
            {
                ClearPreview();
                return;
            }

            var fade = new ReturnFade
            {
                sprites = new (SpriteRenderer, Color)[copies.Count],
                setLiquidOpacity = world.Liquid.DetachReturnLiquid(body.Id)
            };
            for (int i = 0; i < copies.Count; i++) fade.sprites[i] = (copies[i], copies[i].color);
            fades.Add(fade);
            copies.Clear();
            ClearPreview();
        }

        public void Clear()
        {
            ClearPreview();
            foreach (var fade in fades) ReleaseFade(fade);
            fades.Clear();
        }

        private void ClearPreview()
        {
            RestoreOriginals();
            TrimCopies(0);
            previewBody = null;
            progress = 0f;
            if (world != null && world.Liquid != null) world.Liquid.SetReturnPreview(0, Vector2.zero, 1f, 0f);
        }

        private void RestoreOriginals()
        {
            foreach (var original in originals)
                if (original != null) original.forceRenderingOff = false;
            originals.Clear();
        }

        private void UpdateFades(float deltaTime)
        {
            for (int i = fades.Count - 1; i >= 0; i--)
            {
                var fade = fades[i];
                fade.progress = Mathf.MoveTowards(fade.progress, 1f, deltaTime / Duration);
                if (fade.progress >= 1f)
                {
                    ReleaseFade(fade);
                    fades.RemoveAt(i);
                    continue;
                }

                float opacity = 1f - Mathf.SmoothStep(0f, 1f, fade.progress);
                foreach (var (art, originalColor) in fade.sprites)
                {
                    Color color = originalColor;
                    color.a *= opacity;
                    art.color = color;
                }
                fade.setLiquidOpacity?.Invoke(opacity);
            }
        }

        private void ReleaseFade(ReturnFade fade)
        {
            foreach (var sprite in fade.sprites) PoolCopy(sprite.art);
            fade.setLiquidOpacity?.Invoke(0f);
        }

        private void DrawHeld(FluidExperimentBody body)
        {
            RestoreOriginals();
            float blend = Mathf.SmoothStep(0f, 1f, progress);
            float scale = Mathf.Lerp(1f, PreviewScale, blend);
            float shade = BlackCoverage * blend;
            Vector3 pivot = body.transform.position;
            CopyArt(body, pivot, scale, shade);
            if (body.IsVessel)
                foreach (var item in world.Items)
                    if (item != null && item.ContainingVessel == body) CopyArt(item, pivot, scale, shade);
            TrimCopies(originals.Count);
            world.Liquid.SetReturnPreview(body.Id, pivot, scale, shade);
        }

        private void CopyArt(FluidExperimentBody body, Vector3 pivot, float scale, float shade)
        {
            body.GetComponentsInChildren(false, scratch);
            foreach (var source in scratch)
            {
                if (!source.enabled || source.forceRenderingOff || source.sprite == null) continue;
                int index = originals.Count;
                if (index == copies.Count) copies.Add(TakeCopy());
                var copy = copies[index];
                var pose = source.transform;
                Color color = source.color;
                color.r *= 1f - shade;
                color.g *= 1f - shade;
                color.b *= 1f - shade;

                copy.gameObject.layer = source.gameObject.layer;
                copy.sharedMaterial = source.sharedMaterial;
                copy.sprite = source.sprite;
                copy.color = color;
                copy.flipX = source.flipX;
                copy.flipY = source.flipY;
                copy.drawMode = source.drawMode;
                if (source.drawMode != SpriteDrawMode.Simple) copy.size = source.size;
                copy.maskInteraction = source.maskInteraction;
                copy.spriteSortPoint = source.spriteSortPoint;
                copy.sortingLayerID = source.sortingLayerID;
                copy.sortingOrder = source.sortingOrder;
                copy.transform.SetPositionAndRotation(Vector3.Lerp(pivot, pose.position, scale), pose.rotation);
                copy.transform.localScale = pose.lossyScale * scale;
                copy.forceRenderingOff = false;
                source.forceRenderingOff = true;
                originals.Add(source);
            }
        }

        private SpriteRenderer TakeCopy()
        {
            if (availableCopies.Count > 0) return availableCopies.Pop();
            var copy = new GameObject("ShelfReturnPreview") { hideFlags = HideFlags.DontSave };
            copy.transform.SetParent(parent, false);
            return copy.AddComponent<SpriteRenderer>();
        }

        private void TrimCopies(int count)
        {
            for (int i = copies.Count - 1; i >= count; i--)
            {
                PoolCopy(copies[i]);
                copies.RemoveAt(i);
            }
        }

        private void PoolCopy(SpriteRenderer copy)
        {
            if (copy == null) return;
            copy.forceRenderingOff = true;
            availableCopies.Push(copy);
        }
    }
}
