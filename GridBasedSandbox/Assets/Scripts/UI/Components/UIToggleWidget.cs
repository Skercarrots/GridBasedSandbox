using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Reusable pill toggle button widget with distinct ON/OFF colors and optional status dot.
/// </summary>
public class UIToggleWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private Image indicatorDot;
    [SerializeField] private TMP_Text label;

    public UIButton Button => button;

    public void BindClick(UnityAction onClick)
    {
        if (button == null) return;
        button.onClick.RemoveAllListeners();
        if (onClick != null)
            button.onClick.AddListener(onClick);
    }

    public void SetVisualState(
        bool isOn,
        string onLabel,
        string offLabel,
        Color onBg,
        Color offBg,
        Color onText,
        Color offText,
        Color? dotOnColor = null,
        Color? dotOffColor = null)
    {
        if (background != null)
            background.color = isOn ? onBg : offBg;

        if (label != null)
        {
            label.text = isOn ? onLabel : offLabel;
            label.color = isOn ? onText : offText;
        }

        if (indicatorDot != null)
        {
            indicatorDot.color = isOn
                ? (dotOnColor ?? onText)
                : (dotOffColor ?? offText);
        }
    }
}
