using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Deterministic keyboard (arrows + Enter/Space) and mouse hover focus controller.
/// Supports vertical lists, horizontal action bars, and 2D grids with optional header rows.
/// </summary>
public class UIFocusGroup
{
    public enum Orientation
    {
        Vertical,
        Horizontal,
        Grid
    }

    private const float InitialRepeatDelay = 0.32f;
    private const float RepeatInterval = 0.075f;

    private struct KeyRepeatState
    {
        public bool wasHeld;
        public float nextRepeatTime;

        public void Reset()
        {
            wasHeld = false;
            nextRepeatTime = 0f;
        }
    }

    private readonly List<UIFocusableItem> _items = new();
    private Orientation _orientation = Orientation.Vertical;
    private int _columns = 1;
    private int _headerRowCount = 0;
    private ScrollRect _scrollRect;
    private int _focusedIndex = -1;
    private bool _visualsActive = true;
    private bool _allowSpaceSubmit = true;
    private Vector3 _lastMousePos;
    private bool _mousePosInitialized;
    private bool _requireFreshKeyPress;

    private KeyRepeatState _upState;
    private KeyRepeatState _downState;
    private KeyRepeatState _leftState;
    private KeyRepeatState _rightState;

    public int FocusedIndex => _focusedIndex;
    public int Count => _items.Count;

    public bool AllowSpaceSubmit
    {
        get => _allowSpaceSubmit;
        set => _allowSpaceSubmit = value;
    }

    public void SetLayout(Orientation orientation, int columns = 1, int headerRowCount = 0)
    {
        _orientation = orientation;
        _columns = Mathf.Max(1, columns);
        _headerRowCount = Mathf.Max(0, headerRowCount);
    }

    public void SetScrollRect(ScrollRect scrollRect)
    {
        _scrollRect = scrollRect;
    }

