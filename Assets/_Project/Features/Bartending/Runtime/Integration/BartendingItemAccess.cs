using System;
using System.Collections.Generic;

namespace Slainte.Bartending
{
    // 지금 꺼낼 수 있는 술·잔·도구를 제한하는 목록. 비어 있으면 제한이 없다.
    // 술 선택 공간과 도구 공간이 같은 목록을 보므로, ID 종류(재고 ID·캐비닛 ID)를 구분하지 않고 함께 담는다.
    public sealed class BartendingItemAccess
    {
        // 물·얼음 디스펜서는 재고도 캐비닛 항목도 아니라서 목록에 쓸 ID를 여기서 정한다.
        public const string DispenserId = "dispenser";

        private readonly HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsRestricted => allowed.Count > 0;
        public event Action Changed;

        public bool IsAllowed(string id) => !IsRestricted || (!string.IsNullOrEmpty(id) && allowed.Contains(id));

        public void SetAllowed(IEnumerable<string> ids)
        {
            allowed.Clear();
            if (ids != null) allowed.UnionWith(ids);
            Changed?.Invoke();
        }

        public void Clear()
        {
            if (IsRestricted) SetAllowed(null);
        }
    }
}
