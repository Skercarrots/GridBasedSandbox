// RobotTraceLogger.cs
// Records every robot action and 6-direction sensor recognition step-by-step to a
// human- and AI-readable trace file in Logs/PyBridge/Traces/.
//
// File format includes:
//   - Header: Dimension, World Seed (active + master), Spawn Pos/Cell, Initial Facing, Motor Tuning.
//   - Per-step rows: Step #, elapsed time, before cell/pos/facing/grounded, full 6-direction
//     surroundings (exact BlockId, BlockName, passable clutter height), attempted action,
//     outcome (OK / FAIL + exact diagnostic), after cell, XZ drift, step duration, chunk seam & step-over flags.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public class RobotTraceLogger : MonoBehaviour
{
    public const string TraceDirectory = "Logs/PyBridge/Traces";

    /// <summary>Global runtime toggle (exposed in Dev Menu & Robot Lab). Defaults to ON in Play Mode.</summary>
    public static bool GlobalTraceEnabled { get; set; } = true;

    /// <summary>Allows headless verification suites to explicitly capture a trace file.</summary>
    public static bool AllowInBatchMode { get; set; } = false;

    [SerializeField] private bool enableTraceForThisRobot = true;

    private RobotController _robot;
    private StreamWriter    _writer;
    private string          _currentTracePath = string.Empty;
    private float           _sessionStartRealtime;
    private int             _stepCounter;
    private bool            _sessionOpen;

    // Pending step state captured right before an action executes
    private bool          _hasPendingStep;
    private string        _pendingAction = string.Empty;
    private Vector3Int    _pendingBeforeCell;
    private Vector3       _pendingBeforePos;
    private Vector3Int    _pendingFacing;
    private bool          _pendingGrounded;
    private string        _pendingSurroundings = string.Empty;
    private float         _pendingStartRealtime;
    private int           _pendingStartSeams;
    private int           _pendingStartRecoveries;

    private readonly StringBuilder _sb = new(384);

    public bool   IsRecording      => _sessionOpen && _writer != null;
    public string CurrentTracePath => _currentTracePath;
    public int    RecordedSteps    => _stepCounter;

    public bool ShouldRecord =>
        enableTraceForThisRobot &&
        GlobalTraceEnabled &&
        (!Application.isBatchMode || AllowInBatchMode);

    public static string LatestTracePath { get; private set; } = string.Empty;

    private void Awake()
    {
        _robot = GetComponent<RobotController>();
    }

    private void OnDisable()
    {
        CloseSession("OnDisable");
    }

    private void OnDestroy()
    {
        CloseSession("OnDestroy");
    }

    private void OnApplicationQuit()
    {
        CloseSession("ApplicationQuit");
    }

    /// <summary>Starts a fresh trace file with world seed, dimension, and robot spawn metadata.</summary>
    public string StartNewSession(string reason = "Auto")
    {
        if (_robot == null) _robot = GetComponent<RobotController>();
        if (_robot == null) return string.Empty;

        CloseSession("NewSession");

        try
        {
            if (!Directory.Exists(TraceDirectory))
                Directory.CreateDirectory(TraceDirectory);

            string safeName = SanitizeFileName(_robot.DeviceName);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            _currentTracePath = Path.Combine(TraceDirectory, $"{safeName}_{stamp}.trace.md");

            _writer = new StreamWriter(_currentTracePath, append: false, Encoding.UTF8)
            {
                AutoFlush = true
            };

            _sessionStartRealtime = Time.realtimeSinceStartup;
            _stepCounter = 0;
            _sessionOpen = true;
            LatestTracePath = _currentTracePath;

            var wm = _robot.Sensor != null ? _robot.Sensor.World : VoxelWorldManager.Instance;
            string dimId = wm != null && wm.CurrentDimensionProfile != null
                ? wm.CurrentDimensionProfile.dimensionId
                : (DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimensionId : "unknown");
            string dimName = wm != null && wm.CurrentDimensionProfile != null
                ? wm.CurrentDimensionProfile.dimensionName
                : dimId;
            int activeSeed = wm != null ? wm.Seed : 0;
            int masterSeed = wm != null ? wm.MasterSeed : 0;

            Vector3 spawnPos = transform.position;
            Vector3Int spawnCell = _robot.CurrentGridCell;
            Vector3Int facing = _robot.FacingDirection;
            var motor = _robot.Motor;

            _writer.WriteLine($"# Robot Step-by-Step Trace — {_robot.DeviceName}");
            _writer.WriteLine();
            _writer.WriteLine($"- **Started (UTC):** {DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)}");
            _writer.WriteLine($"- **Trigger:** {reason}");
            _writer.WriteLine($"- **Dimension:** `{dimId}` ({dimName})");
            _writer.WriteLine($"- **World Seed:** `{activeSeed}` (MasterSeed: `{masterSeed}`)");
            _writer.WriteLine($"- **Spawn Cell:** `{spawnCell}` · **WorldPos:** `({spawnPos.x.ToString("F3", CultureInfo.InvariantCulture)}, {spawnPos.y.ToString("F3", CultureInfo.InvariantCulture)}, {spawnPos.z.ToString("F3", CultureInfo.InvariantCulture)})`");
            _writer.WriteLine($"- **Initial Facing:** `{FormatFacing(facing)}`");
            if (motor != null)
            {
                Vector3 cSize = motor.ColliderSize;
                _writer.WriteLine(
                    $"- **Motor Tuning:** `speed={motor.MoveSpeed.ToString("F2", CultureInfo.InvariantCulture)}`, " +
                    $"`turnSpeed={motor.TurnSpeed.ToString("F1", CultureInfo.InvariantCulture)}`, " +
                    $"`stepHeight={motor.StepHeight.ToString("F3", CultureInfo.InvariantCulture)}`, " +
                    $"`collider=({cSize.x.ToString("F2", CultureInfo.InvariantCulture)},{cSize.y.ToString("F2", CultureInfo.InvariantCulture)},{cSize.z.ToString("F2", CultureInfo.InvariantCulture)})`");
            }
            _writer.WriteLine();
            _writer.WriteLine("## Step Log");
            _writer.WriteLine("| # | Time | Cell | Facing | Ground | Surroundings (Ahead / Behind / Left / Right / Above / Below) | Action | Result | After Cell | DriftXZ | Notes |");
            _writer.WriteLine("|---:|---:|---|---|:---:|---|---|---|---:|---:|---|");

            return _currentTracePath;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[RobotTraceLogger] Failed to open trace file: {ex.Message}");
            _sessionOpen = false;
            _writer = null;
            return string.Empty;
        }
    }

    public void LogEvent(string category, string message)
    {
        if (!ShouldRecord) return;
        EnsureSessionOpen(category);
        if (_writer == null) return;

        float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - _sessionStartRealtime);
        string cleanMsg = (message ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("|", "/");
        _writer.WriteLine($"| - | +{elapsed.ToString("F2", CultureInfo.InvariantCulture)}s | `{(_robot != null ? _robot.CurrentGridCell.ToString() : "?")}` | `{FormatFacing(_robot != null ? _robot.FacingDirection : Vector3Int.forward)}` | - | *EVENT* | **{category}** | INFO | - | - | {cleanMsg} |");
    }

    /// <summary>Captures pre-action state and all 6 sensor probes right before an action begins.</summary>
    public void BeginStep(string actionLabel)
    {
        if (!ShouldRecord) return;
        EnsureSessionOpen("Action");
        if (_writer == null || _robot == null) return;

        // If a previous step was never closed (e.g. cancelled mid-flight), flush it first.
        if (_hasPendingStep)
            EndStep(succeeded: false, noteOverride: "Superseded");

        _hasPendingStep          = true;
        _pendingAction           = actionLabel ?? "Action";
        _pendingBeforeCell       = _robot.CurrentGridCell;
        _pendingBeforePos        = transform.position;
        _pendingFacing           = _robot.FacingDirection;
        _pendingGrounded         = _robot.Motor != null && _robot.Motor.IsGrounded;
        _pendingSurroundings     = CaptureSurroundingsSummary();
        _pendingStartRealtime    = Time.realtimeSinceStartup;
        _pendingStartSeams       = _robot.Motor != null ? _robot.Motor.TotalChunkSeamsCrossed : 0;
        _pendingStartRecoveries  = _robot.Motor != null ? _robot.Motor.TotalStepOverRecoveries : 0;
    }

    /// <summary>Finalizes the in-flight step with exact outcome, post-step cell, XZ drift, and diagnostics.</summary>
    public void EndStep(bool succeeded, string noteOverride = null)
    {
        if (!_hasPendingStep || _writer == null || _robot == null)
        {
            _hasPendingStep = false;
            return;
        }

        _hasPendingStep = false;
        _stepCounter++;

        float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - _sessionStartRealtime);
        float stepMs  = Mathf.Max(0f, (Time.realtimeSinceStartup - _pendingStartRealtime) * 1000f);

        Vector3 afterPos = transform.position;
        Vector3Int afterCell = _robot.CurrentGridCell;
        float dx = afterPos.x - (afterCell.x + 0.5f);
        float dz = afterPos.z - (afterCell.z + 0.5f);
        float drift = Mathf.Sqrt(dx * dx + dz * dz);

        int seamsDelta = _robot.Motor != null ? (_robot.Motor.TotalChunkSeamsCrossed - _pendingStartSeams) : 0;
        int recDelta   = _robot.Motor != null ? (_robot.Motor.TotalStepOverRecoveries - _pendingStartRecoveries) : 0;

        string resultStr = succeeded ? "OK" : "FAIL";
        _sb.Clear();
        _sb.Append(stepMs.ToString("F0", CultureInfo.InvariantCulture)).Append("ms");
        if (seamsDelta > 0) _sb.Append(" · seam+");
        if (recDelta > 0)   _sb.Append(" · stepOver+");
        if (!succeeded && _robot.LastDiagnostic.HasFailure)
        {
            _sb.Append(" · ").Append(_robot.LastDiagnostic.FormatSummary().Replace("|", "/"));
        }
        if (!string.IsNullOrEmpty(noteOverride))
        {
            _sb.Append(" · ").Append(noteOverride.Replace("|", "/"));
        }

        _writer.WriteLine(
            $"| {_stepCounter} | +{elapsed.ToString("F2", CultureInfo.InvariantCulture)}s | `{_pendingBeforeCell}` | `{FormatFacing(_pendingFacing)}` | {(_pendingGrounded ? "Y" : "N")} | {_pendingSurroundings} | `{_pendingAction}` | **{resultStr}** | `{afterCell}` | {drift.ToString("F4", CultureInfo.InvariantCulture)}m | {_sb} |");
    }

    /// <summary>Logs an immediate rejected/failed action (e.g., blocked by wall or not grounded) in one call.</summary>
    public void RecordImmediateFailure(string actionLabel)
    {
        if (!ShouldRecord) return;
        BeginStep(actionLabel);
        EndStep(succeeded: false);
    }

    public void CloseSession(string reason = "Closed")
    {
        if (!_sessionOpen) return;

        if (_hasPendingStep)
            EndStep(succeeded: false, noteOverride: reason);

        try
        {
            if (_writer != null)
            {
                _writer.WriteLine();
                _writer.WriteLine($"---");
                _writer.WriteLine($"*Trace ended ({reason}) — Total steps recorded: {_stepCounter}*");
                _writer.Flush();
                _writer.Dispose();
                _writer = null;
            }

            // Mirror to latest_trace.md for quick inspection
            if (!string.IsNullOrEmpty(_currentTracePath) && File.Exists(_currentTracePath))
            {
                string latestPath = Path.Combine(TraceDirectory, "latest_trace.md");
                File.Copy(_currentTracePath, latestPath, overwrite: true);
            }
        }
        catch { }

        _sessionOpen = false;
    }

    private void EnsureSessionOpen(string reason)
    {
        if (!_sessionOpen || _writer == null)
            StartNewSession(reason);
    }

    private string CaptureSurroundingsSummary()
    {
        if (_robot == null || _robot.Sensor == null) return "no-sensor";
        var s = _robot.Sensor;

        _sb.Clear();
        _sb.Append("A:"); AppendProbe(_sb, s.ProbeAhead());
        _sb.Append(" / B:"); AppendProbe(_sb, s.ProbeBehind());
        _sb.Append(" / L:"); AppendProbe(_sb, s.ProbeLeft());
        _sb.Append(" / R:"); AppendProbe(_sb, s.ProbeRight());
        _sb.Append(" / U:"); AppendProbe(_sb, s.ProbeAbove());
        _sb.Append(" / D:"); AppendProbe(_sb, s.ProbeBelow());
        return _sb.ToString();
    }

    private static void AppendProbe(StringBuilder sb, VoxelBodySensor.VoxelCellProbe p)
    {
        if (p.IsUnloadedChunk)
        {
            sb.Append("UNLOADED");
            return;
        }
        if (p.BlockId == 0)
        {
            sb.Append("Air");
            return;
        }
        if (p.IsPassableClutter)
        {
            sb.Append("CLUT#").Append(p.BlockId).Append('(').Append(ShortName(p.BlockName)).Append(')');
            return;
        }
        sb.Append(p.IsBlocked ? "BLK#" : "PASS#").Append(p.BlockId).Append('(').Append(ShortName(p.BlockName)).Append(')');
    }

    private static string ShortName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "?";
        string clean = name.Replace("Backrooms ", "").Replace("|", "/");
        return clean.Length > 18 ? clean.Substring(0, 18) : clean;
    }

    private static string FormatFacing(Vector3Int f)
    {
        if (f.z > 0) return "N(+Z)";
        if (f.z < 0) return "S(-Z)";
        if (f.x > 0) return "E(+X)";
        if (f.x < 0) return "W(-X)";
        return f.ToString();
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Robot";
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            sb.Append(Array.IndexOf(invalid, c) >= 0 || c == ' ' ? '_' : c);
        }
        return sb.ToString();
    }
}
