// VoxelGridMotor.cs
// Reusable physics-driven mover for anything that needs to travel the voxel
// world exactly one voxel (1 unit) at a time, or turn in exact 90° steps —
// robots today, but any future mobile device (drones, carts, critters...)
// can add this component instead of reimplementing movement.
//
// Features:
// • Deterministic dt-accumulated step/turn/jump timers (works identically in
//   Play Mode and headless Edit-Mode Physics.Simulate verification).
// • Micro-voxel rim & passable floor clutter step-over (clears 1-4 micro-voxel
//   floor paper props and chunk-border mesh seams cleanly without stalling).
// • Chunk-border physics readiness guard (VoxelWorldManager.EnsurePhysicsReadyAt).
// • Exact 90° cardinal yaw snapping and post-step transform synchronization
//   (eliminates 1-frame RigidbodyInterpolation drift).
// • Rich stall/failure diagnostics capturing blocking BlockId, BlockName, and
//   exact blocking Collider name + layer.

using System;
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class VoxelGridMotor : MonoBehaviour
{
    public enum MotorState
    {
        Idle    = 0,
        Moving  = 1,
        Turning = 2,
        Jumping = 3,
        Stalled = 4
    }

    public readonly struct StepDiagnostic
    {
        public readonly MotorState State;
        public readonly string     FailureReason;
        public readonly Vector3Int BlockedCell;
        public readonly byte       BlockedBlockId;
        public readonly string     BlockedBlockName;
        public readonly string     BlockingColliderName;
        public readonly string     BlockingColliderLayer;
        public readonly float      Timestamp;

        public bool HasFailure => !string.IsNullOrEmpty(FailureReason);

        public StepDiagnostic(
            MotorState state,
            string failureReason,
            Vector3Int blockedCell,
            byte blockedBlockId,
            string blockedBlockName,
            string blockingColliderName,
            string blockingColliderLayer,
            float timestamp)
        {
            State                 = state;
            FailureReason         = failureReason ?? string.Empty;
            BlockedCell           = blockedCell;
            BlockedBlockId        = blockedBlockId;
            BlockedBlockName      = blockedBlockName ?? string.Empty;
            BlockingColliderName  = blockingColliderName ?? string.Empty;
            BlockingColliderLayer = blockingColliderLayer ?? string.Empty;
            Timestamp             = timestamp;
        }

        public string FormatSummary()
        {
            if (!HasFailure) return "OK";
            string blockPart = BlockedBlockId != 0
                ? $" | Block #{BlockedBlockId} '{BlockedBlockName}' @ {BlockedCell}"
                : (!string.IsNullOrEmpty(BlockedBlockName) ? $" | {BlockedBlockName} @ {BlockedCell}" : string.Empty);
            string colPart = !string.IsNullOrEmpty(BlockingColliderName)
                ? $" | Collider '{BlockingColliderName}' [{BlockingColliderLayer}]"
                : string.Empty;
            return $"{FailureReason}{blockPart}{colPart}";
        }
    }

    /// <summary>Live registry of active physics-driven voxel motors so VoxelWorldManager
    /// keeps chunk colliders active under robots without any FindObjectsByType scans.</summary>
    public static readonly List<VoxelGridMotor> ActiveMotors = new();

    private void OnEnable()
    {
        EnsureInitialized();
        if (!ActiveMotors.Contains(this))
            ActiveMotors.Add(this);
    }

    private void OnDisable()
    {
        RestoreTurnColliderSize();
        ActiveMotors.Remove(this);
    }

    [Header("Speed")]
    [Tooltip("Units (voxels) per second for a single move step. Change at runtime with SetMoveSpeed().")]
    [SerializeField] private float moveSpeed = 2f;

    [Tooltip("Degrees per second for turn_left/turn_right. Change at runtime with SetTurnSpeed().")]
    [SerializeField] private float turnSpeed = 220f;

    [Header("Gravity")]
    [Tooltip("Same shape as PlayerController's gravity — negative, applied via AddForce.")]
    [SerializeField] private float gravity = -28f;
    [SerializeField] private float maxFallSpeed = 40f;

    [Header("Jump")]
    [Tooltip("Max jump apex height in units. 1.25 clears a 1-block step with margin. " +
             "Jump velocity is computed as sqrt(2 * |gravity| * jumpHeight).")]
    [SerializeField] private float jumpHeight = 1.25f;

    [Header("Step-Over & Rim Clearance")]
    [Tooltip("Enables smooth step-over across flat passable floor clutter (e.g. paper sheets up to 12.5cm) and chunk-seam mesh lips.")]
    [SerializeField] private bool enableStepOver = true;

    [Tooltip("Maximum vertical rim height (meters) the robot can smoothly step over while walking on flat ground.")]
    [Range(0f, 0.45f)]
    [SerializeField] private float stepHeight = 0.16f;

    [Header("Ground Check")]
    [Tooltip("Layers considered ground/terrain — set to your voxel chunk layer.")]
    [SerializeField] private LayerMask groundLayers;
    [SerializeField] private float groundCheckRadius = 0.3f;
    [Tooltip("Small upward nudge applied to collider bottom when placing the ground-check sphere.")]
    [SerializeField] private float groundCheckOffset = 0.06f;

    [Header("Arrival Tolerance")]
    [SerializeField] private float positionEpsilon = 0.02f;
    [SerializeField] private float rotationEpsilonDeg = 0.5f;

    [Header("Airborne Physics")]
    [Tooltip("If true, the robot preserves horizontal velocity when stepping off a ledge into mid-air, behaving like a launched projectile until landing.")]
    [SerializeField] private bool preserveAirMomentum = false;

    private Rigidbody       _rb;
    private Collider        _col;
    private VoxelBodySensor _sensor;
    private bool            _initialized;

    private Vector3?    _targetPos;
    private Quaternion? _targetRot;
    private Vector3?    _stepOrigin;
    private Vector3Int  _stepOriginCell;
    private Vector3Int  _stepTargetCell;

    // Seamless multi-voxel step chaining (eliminates stop-and-go pauses on robot.move(N) in Overworld/Backrooms)
    private int                                  _chainStepsRemaining;
    private int                                  _chainStepsCompleted;
    private Vector3                              _chainDirection;
    private Func<Vector3Int, bool>               _chainCanAdvance;
    private Action<Vector3Int, Vector3Int, bool> _onChainStepFinished;

    // Deterministic dt-accumulated timers (work identically in Play Mode and headless Physics.Simulate)
    private float _stepElapsed;
    private float _stepDurationLimit;
    private float _turnElapsed;
    private float _turnDurationLimit;
    private float _jumpElapsed;
    private float _jumpDurationLimit;

    private bool _isGrounded;
    private bool _wasAirborneInMomentum;
    private bool _isJumping;
    private bool _stepOverActiveThisTick;
    private bool _recoveredThisStep;
    private bool _stalledLatch;

    // Temporary inscribed-width BoxCollider shrink while turning in place so a 0.85m square
    // collider (0.601m corner half-diagonal at 45°) never punches into adjacent voxel walls
    // or shoves the robot ~10cm off-grid when turning inside 1-wide corridors.
    private const float MaxSafeTurnBoxWidth = 0.66f; // 0.66 * sqrt(2) / 2 = 0.467m < 0.50m cell half-width
    private bool    _turnColliderShrunk;
    private Vector3 _restingBoxSize = new Vector3(0.85f, 0.95f, 0.85f);

    // Zero-GC physics query buffers
    private readonly Collider[]   _overlapBuf = new Collider[16];
    private readonly RaycastHit[] _rayBuf     = new RaycastHit[16];

    public bool           IsBusy                  => _targetPos.HasValue || _targetRot.HasValue || _isJumping;
    public bool           IsGrounded              => _isGrounded;
    public bool           LastStepSucceeded       { get; private set; } = true;
    public int            LastChainStepsCompleted => _chainStepsCompleted;
    public bool           PreserveAirMomentum     { get => preserveAirMomentum; set => preserveAirMomentum = value; }
    public float          MoveSpeed               => moveSpeed;
    public float          TurnSpeed               => turnSpeed;
    public float          JumpHeight              { get => jumpHeight; set => jumpHeight = Mathf.Clamp(value, 0.2f, 4f); }
    public float          StepHeight              { get => stepHeight; set => stepHeight = Mathf.Clamp(value, 0f, 0.45f); }
    public bool           EnableStepOver          { get => enableStepOver; set => enableStepOver = value; }
    public Vector3?       CurrentTargetPos        => _targetPos;
    public Vector3Int     CurrentTargetCell       => _stepTargetCell;
    public Vector3        CurrentVelocity         => _rb != null ? _rb.linearVelocity : Vector3.zero;
    public MotorState     State                   { get; private set; } = MotorState.Idle;
    public StepDiagnostic LastDiagnostic          { get; private set; }
    public string         LastFailureReason       => LastDiagnostic.FailureReason;
    public int            TotalStepsCompleted     { get; private set; }
    public int            TotalStallCount         { get; private set; }
    public int            TotalStepOverRecoveries { get; private set; }
    public int            TotalChunkSeamsCrossed  { get; private set; }

    public event Action<Vector3Int, Vector3Int> OnGridCellChanged;
    /// <summary>Fired whenever a single movement, turn, or jump finishes (arg = succeeded).</summary>
    public event Action<bool> OnActionCompleted;

    public Vector3 ColliderSize
    {
        get
        {
            EnsureInitialized();
            if (_turnColliderShrunk) return _restingBoxSize;
            return _col is BoxCollider box ? box.size : Vector3.one;
        }
        set
        {
            EnsureInitialized();
            if (_col is BoxCollider box)
            {
                Vector3 clamped = new Vector3(
                    Mathf.Clamp(value.x, 0.2f, 0.98f),
                    Mathf.Clamp(value.y, 0.2f, 0.99f),
                    Mathf.Clamp(value.z, 0.2f, 0.98f));
                _restingBoxSize = clamped;
                if (_turnColliderShrunk)
                {
                    box.size = new Vector3(
                        Mathf.Min(clamped.x, MaxSafeTurnBoxWidth),
                        clamped.y,
                        Mathf.Min(clamped.z, MaxSafeTurnBoxWidth));
                }
                else
                {
                    box.size = clamped;
                }
                // Keep bottom at local Y = +0.025m (matching Robot_A feet pivot convention)
                box.center = new Vector3(0f, clamped.y * 0.5f + 0.025f, 0f);
            }
        }
    }

    public void SetMoveSpeed(float unitsPerSecond)   => moveSpeed = Mathf.Max(0.05f, unitsPerSecond);
    public void SetTurnSpeed(float degreesPerSecond) => turnSpeed = Mathf.Max(1f, degreesPerSecond);
    public void SetStepHeight(float meters)          => stepHeight = Mathf.Clamp(meters, 0f, 0.45f);
    public void SetJumpHeight(float meters)          => jumpHeight = Mathf.Clamp(meters, 0.2f, 4f);

    public void ClearDiagnostic()
    {
        _stalledLatch = false;
        LastDiagnostic = default;
        if (!IsBusy) State = MotorState.Idle;
    }

    public void RecordExternalFailure(string reason, VoxelBodySensor.VoxelCellProbe probe, string colliderName = "", string colliderLayer = "")
    {
        _stalledLatch = true;
        State = MotorState.Stalled;
        LastStepSucceeded = false;
        LastDiagnostic = new StepDiagnostic(
            MotorState.Stalled,
            reason,
            probe.Cell,
            probe.BlockId,
            probe.BlockName,
            colliderName,
            colliderLayer,
            Time.realtimeSinceStartup);
    }

    public void ResetTelemetryCounters()
    {
        TotalStepsCompleted     = 0;
        TotalStallCount         = 0;
        TotalStepOverRecoveries = 0;
        TotalChunkSeamsCrossed  = 0;
    }

    private void Awake()
    {
        EnsureInitialized();
    }

    public void EnsureInitialized()
    {
        if (_initialized && _rb != null) return;
        _initialized = true;

        _rb     = GetComponent<Rigidbody>();
        _sensor = GetComponent<VoxelBodySensor>();

        if (_rb != null)
        {
            _rb.freezeRotation         = true;
            _rb.useGravity             = false;
            _rb.interpolation          = Application.isPlaying ? RigidbodyInterpolation.Interpolate : RigidbodyInterpolation.None;
            _rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
        }

        _col = GetComponentInChildren<Collider>();
        if (_col == null)
        {
            Debug.LogWarning($"[VoxelGridMotor] No Collider found on '{gameObject.name}' or its children. " +
                             "The robot will not be able to detect the ground.");
        }

        // AUTO-FIX 1: Ensure BoxCollider sits on top of the feet pivot (center Y = 0.5)
        // and is slightly smaller than 1.0 (0.85) so it never scrapes adjacent voxel walls or snags mesh seams.
        if (_col is BoxCollider box)
        {
            if (box.center == Vector3.zero)
            {
                box.center = new Vector3(0f, 0.5f, 0f);
                box.size   = new Vector3(0.85f, 0.95f, 0.85f);
            }

            _restingBoxSize = box.size;

            // AUTO-FIX 2: Ensure Zero Friction material so the robot glides effortlessly over chunk meshes.
            if (box.sharedMaterial == null)
            {
                box.sharedMaterial = new PhysicsMaterial("Robot_ZeroFriction")
                {
                    dynamicFriction = 0f,
                    staticFriction  = 0f,
                    bounciness      = 0f,
                    frictionCombine = PhysicsMaterialCombine.Minimum,
                    bounceCombine   = PhysicsMaterialCombine.Minimum
                };
            }
        }

        // AUTO-FIX 3: If MeshFilter is on the root object, shift it up to local Y=0.5 so feet sit on ground.
        var mf = GetComponent<MeshFilter>();
        var mr = GetComponent<MeshRenderer>();
        if (mf != null && mr != null)
        {
            var visual = new GameObject("Visual");
            visual.transform.SetParent(transform, false);
            visual.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale    = Vector3.one;

            var childMf = visual.AddComponent<MeshFilter>();
            childMf.sharedMesh = mf.sharedMesh;
            var childMr = visual.AddComponent<MeshRenderer>();
            childMr.sharedMaterials = mr.sharedMaterials;

            if (Application.isPlaying)
            {
                Destroy(mr);
                Destroy(mf);
            }
            else
            {
                DestroyImmediate(mr);
                DestroyImmediate(mf);
            }
        }
    }

    // ── Public commands ──────────────────────────────────────────────────

    /// <summary>Starts moving 1 (or <paramref name="maxSteps"/> chained) unit(s) in the given world-space
    /// cardinal direction. Chained steps glide continuously without decelerating between adjacent clear voxels.</summary>
    public bool StepInDirection(
        Vector3 direction,
        int maxSteps = 1,
        Func<Vector3Int, bool> canAdvanceToCell = null,
        Action<Vector3Int, Vector3Int, bool> onStepUnitFinished = null)
    {
        EnsureInitialized();
        if (IsBusy) return false;
        if (maxSteps < 1) maxSteps = 1;

        Vector3 flat = new Vector3(direction.x, 0f, direction.z);
        if (flat.sqrMagnitude < 0.0001f) return false;
        flat = RoundToCardinal(flat.normalized);

        Vector3 refPos = GetPhysicsPosition();
        Vector3 snappedOrigin = new Vector3(
            SnapToBlockCenter(refPos.x),
            refPos.y,
            SnapToBlockCenter(refPos.z));

        Vector3Int originCell = new Vector3Int(
            Mathf.FloorToInt(snappedOrigin.x),
            Mathf.RoundToInt(snappedOrigin.y),
            Mathf.FloorToInt(snappedOrigin.z));
        Vector3Int targetCell = originCell + new Vector3Int(Mathf.RoundToInt(flat.x), 0, Mathf.RoundToInt(flat.z));

        // Chunk-border physics readiness guard: ensure destination chunk collider is baked & active
        var world = _sensor != null ? _sensor.World : VoxelWorldManager.Instance;
        if (world != null)
        {
            if (!world.IsChunkLoaded(targetCell.x, targetCell.z))
            {
                var probe = _sensor != null
                    ? _sensor.ProbeCell(targetCell)
                    : new VoxelBodySensor.VoxelCellProbe(targetCell, 0, "UnloadedChunk", false, false, true, true, false, 0f);
                RecordExternalFailure("UnloadedChunk", probe);
                return false;
            }

            world.EnsurePhysicsReadyAt(targetCell.x, targetCell.y - 1, targetCell.z);
            world.EnsurePhysicsReadyAt(targetCell.x, targetCell.y, targetCell.z);
        }

        // Ensure exact cell-center alignment before entering a 1-block corridor/doorway
        if (_isGrounded && ((refPos.x - snappedOrigin.x) * (refPos.x - snappedOrigin.x) +
                            (refPos.z - snappedOrigin.z) * (refPos.z - snappedOrigin.z)) > 0.00001f)
        {
            ApplySnappedPosition(snappedOrigin);
        }

        _stalledLatch         = false;
        _recoveredThisStep    = false;
        _stepOrigin           = snappedOrigin;
        _stepOriginCell       = originCell;
        _stepTargetCell       = targetCell;
        _targetPos            = snappedOrigin + flat;
        _stepElapsed          = 0f;
        _stepDurationLimit    = ExpectedTimeout(1f, moveSpeed);
        _chainStepsRemaining  = maxSteps - 1;
        _chainStepsCompleted  = 0;
        _chainDirection       = flat;
        _chainCanAdvance      = canAdvanceToCell;
        _onChainStepFinished  = onStepUnitFinished;
        LastStepSucceeded     = false;
        State                 = MotorState.Moving;
        return true;
    }

    /// <summary>Starts turning by the given number of degrees (typically ±90).
    /// Returns false if already busy.</summary>
    public bool TurnBy(float degrees)
    {
        EnsureInitialized();
        if (IsBusy) return false;

        float currentYaw = GetPhysicsRotation().eulerAngles.y;
        float rawTargetYaw = currentYaw + degrees;
        // Snap 90-degree cardinal turns cleanly to exact multiples of 90° so 100+ turns accumulate 0° drift
        float snappedYaw = Mathf.Abs(Mathf.Repeat(degrees + 45f, 90f) - 45f) < 0.01f
            ? Mathf.Round(rawTargetYaw / 90f) * 90f
            : rawTargetYaw;

        ApplyTurnColliderSize();

        _stalledLatch      = false;
        _targetRot         = Quaternion.Euler(0f, snappedYaw, 0f);
        _turnElapsed       = 0f;
        _turnDurationLimit = ExpectedTimeout(Mathf.Abs(degrees), turnSpeed);
        State              = MotorState.Turning;
        return true;
    }

    // ── JUMPING ─────────────────────────────────────────────────────────────

    /// <summary>Vertical-only jump in place. Returns false if not grounded or busy.</summary>
    public bool Jump()
    {
        EnsureInitialized();
        if (!_isGrounded) return false;
        if (IsBusy)       return false;

        _stalledLatch      = false;
        _isJumping         = true;
        _jumpElapsed       = 0f;
        _jumpDurationLimit = 3.0f;
        LastStepSucceeded  = true;
        State              = MotorState.Jumping;

        float vJump = Mathf.Sqrt(2f * Mathf.Abs(gravity) * jumpHeight);
        Vector3 vel = _rb.linearVelocity;
        _rb.linearVelocity = new Vector3(vel.x, vJump, vel.z);
        return true;
    }

    /// <summary>Jump + 1-unit horizontal step (parabolic arc) to climb 1-block stairs.</summary>
    public bool JumpInDirection(Vector3 direction)
    {
        EnsureInitialized();
        if (!_isGrounded) return false;
        if (IsBusy)       return false;

        Vector3 flat = new Vector3(direction.x, 0f, direction.z);
        if (flat.sqrMagnitude < 0.0001f) return false;
        flat = RoundToCardinal(flat.normalized);

        Vector3 refPos = GetPhysicsPosition();
        Vector3 snappedOrigin = new Vector3(
            SnapToBlockCenter(refPos.x),
            refPos.y,
            SnapToBlockCenter(refPos.z));

        Vector3Int originCell = new Vector3Int(
            Mathf.FloorToInt(snappedOrigin.x),
            Mathf.RoundToInt(snappedOrigin.y),
            Mathf.FloorToInt(snappedOrigin.z));
        Vector3Int targetCell = originCell + new Vector3Int(Mathf.RoundToInt(flat.x), 1, Mathf.RoundToInt(flat.z));

        var world = _sensor != null ? _sensor.World : VoxelWorldManager.Instance;
        if (world != null)
        {
            if (!world.IsChunkLoaded(targetCell.x, targetCell.z))
            {
                var probe = _sensor != null
                    ? _sensor.ProbeCell(targetCell)
                    : new VoxelBodySensor.VoxelCellProbe(targetCell, 0, "UnloadedChunk", false, false, true, true, false, 0f);
                RecordExternalFailure("UnloadedChunk", probe);
                return false;
            }
            world.EnsurePhysicsReadyAt(targetCell.x, targetCell.y - 1, targetCell.z);
            world.EnsurePhysicsReadyAt(targetCell.x, targetCell.y, targetCell.z);
        }

        _stalledLatch      = false;
        _recoveredThisStep = false;
        _stepOrigin        = snappedOrigin;
        _stepOriginCell    = originCell;
        _stepTargetCell    = targetCell;
        _targetPos         = snappedOrigin + flat + Vector3.up;

        float horizSpeed   = Mathf.Max(moveSpeed, 2.8f);
        float limit        = ExpectedTimeout(1f, horizSpeed) * 1.6f;
        _stepElapsed       = 0f;
        _stepDurationLimit = limit;
        _jumpElapsed       = 0f;
        _jumpDurationLimit = limit;
        _isJumping         = true;
        LastStepSucceeded  = false;
        State              = MotorState.Jumping;

        float vJump = Mathf.Sqrt(2f * Mathf.Abs(gravity) * jumpHeight);
        Vector3 vel = _rb.linearVelocity;
        _rb.linearVelocity = new Vector3(vel.x, vJump, vel.z);

        return true;
    }

    /// <summary>Stops any active translation, rotation, or jump immediately.</summary>
    public void CancelMotion(bool snapToCurrentCell = false)
    {
        EnsureInitialized();
        RestoreTurnColliderSize();
        _targetPos           = null;
        _targetRot           = null;
        _stepOrigin          = null;
        _isJumping           = false;
        _wasAirborneInMomentum = false;
        _chainStepsRemaining = 0;
        _chainCanAdvance     = null;
        _onChainStepFinished = null;
        if (_rb != null)
        {
            _rb.linearVelocity  = new Vector3(0f, Mathf.Min(_rb.linearVelocity.y, 0f), 0f);
            _rb.angularVelocity = Vector3.zero;
        }
        if (snapToCurrentCell)
            SnapToCurrentGridCell();
        State = _stalledLatch ? MotorState.Stalled : MotorState.Idle;
    }

    /// <summary>Snaps the robot horizontally to its current block center (n + 0.5) and nearest 90° cardinal yaw.</summary>
    public void SnapToCurrentGridCell()
    {
        EnsureInitialized();
        Vector3 p = GetPhysicsPosition();
        Vector3 snapped = new Vector3(SnapToBlockCenter(p.x), p.y, SnapToBlockCenter(p.z));
        float snappedYaw = Mathf.Round(GetPhysicsRotation().eulerAngles.y / 90f) * 90f;
        Quaternion q = Quaternion.Euler(0f, snappedYaw, 0f);
        ApplySnappedPose(snapped, q);
    }

    // ── Physics loop ─────────────────────────────────────────────────────

    private void FixedUpdate()
    {
        TickFixed(Time.fixedDeltaTime);
    }

    /// <summary>
    /// Deterministic fixed-step physics update. Invoked automatically by Unity's FixedUpdate()
    /// in Play Mode, and directly pumpable alongside Physics.Simulate(dt) in headless verification.
    /// </summary>
    public void TickFixed(float dt)
    {
        EnsureInitialized();
        if (_rb == null) return;

        _stepOverActiveThisTick = false;

        GroundCheck();

        // JUMP STATE UPDATE:
        if (_isJumping)
        {
            _jumpElapsed += dt;
            bool pastTakeoff = _jumpElapsed > 0.12f;
            bool timedOut    = _jumpElapsed > _jumpDurationLimit;

            if (timedOut || (pastTakeoff && _isGrounded && _rb.linearVelocity.y <= 0.25f))
            {
                _isJumping = false;
                if (!_targetPos.HasValue)
                {
                    // Re-snap X/Z cleanly on jump touchdown so edge contact deflection never leaves grid drift
                    Vector3 p = _rb.position;
                    Vector3 snapped = new Vector3(SnapToBlockCenter(p.x), p.y, SnapToBlockCenter(p.z));
                    _rb.linearVelocity  = new Vector3(0f, Mathf.Min(_rb.linearVelocity.y, 0f), 0f);
                    _rb.angularVelocity = Vector3.zero;
                    ApplySnappedPosition(snapped);
                    OnActionCompleted?.Invoke(LastStepSucceeded);
                }
            }
        }

        // Airborne momentum landing snap
        if (_wasAirborneInMomentum && _isGrounded)
        {
            _wasAirborneInMomentum = false;
            Vector3 p = _rb.position;
            Vector3 snapped = new Vector3(SnapToBlockCenter(p.x), p.y, SnapToBlockCenter(p.z));
            ApplySnappedPosition(snapped);
            _rb.linearVelocity = new Vector3(0f, _rb.linearVelocity.y, 0f);
        }

        DriveTranslation(dt);
        DriveRotation(dt);
        ApplyGravity(dt);
        UpdateMotorState();
    }

    private void UpdateMotorState()
    {
        if (_isJumping)             State = MotorState.Jumping;
        else if (_targetPos.HasValue) State = MotorState.Moving;
        else if (_targetRot.HasValue) State = MotorState.Turning;
        else if (_stalledLatch)       State = MotorState.Stalled;
        else                          State = MotorState.Idle;
    }

    private float GetColliderLocalBottomY()
    {
        if (_col is BoxCollider box)
            return box.center.y - box.size.y * 0.5f;
        return 0f;
    }

    private void GroundCheck()
    {
        Vector3 rbPos = _rb.position;
        float bottomY = rbPos.y + GetColliderLocalBottomY();
        Vector3 checkPos = new Vector3(rbPos.x, bottomY + groundCheckOffset, rbPos.z);

        bool grounded = OverlapNonSelf(checkPos, groundCheckRadius, groundLayers);

        // Downward non-self raycast from slightly above collider bottom (handles non-convex chunk meshes)
        if (!grounded)
        {
            grounded = RaycastDownNonSelf(new Vector3(rbPos.x, bottomY + 0.15f, rbPos.z), 0.28f, groundLayers, out _);
        }

        // Fallback for flat non-voxel test scenes (e.g. Plane Robot Test where Plane sits on Layer 0 Default)
        var world = _sensor != null ? _sensor.World : VoxelWorldManager.Instance;
        if (!grounded && world == null)
        {
            grounded = OverlapNonSelf(checkPos, groundCheckRadius, ~0) ||
                       RaycastDownNonSelf(new Vector3(rbPos.x, bottomY + 0.15f, rbPos.z), 0.28f, ~0, out _);
        }

        // Voxel grid fallback — supports solid floor blocks directly beneath feet (even during 1-frame chunk seam transitions)
        if (!grounded && world != null)
        {
            int bx = Mathf.FloorToInt(rbPos.x);
            int by = Mathf.RoundToInt(rbPos.y) - 1;
            int bz = Mathf.FloorToInt(rbPos.z);

            bool floorSolid = _sensor != null
                ? _sensor.ProbeCell(new Vector3Int(bx, by, bz), forGroundSupport: true).IsBlocked
                : world.IsSolidBlock(bx, by, bz);

            if (floorSolid)
            {
                float surfaceY = by + 1f;
                if (Mathf.Abs(bottomY - surfaceY) < 0.28f && _rb.linearVelocity.y <= 0.5f)
                {
                    grounded = true;
                }
            }
        }

        _isGrounded = grounded;
    }

    private void DriveTranslation(float dt)
    {
        if (!_targetPos.HasValue)
        {
            if (preserveAirMomentum && !_isGrounded)
                return;

            Vector3 v = _rb.linearVelocity;
            _rb.linearVelocity  = new Vector3(0f, v.y, 0f);
            _rb.angularVelocity = Vector3.zero;
            return;
        }

        _stepElapsed += dt;

        Vector3 target   = _targetPos.Value;
        Vector3 toTarget = new Vector3(target.x - _rb.position.x, 0f, target.z - _rb.position.z);
        float   dist     = toTarget.magnitude;

        bool timedOut = _stepElapsed > _stepDurationLimit;
        float curSpeed = _isJumping ? Mathf.Max(moveSpeed, 2.8f) : moveSpeed;

        // While chaining multiple flat voxels, trigger boundary handoff when within one tick's reach
        // so the robot glides across consecutive voxels at full speed without braking to 0 between them.
        bool canChainGlide = _chainStepsRemaining > 0 && !_isJumping && (_isGrounded || preserveAirMomentum);
        float arrivalThreshold = canChainGlide
            ? Mathf.Max(positionEpsilon, curSpeed * dt * 0.55f)
            : positionEpsilon;

        // Also detect overshoot past target plane along _chainDirection during fast chained glides
        bool passedTarget = canChainGlide && Vector3.Dot(toTarget, _chainDirection) <= 0.001f;

        if (dist <= arrivalThreshold || passedTarget || timedOut)
        {
            if (timedOut)
            {
                _chainStepsRemaining = 0;
                _chainCanAdvance     = null;
                var cb = _onChainStepFinished;
                _onChainStepFinished = null;
                HandleStepTimeout();
                cb?.Invoke(_stepOriginCell, _stepTargetCell, false);
                _targetPos  = null;
                _stepOrigin = null;
                OnActionCompleted?.Invoke(false);
                return;
            }

            LastStepSucceeded = true;
            TotalStepsCompleted++;
            _chainStepsCompleted++;

            float snapX = SnapToBlockCenter(target.x);
            float snapZ = SnapToBlockCenter(target.z);

            Vector3Int prevOriginCell = _stepOriginCell;
            Vector3Int arrivedCell = new Vector3Int(
                Mathf.FloorToInt(snapX),
                Mathf.RoundToInt(_rb.position.y),
                Mathf.FloorToInt(snapZ));

            // Track chunk-seam crossings for telemetry
            int cw = 16;
            var w = _sensor != null ? _sensor.World : VoxelWorldManager.Instance;
            if (w != null && w.Settings != null && w.Settings.chunkWidth > 0) cw = w.Settings.chunkWidth;
            int oldCx = Mathf.FloorToInt((float)prevOriginCell.x / cw);
            int oldCz = Mathf.FloorToInt((float)prevOriginCell.z / cw);
            int newCx = Mathf.FloorToInt((float)arrivedCell.x / cw);
            int newCz = Mathf.FloorToInt((float)arrivedCell.z / cw);
            if (oldCx != newCx || oldCz != newCz)
                TotalChunkSeamsCrossed++;

            if (arrivedCell != prevOriginCell)
                OnGridCellChanged?.Invoke(prevOriginCell, arrivedCell);

            // Check whether we can seamlessly continue to the next voxel without stopping!
            if (canChainGlide)
            {
                Vector3Int nextCell = arrivedCell + new Vector3Int(
                    Mathf.RoundToInt(_chainDirection.x), 0, Mathf.RoundToInt(_chainDirection.z));

                // Ensure floor support under arrivedCell (stop cleanly if we walked onto a drop/pit!)
                bool floorUnderArrived = preserveAirMomentum || _isGrounded;
                if (floorUnderArrived && !preserveAirMomentum && w != null)
                {
                    floorUnderArrived = _sensor != null
                        ? _sensor.ProbeCell(new Vector3Int(arrivedCell.x, arrivedCell.y - 1, arrivedCell.z), forGroundSupport: true).IsBlocked
                        : w.IsSolidBlock(arrivedCell.x, arrivedCell.y - 1, arrivedCell.z);
                }

                bool nextChunkReady = true;
                if (w != null)
                {
                    if (!w.IsChunkLoaded(nextCell.x, nextCell.z))
                    {
                        nextChunkReady = false;
                    }
                    else
                    {
                        w.EnsurePhysicsReadyAt(nextCell.x, nextCell.y - 1, nextCell.z);
                        w.EnsurePhysicsReadyAt(nextCell.x, nextCell.y, nextCell.z);
                    }
                }

                bool nextClear = floorUnderArrived && nextChunkReady &&
                                 (_chainCanAdvance == null || _chainCanAdvance(nextCell));

                if (nextClear)
                {
                    // Notify completed unit step (for trace logger) while keeping full forward velocity!
                    _onChainStepFinished?.Invoke(prevOriginCell, arrivedCell, true);

                    Vector3 nextOrigin = new Vector3(snapX, _rb.position.y, snapZ);
                    _stepOrigin          = nextOrigin;
                    _stepOriginCell      = arrivedCell;
                    _stepTargetCell      = nextCell;
                    _targetPos           = nextOrigin + _chainDirection;
                    _stepElapsed         = 0f;
                    _stepDurationLimit   = ExpectedTimeout(1f, moveSpeed);
                    _recoveredThisStep   = false;
                    _chainStepsRemaining--;

                    // Keep lateral axis centered on grid line while gliding continuously along _chainDirection
                    Vector3 p = _rb.position;
                    float alignedX = Mathf.Abs(_chainDirection.x) < 0.5f ? snapX : p.x;
                    float alignedZ = Mathf.Abs(_chainDirection.z) < 0.5f ? snapZ : p.z;
                    if (Mathf.Abs(alignedX - p.x) > 0.001f || Mathf.Abs(alignedZ - p.z) > 0.001f)
                        ApplySnappedPosition(new Vector3(alignedX, p.y, alignedZ));

                    if (enableStepOver && stepHeight > 0.001f && _isGrounded)
                    {
                        TryApplyStepOver(_chainDirection, curSpeed * dt);
                        ApplyChunkSeamFloorGuard();
                    }

                    _rb.linearVelocity = new Vector3(_chainDirection.x * curSpeed, _rb.linearVelocity.y, _chainDirection.z * curSpeed);
                    return;
                }
            }

            // Final arrival (or chain interrupted by obstacle/ledge): snap cleanly to exact integer cell center
            if (preserveAirMomentum && !_isGrounded)
            {
                _wasAirborneInMomentum = true;
            }
            else
            {
                _rb.linearVelocity  = new Vector3(0f, _rb.linearVelocity.y, 0f);
                _rb.angularVelocity = Vector3.zero;
            }

            ApplySnappedPosition(new Vector3(snapX, _rb.position.y, snapZ));

            var doneCb = _onChainStepFinished;
            _chainStepsRemaining = 0;
            _chainCanAdvance     = null;
            _onChainStepFinished = null;
            _targetPos           = null;
            _stepOrigin          = null;

            doneCb?.Invoke(prevOriginCell, arrivedCell, true);
            if (!_isJumping)
                OnActionCompleted?.Invoke(true);
            return;
        }

        Vector3 dir = toTarget / dist;
        // Only decelerate into the final voxel; intermediate chained voxels hold steady moveSpeed
        float speed = canChainGlide ? curSpeed : Mathf.Min(curSpeed, dist / Mathf.Max(dt, 0.0001f));

        // Smooth step-over for low passable floor clutter (paper sheets, crumpled papers, binder stacks)
        // and chunk-seam mesh lips so a flat-bottom BoxCollider never snags on 1-4 micro-voxel rims
        // or PhysX Continuous-CCD coplanar floor triangle ghost edges.
        if (enableStepOver && stepHeight > 0.001f && !_isJumping && _isGrounded)
        {
            TryApplyStepOver(dir, speed * dt);
            TryRecoverCoplanarSeamSnag(dir, speed);
            ApplyChunkSeamFloorGuard();
        }

        _rb.linearVelocity = new Vector3(dir.x * speed, _rb.linearVelocity.y, dir.z * speed);
    }

    private void TryApplyStepOver(Vector3 moveDir, float stepDelta)
    {
        if (!(_col is BoxCollider box)) return;

        // Clearance margin above clutter/rim tops so the BoxCollider clears PhysX's defaultContactOffset (0.01m)
        // and never snags on multi-sheet micro-voxel side triangles while traversing a clutter cell.
        const float RimClearanceMargin = 0.022f;

        Vector3 rbPos = _rb.position;
        float localBottomY = box.center.y - box.size.y * 0.5f;
        float worldBottomY = rbPos.y + localBottomY;
        float halfX = box.size.x * 0.5f;
        float halfZ = box.size.z * 0.5f;
        float forwardExtent = Mathf.Abs(moveDir.x) > 0.5f ? halfX : halfZ;
        float lateralExtent = Mathf.Abs(moveDir.x) > 0.5f ? halfZ : halfX;
        Vector3 right = new Vector3(-moveDir.z, 0f, moveDir.x);

        float floorY = _stepOriginCell.y;
        float desiredBottomY = worldBottomY;
        bool holdClutterElevation = false;

        // 1. Deterministic voxel clutter clearance across BOTH origin and target cells so the robot
        // glides cleanly above disjoint paper sheets / binder stacks without dropping into inter-sheet gaps.
        if (_sensor != null)
        {
            float targetClutter = _sensor.GetCellClutterTopHeight(_stepTargetCell);
            float originClutter = _sensor.GetCellClutterTopHeight(_stepOriginCell);
            float maxClutter = Mathf.Max(targetClutter, originClutter);
            if (maxClutter > 0.001f && maxClutter <= stepHeight + 0.01f)
            {
                holdClutterElevation = true;
                float clutterClearY = floorY + maxClutter + RimClearanceMargin;
                if (clutterClearY > desiredBottomY)
                    desiredBottomY = clutterClearY;
            }
        }

        // 2. Physical leading-edge downward ray probes (center + left + right) to catch any micro-voxel rim or mesh lip
        float probeAheadDist = forwardExtent + Mathf.Max(0.05f, stepDelta + 0.03f);
        float rayTopY = Mathf.Max(worldBottomY, floorY) + stepHeight + 0.05f;
        float rayLen  = stepHeight + 0.08f;
        int probeMask = groundLayers.value != 0 ? groundLayers.value : ~0;

        for (int s = -1; s <= 1; s++)
        {
            Vector3 probeOrigin = new Vector3(
                rbPos.x + moveDir.x * probeAheadDist + right.x * (s * lateralExtent * 0.85f),
                rayTopY,
                rbPos.z + moveDir.z * probeAheadDist + right.z * (s * lateralExtent * 0.85f));

            if (RaycastDownNonSelf(probeOrigin, rayLen, probeMask, out RaycastHit hit))
            {
                float rimAboveFloor = hit.point.y - floorY;
                if (rimAboveFloor > 0.003f && rimAboveFloor <= stepHeight + 0.01f)
                {
                    holdClutterElevation = true;
                    float rimClearY = hit.point.y + RimClearanceMargin;
                    if (rimClearY > desiredBottomY)
                        desiredBottomY = rimClearY;
                }
            }
        }

        if (!holdClutterElevation) return;

        float liftAmount = desiredBottomY - worldBottomY;
        if (liftAmount > 0.001f)
        {
            float maxLiftFromFloor = stepHeight + RimClearanceMargin + 0.02f;
            if ((desiredBottomY - floorY) > maxLiftFromFloor)
                return;

            // Verify upper headroom strictly ABOVE the clutter clearance plane at the robot's current X/Z
            // so floor clutter below desiredBottomY and walls ahead never trigger false headroom blocks.
            float checkBottomY = desiredBottomY + 0.03f;
            float checkTopY    = desiredBottomY + box.size.y - 0.04f;
            float checkHeight  = Mathf.Max(0.1f, checkTopY - checkBottomY);
            Vector3 elevatedCenter = new Vector3(
                rbPos.x,
                checkBottomY + checkHeight * 0.5f,
                rbPos.z);
            Vector3 checkHalf = new Vector3(halfX * 0.90f, checkHeight * 0.5f, halfZ * 0.90f);

            if (OverlapBoxNonSelf(elevatedCenter, checkHalf, Quaternion.identity, probeMask, out _))
                return;

            Vector3 liftedPos = new Vector3(rbPos.x, desiredBottomY - localBottomY, rbPos.z);
            _rb.position = liftedPos;
            transform.position = liftedPos;
            if (!Application.isPlaying) Physics.SyncTransforms();

            if (!_recoveredThisStep)
            {
                _recoveredThisStep = true;
                TotalStepOverRecoveries++;
            }
        }

        // Hold elevation smoothly across the clutter/rim until step completion so ApplyGravity
        // never drops the BoxCollider back down into inter-sheet gaps mid-step.
        Vector3 vel = _rb.linearVelocity;
        if (vel.y < 0f)
            _rb.linearVelocity = new Vector3(vel.x, 0f, vel.z);

        _stepOverActiveThisTick = true;
    }

    /// <summary>
    /// Recovers from PhysX Continuous-CCD "ghost edge" collisions where a flat-bottom BoxCollider
    /// sliding flush on a coplanar floor MeshCollider snags on an internal triangle seam even though
    /// the destination voxel cell is completely clear Air.
    /// </summary>
    private void TryRecoverCoplanarSeamSnag(Vector3 moveDir, float expectedSpeed)
    {
        if (_stepOverActiveThisTick || !(_col is BoxCollider box)) return;
        if (_stepElapsed < 0.06f) return;

        float forwardSpeed = Vector3.Dot(_rb.linearVelocity, moveDir);
        if (forwardSpeed >= expectedSpeed * 0.25f) return;

        // Only unstick if the voxel sensor confirms the destination cell is clear (not a real solid wall)
        if (_sensor != null && _sensor.ProbeCell(_stepTargetCell, forGroundSupport: false).IsBlocked)
            return;

        // Confirm no physical obstacle occupies the upper body of the target cell
        int probeMask = groundLayers.value != 0 ? groundLayers.value : ~0;
        Vector3 targetBodyCenter = new Vector3(_stepTargetCell.x + 0.5f, _stepTargetCell.y + 0.52f, _stepTargetCell.z + 0.5f);
        if (OverlapBoxNonSelf(targetBodyCenter, new Vector3(0.38f, 0.44f, 0.38f), Quaternion.identity, probeMask, out _))
            return;

        float localBottomY = box.center.y - box.size.y * 0.5f;
        float floorY = _stepOriginCell.y;
        float desiredBottomY = floorY + 0.016f;
        float worldBottomY = _rb.position.y + localBottomY;

        if (worldBottomY < desiredBottomY)
        {
            Vector3 lifted = new Vector3(_rb.position.x, desiredBottomY - localBottomY, _rb.position.z);
            _rb.position = lifted;
            transform.position = lifted;
            if (!Application.isPlaying) Physics.SyncTransforms();
        }

        Vector3 vel = _rb.linearVelocity;
        if (vel.y < 0f)
            _rb.linearVelocity = new Vector3(vel.x, 0f, vel.z);

        _stepOverActiveThisTick = true;
    }

    private void ApplyChunkSeamFloorGuard()
    {
        var world = _sensor != null ? _sensor.World : VoxelWorldManager.Instance;
        if (world == null) return;

        Vector3 p = _rb.position;
        float localBottomY = GetColliderLocalBottomY();
        int bx = Mathf.FloorToInt(p.x);
        int bz = Mathf.FloorToInt(p.z);
        int floorY = _stepOriginCell.y - 1;

        bool hasSolidFloor = _sensor != null
            ? _sensor.ProbeCell(new Vector3Int(bx, floorY, bz), forGroundSupport: true).IsBlocked
            : world.IsSolidBlock(bx, floorY, bz);

        if (!hasSolidFloor) return;

        float minAllowedPosY = (floorY + 1f) - localBottomY - 0.02f;
        if (p.y < minAllowedPosY)
        {
            Vector3 corrected = new Vector3(p.x, (floorY + 1f) - localBottomY, p.z);
            _rb.position = corrected;
            transform.position = corrected;
            if (_rb.linearVelocity.y < 0f)
                _rb.linearVelocity = new Vector3(_rb.linearVelocity.x, 0f, _rb.linearVelocity.z);
        }
    }

    private void HandleStepTimeout()
    {
        LastStepSucceeded = false;
        _isJumping        = false;
        _stalledLatch     = true;
        TotalStallCount++;

        // Identify exact physical blocker & voxel cell for debugging
        string blockerColName  = string.Empty;
        string blockerColLayer = string.Empty;

        Vector3 targetCenter = new Vector3(
            _stepTargetCell.x + 0.5f,
            _stepTargetCell.y + 0.49f,
            _stepTargetCell.z + 0.5f);

        if (OverlapBoxNonSelf(targetCenter, new Vector3(0.42f, 0.48f, 0.42f), Quaternion.identity, ~0, out Collider hitCol) && hitCol != null)
        {
            blockerColName  = hitCol.name;
            blockerColLayer = LayerMask.LayerToName(hitCol.gameObject.layer);
        }

        VoxelBodySensor.VoxelCellProbe probe = _sensor != null
            ? _sensor.ProbeCell(_stepTargetCell)
            : new VoxelBodySensor.VoxelCellProbe(_stepTargetCell, 0, "Unknown", false, false, false, false, true, 0f);

        LastDiagnostic = new StepDiagnostic(
            MotorState.Stalled,
            "PhysicalObstacleTimeout",
            _stepTargetCell,
            probe.BlockId,
            probe.BlockName,
            blockerColName,
            blockerColLayer,
            Time.realtimeSinceStartup);
        State = MotorState.Stalled;

        float snapX = _stepOrigin.HasValue ? _stepOrigin.Value.x : SnapToBlockCenter(_rb.position.x);
        float snapZ = _stepOrigin.HasValue ? _stepOrigin.Value.z : SnapToBlockCenter(_rb.position.z);

        Debug.LogWarning(
            $"[VoxelGridMotor] Step on '{gameObject.name}' timed out — rolling back to ({snapX:F2}, {snapZ:F2}). " +
            $"rbPos={_rb.position:F3} target={_targetPos} vel={_rb.linearVelocity:F3} grounded={_isGrounded} chainRem={_chainStepsRemaining} " +
            $"Diagnostic: {LastDiagnostic.FormatSummary()}");

        ApplySnappedPosition(new Vector3(snapX, _rb.position.y, snapZ));
        _rb.linearVelocity = new Vector3(0f, _rb.linearVelocity.y, 0f);
    }

    private void DriveRotation(float dt)
    {
        if (!_targetRot.HasValue) return;

        _turnElapsed += dt;

        Quaternion target = _targetRot.Value;
        float angle = Quaternion.Angle(_rb.rotation, target);

        if (angle <= rotationEpsilonDeg || _turnElapsed > _turnDurationLimit)
        {
            RestoreTurnColliderSize();
            Vector3 p = _rb.position;
            Vector3 snappedPos = _isGrounded
                ? new Vector3(SnapToBlockCenter(p.x), p.y, SnapToBlockCenter(p.z))
                : p;

            _rb.linearVelocity  = new Vector3(0f, _rb.linearVelocity.y, 0f);
            _rb.angularVelocity = Vector3.zero;
            ApplySnappedPose(snappedPos, target);
            _targetRot = null;
            OnActionCompleted?.Invoke(true);
            return;
        }

        float maxDelta = turnSpeed * dt;
        Quaternion next = Quaternion.RotateTowards(_rb.rotation, target, maxDelta);
        _rb.MoveRotation(next);
        if (!Application.isPlaying)
        {
            _rb.rotation = next;
            transform.rotation = next;
        }
    }

    private void ApplyTurnColliderSize()
    {
        if (_turnColliderShrunk || !(_col is BoxCollider box)) return;
        _restingBoxSize = box.size;
        if (box.size.x > MaxSafeTurnBoxWidth || box.size.z > MaxSafeTurnBoxWidth)
        {
            box.size = new Vector3(
                Mathf.Min(box.size.x, MaxSafeTurnBoxWidth),
                box.size.y,
                Mathf.Min(box.size.z, MaxSafeTurnBoxWidth));
            _turnColliderShrunk = true;
            if (!Application.isPlaying) Physics.SyncTransforms();
        }
    }

    private void RestoreTurnColliderSize()
    {
        if (!_turnColliderShrunk) return;
        _turnColliderShrunk = false;
        if (_col is BoxCollider box)
        {
            box.size = _restingBoxSize;
            if (!Application.isPlaying) Physics.SyncTransforms();
        }
    }

    private void ApplyGravity(float dt)
    {
        if (_stepOverActiveThisTick)
            return;

        if (_isGrounded && _rb.linearVelocity.y <= 0f)
        {
            // Use a lighter ground pin while actively sliding horizontally so BoxCollider doesn't wedge into seams
            float pinY = _targetPos.HasValue ? -0.5f : -2f;
            _rb.linearVelocity = new Vector3(_rb.linearVelocity.x, pinY, _rb.linearVelocity.z);
        }
        else
        {
            _rb.AddForce(Vector3.up * gravity, ForceMode.Acceleration);
            if (_rb.linearVelocity.y < -maxFallSpeed)
                _rb.linearVelocity = new Vector3(_rb.linearVelocity.x, -maxFallSpeed, _rb.linearVelocity.z);
        }
    }

    // ── Non-Self Zero-GC Physics Queries ─────────────────────────────────

    private bool IsSelfCollider(Collider c)
    {
        if (c == null) return true;
        if (c == _col) return true;
        Transform ct = c.transform;
        return ct == transform || ct.IsChildOf(transform);
    }

    private bool OverlapNonSelf(Vector3 center, float radius, int layerMask)
    {
        int count = Physics.OverlapSphereNonAlloc(center, radius, _overlapBuf, layerMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (!IsSelfCollider(_overlapBuf[i]))
                return true;
        }
        return false;
    }

    private bool OverlapBoxNonSelf(Vector3 center, Vector3 halfExtents, Quaternion rot, int layerMask, out Collider firstHit)
    {
        int count = Physics.OverlapBoxNonAlloc(center, halfExtents, _overlapBuf, rot, layerMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (!IsSelfCollider(_overlapBuf[i]))
            {
                firstHit = _overlapBuf[i];
                return true;
            }
        }
        firstHit = null;
        return false;
    }

    private bool RaycastDownNonSelf(Vector3 origin, float maxDistance, int layerMask, out RaycastHit bestHit)
    {
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, _rayBuf, maxDistance, layerMask, QueryTriggerInteraction.Ignore);
        bestHit = default;
        float bestDist = float.MaxValue;
        bool found = false;

        for (int i = 0; i < count; i++)
        {
            if (IsSelfCollider(_rayBuf[i].collider)) continue;
            if (_rayBuf[i].distance < bestDist)
            {
                bestDist = _rayBuf[i].distance;
                bestHit  = _rayBuf[i];
                found    = true;
            }
        }
        return found;
    }

    // ── Pose Sync & Math Helpers ─────────────────────────────────────────

    private Vector3 GetPhysicsPosition()
        => _rb != null ? _rb.position : transform.position;

    private Quaternion GetPhysicsRotation()
        => _rb != null ? _rb.rotation : transform.rotation;

    private void ApplySnappedPosition(Vector3 pos)
    {
        if (_rb != null) _rb.position = pos;
        transform.position = pos;
        if (!Application.isPlaying) Physics.SyncTransforms();
    }

    private void ApplySnappedPose(Vector3 pos, Quaternion rot)
    {
        if (_rb != null)
        {
            _rb.position = pos;
            _rb.rotation = rot;
        }
        transform.SetPositionAndRotation(pos, rot);
        if (!Application.isPlaying) Physics.SyncTransforms();
    }

    private void SyncTransformFromRigidbody()
    {
        if (_rb == null) return;
        transform.position = _rb.position;
        transform.rotation = _rb.rotation;
    }

    /// <summary>Snaps any float to the nearest voxel block centre (n + 0.5).</summary>
    public static float SnapToBlockCenter(float v) => Mathf.Floor(v) + 0.5f;

    private static Vector3 RoundToCardinal(Vector3 flatDir)
    {
        return Mathf.Abs(flatDir.x) > Mathf.Abs(flatDir.z)
            ? new Vector3(Mathf.Sign(flatDir.x), 0f, 0f)
            : new Vector3(0f, 0f, Mathf.Sign(flatDir.z));
    }

    private static float ExpectedTimeout(float amount, float speed)
        => Mathf.Max((amount / Mathf.Max(0.01f, speed)) * 3f, 1f);

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Collider col = GetComponentInChildren<Collider>();
        float bottomY = col != null ? col.bounds.min.y : transform.position.y;
        Vector3 checkPos = new Vector3(transform.position.x, bottomY + groundCheckOffset, transform.position.z);
        Gizmos.color = _isGrounded ? Color.green : Color.red;
        Gizmos.DrawWireSphere(checkPos, groundCheckRadius);
    }
#endif
}
