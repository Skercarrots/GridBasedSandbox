using System.Text;
using TMPro;
using UnityEngine;

/// <summary>
/// Modular, prefab-driven Developer & Creative Debug Menu.
/// Coordinates window chrome, minimize dock mode, tab switching, and throttled status updates.
/// All UI elements are bound from UI_DevMenu.prefab with zero hardcoded runtime UI creation.
/// </summary>
public class DevMenuController : UIWindow
{
    public static DevMenuController Instance { get; private set; }

    public enum WindowMode { Normal, Minimized }
    public enum DevTab { Flight = 0, Teleport = 1, World = 2, Items = 3 }

    [Header("Theme & Navigation")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UITabGroup tabGroup;

    [Header("Tab Views")]
    [SerializeField] private DevFlightTabView flightTab;
    [SerializeField] private DevTeleportTabView teleportTab;
    [SerializeField] private DevWorldTabView worldTab;
    [SerializeField] private DevItemsTabView itemsTab;

    [Header("Window Chrome")]
    [SerializeField] private GameObject tabsContainer;
    [SerializeField] private GameObject bodyContainer;
    [SerializeField] private GameObject statusBar;
    [SerializeField] private GameObject minimizedBar;
    [SerializeField] private TMP_Text headerFlyBadge;
    [SerializeField] private TMP_Text statusBarText;
    [SerializeField] private TMP_Text miniBarLabel;
    [SerializeField] private UIButtonWidget miniFlyBtn;
    [SerializeField] private UIButtonWidget minimizeBtn;
    [SerializeField] private UIButtonWidget closeBtn;

    [Header("Sizing & Update Rate")]
    [SerializeField] private Vector2 normalSize = new Vector2(580f, 540f);
    [SerializeField] private Vector2 minimizedSize = new Vector2(340f, 42f);
    [Range(0.1f, 1f)]
    [SerializeField] private float statsRefreshInterval = 0.25f;

    private WindowMode _windowMode = WindowMode.Normal;
    private DevTab _currentTab = DevTab.Flight;
    private float _nextStatsTime;
    private int _lastToggleFrame = -1;
    private Vector2 _savedNormalPos = new Vector2(0f, 40f);
    private readonly StringBuilder _statusSb = new StringBuilder(192);
    private PlayerController _boundPlayer;

    protected override void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        base.Awake();

        if (windowRoot != null)
            _savedNormalPos = windowRoot.anchoredPosition;

        minimizeBtn?.BindClick(ToggleMinimize);
        closeBtn?.BindClick(() => SetMenuOpen(false));
        miniFlyBtn?.BindClick(() => flightTab?.ToggleFlightMode());

        flightTab?.Initialize();
        teleportTab?.Initialize();
        worldTab?.Initialize(ReportStatus);
        itemsTab?.Initialize(ReportStatus);

        if (tabGroup != null)
        {
            tabGroup.OnTabChanged += HandleTabChanged;
            tabGroup.Initialize((int)DevTab.Flight);
        }
    }

    private void OnDestroy()
    {
        if (tabGroup != null)
            tabGroup.OnTabChanged -= HandleTabChanged;
        UnbindPlayer();
    }

    private void Update()
    {
        if (!IsOpen) return;

        if (Time.unscaledTime >= _nextStatsTime)
        {
            _nextStatsTime = Time.unscaledTime + statsRefreshInterval;
            UpdateLiveStats();
        }
    }

    protected override void OnAfterOpen()
    {
        BindPlayer();
        RefreshHeaderBadges();
        flightTab?.Refresh();
        if (_currentTab == DevTab.Items)
            itemsTab?.RefreshCatalog();
        _nextStatsTime = 0f;
        UpdateLiveStats();
    }

    public void ToggleMenu()
    {
        if (Time.frameCount == _lastToggleFrame) return;
        _lastToggleFrame = Time.frameCount;
        Toggle();
    }

    public void SetMenuOpen(bool open) => SetOpen(open);

    public void SwitchTab(DevTab tab)
    {
        if (tabGroup != null)
            tabGroup.SelectTab((int)tab);
        else
            HandleTabChanged((int)tab);
    }

    private void HandleTabChanged(int index)
    {
        _currentTab = (DevTab)Mathf.Clamp(index, 0, 3);

        if (_currentTab == DevTab.Flight)
            flightTab?.Refresh();
        else if (_currentTab == DevTab.Items)
            itemsTab?.RefreshCatalog();

        UpdateLiveStats();
    }

    public void ToggleMinimize()
    {
        SetWindowMode(_windowMode == WindowMode.Minimized ? WindowMode.Normal : WindowMode.Minimized);
    }

