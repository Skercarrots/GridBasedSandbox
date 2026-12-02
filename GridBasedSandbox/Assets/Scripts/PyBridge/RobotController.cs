// RobotController.cs
// Handles Unity-side robot movement by delegating to VoxelGridMotor & VoxelBodySensor.
// Tracks GridSystem cell occupancy as the robot moves across cells, unregisters cleanly
// on Disable/Destroy, and records structured failure reasons for debugging overlays.

using System;
using UnityEngine;

[RequireComponent(typeof(VoxelGridMotor))]
[RequireComponent(typeof(VoxelBodySensor))]
public class RobotController : MonoBehaviour, IScriptableDevice
{
    // ── IScriptableDevice ──────────────────────────────────────────────────

    public string DeviceName   => gameObject.name; // e.g. "Robot_A"
    public string DeviceType   => "robot";
    public string VariableName => "robot";         // player writes: robot.move(1)
    public bool   IsAnimating  => Motor != null && Motor.IsBusy;

    public BaseDeviceAPI CreateAPI(ScriptRunner runner)
        => new RobotAPI(this, runner);

    // ── Composed components ─────────────────────────────────────────────────

    public VoxelGridMotor   Motor       { get; private set; }
    public VoxelBodySensor  Sensor      { get; private set; }
    public ScriptRunner     Runner      { get; private set; }
    public RobotTraceLogger TraceLogger { get; private set; }

    public Vector3Int                    CurrentGridCell    => Sensor != null ? Sensor.OccupiedBlock() : Vector3Int.FloorToInt(transform.position);
    public Vector3Int                    FacingDirection    => Sensor != null ? Sensor.FacingDirection() : Vector3Int.forward;
    public VoxelGridMotor.StepDiagnostic LastDiagnostic     => Motor != null ? Motor.LastDiagnostic : default;
    public string                        LastFailureReason  => Motor != null ? Motor.LastFailureReason : string.Empty;

    private GridSystem  _gridSystem;
    private Vector3Int? _occupiedGridCell;
    private bool        _initialized;
    private bool        _traceHandledByChain;

    private void Awake()
    {
        EnsureInitialized();
    }

    public void EnsureInitialized()
    {
        if (_initialized && Motor != null && Sensor != null) return;
        _initialized = true;

        Motor       = GetComponent<VoxelGridMotor>();
        Sensor      = GetComponent<VoxelBodySensor>();
        Runner      = GetComponent<ScriptRunner>();
        TraceLogger = GetComponent<RobotTraceLogger>();
        if (TraceLogger == null)
            TraceLogger = gameObject.AddComponent<RobotTraceLogger>();
        Motor?.EnsureInitialized();

        if (Motor != null)
        {
            Motor.OnGridCellChanged -= HandleMotorGridCellChanged;
            Motor.OnGridCellChanged += HandleMotorGridCellChanged;
            Motor.OnActionCompleted -= HandleMotorActionCompleted;
            Motor.OnActionCompleted += HandleMotorActionCompleted;
        }
    }

    // ── Lifecycle & Grid Occupancy Sync ────────────────────────────────────

    private void OnEnable()
    {
        EnsureInitialized();
        DeviceRegistry.Register(this);

        if (Motor != null)
        {
            Motor.OnGridCellChanged -= HandleMotorGridCellChanged;
            Motor.OnGridCellChanged += HandleMotorGridCellChanged;
            Motor.OnActionCompleted -= HandleMotorActionCompleted;
            Motor.OnActionCompleted += HandleMotorActionCompleted;
        }
    }

    private void OnDisable()
    {
        if (Motor != null)
        {
            Motor.OnGridCellChanged -= HandleMotorGridCellChanged;
            Motor.OnActionCompleted -= HandleMotorActionCompleted;
        }

        ReleaseGridOccupancy();
        DeviceRegistry.Unregister(this);
    }

    private void HandleMotorActionCompleted(bool succeeded)
    {
        if (_traceHandledByChain)
        {
            _traceHandledByChain = false;
            return;
        }
        TraceLogger?.EndStep(succeeded);
    }

    private void OnDestroy()
    {
        ReleaseGridOccupancy();
        DeviceRegistry.Unregister(this);
    }

