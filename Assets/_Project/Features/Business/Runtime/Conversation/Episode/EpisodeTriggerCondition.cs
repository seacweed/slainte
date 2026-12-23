using System;
using System.Collections.Generic;

// flags 중 하나라도 켜져 있으면 만족하는 묶음(OR). Unity가 중첩 리스트를 직렬화하지 못해 클래스로 감싼다.
[Serializable]
public class AnyFlagGroup
{
    public List<string> flags = new();
}

[Serializable]
public class EpisodeTriggerCondition
{
    public int minDay = 0;
    public int minMoney = 0;

    public List<string>       requiredFlags          = new();
    public List<string>       blockedFlags           = new();
    public List<AnyFlagGroup> anyFlagGroups          = new(); // 묶음끼리는 AND
    public List<string>       prerequisiteEpisodeIds = new();
    public List<VarCondition> requiredVars           = new();
    public List<CustomerAppearanceCondition> requiredCustomerAppearances = new();
}