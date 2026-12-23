using System;
using System.Collections.Generic;

// 노드 분기·선택지 표시 조건의 종류. CSV의 conditionType 값이며 #TRIGGER와 같은 이름을 쓴다.
// 에셋에 정수로 저장되므로 새 종류는 반드시 맨 뒤에 추가한다.
public enum NodeBranchConditionType
{
    RequiredFlag,        // flags가 모두 켜져 있으면
    BlockedFlag,         // flags가 모두 꺼져 있으면
    RequiredVar,         // 변수 비교(varCondition)
    PrerequisiteEpisode, // episodeId 에피소드를 완료했으면
    AnyFlag              // flags 중 하나라도 켜져 있으면
}

// 에피소드 흐름 안에서 쓰는 조건 하나. 노드 분기(NodeBranch)와 선택지 표시 조건(EpisodeChoice)이 같은 판정을
// 공유해, 조건 종류를 추가할 때 이 클래스 한 곳만 고치면 양쪽에 함께 적용된다.
[Serializable]
public class FlowCondition
{
    public NodeBranchConditionType conditionType;
    public List<string> flags = new();
    public VarCondition varCondition = new();
    public string episodeId;

    // 값이 비어 있으면 "조건 없음". 빈 조건을 어떻게 다룰지는 쓰는 쪽이 정한다(분기는 무시, 선택지는 항상 표시).
    public bool IsEmpty => conditionType switch
    {
        NodeBranchConditionType.RequiredVar =>
            varCondition == null || string.IsNullOrWhiteSpace(varCondition.varName),
        NodeBranchConditionType.PrerequisiteEpisode => string.IsNullOrWhiteSpace(episodeId),
        _ => flags == null || flags.Count == 0
    };

    public bool IsSatisfied(GameProgress progress)
    {
        // 빈 조건이 참이 되면 뒤 분기를 모두 가리므로 거짓으로 본다.
        if (progress == null || IsEmpty)
            return false;

        switch (conditionType)
        {
            case NodeBranchConditionType.RequiredFlag:
                return !ContainsFlagInState(progress, false);
            case NodeBranchConditionType.BlockedFlag:
                return !ContainsFlagInState(progress, true);
            case NodeBranchConditionType.AnyFlag:
                return ContainsFlagInState(progress, true);
            case NodeBranchConditionType.RequiredVar:
                return varCondition.Evaluate(progress.GetAffinity(varCondition.varName));
            case NodeBranchConditionType.PrerequisiteEpisode:
                return progress.IsEpisodeCompleted(episodeId);
            default:
                return false;
        }
    }

    private bool ContainsFlagInState(GameProgress progress, bool isSet)
    {
        for (int i = 0; i < flags.Count; i++)
            if (progress.HasFlag(flags[i]) == isSet)
                return true;
        return false;
    }
}
