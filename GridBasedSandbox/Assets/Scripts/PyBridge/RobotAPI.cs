// RobotAPI.cs
// The Python-facing API for a robot device.
// Extends BaseDeviceAPI — the player automatically gets send/receive/report/find_devices.

using System;

public class RobotAPI : BaseDeviceAPI
{
    private readonly RobotController _robot;
    private readonly ScriptRunner    _runner;

    public RobotAPI(RobotController robot, ScriptRunner runner)
        : base(robot.DeviceName, robot.DeviceType)
    {
        _robot  = robot;
        _runner = runner;
    }

    // ── Movement ───────────────────────────────────────────────────────────

    public int move(int steps = 1)
    {
        if (steps <= 0) return 0;

        int completed = 0;
        while (completed < steps)
        {
            ThrowIfCancelled();

            if (!_robot.Motor.PreserveAirMomentum)
            {
                if (!wait_until_grounded(3f)) break;
            }

            int remaining = steps - completed;
            bool started = _runner.EnqueueAndWait<bool>(() => _robot.MoveForwardSteps(remaining));
            if (!started) break;

            var outcome = _runner.EnqueueAndWait(() => (
                stepsDone: _robot.Motor.LastChainStepsCompleted,
                succeeded: _robot.Motor.LastStepSucceeded,
                grounded:  _robot.Motor.IsGrounded));

            if (outcome.stepsDone <= 0) break;
            completed += outcome.stepsDone;

            // If the chain stopped short because of a solid wall/stall, stop immediately.
            if (!outcome.succeeded) break;

            if (completed < steps && !_robot.Motor.PreserveAirMomentum && !outcome.grounded)
            {
                if (!wait_until_grounded(3f)) break;
                // Continue remaining steps after landing from a 1-block drop
                continue;
            }

            // If grounded and stopped early, an obstacle blocked the next cell
            if (completed < steps) break;
        }
        return completed;
    }

    public int move_back(int steps = 1)
    {
        if (steps <= 0) return 0;

        int completed = 0;
        while (completed < steps)
        {
            ThrowIfCancelled();

            if (!_robot.Motor.PreserveAirMomentum)
            {
                if (!wait_until_grounded(3f)) break;
            }

            int remaining = steps - completed;
            bool started = _runner.EnqueueAndWait<bool>(() => _robot.MoveBackSteps(remaining));
            if (!started) break;

            var outcome = _runner.EnqueueAndWait(() => (
                stepsDone: _robot.Motor.LastChainStepsCompleted,
                succeeded: _robot.Motor.LastStepSucceeded,
                grounded:  _robot.Motor.IsGrounded));

            if (outcome.stepsDone <= 0) break;
            completed += outcome.stepsDone;

            if (!outcome.succeeded) break;

            if (completed < steps && !_robot.Motor.PreserveAirMomentum && !outcome.grounded)
            {
                if (!wait_until_grounded(3f)) break;
                continue;
            }

            if (completed < steps) break;
        }
        return completed;
    }

    public void turn_left()
        => _runner.EnqueueAndWait<bool>(() => _robot.TurnLeft());

    public void turn_right()
        => _runner.EnqueueAndWait<bool>(() => _robot.TurnRight());

    // ── Speed control ────────────────────────────────────────────────────────

    public void set_speed(float unitsPerSecond)
        => _runner.EnqueueAndWait(() => _robot.Motor.SetMoveSpeed(unitsPerSecond));

    public void set_turn_speed(float degreesPerSecond)
        => _runner.EnqueueAndWait(() => _robot.Motor.SetTurnSpeed(degreesPerSecond));

    public float get_speed()      => _robot.Motor.MoveSpeed;
    public float get_turn_speed() => _robot.Motor.TurnSpeed;

    // ── Airborne Momentum (Cannonball Mode) ───────────────────────────────────

    public void set_preserve_momentum(bool enable)
        => _runner.EnqueueAndWait(() => _robot.Motor.PreserveAirMomentum = enable);

    public bool get_preserve_momentum()
        => _robot.Motor.PreserveAirMomentum;

    // ── Grounding ────────────────────────────────────────────────────────────

    public bool is_grounded()
        => _runner.EnqueueAndWait<bool>(() => _robot.Motor.IsGrounded);

    public bool wait_until_grounded(float timeoutSecs = 5f)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSecs);
        while (DateTime.UtcNow < deadline)
        {
            ThrowIfCancelled();
            bool grounded = _runner.EnqueueAndWait<bool>(() => _robot.Motor.IsGrounded);
            if (grounded) return true;
            SleepCancelable(20);
        }
        return false;
    }

    // ── World sensing (for pathfinding) ─────────────────────────────────────

    public bool is_blocked_ahead()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedAhead());

    public bool is_blocked_behind()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedBehind());

    public bool is_blocked_left()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedLeft());

    public bool is_blocked_right()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedRight());

    public bool is_blocked_above()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedAbove());

    public bool is_blocked_below()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.IsBlockedBelow());

    public object surroundings()
        => new PythonSurroundings(_runner.EnqueueAndWait(() => _robot.Sensor.Scan()));

    // ── Jumping ───────────────────────────────────────────────────────────────

    public bool jump()
    {
        bool jumped = _runner.EnqueueAndWait<bool>(() => _robot.Jump());
        if (!jumped) return false;

        wait_until_grounded(5f);
        return _runner.EnqueueAndWait<bool>(() => _robot.Motor.LastStepSucceeded);
    }

    public bool jump_forward()
    {
        bool jumped = _runner.EnqueueAndWait<bool>(() => _robot.JumpForward());
        if (!jumped) return false;

        wait_until_grounded(5f);
        return _runner.EnqueueAndWait<bool>(() => _robot.Motor.LastStepSucceeded);
    }

    public bool jump_back()
    {
        bool jumped = _runner.EnqueueAndWait<bool>(() => _robot.JumpBack());
        if (!jumped) return false;

        wait_until_grounded(5f);
        return _runner.EnqueueAndWait<bool>(() => _robot.Motor.LastStepSucceeded);
    }

    public bool can_jump()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.CanJump());

    public bool can_jump_ahead()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.CanJumpAhead());

    public bool can_jump_behind()
        => _runner.EnqueueAndWait<bool>(() => _robot.Sensor.CanJumpBehind());

    // ── Python surroundings wrapper ──────────────────────────────────────────

    public class PythonSurroundings
    {
        private readonly VoxelBodySensor.Surroundings _s;
        public PythonSurroundings(VoxelBodySensor.Surroundings s) => _s = s;

        public bool ahead  => _s.Ahead;
        public bool behind => _s.Behind;
        public bool left   => _s.Left;
        public bool right  => _s.Right;
        public bool above  => _s.Above;
        public bool below  => _s.Below;

        public override string ToString()
            => $"ahead={_s.Ahead} behind={_s.Behind} left={_s.Left} right={_s.Right} above={_s.Above} below={_s.Below}";
    }
}