    public void Clear()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item != null)
            {
                item.OnPointerHovered -= HandlePointerHovered;
                item.SetFocused(false);
            }
        }
        _items.Clear();
        _focusedIndex = -1;
    }

    public void AddItem(UIFocusableItem item)
    {
        if (item == null) return;
        item.OnPointerHovered -= HandlePointerHovered;
        item.OnPointerHovered += HandlePointerHovered;
        item.SetFocused(false);
        _items.Add(item);
    }

    public void SetItems(IReadOnlyList<UIFocusableItem> items)
    {
        Clear();
        if (items == null) return;
        for (int i = 0; i < items.Count; i++)
            AddItem(items[i]);
    }

    public void ResetInputState()
    {
        _upState.Reset();
        _downState.Reset();
        _leftState.Reset();
        _rightState.Reset();
        _lastMousePos = Input.mousePosition;
        _mousePosInitialized = true;
        _requireFreshKeyPress = true;
    }

    public void SetVisualsActive(bool active)
    {
        if (_visualsActive == active) return;
        _visualsActive = active;
        if (_focusedIndex >= 0 && _focusedIndex < _items.Count && _items[_focusedIndex] != null)
            _items[_focusedIndex].SetFocused(active);
    }

    public void FocusIndex(int index, bool scrollToView = true)
    {
        if (_items.Count == 0)
        {
            _focusedIndex = -1;
            return;
        }

        int clamped = Mathf.Clamp(index, 0, _items.Count - 1);
        int resolved = FindNearestActiveIndex(clamped, 1);
        if (resolved < 0)
        {
            _focusedIndex = -1;
            return;
        }

        if (_focusedIndex >= 0 && _focusedIndex < _items.Count && _items[_focusedIndex] != null && _focusedIndex != resolved)
            _items[_focusedIndex].SetFocused(false);

        _focusedIndex = resolved;
        var target = _items[_focusedIndex];
        if (target != null)
        {
            target.SetFocused(_visualsActive);
            if (scrollToView && _scrollRect != null && _focusedIndex >= _headerRowCount)
                EnsureVisible(target.RectTransform);
        }
    }

    public void Tick()
    {
        if (_items.Count == 0) return;

        if (!_mousePosInitialized)
        {
            _lastMousePos = Input.mousePosition;
            _mousePosInitialized = true;
        }

        if (_focusedIndex < 0 || _focusedIndex >= _items.Count || !IsItemActive(_focusedIndex))
            FocusIndex(0, scrollToView: false);

        if (_requireFreshKeyPress)
        {
            bool anyNavHeld = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.DownArrow) ||
                              Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow) ||
                              Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter) ||
                              (_allowSpaceSubmit && Input.GetKey(KeyCode.Space));
            if (!anyNavHeld)
                _requireFreshKeyPress = false;
            else
            {
                _lastMousePos = Input.mousePosition;
                return;
            }
        }

        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool up = CheckRepeat(KeyCode.UpArrow, ref _upState);
        bool down = CheckRepeat(KeyCode.DownArrow, ref _downState);
        bool left = CheckRepeat(KeyCode.LeftArrow, ref _leftState);
        bool right = CheckRepeat(KeyCode.RightArrow, ref _rightState);

        switch (_orientation)
        {
            case Orientation.Vertical:
                if (up) MoveVertical(-1);
                if (down) MoveVertical(+1);
                if (left) StepFocused(-1, shift);
                if (right) StepFocused(+1, shift);
                break;

            case Orientation.Horizontal:
                if (left) MoveVertical(-1);
                if (right) MoveVertical(+1);
                break;

            case Orientation.Grid:
                HandleGridNavigation(up, down, left, right, shift);
                break;
        }

        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) ||
            (_allowSpaceSubmit && Input.GetKeyDown(KeyCode.Space)))
        {
            if (_focusedIndex >= 0 && _focusedIndex < _items.Count && IsItemActive(_focusedIndex))
                _items[_focusedIndex].TriggerSubmit();
        }

        _lastMousePos = Input.mousePosition;
    }

    private void HandleGridNavigation(bool up, bool down, bool left, bool right, bool shift)
    {
        if (_focusedIndex < 0) return;

        bool inHeader = _focusedIndex < _headerRowCount;
        int gridCount = _items.Count - _headerRowCount;

        if (inHeader)
        {
            if (up)
            {
                if (_focusedIndex > 0)
                    FocusIndex(_focusedIndex - 1);
            }
            else if (down)
            {
                if (_focusedIndex + 1 < _headerRowCount)
                    FocusIndex(_focusedIndex + 1);
                else if (gridCount > 0)
                    FocusIndex(_headerRowCount);
            }

            if (left) StepFocused(-1, shift);
            if (right) StepFocused(+1, shift);
            return;
        }

        if (gridCount <= 0) return;

        int gridIdx = _focusedIndex - _headerRowCount;

        if (left)
        {
            if (gridIdx > 0)
                FocusIndex(_headerRowCount + gridIdx - 1);
        }
        else if (right)
        {
            if (gridIdx + 1 < gridCount)
                FocusIndex(_headerRowCount + gridIdx + 1);
        }

        if (up)
        {
            int targetGridIdx = gridIdx - _columns;
            if (targetGridIdx >= 0)
                FocusIndex(_headerRowCount + targetGridIdx);
            else if (_headerRowCount > 0)
                FocusIndex(_headerRowCount - 1);
        }
        else if (down)
        {
            int targetGridIdx = gridIdx + _columns;
            if (targetGridIdx < gridCount)
            {
                FocusIndex(_headerRowCount + targetGridIdx);
            }
            else
            {
                // If not in the last row, jump to last item in grid
                int currentRow = gridIdx / _columns;
                int lastRow = (gridCount - 1) / _columns;
                if (currentRow < lastRow)
                    FocusIndex(_headerRowCount + gridCount - 1);
            }
        }
    }

    private void MoveVertical(int delta)
    {
        if (_items.Count == 0) return;

        int start = _focusedIndex < 0 ? 0 : _focusedIndex;
        for (int step = 1; step <= _items.Count; step++)
        {
            int candidate = (start + delta * step + _items.Count * 4) % _items.Count;
            if (IsItemActive(candidate))
            {
                FocusIndex(candidate);
                return;
            }
        }
    }

    private void StepFocused(int dir, bool fast)
    {
        if (_focusedIndex >= 0 && _focusedIndex < _items.Count && IsItemActive(_focusedIndex))
        {
            var item = _items[_focusedIndex];
            if (item.HandlesHorizontal)
                item.TriggerHorizontal(dir, fast);
        }
    }

    private int FindNearestActiveIndex(int start, int dir)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            int idx = (start + i * dir + _items.Count * 4) % _items.Count;
            if (IsItemActive(idx)) return idx;
        }
        return -1;
    }

    private bool IsItemActive(int idx)
    {
        return idx >= 0 && idx < _items.Count && _items[idx] != null && _items[idx].gameObject.activeInHierarchy;
    }

    private void HandlePointerHovered(UIFocusableItem item)
    {
        if (!_visualsActive || item == null) return;

        // Only move focus when the mouse actually moved, so a resting cursor never fights arrow keys.
        bool moved = (Input.mousePosition - _lastMousePos).sqrMagnitude > 1f;
        if (!moved && !Input.GetMouseButton(0)) return;

        int idx = _items.IndexOf(item);
        if (idx >= 0 && idx != _focusedIndex)
            FocusIndex(idx, scrollToView: false);
    }

    private static bool CheckRepeat(KeyCode key, ref KeyRepeatState state)
    {
        if (Input.GetKeyDown(key))
        {
            state.wasHeld = true;
            state.nextRepeatTime = Time.unscaledTime + InitialRepeatDelay;
            return true;
        }

        if (Input.GetKey(key))
        {
            if (!state.wasHeld)
            {
                state.wasHeld = true;
                state.nextRepeatTime = Time.unscaledTime + InitialRepeatDelay;
                return false;
            }

            if (Time.unscaledTime >= state.nextRepeatTime)
            {
                state.nextRepeatTime = Time.unscaledTime + RepeatInterval;
                return true;
            }
        }
        else
        {
            state.wasHeld = false;
        }

        return false;
    }

    private void EnsureVisible(RectTransform itemRt)
    {
        if (itemRt == null || _scrollRect == null) return;

        RectTransform viewport = _scrollRect.viewport != null ? _scrollRect.viewport : _scrollRect.transform as RectTransform;
        RectTransform content = _scrollRect.content;
        if (viewport == null || content == null) return;

        float viewHeight = viewport.rect.height;
        float contentHeight = content.rect.height;
        if (contentHeight <= viewHeight + 1f) return;

        // Item local rect inside content (content pivot is top=1, anchoredPosition.y >= 0)
        Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(content, itemRt);
        float itemTop = -bounds.max.y;
        float itemBottom = -bounds.min.y;
        float pad = 6f;

        float scrollY = content.anchoredPosition.y;
        if (itemTop - pad < scrollY)
            scrollY = Mathf.Max(0f, itemTop - pad);
        else if (itemBottom + pad > scrollY + viewHeight)
            scrollY = itemBottom + pad - viewHeight;

        float maxScroll = Mathf.Max(0f, contentHeight - viewHeight);
        content.anchoredPosition = new Vector2(content.anchoredPosition.x, Mathf.Clamp(scrollY, 0f, maxScroll));
    }
}
