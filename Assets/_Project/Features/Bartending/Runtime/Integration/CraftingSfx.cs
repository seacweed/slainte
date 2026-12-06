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
        internal static readonly string[] GarnishHover = { "sfx_hover_grnsh", "sfx_hover_grnsh_2" };
        internal static readonly string[] GarnishPickup = { "sfx_garni_click_1", "sfx_garni_click_2" };
        internal static readonly string[] Shake = { "sfx_shake1", "sfx_shake2", "sfx_shake3" };
        internal static readonly string[] Ice = { "sfx_ice1", "sfx_ice2", "sfx_ice3" };
        internal static readonly string[] Liquid = { "sfx_pour_1", "sfx_pour_2", "sfx_pour_3", "sfx_pour_4", "sfx_pour_5" };
        internal static readonly string[] Powder = { "sfx_powder_1", "sfx_powder_2", "sfx_powder_3" };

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
