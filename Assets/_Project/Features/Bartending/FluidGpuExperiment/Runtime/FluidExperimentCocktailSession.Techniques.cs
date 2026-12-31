using System.Collections.Generic;
using UnityEngine;

namespace Slainte.Bartending.FluidGpuExperiment
{
    public sealed partial class FluidExperimentCocktailSession
    {
        [Header("Technique observation (metadata only)")]
        [Min(.01f)] public float stirMinimumSpeed = .04f;
        [Min(0)] public float stirMinimumAngularSpeed = 5;
        [Min(.05f)] public float stirAttemptDuration = .35f;
        [Min(.1f)] public float stirCompletionDuration = 1;
        [Range(0, 1)] public float stirCompositionTolerance = .08f;
        [Min(0)] public float stirUniformDuration = .15f;
        [Min(.1f)] public float shakeMinimumSpeed = 2;
        [Min(.2f)] public float shakeCompletionDuration = 1;
        [Min(1)] public int shakeMinimumReversals = 2;
        [Min(.1f)] public float shakeMaximumReversalInterval = 1;

        private sealed class ContentSignature
        {
            public ulong slots;
            public CocktailTechnique completed;
            public bool allShakenWithIce, anyShakenWithIce;
            public readonly Dictionary<ItemDef, double> ingredients = new Dictionary<ItemDef, double>();
            public bool Same(ContentSignature other)
            {
                if (other == null || slots != other.slots || ingredients.Count != other.ingredients.Count) return false;
                foreach (var pair in ingredients)
                    if (!other.ingredients.TryGetValue(pair.Key, out double amount)
                        || System.Math.Abs(pair.Value - amount) > .001) return false;
                return true;
            }
        }
        private sealed class TechniqueObservation
        {
            public ContentSignature signature;
            public int revision;
            public float shakeTime, shakeWindowStart, lastFastMotionTime;
            public bool hasRecentReversal;
            // A pause must neither erase progress nor advance the final uniformity check.
            public float stirTime, uniformStartStirTime = -1, nextStirCheck;
            public float UniformStirTime => uniformStartStirTime < 0 ? 0 : stirTime - uniformStartStirTime;
            public Vector2 previousFastDirection;
            public int reversals;
            public bool attempted, stirred, shaken, ice;
        }
        private readonly Dictionary<FluidExperimentBody, TechniqueObservation> observations =
            new Dictionary<FluidExperimentBody, TechniqueObservation>();
        private readonly ContentSignature latestContents = new ContentSignature();
        private float techniqueTime;
        private FluidExperimentBody soundingShaker;
        private Vector2 previousShakeDirection;
        private float lastShakeMotionTime, nextShakeSound;

        // Progress belongs to the contents. The overlay decides which steps are visible.
        private bool TryGetCurrentObservation(FluidExperimentBody vessel, out TechniqueObservation state)
        {
            state = null;
            if (!Available || vessel == null || Gpu != observedLiquid || observedGeneration != Gpu.SimulationGeneration
                || !observations.TryGetValue(vessel, out state)) return false;
            if (state.ice == HasIce(vessel))
            {
                if (state.revision == Gpu.SnapshotRevision) return true;
                CaptureSignature(vessel, latestContents);
                // GPU slots can be reused between snapshots. A completed batch cannot
                // lose a mark in place, even if the refill has the same recipe and ml.
                if (state.signature.Same(latestContents)
                    && (!state.stirred || (latestContents.completed & CocktailTechnique.Stir) != 0)
                    && (!state.shaken || ((latestContents.completed & CocktailTechnique.Shake) != 0
                        && (!state.ice || latestContents.allShakenWithIce))))
                {
                    state.revision = Gpu.SnapshotRevision;
                    return true;
                }
            }
            observations.Remove(vessel);
            state = null;
            return false;
        }

