using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// 현재 씬에 등장 중인 캐릭터 뷰들을 슬롯(Center/Left/Right...)에 배치·유지·정리하는 무대.
// ShowCharacters()는 기존에 이미 떠 있는 캐릭터는 스프라이트만 교체하고, 새로 등장한 캐릭터만
// 빈 슬롯에 스폰해 매번 전체를 다시 그리지 않는다. 이번 목록에 없는 캐릭터는 사라짐
// 애니메이션 후 파괴된다. 캐릭터끼리의 앞뒤는 CharacterSlotEntry.layer가 정한다(ApplyLayerOrder).
public class CharacterStage : MonoBehaviour
{
    [Header("Prefab")]
    [SerializeField] private CharacterView characterPrefab;

    [Header("Database")]
    [SerializeField] private CharacterDatabase characterDB;

    [Header("Slots (Center, Left, Right, Left2, Right2...)")]
    [SerializeField] private List<RectTransform> slots = new();

    [Header("Front Layer Container (above bar table)")]
    [SerializeField] private RectTransform frontContainer;

    private readonly Dictionary<string, CharacterView> _activeViews      = new();
    private readonly Dictionary<string, int>           _activeSlotIndices = new();
    private readonly Dictionary<string, int>           _activeLayers      = new();
    private readonly List<string>                      _spawnOrder        = new();

    // 슬롯별 레이어. 캐릭터가 떠난 슬롯도 값을 남겨, 사라지는 연출 도중 앞뒤가 튀지 않게 한다.
    private int[] _slotLayers = Array.Empty<int>();
    private bool  _layerOrderApplied;

    public void Clear()
    {
        foreach (var view in _activeViews.Values)
            if (view != null) Destroy(view.gameObject);

        ForgetActiveCharacters();
    }

    public bool TryGetDialogueIdentity(
        string characterKey,
        out string displayName,
        out Color nameColor)
    {
        CharacterData data = characterDB != null
            ? characterDB.FindByKey(characterKey)
            : null;
        if (data == null)
        {
            displayName = characterKey;
            nameColor = Color.white;
            return false;
        }

        displayName = string.IsNullOrWhiteSpace(data.displayName)
            ? characterKey
            : data.displayName;
        nameColor = data.nameColor;
        return true;
    }

