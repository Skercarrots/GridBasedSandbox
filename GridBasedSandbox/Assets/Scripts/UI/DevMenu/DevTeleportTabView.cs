using System.Text;
using TMPro;
using UnityEngine;

/// <summary>
/// Minimalist Teleport & Dimension Travel tab using unified UIRowWidgets.
/// </summary>
public class DevTeleportTabView : MonoBehaviour
{
    [Header("Telemetry")]
    [SerializeField] private TMP_Text coordsReadoutText;

    [Header("Position Rows")]
    [SerializeField] private UIRowWidget safeSurfaceRow;
    [SerializeField] private UIRowWidget originRow;
    [SerializeField] private UIRowWidget nudgeRow;
    [SerializeField] private UIRowWidget resetVelocityRow;

    [Header("Dimension Rows")]
    [SerializeField] private UIRowWidget overworldRow;
    [SerializeField] private UIRowWidget backroomsRow;

    private readonly UIFocusGroup _focusGroup = new();
    private readonly StringBuilder _sb = new(96);
    private int _nudgeAmountIndex;
    private static readonly float[] NudgeAmounts = { 10f, 50f };

    public void Initialize()
    {
        safeSurfaceRow?.ConfigureAction("Safe Surface", null, TeleportToSafeSurface);
        originRow?.ConfigureAction("World Origin", "0, 0", TeleportToOrigin);
        nudgeRow?.ConfigureChoice("Vertical Nudge", StepNudgeAmount, ExecuteNudge);
        resetVelocityRow?.ConfigureAction("Reset Velocity", null, ResetPlayerVelocity);

        overworldRow?.ConfigureAction("Overworld", null, TravelToOverworldAndRefresh);
        backroomsRow?.ConfigureAction("Backrooms · Level 0", null, TravelToBackroomsAndRefresh);

        _focusGroup.SetLayout(UIFocusGroup.Orientation.Vertical);
        _focusGroup.AddItem(safeSurfaceRow != null ? safeSurfaceRow.Focusable : null);
        _focusGroup.AddItem(originRow != null ? originRow.Focusable : null);
        _focusGroup.AddItem(nudgeRow != null ? nudgeRow.Focusable : null);
        _focusGroup.AddItem(resetVelocityRow != null ? resetVelocityRow.Focusable : null);
        _focusGroup.AddItem(overworldRow != null ? overworldRow.Focusable : null);
        _focusGroup.AddItem(backroomsRow != null ? backroomsRow.Focusable : null);

        RefreshNudgeLabel();
        RefreshDimensionBadges();
    }

    public void OnTabActivated()
    {
        RefreshNudgeLabel();
        RefreshDimensionBadges();
        _focusGroup.ResetInputState();
        _focusGroup.FocusIndex(0, scrollToView: false);
    }

    public void TickInput()
    {
        _focusGroup.Tick();
    }

    public void RefreshStats(Vector3 pos, int bx, int by, int bz, int cx, int cz)
    {
        if (coordsReadoutText != null)
        {
            _sb.Clear();
            _sb.Append("Pos ");
            UIStringFormat.AppendFixed1(_sb, pos.x);
            _sb.Append(", ");
            UIStringFormat.AppendFixed1(_sb, pos.y);
            _sb.Append(", ");
            UIStringFormat.AppendFixed1(_sb, pos.z);
            _sb.Append("   ·   Chunk ").Append(cx).Append(", ").Append(cz);
            coordsReadoutText.SetText(_sb);
        }

        RefreshDimensionBadges();
    }

    private void StepNudgeAmount(int dir)
    {
        _nudgeAmountIndex = (_nudgeAmountIndex + dir + NudgeAmounts.Length) % NudgeAmounts.Length;
        RefreshNudgeLabel();
    }

    private void RefreshNudgeLabel()
    {
        nudgeRow?.SetChoiceText(_nudgeAmountIndex == 0 ? "+10m" : "+50m");
    }

    private void ExecuteNudge()
    {
        TeleportNudgeUp(NudgeAmounts[_nudgeAmountIndex]);
    }

    private void RefreshDimensionBadges()
    {
        string dimId = DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimensionId : "overworld";
        bool isBackrooms = !string.IsNullOrEmpty(dimId) && dimId.IndexOf("backrooms", System.StringComparison.OrdinalIgnoreCase) >= 0;

        overworldRow?.SetStatusBadge(!isBackrooms, "Active");
        backroomsRow?.SetStatusBadge(isBackrooms, "Active");
    }

    private void TravelToOverworldAndRefresh()
    {
        TravelToOverworld();
        RefreshDimensionBadges();
    }

    private void TravelToBackroomsAndRefresh()
    {
        TravelToBackrooms();
        RefreshDimensionBadges();
    }

    public static void TeleportToSafeSurface()
    {
        var player = ResolvePlayer();
        if (player == null) return;

        Vector3 curPos = player.transform.position;
        int bx = Mathf.FloorToInt(curPos.x);
        int bz = Mathf.FloorToInt(curPos.z);

        Vector3 safePos = curPos + Vector3.up * 5f;
        var wm = VoxelWorldManager.Instance;
        if (wm != null)
            safePos = wm.GetSpawnPosition(bx, bz);

        player.Teleport(safePos);
    }

    public static void TeleportNudgeUp(float deltaY)
    {
        var player = ResolvePlayer();
        if (player == null) return;
        player.Teleport(player.transform.position + Vector3.up * deltaY);
    }

    public static void TeleportToOrigin()
    {
        var player = ResolvePlayer();
        if (player == null) return;

        Vector3 target = new Vector3(0.5f, 64f, 0.5f);
        var wm = VoxelWorldManager.Instance;
        if (wm != null)
            target = wm.GetSpawnPosition(0, 0);

        player.Teleport(target);
    }

    public static void ResetPlayerVelocity() => ResolvePlayer()?.ResetVelocity();

    public static void TravelToOverworld()
    {
        if (DimensionManager.Instance != null)
            DimensionManager.Instance.ReturnToOverworldBase();
        else
            Debug.LogWarning("[DevTeleportTabView] DimensionManager not found in scene.");
    }

    public static void TravelToBackrooms()
    {
        if (DimensionManager.Instance != null)
            DimensionManager.Instance.SwitchDimension("backrooms_level0");
        else
            Debug.LogWarning("[DevTeleportTabView] DimensionManager not found in scene.");
    }

    private static PlayerController ResolvePlayer()
    {
        return PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>();
    }
}
