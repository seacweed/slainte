using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class RecipeBookUI : MonoBehaviour
{
    private enum BookState { Closed, Open }

    [Header("Sprites")]
    [SerializeField] private Sprite spriteOpen;
    [SerializeField] private Sprite spriteClosed;

    [Header("References")]
    [SerializeField] private Image         panelImage;
    [SerializeField] private RectTransform bookRect;
    [SerializeField] private Button        toggleButton;

    [Header("Anchored X Positions")]
    [SerializeField] private float closedX = -600f;
    [SerializeField] private float openX   =    0f;

    [Header("Animation")]
    [SerializeField] private float slideDuration = 0.3f;

    [Header("Search")]
    [SerializeField] private RecipeSearchUI recipeSearchUI;

    private BookState _state = BookState.Closed;
    private Coroutine _slideCo;
    private bool _interactable = true;
    private bool _temporarilyBlocked;
    private bool _locked;

    public bool IsOpen => _state == BookState.Open;
    public bool IsTemporarilyBlocked => _temporarilyBlocked;
    private bool IsBlocked => _temporarilyBlocked || _locked;
    public bool IsSearchFocused => recipeSearchUI != null && recipeSearchUI.IsSearchFocused;

    void Awake()
    {
        if (!bookRect) bookRect = (RectTransform)transform;

        ApplySprite(spriteClosed);
        SetAnchoredX(closedX);
        SetButtonInteractable(true);
    }

    public void Toggle()
    {
        if (IsBlocked || _slideCo != null) return;

        if (_state == BookState.Open)
        {
            BeginClose();
            SlainteSfx.Play("sfx_close");
        }
        else
        {
            BeginOpen();
            SlainteSfx.Play("sfx_open");
        }
    }

    public void Open()
    {
        if (!IsBlocked && _state == BookState.Closed) BeginOpen();
    }

    public void Close()
    {
        if (_state != BookState.Open) return;
        _state = BookState.Closed;
        BeginClose();
    }

    // EpisodeMode: close if open and disable interaction
    // OrderMode/CraftingMode: re-enable interaction
    public void SetInteractable(bool on)
    {
        bool wasDisabled = !_interactable;
        _interactable = on;

        SetButtonInteractable(on && !IsBlocked);

        if (!on && _state == BookState.Open)
            BeginClose();

        // Only reset the search view when coming back from a disabled state (e.g. EpisodeMode),
        // not on a plain Tab-toggle open/close.
        if (on && wasDisabled)
            recipeSearchUI?.ResetToMain();
    }

    public void SetTemporarilyBlocked(bool blocked)
    {
        _temporarilyBlocked = blocked;
        SetButtonInteractable(_interactable && !IsBlocked);
        if (blocked) Close();
    }

    // 에피소드가 도감 사용을 막는 동안 켠다. 술장이 쓰는 임시 차단과 따로 두어 서로의 해제에 풀리지 않게 한다.
    public void SetLocked(bool locked)
    {
        _locked = locked;
        SetButtonInteractable(_interactable && !IsBlocked);
        if (locked) Close();
    }

    // Open: swap sprite immediately, then slide in
    private void BeginOpen()
    {
        _state = BookState.Open;
        ApplySprite(spriteOpen);
        Slide(openX, null);
    }

    // Close: slide out, then swap sprite
    private void BeginClose()
    {
        Slide(closedX, () =>
        {
            _state = BookState.Closed;
            ApplySprite(spriteClosed);
        });
    }

    private void ApplySprite(Sprite s)
    {
        if (panelImage != null && s != null) panelImage.sprite = s;
    }

    private void SetAnchoredX(float x)
    {
        if (!bookRect) return;
        Vector2 p = bookRect.anchoredPosition;
        p.x = x;
        bookRect.anchoredPosition = p;
    }

    private void SetButtonInteractable(bool on)
    {
        if (toggleButton) toggleButton.interactable = on;
    }

    private void Slide(float targetX, Action onComplete)
    {
        StopSlide();
        _slideCo = StartCoroutine(SlideRoutine(targetX, onComplete));
    }

    private void StopSlide()
    {
        if (_slideCo == null) return;
        StopCoroutine(_slideCo);
        _slideCo = null;
    }

    private IEnumerator SlideRoutine(float targetX, Action onComplete)
    {
        float startX = bookRect.anchoredPosition.x;
        float y      = bookRect.anchoredPosition.y;
        float t      = 0f;

        while (t < 1f)
        {
            t += Time.unscaledDeltaTime / Mathf.Max(0.0001f, slideDuration);
            float ease = 1f - Mathf.Pow(1f - Mathf.Clamp01(t), 3f);
            bookRect.anchoredPosition = new Vector2(Mathf.LerpUnclamped(startX, targetX, ease), y);
            yield return null;
        }

        bookRect.anchoredPosition = new Vector2(targetX, y);
        _slideCo = null;
        onComplete?.Invoke();
    }
}
