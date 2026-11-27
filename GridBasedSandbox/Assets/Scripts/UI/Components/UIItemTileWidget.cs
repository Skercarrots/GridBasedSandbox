using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Pooled item tile widget for the Dev Menu's creative item/block catalog.
/// </summary>
public class UIItemTileWidget : MonoBehaviour
{
    [SerializeField] private UIButton button;
    [SerializeField] private Image background;
    [SerializeField] private Image accentBar;
    [SerializeField] private TMP_Text badgeText;
    [SerializeField] private TMP_Text nameText;

    public void Bind(DevMenuItemEntry entry, Color accentColor, Action<DevMenuItemEntry> onClick)
    {
        if (accentBar != null)
            accentBar.color = accentColor;

        if (badgeText != null)
        {
            badgeText.text = entry.isEntity ? "ENT" : $"#{entry.voxelBlockId}";
            badgeText.color = entry.isEntity
                ? new Color(0.65f, 0.55f, 0.98f, 1f)
                : new Color(0.55f, 0.62f, 0.72f, 1f);
        }

        if (nameText != null)
            nameText.text = entry.displayName;

        if (button != null)
        {
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => onClick?.Invoke(entry));
        }
    }
}