    /// <summary>Binds this robot to a <see cref="GridSystem"/> cell so occupancy moves with the robot and releases on destroy.</summary>
    public void BindGridOccupancy(GridSystem grid, Vector3Int cell)
    {
        if (_gridSystem != null && _occupiedGridCell.HasValue && (_gridSystem != grid || _occupiedGridCell.Value != cell))
        {
            _gridSystem.ReleaseCellWithoutDestroy(_occupiedGridCell.Value, gameObject);
        }

        _gridSystem = grid;
        _occupiedGridCell = cell;

        if (_gridSystem != null)
            _gridSystem.PlaceObjectInCell(cell, gameObject);
    }

    public void ReleaseGridOccupancy()
    {
        if (_gridSystem != null && _occupiedGridCell.HasValue)
        {
            _gridSystem.ReleaseCellWithoutDestroy(_occupiedGridCell.Value, gameObject);
        }
        else if (_gridSystem != null)
        {
            _gridSystem.UnregisterObject(gameObject);
        }

        _occupiedGridCell = null;
    }

    private void HandleMotorGridCellChanged(Vector3Int fromCell, Vector3Int toCell)
    {
        if (_gridSystem == null)
        {
            var placed = GetComponent<PlacedItem>();
            if (placed != null && placed.BoundGridSystem != null)
            {
                _gridSystem = placed.BoundGridSystem;
                _occupiedGridCell = placed.RegisteredGridCell;
            }
        }

        if (_gridSystem == null) return;

        Vector3Int prev = _occupiedGridCell ?? fromCell;
        _gridSystem.MoveObjectCell(prev, toCell, gameObject);
        _occupiedGridCell = toCell;

        var placedItem = GetComponent<PlacedItem>();
        if (placedItem != null)
            placedItem.UpdateTrackedGridCell(_gridSystem, toCell);
    }

    // ── Actions (called by RobotAPI via ScriptRunner.EnqueueAndWait) ───────

    public bool MoveForward() => MoveForwardSteps(1);

    /// <summary>Moves forward up to <paramref name="steps"/> consecutive voxels without braking between clear cells.</summary>
    public bool MoveForwardSteps(int steps)
    {
        EnsureInitialized();
        if (steps < 1) return false;
        if (Motor.IsBusy) return false;

        string actionTag = steps > 1 ? $"MoveForward(1/{steps})" : "MoveForward";

        if (!Motor.IsGrounded && !Motor.PreserveAirMomentum)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            TraceLogger?.RecordImmediateFailure(actionTag);
            return false;
        }

