using System;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Unified minimalist interactive row supporting Action, Toggle, Choice/Stepper, and Slider modes.
/// </summary>
public class UIRowWidget : MonoBehaviour
{
    public enum RowKind { Action, Toggle, Choice, Slider }

    [Header("Core References")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UIFocusableItem focusable;
    [SerializeField] private Image background;
    [SerializeField] private Image focusBar;
    [SerializeField] private TMP_Text labelText;
    [SerializeField] private TMP_Text valueText;
    [SerializeField] private TMP_Text hintText;
    [SerializeField] private Image statusDot;

    [Header("Slider Mode")]
    [SerializeField] private GameObject sliderGroup;
    [SerializeField] private Slider slider;
    [SerializeField] private Image sliderFill;
    [SerializeField] private Image sliderHandle;

    [Header("Choice Stepper Click Targets")]
    [SerializeField] private UIButton leftStepBtn;
    [SerializeField] private UIButton rightStepBtn;

    private RowKind _kind = RowKind.Action;
    private Action _onActivate;
    private Action<int> _onStep;
    private Action<float> _onSliderChanged;
    private float _sliderStep = 1f;
    private float _sliderFastStep = 5f;
    private bool _isFocused;

    public UIFocusableItem Focusable => focusable;
    public RowKind Kind => _kind;

    private void Awake()
    {
        if (focusable == null)
            focusable = GetComponent<UIFocusableItem>();

        ForceNoNav(slider);
        ForceNoNav(leftStepBtn);
        ForceNoNav(rightStepBtn);

        if (focusable != null)
        {
            focusable.OnSubmit += HandleSubmit;
            focusable.OnHorizontalStep += HandleHorizontalStep;
            focusable.OnFocusVisualChanged += ApplyFocusVisual;
        }

        if (leftStepBtn != null)
        {
            leftStepBtn.onClick.RemoveAllListeners();
            leftStepBtn.onClick.AddListener(() => _onStep?.Invoke(-1));
        }

        if (rightStepBtn != null)
        {
            rightStepBtn.onClick.RemoveAllListeners();
            rightStepBtn.onClick.AddListener(() => _onStep?.Invoke(+1));
        }

        ApplyFocusVisual(false);
    }

    private void OnDestroy()
    {
        if (focusable != null)
        {
            focusable.OnSubmit -= HandleSubmit;
            focusable.OnHorizontalStep -= HandleHorizontalStep;
            focusable.OnFocusVisualChanged -= ApplyFocusVisual;
        }
    }

    public void ConfigureAction(string label, string rightHint, Action onActivate)
    {
        _kind = RowKind.Action;
        _onActivate = onActivate;
        _onStep = null;
        _onSliderChanged = null;

        SetLabel(label);
        SetModeObjects(showValue: false, showHint: !string.IsNullOrEmpty(rightHint), showDot: false, showSlider: false, showStepBtns: false);
        SetHintText(rightHint);

        if (focusable != null)
        {
            focusable.HandlesHorizontal = false;
            focusable.ClickSubmits = true;
        }
    }

    public void ConfigureToggle(string label, Action onToggle, string rightHint = null)
    {
        _kind = RowKind.Toggle;
        _onActivate = onToggle;
        _onStep = _ => onToggle?.Invoke();
        _onSliderChanged = null;

        SetLabel(label);
        bool hasHint = !string.IsNullOrEmpty(rightHint);
        SetModeObjects(showValue: true, showHint: hasHint, showDot: true, showSlider: false, showStepBtns: false);
        SetHintText(rightHint);

        if (focusable != null)
        {
            focusable.HandlesHorizontal = true;
            focusable.ClickSubmits = true;
        }
    }

    public void ConfigureChoice(string label, Action<int> onStep, Action onSubmit = null)
    {
        _kind = RowKind.Choice;
        _onStep = onStep;
        _onActivate = onSubmit ?? (() => onStep?.Invoke(+1));
        _onSliderChanged = null;

        SetLabel(label);
        SetModeObjects(showValue: true, showHint: false, showDot: false, showSlider: false, showStepBtns: true);

        if (focusable != null)
        {
            focusable.HandlesHorizontal = true;
            focusable.ClickSubmits = true;
        }
    }

    public void ConfigureSlider(string label, float min, float max, float step, float fastStep, Action<float> onChanged)
    {
        _kind = RowKind.Slider;
        _sliderStep = Mathf.Max(0.01f, step);
        _sliderFastStep = Mathf.Max(_sliderStep, fastStep);
        _onSliderChanged = onChanged;
        _onActivate = null;
        _onStep = null;

        SetLabel(label);
        SetModeObjects(showValue: true, showHint: false, showDot: false, showSlider: true, showStepBtns: false);

        if (slider != null)
        {
            slider.minValue = min;
            slider.maxValue = max;
            slider.onValueChanged.RemoveAllListeners();
            slider.onValueChanged.AddListener(v => _onSliderChanged?.Invoke(v));
        }

        if (focusable != null)
        {
            focusable.HandlesHorizontal = true;
            focusable.ClickSubmits = false;
        }
    }

    public void SetLabel(string label)
    {
        if (labelText != null)
            labelText.text = label ?? string.Empty;
    }

    public void SetHintText(string hint)
    {
        if (hintText != null)
        {
            hintText.text = hint ?? string.Empty;
            hintText.gameObject.SetActive(!string.IsNullOrEmpty(hint));
        }
    }

    public void SetToggleVisual(bool isOn, string onText = "On", string offText = "Off", bool isDangerWhenOff = false)
    {
        Color successCol = theme != null ? theme.successAccent : new Color(0.204f, 0.827f, 0.600f, 1f);
        Color dangerCol = theme != null ? theme.dangerAccent : new Color(0.973f, 0.443f, 0.443f, 1f);
        Color mutedCol = theme != null ? theme.textMuted : new Color(0.42f, 0.45f, 0.50f, 1f);
        Color primaryCol = theme != null ? theme.textPrimary : Color.white;

        if (valueText != null)
        {
            valueText.text = isOn ? onText : offText;
            valueText.color = isOn ? primaryCol : (isDangerWhenOff ? dangerCol : mutedCol);
        }

        if (statusDot != null)
        {
            statusDot.gameObject.SetActive(true);
            statusDot.color = isOn ? successCol : (isDangerWhenOff ? dangerCol : mutedCol);
        }
    }

    public void SetChoiceText(string value)
    {
        if (valueText != null)
        {
            valueText.text = value ?? string.Empty;
            valueText.color = theme != null ? theme.textPrimary : Color.white;
        }
    }

    public void SetChoiceText(StringBuilder sb)
    {
        if (valueText != null && sb != null)
        {
            valueText.SetText(sb);
            valueText.color = theme != null ? theme.textPrimary : Color.white;
        }
    }

    public void SetSliderValue(float value, string formattedText)
    {
        if (slider != null && Mathf.Abs(slider.value - value) > 0.005f)
            slider.SetValueWithoutNotify(value);

        if (valueText != null)
        {
            valueText.text = formattedText ?? string.Empty;
            valueText.color = theme != null ? theme.textPrimary : Color.white;
        }
    }

    public void SetSliderValue(float value, StringBuilder sb)
    {
        if (slider != null && Mathf.Abs(slider.value - value) > 0.005f)
            slider.SetValueWithoutNotify(value);

        if (valueText != null && sb != null)
        {
            valueText.SetText(sb);
            valueText.color = theme != null ? theme.textPrimary : Color.white;
        }
    }

    public void SetStatusBadge(bool active, string badgeText = "Active")
    {
        Color successCol = theme != null ? theme.successAccent : new Color(0.204f, 0.827f, 0.600f, 1f);

        if (statusDot != null)
        {
            statusDot.gameObject.SetActive(active);
            statusDot.color = successCol;
        }

        if (hintText != null)
        {
            hintText.gameObject.SetActive(active && !string.IsNullOrEmpty(badgeText));
            if (active)
            {
                hintText.text = badgeText;
                hintText.color = successCol;
            }
        }
    }

    private void SetModeObjects(bool showValue, bool showHint, bool showDot, bool showSlider, bool showStepBtns)
    {
        if (valueText != null) valueText.gameObject.SetActive(showValue);
        if (hintText != null)
        {
            hintText.gameObject.SetActive(showHint);
            if (theme != null) hintText.color = theme.textMuted;
        }
        if (statusDot != null) statusDot.gameObject.SetActive(showDot);
        if (sliderGroup != null) sliderGroup.SetActive(showSlider);
        if (leftStepBtn != null) leftStepBtn.gameObject.SetActive(showStepBtns);
        if (rightStepBtn != null) rightStepBtn.gameObject.SetActive(showStepBtns);

        bool sharesRight = showValue && showHint;
        if (valueText != null)
        {
            var vrt = valueText.rectTransform;
            vrt.anchoredPosition = new Vector2(sharesRight ? -60f : -28f, vrt.anchoredPosition.y);
            valueText.alignment = showStepBtns ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineRight;
        }
        if (hintText != null)
        {
            var hrt = hintText.rectTransform;
            hrt.anchoredPosition = new Vector2(-28f, hrt.anchoredPosition.y);
            hrt.sizeDelta = new Vector2(sharesRight ? 28f : 96f, hrt.sizeDelta.y);
        }
    }

    private void HandleSubmit()
    {
        if (_kind == RowKind.Action || _kind == RowKind.Toggle || _kind == RowKind.Choice)
            _onActivate?.Invoke();
    }

    private void HandleHorizontalStep(int dir, bool fast)
    {
        if (_kind == RowKind.Slider && slider != null)
        {
            float delta = dir * (fast ? _sliderFastStep : _sliderStep);
            float next = Mathf.Clamp(slider.value + delta, slider.minValue, slider.maxValue);
            slider.value = next;
        }
        else if (_kind == RowKind.Toggle || _kind == RowKind.Choice)
        {
            _onStep?.Invoke(dir);
        }
    }

    private void ApplyFocusVisual(bool focused)
    {
        _isFocused = focused;

        Color normalBg = theme != null ? theme.rowNormal : Color.clear;
        Color focusedBg = theme != null ? theme.rowFocused : new Color(0.106f, 0.141f, 0.196f, 0.92f);
        Color accent = theme != null ? theme.primaryAccent : new Color(0.220f, 0.741f, 0.973f, 1f);
        Color primaryTxt = theme != null ? theme.textPrimary : Color.white;
        Color secondaryTxt = theme != null ? theme.textSecondary : new Color(0.61f, 0.64f, 0.69f, 1f);

        if (background != null)
            background.color = focused ? focusedBg : normalBg;

        if (focusBar != null)
        {
            focusBar.enabled = focused;
            focusBar.color = accent;
        }

        if (labelText != null)
            labelText.color = focused ? primaryTxt : secondaryTxt;

        if (sliderHandle != null)
            sliderHandle.color = focused ? accent : primaryTxt;
    }

    private static void ForceNoNav(Selectable sel)
    {
        if (sel == null) return;
        var nav = sel.navigation;
        nav.mode = Navigation.Mode.None;
        sel.navigation = nav;
    }
}