    public void ShowCharacters(IReadOnlyList<CharacterSlotEntry> entries, Action onAllShown = null)
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.CharacterStage_ShowCharacters);
        if (entries == null || entries.Count == 0)
        {
            ClearWithAnimation(onAllShown);
            return;
        }

        var newKeySet = new HashSet<string>();
        for (int i = 0; i < entries.Count; i++)
            if (entries[i] != null && !string.IsNullOrWhiteSpace(entries[i].characterKey))
                newKeySet.Add(entries[i].characterKey);

        // 이번에도 계속 등장하는 캐릭터가 차지한 슬롯은 빈 슬롯 큐에서 미리 제외해,
        // 새로 등장하는 캐릭터가 그 자리에 겹쳐 배치되지 않게 한다.
        var occupiedSlots = new HashSet<int>();
        foreach (var kvp in _activeSlotIndices)
            if (newKeySet.Contains(kvp.Key))
                occupiedSlots.Add(kvp.Value);

        var toRemove = new List<string>();
        foreach (var key in _activeViews.Keys)
            if (!newKeySet.Contains(key)) toRemove.Add(key);

        foreach (var key in toRemove)
        {
            var view = _activeViews[key];
            _activeViews.Remove(key);
            _activeSlotIndices.Remove(key);
            _activeLayers.Remove(key);
            _spawnOrder.Remove(key);
            if (view != null)
            {
                var captured = view;
                captured.PlayDisappearAnimation(() => Destroy(captured.gameObject));
            }
        }

        var freeSlots = new Queue<int>();
        for (int i = 0; i < slots.Count; i++)
            if (!occupiedSlots.Contains(i))
                freeSlots.Enqueue(i);

        int pending = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            CharacterSlotEntry entry = entries[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.characterKey)) continue;

            CharacterData data = characterDB != null ? characterDB.FindByKey(entry.characterKey) : null;
            if (data == null)
            {
                Debug.LogWarning($"[CharacterStage] Key not found in DB: {entry.characterKey}");
                continue;
            }

            Sprite sprite             = data.GetSprite(entry.expressionKey);
            Sprite overlaySprite      = data.GetOverlaySprite(entry.expressionKey);
            Sprite blinkSprite        = data.GetBlinkSprite(entry.expressionKey);
            Sprite blinkOverlaySprite = data.GetBlinkOverlaySprite(entry.expressionKey);

            if (_activeViews.TryGetValue(entry.characterKey, out CharacterView existing))
            {
                existing.SwapSprite(sprite, overlaySprite, blinkSprite, blinkOverlaySprite);
                _activeLayers[entry.characterKey] = entry.layer;
            }
            else
            {
                int slotIndex;
                if (entry.slotIndex >= 0 && entry.slotIndex < slots.Count)
                {
                    slotIndex = entry.slotIndex;
                    freeSlots = RemoveFromQueue(freeSlots, slotIndex);
                }
                else
                {
                    if (freeSlots.Count == 0)
                    {
                        Debug.LogWarning($"[CharacterStage] No free slot for: {entry.characterKey}");
                        continue;
                    }
                    slotIndex = freeSlots.Dequeue();
                }

                CharacterView view = Instantiate(characterPrefab, slots[slotIndex]);
                _activeViews[entry.characterKey]       = view;
                _activeSlotIndices[entry.characterKey] = slotIndex;
                _activeLayers[entry.characterKey]      = entry.layer;
                _spawnOrder.Add(entry.characterKey);

                view.ApplySlotLayout(slots[slotIndex]);
                view.Setup(sprite, overlaySprite, blinkSprite, blinkOverlaySprite);
                view.AttachOverlayToFrontContainer(frontContainer);

                pending++;
                view.PlayAppearAnimation(() =>
                {
                    pending--;
                    if (pending <= 0)
                        onAllShown?.Invoke();
                });
            }
        }

        ApplyLayerOrder();

        if (pending == 0)
            onAllShown?.Invoke();
    }

    // UI는 형제 순서로 앞뒤가 정해지므로, 본체는 슬롯끼리(같은 슬롯이면 뷰끼리), 오버레이는 공용 컨테이너
    // 안에서 layer가 작은 것부터 다시 줄 세운다. OrderBy는 안정 정렬이라 layer가 같으면 원래 순서
    // (슬롯 목록·등장 순서)가 유지된다. 레이어를 한 번도 쓰지 않은 무대는 씬에 배치된 순서를 건드리지 않는다.
    private void ApplyLayerOrder()
    {
        if (!_layerOrderApplied && _activeLayers.Values.All(layer => layer == 0))
            return;

        _layerOrderApplied = true;
        if (_slotLayers.Length != slots.Count)
            Array.Resize(ref _slotLayers, slots.Count);

        List<string> ordered = _spawnOrder.OrderBy(key => _activeLayers[key]).ToList();
        // 작은 layer부터 덮어쓰므로, 한 슬롯에 여럿이면 가장 앞 캐릭터의 layer가 슬롯에 남는다.
        foreach (string key in ordered)
            _slotLayers[_activeSlotIndices[key]] = _activeLayers[key];

        foreach (int index in Enumerable.Range(0, slots.Count).OrderBy(i => _slotLayers[i]))
            if (slots[index] != null)
                slots[index].SetAsLastSibling();

        foreach (string key in ordered)
        {
            CharacterView view = _activeViews[key];
            if (view == null) continue;
            view.transform.SetAsLastSibling();
            view.BringOverlayToFront();
        }
    }

    private void ForgetActiveCharacters()
    {
        _activeViews.Clear();
        _activeSlotIndices.Clear();
        _activeLayers.Clear();
        _spawnOrder.Clear();
        Array.Clear(_slotLayers, 0, _slotLayers.Length);
    }

    public void SwapExpression(string characterKey, string expressionKey)
    {
        if (!_activeViews.TryGetValue(characterKey, out CharacterView view)) return;

        CharacterData data = characterDB != null ? characterDB.FindByKey(characterKey) : null;
        if (data == null) return;

        view.SwapSprite(
            data.GetSprite(expressionKey),
            data.GetOverlaySprite(expressionKey),
            data.GetBlinkSprite(expressionKey),
            data.GetBlinkOverlaySprite(expressionKey));
    }

    public int SlotCount => slots.Count;

    public bool TryGetSlotIndex(string characterKey, out int slotIndex)
    {
        slotIndex = -1;
        return !string.IsNullOrWhiteSpace(characterKey)
            && _activeViews.ContainsKey(characterKey)
            && _activeSlotIndices.TryGetValue(characterKey, out slotIndex);
    }

    // 키 없이 이름만 있는 대사(기존 손님 대사 에셋)용. 무대에 있는 캐릭터 중 표시 이름이 같은 쪽을 찾는다.
    public bool TryGetSlotIndexByDisplayName(string displayName, out int slotIndex)
    {
        slotIndex = -1;
        if (string.IsNullOrWhiteSpace(displayName) || characterDB == null)
            return false;

        foreach (var pair in _activeSlotIndices)
        {
            CharacterData data = characterDB.FindByKey(pair.Key);
            if (data != null && string.Equals(data.displayName, displayName, StringComparison.Ordinal))
            {
                slotIndex = pair.Value;
                return true;
            }
        }
        return false;
    }

    // 슬롯 사각형 중심의 X를 지정한 공간(카메라 리그의 FrontWorld 등)의 로컬 좌표로 돌려준다.
    // 같은 리그 아래에 있으면 리그의 확대·이동과 무관한 값이라 한 번 계산해 캐시해 둘 수 있다.
    public bool TryGetSlotCenterX(int slotIndex, Transform space, out float localX)
    {
        localX = 0f;
        if (space == null || slotIndex < 0 || slotIndex >= slots.Count || slots[slotIndex] == null)
            return false;

        RectTransform slot = slots[slotIndex];
        Vector3 world = slot.TransformPoint(slot.rect.center);
        localX = space.InverseTransformPoint(world).x;
        return true;
    }

    public bool TryGetActiveGroupScreenRect(out Rect screenRect)
    {
        screenRect = default;
        bool hasBounds = false;

        foreach (CharacterView view in _activeViews.Values)
        {
            if (view == null || !view.TryGetVisualScreenRect(out Rect viewRect))
                continue;

            if (!hasBounds)
            {
                screenRect = viewRect;
                hasBounds = true;
                continue;
            }

            screenRect = Rect.MinMaxRect(
                Mathf.Min(screenRect.xMin, viewRect.xMin),
                Mathf.Min(screenRect.yMin, viewRect.yMin),
                Mathf.Max(screenRect.xMax, viewRect.xMax),
                Mathf.Max(screenRect.yMax, viewRect.yMax));
        }

        return hasBounds;
    }

    private static Queue<int> RemoveFromQueue(Queue<int> queue, int value)
    {
        var result = new Queue<int>(queue.Count);
        foreach (int item in queue)
            if (item != value) result.Enqueue(item);
        return result;
    }

    private void ClearWithAnimation(Action onComplete)
    {
        if (_activeViews.Count == 0)
        {
            onComplete?.Invoke();
            return;
        }

        int pending = _activeViews.Count;

        foreach (var pair in _activeViews)
        {
            CharacterView view = pair.Value;
            if (view != null)
            {
                view.PlayDisappearAnimation(() =>
                {
                    Destroy(view.gameObject);
                    pending--;
                    if (pending <= 0)
                    {
                        ForgetActiveCharacters();
                        onComplete?.Invoke();
                    }
                });
            }
            else
            {
                pending--;
                if (pending <= 0)
                {
                    ForgetActiveCharacters();
                    onComplete?.Invoke();
                }
            }
        }
    }
}