        internal int ShakePercent(FluidExperimentBody vessel, IceRequirement shakeIce = IceRequirement.Any)
        {
            if (!TryGetCurrentObservation(vessel, out var state)) return 0;
            if (shakeIce == IceRequirement.Required && !state.ice
                || shakeIce == IceRequirement.None && (state.ice || state.signature.anyShakenWithIce)) return 0;
            if (state.shaken) return 100;
            float elapsed = state.shakeTime / Mathf.Max(.2f, shakeCompletionDuration);
            float turns = (float)state.reversals / Mathf.Max(1, shakeMinimumReversals);
            return Mathf.Min(99, Mathf.FloorToInt(100f * Mathf.Min(elapsed, turns)));
        }

        // Technique flags travel with the liquid, even when the player changes vessels.
        // Take the intersection so fresh, untreated ingredients invalidate completion.
        internal CocktailTechnique CompletedTechniquesIn(FluidExperimentBody vessel, IceRequirement shakeIce = IceRequirement.Any)
        {
            if (!Available || vessel == null || Gpu.Snapshot == null) return CocktailTechnique.None;
            var completed = CocktailTechnique.Stir | CocktailTechnique.Shake;
            bool found = false;
            foreach (var particle in Gpu.Snapshot)
            {
                if (particle.Active == 0 || particle.VesselId != vessel.Id || particle.VolumeMl <= 0) continue;
                found = true;
                completed &= (CocktailTechnique)particle.TechniqueFlags;
                if (shakeIce != IceRequirement.Any && ((particle.StateFlags & 2u) != 0) != (shakeIce == IceRequirement.Required))
                    completed &= ~CocktailTechnique.Shake;
                if (completed == CocktailTechnique.None) break;
            }
            return found ? completed : CocktailTechnique.None;
        }

        internal bool HasActiveSpoon(FluidExperimentBody vessel)
        {
            if (!Available || vessel == null || world.interactor == null) return false;
            var spoon = world.interactor.Held;
            return spoon != null && spoon.kind == LabItemKind.Spoon && spoon.SpoonLiquidVessel == vessel;
        }

        // A combined recipe can show stored stir progress while the shaker is in use.
        internal int StirPercent(FluidExperimentBody vessel)
        {
            if (!TryGetCurrentObservation(vessel, out var state)) return 0;
            if (state.stirred) return 100;

            float motion = Mathf.Min(state.stirTime, stirCompletionDuration);
            float uniform = Mathf.Min(state.UniformStirTime, stirUniformDuration);
            float required = Mathf.Max(.1f, stirCompletionDuration + stirUniformDuration);
            return Mathf.Clamp(Mathf.FloorToInt(100f * (motion + uniform) / required), 0, 99);
        }

        private void ResetTechniqueTracking()
        {
            observations.Clear();
            techniqueTime = 0;
            soundingShaker = null;
        }

