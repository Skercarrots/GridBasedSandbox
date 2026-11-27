using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Pooled item tile widget for the Dev Menu's creative item/block catalog.
/// Supports both 2D keyboard navigation and mouse hover/click via UIFocusableItem.
/// </summary>
public class UIItemTileWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private Image accentBar;
    [SerializeField] private Image focusOutline;
    [SerializeField] private TMP_Text badgeText;
    [SerializeField] private TMP_Text nameText;
    [SerializeField] private UIFocusableItem focusable;

    private DevMenuItemEntry _boundEntry;
    private Action<DevMenuItemEntry> _onClick;
    private Color _categoryAccent = Color.gray;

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

        if (focusable != null)
        {
            focusable.HandlesHorizontal = false;
            focusable.ClickSubmits = false; // UIButton handles left-click
            focusable.OnSubmit += HandleSubmit;
            focusable.OnFocusVisualChanged += ApplyFocusVisual;
        }

        ApplyFocusVisual(false);
    }

    private void OnDestroy()
    {
        if (focusable != null)
        {
            focusable.OnSubmit -= HandleSubmit;
            focusable.OnFocusVisualChanged -= ApplyFocusVisual;
        }
    }

    public void Bind(DevMenuItemEntry entry, Color accentColor, Action<DevMenuItemEntry> onClick)
    {
        _boundEntry = entry;
        _onClick = onClick;
        _categoryAccent = accentColor;

        if (accentBar != null)
            accentBar.color = accentColor;

        if (badgeText != null)
        {
            badgeText.text = entry.isEntity ? "ENT" : $"#{entry.voxelBlockId}";
            badgeText.color = entry.isEntity
                ? new Color(0.65f, 0.55f, 0.98f, 1f)
                : new Color(0.42f, 0.45f, 0.50f, 1f);
        }

        if (nameText != null)
            nameText.text = entry.displayName;

        if (button != null)
        {
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(HandleSubmit);
        }

        ApplyFocusVisual(focusable != null && focusable.IsFocused);
    }

    private void HandleSubmit()
    {
        if (_boundEntry != null)
            _onClick?.Invoke(_boundEntry);
    }

    private void ApplyFocusVisual(bool focused)
    {
        if (background != null)
        {
            background.color = focused
                ? new Color(0.106f, 0.141f, 0.196f, 0.96f)
                : new Color(0.086f, 0.110f, 0.149f, 0.85f);
        }

        if (focusOutline != null)
            focusOutline.enabled = focused;

        if (accentBar != null)
            accentBar.color = focused ? new Color(0.220f, 0.741f, 0.973f, 1f) : _categoryAccent;
    }
}
