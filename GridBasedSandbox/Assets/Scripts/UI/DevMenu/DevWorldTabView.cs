using System;
using System.Text;
using TMPro;
using UnityEngine;

/// <summary>
/// Minimalist World & Atmosphere tab using unified UIRowWidgets and zero-alloc telemetry.
/// </summary>
public class DevWorldTabView : MonoBehaviour
{
    [Header("Telemetry")]
    [SerializeField] private TMP_Text diagnosticsText;

    [Header("World Rows")]
    [SerializeField] private UIRowWidget viewDistRow;
    [SerializeField] private UIRowWidget blockBreakingRow;
    [SerializeField] private UIRowWidget debugOresRow;
    [SerializeField] private UIRowWidget robotDebugRow;
    [SerializeField] private UIRowWidget robotCameraRow;
    [SerializeField] private UIRowWidget robotTraceRow;
    [SerializeField] private UIRowWidget rebuildChunksRow;

    [Header("Atmosphere Rows")]
    [SerializeField] private UIRowWidget colorTempRow;
    [SerializeField] private UIRowWidget lightIntensityRow;
    [SerializeField] private UIRowWidget ambientRow;
    [SerializeField] private UIRowWidget fogDistRow;
    [SerializeField] private UIRowWidget resetAtmosRow;

    private readonly UIFocusGroup _focusGroup = new();
    private readonly StringBuilder _diagSb = new(128);
    private readonly StringBuilder _valSb = new(32);
    private Action<string> _statusReporter;

    public void Initialize(Action<string> statusReporter)
    {
        _statusReporter = statusReporter;

        viewDistRow?.ConfigureChoice("View Distance", AdjustViewDistance, () => AdjustViewDistance(+1));
        blockBreakingRow?.ConfigureToggle("Block Breaking", ToggleDimensionBlockBreaking);
        debugOresRow?.ConfigureToggle("Debug Ores", ToggleDebugOres);

        // Runtime-safe dynamic row clones if existing UI_DevMenu prefab predates robot debug rows
        if (robotDebugRow == null && debugOresRow != null)
        {
            robotDebugRow = Instantiate(debugOresRow, debugOresRow.transform.parent);
            robotDebugRow.name = "RobotDebugOverlayRow";
            robotDebugRow.transform.SetSiblingIndex(debugOresRow.transform.GetSiblingIndex() + 1);
            var rt = robotDebugRow.GetComponent<RectTransform>();
            if (rt != null) rt.sizeDelta = new Vector2(rt.sizeDelta.x, 30f);
        }
        robotDebugRow?.ConfigureToggle("Robot Gizmos", ToggleRobotDebugOverlay);

        if (robotCameraRow == null && viewDistRow != null && robotDebugRow != null)
        {
            robotCameraRow = Instantiate(viewDistRow, robotDebugRow.transform.parent);
            robotCameraRow.name = "RobotCameraRow";
            robotCameraRow.transform.SetSiblingIndex(robotDebugRow.transform.GetSiblingIndex() + 1);
            var rt = robotCameraRow.GetComponent<RectTransform>();
            if (rt != null) rt.sizeDelta = new Vector2(rt.sizeDelta.x, 30f);
        }
        robotCameraRow?.ConfigureChoice("Debug Camera", CycleRobotCamera, () => CycleRobotCamera(+1));

        if (robotTraceRow == null && debugOresRow != null && robotCameraRow != null)
        {
            robotTraceRow = Instantiate(debugOresRow, robotCameraRow.transform.parent);
            robotTraceRow.name = "RobotTraceLogRow";
            robotTraceRow.transform.SetSiblingIndex(robotCameraRow.transform.GetSiblingIndex() + 1);
            var rt = robotTraceRow.GetComponent<RectTransform>();
            if (rt != null) rt.sizeDelta = new Vector2(rt.sizeDelta.x, 30f);
        }
        robotTraceRow?.ConfigureToggle("Robot Trace Log", ToggleRobotTraceLog);

        rebuildChunksRow?.ConfigureAction("Rebuild Chunks", null, RebuildActiveChunks);

        colorTempRow?.ConfigureChoice("Color Temp", dir => AdjustEnvironmentTemperature(dir * 0.15f), () => AdjustEnvironmentTemperature(0.15f));
        lightIntensityRow?.ConfigureChoice("Light Intensity", dir => AdjustVoxelLightIntensity(dir * 0.15f), () => AdjustVoxelLightIntensity(0.15f));
        ambientRow?.ConfigureChoice("Ambient", dir => AdjustAmbientMultiplier(dir * 0.15f), () => AdjustAmbientMultiplier(0.15f));
        fogDistRow?.ConfigureChoice("Fog Distance", dir => AdjustFogFraction(dir * 0.08f), () => AdjustFogFraction(0.08f));
        resetAtmosRow?.ConfigureAction("Reset Atmosphere", null, ResetActiveAtmosphereDefaults);

        _focusGroup.SetLayout(UIFocusGroup.Orientation.Vertical);
        _focusGroup.AddItem(viewDistRow != null ? viewDistRow.Focusable : null);
        _focusGroup.AddItem(blockBreakingRow != null ? blockBreakingRow.Focusable : null);
        _focusGroup.AddItem(debugOresRow != null ? debugOresRow.Focusable : null);
        _focusGroup.AddItem(robotDebugRow != null ? robotDebugRow.Focusable : null);
        _focusGroup.AddItem(robotCameraRow != null ? robotCameraRow.Focusable : null);
        _focusGroup.AddItem(robotTraceRow != null ? robotTraceRow.Focusable : null);
        _focusGroup.AddItem(rebuildChunksRow != null ? rebuildChunksRow.Focusable : null);
        _focusGroup.AddItem(colorTempRow != null ? colorTempRow.Focusable : null);
        _focusGroup.AddItem(lightIntensityRow != null ? lightIntensityRow.Focusable : null);
        _focusGroup.AddItem(ambientRow != null ? ambientRow.Focusable : null);
        _focusGroup.AddItem(fogDistRow != null ? fogDistRow.Focusable : null);
        _focusGroup.AddItem(resetAtmosRow != null ? resetAtmosRow.Focusable : null);

        RefreshStats();
    }

