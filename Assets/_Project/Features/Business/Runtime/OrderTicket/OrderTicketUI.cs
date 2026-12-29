using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class OrderTicketUI : MonoBehaviour
{
    private enum TicketState { Closed, Open }

    [Header("그림")]
    [SerializeField] private Sprite spriteOpen;
    [SerializeField] private Sprite spriteClosed;

    [Header("스크롤")]
    [SerializeField] private ScrollRect    scrollRect;
    [SerializeField] private RectTransform contentRect;

    [Header("주문자")]
    [SerializeField] private TMP_Text customerNameText;

    [Header("숨길 상세 항목 영역")]
    [SerializeField] private Transform itemsContainer;
    [SerializeField] private ItemRowUI itemRowPrefab;

    [Header("주문 대사")]
    [SerializeField] private TMP_Text memoText;

    [Header("모니터 표정")]
    [SerializeField] private Image moodFaceImage;
    [Tooltip("Best to worst: order-face-1 .. order-face-4.")]
    [SerializeField] private Sprite[] moodFaceSprites = new Sprite[4];
    [Tooltip("Lower bound (inclusive) of each face except the last, best first. Default 75/50/25.")]
    [SerializeField] private float[] moodFaceThresholds = { 75f, 50f, 25f };
    [Tooltip("Shown until a real value source exists. 37.5 picks the neutral face.")]
    [SerializeField, Range(0f, 100f)] private float defaultMoodPercent = 37.5f;

    [Header("참조")]
    [SerializeField] private RectTransform ticketRect;
    [SerializeField] private CanvasGroup   canvasGroup;
    [SerializeField] private Image         panelImage;

    [Header("이동 연출")]
    [SerializeField] private float hideOffsetY   = 250f;
    [SerializeField] private float slideDuration = 0.25f;

    private Vector2 _visiblePos;
    private Vector2 HiddenPos => _visiblePos + new Vector2(0f, hideOffsetY);

    private TicketState _state = TicketState.Closed;
    private bool         _locked;
    private Coroutine    _slideCo;

    void Awake()
    {
        if (!ticketRect)  ticketRect  = (RectTransform)transform;
        if (!canvasGroup) canvasGroup = GetComponent<CanvasGroup>();

        _visiblePos = ticketRect.anchoredPosition;
        SetMoodPercent(defaultMoodPercent);
        ClearContent();
        ApplyClosedState();
    }

    public void Show(OrderTicketData data)
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.OrderTicketUI_Show);
        Show(data, data != null ? data.memo : string.Empty);
    }

    public void Show(OrderTicketData data, string memo)
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.OrderTicketUI_Show);
        if (data == null)
        {
            ClearContent();
            return;
        }

        if (customerNameText) customerNameText.text = data.customerName;
        if (memoText)         memoText.text         = memo ?? "";

        HideStructuredOrderDetails();
        ResetScrollToTop();

        BeginOpen();
    }

    // 주문자 기분(0~100%)을 표정으로 보여 준다. 아직 값을 주는 쪽이 없어 기본값(보통)으로만 호출된다.
    // 경계 이상이면 그 표정: 기본 경계 75/50/25 → 최상 100~75, 좋음 74~50, 보통 49~25, 나쁨 24~0.
    public void SetMoodPercent(float percent)
    {
        if (!moodFaceImage || moodFaceSprites == null || moodFaceSprites.Length == 0) return;

        int index = moodFaceSprites.Length - 1;
        int thresholdCount = moodFaceThresholds != null ? moodFaceThresholds.Length : 0;
        for (int i = 0; i < thresholdCount && i < moodFaceSprites.Length - 1; i++)
        {
            if (percent >= moodFaceThresholds[i])
            {
                index = i;
                break;
            }
        }

        Sprite face = moodFaceSprites[index];
        moodFaceImage.sprite = face;
        moodFaceImage.enabled = face != null;
    }

    public void ClearContent()
    {
        if (customerNameText) customerNameText.text = string.Empty;
        if (memoText) memoText.text = string.Empty;
        HideStructuredOrderDetails();
        ResetScrollToTop();
    }

    // 주문서는 플레이어가 직접 여닫지 않는다. 열고 닫는 시점은 OrderTicketManager·GameModeManager가 정한다.
    public void Open()
    {
        if (_state == TicketState.Closed) BeginOpen();
    }

    public void HideAnimated() => BeginClose();

    // 에피소드가 주문서 표시를 막는 동안 켠다. 제조 진입 같은 자동 열림도 함께 막힌다.
    public void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked && _state == TicketState.Open)
            BeginClose();
    }

    // EpisodeMode 진입 시 열려 있으면 닫는다. 다른 모드로 돌아올 때 다시 여는 건 OrderTicketManager 몫이다.
    public void SetInteractable(bool on)
    {
        if (!on && _state == TicketState.Open)
            BeginClose();
    }

    // Open: fade/raycast in immediately, swap sprite, then slide in
    private void BeginOpen()
    {
        if (_locked) return;
        _state = TicketState.Open;
        if (canvasGroup) canvasGroup.alpha = 1f;
        SetCanvasInteractable(true);
        ApplySprite(spriteOpen);
        Slide(_visiblePos, null);
    }

    // Close: slide out, then fade/raycast off
    private void BeginClose()
    {
        Slide(HiddenPos, () =>
        {
            _state = TicketState.Closed;
            ApplyClosedState();
        });
    }

    private void ApplyClosedState()
    {
        ticketRect.anchoredPosition = HiddenPos;
        if (canvasGroup) canvasGroup.alpha = 0f;
        SetCanvasInteractable(false);
        ApplySprite(spriteClosed);
    }

    private void SetCanvasInteractable(bool on)
    {
        if (!canvasGroup) return;
        canvasGroup.interactable   = on;
        canvasGroup.blocksRaycasts = on;
    }

    private void ApplySprite(Sprite s)
    {
        if (panelImage != null && s != null) panelImage.sprite = s;
    }

    private void ClearItems()
    {
        if (!itemsContainer) return;
        for (int i = itemsContainer.childCount - 1; i >= 0; i--)
            Destroy(itemsContainer.GetChild(i).gameObject);
    }

    private void HideStructuredOrderDetails()
    {
        if (!itemsContainer)
            return;

        ClearItems();
        itemsContainer.gameObject.SetActive(false);

        Transform header = itemsContainer.parent != null
            ? itemsContainer.parent.Find("ItemsHeader")
            : null;
        if (header != null)
            header.gameObject.SetActive(false);
    }

    private void ResetScrollToTop()
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.OrderTicketUI_ResetScrollToTop);
        if (!scrollRect)
            return;

        scrollRect.StopMovement();
        Canvas.ForceUpdateCanvases();
        if (contentRect)
            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
        scrollRect.verticalNormalizedPosition = 1f;
    }

    private void Slide(Vector2 target, Action onComplete)
    {
        StopSlide();
        _slideCo = StartCoroutine(SlideRoutine(target, onComplete));
    }

    private void StopSlide()
    {
        if (_slideCo == null) return;
        StopCoroutine(_slideCo);
        _slideCo = null;
    }

    private IEnumerator SlideRoutine(Vector2 target, Action onComplete)
    {
        Vector2 start = ticketRect.anchoredPosition;
        float   t     = 0f;

        while (t < 1f)
        {
            t += Time.unscaledDeltaTime / Mathf.Max(0.0001f, slideDuration);
            float ease = 1f - Mathf.Pow(1f - Mathf.Clamp01(t), 3f);
            ticketRect.anchoredPosition = Vector2.LerpUnclamped(start, target, ease);
            yield return null;
        }

        ticketRect.anchoredPosition = target;
        _slideCo = null;
        onComplete?.Invoke();
    }
}
