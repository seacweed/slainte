using System.Collections;
using UnityEngine;
using UnityEngine.UI;

// 에피소드 연출의 화면 표시만 맡는다: 암전, 안내 그림 오버레이, 배경 교체, 소품.
// 언제 무엇을 보일지는 EpisodeDirector가 정한다. 오버레이는 레이캐스트를 받지 않아 아래의 병·잔 조작을 막지 않는다.
public class EpisodeStagePresenter : MonoBehaviour
{
    [SerializeField] private EpisodeStageCatalog catalog;

    [Header("Blackout")]
    [SerializeField] private CanvasGroup blackout;
    [SerializeField, Min(0f)] private float fadeToBlackSeconds = 1f;
    [SerializeField, Min(0f)] private float holdBlackSeconds = 2f;
    [SerializeField, Min(0f)] private float fadeFromBlackSeconds = 1f;

    [Header("Image Overlay")]
    [SerializeField] private CanvasGroup overlayGroup;
    [SerializeField] private Image overlayImage;
    [SerializeField, Min(0f)] private float overlayFadeSeconds = 0.2f;

    [Header("World")]
    [SerializeField] private Image background;
    [SerializeField] private EpisodePropView prop;

    private Coroutine _blackoutRoutine;
    private bool _blackoutFading;
    private Coroutine _overlayRoutine;
    private Sprite _defaultBackground;
    private bool _backgroundChanged;

    public float HoldBlackSeconds => holdBlackSeconds;
    public bool IsBlackoutFading => _blackoutFading;
    public EpisodePropView Prop => prop;

    private void Awake()
    {
        SetGroup(blackout, 0f);
        SetGroup(overlayGroup, 0f);
    }

    public void FadeToBlack() => FadeBlackout(1f, fadeToBlackSeconds);

    // 에피소드가 검은 화면에서 끝나거나 중단돼도 화면이 돌아오도록, 러너의 코루틴과 무관하게 여기서 끝까지 진행한다.
    public void FadeFromBlack()
    {
        if (blackout != null && blackout.alpha > 0f)
            FadeBlackout(0f, fadeFromBlackSeconds);
    }

    public void ShowOverlay(string key)
    {
        Sprite sprite = catalog != null ? catalog.FindOverlay(key) : null;
        if (sprite == null)
        {
            Debug.LogWarning($"[EpisodeStage] 오버레이 이미지를 찾지 못했습니다: {key}");
            HideOverlay();
            return;
        }

        overlayImage.sprite = sprite;
        FadeOverlay(1f);
    }

    public void HideOverlay()
    {
        if (overlayGroup != null && (overlayGroup.alpha > 0f || _overlayRoutine != null))
            FadeOverlay(0f);
    }

    public void SetBackground(string key)
    {
        if (background == null)
            return;
        if (string.IsNullOrWhiteSpace(key))
        {
            ResetBackground();
            return;
        }

        Sprite sprite = catalog != null ? catalog.FindBackground(key) : null;
        if (sprite == null)
        {
            Debug.LogWarning($"[EpisodeStage] 배경 이미지를 찾지 못했습니다: {key}");
            return;
        }

        if (!_backgroundChanged)
        {
            _defaultBackground = background.sprite;
            _backgroundChanged = true;
        }
        background.sprite = sprite;
    }

    public void SetProp(string key)
    {
        if (prop == null)
            return;
        if (string.IsNullOrWhiteSpace(key))
        {
            prop.Hide();
            return;
        }

        EpisodeStageCatalog.PropEntry entry = catalog != null ? catalog.FindProp(key) : null;
        if (entry == null)
            Debug.LogWarning($"[EpisodeStage] 소품을 찾지 못했습니다: {key}");
        else
            prop.Show(entry);
    }

    public void ResetStage()
    {
        HideOverlay();
        ResetBackground();
        SetProp(null);
        FadeFromBlack();
    }

    private void ResetBackground()
    {
        if (!_backgroundChanged)
            return;
        background.sprite = _defaultBackground;
        _backgroundChanged = false;
    }

    private void FadeBlackout(float target, float seconds)
    {
        if (blackout == null)
            return;
        if (_blackoutRoutine != null) StopCoroutine(_blackoutRoutine);
        // 어두워지는 순간부터 다 밝아질 때까지 뒤쪽 버튼·소품이 눌리지 않게 한다.
        blackout.blocksRaycasts = true;
        _blackoutFading = true;
        _blackoutRoutine = StartCoroutine(BlackoutRoutine(target, seconds));
    }

    private IEnumerator BlackoutRoutine(float target, float seconds)
    {
        yield return Fade(blackout, target, seconds);
        blackout.blocksRaycasts = target > 0f;
        _blackoutFading = false;
    }

    private void FadeOverlay(float target)
    {
        if (overlayGroup == null)
            return;
        if (_overlayRoutine != null) StopCoroutine(_overlayRoutine);
        _overlayRoutine = StartCoroutine(OverlayRoutine(target));
    }

    private IEnumerator OverlayRoutine(float target)
    {
        yield return Fade(overlayGroup, target, overlayFadeSeconds);
        _overlayRoutine = null;
    }

    // 현재 알파에서 이어서 움직인다. 일시정지(timeScale 0) 중에는 함께 멈춘다.
    private static IEnumerator Fade(CanvasGroup group, float target, float seconds)
    {
        while (!Mathf.Approximately(group.alpha, target))
        {
            group.alpha = seconds > 0f
                ? Mathf.MoveTowards(group.alpha, target, Time.deltaTime / seconds)
                : target;
            yield return null;
        }
        group.alpha = target;
    }

    private static void SetGroup(CanvasGroup group, float alpha)
    {
        if (group == null) return;
        group.alpha = alpha;
        group.interactable = false;
        group.blocksRaycasts = false;
    }
}