    public void OnTabActivated()
    {
        RefreshStats();
        _focusGroup.ResetInputState();
        _focusGroup.FocusIndex(0, scrollToView: false);
    }

    public void TickInput()
    {
        _focusGroup.Tick();
    }

    public void RefreshStats()
    {
        var wm = VoxelWorldManager.Instance;

        if (diagnosticsText != null)
        {
            _diagSb.Clear();
            if (wm != null)
            {
                _diagSb.Append("Seed ").Append(wm.Seed)
                       .Append("   ·   ").Append(wm.ActiveChunkCount).Append(" active")
                       .Append("   ·   ").Append(wm.RebuildQueueCount).Append(" queued");
            }
            else
            {
                _diagSb.Append("World manager unavailable");
            }
            diagnosticsText.SetText(_diagSb);
        }

        if (viewDistRow != null)
        {
            int vd = wm != null && wm.Settings != null ? wm.Settings.viewDistanceInChunks : 8;
            _valSb.Clear();
            _valSb.Append(vd).Append(" chunks");
            viewDistRow.SetChoiceText(_valSb);
        }

        if (debugOresRow != null)
        {
            bool ores = wm != null && wm.Settings != null && wm.Settings.debugOresOnly;
            debugOresRow.SetToggleVisual(ores, "On", "Off");
        }

        if (robotDebugRow != null)
        {
            robotDebugRow.SetToggleVisual(RobotDebugOverlay.GlobalOverlayEnabled, "On", "Off");
        }

        if (robotCameraRow != null)
        {
            string camLabel = RobotDebugCamera.Instance != null
                ? RobotDebugCamera.Instance.GetDisplayLabel()
                : "Player";
            robotCameraRow.SetChoiceText(camLabel);
        }

        if (robotTraceRow != null)
        {
            robotTraceRow.SetToggleVisual(RobotTraceLogger.GlobalTraceEnabled, "On", "Off");
        }

        RefreshBlockBreakingRow();
        RefreshAtmosphereRows();
    }

    public void ToggleRobotDebugOverlay()
    {
        RobotDebugOverlay.ToggleGlobalOverlay();
        RefreshStats();
        _statusReporter?.Invoke(RobotDebugOverlay.GlobalOverlayEnabled
            ? "Robot Debug Gizmos: On"
            : "Robot Debug Gizmos: Off");
    }

    public void CycleRobotCamera(int direction)
    {
        var cam = RobotDebugCamera.EnsureInstance();
        string label = cam.CycleCamera(direction);
        RefreshStats();
        _statusReporter?.Invoke($"Debug Camera: {label}");
    }

    public void ToggleRobotTraceLog()
    {
        RobotTraceLogger.GlobalTraceEnabled = !RobotTraceLogger.GlobalTraceEnabled;
        RefreshStats();
        _statusReporter?.Invoke(RobotTraceLogger.GlobalTraceEnabled
            ? "Robot Trace Log: On (Logs/PyBridge/Traces/)"
            : "Robot Trace Log: Off");
    }

    public void RebuildActiveChunks()
    {
        var wm = VoxelWorldManager.Instance;
        if (wm == null) return;

        wm.RebuildAllActiveChunks();
        _statusReporter?.Invoke("Queued active chunks for rebuild");
    }

