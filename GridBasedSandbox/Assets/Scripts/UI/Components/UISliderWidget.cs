using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Reusable slider row widget with title, live readout, Unity Slider, and optional step buttons.
/// </summary>
public class UISliderWidget : MonoBehaviour
{
    [SerializeField] private Slider slider;
    [SerializeField] private TMP_Text titleText;
    [SerializeField] private TMP_Text valueText;

    public Slider Slider => slider;

    public void Configure(float min, float max, Action<float> onChanged)
    {
        if (slider == null) return;
        slider.minValue = min;
        slider.maxValue = max;
        slider.onValueChanged.RemoveAllListeners();
        if (onChanged != null)
            slider.onValueChanged.AddListener(v => onChanged(v));
    }

    public void SetValueWithoutNotify(float value)
    {
        if (slider != null && Mathf.Abs(slider.value - value) > 0.01f)
            slider.SetValueWithoutNotify(value);
    }

    public void SetTitle(string title)
    {
        if (titleText != null)
            titleText.text = title;
    }

    public void SetValueText(string text)
    {
        if (valueText != null)
            valueText.text = text;
    }
}
