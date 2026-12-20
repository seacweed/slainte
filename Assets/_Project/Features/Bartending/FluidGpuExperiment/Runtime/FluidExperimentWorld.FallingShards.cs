using System.Collections.Generic;
using UnityEngine;

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed partial class FluidExperimentWorld
    {
        // Only the production cabinet opts in. Visual debris never enters the
        // pickup, Rigidbody2D, solid-contact or GPU liquid boundary registries.
        private sealed class FallingShard
        {
            public SpriteRenderer art;
            public FallingShard overlap;
            public Vector2 velocity;
            public float angularVelocity, age;
        }

        private readonly Dictionary<FluidExperimentBreakageProfile, FallingShard[]> shardPools =
            new Dictionary<FluidExperimentBreakageProfile, FallingShard[]>();
        private readonly List<FallingShard> fallingShards = new List<FallingShard>();

        internal void PrepareFallingShards(FluidExperimentBreakageProfile profile)
        {
            if (profile == null || profile.shards == null || shardPools.ContainsKey(profile)) return;
            // Bind the sprites during cabinet preparation. Loading each sprite on first
            // assignment was taking most of the impact frame, even with pooled objects.
            var definitions = profile.shards;
            var pool = new FallingShard[definitions.Length];
            for (int i = 0; i < definitions.Length; i++)
            {
                var piece = new GameObject("Falling glass", typeof(SpriteRenderer));
                piece.SetActive(false);
                piece.layer = itemLayer;
                piece.transform.SetParent(transform, false);
                var art = piece.GetComponent<SpriteRenderer>();
                art.sprite = definitions[i].sprite;
                pool[i] = new FallingShard { art = art };
            }
            shardPools.Add(profile, pool);
            fallingShards.Capacity += pool.Length;
        }

        internal bool TryShowFallingShards(FluidExperimentBreakableGlass glass, Vector2 center)
        {
            if (!shardPools.TryGetValue(glass.profile, out var pool)) return false;
            var body = glass.Body;
            var original = body.GetComponentInChildren<SpriteRenderer>();
            var pieces = glass.profile.shards;
            float scatterSpeed = Mathf.Clamp(glass.LastImpactSpeed * .22f, 1, 3);
            for (int i = 0; i < pieces.Length; i++)
            {
                var piece = pieces[i];
                var shard = pool[i];
                // If a refill also breaks before its predecessor clears the screen,
                // clone the already bound renderer once and reuse it on further overlaps.
                while (shard.art.gameObject.activeSelf)
                {
                    if (shard.overlap == null)
                    {
                        var copy = Instantiate(shard.art, transform);
                        copy.name = shard.art.name;
                        shard.overlap = new FallingShard { art = copy };
                        shard = shard.overlap;
                        break;
                    }
                    shard = shard.overlap;
                }
                fallingShards.Add(shard);
                Vector2 position = body.LocalToWorld(piece.localCenter);
                shard.age = 0;
                shard.velocity = glass.FractureVelocityAt(position)
                    + (position - center).normalized * scatterSpeed;
                shard.angularVelocity = glass.FractureAngularVelocity
                    + (i % 2 == 0 ? 1 : -1) * scatterSpeed * 75;
                var art = shard.art;
                art.sharedMaterial = original.sharedMaterial;
                art.sortingLayerID = original.sortingLayerID;
                art.sortingOrder = original.sortingOrder;
                art.transform.localScale = Vector3.Scale(body.transform.localScale,
                    new Vector3(piece.spriteScale.x, piece.spriteScale.y, 1));
                art.transform.SetPositionAndRotation(position, Quaternion.Euler(0, 0, body.Angle));
                art.gameObject.SetActive(true);
            }
            return true;
        }

        private void StepFallingShards(float dt)
        {
            if (fallingShards.Count == 0) return;
            float bottom = liquid.settings.gpuLiquidWorldMin.y - 2;
            for (int i = fallingShards.Count - 1; i >= 0; i--)
            {
                var shard = fallingShards[i];
                shard.velocity += Physics2D.gravity * dt;
                shard.age += dt;
                var pose = shard.art.transform;
                pose.position += (Vector3)(shard.velocity * dt);
                pose.Rotate(0, 0, shard.angularVelocity * dt);
                if (pose.position.y > bottom && shard.age < 3) continue;
                shard.art.gameObject.SetActive(false);
                int last = fallingShards.Count - 1;
                fallingShards[i] = fallingShards[last];
                fallingShards.RemoveAt(last);
            }
        }

        private void ClearFallingShards()
        {
            foreach (var shard in fallingShards) shard.art.gameObject.SetActive(false);
            fallingShards.Clear();
        }
    }
}