    public void ToggleDebugOres()
    {
        var wm = VoxelWorldManager.Instance;
        if (wm != null && wm.Settings != null)
        {
            wm.Settings.debugOresOnly = !wm.Settings.debugOresOnly;
            RebuildActiveChunks();
            RefreshStats();
        }
    }

    public void AdjustViewDistance(int delta)
    {
        var wm = VoxelWorldManager.Instance;
        if (wm != null && wm.Settings != null)
        {
            wm.Settings.viewDistanceInChunks = Mathf.Clamp(wm.Settings.viewDistanceInChunks + delta, 1, 64);
            wm.ForceRefreshStreaming();
            DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
            RefreshStats();
        }
    }

    public void ToggleDimensionBlockBreaking()
    {
        var wm = VoxelWorldManager.Instance;
        var profile = wm != null ? wm.CurrentDimensionProfile : (DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimension : null);
        if (profile == null) return;

        profile.allowBlockBreaking = !profile.allowBlockBreaking;
        RefreshBlockBreakingRow();

        _statusReporter?.Invoke(profile.allowBlockBreaking
            ? $"Block Breaking: On ({profile.dimensionName})"
            : $"Block Breaking: Locked ({profile.dimensionName})");
    }

    private void RefreshBlockBreakingRow()
    {
        if (blockBreakingRow == null) return;
        var wm = VoxelWorldManager.Instance;
        var profile = wm != null ? wm.CurrentDimensionProfile : (DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimension : null);
        bool allowed = profile == null || profile.allowBlockBreaking;

        blockBreakingRow.SetToggleVisual(allowed, "On", "Locked", isDangerWhenOff: true);
    }

    private static DimensionEnvironmentProfile GetActiveEnvironmentProfile()
    {
        var envCtrl = DimensionEnvironmentController.Instance;
        if (envCtrl != null && envCtrl.ActiveProfile != null)
            return envCtrl.ActiveProfile;
        var wm = VoxelWorldManager.Instance;
        return wm != null && wm.CurrentDimensionProfile != null ? wm.CurrentDimensionProfile.environmentProfile : null;
    }

    public void AdjustEnvironmentTemperature(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.colorTemperature = Mathf.Clamp(prof.colorTemperature + delta, -1f, 1f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereRows();
    }

    public void AdjustVoxelLightIntensity(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.voxelLightIntensity = Mathf.Clamp(prof.voxelLightIntensity + delta, 0.2f, 2.0f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereRows();
    }

    public void AdjustAmbientMultiplier(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.ambientMultiplier = Mathf.Clamp(prof.ambientMultiplier + delta, 0.1f, 2.5f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereRows();
    }

    public void AdjustFogFraction(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.fogEndViewDistanceFraction = Mathf.Clamp(prof.fogEndViewDistanceFraction + delta, 0.35f, 0.90f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereRows();
    }

    public void ResetActiveAtmosphereDefaults()
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.colorTemperature = 0.15f;
        prof.voxelLightIntensity = 1.2f;
        prof.ambientMultiplier = 1.0f;
        prof.fogEndViewDistanceFraction = 0.72f;
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereRows();
        _statusReporter?.Invoke("Atmosphere reset to defaults");
    }

    private void RefreshAtmosphereRows()
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null)
        {
            colorTempRow?.SetChoiceText("--");
            lightIntensityRow?.SetChoiceText("--");
            ambientRow?.SetChoiceText("--");
            fogDistRow?.SetChoiceText("--");
            return;
        }

        if (colorTempRow != null)
        {
            _valSb.Clear();
            UIStringFormat.AppendFixed2(_valSb, prof.colorTemperature, showPlus: true);
            string tag = prof.colorTemperature <= -0.3f ? " Cool"
                : (prof.colorTemperature < 0.1f ? " Neutral"
                : (prof.colorTemperature <= 0.4f ? " Warm" : " Amber"));
            _valSb.Append(tag);
            colorTempRow.SetChoiceText(_valSb);
        }

        if (lightIntensityRow != null)
        {
            _valSb.Clear();
            UIStringFormat.AppendFixed2(_valSb, prof.voxelLightIntensity);
            _valSb.Append('x');
            lightIntensityRow.SetChoiceText(_valSb);
        }

        if (ambientRow != null)
        {
            _valSb.Clear();
            UIStringFormat.AppendFixed2(_valSb, prof.ambientMultiplier);
            _valSb.Append('x');
            ambientRow.SetChoiceText(_valSb);
        }

        if (fogDistRow != null)
        {
            _valSb.Clear();
            _valSb.Append(Mathf.RoundToInt(prof.fogEndViewDistanceFraction * 100f)).Append('%');
            fogDistRow.SetChoiceText(_valSb);
        }
    }
}
