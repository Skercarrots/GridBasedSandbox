using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

// ─────────────────────────────────────────────────────────────────────────────
//  RobotDebugOverlay — Live Scene & Game-View visual gizmo debugger for
//  Robot_A / VoxelBodySensor / VoxelGridMotor.
//
//  • Draws color-coded wireframes for all 6 VoxelBodySensor probe cells:
//      Green  = Clear (or solid floor for Below)
//      Cyan   = Passable floor clutter (shows exact micro-voxel height slab)
//      Yellow = Jumpable 1-block step (blocked horizontally, jump clearance OK)
//      Red    = Blocked (wall, tall furniture, unloaded chunk, or drop below)
//  • Draws target grid cell, trajectory line, velocity vector, and body state.
//  • Shows floating label with MotorState, GridCell, Velocity, and exact last
//    Move/Jump failure reason (BlockId + BlockName + ColliderName).
//  • Toggleable in-game via F3 (synced with VoxelDebugHUD), Dev Menu (World tab),
//    or Editor Robot Lab & Debugger window.
// ─────────────────────────────────────────────────────────────────────────────

[DisallowMultipleComponent]
[RequireComponent(typeof(RobotController))]
public class RobotDebugOverlay : MonoBehaviour
{
    public static readonly List<RobotDebugOverlay> ActiveOverlays = new();

    private static bool _globalOverlayEnabled;
    private static Material _lineMaterial;
    private static bool _rpHooked;

    public static bool GlobalOverlayEnabled
    {
        get => _globalOverlayEnabled;
        set => SetGlobalOverlayEnabled(value);
    }

    public static event Action<bool> OnGlobalOverlayChanged;

    public static void SetGlobalOverlayEnabled(bool enabled)
    {
        if (_globalOverlayEnabled == enabled) return;
        _globalOverlayEnabled = enabled;
        OnGlobalOverlayChanged?.Invoke(enabled);
    }

    public static void ToggleGlobalOverlay() => SetGlobalOverlayEnabled(!_globalOverlayEnabled);

    [Header("Display Options")]
    [Tooltip("Always draw Scene-view gizmos when visible in Editor (even if F3 Game overlay is off).")]
    [SerializeField] private bool showSceneGizmos = true;
    [SerializeField] private bool showGameViewWireframes = true;
    [SerializeField] private bool showScreenLabels = true;
    [SerializeField] private bool showVelocityVector = true;
    [SerializeField] private bool showTargetCell = true;

    private RobotController _robot;
    private VoxelBodySensor _sensor;
    private VoxelGridMotor  _motor;
    private ScriptRunner    _runner;

    private readonly StringBuilder _labelSb = new StringBuilder(256);
    private static GUIStyle _badgeStyle;
    private static Texture2D _badgeBgTex;

    // Color palette
    private static readonly Color ColClear    = new Color(0.18f, 0.92f, 0.42f, 0.90f);
    private static readonly Color ColClutter  = new Color(0.22f, 0.88f, 0.96f, 0.88f);
    private static readonly Color ColJumpable = new Color(1.00f, 0.85f, 0.16f, 0.95f);
    private static readonly Color ColBlocked  = new Color(0.96f, 0.24f, 0.24f, 0.95f);
    private static readonly Color ColTarget   = new Color(0.20f, 0.95f, 1.00f, 1.00f);
    private static readonly Color ColVelocity = new Color(1.00f, 0.35f, 0.95f, 1.00f);
    private static readonly Color ColDropWarn = new Color(1.00f, 0.48f, 0.12f, 0.95f);

    public bool ShowSceneGizmos
    {
        get => showSceneGizmos;
        set => showSceneGizmos = value;
    }

    public bool ShowGameViewWireframes
    {
        get => showGameViewWireframes;
        set => showGameViewWireframes = value;
    }

    public bool ShowScreenLabels
    {
        get => showScreenLabels;
        set => showScreenLabels = value;
    }

    private void Awake()
    {
        ResolveComponents();
    }

    private void OnEnable()
    {
        ResolveComponents();
        if (!ActiveOverlays.Contains(this))
            ActiveOverlays.Add(this);
        EnsureRenderPipelineHook();
    }

    private void OnDisable()
    {
        ActiveOverlays.Remove(this);
        if (ActiveOverlays.Count == 0 && _rpHooked)
        {
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            _rpHooked = false;
        }
    }

