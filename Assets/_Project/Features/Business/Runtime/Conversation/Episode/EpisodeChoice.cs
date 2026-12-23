using System;
using System.Collections.Generic;

[Serializable]
public class EpisodeChoice
{
    public string buttonText;
    public string nextNodeId;

    public List<string>    setFlags   = new();
    public List<string>    clearFlags = new();
    public List<VarChange> varChanges = new();

    // 비어 있으면 항상 표시, 값이 있으면 만족할 때만 나타나는 추가 선택지다.
    public FlowCondition condition = new();

    public bool IsConditional => condition != null && !condition.IsEmpty;

    public bool IsAvailable(GameProgress progress) => !IsConditional || condition.IsSatisfied(progress);
}