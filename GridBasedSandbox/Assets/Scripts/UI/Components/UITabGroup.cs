using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates a fixed set of UITabButtonWidgets and their corresponding content panels.
/// </summary>
public class UITabGroup : MonoBehaviour
{
    [SerializeField] private UITheme theme;
    [SerializeField] private List<UITabButtonWidget> tabButtons = new();
    [SerializeField] private List<GameObject> tabPanels = new();

    private int _activeIndex = -1;

    public int ActiveIndex => _activeIndex;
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

    public void SelectTab(int index)
    {
        if (index < 0 || index >= tabPanels.Count) return;

        _activeIndex = index;

        for (int i = 0; i < tabPanels.Count; i++)
        {
            if (tabPanels[i] != null)
                tabPanels[i].SetActive(i == index);
        }

        Color activeBg = theme != null ? theme.tabActive : new Color(0.14f, 0.19f, 0.28f, 1f);
        Color inactiveBg = theme != null ? theme.tabInactive : new Color(0.07f, 0.09f, 0.12f, 0.75f);
        Color activeText = theme != null ? theme.textPrimary : Color.white;
        Color inactiveText = theme != null ? theme.textMuted : Color.gray;
        Color indicator = theme != null ? theme.primaryAccent : new Color(0.22f, 0.74f, 0.97f, 1f);

        for (int i = 0; i < tabButtons.Count; i++)
        {
            if (tabButtons[i] != null)
                tabButtons[i].SetActive(i == index, activeBg, inactiveBg, activeText, inactiveText, indicator);
        }

        OnTabChanged?.Invoke(index);
    }
}