        private void CaptureSignature(FluidExperimentBody vessel, ContentSignature signature)
        {
            signature.slots = 1469598103934665603UL;
            signature.completed = CocktailTechnique.Stir | CocktailTechnique.Shake;
            signature.allShakenWithIce = true;
            signature.anyShakenWithIce = false;
            signature.ingredients.Clear();
            var particles = Gpu.Snapshot;
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i].Active == 0 || particles[i].VesselId != vessel.Id) continue;
                signature.slots = unchecked((signature.slots ^ (ulong)(i + 1)) * 1099511628211UL);
                signature.completed &= (CocktailTechnique)particles[i].TechniqueFlags;
                bool shakenWithIce = (particles[i].StateFlags & 2u) != 0;
                signature.allShakenWithIce &= shakenWithIce;
                signature.anyShakenWithIce |= shakenWithIce;
            }
            foreach (var pair in Gpu.IngredientsIn(vessel.Id))
                if (pair.Value > .00001) signature.ingredients.Add(pair.Key, pair.Value);
        }

        private bool HasIce(FluidExperimentBody vessel)
        {
            foreach (var body in world.Items)
                if (body != null && body.kind == LabItemKind.Ice && !body.IsHeld && body.ContainingVesselId == vessel.Id
                    && body.Body != null && body.Body.simulated) return true;
            return false;
        }

        private TechniqueObservation BeginObservation(FluidExperimentBody vessel)
        {
            Gpu.ReadbackNow();
            var observation = new TechniqueObservation { signature = new ContentSignature(),
                revision = Gpu.SnapshotRevision, ice = HasIce(vessel) };
            CaptureSignature(vessel, observation.signature);
            observations[vessel] = observation;
            return observation;
        }

        /// <summary>Called after a completed physics/liquid tick, before body history is synchronized.</summary>
        public void ObserveTechniques(float dt)
        {
            SynchronizeGeneration();
            if (!Available) { observations.Clear(); return; }
            if (dt <= 0 || !float.IsFinite(dt)) return;
            techniqueTime += dt;
            // Rotation and the upright-return animation move the body around its pivot without shaking it.
            bool observeShakeSound = world.GameplaySfxEnabled && world.interactor != null
                && !world.interactor.Rotating && !world.interactor.Returning;
            if (soundingShaker != null && (!observeShakeSound || !soundingShaker.IsHeld || !soundingShaker.HasCap))
                soundingShaker = null;
            foreach (var vessel in world.Items)
            {
                if (vessel == null || !vessel.IsVessel || !vessel.isActiveAndEnabled) continue;
                bool stirring = IsStirring(vessel, dt);
                bool shaking = vessel.kind == LabItemKind.Shaker && vessel.HasCap && vessel.IsHeld
                    && (vessel.Position - vessel.PreviousPosition).magnitude / dt >= shakeMinimumSpeed;
                if (shaking && observeShakeSound) PlayShakeSound(vessel);
                // Inspect published snapshots even while the spoon is out. A drained
                // vessel ends the batch without forcing a synchronous GPU read on idle.
                bool current = TryGetCurrentObservation(vessel, out var state);
                if (current && !shaking && vessel.kind == LabItemKind.Shaker)
                {
                    state.hasRecentReversal = false;
                    // Allow the brief low-speed turning point of a continuous swing.
                    // After a stop, the first stroke establishes a new direction only.
                    if (!vessel.HasCap || !vessel.IsHeld || techniqueTime - state.lastFastMotionTime >= .15f)
                        state.previousFastDirection = Vector2.zero;
                }
                if (!stirring && !shaking) continue;
                if (!current) state = BeginObservation(vessel);
                if (state.signature.ingredients.Count == 0) { observations.Remove(vessel); continue; }
                if (stirring) ObserveStir(vessel, state, dt);
                if (shaking) ObserveShake(vessel, state, dt);
            }
        }

        private void PlayShakeSound(FluidExperimentBody vessel)
        {
            float now = Time.unscaledTime;
            Vector2 direction = (vessel.Position - vessel.PreviousPosition).normalized;
            if (soundingShaker == vessel && now - lastShakeMotionTime < .45f
                && Vector2.Dot(previousShakeDirection, direction) <= 0)
                CraftingSfx.PlayPaced(CraftingSfx.Shake, CraftingSfx.ShakeInterval, ref nextShakeSound);
            soundingShaker = vessel;
            previousShakeDirection = direction;
            lastShakeMotionTime = now;
        }

        private bool RefreshUnchanged(FluidExperimentBody vessel, TechniqueObservation state)
        {
            Gpu.ReadbackNow();
            return TryGetCurrentObservation(vessel, out var current) && current == state;
        }

        private void ObserveStir(FluidExperimentBody vessel, TechniqueObservation state, float dt)
        {
            if (state.stirred) return;
            state.stirTime += dt;
            if (!state.attempted && state.stirTime >= stirAttemptDuration)
            {
                Gpu.MarkCocktailTechnique(vessel, CocktailTechnique.None, true, false);
                state.attempted = true;
            }
            if (state.stirTime < stirCompletionDuration || state.stirTime < state.nextStirCheck) return;
            state.nextStirCheck = state.stirTime + .1f;
            if (!RefreshUnchanged(vessel, state) || !IsStirring(vessel, dt)) return;
            if (!Gpu.CocktailMixtureUniform(vessel, stirCompositionTolerance))
            {
                state.uniformStartStirTime = -1;
                return;
            }
            if (state.uniformStartStirTime < 0) state.uniformStartStirTime = state.stirTime;
            if (state.UniformStirTime < stirUniformDuration) return;
            state.stirred = Gpu.MarkCocktailTechnique(vessel, CocktailTechnique.Stir, true, false);
        }

        private void ObserveShake(FluidExperimentBody vessel, TechniqueObservation state, float dt)
        {
            if (state.shaken) return;
            Vector2 direction = (vessel.Position - vessel.PreviousPosition).normalized;
            // Keep earned progress across pauses. A new stroke must reverse before it earns time.
            if (state.previousFastDirection == Vector2.zero || techniqueTime - state.shakeWindowStart > shakeMaximumReversalInterval)
            {
                state.shakeWindowStart = techniqueTime;
                state.hasRecentReversal = false;
            }
            else if (Vector2.Dot(state.previousFastDirection, direction) <= 0)
            {
                state.reversals++;
                state.shakeWindowStart = techniqueTime;
                state.hasRecentReversal = true;
            }
            state.previousFastDirection = direction;
            state.lastFastMotionTime = techniqueTime;
            if (!state.hasRecentReversal) return;
            state.shakeTime += dt;
            if (state.reversals < shakeMinimumReversals || state.shakeTime < shakeCompletionDuration
                || !RefreshUnchanged(vessel, state)) return;
            state.shaken = Gpu.MarkCocktailTechnique(vessel, CocktailTechnique.Shake, false, state.ice);
        }

        private bool IsStirring(FluidExperimentBody vessel, float dt)
        {
            foreach (var spoon in world.Items)
            {
                if (TryGetStirContact(spoon, vessel, dt, out _, out _, out bool moving) && moving) return true;
            }
            return false;
        }

        internal bool TryGetStirContact(FluidExperimentBody spoon, FluidExperimentBody vessel, float dt,
            out Vector2 relative, out Vector2 wetPoint, out bool moving)
        {
            relative = wetPoint = Vector2.zero; moving = false;
            if (dt <= 0 || spoon == null || spoon.kind != LabItemKind.Spoon || !spoon.IsHeld || spoon.collisionProfile == null
                || !spoon.SpoonContactEnabled || spoon.SpoonLiquidVessel != vessel) return false;
            relative = (spoon.Position - spoon.PreviousPosition - (vessel.Position - vessel.PreviousPosition)) / dt;
            float angular = Mathf.Abs(Mathf.DeltaAngle(spoon.PreviousAngle, spoon.Angle)
                - Mathf.DeltaAngle(vessel.PreviousAngle, vessel.Angle)) / dt;
            moving = relative.magnitude >= stirMinimumSpeed || angular >= stirMinimumAngularSpeed;
            return SpoonTouchesLiquid(spoon, vessel, out wetPoint);
        }

        private bool SpoonTouchesLiquid(FluidExperimentBody spoon, FluidExperimentBody vessel, out Vector2 wetPoint)
        {
            wetPoint = Vector2.zero; int count = 0;
            float reachSquared = Gpu.Radius * Gpu.Radius * 2.25f;
            Bounds bounds = spoon.SolidBounds; bounds.Expand(Gpu.Radius * 3);
            foreach (var particle in Gpu.Snapshot)
            {
                if (particle.Active == 0 || particle.VesselId != vessel.Id || !bounds.Contains(particle.Position)) continue;
                foreach (var hull in spoon.collisionProfile.solids)
                {
                    bool touches = FluidExperimentCollisionProfile.Contains(hull.points, spoon.WorldToLocal(particle.Position));
                    for (int i = 0; !touches && i < hull.points.Length; i++)
                    {
                        Vector2 a = spoon.LocalToWorld(hull.points[i]);
                        Vector2 edge = spoon.LocalToWorld(hull.points[(i + 1) % hull.points.Length]) - a;
                        float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(particle.Position - a, edge) / edge.sqrMagnitude) : 0;
                        if ((particle.Position - a - edge * t).sqrMagnitude <= reachSquared) touches = true;
                    }
                    if (touches) { wetPoint += particle.Position; count++; break; }
                }
            }
            if (count > 0) wetPoint /= count;
            return count > 0;
        }
    }
}