    public void SetWindowMode(WindowMode mode)
    {
        _windowMode = mode;
        if (windowRoot == null) return;

        bool isMin = mode == WindowMode.Minimized;
        if (isMin)
            _savedNormalPos = windowRoot.anchoredPosition;

        windowRoot.sizeDelta = isMin ? minimizedSize : normalSize;
        if (!isMin)
            windowRoot.anchoredPosition = _savedNormalPos;

        if (tabsContainer != null) tabsContainer.SetActive(!isMin);
        if (bodyContainer != null) bodyContainer.SetActive(!isMin);
        if (statusBar != null) statusBar.SetActive(!isMin);
        if (minimizedBar != null) minimizedBar.SetActive(isMin);

        RefreshHeaderBadges();
    }

    private void BindPlayer()
    {
        var player = PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>();
        if (player == null || player == _boundPlayer) return;

        UnbindPlayer();
        _boundPlayer = player;
        _boundPlayer.OnFlightStateChanged += HandlePlayerFlightChanged;
        _boundPlayer.OnFlySpeedChanged += HandlePlayerSpeedChanged;
    }

    private void UnbindPlayer()
    {
        if (_boundPlayer == null) return;
        _boundPlayer.OnFlightStateChanged -= HandlePlayerFlightChanged;
        _boundPlayer.OnFlySpeedChanged -= HandlePlayerSpeedChanged;
        _boundPlayer = null;
    }

    private void HandlePlayerFlightChanged(bool _) => RefreshHeaderBadges();
    private void HandlePlayerSpeedChanged(float _) => RefreshHeaderBadges();

    private void RefreshHeaderBadges()
    {
        var player = _boundPlayer ?? (PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>());
        bool isFlying = player != null && player.IsFlying;
        float speed = player != null ? player.FlySpeed : 16f;

        if (headerFlyBadge != null)
            headerFlyBadge.text = isFlying ? "<color=#22C55E><b>[FLY ON]</b></color>" : "<color=#64748B>[FLY OFF]</color>";

        if (miniBarLabel != null)
            miniBarLabel.text = $"<color=#38BDF8><b>DEV MENU</b></color> <color=#64748B>|</color> {(isFlying ? "<color=#22C55E>FLY ON</color>" : "<color=#94A3B8>FLY OFF</color>")} <color=#FBBF24>{speed:F0}m/s</color>";

        if (miniFlyBtn != null)
            miniFlyBtn.SetLabel(isFlying ? "<color=#F59E0B><b>FLYING</b></color>" : "<color=#94A3B8>FLY</color>");
    }

    private void ReportStatus(string richTextMessage)
    {
        if (statusBarText != null)
            statusBarText.text = richTextMessage;
    }

    private void UpdateLiveStats()
    {
        BindPlayer();

        var player = _boundPlayer;
        Vector3 pos = player != null ? player.transform.position : Vector3.zero;
        int bx = Mathf.FloorToInt(pos.x);
        int by = Mathf.FloorToInt(pos.y);
        int bz = Mathf.FloorToInt(pos.z);

        var wm = VoxelWorldManager.Instance;
        int chunkW = wm != null && wm.Settings != null ? wm.Settings.chunkWidth : 16;
        int cx = Mathf.FloorToInt((float)bx / chunkW);
        int cz = Mathf.FloorToInt((float)bz / chunkW);

        if (statusBarText != null && _windowMode == WindowMode.Normal)
        {
            _statusSb.Clear();
            _statusSb.Append("<color=#94A3B8>Player:</color> <color=#F1F5F9>")
                     .Append(pos.x.ToString("F1")).Append(", ")
                     .Append(pos.y.ToString("F1")).Append(", ")
                     .Append(pos.z.ToString("F1")).Append("</color>  <color=#64748B>|</color>  ")
                     .Append("<color=#94A3B8>Chunk:</color> <color=#22C55E>[").Append(cx).Append(", ").Append(cz).Append("]</color>  <color=#64748B>|</color>  ")
                     .Append("<color=#64748B>[F1/F4] Menu  [F3] HUD</color>");
            statusBarText.SetText(_statusSb);
        }

        if (_currentTab == DevTab.Teleport)
            teleportTab?.RefreshStats(pos, bx, by, bz, cx, cz);
        else if (_currentTab == DevTab.World)
            worldTab?.RefreshStats();
    }

    // Convenience forwarding methods preserved for external callers
    public void ToggleFlightMode() => flightTab?.ToggleFlightMode();
    public void SetFlightVelocity(float speed) => flightTab?.SetFlightVelocity(speed);
    public void TeleportToSafeSurface() => DevTeleportTabView.TeleportToSafeSurface();
    public void TravelToOverworld() => DevTeleportTabView.TravelToOverworld();
    public void TravelToBackrooms() => DevTeleportTabView.TravelToBackrooms();
    public void GrantPaletteItem(DevMenuItemEntry entry, int amount = -1) => itemsTab?.GrantPaletteItem(entry, amount);
}
