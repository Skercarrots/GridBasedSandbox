using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Event-driven drag handler for window header bars.
/// Brings the owning window to front on pointer down and clamps drag within parent bounds.
/// </summary>
public class UIDraggableWindow : MonoBehaviour, IPointerDownHandler, IBeginDragHandler, IDragHandler
{
    [SerializeField] private RectTransform targetWindow;
    [SerializeField] private UIWindow ownerWindow;
    [SerializeField] private bool clampToParent = true;

    private bool _dragEnabled = true;
    private Vector2 _pointerOffset;
    private RectTransform _parentRect;

    public bool DragEnabled
    {
        get => _dragEnabled;
        set => _dragEnabled = value;
    }

    private void Awake()
    {
        if (ownerWindow == null)
            ownerWindow = GetComponentInParent<UIWindow>();
        if (targetWindow == null && ownerWindow != null)
            targetWindow = ownerWindow.WindowRoot;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        ownerWindow?.BringToFront();
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (!_dragEnabled || targetWindow == null) return;

        _parentRect = targetWindow.parent as RectTransform;
        if (_parentRect == null) return;

        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _parentRect, eventData.position, eventData.pressEventCamera, out Vector2 localPointer))
        {
            _pointerOffset = targetWindow.anchoredPosition - localPointer;
        }
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!_dragEnabled || targetWindow == null) return;
        if (_parentRect == null)
            _parentRect = targetWindow.parent as RectTransform;
        if (_parentRect == null) return;

        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _parentRect, eventData.position, eventData.pressEventCamera, out Vector2 localPointer))
            return;

        Vector2 desired = localPointer + _pointerOffset;

        if (clampToParent)
        {
            Rect parentBounds = _parentRect.rect;
            Vector2 halfSize = targetWindow.rect.size * 0.5f;
            float margin = 40f;
            float minX = parentBounds.xMin - halfSize.x + margin;
            float maxX = parentBounds.xMax + halfSize.x - margin;
            float minY = parentBounds.yMin - halfSize.y + margin;
            float maxY = parentBounds.yMax + halfSize.y - margin;

            desired.x = Mathf.Clamp(desired.x, minX, maxX);
            desired.y = Mathf.Clamp(desired.y, minY, maxY);
        }

        targetWindow.anchoredPosition = desired;
    }
}
