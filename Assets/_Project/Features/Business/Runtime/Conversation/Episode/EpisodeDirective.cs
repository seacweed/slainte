using System;
using System.Collections.Generic;
using System.Globalization;

// 노드에 붙는 연출·진행 명령. CSV #NODE_DIRECTIONS의 command 열과 이름이 같다(값의 뜻은 각 항목 주석).
// 기존 .asset에 정수로 저장되므로 항목은 끝에만 추가하고 순서를 바꾸지 않는다.
public enum EpisodeDirectiveType
{
    None,
    Blackout,      // 값 없음. 어두워짐 → 검정 유지 → 밝아짐. 노드의 대사는 표시하지 않고 자동으로 다음 노드로 간다
    OverlayImage,  // EpisodeStageCatalog 이미지 키. 이 노드 동안만 표시
    Background,    // EpisodeStageCatalog 배경 키. 비우면 원래 배경
    AllowItems,    // 사용할 수 있는 술·잔·도구 ID 목록(| 구분, 물·얼음은 dispenser). 비우면 제한 해제
    LockGuides,    // 레시피북·주문서 잠금. FALSE면 해제, 비우면 잠금
    ShowProp,      // EpisodeStageCatalog 소품 키. 비우면 숨김
    WaitPlace,     // 아이템 ID. 그 술·잔·도구를 테이블에 놓을 때까지 대기
    WaitPour,      // ml. 잔 하나에 그만큼 따를 때까지 대기
    WaitServe,     // 값 없음. 내용물이 있는 잔을 서빙할 때까지 대기
    WaitClick      // 소품 키. 화면에 나온 소품을 클릭할 때까지 대기
}

[Serializable]
public class EpisodeDirective
{
    public EpisodeDirectiveType type;
    public string value;

    public EpisodeDirective Clone() => new() { type = type, value = value };
}

// 명령 목록의 해석 규칙. 런타임·CSV 코덱·그래프 컴파일러·인스펙터가 같은 기준을 쓰도록 한 곳에 둔다.
public static class EpisodeDirectiveRules
{
    private static readonly char[] ListSeparators = { '|', ',' };

    // 제조대를 열어야 확인할 수 있는 진행 조건.
    public static bool IsPracticeWait(EpisodeDirectiveType type) =>
        type is EpisodeDirectiveType.WaitPlace or EpisodeDirectiveType.WaitPour or EpisodeDirectiveType.WaitServe;

    public static bool IsWait(EpisodeDirectiveType type) =>
        IsPracticeWait(type) || type == EpisodeDirectiveType.WaitClick;

    public static EpisodeDirective Find(IReadOnlyList<EpisodeDirective> directives, EpisodeDirectiveType type)
    {
        for (int i = 0; directives != null && i < directives.Count; i++)
            if (directives[i] != null && directives[i].type == type)
                return directives[i];
        return null;
    }

    // 한 노드의 진행 조건은 하나다. 여러 개면 처음 것만 쓰고 CollectProblems가 알려 준다.
    public static EpisodeDirective FindWait(IReadOnlyList<EpisodeDirective> directives)
    {
        for (int i = 0; directives != null && i < directives.Count; i++)
            if (directives[i] != null && IsWait(directives[i].type))
                return directives[i];
        return null;
    }

    public static List<string> SplitList(string value)
    {
        List<string> result = new();
        if (string.IsNullOrWhiteSpace(value))
            return result;
        foreach (string item in value.Split(ListSeparators))
            if (!string.IsNullOrWhiteSpace(item))
                result.Add(item.Trim());
        return result;
    }

    public static bool TryParseAmount(string value, out float amount) =>
        float.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out amount) && amount > 0f;

    public static bool ParseSwitch(string value) =>
        !string.Equals(value?.Trim(), "FALSE", StringComparison.OrdinalIgnoreCase);

    // 실행은 되지만 의도와 다르게 동작할 조합을 사람이 읽을 문장으로 모은다.
    public static void CollectProblems(
        IReadOnlyList<EpisodeDirective> directives,
        bool hasChoices,
        bool requiresCrafting,
        List<string> problems)
    {
        if (directives == null || directives.Count == 0)
            return;

        int waits = 0;
        for (int i = 0; i < directives.Count; i++)
        {
            EpisodeDirective directive = directives[i];
            if (directive == null)
                continue;
            if (IsWait(directive.type))
                waits++;

            bool missingValue = string.IsNullOrWhiteSpace(directive.value);
            if (directive.type is EpisodeDirectiveType.OverlayImage or EpisodeDirectiveType.WaitPlace
                    or EpisodeDirectiveType.WaitClick && missingValue)
                problems.Add($"{directive.type}에 값이 없습니다.");
            if (directive.type == EpisodeDirectiveType.WaitPour && !TryParseAmount(directive.value, out _))
                problems.Add("WaitPour의 값은 0보다 큰 ml여야 합니다.");
        }

        if (waits > 1)
            problems.Add("진행 조건(Wait~)이 여러 개라 첫 번째만 사용합니다.");
        if (waits > 0 && (hasChoices || requiresCrafting))
            problems.Add("선택지·제조 노드에서는 진행 조건(Wait~)을 사용하지 않습니다.");
        if (Find(directives, EpisodeDirectiveType.Blackout) != null && (waits > 0 || hasChoices || requiresCrafting))
            problems.Add("Blackout 노드는 자동으로 넘어가므로 같은 노드의 선택지·제조·진행 조건은 실행되지 않습니다.");
    }
}
