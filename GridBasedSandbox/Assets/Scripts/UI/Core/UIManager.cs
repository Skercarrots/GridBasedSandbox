using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Central coordinator for all modular non-inventory UI windows.
/// Handles hotkeys, Escape stack closing, sorting order, GameState sync, and cursor locking.
/// Auto-instantiates from Resources/UI/UIRoot prefab if not present in the scene.
/// </summary>
public class UIManager : MonoBehaviour
{
    public static UIManager Instance { get; private set; }

    /// <summary>Frame number when UIManager consumed an Escape key press so PlayerController avoids unlocking on the same frame.</summary>
    public static int LastEscapeConsumedFrame { get; private set; } = -1;

    private const string UIRootResourcePath = "UI/UIRoot";

    [Header("Theme")]
    [SerializeField] private UITheme theme;

    [Header("Managed Windows")]
    [SerializeField] private VoxelDebugHUD debugHud;
    [SerializeField] private VoxelMapController worldMap;
    [SerializeField] private DevMenuController devMenu;
    [SerializeField] private InGameIDEController pythonIde;
    [SerializeField] private List<UIWindow> windows = new();

    private readonly List<UIWindow> _openOrder = new();
    private int _nextDynamicOrder = 1000;

    public UITheme Theme => theme;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoInitialize()
    {
        if (FindFirstObjectByType<UIManager>() != null)
            return;

        GameObject prefab = Resources.Load<GameObject>(UIRootResourcePath);
        if (prefab == null)
        {
            Debug.LogWarning($"[UIManager] Could not find '{UIRootResourcePath}' in Resources. Run Tools > UI > Build Modular UI Assets & Prefabs.");
            return;
        }

        GameObject instance = Instantiate(prefab);
        instance.name = "UIRoot";
        DontDestroyOnLoad(instance);
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        RegisterKnownWindows();
        EnsureEventSystemExists();
    }

    private void Start()
    {
        for (int i = 0; i < windows.Count; i++)
        {
            if (windows[i] != null)
                windows[i].InitializeVisibility();
        }

        SyncGlobalStateAndCursor();
    }

    private void Update()
    {
        bool typingInInput = IsTextInputFocused();

        if (!typingInInput)
        {
            if (Input.GetKeyDown(KeyCode.F3))
                debugHud?.Toggle();

            if (Input.GetKeyDown(KeyCode.F1) || Input.GetKeyDown(KeyCode.F4))
                devMenu?.Toggle();

            if (Input.GetKeyDown(KeyCode.M))
                worldMap?.Toggle();

            if (Input.GetKeyDown(KeyCode.BackQuote) || Input.GetKeyDown(KeyCode.Quote))
                pythonIde?.Toggle();
        }

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            HandleEscapePressed();
        }
    }

    private void HandleEscapePressed()
    {
        if (pythonIde != null && pythonIde.IsOpen && pythonIde.TryConsumeEscape())
        {
            LastEscapeConsumedFrame = Time.frameCount;
            return;
        }

        for (int i = _openOrder.Count - 1; i >= 0; i--)
        {
            UIWindow win = _openOrder[i];
            if (win != null && win.IsOpen && win.CloseOnEscape)
            {
                win.Close();
                LastEscapeConsumedFrame = Time.frameCount;
                return;
            }
        }
    }

    public void RegisterWindow(UIWindow window)
    {
        if (window != null && !windows.Contains(window))
            windows.Add(window);
    }

    public void NotifyWindowStateChanged(UIWindow window)
    {
        if (window == null) return;

        _openOrder.Remove(window);
        if (window.IsOpen)
        {
            _openOrder.Add(window);
            ApplyTopOrder(window);
        }

        SyncGlobalStateAndCursor();
    }

    public void BringToFront(UIWindow window)
    {
        if (window == null) return;

        if (window.IsOpen)
        {
            _openOrder.Remove(window);
            _openOrder.Add(window);
        }

        ApplyTopOrder(window);
    }

    private void ApplyTopOrder(UIWindow window)
    {
        // Keep overlay HUDs (like F3 DebugHUD at 30000) above modal windows
        if (window.BaseSortingOrder >= 30000)
        {
            window.SetSortingOrder(window.BaseSortingOrder);
            return;
        }

        _nextDynamicOrder = Mathf.Clamp(_nextDynamicOrder + 10, 1000, 29000);
        if (_nextDynamicOrder >= 28900)
            CompactSortingOrders();

        window.SetSortingOrder(_nextDynamicOrder);
    }

    private void CompactSortingOrders()
    {
        int order = 1000;
        for (int i = 0; i < _openOrder.Count; i++)
        {
            var w = _openOrder[i];
            if (w == null || w.BaseSortingOrder >= 30000) continue;
            order += 10;
            w.SetSortingOrder(order);
        }
        _nextDynamicOrder = order;
    }

    private void SyncGlobalStateAndCursor()
    {
        GameState.IsIDEOpen = pythonIde != null && pythonIde.SuppressesGameplayNow;
        GameState.IsDevMenuOpen = devMenu != null && devMenu.SuppressesGameplayNow;

        bool needsCursor = false;
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w != null && w.NeedsCursorNow)
            {
                needsCursor = true;
                break;
            }
        }

        if (needsCursor)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    private void RegisterKnownWindows()
    {
        if (debugHud == null) debugHud = GetComponentInChildren<VoxelDebugHUD>(true);
        if (worldMap == null) worldMap = GetComponentInChildren<VoxelMapController>(true);
        if (devMenu == null) devMenu = GetComponentInChildren<DevMenuController>(true);
        if (pythonIde == null) pythonIde = GetComponentInChildren<InGameIDEController>(true);

        RegisterWindow(debugHud);
        RegisterWindow(worldMap);
        RegisterWindow(devMenu);
        RegisterWindow(pythonIde);

        var childWindows = GetComponentsInChildren<UIWindow>(true);
        for (int i = 0; i < childWindows.Length; i++)
            RegisterWindow(childWindows[i]);
    }

    private static bool IsTextInputFocused()
    {
        if (EventSystem.current == null) return false;
        GameObject selected = EventSystem.current.currentSelectedGameObject;
        if (selected == null) return false;
        TMP_InputField input = selected.GetComponent<TMP_InputField>();
        return input != null && input.isFocused;
    }

    private static void EnsureEventSystemExists()
    {
        if (FindFirstObjectByType<EventSystem>() != null) return;

        GameObject esGo = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        DontDestroyOnLoad(esGo);
    }
}
