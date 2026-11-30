// RobotController.cs
// Handles Unity-side robot movement by delegating to VoxelGridMotor & VoxelBodySensor.
// Tracks GridSystem cell occupancy as the robot moves across cells, unregisters cleanly
// on Disable/Destroy, and records structured failure reasons for debugging overlays.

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

    public VoxelGridMotor  Motor  { get; private set; }
    public VoxelBodySensor Sensor { get; private set; }
    public ScriptRunner    Runner { get; private set; }

    public Vector3Int                    CurrentGridCell    => Sensor != null ? Sensor.OccupiedBlock() : Vector3Int.FloorToInt(transform.position);
    public Vector3Int                    FacingDirection    => Sensor != null ? Sensor.FacingDirection() : Vector3Int.forward;
    public VoxelGridMotor.StepDiagnostic LastDiagnostic     => Motor != null ? Motor.LastDiagnostic : default;
    public string                        LastFailureReason  => Motor != null ? Motor.LastFailureReason : string.Empty;

    private GridSystem  _gridSystem;
    private Vector3Int? _occupiedGridCell;
    private bool        _initialized;

    private void Awake()
    {
        EnsureInitialized();
    }

    public void EnsureInitialized()
    {
        if (_initialized && Motor != null && Sensor != null) return;
        _initialized = true;

        Motor  = GetComponent<VoxelGridMotor>();
        Sensor = GetComponent<VoxelBodySensor>();
        Runner = GetComponent<ScriptRunner>();
        Motor?.EnsureInitialized();

        if (Motor != null)
        {
            Motor.OnGridCellChanged -= HandleMotorGridCellChanged;
            Motor.OnGridCellChanged += HandleMotorGridCellChanged;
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
        }
    }

    private void OnDisable()
    {
        if (Motor != null)
            Motor.OnGridCellChanged -= HandleMotorGridCellChanged;

        ReleaseGridOccupancy();
        DeviceRegistry.Unregister(this);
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

    public bool MoveForward()
    {
        EnsureInitialized();

        if (Motor.IsBusy)
            return false;

        if (!Motor.IsGrounded && !Motor.PreserveAirMomentum)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            return false;
        }

        var ahead = Sensor.ProbeAhead();
        if (ahead.IsBlocked)
        {
            string reason = ahead.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Ahead)";
            Motor.RecordExternalFailure(reason, ahead);
            return false;
        }

        return Motor.StepInDirection(transform.forward);
    }

    public bool MoveBack()
    {
        EnsureInitialized();

        if (Motor.IsBusy)
            return false;

        if (!Motor.IsGrounded && !Motor.PreserveAirMomentum)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            return false;
        }

        var behind = Sensor.ProbeBehind();
        if (behind.IsBlocked)
        {
            string reason = behind.IsUnloadedChunk ? "UnloadedChunk" : "BlockedByVoxel(Behind)";
            Motor.RecordExternalFailure(reason, behind);
            return false;
        }

        return Motor.StepInDirection(-transform.forward);
    }

    public bool TurnLeft()
    {
        EnsureInitialized();
        return Motor.TurnBy(-90f);
    }

    public bool TurnRight()
    {
        EnsureInitialized();
        return Motor.TurnBy(90f);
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
            return false;
        }

        if (!Sensor.CanJump(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            return false;
        }

        return Motor.Jump();
    }

    /// <summary>Jump forward onto a 1-block-higher surface.</summary>
    public bool JumpForward()
    {
        EnsureInitialized();

        if (Motor.IsBusy) return false;

        if (!Motor.IsGrounded)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            return false;
        }

        if (!Sensor.CanJumpAhead(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            return false;
        }

        return Motor.JumpInDirection(transform.forward);
    }

    /// <summary>Jump backward onto a 1-block-higher surface behind the robot.</summary>
    public bool JumpBack()
    {
        EnsureInitialized();

        if (Motor.IsBusy) return false;

        if (!Motor.IsGrounded)
        {
            Motor.RecordExternalFailure("NotGrounded", Sensor.ProbeBelow());
            return false;
        }

        if (!Sensor.CanJumpBehind(out var blocker, out string reason))
        {
            Motor.RecordExternalFailure(reason, blocker);
            return false;
        }

        return Motor.JumpInDirection(-transform.forward);
    }
}
