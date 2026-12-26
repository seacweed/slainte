using System;
using System.Collections.Generic;
using UnityEngine;

public enum ExpressionPlayMode
{
    Static = 0,
    Once   = 1,
    Loop   = 2
}

[Serializable]
public class ExpressionFrame
{
    public const float DefaultDuration = 0.1f;

    public Sprite sprite;
    [Tooltip("비워 두면 표정의 overlaySprite를 그대로 쓴다.")]
    public Sprite overlaySprite;
    [Tooltip("이 프레임을 보여 줄 시간(초). 0 이하면 기본값 0.1초.")]
    public float duration = DefaultDuration;

    // 인스펙터에서 새로 추가한 요소는 필드 초기값 대신 0으로 채워질 수 있어 기본값으로 보정한다.
    public float SafeDuration => duration > 0f ? duration : DefaultDuration;
}

// 표정 키 하나를 기본값 폴백까지 적용해 풀어낸 결과. CharacterView는 이 값만 보고 재생한다.
public readonly struct CharacterExpression
{
    public readonly string Key;
    public readonly Sprite Sprite;
    public readonly Sprite OverlaySprite;
    public readonly Sprite BlinkSprite;
    public readonly Sprite BlinkOverlaySprite;
    public readonly ExpressionPlayMode PlayMode;
    public readonly IReadOnlyList<ExpressionFrame> Frames;

    public CharacterExpression(
        string key,
        Sprite sprite,
        Sprite overlaySprite,
        Sprite blinkSprite,
        Sprite blinkOverlaySprite,
        ExpressionPlayMode playMode,
        IReadOnlyList<ExpressionFrame> frames)
    {
        Key = key;
        Sprite = sprite;
        OverlaySprite = overlaySprite;
        BlinkSprite = blinkSprite;
        BlinkOverlaySprite = blinkOverlaySprite;
        PlayMode = frames != null && frames.Count > 0 ? playMode : ExpressionPlayMode.Static;
        Frames = frames;
    }

    public static CharacterExpression FromSprite(Sprite sprite) =>
        new(string.Empty, sprite, null, null, null, ExpressionPlayMode.Static, null);

    public bool IsAnimated => PlayMode != ExpressionPlayMode.Static;
}

[CreateAssetMenu(menuName = "Slainte/Character Data", fileName = "CharacterData_")]
public class CharacterData : ScriptableObject
{
    // 정지 표정과 움직이는 표정은 서로 다른 key로 나눈다(예: smile / smile_anim / smile_loop).
    // Once는 frames를 차례로 보여 준 뒤 sprite에서 멈추고, Loop는 frames만 반복한다(sprite는 미리보기용).
    [Serializable]
    public class ExpressionEntry
    {
        public string key;
        public Sprite sprite;
        public Sprite overlaySprite;
        public Sprite blinkSprite;
        public Sprite blinkOverlaySprite;
        public ExpressionPlayMode playMode;
        public List<ExpressionFrame> frames = new();
    }

    public string key;
    public string displayName;
    public string englishName;
    public Color nameColor = Color.white;
    public Sprite defaultSprite;
    public Sprite defaultOverlaySprite;
    public Sprite defaultBlinkSprite;
    public Sprite defaultBlinkOverlaySprite;

    [Header("Expressions")]
    public List<ExpressionEntry> expressions = new();

    public CharacterExpression ResolveExpression(string expressionKey)
    {
        ExpressionEntry entry = FindExpression(expressionKey);
        return new CharacterExpression(
            entry != null ? entry.key : string.Empty,
            Pick(entry?.sprite, defaultSprite),
            Pick(entry?.overlaySprite, defaultOverlaySprite),
            Pick(entry?.blinkSprite, defaultBlinkSprite),
            Pick(entry?.blinkOverlaySprite, defaultBlinkOverlaySprite),
            entry != null ? entry.playMode : ExpressionPlayMode.Static,
            entry?.frames);
    }

    public Sprite GetSprite(string expressionKey) =>
        Pick(FindExpression(expressionKey)?.sprite, defaultSprite);

    public Sprite GetOverlaySprite(string expressionKey) =>
        Pick(FindExpression(expressionKey)?.overlaySprite, defaultOverlaySprite);

    public Sprite GetBlinkSprite(string expressionKey) =>
        Pick(FindExpression(expressionKey)?.blinkSprite, defaultBlinkSprite);

    public Sprite GetBlinkOverlaySprite(string expressionKey) =>
        Pick(FindExpression(expressionKey)?.blinkOverlaySprite, defaultBlinkOverlaySprite);

    private ExpressionEntry FindExpression(string expressionKey)
    {
        if (string.IsNullOrWhiteSpace(expressionKey)) return null;

        for (int i = 0; i < expressions.Count; i++)
        {
            ExpressionEntry entry = expressions[i];
            if (entry != null && string.Equals(entry.key, expressionKey, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }

    private static Sprite Pick(Sprite preferred, Sprite fallback) =>
        preferred != null ? preferred : fallback;
}
