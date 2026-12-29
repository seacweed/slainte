using System;
using System.Collections.Generic;
using UnityEngine;

// 에피소드 연출 명령(#NODE_DIRECTIONS)의 키 → 그림 연결표. 경로 문자열로 불러오면 빌드에서 빠질 수 있어
// 씬의 EpisodeStagePresenter가 이 에셋을 직접 참조한다.
[CreateAssetMenu(menuName = "Slainte/Episode Stage Catalog", fileName = "EpisodeStageCatalog")]
public class EpisodeStageCatalog : ScriptableObject
{
    [Serializable]
    public class ImageEntry
    {
        public string key;
        public Sprite sprite;
    }

    [Serializable]
    public class PropEntry
    {
        public string key;
        [Tooltip("비워 두면 color로 채운 사각형을 표시합니다.")]
        public Sprite sprite;
        public Color color = Color.white;
        [Tooltip("앞 화면(FrontWorld) 아랫변 가운데 기준 위치.")]
        public Vector2 position;
        public Vector2 size = new(400f, 300f);
    }

    [SerializeField] private List<ImageEntry> overlays = new();
    [SerializeField] private List<ImageEntry> backgrounds = new();
    [SerializeField] private List<PropEntry> props = new();

    public Sprite FindOverlay(string key) => FindSprite(overlays, key);
    public Sprite FindBackground(string key) => FindSprite(backgrounds, key);
    public PropEntry FindProp(string key) => props.Find(p => p != null && Matches(p.key, key));

    private static Sprite FindSprite(List<ImageEntry> entries, string key) =>
        entries.Find(e => e != null && Matches(e.key, key))?.sprite;

    private static bool Matches(string left, string right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
