using System;
using UnityEngine;

[Serializable]
public class DialogueLine
{
    [Tooltip("CharacterData key of the speaker. Optional: when empty, the speaker is matched by display name.")]
    public string speakerKey;
    public string speakerName;
    [TextArea(2, 6)]
    public string text;
    public Color nameColor = Color.white;
    // 조작 안내 문구. 병·잔을 가리지 않게 화면 위쪽에 띄우고 클릭을 통과시킨다(에피소드 러너가 실행 중에만 지정).
    [NonSerialized] public bool isHint;
}
