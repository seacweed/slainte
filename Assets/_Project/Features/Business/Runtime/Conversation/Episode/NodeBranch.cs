using System;

// 노드의 조건 분기 하나. 노드의 branches 목록을 위에서부터 판정해 처음 만족하는 분기로 가고,
// 하나도 맞지 않으면 노드의 nextNodeId로 간다 — 목록 순서(= CSV 줄 순서 = 그래프 포트 순서)가 우선순위다.
[Serializable]
public class NodeBranch : FlowCondition
{
    public string nextNodeId;
}
