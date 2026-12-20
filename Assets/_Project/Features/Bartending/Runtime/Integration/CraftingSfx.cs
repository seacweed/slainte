using UnityEngine;

namespace Slainte.Bartending
{
    internal static class CraftingSfx
    {
        internal const float IceInterval = .25f;
        internal const float PourInterval = .25f;
        internal const float PowderInterval = .5f;
        internal const float ShakeInterval = .4f;

        internal static readonly string[] BottleHover = { "sfx_bottle_1", "sfx_bottle_2" };
        internal static readonly string[] BottlePickup = { "sfx_glassClick_1", "sfx_glassClick_2" };
        internal static readonly string[] GlassHover = { "sfx_glass_1", "sfx_glass_2" };
        // The original garnish cue shipped under this resource name.
        internal static void PlayGarnishHover()
        {
            var audio = AudioManager.Instance;
            if (audio == null) return;
            var clip = audio.LoadSfxClip("sfx_garni_hover");
            if (clip != null) audio.PlaySfxClip(clip);
            else audio.PlaySfx("sfx_hover_grnsh");
        }

        internal static readonly string[] GarnishPickup = { "sfx_garni_click_1", "sfx_garni_click_2" };
        internal static readonly string[] Shake = { "sfx_shake1", "sfx_shake2", "sfx_shake3" };
        internal static readonly string[] Ice = { "sfx_ice1", "sfx_ice2", "sfx_ice3" };
        internal static readonly string[] Liquid = { "sfx_pour_1", "sfx_pour_2", "sfx_pour_3", "sfx_pour_4", "sfx_pour_5" };
        internal static readonly string[] Powder = { "sfx_powder_1", "sfx_powder_2", "sfx_powder_3" };

#if UNITY_EDITOR
        // One source per emitting object. A renewed flow reverses the fade on the same voice.
        internal sealed class PourPreview
        {
            private const float Grace = .08f;
            private const float Fade = .08f;
            private AudioSource source;
            private float volume, quietTime;
            private bool paused;
            internal bool Active { get; private set; }

            internal void Emit(GameObject emitter, AudioClip clip)
            {
                quietTime = 0;
                if (Active) return;
                if (source == null)
                {
                    var audio = AudioManager.Instance;
                    if (audio == null) return;
                    source = audio.CreatePourPreviewSource(emitter);
                    volume = source.volume;
                }
                source.clip = clip;
                source.volume = 0;
                source.Play();
                Active = true;
            }

            internal void SetPaused(bool value)
            {
                if (paused == value) return;
                paused = value;
                if (paused) source.Pause();
                else source.UnPause();
            }

            internal void Tick(bool flowing, float dt)
            {
                quietTime = flowing ? 0 : quietTime + dt;
                bool ending = quietTime > Grace;
                source.volume = Mathf.MoveTowards(source.volume, ending ? 0 : volume,
                    volume * dt / (ending ? Fade : .025f));
                if (ending && source.volume <= 0) Stop();
            }

            internal void Stop()
            {
                if (!Active) return;
                if (source != null)
                {
                    source.Stop();
                    source.clip = null;
                }
                paused = false;
                Active = false;
            }
        }
#endif

        // The supplied clips are discrete sounds. Retrigger from successful simulation events at a bounded rate.
        internal static void PlayPaced(string[] variants, float interval, ref float nextTime)
        {
            float now = Time.unscaledTime;
            if (now < nextTime) return;
            nextTime = now + interval;
            SlainteSfx.PlayVariant(variants);
        }
    }
}
