using System.Collections.Generic;
using UnityEngine;

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed class FluidExperimentEnvironmentHull
    {
        public BoxCollider2D Collider;
        public readonly Vector2[] Points = new Vector2[4];
        private Matrix4x4 matrix;
        private Vector2 size, offset;
        private bool ready;

        internal void Refresh()
        {
            Matrix4x4 next = Collider.transform.localToWorldMatrix;
            if (ready && next == matrix && size == Collider.size && offset == Collider.offset) return;
            matrix = next; size = Collider.size; offset = Collider.offset; ready = true;
            Vector2 half = size * .5f;
            Points[0] = matrix.MultiplyPoint3x4(offset - half);
            Points[1] = matrix.MultiplyPoint3x4(offset + new Vector2(half.x, -half.y));
            Points[2] = matrix.MultiplyPoint3x4(offset + half);
            Points[3] = matrix.MultiplyPoint3x4(offset + new Vector2(-half.x, half.y));
        }
    }

    public sealed partial class FluidExperimentWorld
    {
        [Header("Liquid environment")]
        public BoxCollider2D leftBoundary, rightBoundary, topBoundary;
        internal BoxCollider2D HeldVesselFloor { get; set; }
        internal bool KeepBottlePivotAtTopBoundary { get; set; }
        internal bool LiquidPassesThroughScreenEdges { get; set; }
        [Tooltip("Optional table surfaces. Liquid outside these surfaces drains at the simulation bounds.")]
        public BoxCollider2D[] liquidSurfaces = new BoxCollider2D[0];
        private readonly List<FluidExperimentEnvironmentHull> environmentHulls = new List<FluidExperimentEnvironmentHull>(3);
        private bool environmentResolved;

        // 화면 경계는 고체와 집기에는 계속 필요하다. 액체 충돌과 표면 마스크에만 같은 필터를 쓴다.
        internal bool IsLiquidObstacle(BoxCollider2D collider) =>
            collider != null && collider.isActiveAndEnabled
            && (!LiquidPassesThroughScreenEdges
                || (collider != leftBoundary && collider != rightBoundary && collider != topBoundary));

        // Explicit assembly references can change when a rig is moved to another scene.
        // Rebuild on rebinding; hull transforms themselves are refreshed without allocation.
        public void RebuildEnvironment()
        {
            environmentHulls.Clear();
            environmentResolved = false;
            ResolveEnvironment();
        }

        public IReadOnlyList<FluidExperimentEnvironmentHull> EnvironmentHulls
        {
            get
            {
                ResolveEnvironment();
                foreach (var hull in environmentHulls) if (hull.Collider != null) hull.Refresh();
                return environmentHulls;
            }
        }

        private void ResolveEnvironment()
        {
            if (environmentResolved) return;
            environmentResolved = true;
            // Older copies of the authored comparison scene migrate without editor-side mutation.
            if (leftBoundary == null) leftBoundary = transform.Find("LeftBoundary")?.GetComponent<BoxCollider2D>();
            if (rightBoundary == null) rightBoundary = transform.Find("RightBoundary")?.GetComponent<BoxCollider2D>();
            if (topBoundary == null) topBoundary = transform.Find("TopBoundary")?.GetComponent<BoxCollider2D>();
            foreach (var collider in new[] { leftBoundary, rightBoundary, topBoundary })
                if (collider != null) environmentHulls.Add(new FluidExperimentEnvironmentHull { Collider = collider });
            foreach (var collider in liquidSurfaces)
            {
                if (collider == null || collider == leftBoundary || collider == rightBoundary || collider == topBoundary) continue;
                bool duplicate = false;
                foreach (var hull in environmentHulls) if (hull.Collider == collider) { duplicate = true; break; }
                if (!duplicate) environmentHulls.Add(new FluidExperimentEnvironmentHull { Collider = collider });
            }
        }

        public Vector2 ConstrainHeldPosition(FluidExperimentBody body, Vector2 position, float angle, float margin = .005f)
        {
            ResolveEnvironment();
            if (body == null || environmentHulls.Count == 0) return position;
            Vector2 min = Vector2.zero, max = Vector2.zero;
            bool hasTopBoundary = topBoundary != null && topBoundary.isActiveAndEnabled;
            bool keepBottlePivot = hasTopBoundary && KeepBottlePivotAtTopBoundary && body.kind == LabItemKind.Bottle;
            float uprightTop = float.NegativeInfinity;
            float scaleY = keepBottlePivot ? body.transform.lossyScale.y : 0f;
            bool found = false;
            void Include(Vector2 local)
            {
                Vector2 p = body.PointAt(local, Vector2.zero, angle);
                if (!found) { min = max = p; found = true; }
                else { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                if (keepBottlePivot) uprightTop = Mathf.Max(uprightTop, local.y * scaleY);
            }
            if (body.collisionProfile != null)
            {
                foreach (var hull in body.collisionProfile.solids) foreach (var p in hull.points) Include(p);
                if (body.kind == LabItemKind.Shaker)
                    foreach (var p in body.collisionProfile.lid) Include(p);
            }
            else foreach (var p in body.liquidWall) Include(p);
            if (leftBoundary != null && leftBoundary.isActiveAndEnabled)
                position.x = Mathf.Max(position.x, leftBoundary.bounds.max.x - min.x + margin);
            if (rightBoundary != null && rightBoundary.isActiveAndEnabled)
                position.x = Mathf.Min(position.x, rightBoundary.bounds.min.x - max.x - margin);
            if (hasTopBoundary)
            {
                float topOffset = max.y;
                if (keepBottlePivot && found)
                {
                    // Keep the same ceiling for the pivot at every angle. A rotating
                    // bottle can extend past the view without pushing the grip down.
                    Vector2 pivot = body.rotationPivotLocal;
                    topOffset = uprightTop - pivot.y * scaleY + body.PointAt(pivot, Vector2.zero, angle).y;
                }
                position.y = Mathf.Min(position.y, topBoundary.bounds.min.y - topOffset - margin);
            }
            // Native contact is suspended during pickup. Keep the vessel above the worktop
            // so its contents cannot cross the table's GPU collision and surface mask.
            if (found && body.IsVessel && HeldVesselFloor != null && HeldVesselFloor.isActiveAndEnabled)
                position.y = Mathf.Max(position.y, HeldVesselFloor.bounds.max.y - min.y + margin);
            return position;
        }
    }
}
