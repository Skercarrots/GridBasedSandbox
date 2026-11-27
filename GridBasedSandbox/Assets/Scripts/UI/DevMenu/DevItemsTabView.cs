using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// Pooled creative item & block catalog tab for the modular Dev Menu.
/// Reuses UITabButtonWidget and UIItemTileWidget pools to eliminate Destroy/Instantiate churn.
/// </summary>
public class DevItemsTabView : MonoBehaviour
{
    [Header("Theme")]
    [SerializeField] private UITheme theme;

    [Header("Categories")]
    [SerializeField] private Transform categoryContainer;
    [SerializeField] private UITabButtonWidget categoryButtonPrefab;

    [Header("Item Grid")]
    [SerializeField] private Transform itemsGridContainer;
    [SerializeField] private UIItemTileWidget itemTilePrefab;

    [Header("Quantity Controls")]
    [SerializeField] private UIButtonWidget[] qtyButtons;
    [SerializeField] private int[] qtyValues = { 1, 16, 32, 64 };
    [SerializeField] private TMP_Text feedbackText;

    private DevMenuItemPalette _palette;
    private string _activeCategory = "ALL";
    private int _selectedGrantAmount = 64;
    private Sprite _fallbackCubeIcon;
    private readonly Dictionary<byte, ItemData> _runtimeItemDataCache = new();
    private readonly List<string> _categoryKeys = new();
    private UIObjectPool<UITabButtonWidget> _categoryPool;
    private UIObjectPool<UIItemTileWidget> _itemPool;
    private Action<string> _statusReporter;
    private bool _initialized;

    public void Initialize(Action<string> statusReporter)
    {
        _statusReporter = statusReporter;

        if (!_initialized)
        {
            _initialized = true;
            if (categoryButtonPrefab != null && categoryContainer != null)
                _categoryPool = new UIObjectPool<UITabButtonWidget>(categoryButtonPrefab, categoryContainer);
            if (itemTilePrefab != null && itemsGridContainer != null)
                _itemPool = new UIObjectPool<UIItemTileWidget>(itemTilePrefab, itemsGridContainer);

            if (qtyButtons != null)
            {
                for (int i = 0; i < qtyButtons.Length && i < qtyValues.Length; i++)
                {
                    int amt = qtyValues[i];
                    qtyButtons[i]?.BindClick(() =>
                    {
                        _selectedGrantAmount = amt;
                        UpdateQtyVisuals();
                    });
                }
            }
        }

        UpdateQtyVisuals();
        RefreshCatalog();
    }

    public void RefreshCatalog()
    {
        EnsurePaletteLoaded();
        RebuildCategoryButtons();
        RebuildItemsGrid();
    }

    private void EnsurePaletteLoaded()
    {
        if (_palette != null && _palette.items.Count > 0) return;

        _palette = DevMenuItemPalette.LoadPalette();
        if (_palette == null || _palette.items.Count == 0)
        {
            _palette = ScriptableObject.CreateInstance<DevMenuItemPalette>();
            BuildFallbackPalette(_palette);
        }

        if (_fallbackCubeIcon == null)
        {
            var allItems = Resources.FindObjectsOfTypeAll<ItemData>();
            foreach (var it in allItems)
            {
                if (it.icon != null)
                {
                    _fallbackCubeIcon = it.icon;
                    break;
                }
            }
        }
    }

    private static void BuildFallbackPalette(DevMenuItemPalette targetPalette)
    {
        targetPalette.items.Clear();

        var wm = VoxelWorldManager.Instance;
        var registry = wm != null && wm.Settings != null ? wm.Settings.blockRegistry : null;
        if (registry == null)
        {
            var regs = Resources.FindObjectsOfTypeAll<VoxelBlockRegistry>();
            if (regs.Length > 0) registry = regs[0];
        }

        if (registry != null)
        {
            foreach (var b in registry.RegisteredBlocks)
            {
                if (b == null || b.blockId == 0) continue;
                string cat = "Terrain";
                string n = b.blockName.ToLowerInvariant();
                if (n.Contains("ore") || n.Contains("coal") || n.Contains("iron") || n.Contains("copper") || n.Contains("gold")) cat = "Ores";
                else if (n.Contains("log") || n.Contains("wood") || n.Contains("leaves")) cat = "Flora";
                else if (n.Contains("water") || n.Contains("fluid")) cat = "Fluids";

                targetPalette.items.Add(new DevMenuItemEntry
                {
                    displayName = b.blockName,
                    voxelBlockId = b.blockId,
                    isEntity = false,
                    category = cat,
                    defaultAmount = 64,
                    isEnabled = true
                });
            }
        }

        targetPalette.items.Add(new DevMenuItemEntry { displayName = "Robot", voxelBlockId = 0, isEntity = true, category = "Entities", defaultAmount = 1, isEnabled = true });
    }

    private void RebuildCategoryButtons()
    {
        if (_categoryPool == null) return;
        _categoryPool.ReleaseAll();
        _categoryKeys.Clear();

        var categories = _palette != null ? _palette.GetCategories() : new List<string> { "ALL" };
        for (int i = 0; i < categories.Count; i++)
        {
            string catName = categories[i];
            var btn = _categoryPool.Get();
            btn.Configure($"<b>{catName}</b>", () =>
            {
                _activeCategory = catName;
                UpdateCategoryVisuals();
                RebuildItemsGrid();
            });
            _categoryKeys.Add(catName);
        }

        UpdateCategoryVisuals();
    }

