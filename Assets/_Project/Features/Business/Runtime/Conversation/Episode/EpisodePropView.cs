using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// 에피소드가 바 위에 올려놓는 소품 하나(케이크 등). 그림이 없으면 단색 사각형으로 보인다.
[RequireComponent(typeof(Image))]
public class EpisodePropView : MonoBehaviour, IPointerClickHandler
{
    private Image _image;

    public string Key { get; private set; }
    public event Action<string> Clicked;

    public void Show(EpisodeStageCatalog.PropEntry entry)
    {
        // 처음에는 비활성 상태라 Awake보다 먼저 호출될 수 있다.
        if (_image == null) _image = GetComponent<Image>();

        Key = entry.key;
        _image.sprite = entry.sprite;
        _image.color = entry.sprite != null ? Color.white : entry.color;
        _image.preserveAspect = entry.sprite != null;
        RectTransform rect = (RectTransform)transform;
        rect.anchoredPosition = entry.position;
        rect.sizeDelta = entry.size;
        gameObject.SetActive(true);
    }

    public void Hide()
    {
        Key = null;
        gameObject.SetActive(false);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left && !string.IsNullOrEmpty(Key))
            Clicked?.Invoke(Key);
    }
}
