using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Reusable tab button widget supporting an active underline indicator and optional close button.
/// </summary>
public class UITabButtonWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private Image activeIndicator;
    [SerializeField] private TMP_Text label;
    [SerializeField] private UIButton closeButton;

    public UIButton Button => button;
    public TMP_Text Label => label;

    public void Configure(string labelText, UnityAction onClick, UnityAction onClose = null)
    {
        SetLabel(labelText);

        if (button != null)
        {
            button.onClick.RemoveAllListeners();
            if (onClick != null)
                button.onClick.AddListener(onClick);
        }

        if (closeButton != null)
        {
            closeButton.onClick.RemoveAllListeners();
            bool hasClose = onClose != null;
            closeButton.gameObject.SetActive(hasClose);
            if (hasClose)
                closeButton.onClick.AddListener(onClose);
        }
    }

    public void SetLabel(string text)
    {
        if (label != null)
            label.text = text;
    }

    public void SetActive(bool active, Color activeBg, Color inactiveBg, Color activeText, Color inactiveText, Color indicatorColor)
    {
        if (background != null)
            background.color = active ? activeBg : inactiveBg;

        if (label != null)
            label.color = active ? activeText : inactiveText;

        if (activeIndicator != null)
        {
            activeIndicator.enabled = active;
            activeIndicator.color = indicatorColor;
        }
    }
}
