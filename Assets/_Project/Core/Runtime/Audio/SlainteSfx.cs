using UnityEngine;

public static class SlainteSfx
{
    private static readonly System.Random Variants = new();

    public static void Play(string clipName)
    {
        AudioManager.Instance?.PlaySfx(clipName);
    }

    public static void PlayVariant(params string[] clipNames)
    {
        if (clipNames == null || clipNames.Length == 0) return;

        AudioManager audio = AudioManager.Instance;
        if (audio == null) return;

        AudioClip selected = null;
        int available = 0;
        foreach (string clipName in clipNames)
        {
            AudioClip clip = audio.LoadSfxClip(clipName);
            if (clip == null) continue;

            // Choose uniformly among available clips without allocating a second list.
            if (Variants.Next(++available) == 0)
                selected = clip;
        }

        if (selected != null)
            audio.PlaySfxClip(selected);
    }
}
