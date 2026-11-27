using System;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Focusable UI element managed by a UIFocusGroup for unified keyboard and mouse navigation.
/// </summary>
public class UIFocusableItem : MonoBehaviour, IPointerEnterHandler, IPointerClickHandler
{
    [SerializeField] private bool handlesHorizontal;

    public bool HandlesHorizontal
    {
        get => handlesHorizontal;
        set => handlesHorizontal = value;
    }

    public bool ClickSubmits { get; set; } = true;
    public bool IsFocused { get; private set; }
    public RectTransform RectTransform => transform as RectTransform;

    public event Action<UIFocusableItem> OnPointerHovered;
    public event Action OnSubmit;
    public event Action<int, bool> OnHorizontalStep;
    public event Action<bool> OnFocusVisualChanged;

    public void SetFocused(bool focused)
    {
        if (IsFocused == focused) return;
        IsFocused = focused;
        OnFocusVisualChanged?.Invoke(focused);
    }

    public void RefreshFocusVisual()
    {
        OnFocusVisualChanged?.Invoke(IsFocused);
    }

    public void TriggerSubmit()
    {
        if (!isActiveAndEnabled) return;
        OnSubmit?.Invoke();
    }

    public void TriggerHorizontal(int dir, bool fast)
    {
        if (!isActiveAndEnabled || !handlesHorizontal) return;
        OnHorizontalStep?.Invoke(dir, fast);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        OnPointerHovered?.Invoke(this);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (!ClickSubmits) return;
        if (eventData.button == PointerEventData.InputButton.Left)
            TriggerSubmit();
    }
}
