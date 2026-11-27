using System;
using System.Text;
using TMPro;
using UnityEngine;

/// <summary>
/// World diagnostics, rendering commands, and dimension atmosphere controls tab.
/// </summary>
public class DevWorldTabView : MonoBehaviour
{
    [Header("Theme")]
    [SerializeField] private UITheme theme;

    [Header("Diagnostics & World Commands")]
    [SerializeField] private TMP_Text diagnosticsText;
    [SerializeField] private UIButtonWidget rebuildChunksBtn;
    [SerializeField] private UIButtonWidget debugOresBtn;
    [SerializeField] private UIButtonWidget viewDistMinusBtn;
    [SerializeField] private UIButtonWidget viewDistPlusBtn;
    [SerializeField] private UIButtonWidget toggleHudBtn;
    [SerializeField] private UIButtonWidget toggleIdeBtn;
    [SerializeField] private UIToggleWidget blockBreakingToggle;

    [Header("Atmosphere & Lighting")]
    [SerializeField] private TMP_Text atmosphereReadoutText;
    [SerializeField] private UIButtonWidget tempCoolBtn;
    [SerializeField] private UIButtonWidget tempNeutralBtn;
    [SerializeField] private UIButtonWidget tempWarmBtn;
    [SerializeField] private UIButtonWidget tempAmberBtn;
    [SerializeField] private UIButtonWidget tempMinusBtn;
    [SerializeField] private UIButtonWidget tempPlusBtn;
    [SerializeField] private UIButtonWidget lightMinusBtn;
    [SerializeField] private UIButtonWidget lightPlusBtn;
    [SerializeField] private UIButtonWidget ambMinusBtn;
    [SerializeField] private UIButtonWidget ambPlusBtn;
    [SerializeField] private UIButtonWidget fogCloserBtn;
    [SerializeField] private UIButtonWidget fogFartherBtn;
    [SerializeField] private UIButtonWidget resetAtmosBtn;

    private readonly StringBuilder _diagSb = new StringBuilder(512);
    private Action<string> _statusReporter;

    public void Initialize(Action<string> statusReporter)
    {
        _statusReporter = statusReporter;

        rebuildChunksBtn?.BindClick(RebuildActiveChunks);
        debugOresBtn?.BindClick(ToggleDebugOres);
        viewDistMinusBtn?.BindClick(() => AdjustViewDistance(-1));
        viewDistPlusBtn?.BindClick(() => AdjustViewDistance(+1));
        toggleHudBtn?.BindClick(() => VoxelDebugHUD.Instance?.Toggle());
        toggleIdeBtn?.BindClick(() => InGameIDEController.Instance?.ToggleIDE());
        blockBreakingToggle?.BindClick(ToggleDimensionBlockBreaking);

        tempCoolBtn?.BindClick(() => SetEnvironmentTemperature(-0.55f));
        tempNeutralBtn?.BindClick(() => SetEnvironmentTemperature(0f));
        tempWarmBtn?.BindClick(() => SetEnvironmentTemperature(0.20f));
        tempAmberBtn?.BindClick(() => SetEnvironmentTemperature(0.60f));
        tempMinusBtn?.BindClick(() => AdjustEnvironmentTemperature(-0.15f));
        tempPlusBtn?.BindClick(() => AdjustEnvironmentTemperature(+0.15f));
        lightMinusBtn?.BindClick(() => AdjustVoxelLightIntensity(-0.15f));
        lightPlusBtn?.BindClick(() => AdjustVoxelLightIntensity(+0.15f));
        ambMinusBtn?.BindClick(() => AdjustAmbientMultiplier(-0.15f));
        ambPlusBtn?.BindClick(() => AdjustAmbientMultiplier(+0.15f));
        fogCloserBtn?.BindClick(() => AdjustFogFraction(-0.08f));
        fogFartherBtn?.BindClick(() => AdjustFogFraction(+0.08f));
        resetAtmosBtn?.BindClick(ResetActiveAtmosphereDefaults);

        RefreshStats();
    }

    public void RefreshStats()
    {
        var wm = VoxelWorldManager.Instance;
        if (diagnosticsText != null)
        {
            _diagSb.Clear();
            _diagSb.Append("<color=#38BDF8><b>Voxel World Engine</b></color>\n");
            if (wm != null)
            {
                _diagSb.Append("• <color=#94A3B8>Seed:</color> <color=#F1F5F9>").Append(wm.Seed).Append("</color>\n");
                _diagSb.Append("• <color=#94A3B8>Active Chunks:</color> <color=#22C55E>").Append(wm.ActiveChunkCount).Append("</color>\n");
                _diagSb.Append("• <color=#94A3B8>Cached Chunks:</color> <color=#F1F5F9>").Append(wm.CachedChunkCount).Append("</color>\n");
                _diagSb.Append("• <color=#94A3B8>Rebuild Queue:</color> <color=#FBBF24>").Append(wm.RebuildQueueCount).Append("</color>\n");
                if (wm.Settings != null)
                {
                    _diagSb.Append("• <color=#94A3B8>View Distance:</color> <color=#22C55E>").Append(wm.Settings.viewDistanceInChunks).Append(" chunks</color>\n");
                    _diagSb.Append("• <color=#94A3B8>Debug Ores Only:</color> ").Append(wm.Settings.debugOresOnly ? "<color=#22C55E>ON</color>" : "<color=#EF4444>OFF</color>").Append('\n');
                }
                var dimProf = wm.CurrentDimensionProfile;
                if (dimProf != null)
                {
                    _diagSb.Append("• <color=#94A3B8>Block Breaking:</color> ").Append(dimProf.allowBlockBreaking ? "<color=#22C55E>ON</color>" : "<color=#EF4444>LOCKED</color>").Append('\n');
                }
            }
            else
            {
                _diagSb.Append("<color=#EF4444>VoxelWorldManager not found in scene</color>\n");
            }
            diagnosticsText.SetText(_diagSb);
        }

        RefreshBlockBreakingButton();
        RefreshAtmosphereReadout();
    }

