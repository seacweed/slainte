// 에피소드 등장 조건, 손님 등장 조건, 주문 후보 조건 등 GameProgress 기반 등장/발동 조건을
// 판정하는 단일 공용 로직(DayScheduleResolver, BusinessSequencePlanner 등에서 재사용).
// 조건은 minDay → minMoney → requiredFlags → blockedFlags → anyFlagGroups → prerequisiteEpisodeIds →
// requiredVars → requiredCustomerAppearances 순서로 검사하며 모두 AND로 결합, 하나라도 어긋나면 즉시 false.
// OR는 anyFlagGroups의 묶음 안에서만 성립한다(묶음끼리는 다른 조건과 똑같이 AND).
public static class ProgressConditionEvaluator
{
    public static bool IsMet(
        EpisodeTriggerCondition condition,
        GameProgress progress,
        int maxDay = 0)
    {
        if (progress == null)
            return false;

        if (maxDay > 0 && progress.CurrentDay > maxDay)
            return false;

        // condition 자체가 없으면(설정 안 함) 무조건 통과 — "항상 등장 가능" 대상에 쓰인다.
        if (condition == null)
            return true;

        if (progress.CurrentDay < condition.minDay)
            return false;

        if (progress.CurrentMoney < condition.minMoney)
            return false;

        if (condition.requiredFlags != null)
        {
            for (int i = 0; i < condition.requiredFlags.Count; i++)
            {
                string flag = condition.requiredFlags[i];
                if (!string.IsNullOrWhiteSpace(flag) && !progress.HasFlag(flag))
                    return false;
            }
        }

        if (condition.blockedFlags != null)
        {
            for (int i = 0; i < condition.blockedFlags.Count; i++)
            {
                string flag = condition.blockedFlags[i];
                if (!string.IsNullOrWhiteSpace(flag) && progress.HasFlag(flag))
                    return false;
            }
        }

        if (condition.anyFlagGroups != null)
        {
            for (int i = 0; i < condition.anyFlagGroups.Count; i++)
            {
                if (!IsAnyFlagSet(condition.anyFlagGroups[i], progress))
                    return false;
            }
        }

        if (condition.prerequisiteEpisodeIds != null)
        {
            for (int i = 0; i < condition.prerequisiteEpisodeIds.Count; i++)
            {
                string episodeId = condition.prerequisiteEpisodeIds[i];
                if (!string.IsNullOrWhiteSpace(episodeId)
                    && !progress.IsEpisodeCompleted(episodeId))
                    return false;
            }
        }

        if (condition.requiredVars != null)
        {
            for (int i = 0; i < condition.requiredVars.Count; i++)
            {
                VarCondition variable = condition.requiredVars[i];
                if (variable != null
                    && !variable.Evaluate(progress.GetAffinity(variable.varName)))
                    return false;
            }
        }

        if (condition.requiredCustomerAppearances != null)
        {
            for (int i = 0; i < condition.requiredCustomerAppearances.Count; i++)
            {
                CustomerAppearanceCondition appearance = condition.requiredCustomerAppearances[i];
                if (appearance != null
                    && progress.GetCustomerAppearance(appearance.characterId) < appearance.count)
                    return false;
            }
        }

        return true;
    }

    // 플래그가 하나도 적히지 않은 묶음은 다른 빈 조건들과 마찬가지로 없는 것으로 보고 통과시킨다.
    private static bool IsAnyFlagSet(AnyFlagGroup group, GameProgress progress)
    {
        if (group?.flags == null)
            return true;

        bool hasFlag = false;
        for (int i = 0; i < group.flags.Count; i++)
        {
            string flag = group.flags[i];
            if (string.IsNullOrWhiteSpace(flag))
                continue;
            if (progress.HasFlag(flag))
                return true;
            hasFlag = true;
        }
        return !hasFlag;
    }
}