    private void ResolveComponents()
    {
        if (_robot  == null) _robot  = GetComponent<RobotController>();
        if (_sensor == null) _sensor = GetComponent<VoxelBodySensor>();
        if (_motor  == null) _motor  = GetComponent<VoxelGridMotor>();
        if (_runner == null) _runner = GetComponent<ScriptRunner>();
    }

    private static void EnsureRenderPipelineHook()
    {
        if (_rpHooked) return;
        RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
        _rpHooked = true;
    }

    private static Material GetLineMaterial()
    {
        if (_lineMaterial != null) return _lineMaterial;
        Shader shader = Shader.Find("Hidden/Internal-Colored");
        if (shader == null) return null;

        _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _lineMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        _lineMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        _lineMaterial.SetInt("_Cull", (int)CullMode.Off);
        _lineMaterial.SetInt("_ZWrite", 0);
        return _lineMaterial;
    }

    // ── URP Game-View GL Wireframe Rendering ─────────────────────────────────

    private static void OnEndCameraRendering(ScriptableRenderContext ctx, Camera cam)
    {
        if (!_globalOverlayEnabled || cam == null) return;
        if (cam.cameraType != CameraType.Game) return;

        Material mat = GetLineMaterial();
        if (mat == null) return;

        GL.PushMatrix();
        GL.LoadProjectionMatrix(cam.projectionMatrix);
        GL.modelview = cam.worldToCameraMatrix;
        mat.SetPass(0);

        GL.Begin(GL.LINES);
        for (int i = 0; i < ActiveOverlays.Count; i++)
        {
            var ov = ActiveOverlays[i];
            if (ov != null && ov.isActiveAndEnabled && ov.showGameViewWireframes)
                ov.DrawGLOverlay();
        }
        GL.End();
        GL.PopMatrix();
    }

    private void DrawGLOverlay()
    {
        ResolveComponents();
        if (_sensor == null || _motor == null) return;

        Vector3Int occ = _sensor.OccupiedBlock();
        Vector3Int fwd = _sensor.FacingDirection();
        Vector3Int rgt = _sensor.RightDirection();

        // Body state box
        GLDrawWireBox(CellCenter(occ), new Vector3(0.92f, 0.98f, 0.92f), GetMotorStateColor(_motor.State));

        // 6 sensor probe cells
        DrawProbeCellGL(_sensor.ProbeAhead(),  fwd, isHorizontal: true,  isBelow: false);
        DrawProbeCellGL(_sensor.ProbeBehind(), -fwd, isHorizontal: true, isBelow: false);
        DrawProbeCellGL(_sensor.ProbeLeft(),   -rgt, isHorizontal: true, isBelow: false);
        DrawProbeCellGL(_sensor.ProbeRight(),  rgt, isHorizontal: true,  isBelow: false);
        DrawProbeCellGL(_sensor.ProbeAbove(),  Vector3Int.up,   isHorizontal: false, isBelow: false);
        DrawProbeCellGL(_sensor.ProbeBelow(),  Vector3Int.down, isHorizontal: false, isBelow: true);

        // Target cell + trajectory
        if (showTargetCell && _motor.CurrentTargetPos.HasValue)
        {
            Vector3Int tc = _motor.CurrentTargetCell;
            Vector3 tCenter = CellCenter(tc);
            GLDrawWireBox(tCenter, new Vector3(0.98f, 0.98f, 0.98f), ColTarget);
            GLDrawLine(transform.position + Vector3.up * 0.5f, tCenter, ColTarget);
        }

        // Velocity vector
        if (showVelocityVector)
        {
            Vector3 vel = _motor.CurrentVelocity;
            if (vel.sqrMagnitude > 0.0025f)
            {
                Vector3 origin = transform.position + Vector3.up * 0.55f;
                GLDrawLine(origin, origin + vel * 0.35f, ColVelocity);
            }
        }
    }

