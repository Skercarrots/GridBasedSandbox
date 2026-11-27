using System;
using UnityEngine;

/// <summary>
/// Flight & locomotion controls tab for the modular Dev Menu.
/// Binds exclusively to prefab widget references with zero runtime UI creation.
/// </summary>
public class DevFlightTabView : MonoBehaviour
{
    [Header("Theme")]
    [SerializeField] private UITheme theme;

    [Header("Controls")]
    [SerializeField] private UIToggleWidget flyToggle;
    [SerializeField] private TMPro.TMP_Text flyStatusSubtext;
    [SerializeField] private UISliderWidget speedSlider;
    [SerializeField] private UIButtonWidget speedMinus5Btn;
    [SerializeField] private UIButtonWidget speedMinus1Btn;
    [SerializeField] private UIButtonWidget speedPlus1Btn;
    [SerializeField] private UIButtonWidget speedPlus5Btn;

    [Header("Speed Presets")]
    [SerializeField] private UIButtonWidget[] speedPresetButtons;
    [SerializeField] private float[] speedPresetValues = { 5f, 15f, 30f, 50f, 80f };

    [Header("Sprint Boost")]
    [SerializeField] private TMPro.TMP_Text boostReadoutText;
    [SerializeField] private UIButtonWidget[] boostPresetButtons;
    [SerializeField] private float[] boostPresetValues = { 1.5f, 2.0f, 3.0f, 4.0f };

    [Header("Flight Modes")]
    [SerializeField] private UIToggleWidget noClipToggle;
    [SerializeField] private UIToggleWidget camRelativeToggle;

    private PlayerController _boundPlayer;

    public void Initialize()
    {
        flyToggle?.BindClick(ToggleFlightMode);
        noClipToggle?.BindClick(ToggleNoClip);
        camRelativeToggle?.BindClick(ToggleCameraRelativeFly);

        speedSlider?.Configure(1f, 80f, SetFlightVelocity);
        speedMinus5Btn?.BindClick(() => AdjustFlightVelocity(-5f));
        speedMinus1Btn?.BindClick(() => AdjustFlightVelocity(-1f));
        speedPlus1Btn?.BindClick(() => AdjustFlightVelocity(+1f));
        speedPlus5Btn?.BindClick(() => AdjustFlightVelocity(+5f));

        if (speedPresetButtons != null)
        {
            for (int i = 0; i < speedPresetButtons.Length && i < speedPresetValues.Length; i++)
            {
                float val = speedPresetValues[i];
                speedPresetButtons[i]?.BindClick(() => SetFlightVelocity(val));
            }
        }

        if (boostPresetButtons != null)
        {
            for (int i = 0; i < boostPresetButtons.Length && i < boostPresetValues.Length; i++)
            {
                float val = boostPresetValues[i];
                boostPresetButtons[i]?.BindClick(() => SetSprintBoost(val));
            }
        }

        BindPlayerEvents();
        Refresh();
    }

    private void OnDestroy()
    {
        UnbindPlayerEvents();
    }

    private void BindPlayerEvents()
    {
        var player = ResolvePlayer();
        if (player == null || player == _boundPlayer) return;

        UnbindPlayerEvents();
        _boundPlayer = player;
        _boundPlayer.OnFlightStateChanged += HandleFlightBoolChanged;
        _boundPlayer.OnFlySpeedChanged += HandleFlySpeedChanged;
        _boundPlayer.OnNoClipChanged += HandleFlightBoolChanged;
    }

    private void UnbindPlayerEvents()
    {
        if (_boundPlayer == null) return;
        _boundPlayer.OnFlightStateChanged -= HandleFlightBoolChanged;
        _boundPlayer.OnFlySpeedChanged -= HandleFlySpeedChanged;
        _boundPlayer.OnNoClipChanged -= HandleFlightBoolChanged;
        _boundPlayer = null;
    }

    private void HandleFlightBoolChanged(bool _) => Refresh();
    private void HandleFlySpeedChanged(float _) => Refresh();

    public void ToggleFlightMode()
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.SetFlying(!player.IsFlying);
        Refresh();
    }

    public void SetFlightVelocity(float speed)
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.FlySpeed = speed;
        Refresh();
    }

    public void AdjustFlightVelocity(float delta)
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.FlySpeed = Mathf.Clamp(player.FlySpeed + delta, 1f, 100f);
        Refresh();
    }

    public void ToggleNoClip()
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.SetNoClip(!player.NoClip);
        Refresh();
    }

    public void ToggleCameraRelativeFly()
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.CameraRelativeFly = !player.CameraRelativeFly;
        Refresh();
    }

    public void SetSprintBoost(float multiplier)
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.FlySprintMultiplier = multiplier;
        Refresh();
    }

    public void Refresh()
    {
        BindPlayerEvents();

        var player = _boundPlayer;
        bool isFlying = player != null && player.IsFlying;
        float speed = player != null ? player.FlySpeed : 16f;
        float boostMul = player != null ? player.FlySprintMultiplier : 2f;
        bool noClip = player != null && player.NoClip;
        bool camRelative = player != null && player.CameraRelativeFly;

        Color actionBg = theme != null ? theme.actionAccent : new Color(0.96f, 0.62f, 0.04f, 1f);
        Color darkBtn = theme != null ? theme.buttonBg : new Color(0.12f, 0.15f, 0.21f, 1f);
        Color darkText = theme != null ? theme.actionTextDark : Color.black;
        Color lightText = theme != null ? theme.textPrimary : Color.white;
        Color mutedText = theme != null ? theme.textMuted : Color.gray;
        Color successBg = theme != null ? theme.successAccent : new Color(0.13f, 0.77f, 0.37f, 1f);

        flyToggle?.SetVisualState(
            isFlying,
            "<b>FLY MODE: ENABLED (ON)</b>",
            "<b>FLY MODE: DISABLED (OFF)</b>",
            actionBg, darkBtn, darkText, lightText);

        if (flyStatusSubtext != null)
        {
            flyStatusSubtext.text = isFlying
                ? "<color=#22C55E>• Flying Active</color> — [WASD] Move, [Space] Up, [Ctrl/C] Down, [Shift] Boost"
                : "<color=#94A3B8>• Normal Physics</color> — Standard walking and gravity active.";
        }

        if (speedSlider != null)
        {
            speedSlider.SetValueWithoutNotify(speed);
            speedSlider.SetValueText($"<color=#22C55E><b>{speed:F1} m/s</b></color> <color=#64748B>(Sprint: {speed * boostMul:F1})</color>");
        }

        noClipToggle?.SetVisualState(noClip, "<b>NO-CLIP: ON</b>", "<b>NO-CLIP: OFF</b>", successBg, darkBtn, darkText, mutedText);
        camRelativeToggle?.SetVisualState(camRelative, "<b>3D LOOK FLY: ON</b>", "<b>PLANAR FLY: ON</b>", successBg, darkBtn, darkText, mutedText);

        if (boostReadoutText != null)
            boostReadoutText.text = $"<color=#94A3B8>Sprint Boost:</color> <color=#FBBF24><b>{boostMul:F1}x</b></color>";
    }

    private static PlayerController ResolvePlayer()
    {
        return PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>();
    }
}