        var ahead = Sensor.ProbeAhead();
        if (ahead.IsBlocked)
        {
            string reason = ahead.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Ahead)";
            Motor.RecordExternalFailure(reason, ahead);
            TraceLogger?.RecordImmediateFailure(actionTag);
            return false;
        }

        TraceLogger?.BeginStep(actionTag);
        _traceHandledByChain = steps > 1;
        int chainIdx = 1;

        bool started = Motor.StepInDirection(
            transform.forward,
            maxSteps: steps,
            canAdvanceToCell: steps > 1 ? (Func<Vector3Int, bool>)(nextCell =>
            {
                var p = Sensor.ProbeCell(nextCell, forGroundSupport: false);
                if (p.IsBlocked)
                {
                    string reason = p.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Ahead)";
                    Motor.RecordExternalFailure(reason, p);
                    return false;
                }
                return true;
            }) : null,
            onStepUnitFinished: steps > 1 ? (Action<Vector3Int, Vector3Int, bool>)((fromC, toC, ok) =>
            {
                TraceLogger?.EndStep(ok);
                chainIdx++;
                if (ok && chainIdx <= steps && Motor.IsBusy)
                    TraceLogger?.BeginStep($"MoveForward({chainIdx}/{steps})");
            }) : null);

        if (!started)
        {
            _traceHandledByChain = false;
            TraceLogger?.EndStep(false);
        }
        return started;
    }

    public bool MoveBack() => MoveBackSteps(1);

    /// <summary>Moves backward up to <paramref name="steps"/> consecutive voxels without braking between clear cells.</summary>
    public bool MoveBackSteps(int steps)
    {
        EnsureInitialized();
        if (steps < 1) return false;
        if (Motor.IsBusy) return false;

        string actionTag = steps > 1 ? $"MoveBack(1/{steps})" : "MoveBack";

        if (!Motor.IsGrounded && !Motor.PreserveAirMomentum)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            TraceLogger?.RecordImmediateFailure(actionTag);
            return false;
        }

        var behind = Sensor.ProbeBehind();
        if (behind.IsBlocked)
        {
            string reason = behind.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Behind)";
            Motor.RecordExternalFailure(reason, behind);
            TraceLogger?.RecordImmediateFailure(actionTag);
            return false;
        }

        TraceLogger?.BeginStep(actionTag);
        _traceHandledByChain = steps > 1;
        int chainIdx = 1;

        bool started = Motor.StepInDirection(
            -transform.forward,
            maxSteps: steps,
            canAdvanceToCell: steps > 1 ? (Func<Vector3Int, bool>)(nextCell =>
            {
                var p = Sensor.ProbeCell(nextCell, forGroundSupport: false);
                if (p.IsBlocked)
                {
                    string reason = p.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Behind)";
                    Motor.RecordExternalFailure(reason, p);
                    return false;
                }
                return true;
            }) : null,
            onStepUnitFinished: steps > 1 ? (Action<Vector3Int, Vector3Int, bool>)((fromC, toC, ok) =>
            {
                TraceLogger?.EndStep(ok);
                chainIdx++;
                if (ok && chainIdx <= steps && Motor.IsBusy)
                    TraceLogger?.BeginStep($"MoveBack({chainIdx}/{steps})");
            }) : null);

        if (!started)
        {
            _traceHandledByChain = false;
            TraceLogger?.EndStep(false);
        }
        return started;
    }

    public bool TurnLeft()
    {
        EnsureInitialized();
        TraceLogger?.BeginStep("TurnLeft");
        _traceHandledByChain = false;
        bool ok = Motor.TurnBy(-90f);
        if (!ok) TraceLogger?.EndStep(false);
        return ok;
    }

    public bool TurnRight()
    {
        EnsureInitialized();
        TraceLogger?.BeginStep("TurnRight");
        _traceHandledByChain = false;
        bool ok = Motor.TurnBy(90f);
        if (!ok) TraceLogger?.EndStep(false);
        return ok;
    }

    // ── Jump actions ────────────────────────────────────────────────────────

    /// <summary>Vertical jump in place. Requires: grounded + full apex headroom clear.</summary>
    public bool Jump()
    {
        EnsureInitialized();

        if (Motor.IsBusy) return false;

        if (!Motor.IsGrounded)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            TraceLogger?.RecordImmediateFailure("Jump");
            return false;
        }

        if (!Sensor.CanJump(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            TraceLogger?.RecordImmediateFailure("Jump");
            return false;
        }

        TraceLogger?.BeginStep("Jump");
        _traceHandledByChain = false;
        bool ok = Motor.Jump();
        if (!ok) TraceLogger?.EndStep(false);
        return ok;
    }

    /// <summary>Jump forward onto a 1-block-higher surface.</summary>
    public bool JumpForward()
    {
        EnsureInitialized();

        if (Motor.IsBusy) return false;

        if (!Motor.IsGrounded)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            TraceLogger?.RecordImmediateFailure("JumpForward");
            return false;
        }

        if (!Sensor.CanJumpAhead(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            TraceLogger?.RecordImmediateFailure("JumpForward");
            return false;
        }

        TraceLogger?.BeginStep("JumpForward");
        _traceHandledByChain = false;
        bool ok = Motor.JumpInDirection(transform.forward);
        if (!ok) TraceLogger?.EndStep(false);
        return ok;
    }

    /// <summary>Jump backward onto a 1-block-higher surface behind the robot.</summary>
    public bool JumpBack()
    {
        EnsureInitialized();

        if (Motor.IsBusy) return false;

        if (!Motor.IsGrounded)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            TraceLogger?.RecordImmediateFailure("JumpBack");
            return false;
        }

        if (!Sensor.CanJumpBehind(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            TraceLogger?.RecordImmediateFailure("JumpBack");
            return false;
        }

        TraceLogger?.BeginStep("JumpBack");
        _traceHandledByChain = false;
        bool ok = Motor.JumpInDirection(-transform.forward);
        if (!ok) TraceLogger?.EndStep(false);
        return ok;
    }
}