    private void DrawProbeCellGL(VoxelBodySensor.VoxelCellProbe probe, Vector3Int dir, bool isHorizontal, bool isBelow)
    {
        Color col = ResolveProbeColor(probe, dir, isHorizontal, isBelow, out bool jumpable);
        Vector3 center = CellCenter(probe.Cell);
        GLDrawWireBox(center, new Vector3(0.86f, 0.86f, 0.86f), col);

        if (probe.IsPassableClutter && probe.BlockHeight > 0.001f)
        {
            float h = Mathf.Clamp(probe.BlockHeight, 0.02f, 0.45f);
            Vector3 slabCenter = new Vector3(probe.Cell.x + 0.5f, probe.Cell.y + h * 0.5f, probe.Cell.z + 0.5f);
            GLDrawWireBox(slabCenter, new Vector3(0.80f, h, 0.80f), ColClutter);
        }
        else if (jumpable)
        {
            Vector3 landingCenter = CellCenter(probe.Cell + Vector3Int.up);
            GLDrawWireBox(landingCenter, new Vector3(0.50f, 0.16f, 0.50f), ColJumpable);
        }
    }

    // ── Game-View Compact Screen-Space Diagnostic Badge ──────────────────────

    private void OnGUI()
    {
        if (!_globalOverlayEnabled || !showScreenLabels || !Application.isPlaying) return;
        Camera cam = Camera.main;
        if (cam == null)
        {
            var ray = WorldRaycaster.Instance;
            if (ray != null) cam = ray.PlayerCamera;
        }
        if (cam == null) return;

        Vector3 worldAnchor = transform.position + Vector3.up * 1.35f;
        Vector3 screenPos = cam.WorldToScreenPoint(worldAnchor);
        if (screenPos.z <= 0.1f || screenPos.z > 28f) return;

        EnsureBadgeStyle();
        BuildLabelText(_labelSb);
        string text = _labelSb.ToString();

        GUIContent content = new GUIContent(text);
        Vector2 size = _badgeStyle.CalcSize(content);
        float x = screenPos.x - size.x * 0.5f;
        float y = (Screen.height - screenPos.y) - size.y;

        GUI.Box(new Rect(x, y, size.x + 8f, size.y + 4f), content, _badgeStyle);
    }

    private static void EnsureBadgeStyle()
    {
        if (_badgeStyle != null && _badgeBgTex != null) return;

        _badgeBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        _badgeBgTex.SetPixel(0, 0, new Color(0.06f, 0.08f, 0.11f, 0.82f));
        _badgeBgTex.Apply();

        _badgeStyle = new GUIStyle(GUI.skin.box)
        {
            fontSize  = 11,
            alignment = TextAnchor.UpperLeft,
            richText  = true,
            padding   = new RectOffset(6, 6, 4, 4),
            normal    = { textColor = new Color(0.93f, 0.95f, 0.98f, 1f), background = _badgeBgTex }
        };
    }

