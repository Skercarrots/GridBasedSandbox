using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Reusable styled button widget backed by a Unity UI prefab.
/// </summary>
public class UIButtonWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private TMP_Text label;
    [SerializeField] private Image accentBar;

    public UIButton Button => button;
    public TMP_Text Label => label;
    public Image Background => background;

    public void SetLabel(string text)
    {
        if (label != null)
            label.text = text;
    }

    public void SetColors(Color bgColor, Color textColor)
    {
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

    public void BindClick(UnityAction onClick)
    {
        if (button == null) return;
        button.onClick.RemoveAllListeners();
        if (onClick != null)
            button.onClick.AddListener(onClick);
    }

    public void ClearClicks()
    {
        if (button != null)
            button.onClick.RemoveAllListeners();
    }
}
