using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Minimalist, single-script In-Game Python IDE Controller.
/// Operates cleanly on main.py with two-mode keyboard navigation:
/// Edit Mode (typing) <-> Action Bar Mode (Esc once -> Left/Right + Enter, Esc again -> Close).
/// </summary>
public class InGameIDEController : UIWindow
{
    public static InGameIDEController Instance { get; private set; }

    private const string ScriptFileName = "main.py";
    private const string EditModeHint = "F5 Run   F6 Stop   Ctrl+S Save   Ctrl+` Output   Esc Action Bar";
    private const string ActionBarHint = "Left/Right Select   Enter Activate   Down Edit Code   Esc Close";

    [Header("Core References")]
    [Tooltip("Active ScriptRunner executing the code")]
    public ScriptRunner runner;

    [Header("Theme & Backdrop")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UIButton backdropCloseBtn;

    [Header("Header Controls")]
    [SerializeField] private Image statusDot;
    [SerializeField] private TMP_Text headerTitleText;
    [SerializeField] private UIButtonWidget runButton;
    [SerializeField] private UIButtonWidget stopButton;
    [SerializeField] private UIButtonWidget logButton;
    [SerializeField] private UIButtonWidget closeButton;

    [Header("Editor & Console")]
    [SerializeField] private RectTransform editorBodyRect;
    [SerializeField] private IDECodeEditor codeEditor;
    [SerializeField] private IDEConsole console;
    [SerializeField] private TMP_InputField codeInputField;

    [Header("Bottom Console Drawer")]
    [SerializeField] private RectTransform bottomDrawerRect;
    [SerializeField] private UIButton previewBarButton;
    [SerializeField] private TMP_Text bottomPreviewText;
    [SerializeField] private TMP_Text drawerChevronText;
    [SerializeField] private GameObject consoleContentPanel;
    [SerializeField] private UIButtonWidget clearConsoleButton;
    [SerializeField] private TMP_Text footerHintText;

    private readonly UIFocusGroup _actionBarFocus = new();
    private readonly StringBuilder _titleSb = new(64);
    private bool _isConsoleDrawerExpanded;
    private bool _lastRunningState;
    private bool _isDirty;
    private bool _inActionBarMode;
    private int _focusInputOnFrame = -1;

    public TMP_InputField CodeInputField => codeInputField != null ? codeInputField : (codeEditor != null ? codeEditor.InputField : null);

    protected override void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        base.Awake();

        BindControls();
        LoadSingleScript();
    }

    private void OnDestroy()
    {
        if (codeEditor != null)
        {
            codeEditor.OnRunShortcut -= RunCode;
            codeEditor.OnStopShortcut -= StopCode;
            codeEditor.OnSaveShortcut -= SaveCurrentScript;
            codeEditor.OnToggleConsoleShortcut -= ToggleConsoleDrawer;
            codeEditor.OnContentChanged -= HandleEditorContentChanged;
        }

        if (console != null)
            console.OnNewMessage -= HandleConsoleNewMessage;
    }

    private void Update()
    {
        if (!IsOpen) return;

        if (_focusInputOnFrame >= 0 && Time.frameCount >= _focusInputOnFrame)
        {
            _focusInputOnFrame = -1;
            var fi = CodeInputField;
            if (fi != null && !_inActionBarMode)
            {
                EventSystem.current?.SetSelectedGameObject(fi.gameObject);
                fi.ActivateInputField();
            }
        }

        UpdateRunStateVisuals();

        var input = CodeInputField;
        if (_inActionBarMode)
        {
            if (input != null && input.isFocused)
            {
                EnterEditMode(focusField: false);
                return;
            }

            if (Input.GetKeyDown(KeyCode.DownArrow))
            {
                EnterEditMode(focusField: true);
                return;
            }

            HandleGlobalShortcutsInActionMode();
            _actionBarFocus.Tick();
        }
    }

