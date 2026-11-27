using TMPro;
using UnityEngine;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Minimalist, keyboard + mouse driven Developer & Creative Menu.
/// Supports Arrow/Enter/Q/E navigation across 4 clean tabs (Flight, Teleport, World, Items).
/// </summary>
public class DevMenuController : UIWindow
{
    public static DevMenuController Instance { get; private set; }

    public enum DevTab { Flight = 0, Teleport = 1, World = 2, Items = 3 }

    private const string DefaultFooterHint = "Up/Down Navigate   Left/Right Adjust   Enter Select   Q/E Tabs   Esc Close";

    [Header("Theme & Navigation")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UITabGroup tabGroup;
    [SerializeField] private UIButton backdropCloseBtn;

    [Header("Tab Views")]
    [SerializeField] private DevFlightTabView flightTab;
    [SerializeField] private DevTeleportTabView teleportTab;
    [SerializeField] private DevWorldTabView worldTab;
    [SerializeField] private DevItemsTabView itemsTab;

    [Header("Window Chrome")]
    [SerializeField] private GameObject flyBadgeObj;
    [SerializeField] private TMP_Text flyBadgeText;
    [SerializeField] private TMP_Text footerText;
    [SerializeField] private UIButtonWidget closeBtn;

    [Header("Update Rate")]
    [Range(0.1f, 1f)]
    [SerializeField] private float statsRefreshInterval = 0.25f;

    private DevTab _currentTab = DevTab.Flight;
    private float _nextStatsTime;
    private float _feedbackClearTime;
    private int _lastToggleFrame = -1;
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

        if (backdropCloseBtn != null)
        {
            var nav = backdropCloseBtn.navigation;
            nav.mode = UnityEngine.UI.Navigation.Mode.None;
            backdropCloseBtn.navigation = nav;
            backdropCloseBtn.onClick.RemoveAllListeners();
            backdropCloseBtn.onClick.AddListener(() => SetMenuOpen(false));
        }

        closeBtn?.BindClick(() => SetMenuOpen(false));

        flightTab?.Initialize();
        teleportTab?.Initialize();
        worldTab?.Initialize(ReportStatus);
        itemsTab?.Initialize(ReportStatus);

        if (tabGroup != null)
        {
            tabGroup.OnTabChanged += HandleTabChanged;
            tabGroup.Initialize((int)DevTab.Flight);
        }

        ResetFooterHint();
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

        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (Input.GetKeyDown(KeyCode.Q) || (shift && Input.GetKeyDown(KeyCode.Tab)))
            tabGroup?.SelectPrevTab();
        else if (Input.GetKeyDown(KeyCode.E) || (!shift && Input.GetKeyDown(KeyCode.Tab)))
            tabGroup?.SelectNextTab();

        TickActiveTabInput();

        if (_feedbackClearTime > 0f && Time.unscaledTime >= _feedbackClearTime)
        {
            _feedbackClearTime = 0f;
            ResetFooterHint();
        }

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
        ResetFooterHint();

        if (_currentTab == DevTab.Flight)
            flightTab?.OnTabActivated();
        else if (_currentTab == DevTab.Teleport)
            teleportTab?.OnTabActivated();
        else if (_currentTab == DevTab.World)
            worldTab?.OnTabActivated();
        else if (_currentTab == DevTab.Items)
            itemsTab?.OnTabActivated();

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
            flightTab?.OnTabActivated();
        else if (_currentTab == DevTab.Teleport)
            teleportTab?.OnTabActivated();
        else if (_currentTab == DevTab.World)
            worldTab?.OnTabActivated();
        else if (_currentTab == DevTab.Items)
            itemsTab?.OnTabActivated();

        UpdateLiveStats();
    }

    private void TickActiveTabInput()
    {
        switch (_currentTab)
        {
            case DevTab.Flight: flightTab?.TickInput(); break;
            case DevTab.Teleport: teleportTab?.TickInput(); break;
            case DevTab.World: worldTab?.TickInput(); break;
            case DevTab.Items: itemsTab?.TickInput(); break;
        }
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

        if (flyBadgeObj != null)
            flyBadgeObj.SetActive(isFlying);
        if (flyBadgeText != null)
            flyBadgeText.text = isFlying ? "Fly On" : string.Empty;
    }

    private void ReportStatus(string message)
    {
        if (footerText != null)
        {
            footerText.text = message;
            footerText.color = theme != null ? theme.successAccent : new Color(0.204f, 0.827f, 0.600f, 1f);
            _feedbackClearTime = Time.unscaledTime + 2.5f;
        }
    }

    private void ResetFooterHint()
    {
        _feedbackClearTime = 0f;
        if (footerText != null)
        {
            footerText.text = DefaultFooterHint;
            footerText.color = theme != null ? theme.textMuted : new Color(0.420f, 0.447f, 0.502f, 1f);
        }
    }

    private void UpdateLiveStats()
    {
        BindPlayer();

        if (_currentTab == DevTab.Teleport)
        {
            var player = _boundPlayer;
            Vector3 pos = player != null ? player.transform.position : Vector3.zero;
            int bx = Mathf.FloorToInt(pos.x);
            int by = Mathf.FloorToInt(pos.y);
            int bz = Mathf.FloorToInt(pos.z);

            var wm = VoxelWorldManager.Instance;
            int chunkW = wm != null && wm.Settings != null ? wm.Settings.chunkWidth : 16;
            int cx = Mathf.FloorToInt((float)bx / chunkW);
            int cz = Mathf.FloorToInt((float)bz / chunkW);

            teleportTab?.RefreshStats(pos, bx, by, bz, cx, cz);
        }
        else if (_currentTab == DevTab.World)
        {
            worldTab?.RefreshStats();
        }
    }

    // Convenience forwarding methods preserved for external callers
    public void ToggleFlightMode() => flightTab?.ToggleFlightMode();
    public void SetFlightVelocity(float speed) => flightTab?.SetFlightVelocity(speed);
    public void TeleportToSafeSurface() => DevTeleportTabView.TeleportToSafeSurface();
    public void TravelToOverworld() => DevTeleportTabView.TravelToOverworld();
    public void TravelToBackrooms() => DevTeleportTabView.TravelToBackrooms();
    public void GrantPaletteItem(DevMenuItemEntry entry, int amount = -1) => itemsTab?.GrantPaletteItem(entry, amount);
}
