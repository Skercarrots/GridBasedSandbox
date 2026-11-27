using System.Text;
using UnityEngine;

/// <summary>
/// Minimalist Flight & locomotion tab using 5 unified UIRowWidgets and full keyboard+mouse focus.
/// </summary>
public class DevFlightTabView : MonoBehaviour
{
    [Header("Rows")]
    [SerializeField] private UIRowWidget flightRow;
    [SerializeField] private UIRowWidget speedRow;
    [SerializeField] private UIRowWidget boostRow;
    [SerializeField] private UIRowWidget noClipRow;
    [SerializeField] private UIRowWidget flyModeRow;

    [Header("Options")]
    [SerializeField] private float[] boostPresetValues = { 1.5f, 2.0f, 3.0f, 4.0f };

    private PlayerController _boundPlayer;
    private readonly UIFocusGroup _focusGroup = new();
    private readonly StringBuilder _sb = new(32);

    public void Initialize()
    {
        flightRow?.ConfigureToggle("Flight", ToggleFlightMode);
        speedRow?.ConfigureSlider("Fly Speed", 1f, 80f, 1f, 5f, SetFlightVelocity);
        boostRow?.ConfigureChoice("Sprint Boost", StepSprintBoost, () => StepSprintBoost(+1));
        noClipRow?.ConfigureToggle("No-Clip", ToggleNoClip);
        flyModeRow?.ConfigureChoice("Movement", _ => ToggleCameraRelativeFly(), ToggleCameraRelativeFly);

        _focusGroup.SetLayout(UIFocusGroup.Orientation.Vertical);
        _focusGroup.AddItem(flightRow != null ? flightRow.Focusable : null);
        _focusGroup.AddItem(speedRow != null ? speedRow.Focusable : null);
        _focusGroup.AddItem(boostRow != null ? boostRow.Focusable : null);
        _focusGroup.AddItem(noClipRow != null ? noClipRow.Focusable : null);
        _focusGroup.AddItem(flyModeRow != null ? flyModeRow.Focusable : null);

        BindPlayerEvents();
        Refresh();
    }

    private void OnDestroy()
    {
        UnbindPlayerEvents();
    }

    public void OnTabActivated()
    {
        Refresh();
        _focusGroup.ResetInputState();
        _focusGroup.FocusIndex(0, scrollToView: false);
    }

    public void TickInput()
    {
        _focusGroup.Tick();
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
        player.FlySpeed = Mathf.Round(speed);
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

    private void StepSprintBoost(int dir)
    {
        var player = ResolvePlayer();
        if (player == null || boostPresetValues == null || boostPresetValues.Length == 0) return;

        int nearestIdx = 0;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < boostPresetValues.Length; i++)
        {
            float diff = Mathf.Abs(player.FlySprintMultiplier - boostPresetValues[i]);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                nearestIdx = i;
            }
        }

        int nextIdx = (nearestIdx + dir + boostPresetValues.Length) % boostPresetValues.Length;
        player.FlySprintMultiplier = boostPresetValues[nextIdx];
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

        flightRow?.SetToggleVisual(isFlying, "On", "Off");

        if (speedRow != null)
        {
            _sb.Clear();
            UIStringFormat.AppendFixed1(_sb, speed);
            _sb.Append(" m/s");
            speedRow.SetSliderValue(speed, _sb);
        }

        if (boostRow != null)
        {
            _sb.Clear();
            UIStringFormat.AppendFixed1(_sb, boostMul);
            _sb.Append('x');
            boostRow.SetChoiceText(_sb);
        }

        noClipRow?.SetToggleVisual(noClip, "On", "Off");
        flyModeRow?.SetChoiceText(camRelative ? "Camera 3D" : "Planar");
    }

    private static PlayerController ResolvePlayer()
    {
        return PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>();
    }
}