    private void BindControls()
    {
        if (backdropCloseBtn != null)
        {
            var nav = backdropCloseBtn.navigation;
            nav.mode = Navigation.Mode.None;
            backdropCloseBtn.navigation = nav;
            backdropCloseBtn.onClick.RemoveAllListeners();
            backdropCloseBtn.onClick.AddListener(Close);
        }

        runButton?.BindClick(RunCode);
        stopButton?.BindClick(StopCode);
        logButton?.BindClick(ToggleConsoleDrawer);
        closeButton?.BindClick(Close);
        clearConsoleButton?.BindClick(() => console?.Clear());

        if (previewBarButton != null)
        {
            var nav = previewBarButton.navigation;
            nav.mode = Navigation.Mode.None;
            previewBarButton.navigation = nav;
            previewBarButton.onClick.RemoveAllListeners();
            previewBarButton.onClick.AddListener(ToggleConsoleDrawer);
        }

        _actionBarFocus.SetLayout(UIFocusGroup.Orientation.Horizontal);
        _actionBarFocus.AllowSpaceSubmit = true;

        WireActionBarButton(runButton);
        WireActionBarButton(stopButton);
        WireActionBarButton(logButton);
        WireActionBarButton(closeButton);
        _actionBarFocus.SetVisualsActive(false);

        if (codeEditor != null)
        {
            codeEditor.OnRunShortcut += RunCode;
            codeEditor.OnStopShortcut += StopCode;
            codeEditor.OnSaveShortcut += SaveCurrentScript;
            codeEditor.OnToggleConsoleShortcut += ToggleConsoleDrawer;
            codeEditor.OnContentChanged += HandleEditorContentChanged;
        }

        if (console != null)
            console.OnNewMessage += HandleConsoleNewMessage;

        if (consoleContentPanel != null)
            consoleContentPanel.SetActive(false);
    }

    private void WireActionBarButton(UIButtonWidget btn)
    {
        if (btn == null || btn.Focusable == null) return;
        btn.Focusable.OnFocusVisualChanged += focused => btn.SetFocused(focused, theme);
        _actionBarFocus.AddItem(btn.Focusable);
    }

