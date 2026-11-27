using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UIButton = UnityEngine.UI.Button;

/// <summary>
/// Modular, prefab-driven In-Game Python IDE Controller.
/// Uses pooled tab buttons and file items (no Destroy/Instantiate churn on edits),
/// UIDraggableWindow for event-driven dragging, and clean UIWindow visibility management.
/// </summary>
public class InGameIDEController : UIWindow
{
    public static InGameIDEController Instance { get; private set; }

    [Serializable]
    public class ScriptTab
    {
        public string fileName;
        public string content;
        public bool isDirty;
    }

    public enum WindowMode { Normal, Maximized, Minimized }

    [Header("Core References")]
    [Tooltip("Active ScriptRunner executing the code")]
    public ScriptRunner runner;

    [Header("Theme & Dragging")]
    [SerializeField] private UITheme theme;
    [SerializeField] private UIDraggableWindow draggableHeader;

    [Header("Header Controls")]
    [SerializeField] private UIButtonWidget runButton;
    [SerializeField] private UIButtonWidget stopButton;
    [SerializeField] private UIButtonWidget filesButton;
    [SerializeField] private UIButtonWidget logButton;
    [SerializeField] private UIButtonWidget minimizeButton;
    [SerializeField] private UIButtonWidget closeButton;
    [SerializeField] private UIButtonWidget addTabButton;
    [SerializeField] private Transform tabBarContainer;
    [SerializeField] private UITabButtonWidget tabButtonPrefab;
    [SerializeField] private TMP_Text miniBarLabel;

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

    [Header("Saved Files Popover")]
    [SerializeField] private GameObject filesDrawerPanel;
    [SerializeField] private Transform filesListContainer;
    [SerializeField] private UIButtonWidget fileItemPrefab;

    [Header("Window Sizes")]
    [SerializeField] private Vector2 normalSize = new Vector2(560f, 650f);
    [SerializeField] private Vector2 maximizedSize = new Vector2(1680f, 940f);
    [SerializeField] private Vector2 minimizedSize = new Vector2(280f, 40f);

    private WindowMode _windowMode = WindowMode.Normal;
    private Vector2 _savedNormalPos = new Vector2(320f, 0f);
    private bool _isConsoleDrawerExpanded;
    private bool _lastRunningState;

    private readonly List<ScriptTab> _tabs = new();
    private int _activeTabIndex;
    private UIObjectPool<UITabButtonWidget> _tabPool;
    private UIObjectPool<UIButtonWidget> _filePool;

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

        if (windowRoot != null)
            _savedNormalPos = windowRoot.anchoredPosition;

        if (tabButtonPrefab != null && tabBarContainer != null)
            _tabPool = new UIObjectPool<UITabButtonWidget>(tabButtonPrefab, tabBarContainer);

        if (fileItemPrefab != null && filesListContainer != null)
            _filePool = new UIObjectPool<UIButtonWidget>(fileItemPrefab, filesListContainer);

