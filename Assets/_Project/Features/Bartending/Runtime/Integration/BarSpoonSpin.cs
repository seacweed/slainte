using Slainte.Bartending.FluidGpuExperiment;
using UnityEngine;

namespace Slainte.Bartending
{
    // Only the artwork turns. The rigidbody, hit area, tip and liquid mask stay on their original paths.
    internal sealed class BarSpoonSpin : MonoBehaviour
    {
        private const float FrameSeconds = .1f;
        private FluidExperimentBody spoon;
        private SpriteRenderer art;
        private Sprite[] frames;
        private Sprite idleSprite;
        private Vector3 idleScale;
        private bool idleFlip;
        private Vector2 previous;
        private int frame = -1;
        private float elapsed;

        internal static void Attach(FluidExperimentBody body, Sprite[] sprites)
        {
            var renderer = body.GetComponentInChildren<SpriteRenderer>();
            if (renderer == null || renderer.transform == body.transform) return;
            var spin = renderer.gameObject.AddComponent<BarSpoonSpin>();
            spin.spoon = body;
            spin.art = renderer;
            spin.idleSprite = renderer.sprite;
            spin.idleScale = renderer.transform.localScale;
            spin.idleFlip = renderer.flipX;
            if (sprites != null && sprites.Length >= 3 && sprites[0] && sprites[1] && sprites[2])
                spin.frames = sprites;
            body.HeldChanged += spin.OnHeldChanged;
        }

        private void OnHeldChanged(FluidExperimentBody body, bool held)
        {
            previous = body.TargetPosition;
            Show(-1);
        }

        private void OnDestroy()
        {
            if (spoon != null) spoon.HeldChanged -= OnHeldChanged;
        }

        private void OnDisable() => Show(-1);
        private void LateUpdate() => Tick(Time.deltaTime);

        internal void Tick(float seconds)
        {
            if (!spoon.IsHeld) return;
            // Sample the constrained drag position once per rendered frame, independent of liquid ticks.
            var target = spoon.TargetPosition;
            bool moved = (target - previous).sqrMagnitude > 1e-10f;
            previous = target;
            if (!spoon.SpoonContactEnabled || !moved || seconds <= 0f)
            {
                Show(-1);
                return;
            }
            if (frame < 0) Show(0);
            else
            {
                elapsed += seconds;
                int steps = Mathf.FloorToInt(elapsed / FrameSeconds);
                elapsed -= steps * FrameSeconds;
                Show((frame + steps) % 3);
            }
        }

        private void Show(int next)
        {
            if (frame == next || art == null) return;
            frame = next;
            if (next < 0) elapsed = 0;
            if (frames != null)
            {
                art.sprite = next < 0 ? idleSprite : frames[next];
                return;
            }
            // Until dedicated art arrives, alternate edge, back and three-quarter views.
            float width = next == 0 ? .67f : next == 2 ? .84f : 1f;
            art.flipX = idleFlip ^ (next > 0);
            art.transform.localScale = new Vector3(idleScale.x * width, idleScale.y, idleScale.z);
        }
    }
}