    // ── Scene-View Gizmos & Handles Label ────────────────────────────────────

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        if (!showSceneGizmos && !_globalOverlayEnabled) return;
        DrawSceneGizmosInternal(selected: false);
    }

    private void OnDrawGizmosSelected()
    {
        DrawSceneGizmosInternal(selected: true);
    }

    private void DrawSceneGizmosInternal(bool selected)
    {
        ResolveComponents();
        if (_sensor == null || _motor == null) return;

        Vector3Int occ = _sensor.OccupiedBlock();
        Vector3Int fwd = _sensor.FacingDirection();
        Vector3Int rgt = _sensor.RightDirection();

        // Robot body state wireframe
        Gizmos.color = GetMotorStateColor(_motor.State);
        Gizmos.DrawWireCube(CellCenter(occ), new Vector3(0.92f, 0.98f, 0.92f));

        // Facing direction arrow
        Vector3 bodyCenter = transform.position + Vector3.up * 0.5f;
        Gizmos.color = Color.white;
        Gizmos.DrawLine(bodyCenter, bodyCenter + new Vector3(fwd.x, 0f, fwd.z) * 0.65f);

        // 6 sensor probe cells
        DrawProbeCellGizmo(_sensor.ProbeAhead(),  fwd,  isHorizontal: true,  isBelow: false);
        DrawProbeCellGizmo(_sensor.ProbeBehind(), -fwd, isHorizontal: true,  isBelow: false);
        DrawProbeCellGizmo(_sensor.ProbeLeft(),   -rgt, isHorizontal: true,  isBelow: false);
        DrawProbeCellGizmo(_sensor.ProbeRight(),  rgt,  isHorizontal: true,  isBelow: false);
        DrawProbeCellGizmo(_sensor.ProbeAbove(),  Vector3Int.up,   isHorizontal: false, isBelow: false);
        DrawProbeCellGizmo(_sensor.ProbeBelow(),  Vector3Int.down, isHorizontal: false, isBelow: true);

        // Target grid cell
        if (showTargetCell && _motor.CurrentTargetPos.HasValue)
        {
            Vector3Int tc = _motor.CurrentTargetCell;
            Vector3 tCenter = CellCenter(tc);
            Gizmos.color = ColTarget;
            Gizmos.DrawWireCube(tCenter, new Vector3(0.98f, 0.98f, 0.98f));
            Gizmos.DrawLine(bodyCenter, tCenter);
        }

        // Velocity vector
        if (showVelocityVector)
        {
            Vector3 vel = _motor.CurrentVelocity;
            if (vel.sqrMagnitude > 0.0025f)
            {
                Gizmos.color = ColVelocity;
                Gizmos.DrawLine(bodyCenter + Vector3.up * 0.08f, bodyCenter + Vector3.up * 0.08f + vel * 0.35f);
            }
        }

        // Floating Scene-View diagnostic label
        if (selected || _globalOverlayEnabled)
        {
            BuildLabelText(_labelSb);
            var style = new GUIStyle(EditorStyles.helpBox)
            {
                richText = true,
                fontSize = 10
            };
            Handles.Label(transform.position + Vector3.up * 1.45f, _labelSb.ToString(), style);
        }
    }

    private void DrawProbeCellGizmo(VoxelBodySensor.VoxelCellProbe probe, Vector3Int dir, bool isHorizontal, bool isBelow)
    {
        Color col = ResolveProbeColor(probe, dir, isHorizontal, isBelow, out bool jumpable);
        Vector3 center = CellCenter(probe.Cell);

        Gizmos.color = col;
        Gizmos.DrawWireCube(center, new Vector3(0.86f, 0.86f, 0.86f));

        Color fill = col;
        fill.a = probe.IsBlocked ? 0.14f : (probe.IsPassableClutter ? 0.12f : 0.04f);
        Gizmos.color = fill;
        Gizmos.DrawCube(center, new Vector3(0.84f, 0.84f, 0.84f));

        if (probe.IsPassableClutter && probe.BlockHeight > 0.001f)
        {
            float h = Mathf.Clamp(probe.BlockHeight, 0.02f, 0.45f);
            Vector3 slabCenter = new Vector3(probe.Cell.x + 0.5f, probe.Cell.y + h * 0.5f, probe.Cell.z + 0.5f);
            Gizmos.color = ColClutter;
            Gizmos.DrawWireCube(slabCenter, new Vector3(0.82f, h, 0.82f));
        }
        else if (jumpable)
        {
            Vector3 landingCenter = CellCenter(probe.Cell + Vector3Int.up);
            Gizmos.color = ColJumpable;
            Gizmos.DrawWireCube(landingCenter, new Vector3(0.45f, 0.15f, 0.45f));
        }
    }