    private void UpdateCategoryVisuals()
    {
        if (_categoryPool == null) return;
        Color activeBg = theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);
        Color inactiveBg = theme != null ? theme.buttonBg : new Color(0.12f, 0.15f, 0.21f, 1f);
        Color activeText = theme != null ? theme.actionTextDark : Color.black;
        Color inactiveText = theme != null ? theme.textMuted : Color.gray;
        Color indicator = theme != null ? theme.actionAccent : activeBg;

        var items = _categoryPool.Items;
        for (int i = 0; i < _categoryKeys.Count && i < items.Count; i++)
        {
            bool active = string.Equals(_activeCategory, _categoryKeys[i], StringComparison.OrdinalIgnoreCase);
            items[i]?.SetActive(active, activeBg, inactiveBg, activeText, inactiveText, indicator);
        }
    }

    private void RebuildItemsGrid()
    {
        if (_itemPool == null) return;
        _itemPool.ReleaseAll();

        var entries = _palette != null ? _palette.GetItemsByCategory(_activeCategory) : new List<DevMenuItemEntry>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry == null) continue;
            var tile = _itemPool.Get();
            tile.Bind(entry, GetCategoryColor(entry.category), e => GrantPaletteItem(e, -1));
        }
    }

    private void UpdateQtyVisuals()
    {
        if (qtyButtons == null) return;
        Color activeBg = theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);
        Color inactiveBg = theme != null ? theme.buttonBg : new Color(0.12f, 0.15f, 0.21f, 1f);
        Color activeText = theme != null ? theme.actionTextDark : Color.black;
        Color inactiveText = theme != null ? theme.textMuted : Color.gray;

        for (int i = 0; i < qtyButtons.Length && i < qtyValues.Length; i++)
        {
            bool selected = _selectedGrantAmount == qtyValues[i];
            qtyButtons[i]?.SetColors(selected ? activeBg : inactiveBg, selected ? activeText : inactiveText);
        }
    }

    public void GrantPaletteItem(DevMenuItemEntry entry, int amount = -1)
    {
        var invMgr = FindFirstObjectByType<InventoryManager>();
        if (invMgr == null) return;

        int finalAmount = amount > 0 ? amount : (entry.isEntity ? entry.defaultAmount : _selectedGrantAmount);

        if (entry.itemData != null)
        {
            invMgr.TryAddItem(entry.itemData, finalAmount);
            invMgr.RefreshSelectedSlot();
            ShowGrantFeedback(entry.displayName, finalAmount);
            return;
        }

        if (entry.isEntity)
        {
            GiveRobotItem(finalAmount);
            ShowGrantFeedback(entry.displayName, finalAmount);
            return;
        }

        GiveBlockItem(entry.voxelBlockId, entry.displayName, finalAmount);
        ShowGrantFeedback(entry.displayName, finalAmount);
    }

    public void GiveBlockItem(byte blockId, string blockName, int amount = 64)
    {
        var invMgr = FindFirstObjectByType<InventoryManager>();
        if (invMgr == null) return;

        if (!_runtimeItemDataCache.TryGetValue(blockId, out ItemData targetItem) || targetItem == null)
        {
            var allItems = Resources.FindObjectsOfTypeAll<ItemData>();
            foreach (var it in allItems)
            {
                if (!it.isEntity && it.voxelBlockId == blockId)
                {
                    targetItem = it;
                    break;
                }
            }

            if (targetItem == null)
            {
                var dyn = ScriptableObject.CreateInstance<ItemData>();
                dyn.id = $"voxel_{blockId}";
                dyn.itemName = blockName;
                dyn.voxelBlockId = blockId;
                dyn.isPlaceable = true;
                dyn.maxStackAmount = 64;
                dyn.icon = _fallbackCubeIcon;
                targetItem = dyn;
            }

            _runtimeItemDataCache[blockId] = targetItem;
        }

        invMgr.TryAddItem(targetItem, amount);
        invMgr.RefreshSelectedSlot();
    }

    public static void GiveRobotItem(int amount = 1)
    {
        var invMgr = FindFirstObjectByType<InventoryManager>();
        if (invMgr == null) return;

        var allItems = Resources.FindObjectsOfTypeAll<ItemData>();
        foreach (var it in allItems)
        {
            if (it.isEntity || it.itemName.IndexOf("Robot", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                invMgr.TryAddItem(it, amount);
                invMgr.RefreshSelectedSlot();
                return;
            }
        }
    }

    private void ShowGrantFeedback(string itemName, int amount)
    {
        string msg = $"<color=#22C55E>Added {amount}x {itemName} to inventory</color>";
        if (feedbackText != null)
            feedbackText.text = msg;
        _statusReporter?.Invoke(msg);
    }

    private Color GetCategoryColor(string category)
    {
        if (string.IsNullOrEmpty(category))
            return theme != null ? theme.borderSubtle : Color.gray;

        string c = category.ToLowerInvariant();
        if (c.Contains("ore")) return theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);
        if (c.Contains("flora") || c.Contains("leaves") || c.Contains("wood") || c.Contains("log"))
            return theme != null ? theme.successAccent : new Color(0.13f, 0.77f, 0.37f, 1f);
        if (c.Contains("fluid") || c.Contains("water"))
            return theme != null ? theme.primaryAccent : new Color(0.22f, 0.74f, 0.97f, 1f);
        if (c.Contains("entit")) return new Color(0.65f, 0.55f, 0.98f, 1f);
        if (c.Contains("terrain") || c.Contains("stone") || c.Contains("dirt") || c.Contains("grass") || c.Contains("sand"))
            return new Color(0.78f, 0.70f, 0.58f, 1f);
        return theme != null ? theme.borderSubtle : Color.gray;
    }
}
