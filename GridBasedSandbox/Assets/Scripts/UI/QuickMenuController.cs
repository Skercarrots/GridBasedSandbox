using UnityEngine;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Minimalist Escape Quick Menu hub giving instant keyboard + mouse access
/// to Resume, Dev Tools, Code Editor, Minimap toggle, and Debug HUD toggle.
/// </summary>
public class QuickMenuController : UIWindow
{
    public static QuickMenuController Instance { get; private set; }

    [Header("Theme & Backdrop")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UIButton backdropCloseBtn;

    [Header("Menu Rows")]
    [SerializeField] private UIRowWidget resumeRow;
    [SerializeField] private UIRowWidget devToolsRow;
    [SerializeField] private UIRowWidget codeEditorRow;
    [SerializeField] private UIRowWidget minimapRow;
    [SerializeField] private UIRowWidget debugHudRow;

    private readonly UIFocusGroup _focusGroup = new();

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
            backdropCloseBtn.onClick.AddListener(Close);
        }

        resumeRow?.ConfigureAction("Resume", "Esc", Close);
        devToolsRow?.ConfigureAction("Dev Tools", "F1", OpenDevTools);
        codeEditorRow?.ConfigureAction("Code Editor", "`", OpenCodeEditor);
        minimapRow?.ConfigureToggle("Minimap", ToggleMinimap, "M");
        debugHudRow?.ConfigureToggle("Debug HUD", ToggleDebugHud, "F3");

        _focusGroup.SetLayout(UIFocusGroup.Orientation.Vertical);
        _focusGroup.AddItem(resumeRow != null ? resumeRow.Focusable : null);
        _focusGroup.AddItem(devToolsRow != null ? devToolsRow.Focusable : null);
        _focusGroup.AddItem(codeEditorRow != null ? codeEditorRow.Focusable : null);
        _focusGroup.AddItem(minimapRow != null ? minimapRow.Focusable : null);
        _focusGroup.AddItem(debugHudRow != null ? debugHudRow.Focusable : null);
    }

    protected override void OnAfterOpen()
    {
        RefreshOverlayToggles();
        _focusGroup.ResetInputState();
        _focusGroup.FocusIndex(0, scrollToView: false);
    }

    private void Update()
    {
        if (!IsOpen) return;
        _focusGroup.Tick();
    }

    public void RefreshOverlayToggles()
    {
        bool mapOpen = VoxelMapController.Instance != null && VoxelMapController.Instance.IsOpen;
        bool hudOpen = VoxelDebugHUD.Instance != null && VoxelDebugHUD.Instance.IsOpen;

        minimapRow?.SetToggleVisual(mapOpen, "On", "Off");
        debugHudRow?.SetToggleVisual(hudOpen, "On", "Off");
    }

    private void OpenDevTools()
    {
        Close();
        DevMenuController.Instance?.Open();
    }

    private void OpenCodeEditor()
    {
        Close();
        InGameIDEController.Instance?.Open();
    }

    private void ToggleMinimap()
    {
        VoxelMapController.Instance?.ToggleMap();
        RefreshOverlayToggles();
    }

    private void ToggleDebugHud()
    {
        VoxelDebugHUD.Instance?.Toggle();
        if (VoxelDebugHUD.Instance != null)
            RobotDebugOverlay.SetGlobalOverlayEnabled(VoxelDebugHUD.Instance.IsOpen);
        RefreshOverlayToggles();
    }
}