#endif

    // ── Shared Classification & Label Formatting ─────────────────────────────

    public Color ResolveProbeColor(
        VoxelBodySensor.VoxelCellProbe probe,
        Vector3Int dir,
        bool isHorizontal,
        bool isBelow,
        out bool isJumpableStep)
    {
        isJumpableStep = false;

        if (isBelow)
        {
            // Below cell: solid supporting ground is green (safe); open drop is orange-red warning
            return probe.IsBlocked ? ColClear : ColDropWarn;
        }

        if (probe.IsPassableClutter)
            return ColClutter;

        if (!probe.IsBlocked)
            return ColClear;

        if (isHorizontal && _sensor != null && !probe.IsUnloadedChunk &&
            _sensor.CanJumpInDirection(dir, out _, out _))
        {
            isJumpableStep = true;
            return ColJumpable;
        }

        return ColBlocked;
    }

    public static Color GetMotorStateColor(VoxelGridMotor.MotorState state)
    {
        return state switch
        {
            VoxelGridMotor.MotorState.Moving  => new Color(0.20f, 0.90f, 1.00f, 1f),
            VoxelGridMotor.MotorState.Turning => new Color(0.76f, 0.52f, 1.00f, 1f),
            VoxelGridMotor.MotorState.Jumping => new Color(1.00f, 0.84f, 0.20f, 1f),
            VoxelGridMotor.MotorState.Stalled => new Color(1.00f, 0.22f, 0.22f, 1f),
            _                                 => new Color(0.85f, 0.92f, 0.98f, 0.85f)
        };
    }

    public void BuildLabelText(StringBuilder sb)
    {
        ResolveComponents();
        sb.Clear();

        string devName = _robot != null ? _robot.DeviceName : gameObject.name;
        var state = _motor != null ? _motor.State : VoxelGridMotor.MotorState.Idle;
        string stateHex = state switch
        {
            VoxelGridMotor.MotorState.Moving  => "#38BDF8",
            VoxelGridMotor.MotorState.Turning => "#C084FC",
            VoxelGridMotor.MotorState.Jumping => "#FACC15",
            VoxelGridMotor.MotorState.Stalled => "#F87171",
            _                                 => "#34D399"
        };

        Vector3Int cell = _sensor != null ? _sensor.OccupiedBlock() : Vector3Int.FloorToInt(transform.position);
        float driftXZ = Mathf.Sqrt(
            Mathf.Pow(transform.position.x - (cell.x + 0.5f), 2f) +
            Mathf.Pow(transform.position.z - (cell.z + 0.5f), 2f));
        Vector3 vel = _motor != null ? _motor.CurrentVelocity : Vector3.zero;

        sb.Append("<b>").Append(devName).Append("</b>  <color=").Append(stateHex).Append(">").Append(state).Append("</color>");
        if (_motor != null)
            sb.Append(_motor.IsGrounded ? " · Grounded" : " · <color=#FBBF24>Airborne</color>");
        sb.AppendLine();

        sb.Append("Cell (").Append(cell.x).Append(", ").Append(cell.y).Append(", ").Append(cell.z)
          .Append(")  Drift ").Append(driftXZ.ToString("F3")).Append("m  Vel (")
          .Append(vel.x.ToString("F1")).Append(", ").Append(vel.y.ToString("F1")).Append(", ").Append(vel.z.ToString("F1")).Append(')');

        if (_runner != null && _runner.IsScriptRunning)
            sb.Append("  [Py: ").Append(_runner.Status).Append(']');

        if (_motor != null && _motor.LastDiagnostic.HasFailure)
        {
            sb.AppendLine();
            sb.Append("<color=#FCA5A5>Last Fail: ").Append(_motor.LastDiagnostic.FormatSummary()).Append("</color>");
        }
    }

    private static Vector3 CellCenter(Vector3Int cell)
        => new Vector3(cell.x + 0.5f, cell.y + 0.5f, cell.z + 0.5f);

    private static void GLDrawLine(Vector3 a, Vector3 b, Color c)
    {
        GL.Color(c);
        GL.Vertex(a);
        GL.Vertex(b);
    }

    private static void GLDrawWireBox(Vector3 center, Vector3 size, Color c)
    {
        Vector3 h = size * 0.5f;
        Vector3 p0 = new Vector3(center.x - h.x, center.y - h.y, center.z - h.z);
        Vector3 p1 = new Vector3(center.x + h.x, center.y - h.y, center.z - h.z);
        Vector3 p2 = new Vector3(center.x + h.x, center.y - h.y, center.z + h.z);
        Vector3 p3 = new Vector3(center.x - h.x, center.y - h.y, center.z + h.z);
        Vector3 p4 = new Vector3(center.x - h.x, center.y + h.y, center.z - h.z);
        Vector3 p5 = new Vector3(center.x + h.x, center.y + h.y, center.z - h.z);
        Vector3 p6 = new Vector3(center.x + h.x, center.y + h.y, center.z + h.z);
        Vector3 p7 = new Vector3(center.x - h.x, center.y + h.y, center.z + h.z);

        GL.Color(c);
        // Bottom loop
        GL.Vertex(p0); GL.Vertex(p1);
        GL.Vertex(p1); GL.Vertex(p2);
        GL.Vertex(p2); GL.Vertex(p3);
        GL.Vertex(p3); GL.Vertex(p0);
        // Top loop
        GL.Vertex(p4); GL.Vertex(p5);
        GL.Vertex(p5); GL.Vertex(p6);
        GL.Vertex(p6); GL.Vertex(p7);
        GL.Vertex(p7); GL.Vertex(p4);
        // Verticals
        GL.Vertex(p0); GL.Vertex(p4);
        GL.Vertex(p1); GL.Vertex(p5);
        GL.Vertex(p2); GL.Vertex(p6);
        GL.Vertex(p3); GL.Vertex(p7);
    }
}
