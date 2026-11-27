using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lightweight reusable UI object pool to avoid Destroy/Instantiate churn on dynamic grids, tabs, and lists.
/// </summary>
public class UIObjectPool<T> where T : Component
{
    private readonly T _template;
    private readonly Transform _parent;
    private readonly List<T> _all = new();
    private int _activeCount;

    public IReadOnlyList<T> Items => _all;
    public int ActiveCount => _activeCount;

    public UIObjectPool(T template, Transform parent)
    {
        _template = template;
        _parent = parent;

        // If template is an in-scene disabled placeholder inside parent, keep it hidden
        if (_template != null && _template.gameObject.scene.IsValid())
            _template.gameObject.SetActive(false);
    }

    public T Get()
    {
        T item;
        if (_activeCount < _all.Count)
        {
            item = _all[_activeCount];
        }
        else
        {
            item = Object.Instantiate(_template, _parent, false);
            _all.Add(item);
        }

        if (!item.gameObject.activeSelf)
            item.gameObject.SetActive(true);
        item.transform.SetSiblingIndex(_activeCount);
        _activeCount++;
        return item;
    }

    public void ReleaseAll()
    {
        for (int i = 0; i < _activeCount; i++)
        {
            if (_all[i] != null && _all[i].gameObject.activeSelf)
                _all[i].gameObject.SetActive(false);
        }
        _activeCount = 0;
    }
}
