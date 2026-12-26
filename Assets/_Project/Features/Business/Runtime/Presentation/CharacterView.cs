using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

// 캐릭터 한 명의 스프라이트 표시·표정 재생·등장/퇴장 연출을 맡는다.
// 표정(깜빡임 포함)은 _expressionRoutine 하나가, 등장/퇴장은 _animRoutine 하나가 재생하고,
// 표정 재생은 등장이 끝난 뒤(_settled)에만 돌아 두 연출이 겹치지 않는다.
[RequireComponent(typeof(RectTransform))]
public class CharacterView : MonoBehaviour
{
    [Header("Appear (silhouette fades in, then color is revealed)")]
    [FormerlySerializedAs("fadeDuration")]
    [SerializeField] private float appearFadeDuration = 0.35f;
    [SerializeField] private float appearRevealDuration = 0.24f;
    [SerializeField] private float riseDistance = 50f;
    [SerializeField] private float popHeight    = 35f;
    [SerializeField] private float popDuration  = 0.12f;

    [Header("Disappear (silhouette covers color, then fades out)")]
    [SerializeField] private float disappearCoverDuration = 0.35f;
    [SerializeField] private float disappearFadeDuration  = 0.25f;
    [SerializeField] private float sinkDistance = 50f;

    [Header("Blink")]
    [SerializeField] private float blinkDuration    = 1f;
    [SerializeField] private float blinkIntervalMin = 5f;
    [SerializeField] private float blinkIntervalMax = 15f;

    private Image             _image;
    private CanvasGroup       _canvasGroup;
    private AspectRatioFitter _arf;
    private RectTransform     _visualRT;

    private Image             _overlayImage;
    private CanvasGroup       _overlayCanvasGroup;
    private AspectRatioFitter _overlayArf;
    private RectTransform     _overlayRT;
    private Vector2           _overlayBasePos;
    private bool              _overlayAttached;

    private Coroutine _animRoutine;
    private Coroutine _expressionRoutine;

    private CharacterExpression _expression;
    private bool _settled;

    // 등장/퇴장 연출의 현재 값. 등장 도중 퇴장해도 이 값에서 이어 가므로 화면이 튀지 않는다.
    private float _alpha;
    private float _reveal;
    private float _offsetY;

    void Awake()
    {
        Transform visualT = transform.Find("Visual");
        if (visualT == null)
        {
            Debug.LogError($"[CharacterView] Prefab '{name}' requires a child named 'Visual'.");
            return;
        }

        _image       = visualT.GetComponent<Image>();
        _canvasGroup = visualT.GetComponent<CanvasGroup>();
        _arf         = visualT.GetComponent<AspectRatioFitter>();
        _visualRT    = visualT.GetComponent<RectTransform>();

        Transform overlayT = transform.Find("VisualOverlay");
        if (overlayT != null)
        {
            _overlayImage       = overlayT.GetComponent<Image>();
            _overlayCanvasGroup = overlayT.GetComponent<CanvasGroup>();
            _overlayArf         = overlayT.GetComponent<AspectRatioFitter>();
            _overlayRT          = overlayT.GetComponent<RectTransform>();
        }
    }