        BindControls();
        InitializeScriptTabs();
    }

    private void OnDestroy()
    {
        if (codeEditor != null)
        {
            codeEditor.OnRunShortcut -= RunCode;
            codeEditor.OnStopShortcut -= StopCode;
            codeEditor.OnSaveShortcut -= SaveCurrentTab;
            codeEditor.OnNewShortcut -= CreateNewTab;
            codeEditor.OnCloseTabShortcut -= CloseActiveTab;
            codeEditor.OnToggleConsoleShortcut -= ToggleConsoleDrawer;
            codeEditor.OnContentChanged -= HandleEditorContentChanged;
        }

        if (console != null)
            console.OnNewMessage -= HandleConsoleNewMessage;
    }

    private void Update()
    {
        if (!IsOpen) return;
        UpdateRunStateVisuals();
    }

    private void BindControls()
    {
        runButton?.BindClick(RunCode);
        stopButton?.BindClick(StopCode);
        filesButton?.BindClick(ToggleFilesMenu);
        logButton?.BindClick(ToggleConsoleDrawer);
        minimizeButton?.BindClick(ToggleMinimize);
        closeButton?.BindClick(ToggleIDE);
        addTabButton?.BindClick(CreateNewTab);
        clearConsoleButton?.BindClick(() => console?.Clear());

        if (previewBarButton != null)
        {
            previewBarButton.onClick.RemoveAllListeners();
            previewBarButton.onClick.AddListener(ToggleConsoleDrawer);
        }

        if (codeEditor != null)
        {
            codeEditor.OnRunShortcut += RunCode;
            codeEditor.OnStopShortcut += StopCode;
            codeEditor.OnSaveShortcut += SaveCurrentTab;
            codeEditor.OnNewShortcut += CreateNewTab;
            codeEditor.OnCloseTabShortcut += CloseActiveTab;
            codeEditor.OnToggleConsoleShortcut += ToggleConsoleDrawer;
            codeEditor.OnContentChanged += HandleEditorContentChanged;
        }

        if (console != null)
            console.OnNewMessage += HandleConsoleNewMessage;

        if (filesDrawerPanel != null)
            filesDrawerPanel.SetActive(false);

        if (consoleContentPanel != null)
            consoleContentPanel.SetActive(false);
    }

    private void HandleEditorContentChanged(string content)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;

        var tab = _tabs[_activeTabIndex];
        tab.content = content;
        if (!tab.isDirty)
        {
            tab.isDirty = true;
            UpdateTabLabelInPlace(_activeTabIndex);
        }
    }

    private void HandleConsoleNewMessage(string msg, bool isError)
    {
        if (bottomPreviewText == null) return;
        string col = isError ? "#F87171" : "#94A3B8";
        bottomPreviewText.text = $"<color=#64748B>> </color><color={col}>{msg}</color>";
    }

    // ── Public API (Backward Compatible) ──────────────────────────────────────

    public void OpenFor(ScriptRunner targetRunner)
    {
        runner = targetRunner;
        if (!IsOpen)
            SetIDEOpen(true);
        UpdateMiniBarLabel();
    }

    public void ToggleIDE() => Toggle();

    public void SetIDEOpen(bool open) => SetOpen(open);

    public bool TryConsumeEscape()
    {
        if (filesDrawerPanel != null && filesDrawerPanel.activeSelf)
        {
            filesDrawerPanel.SetActive(false);
            return true;
        }
        return false;
    }

    protected override void OnAfterOpen()
    {
        if (codeEditor != null && codeEditor.InputField != null && _windowMode != WindowMode.Minimized)
        {
            EventSystem.current?.SetSelectedGameObject(codeEditor.InputField.gameObject);
            codeEditor.InputField.ActivateInputField();
        }
        UpdateMiniBarLabel();
        UpdateRunStateVisuals(force: true);
    }

    protected override void OnBeforeClose()
    {
        SaveCurrentTab();
        if (filesDrawerPanel != null)
            filesDrawerPanel.SetActive(false);
    }

    public void RunCode()
    {
        SaveCurrentTab();

        if (runner == null)
            runner = FindAnyObjectByType<ScriptRunner>();

        if (runner != null && codeEditor != null)
        {
            string code = codeEditor.GetText();
            runner.RunScript(code);
            console?.AddLog($"Running '{GetActiveFileName()}'...", LogType.Log);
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

    // ── Script Tabs Management & Auto-Save ────────────────────────────────────

    private void InitializeScriptTabs()
    {
        var scripts = ScriptStorageManager.GetAllScripts();
        if (scripts.Count == 0)
        {
            ScriptStorageManager.SaveScript("main.py", "# main.py\nprint('Robot ready')\nrobot.move(1)\n");
            scripts = ScriptStorageManager.GetAllScripts();
        }

        _tabs.Clear();
        foreach (var s in scripts)
        {
            string content = ScriptStorageManager.LoadScript(s);
            _tabs.Add(new ScriptTab { fileName = s, content = content, isDirty = false });
        }

        if (_tabs.Count == 0)
            _tabs.Add(new ScriptTab { fileName = "main.py", content = "# Write code here\n", isDirty = false });

        _activeTabIndex = 0;
        RefreshTabsUI();
        LoadTabContentIntoEditor(_activeTabIndex);
        UpdateMiniBarLabel();
    }

    public void OpenOrCreateTab(string fileName)
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (_tabs[i].fileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                SwitchToTab(i);
                return;
            }
        }

        string content = ScriptStorageManager.LoadScript(fileName);
        _tabs.Add(new ScriptTab { fileName = fileName, content = content, isDirty = false });
        RefreshTabsUI();
        SwitchToTab(_tabs.Count - 1);
    }

    public void SwitchToTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;

        if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count && codeEditor != null)
            _tabs[_activeTabIndex].content = codeEditor.GetText();

        _activeTabIndex = index;
        RefreshTabSelectionVisuals();
        LoadTabContentIntoEditor(_activeTabIndex);
        UpdateMiniBarLabel();
    }

    private void CloseActiveTab() => CloseTab(_activeTabIndex);

    public void CloseTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;

        if (_tabs[index].isDirty)
            ScriptStorageManager.SaveScript(_tabs[index].fileName, _tabs[index].content);

        _tabs.RemoveAt(index);

        if (_tabs.Count == 0)
        {
            string newName = ScriptStorageManager.GetNextAvailableScriptName();
            _tabs.Add(new ScriptTab { fileName = newName, content = "# New Script\n", isDirty = false });
        }

        _activeTabIndex = Mathf.Clamp(_activeTabIndex, 0, _tabs.Count - 1);
        RefreshTabsUI();
        LoadTabContentIntoEditor(_activeTabIndex);
        UpdateMiniBarLabel();
    }

    public void CreateNewTab()
    {
        string newName = ScriptStorageManager.GetNextAvailableScriptName();
        string initialContent = $"# {newName}\nprint('Ready')\n";
        ScriptStorageManager.SaveScript(newName, initialContent);

        _tabs.Add(new ScriptTab { fileName = newName, content = initialContent, isDirty = false });
        RefreshTabsUI();
        SwitchToTab(_tabs.Count - 1);
    }

    public void SaveCurrentTab()
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || codeEditor == null) return;

        var tab = _tabs[_activeTabIndex];
        tab.content = codeEditor.GetText();
        if (ScriptStorageManager.SaveScript(tab.fileName, tab.content))
        {
            if (tab.isDirty)
            {
                tab.isDirty = false;
                UpdateTabLabelInPlace(_activeTabIndex);
            }
        }
    }

    private void LoadTabContentIntoEditor(int index)
    {
        if (index < 0 || index >= _tabs.Count || codeEditor == null) return;
        codeEditor.SetText(_tabs[index].content);
    }

    private string GetActiveFileName() =>
        (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count) ? _tabs[_activeTabIndex].fileName : "script.py";

    private void RefreshTabsUI()
    {
        if (_tabPool == null) return;
        _tabPool.ReleaseAll();

        for (int i = 0; i < _tabs.Count; i++)
        {
            int tabIdx = i;
            var tab = _tabs[i];
            var widget = _tabPool.Get();
            string label = tab.isDirty ? tab.fileName + " *" : tab.fileName;
            widget.Configure(label, () => SwitchToTab(tabIdx), () => CloseTab(tabIdx));
        }

        if (addTabButton != null)
            addTabButton.transform.SetAsLastSibling();

        RefreshTabSelectionVisuals();
    }

    private void RefreshTabSelectionVisuals()
    {
        if (_tabPool == null) return;

        Color activeBg = theme != null ? theme.tabActive : new Color(0.14f, 0.19f, 0.28f, 1f);
        Color inactiveBg = theme != null ? theme.tabInactive : new Color(0.08f, 0.10f, 0.14f, 0.7f);
        Color activeTxt = theme != null ? theme.textPrimary : Color.white;
        Color inactiveTxt = theme != null ? theme.textMuted : Color.gray;
        Color indicator = theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);

        var items = _tabPool.Items;
        for (int i = 0; i < _tabs.Count && i < items.Count; i++)
            items[i]?.SetActive(i == _activeTabIndex, activeBg, inactiveBg, activeTxt, inactiveTxt, indicator);
    }

    private void UpdateTabLabelInPlace(int index)
    {
        if (_tabPool == null || index < 0 || index >= _tabs.Count || index >= _tabPool.ActiveCount) return;
        var tab = _tabs[index];
        _tabPool.Items[index]?.SetLabel(tab.isDirty ? tab.fileName + " *" : tab.fileName);
    }

    // ── Window Modes: Minimize, Maximize ──────────────────────────────────────

    public void ToggleMinimize()
    {
        SetWindowMode(_windowMode == WindowMode.Minimized ? WindowMode.Normal : WindowMode.Minimized);
    }

    public void ToggleMaximize()
    {
        SetWindowMode(_windowMode == WindowMode.Maximized ? WindowMode.Normal : WindowMode.Maximized);
    }

    public void SetWindowMode(WindowMode mode)
    {
        if (_windowMode == WindowMode.Normal && windowRoot != null)
            _savedNormalPos = windowRoot.anchoredPosition;

        _windowMode = mode;
        if (windowRoot == null) return;

        bool isMin = mode == WindowMode.Minimized;
        bool isMax = mode == WindowMode.Maximized;

        if (draggableHeader != null)
            draggableHeader.DragEnabled = !isMax;

        if (isMin)
            windowRoot.sizeDelta = minimizedSize;
        else if (isMax)
        {
            windowRoot.sizeDelta = maximizedSize;
            windowRoot.anchoredPosition = Vector2.zero;
        }
        else
        {
            windowRoot.sizeDelta = normalSize;
            windowRoot.anchoredPosition = _savedNormalPos;
        }

        if (editorBodyRect != null) editorBodyRect.gameObject.SetActive(!isMin);
        if (bottomDrawerRect != null) bottomDrawerRect.gameObject.SetActive(!isMin);
        if (tabBarContainer != null) tabBarContainer.gameObject.SetActive(!isMin);
        if (miniBarLabel != null)
        {
            miniBarLabel.gameObject.SetActive(isMin);
            if (isMin) UpdateMiniBarLabel();
        }
    }

    private void ToggleConsoleDrawer()
    {
        _isConsoleDrawerExpanded = !_isConsoleDrawerExpanded;

        float bottomHeight = _isConsoleDrawerExpanded ? 136f : 28f;
        if (bottomDrawerRect != null)
            bottomDrawerRect.sizeDelta = new Vector2(bottomDrawerRect.sizeDelta.x, bottomHeight);

        if (previewBarButton != null)
            previewBarButton.gameObject.SetActive(!_isConsoleDrawerExpanded);

        if (consoleContentPanel != null)
            consoleContentPanel.SetActive(_isConsoleDrawerExpanded);

        if (drawerChevronText != null)
            drawerChevronText.text = _isConsoleDrawerExpanded ? "v" : "^";

        if (editorBodyRect != null)
            editorBodyRect.offsetMin = new Vector2(editorBodyRect.offsetMin.x, bottomHeight);
    }

    private void ToggleFilesMenu()
    {
        if (filesDrawerPanel == null) return;
        bool active = !filesDrawerPanel.activeSelf;
        filesDrawerPanel.SetActive(active);
        if (active)
            PopulateFilesDropdown();
    }

    private void PopulateFilesDropdown()
    {
        if (_filePool == null) return;
        _filePool.ReleaseAll();

        var scripts = ScriptStorageManager.GetAllScripts();
        Color itemBg = theme != null ? theme.buttonBg : new Color(0.11f, 0.14f, 0.19f, 0.9f);
        Color itemTxt = theme != null ? theme.textSecondary : Color.white;

        for (int i = 0; i < scripts.Count; i++)
        {
            string fileName = scripts[i];
            var item = _filePool.Get();
            item.SetLabel(fileName);
            item.SetColors(itemBg, itemTxt);
            item.BindClick(() =>
            {
                OpenOrCreateTab(fileName);
                filesDrawerPanel?.SetActive(false);
            });
        }
    }

    private void UpdateRunStateVisuals(bool force = false)
    {
        bool isRunning = runner != null && runner.IsScriptRunning;
        if (!force && isRunning == _lastRunningState) return;
        _lastRunningState = isRunning;

        Color actionBg = theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);
        Color activeRunBg = new Color(1f, 0.72f, 0.2f, 1f);
        Color darkText = theme != null ? theme.actionTextDark : new Color(0.06f, 0.08f, 0.12f, 1f);
        Color dangerBg = theme != null ? theme.dangerAccent : new Color(0.85f, 0.25f, 0.25f, 1f);
        Color darkBtn = theme != null ? theme.buttonBg : new Color(0.14f, 0.17f, 0.23f, 1f);
        Color mutedText = theme != null ? theme.textMuted : Color.gray;

        runButton?.SetColors(isRunning ? activeRunBg : actionBg, darkText);
        stopButton?.SetColors(isRunning ? dangerBg : darkBtn, isRunning ? Color.white : mutedText);
    }

    private void UpdateMiniBarLabel()
    {
        if (miniBarLabel == null) return;
        string device = runner != null ? runner.ActiveDeviceName : "Robot";
        miniBarLabel.text = $"{GetActiveFileName()} ({device})";
    }
}