    public void RebuildActiveChunks()
    {
        var wm = VoxelWorldManager.Instance;
        if (wm == null) return;

        var chunks = FindObjectsByType<VoxelChunk>(FindObjectsSortMode.None);
        foreach (var c in chunks)
        {
            if (c.gameObject.activeInHierarchy && c.Data != null)
                wm.EnqueueRebuild(c.Data.ChunkCoord);
        }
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
            wm.Settings.viewDistanceInChunks = Mathf.Clamp(wm.Settings.viewDistanceInChunks + delta, 1, 32);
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
        RefreshBlockBreakingButton();

        _statusReporter?.Invoke(profile.allowBlockBreaking
            ? $"<color=#22C55E>Block Breaking ON in {profile.dimensionName}</color>"
            : $"<color=#EF4444>Block Breaking LOCKED in {profile.dimensionName}</color>");
    }

    private void RefreshBlockBreakingButton()
    {
        if (blockBreakingToggle == null) return;
        var wm = VoxelWorldManager.Instance;
        var profile = wm != null ? wm.CurrentDimensionProfile : (DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimension : null);
        bool allowed = profile == null || profile.allowBlockBreaking;

        Color onBg = theme != null ? theme.buttonBg : new Color(0.12f, 0.15f, 0.21f, 1f);
        Color offBg = new Color(0.24f, 0.10f, 0.12f, 1f);
        blockBreakingToggle.SetVisualState(
            allowed,
            "<color=#22C55E><b>Block Breaking: ON</b></color>",
            "<color=#EF4444><b>Block Breaking: OFF (Locked)</b></color>",
            onBg, offBg, Color.white, Color.white);
    }

    private static DimensionEnvironmentProfile GetActiveEnvironmentProfile()
    {
        var envCtrl = DimensionEnvironmentController.Instance;
        if (envCtrl != null && envCtrl.ActiveProfile != null)
            return envCtrl.ActiveProfile;
        var wm = VoxelWorldManager.Instance;
        return wm != null && wm.CurrentDimensionProfile != null ? wm.CurrentDimensionProfile.environmentProfile : null;
    }

    public void SetEnvironmentTemperature(float temp)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.colorTemperature = Mathf.Clamp(temp, -1f, 1f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereReadout();
    }

    public void AdjustEnvironmentTemperature(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        SetEnvironmentTemperature(prof.colorTemperature + delta);
    }

    public void AdjustVoxelLightIntensity(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.voxelLightIntensity = Mathf.Clamp(prof.voxelLightIntensity + delta, 0.2f, 2.0f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereReadout();
    }

    public void AdjustAmbientMultiplier(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.ambientMultiplier = Mathf.Clamp(prof.ambientMultiplier + delta, 0.1f, 2.5f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereReadout();
    }

    public void AdjustFogFraction(float delta)
    {
        var prof = GetActiveEnvironmentProfile();
        if (prof == null) return;
        prof.fogEndViewDistanceFraction = Mathf.Clamp(prof.fogEndViewDistanceFraction + delta, 0.35f, 0.90f);
        DimensionEnvironmentController.Instance?.RefreshActiveEnvironment();
        RefreshAtmosphereReadout();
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
        RefreshAtmosphereReadout();
    }

    private void RefreshAtmosphereReadout()
    {
        if (atmosphereReadoutText == null) return;
        var prof = GetActiveEnvironmentProfile();
        if (prof == null)
        {
            atmosphereReadoutText.text = "<color=#64748B>No active DimensionEnvironmentProfile</color>";
            return;
        }
        atmosphereReadoutText.text =
            $"<color=#38BDF8><b>Atmosphere:</b></color> " +
            $"<color=#94A3B8>Temp</color> <color=#FBBF24>{prof.colorTemperature:+0.00;-0.00;0.00}</color>  " +
            $"<color=#94A3B8>Light</color> <color=#22C55E>{prof.voxelLightIntensity:F2}x</color>  " +
            $"<color=#94A3B8>Amb</color> <color=#F1F5F9>{prof.ambientMultiplier:F2}x</color>  " +
            $"<color=#94A3B8>Fog</color> <color=#CBD5E1>{prof.fogEndViewDistanceFraction * 100f:F0}%</color>";
    }
}
