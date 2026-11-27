using UnityEngine;

/// <summary>
/// Base class for modular prefab-driven UI windows.
/// Uses a dedicated nested Canvas per window for UGUI batch isolation and
/// activates/deactivates its windowRoot so closed windows incur zero Update/render overhead.
/// </summary>
public abstract class UIWindow : MonoBehaviour
{
    [Header("Window Identity & Behavior")]
    [SerializeField] protected string windowId;
    [SerializeField] protected bool startsOpen = false;
    [SerializeField] protected bool blocksGameplayInput = false;
    [SerializeField] protected bool requiresCursor = false;
    [SerializeField] protected bool closeOnEscape = true;
    [SerializeField] protected int baseSortingOrder = 1000;

    [Header("Window Components")]
    [SerializeField] protected Canvas windowCanvas;
    [SerializeField] protected CanvasGroup canvasGroup;
    [SerializeField] protected RectTransform windowRoot;

    private bool _isOpen;
    private bool _initialized;

    public string WindowId => string.IsNullOrEmpty(windowId) ? gameObject.name : windowId;
    public bool IsOpen => _isOpen;
    public bool BlocksGameplayInput => blocksGameplayInput;
    public bool RequiresCursor => requiresCursor;
    public bool CloseOnEscape => closeOnEscape;
    public int BaseSortingOrder => baseSortingOrder;
    public RectTransform WindowRoot => windowRoot != null ? windowRoot : transform as RectTransform;

    public virtual bool SuppressesGameplayNow => _isOpen && blocksGameplayInput;
    public virtual bool NeedsCursorNow => _isOpen && requiresCursor;

    protected virtual void Awake()
    {
        if (windowCanvas == null)
            windowCanvas = GetComponent<Canvas>();
        if (canvasGroup == null && windowRoot != null)
            canvasGroup = windowRoot.GetComponent<CanvasGroup>();
        if (windowRoot == null)
            windowRoot = transform as RectTransform;
    }

    /// <summary>
    /// Syncs initial visibility once on startup without fighting an explicit SetOpen call.
    /// </summary>
    public void InitializeVisibility()
    {
        if (_initialized) return;
        SetOpen(startsOpen, notifyManager: false);
    }

    public void Open() => SetOpen(true);

    public void Close() => SetOpen(false);

    public void Toggle() => SetOpen(!_isOpen);

    public void SetOpen(bool open, bool notifyManager = true)
    {
        if (_initialized && _isOpen == open) return;
        _initialized = true;

        if (open)
            OnBeforeOpen();
        else
            OnBeforeClose();

        _isOpen = open;

        GameObject targetGo = windowRoot != null ? windowRoot.gameObject : gameObject;
        if (targetGo != gameObject)
        {
            targetGo.SetActive(open);
        }
        else if (canvasGroup != null)
        {
            canvasGroup.alpha = open ? 1f : 0f;
            canvasGroup.interactable = open;
            canvasGroup.blocksRaycasts = open;
        }

        if (windowCanvas != null)
            windowCanvas.enabled = open;

        if (open)
            OnAfterOpen();
        else
            OnAfterClose();

        if (notifyManager && UIManager.Instance != null)
            UIManager.Instance.NotifyWindowStateChanged(this);
    }

    public void BringToFront()
    {
        if (UIManager.Instance != null)
            UIManager.Instance.BringToFront(this);
    }

    public void SetSortingOrder(int order)
    {
        if (windowCanvas != null)
        {
            windowCanvas.overrideSorting = true;
            windowCanvas.sortingOrder = order;
        }
    }

    protected virtual void OnBeforeOpen() { }
    protected virtual void OnAfterOpen() { }
    protected virtual void OnBeforeClose() { }
    protected virtual void OnAfterClose() { }
}
