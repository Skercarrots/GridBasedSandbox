using System.Text;
using TMPro;
using UnityEngine;

/// <summary>
/// Teleportation and dimension-travel tab for the modular Dev Menu.
/// </summary>
public class DevTeleportTabView : MonoBehaviour
{
    [SerializeField] private TMP_Text coordsReadoutText;
    [SerializeField] private UIButtonWidget safeSurfaceBtn;
    [SerializeField] private UIButtonWidget originBtn;
    [SerializeField] private UIButtonWidget nudge10Btn;
    [SerializeField] private UIButtonWidget nudge50Btn;
    [SerializeField] private UIButtonWidget resetVelocityBtn;
    [SerializeField] private UIButtonWidget overworldBtn;
    [SerializeField] private UIButtonWidget backroomsBtn;
    [SerializeField] private UIButtonWidget toggleMapBtn;

    private readonly StringBuilder _sb = new StringBuilder(192);

    public void Initialize()
    {
        safeSurfaceBtn?.BindClick(TeleportToSafeSurface);
        originBtn?.BindClick(TeleportToOrigin);
        nudge10Btn?.BindClick(() => TeleportNudgeUp(10f));
        nudge50Btn?.BindClick(() => TeleportNudgeUp(50f));
        resetVelocityBtn?.BindClick(ResetPlayerVelocity);
        overworldBtn?.BindClick(TravelToOverworld);
        backroomsBtn?.BindClick(TravelToBackrooms);
        toggleMapBtn?.BindClick(ToggleRealtimeMap);
    }

    public void RefreshStats(Vector3 pos, int bx, int by, int bz, int cx, int cz)
    {
        if (coordsReadoutText == null) return;

        _sb.Clear();
        _sb.Append("<color=#94A3B8>World Coordinates:</color> <color=#F1F5F9>X: ")
           .Append(pos.x.ToString("F2")).Append("  Y: ")
           .Append(pos.y.ToString("F2")).Append("  Z: ")
           .Append(pos.z.ToString("F2")).Append("</color>\n")
           .Append("<color=#94A3B8>Block Integer:</color> <color=#22C55E>")
           .Append(bx).Append(' ').Append(by).Append(' ').Append(bz)
           .Append("</color>  |  <color=#94A3B8>Chunk:</color> [").Append(cx).Append(", ").Append(cz).Append(']');

        coordsReadoutText.SetText(_sb);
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

    public static void ToggleRealtimeMap()
    {
        VoxelMapController.Instance?.ToggleMap();
    }

    private static PlayerController ResolvePlayer()
    {
        return PlayerController.Instance != null ? PlayerController.Instance : FindFirstObjectByType<PlayerController>();
    }
}