    private void HandleGlobalShortcutsInActionMode()
    {
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        if (Input.GetKeyDown(KeyCode.F5) || (ctrl && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))))
        {
            RunCode();
            return;
        }

        if (Input.GetKeyDown(KeyCode.F6) || (shift && Input.GetKeyDown(KeyCode.F5)))
        {
            StopCode();
            return;
        }

        if (ctrl && Input.GetKeyDown(KeyCode.S))
        {
            SaveCurrentScript();
            return;
        }

        if (ctrl && (Input.GetKeyDown(KeyCode.BackQuote) || Input.GetKeyDown(KeyCode.Quote)))
            ToggleConsoleDrawer();
    }

    private void HandleEditorContentChanged(string _)
    {
        if (!_isDirty)
        {
            _isDirty = true;
            UpdateHeaderTitle();
        }
    }

    private void HandleConsoleNewMessage(string msg, bool isError)
    {
        if (bottomPreviewText == null) return;
        string col = isError ? "#F87171" : "#9CA3AF";
        bottomPreviewText.text = $"<color=#6B7280>> </color><color={col}>{msg}</color>";
    }

    // ── Public API (Backward Compatible) ──────────────────────────────────────

    public void OpenFor(ScriptRunner targetRunner)
    {
        runner = targetRunner;
        if (!IsOpen)
            SetIDEOpen(true);
        UpdateHeaderTitle();
    }

    public void ToggleIDE() => Toggle();

    public void SetIDEOpen(bool open) => SetOpen(open);

    public bool TryConsumeEscape()
    {
        if (!_inActionBarMode)
        {
            EnterActionBarMode();
            return true;
        }
        return false;
    }

    protected override void OnAfterOpen()
    {
        EnterEditMode(focusField: true);
        UpdateHeaderTitle();
        UpdateRunStateVisuals(force: true);
    }

    protected override void OnBeforeClose()
    {
        SaveCurrentScript();
        _focusInputOnFrame = -1;
        _inActionBarMode = false;
        _actionBarFocus.SetVisualsActive(false);
    }

    public void RunCode()
    {
        SaveCurrentScript();

        if (runner == null)
            runner = FindAnyObjectByType<ScriptRunner>();

        if (runner != null && codeEditor != null)
        {
            string code = codeEditor.GetText();
            runner.RunScript(code);
            console?.AddLog($"Running '{ScriptFileName}'...", LogType.Log);
        }
        else
        {
            const string msg = "No robot assigned.";
            Debug.LogWarning($"[InGameIDEController] {msg}");
            console?.AddLog(msg, LogType.Error);
        }
    }

    public void StopCode()
    {
        if (runner != null)
        {
            runner.StopScript();
            console?.AddLog("Stopped.", LogType.Warning);
        }
    }

    public void SanitizeText(string currentText) { }

    // ── Single Script Loading & Saving ────────────────────────────────────────

    private void LoadSingleScript()
    {
        string content = ScriptStorageManager.LoadScript(ScriptFileName);
        if (string.IsNullOrEmpty(content))
        {
            content = "# main.py\nprint('Robot ready')\nrobot.move(1)\n";
            ScriptStorageManager.SaveScript(ScriptFileName, content);
        }

        _isDirty = false;
        codeEditor?.SetText(content);
        UpdateHeaderTitle();
    }

    public void SaveCurrentScript()
    {
        if (codeEditor == null) return;

        string content = codeEditor.GetText();
        if (ScriptStorageManager.SaveScript(ScriptFileName, content))
        {
            if (_isDirty)
            {
                _isDirty = false;
                UpdateHeaderTitle();
            }
        }
    }

    // ── Mode Switching & Visuals ──────────────────────────────────────────────

    private void EnterEditMode(bool focusField)
    {
        _inActionBarMode = false;
        _actionBarFocus.SetVisualsActive(false);

        if (focusField)
        {
            EventSystem.current?.SetSelectedGameObject(null);
            _focusInputOnFrame = Time.frameCount + 1;
        }

        if (footerHintText != null)
            footerHintText.text = EditModeHint;
    }

    private void EnterActionBarMode()
    {
        _inActionBarMode = true;

        var input = CodeInputField;
        if (input != null && input.isFocused)
            input.DeactivateInputField();
        EventSystem.current?.SetSelectedGameObject(null);

        _actionBarFocus.ResetInputState();
        _actionBarFocus.SetVisualsActive(true);
        _actionBarFocus.FocusIndex(0, scrollToView: false);

        if (footerHintText != null)
            footerHintText.text = ActionBarHint;
    }

    private void ToggleConsoleDrawer()
    {
        _isConsoleDrawerExpanded = !_isConsoleDrawerExpanded;

        float bottomHeight = _isConsoleDrawerExpanded ? 140f : 28f;
        if (bottomDrawerRect != null)
            bottomDrawerRect.sizeDelta = new Vector2(bottomDrawerRect.sizeDelta.x, bottomHeight);

        if (previewBarButton != null)
            previewBarButton.gameObject.SetActive(!_isConsoleDrawerExpanded);

        if (consoleContentPanel != null)
            consoleContentPanel.SetActive(_isConsoleDrawerExpanded);

        if (drawerChevronText != null)
            drawerChevronText.text = _isConsoleDrawerExpanded ? "v" : "^";

        if (editorBodyRect != null)
            editorBodyRect.offsetMin = new Vector2(editorBodyRect.offsetMin.x, bottomHeight + 22f);
    }

    private void UpdateRunStateVisuals(bool force = false)
    {
        bool isRunning = runner != null && runner.IsScriptRunning;
        if (!force && isRunning == _lastRunningState) return;
        _lastRunningState = isRunning;

        Color actionBg = theme != null ? theme.actionAccent : new Color(0.984f, 0.749f, 0.141f, 1f);
        Color activeRunBg = new Color(1f, 0.80f, 0.30f, 1f);
        Color darkText = theme != null ? theme.actionTextDark : new Color(0.043f, 0.059f, 0.090f, 1f);
        Color dangerBg = theme != null ? theme.dangerAccent : new Color(0.973f, 0.443f, 0.443f, 1f);
        Color darkBtn = theme != null ? theme.buttonBg : new Color(0.086f, 0.110f, 0.149f, 1f);
        Color mutedText = theme != null ? theme.textMuted : new Color(0.420f, 0.447f, 0.502f, 1f);

        runButton?.SetColors(isRunning ? activeRunBg : actionBg, darkText);
        stopButton?.SetColors(isRunning ? dangerBg : darkBtn, isRunning ? Color.white : mutedText);

        if (statusDot != null)
            statusDot.color = isRunning ? actionBg : mutedText;
    }

    private void UpdateHeaderTitle()
    {
        if (headerTitleText == null) return;

        string device = runner != null ? runner.ActiveDeviceName : "Robot";
        _titleSb.Clear();
        _titleSb.Append(ScriptFileName);
        if (_isDirty) _titleSb.Append('*');
        _titleSb.Append("  ·  <color=#6B7280>").Append(device).Append("</color>");
        headerTitleText.SetText(_titleSb);
    }
}