    public void Setup(CharacterExpression expression)
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.CharacterView_Setup);
        _expression = expression;
        _settled    = false;
        ShowInitialFrame();
        ApplyPresentation(0f, 0f, 0f);
    }

    // 에피소드는 대사 줄마다 무대 상태를 다시 적용하므로, 같은 표정이 이어지면 재생을 그대로 둔다.
    // 여기서 매번 새로 틀면 대사를 넘길 때마다 애니메이션이 처음으로 돌아간다.
    public void SetExpression(CharacterExpression expression)
    {
        using var measurement = DialogueDiagnostics.Measure(DialogueDiagnostics.Stage.CharacterView_SwapSprite);
        if (string.Equals(_expression.Key, expression.Key, StringComparison.OrdinalIgnoreCase))
            return;

        StopExpression();
        _expression = expression;
        ShowInitialFrame();
        if (_settled)
            StartExpression(skipOnce: false);
    }

    public void AttachOverlayToFrontContainer(Transform frontContainer)
    {
        if (_overlayRT == null || frontContainer == null) return;
        _overlayRT.SetParent(frontContainer, worldPositionStays: true);
        _overlayBasePos  = _overlayRT.anchoredPosition;
        _overlayAttached = true;
    }

    // 테이블 위에 그려지는 오버레이는 슬롯 밖 공용 컨테이너에 있어 본체와 따로 순서를 맞춰야 한다.
    public void BringOverlayToFront()
    {
        if (_overlayAttached && _overlayRT != null)
            _overlayRT.SetAsLastSibling();
    }

    public void ApplySlotLayout(RectTransform slot)
    {
        var rootRT = GetComponent<RectTransform>();
        ApplyRootLayout(rootRT);
        rootRT.anchoredPosition = Vector2.zero;
        rootRT.localScale       = Vector3.one;

        if (_visualRT != null)
            ApplyVisualLayout(_visualRT);

        if (_overlayRT != null)
            ApplyVisualLayout(_overlayRT);
    }

    public void GetVisualWorldBoundsX(out float left, out float right)
    {
        left  = 0f;
        right = 0f;
        if (_visualRT == null) return;

        var corners = new Vector3[4];
        _visualRT.GetWorldCorners(corners);
        left  = corners[0].x;
        right = corners[0].x;
        for (int i = 1; i < 4; i++)
        {
            if (corners[i].x < left)  left  = corners[i].x;
            if (corners[i].x > right) right = corners[i].x;
        }
    }

    public bool TryGetVisualScreenRect(out Rect screenRect)
    {
        screenRect = default;
        if (_visualRT == null
            || !_visualRT.gameObject.activeInHierarchy
            || _image == null
            || !_image.enabled)
        {
            return false;
        }

        var corners = new Vector3[4];
        _visualRT.GetWorldCorners(corners);
        Canvas canvas = _visualRT.GetComponentInParent<Canvas>();
        Camera canvasCamera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null
            : canvas.worldCamera;

        Vector2 first = RectTransformUtility.WorldToScreenPoint(canvasCamera, corners[0]);
        float xMin = first.x;
        float xMax = first.x;
        float yMin = first.y;
        float yMax = first.y;
        for (int i = 1; i < corners.Length; i++)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(canvasCamera, corners[i]);
            xMin = Mathf.Min(xMin, point.x);
            xMax = Mathf.Max(xMax, point.x);
            yMin = Mathf.Min(yMin, point.y);
            yMax = Mathf.Max(yMax, point.y);
        }

        screenRect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        return screenRect.width > Mathf.Epsilon && screenRect.height > Mathf.Epsilon;
    }

    private void ApplyRootLayout(RectTransform rt)
    {
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot     = new Vector2(0.5f, 0f);
        rt.sizeDelta = Vector2.zero;
    }

    private void ApplyVisualLayout(RectTransform rt)
    {
        rt.anchorMin        = new Vector2(0.5f, 0f);
        rt.anchorMax        = new Vector2(0.5f, 1f);
        rt.pivot            = new Vector2(0.5f, 0f);
        rt.sizeDelta        = Vector2.zero;
        rt.anchoredPosition = Vector2.zero;
        rt.localScale       = Vector3.one;
    }

    public void PlayAppearAnimation(Action onComplete = null)
    {
        if (_animRoutine != null) StopCoroutine(_animRoutine);
        _animRoutine = StartCoroutine(AppearRoutine(onComplete));
    }

    public void PlayDisappearAnimation(Action onComplete = null)
    {
        _settled = false;
        StopExpression();
        if (_animRoutine != null) StopCoroutine(_animRoutine);
        _animRoutine = StartCoroutine(DisappearRoutine(onComplete));
    }

    // 비활성화되면 코루틴이 사라지므로 다시 켜질 때 이어 준다. 이미 지나간 단일 재생은 반복하지 않는다.
    void OnEnable()
    {
        if (_settled)
            StartExpression(skipOnce: true);
    }

    void OnDisable() => StopExpression();

    private void StartExpression(bool skipOnce)
    {
        StopExpression();
        if (isActiveAndEnabled)
            _expressionRoutine = StartCoroutine(ExpressionRoutine(skipOnce));
    }

    private void StopExpression()
    {
        if (_expressionRoutine == null) return;
        StopCoroutine(_expressionRoutine);
        _expressionRoutine = null;
    }

    // 표정의 프레임을 재생하고, 멈춘 표정이 되면 깜빡임으로 넘어간다. 반복 표정은 다음 표정으로
    // 바뀔 때까지 끝나지 않으므로 깜빡임이 섞이지 않는다.
    private IEnumerator ExpressionRoutine(bool skipOnce)
    {
        bool loop = _expression.PlayMode == ExpressionPlayMode.Loop;
        if (loop || (_expression.PlayMode == ExpressionPlayMode.Once && !skipOnce))
        {
            float wait = 0f;
            do
            {
                for (int i = 0; i < _expression.Frames.Count; i++)
                {
                    ExpressionFrame frame = _expression.Frames[i];
                    if (frame == null) continue;

                    ShowFrame(frame);
                    // 넘친 시간을 다음 프레임에서 빼 재생 속도를 유지하되, 렉 직후 여러 장이 몰아서
                    // 지나가지 않도록 한 장 분량까지만 빼고 최소 한 번은 화면에 보여 준다.
                    float duration = frame.SafeDuration;
                    wait = Mathf.Max(wait, -duration) + duration;
                    do
                    {
                        yield return null;
                        wait -= Time.deltaTime;
                    }
                    while (wait > 0f);
                }

                // 프레임이 모두 비어 있는 데이터 오류에서도 무한 루프로 멈추지 않게 한다.
                if (loop && wait == 0f) yield return null;
            }
            while (loop);
        }

        ShowSprites(_expression.Sprite, _expression.OverlaySprite);

        // 본체 없이 오버레이만 있는 캐릭터는 깜빡임 스프라이트로 본체가 나타나면 안 된다.
        if (_expression.BlinkSprite == null || _expression.Sprite == null) yield break;

        Sprite blinkOverlay = _expression.BlinkOverlaySprite != null
            ? _expression.BlinkOverlaySprite
            : _expression.OverlaySprite;
        while (true)
        {
            yield return new WaitForSeconds(UnityEngine.Random.Range(blinkIntervalMin, blinkIntervalMax));
            ShowSprites(_expression.BlinkSprite, blinkOverlay);
            yield return new WaitForSeconds(blinkDuration);
            ShowSprites(_expression.Sprite, _expression.OverlaySprite);
        }
    }

    private void ShowInitialFrame()
    {
        if (_expression.IsAnimated && _expression.Frames[0] != null)
            ShowFrame(_expression.Frames[0]);
        else
            ShowSprites(_expression.Sprite, _expression.OverlaySprite);
    }

    private void ShowFrame(ExpressionFrame frame) =>
        ShowSprites(
            frame.sprite != null ? frame.sprite : _expression.Sprite,
            frame.overlaySprite != null ? frame.overlaySprite : _expression.OverlaySprite);

    private void ShowSprites(Sprite sprite, Sprite overlaySprite)
    {
        ApplySprite(_image, _arf, sprite);
        ApplySprite(_overlayImage, _overlayArf, overlaySprite);
    }

    private static void ApplySprite(Image image, AspectRatioFitter fitter, Sprite sprite)
    {
        if (image == null) return;

        image.sprite  = sprite;
        image.enabled = sprite != null;
        if (fitter == null || sprite == null) return;

        fitter.aspectMode  = AspectRatioFitter.AspectMode.HeightControlsWidth;
        fitter.aspectRatio = sprite.rect.width / sprite.rect.height;
    }

    // 검은 실루엣이 떠오르며 완전히 나타난 뒤에야 색이 돌아온다. 튀어 오르는 동작은 색이 돌아오는 동안 함께 한다.
    private IEnumerator AppearRoutine(Action onComplete)
    {
        _settled = false;

        for (float t = 0f; t < appearFadeDuration; t += Time.deltaTime)
        {
            float p = t / appearFadeDuration;
            ApplyPresentation(p, 0f, Mathf.Lerp(-riseDistance, 0f, p));
            yield return null;
        }

        float revealPhase = Mathf.Max(appearRevealDuration, popDuration * 2f);
        for (float t = 0f; t < revealPhase; t += Time.deltaTime)
        {
            ApplyPresentation(1f, Progress(t, appearRevealDuration), popHeight * PopCurve(t));
            yield return null;
        }

        ApplyPresentation(1f, 1f, 0f);
        _animRoutine = null;
        _settled = true;
        StartExpression(skipOnce: false);
        onComplete?.Invoke();
    }

    // 내려가면서 검게 덮이고, 완전히 검어진 뒤에 실루엣째로 투명해진다. 하강은 두 구간에 걸쳐 이어진다.
    private IEnumerator DisappearRoutine(Action onComplete)
    {
        float startAlpha  = _alpha;
        float startReveal = _reveal;
        float startOffset = _offsetY;
        // 등장 도중에 떠나 아직 실루엣이면 덮을 색이 없으므로, 남은 색만큼만 덮는 시간을 쓴다.
        float coverDuration = disappearCoverDuration * startReveal;
        float total = coverDuration + disappearFadeDuration;

        for (float t = 0f; t < total; t += Time.deltaTime)
        {
            float cover = Progress(t, coverDuration);
            float fade  = Progress(t - coverDuration, disappearFadeDuration);
            ApplyPresentation(
                startAlpha * (1f - fade),
                startReveal * (1f - cover),
                startOffset - sinkDistance * (t / total));
            yield return null;
        }

        ApplyPresentation(0f, 0f, startOffset - sinkDistance);
        _animRoutine = null;
        onComplete?.Invoke();
    }

    private static float Progress(float elapsed, float duration) =>
        duration > 0f ? Mathf.Clamp01(elapsed / duration) : (elapsed >= 0f ? 1f : 0f);

    private float PopCurve(float elapsed) =>
        popDuration > 0f ? Mathf.Clamp01(1f - Mathf.Abs(elapsed / popDuration - 1f)) : 0f;

    // Image.color는 텍스처에 곱해지므로 검정이면 투명도는 유지된 채 실루엣이 된다. 별도 셰이더가 필요 없다.
    // reveal 0 = 검은 실루엣, 1 = 원래 색.
    private void ApplyPresentation(float alpha, float reveal, float offsetY)
    {
        _alpha   = alpha;
        _reveal  = reveal;
        _offsetY = offsetY;

        Color tint   = Color.Lerp(Color.black, Color.white, reveal);
        var   offset = new Vector2(0f, offsetY);

        if (_canvasGroup != null) _canvasGroup.alpha = alpha;
        if (_image != null) _image.color = tint;
        if (_visualRT != null) _visualRT.anchoredPosition = offset;

        if (_overlayCanvasGroup != null) _overlayCanvasGroup.alpha = alpha;
        if (_overlayImage != null) _overlayImage.color = tint;
        if (_overlayRT != null) _overlayRT.anchoredPosition = _overlayBasePos + offset;
    }

    void OnDestroy()
    {
        if (_overlayAttached && _overlayRT != null)
            Destroy(_overlayRT.gameObject);
    }
}
