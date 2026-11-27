using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates a fixed set of UITabButtonWidgets and their corresponding content panels.
/// Supports Q/E or Tab/Shift+Tab cycling.
/// </summary>
public class UITabGroup : MonoBehaviour
{
    [SerializeField] private UITheme theme;
    [SerializeField] private List<UITabButtonWidget> tabButtons = new();
    [SerializeField] private List<GameObject> tabPanels = new();

    private int _activeIndex = -1;

    public int ActiveIndex => _activeIndex;
    public int TabCount => tabPanels.Count;
    public event Action<int> OnTabChanged;

    public void Initialize(int defaultIndex = 0)
    {
        for (int i = 0; i < tabButtons.Count; i++)
        {
            int idx = i;
            var btn = tabButtons[i];
            if (btn != null && btn.Button != null)
            {
                btn.Button.onClick.RemoveAllListeners();
                btn.Button.onClick.AddListener(() => SelectTab(idx));
            }
        }

        SelectTab(defaultIndex);
    }

    public void SelectNextTab()
    {
        if (tabPanels.Count == 0) return;
        int next = (_activeIndex + 1) % tabPanels.Count;
        SelectTab(next);
    }

    public void SelectPrevTab()
    {
        if (tabPanels.Count == 0) return;
        int prev = (_activeIndex - 1 + tabPanels.Count) % tabPanels.Count;
        SelectTab(prev);
    }

    public void SelectTab(int index)
    {
        if (index < 0 || index >= tabPanels.Count) return;

        _activeIndex = index;

        for (int i = 0; i < tabPanels.Count; i++)
        {
            if (tabPanels[i] != null)
                tabPanels[i].SetActive(i == index);
        }

        Color activeBg = theme != null ? theme.tabActive : new Color(0.086f, 0.118f, 0.169f, 1f);
        Color inactiveBg = theme != null ? theme.tabInactive : Color.clear;
        Color activeText = theme != null ? theme.textPrimary : Color.white;
        Color inactiveText = theme != null ? theme.textMuted : new Color(0.42f, 0.45f, 0.50f, 1f);
        Color indicator = theme != null ? theme.primaryAccent : new Color(0.220f, 0.741f, 0.973f, 1f);

        for (int i = 0; i < tabButtons.Count; i++)
        {
            if (tabButtons[i] != null)
                tabButtons[i].SetActive(i == index, activeBg, inactiveBg, activeText, inactiveText, indicator);
        }

        OnTabChanged?.Invoke(index);
    }
}
