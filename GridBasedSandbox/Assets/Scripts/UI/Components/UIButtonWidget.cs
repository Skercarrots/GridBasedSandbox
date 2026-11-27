using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Reusable styled button widget backed by a Unity UI prefab.
/// Forces Navigation.Mode.None so UIFocusGroup owns keyboard focus cleanly.
/// </summary>
public class UIButtonWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private TMP_Text label;
    [SerializeField] private Image accentBar;
    [SerializeField] private UIFocusableItem focusable;

    private Color _restBgColor;
    private bool _hasRestBg;

    public UIButton Button => button;
    public TMP_Text Label => label;
    public Image Background => background;
    public UIFocusableItem Focusable => focusable;

    private void Awake()
    {
        if (button != null)
        {
            var nav = button.navigation;
            nav.mode = Navigation.Mode.None;
            button.navigation = nav;
        }

        if (focusable == null)
            focusable = GetComponent<UIFocusableItem>();

        if (background != null)
        {
            _restBgColor = background.color;
            _hasRestBg = true;
        }
    }

    public void SetLabel(string text)
    {
        if (label != null)
            label.text = text;
    }

    public void SetColors(Color bgColor, Color textColor)
    {
        _restBgColor = bgColor;
        _hasRestBg = true;

        if (background != null)
            background.color = bgColor;
        if (label != null)
            label.color = textColor;
    }

    public void SetAccent(Color accentColor)
    {
        if (accentBar != null)
        {
            accentBar.color = accentColor;
            accentBar.gameObject.SetActive(true);
        }
    }

    public void SetFocused(bool focused, UITheme theme)
    {
        if (accentBar != null)
        {
            accentBar.gameObject.SetActive(focused);
            if (focused)
                accentBar.color = theme != null ? theme.primaryAccent : new Color(0.220f, 0.741f, 0.973f, 1f);
        }

        if (background != null && _hasRestBg)
        {
            background.color = focused && theme != null
                ? Color.Lerp(_restBgColor, theme.buttonHover, 0.75f)
                : _restBgColor;
        }
    }

    public void BindClick(UnityAction onClick)
    {
        if (button != null)
        {
            button.onClick.RemoveAllListeners();
            if (onClick != null)
                button.onClick.AddListener(onClick);
        }

        if (focusable != null)
        {
            focusable.ClickSubmits = false; // UIButton already handles pointer click
            focusable.OnSubmit -= HandleFocusSubmit;
            if (onClick != null)
                focusable.OnSubmit += HandleFocusSubmit;
        }
    }

    public void ClearClicks()
    {
        if (button != null)
            button.onClick.RemoveAllListeners();
        if (focusable != null)
            focusable.OnSubmit -= HandleFocusSubmit;
    }

    private void HandleFocusSubmit()
    {
        button?.onClick?.Invoke();
    }
}
