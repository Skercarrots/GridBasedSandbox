using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Minimalist pooled creative item & block catalog tab with 2D keyboard + mouse navigation.
/// Grants items via InventoryManager without modifying any Inventory scripts.
/// </summary>
public class DevItemsTabView : MonoBehaviour
{
    [Header("Theme")]
    [SerializeField] private UITheme theme;

    [Header("Filter & Quantity Rows")]
    [SerializeField] private UIRowWidget categoryRow;
    [SerializeField] private UIRowWidget qtyRow;

    [Header("Item Grid")]
    [SerializeField] private ScrollRect itemsScrollRect;
    [SerializeField] private Transform itemsGridContainer;
    [SerializeField] private UIItemTileWidget itemTilePrefab;

    [Header("Quantity Options")]
    [SerializeField] private int[] qtyValues = { 1, 16, 32, 64 };

    private DevMenuItemPalette _palette;
    private readonly List<string> _categories = new();
    private int _categoryIndex = 0;
    private int _qtyIndex = 3; // Default 64
    private Sprite _fallbackCubeIcon;
    private readonly Dictionary<byte, ItemData> _runtimeItemDataCache = new();
    private UIObjectPool<UIItemTileWidget> _itemPool;
    private readonly UIFocusGroup _focusGroup = new();
    private readonly StringBuilder _sb = new(32);
    private Action<string> _statusReporter;
    private bool _initialized;

    private string ActiveCategory => (_categoryIndex >= 0 && _categoryIndex < _categories.Count) ? _categories[_categoryIndex] : "ALL";
    private int SelectedGrantAmount => (qtyValues != null && _qtyIndex >= 0 && _qtyIndex < qtyValues.Length) ? qtyValues[_qtyIndex] : 64;

    public void Initialize(Action<string> statusReporter)
    {
        _statusReporter = statusReporter;

        if (!_initialized)
        {
            _initialized = true;
            if (itemTilePrefab != null && itemsGridContainer != null)
                _itemPool = new UIObjectPool<UIItemTileWidget>(itemTilePrefab, itemsGridContainer);

            categoryRow?.ConfigureChoice("Category", StepCategory, () => StepCategory(+1));
            qtyRow?.ConfigureChoice("Quantity", StepQty, () => StepQty(+1));

            _focusGroup.SetLayout(UIFocusGroup.Orientation.Grid, columns: 3, headerRowCount: 2);
            _focusGroup.SetScrollRect(itemsScrollRect);
        }

        RefreshCatalog(preserveFocus: false);
    }

    public void OnTabActivated()
    {
        RefreshCatalog(preserveFocus: false);
        _focusGroup.ResetInputState();
        int startIdx = _focusGroup.Count > 2 ? 2 : 0;
        _focusGroup.FocusIndex(startIdx, scrollToView: false);
    }

    public void TickInput()
    {
        if (Input.GetKeyDown(KeyCode.R))
            StepQty(+1);

        _focusGroup.Tick();
    }

    public void RefreshCatalog(bool preserveFocus = true)
    {
        EnsurePaletteLoaded();
        RefreshCategoryList();
        UpdateHeaderVisuals();
        RebuildItemsGrid(preserveFocus);
    }

    private void StepCategory(int dir)
    {
        if (_categories.Count == 0) return;
        _categoryIndex = (_categoryIndex + dir + _categories.Count) % _categories.Count;
        UpdateHeaderVisuals();
        RebuildItemsGrid(preserveFocus: true);
        _focusGroup.FocusIndex(0, scrollToView: false);
    }

    private void StepQty(int dir)
    {
        if (qtyValues == null || qtyValues.Length == 0) return;
        _qtyIndex = (_qtyIndex + dir + qtyValues.Length) % qtyValues.Length;
        UpdateHeaderVisuals();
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

    private void RefreshCategoryList()
    {
        string prev = ActiveCategory;
        _categories.Clear();

        if (_palette != null)
            _categories.AddRange(_palette.GetCategories());
        else
            _categories.Add("ALL");

        int idx = _categories.FindIndex(c => string.Equals(c, prev, StringComparison.OrdinalIgnoreCase));
        _categoryIndex = idx >= 0 ? idx : 0;
    }

    private void UpdateHeaderVisuals()
    {
        categoryRow?.SetChoiceText(ActiveCategory);

        if (qtyRow != null)
        {
            _sb.Clear();
            _sb.Append('x').Append(SelectedGrantAmount);
            qtyRow.SetChoiceText(_sb);
        }
    }

    private void RebuildItemsGrid(bool preserveFocus)
    {
        if (_itemPool == null) return;

        int prevFocused = _focusGroup.FocusedIndex;
        _itemPool.ReleaseAll();
        _focusGroup.Clear();

        if (categoryRow != null) _focusGroup.AddItem(categoryRow.Focusable);
        if (qtyRow != null) _focusGroup.AddItem(qtyRow.Focusable);

        var entries = _palette != null ? _palette.GetItemsByCategory(ActiveCategory) : new List<DevMenuItemEntry>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry == null) continue;
            var tile = _itemPool.Get();
            tile.Bind(entry, GetCategoryColor(entry.category), e => GrantPaletteItem(e, -1));
            _focusGroup.AddItem(tile.Focusable);
        }

        if (itemsScrollRect != null)
            itemsScrollRect.verticalNormalizedPosition = 1f;

        if (preserveFocus && prevFocused >= 0 && prevFocused < _focusGroup.Count)
            _focusGroup.FocusIndex(prevFocused, scrollToView: false);
    }

    public void GrantPaletteItem(DevMenuItemEntry entry, int amount = -1)
    {
        var invMgr = FindFirstObjectByType<InventoryManager>();
        if (invMgr == null) return;

        int finalAmount = amount > 0 ? amount : (entry.isEntity ? entry.defaultAmount : SelectedGrantAmount);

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
        _sb.Clear();
        _sb.Append('+').Append(amount).Append(' ').Append(itemName);
        _statusReporter?.Invoke(_sb.ToString());
    }

    private Color GetCategoryColor(string category)
    {
        if (string.IsNullOrEmpty(category))
            return theme != null ? theme.borderSubtle : Color.gray;

        string c = category.ToLowerInvariant();
        if (c.Contains("ore")) return theme != null ? theme.actionAccent : new Color(0.984f, 0.749f, 0.141f, 1f);
        if (c.Contains("flora") || c.Contains("leaves") || c.Contains("wood") || c.Contains("log"))
            return theme != null ? theme.successAccent : new Color(0.204f, 0.827f, 0.600f, 1f);
        if (c.Contains("fluid") || c.Contains("water"))
            return theme != null ? theme.primaryAccent : new Color(0.220f, 0.741f, 0.973f, 1f);
        if (c.Contains("entit")) return new Color(0.65f, 0.55f, 0.98f, 1f);
        if (c.Contains("terrain") || c.Contains("stone") || c.Contains("dirt") || c.Contains("grass") || c.Contains("sand"))
            return new Color(0.78f, 0.70f, 0.58f, 1f);
        return theme != null ? theme.borderSubtle : Color.gray;
    }
}
