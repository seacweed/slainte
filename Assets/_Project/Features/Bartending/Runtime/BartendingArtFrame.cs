using UnityEngine;

namespace Slainte.Bartending
{
    // Existing mouth, grip, collision and attachment coordinates use the original
    // frame. New art may extend equally on both sides of its centre at the same PPU.
    public static class BartendingArtFrame
    {
        public const int Width = 310;
        public const int Height = 590;
        public const int MaximumWidth = 2048;
        public const int PixelsPerUnit = 100;

        public static bool IsSupported(Vector2 size) =>
            size.x >= Width && size.x <= MaximumWidth && size.y == Height;

        public static Rect ReferenceRect(Rect canvas)
        {
            if (canvas.width == Width || !IsSupported(canvas.size)) return canvas;
            return new Rect(canvas.center.x - Width * .5f, canvas.y, Width, Height);
        }

        // Only use this for geometry authored in the reference frame.
        // SpriteRenderer and shelf artwork must still display the full sprite.
        public static Bounds ReferenceBounds(Sprite sprite)
        {
            Bounds bounds = sprite.bounds;
            Vector2 size = sprite.rect.size;
            if (size.x > Width && IsSupported(size) && Mathf.Approximately(sprite.pixelsPerUnit, PixelsPerUnit))
            {
                Vector3 extent = bounds.extents;
                extent.x = Width * .5f / PixelsPerUnit;
                bounds.extents = extent;
            }
            return bounds;
        }
    }
}
