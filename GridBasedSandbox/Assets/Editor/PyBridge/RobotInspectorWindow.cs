using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  RobotInspectorWindow — Live Editor Debugger, Manual Stepper, Live Parameter
//  Tuner, main.py Script Editor, and Diagnostic Snapshot Exporter for PyBridge
//  programmable robots.
//
//  Menu: GridBasedSandbox > PyBridge > Robot Lab & Debugger
// ─────────────────────────────────────────────────────────────────────────────

public class RobotInspectorWindow : EditorWindow
{
    private const string SnapshotDir = "Logs/PyBridge";

    private readonly List<RobotController> _robots = new();
    private int    _selectedIndex;
    private int    _activeTab;
    private double _nextRepaintTime;
    private Vector2 _scrollMain;
    private Vector2 _scrollRules;
    private Vector2 _scrollScript;
    private Vector2 _scrollConsole;

    // Script editing state
    private string _scriptFileName = "main.py";
    private string _scriptBuffer   = string.Empty;
    private bool   _scriptLoaded;
    private bool   _scriptDirty;
    private string _lastStatusBanner = string.Empty;

    private static readonly string[] TabNames = { "Live Monitor & Controls", "Live Tuning & Passability", "Script (main.py) & State" };

    private const string StressTestPythonScript = @"# Autonomous Maze / Backrooms Stress Explorer (300 steps)
robot.wait_until_grounded(5.0)
robot.set_speed(6.0)
robot.set_turn_speed(540.0)
robot.report('mode', 'stress_test')

steps_taken = 0
turns = 0
for i in range(420):
    if steps_taken >= 300:
        break
    s = robot.surroundings()
    if not s.ahead:
        moved = robot.move(1)
        if moved > 0:
            steps_taken += moved
        else:
            robot.turn_right()
            turns += 1
    elif not s.right:
        robot.turn_right()
        turns += 1
    elif not s.left:
        robot.turn_left()
        turns += 1
    else:
        robot.turn_right()
        robot.turn_right()
        turns += 2

robot.report('stress_steps', str(steps_taken))
print(f'Stress test finished: steps={steps_taken}, turns={turns}')
";

    [MenuItem("GridBasedSandbox/PyBridge/Robot Lab & Debugger", false, 40)]
    public static void ShowWindow()
    {
        var win = GetWindow<RobotInspectorWindow>("Robot Lab & Debugger");
        win.minSize = new Vector2(560f, 520f);
        win.Show();
    }

    private void OnEnable()
    {
        RefreshRobots();
        LoadScriptFromDisk();
        EditorApplication.update += OnEditorUpdate;
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
    }

    private void OnEditorUpdate()
    {
        double now = EditorApplication.timeSinceStartup;
        if (now >= _nextRepaintTime)
        {
            _nextRepaintTime = now + (Application.isPlaying ? 0.10 : 0.50);
            RefreshRobots();
            Repaint();
        }
    }

    private void RefreshRobots()
    {
        RobotController prev = GetSelectedRobot();
        _robots.Clear();
        var found = FindObjectsByType<RobotController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] != null) _robots.Add(found[i]);
        }
        _robots.Sort((a, b) => string.Compare(a.DeviceName, b.DeviceName, StringComparison.Ordinal));

        if (prev != null)
        {
            int idx = _robots.IndexOf(prev);
            _selectedIndex = idx >= 0 ? idx : 0;
        }
        else if (_selectedIndex >= _robots.Count)
        {
            _selectedIndex = Mathf.Max(0, _robots.Count - 1);
        }
    }

    private RobotController GetSelectedRobot()
    {
        if (_selectedIndex >= 0 && _selectedIndex < _robots.Count && _robots[_selectedIndex] != null)
            return _robots[_selectedIndex];
        return null;
    }

    private void LoadScriptFromDisk()
    {
        _scriptBuffer = ScriptStorageManager.LoadScript(_scriptFileName);
        if (string.IsNullOrEmpty(_scriptBuffer))
        {
            _scriptBuffer = "# main.py\nrobot.wait_until_grounded()\nrobot.move(1)\n";
        }
        _scriptLoaded = true;
        _scriptDirty  = false;
    }

    private void OnGUI()
    {
        if (!_scriptLoaded) LoadScriptFromDisk();

        DrawTopToolbar();

        RobotController robot = GetSelectedRobot();
        if (robot == null)
        {
            EditorGUILayout.Space(12f);
            EditorGUILayout.HelpBox(
                "No active RobotController found in the current scene.\n" +
                "Spawn a Robot_A in Play Mode or open 'Assets/Scenes/Plane Robot Test.unity' / 'Main.unity'.",
                MessageType.Info);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Run Headless Verification Suite Now", GUILayout.Height(28f)))
                RobotLifecycleVerifier.RunFromMenu();
            if (GUILayout.Button("Refresh Scene Robots", GUILayout.Height(28f)))
                RefreshRobots();
            EditorGUILayout.EndHorizontal();
            return;
        }

        robot.EnsureInitialized();

        _activeTab = GUILayout.Toolbar(_activeTab, TabNames, GUILayout.Height(26f));
        EditorGUILayout.Space(4f);

        switch (_activeTab)
        {
            case 0: DrawLiveMonitorTab(robot); break;
            case 1: DrawLiveTuningTab(robot); break;
            case 2: DrawScriptEditorTab(robot); break;
        }

        if (!string.IsNullOrEmpty(_lastStatusBanner))
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.HelpBox(_lastStatusBanner, MessageType.None);
        }
    }

    // ── Top Toolbar ──────────────────────────────────────────────────────────

    private void DrawTopToolbar()
    {
        EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

        // Robot selector dropdown
        if (_robots.Count > 0)
        {
            string[] labels = new string[_robots.Count];
            for (int i = 0; i < _robots.Count; i++)
            {
                var r = _robots[i];
                string st = r.Motor != null ? r.Motor.State.ToString() : "?";
                labels[i] = $"{r.DeviceName} [{st}]";
            }
            _selectedIndex = EditorGUILayout.Popup(_selectedIndex, labels, EditorStyles.toolbarPopup, GUILayout.MinWidth(170f));
        }
        else
        {
            GUILayout.Label("No Robots", EditorStyles.toolbarButton, GUILayout.Width(100f));
        }

        if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(58f)))
            RefreshRobots();

        RobotController sel = GetSelectedRobot();
        using (new EditorGUI.DisabledScope(sel == null))
        {
            if (GUILayout.Button("Select", EditorStyles.toolbarButton, GUILayout.Width(50f)))
            {
                Selection.activeGameObject = sel.gameObject;
                EditorGUIUtility.PingObject(sel.gameObject);
                SceneView.lastActiveSceneView?.FrameSelected();
            }
        }

        GUILayout.FlexibleSpace();

        bool prevOverlay = RobotDebugOverlay.GlobalOverlayEnabled;
        bool nextOverlay = GUILayout.Toggle(prevOverlay, prevOverlay ? "Gizmos: ON" : "Gizmos: OFF", EditorStyles.toolbarButton, GUILayout.Width(86f));
        if (nextOverlay != prevOverlay)
        {
            RobotDebugOverlay.SetGlobalOverlayEnabled(nextOverlay);
            SceneView.RepaintAll();
        }

        using (new EditorGUI.DisabledScope(sel == null))
        {
            if (GUILayout.Button("Export Snapshot", EditorStyles.toolbarButton, GUILayout.Width(104f)))
                ExportDiagnosticSnapshot(sel);
        }

        if (GUILayout.Button("Verify Suite", EditorStyles.toolbarButton, GUILayout.Width(78f)))
            RobotLifecycleVerifier.RunFromMenu();

        EditorGUILayout.EndHorizontal();
    }

    // ── Tab 0: Live Monitor, Sensor Matrix & Manual Step Deck ────────────────

    private void DrawLiveMonitorTab(RobotController robot)
    {
        var motor  = robot.Motor;
        var sensor = robot.Sensor;
        var runner = robot.Runner;

        _scrollMain = EditorGUILayout.BeginScrollView(_scrollMain);

        // 1. Live Telemetry Box
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("Live Telemetry", EditorStyles.boldLabel);

        Vector3 pos = robot.transform.position;
        Vector3Int cell = sensor != null ? sensor.OccupiedBlock() : Vector3Int.FloorToInt(pos);
        Vector3Int facing = sensor != null ? sensor.FacingDirection() : Vector3Int.forward;
        float driftXZ = Mathf.Sqrt(Mathf.Pow(pos.x - (cell.x + 0.5f), 2f) + Mathf.Pow(pos.z - (cell.z + 0.5f), 2f));
        float yaw = (robot.transform.eulerAngles.y % 360f + 360f) % 360f;
        Vector3 vel = motor != null ? motor.CurrentVelocity : Vector3.zero;

        var world = sensor != null ? sensor.World : VoxelWorldManager.Instance;
        int cw = world != null && world.Settings != null ? world.Settings.chunkWidth : 16;
        int cx = Mathf.FloorToInt((float)cell.x / cw);
        int cz = Mathf.FloorToInt((float)cell.z / cw);
        bool inBubble  = world != null && world.IsInPhysicsBubble(cell.x, cell.z);
        bool physReady = world != null && world.IsChunkPhysicsReady(cell.x, cell.y - 1, cell.z);

        EditorGUILayout.BeginHorizontal();
        DrawKeyVal("Device", $"{robot.DeviceName} ({robot.DeviceType})");
        DrawStateBadge("Motor State", motor != null ? motor.State : VoxelGridMotor.MotorState.Idle);
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        DrawKeyVal("World Pos", $"({pos.x:F3}, {pos.y:F3}, {pos.z:F3})");
        DrawKeyVal("Grid Cell", $"({cell.x}, {cell.y}, {cell.z})   Drift: {driftXZ * 1000f:F1} mm");
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        DrawKeyVal("Facing", $"({facing.x}, {facing.z})  Yaw {yaw:F1}°");
        DrawKeyVal("Velocity", $"({vel.x:F2}, {vel.y:F2}, {vel.z:F2}) m/s   Grounded: {(motor != null && motor.IsGrounded)}");
        EditorGUILayout.EndHorizontal();

        EditorGUILayout.BeginHorizontal();
        DrawKeyVal("Chunk", world != null ? $"[{cx}, {cz}] Bubble={inBubble} PhysReady={physReady}" : "No VoxelWorldManager");
        DrawKeyVal("Python", runner != null ? $"{runner.Status} (Elapsed {runner.ElapsedScriptTime:F1}s, ThreadAlive={runner.IsThreadAlive})" : "None");
        EditorGUILayout.EndHorizontal();

        if (motor != null)
        {
            EditorGUILayout.LabelField(
                $"Counters:  Steps={motor.TotalStepsCompleted}   Stalls={motor.TotalStallCount}   Step-Over Recoveries={motor.TotalStepOverRecoveries}   Chunk Seams={motor.TotalChunkSeamsCrossed}",
                EditorStyles.miniLabel);
        }
        EditorGUILayout.EndVertical();

        // 2. Last Failure / Stuck Diagnostic Banner
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Last Move / Jump Failure Diagnostic", EditorStyles.boldLabel);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Snap to Grid", GUILayout.Width(90f)))
            motor?.SnapToCurrentGridCell();
        if (GUILayout.Button("Clear", GUILayout.Width(54f)))
            motor?.ClearDiagnostic();
        EditorGUILayout.EndHorizontal();

        if (motor != null && motor.LastDiagnostic.HasFailure)
        {
            var d = motor.LastDiagnostic;
            Color prev = GUI.color;
            GUI.color = new Color(1f, 0.72f, 0.72f);
            EditorGUILayout.HelpBox(
                $"Reason:   {d.FailureReason}\n" +
                $"Cell:     {d.BlockedCell}\n" +
                $"Block:    #{d.BlockedBlockId} '{d.BlockedBlockName}'\n" +
                $"Collider: {(string.IsNullOrEmpty(d.BlockingColliderName) ? "(none / pre-check)" : $"{d.BlockingColliderName} [Layer: {d.BlockingColliderLayer}]")}",
                MessageType.Error);
            GUI.color = prev;
        }
        else
        {
            EditorGUILayout.LabelField("No stuck / failure events recorded.", EditorStyles.miniLabel);
        }
        EditorGUILayout.EndVertical();

        // 3. 6-Direction Sensor Matrix + Jump Readiness
        if (sensor != null)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("VoxelBodySensor 6-Direction Probe Matrix", EditorStyles.boldLabel);

            Vector3Int fwd = sensor.FacingDirection();
            Vector3Int rgt = sensor.RightDirection();

            DrawProbeRow("Ahead",  sensor.ProbeAhead(),  sensor, fwd,  isHoriz: true,  isBelow: false);
            DrawProbeRow("Behind", sensor.ProbeBehind(), sensor, -fwd, isHoriz: true,  isBelow: false);
            DrawProbeRow("Left",   sensor.ProbeLeft(),   sensor, -rgt, isHoriz: true,  isBelow: false);
            DrawProbeRow("Right",  sensor.ProbeRight(),  sensor, rgt,  isHoriz: true,  isBelow: false);
            DrawProbeRow("Above",  sensor.ProbeAbove(),  sensor, Vector3Int.up,   isHoriz: false, isBelow: false);
            DrawProbeRow("Below",  sensor.ProbeBelow(),  sensor, Vector3Int.down, isHoriz: false, isBelow: true);

            EditorGUILayout.Space(4f);
            bool cj  = sensor.CanJump(out var bpJ, out string rJ);
            bool cja = sensor.CanJumpAhead(out var bpJA, out string rJA);
            bool cjb = sensor.CanJumpBehind(out var bpJB, out string rJB);

            EditorGUILayout.LabelField(
                $"Jump Checks:   can_jump={(cj ? "YES" : $"NO ({rJ}: #{bpJ.BlockId} {bpJ.BlockName})")}   |   " +
                $"can_jump_ahead={(cja ? "YES" : $"NO ({rJA}: #{bpJA.BlockId} {bpJA.BlockName})")}   |   " +
                $"can_jump_behind={(cjb ? "YES" : $"NO ({rJB}: #{bpJB.BlockId} {bpJB.BlockName})")}",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndVertical();
        }

        // 4. Manual Command Deck
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("Manual Command Deck", EditorStyles.boldLabel);
        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play Mode to execute live physics commands and scripts on this robot.", MessageType.Info);
        }

        using (new EditorGUI.DisabledScope(!Application.isPlaying))
        {
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Move Forward", GUILayout.Height(26f))) robot.MoveForward();
            if (GUILayout.Button("Move Back",    GUILayout.Height(26f))) robot.MoveBack();
            if (GUILayout.Button("Turn Left",    GUILayout.Height(26f))) robot.TurnLeft();
            if (GUILayout.Button("Turn Right",   GUILayout.Height(26f))) robot.TurnRight();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Jump",         GUILayout.Height(26f))) robot.Jump();
            if (GUILayout.Button("Jump Forward", GUILayout.Height(26f))) robot.JumpForward();
            if (GUILayout.Button("Jump Back",    GUILayout.Height(26f))) robot.JumpBack();
            if (GUILayout.Button("Cancel Motion", GUILayout.Height(26f))) motor?.CancelMotion(snapToCurrentCell: true);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4f);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Run 300-Step Stress Test", GUILayout.Height(26f)))
            {
                if (runner != null)
                {
                    runner.SetTimeout(0f);
                    motor?.ResetTelemetryCounters();
                    runner.RunScript(StressTestPythonScript);
                    _lastStatusBanner = $"Started 300-step maze stress test on '{robot.DeviceName}'.";
                }
            }
            if (GUILayout.Button("Stop Script", GUILayout.Height(26f)))
            {
                runner?.StopScript();
                _lastStatusBanner = $"Stopped script on '{robot.DeviceName}'.";
            }
            EditorGUILayout.EndHorizontal();
        }

        // Ensure RobotDebugOverlay is present toggle
        var overlay = robot.GetComponent<RobotDebugOverlay>();
        if (overlay == null)
        {
            if (GUILayout.Button("Attach RobotDebugOverlay Component to This Robot"))
            {
                Undo.AddComponent<RobotDebugOverlay>(robot.gameObject);
                SceneView.RepaintAll();
            }
        }
        else
        {
            EditorGUILayout.BeginHorizontal();
            overlay.ShowSceneGizmos = EditorGUILayout.ToggleLeft("Scene Gizmos", overlay.ShowSceneGizmos, GUILayout.Width(110f));
            overlay.ShowGameViewWireframes = EditorGUILayout.ToggleLeft("Game Wireframes", overlay.ShowGameViewWireframes, GUILayout.Width(130f));
            overlay.ShowScreenLabels = EditorGUILayout.ToggleLeft("Game Labels", overlay.ShowScreenLabels, GUILayout.Width(105f));
            EditorGUILayout.EndHorizontal();
        }

        EditorGUILayout.EndVertical();
        EditorGUILayout.EndScrollView();
    }

    // ── Tab 1: Live Tuning & Passable Block Rules ────────────────────────────

    private void DrawLiveTuningTab(RobotController robot)
    {
        var motor  = robot.Motor;
        var sensor = robot.Sensor;

        _scrollRules = EditorGUILayout.BeginScrollView(_scrollRules);

        // Motor & Collider Tuning
        if (motor != null)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Motor & Collider Live Parameters", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            float walkSpeed = EditorGUILayout.Slider("Walk Speed (u/s)", motor.MoveSpeed, 0.25f, 16f);
            float turnSpeed = EditorGUILayout.Slider("Turn Speed (deg/s)", motor.TurnSpeed, 45f, 720f);
            float jumpH     = EditorGUILayout.Slider("Jump Height (m)", motor.JumpHeight, 0.5f, 2.5f);
            float stepH     = EditorGUILayout.Slider("Step-Over Height (m)", motor.StepHeight, 0f, 0.45f);
            bool  stepOver  = EditorGUILayout.Toggle("Enable Step-Over", motor.EnableStepOver);
            bool  airMom    = EditorGUILayout.Toggle("Preserve Air Momentum", motor.PreserveAirMomentum);
            Vector3 colSize = EditorGUILayout.Vector3Field("Collider Size (BoxCollider)", motor.ColliderSize);

            if (EditorGUI.EndChangeCheck())
            {
                if (!Application.isPlaying) Undo.RecordObject(motor, "Tune Robot Motor");
                motor.SetMoveSpeed(walkSpeed);
                motor.SetTurnSpeed(turnSpeed);
                motor.SetJumpHeight(jumpH);
                motor.SetStepHeight(stepH);
                motor.EnableStepOver = stepOver;
                motor.PreserveAirMomentum = airMom;
                motor.ColliderSize = colSize;
                if (!Application.isPlaying) EditorUtility.SetDirty(motor);
            }

            if (GUILayout.Button("Reset Motor & Collider Defaults", GUILayout.Width(210f)))
            {
                motor.SetMoveSpeed(2f);
                motor.SetTurnSpeed(220f);
                motor.SetJumpHeight(1.25f);
                motor.SetStepHeight(0.16f);
                motor.EnableStepOver = true;
                motor.PreserveAirMomentum = false;
                motor.ColliderSize = new Vector3(0.85f, 0.95f, 0.85f);
            }
            EditorGUILayout.EndVertical();
        }

        // Passable Clutter & Chunk Rules
        if (sensor != null)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Sensor Passable Clutter & Chunk Rules", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            bool treatClutter = EditorGUILayout.Toggle("Walk Over Flat Floor Clutter", sensor.TreatPassableFloorClutterAsClear);
            float maxH        = EditorGUILayout.Slider("Auto Clutter Max Height (m)", sensor.PassableClutterMaxHeight, 0f, 0.45f);
            bool blockUnload  = EditorGUILayout.Toggle("Block On Unloaded Chunks", sensor.BlockOnUnloadedChunks);

            if (EditorGUI.EndChangeCheck())
            {
                if (!Application.isPlaying) Undo.RecordObject(sensor, "Tune Robot Sensor");
                sensor.TreatPassableFloorClutterAsClear = treatClutter;
                sensor.PassableClutterMaxHeight = maxH;
                sensor.BlockOnUnloadedChunks = blockUnload;
                if (!Application.isPlaying) EditorUtility.SetDirty(sensor);
                SceneView.RepaintAll();
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                $"Active Overrides: {sensor.ForcedPassableBlockIds.Count} Forced Passable, {sensor.ForcedBlockingBlockIds.Count} Forced Solid",
                EditorStyles.miniLabel);
            if (GUILayout.Button("Clear Overrides", GUILayout.Width(110f)))
            {
                sensor.ClearPassabilityOverrides();
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            // Live table of custom micro-voxel blocks from BlockRegistry
            VoxelBlockRegistry reg = ResolveBlockRegistry(sensor);
            if (reg != null)
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.LabelField("Custom Micro-Voxel Blocks — Live Passability Matrix", EditorStyles.boldLabel);

                var blocks = reg.RegisteredBlocks;
                for (int i = 0; i < blocks.Count; i++)
                {
                    var bt = blocks[i];
                    if (bt == null || !bt.IsCustomMesh) continue;

                    float h = reg.GetBlockHeightNormalized(bt.blockId);
                    bool passableNow = sensor.IsPassableClutterBlock(bt.blockId);
                    bool? ov = sensor.GetBlockPassabilityOverride(bt.blockId);

                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"#{bt.blockId,-3} {bt.blockName}", GUILayout.MinWidth(210f));
                    EditorGUILayout.LabelField($"{h:F3}m", GUILayout.Width(48f));

                    Color prev = GUI.color;
                    GUI.color = passableNow ? new Color(0.45f, 0.95f, 0.95f) : new Color(1f, 0.65f, 0.55f);
                    EditorGUILayout.LabelField(passableNow ? "PASSABLE" : "SOLID", EditorStyles.boldLabel, GUILayout.Width(72f));
                    GUI.color = prev;

                    DrawOverrideButton(sensor, bt.blockId, null,  "Auto", ov == null);
                    DrawOverrideButton(sensor, bt.blockId, true,  "Pass", ov == true);
                    DrawOverrideButton(sensor, bt.blockId, false, "Solid", ov == false);
                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.EndVertical();
        }

        EditorGUILayout.EndScrollView();
    }

    private void DrawOverrideButton(VoxelBodySensor sensor, byte blockId, bool? val, string label, bool active)
    {
        Color prev = GUI.backgroundColor;
        if (active) GUI.backgroundColor = new Color(0.55f, 0.85f, 1f);
        if (GUILayout.Button(label, GUILayout.Width(42f)))
        {
            sensor.SetBlockPassabilityOverride(blockId, val);
            SceneView.RepaintAll();
        }
        GUI.backgroundColor = prev;
    }

    // ── Tab 2: Live main.py Script Editor & Console ──────────────────────────

    private void DrawScriptEditorTab(RobotController robot)
    {
        var runner = robot.Runner;

        // Runner status bar
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("ScriptRunner State:", EditorStyles.boldLabel, GUILayout.Width(120f));
        if (runner != null)
        {
            EditorGUILayout.LabelField(
                $"{runner.Status}   |   ThreadAlive={runner.IsThreadAlive}   |   Elapsed={runner.ElapsedScriptTime:F1}s   |   Actions={runner.TotalActionsExecuted}");
        }
        else
        {
            EditorGUILayout.LabelField("No ScriptRunner attached!");
        }
        EditorGUILayout.EndHorizontal();

        if (runner != null)
        {
            EditorGUILayout.BeginHorizontal();
            float timeout = EditorGUILayout.FloatField("Timeout (0=none)", runner.ScriptTimeout, GUILayout.Width(240f));
            if (Mathf.Abs(timeout - runner.ScriptTimeout) > 0.001f)
                runner.SetTimeout(Mathf.Max(0f, timeout));
            runner.Verbose = EditorGUILayout.ToggleLeft("Verbose Logs", runner.Verbose, GUILayout.Width(105f));
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(runner.LastError))
                EditorGUILayout.HelpBox(runner.LastError, MessageType.Error);
        }
        EditorGUILayout.EndVertical();

        // Script toolbar
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField($"File: {_scriptFileName}{(_scriptDirty ? "*" : "")}", EditorStyles.boldLabel, GUILayout.Width(130f));

        if (GUILayout.Button("Reload", GUILayout.Width(60f)))
        {
            LoadScriptFromDisk();
            _lastStatusBanner = $"Reloaded '{_scriptFileName}' from {ScriptStorageManager.ScriptsDirectory}.";
        }
        if (GUILayout.Button("Save", GUILayout.Width(52f)))
        {
            if (ScriptStorageManager.SaveScript(_scriptFileName, _scriptBuffer))
            {
                _scriptDirty = false;
                _lastStatusBanner = $"Saved '{_scriptFileName}'.";
            }
        }

        using (new EditorGUI.DisabledScope(!Application.isPlaying || runner == null))
        {
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.45f, 0.95f, 0.55f);
            if (GUILayout.Button("Run on Robot", GUILayout.Width(96f)))
            {
                ScriptStorageManager.SaveScript(_scriptFileName, _scriptBuffer);
                _scriptDirty = false;
                runner.RunScript(_scriptBuffer);
                _lastStatusBanner = $"Running '{_scriptFileName}' on '{robot.DeviceName}'.";
            }
            GUI.backgroundColor = new Color(1f, 0.55f, 0.55f);
            if (GUILayout.Button("Stop", GUILayout.Width(52f)))
            {
                runner.StopScript();
                _lastStatusBanner = $"Stopped '{robot.DeviceName}'.";
            }
            GUI.backgroundColor = prevBg;
        }

        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Load Stress Preset", GUILayout.Width(122f)))
        {
            _scriptBuffer = StressTestPythonScript;
            _scriptDirty  = true;
        }
        EditorGUILayout.EndHorizontal();

        // Code TextArea
        _scrollScript = EditorGUILayout.BeginScrollView(_scrollScript, GUILayout.MinHeight(190f), GUILayout.MaxHeight(280f));
        EditorGUI.BeginChangeCheck();
        string updated = EditorGUILayout.TextArea(_scriptBuffer, GUILayout.ExpandHeight(true));
        if (EditorGUI.EndChangeCheck())
        {
            _scriptBuffer = updated;
            _scriptDirty  = true;
        }
        EditorGUILayout.EndScrollView();

        // Recent Python Console
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField("Recent Python Output", EditorStyles.boldLabel);
        GUILayout.FlexibleSpace();
        if (runner != null && GUILayout.Button("Clear", GUILayout.Width(52f)))
            runner.ClearRecentOutput();
        EditorGUILayout.EndHorizontal();

        _scrollConsole = EditorGUILayout.BeginScrollView(_scrollConsole, GUILayout.Height(110f));
        if (runner != null)
        {
            var entries = runner.RecentOutput;
            for (int i = 0; i < entries.Count; i++)
            {
                Color prev = GUI.contentColor;
                if (entries[i].Type == LogType.Error)        GUI.contentColor = new Color(1f, 0.48f, 0.48f);
                else if (entries[i].Type == LogType.Warning) GUI.contentColor = new Color(1f, 0.85f, 0.42f);
                EditorGUILayout.LabelField(entries[i].Message, EditorStyles.wordWrappedMiniLabel);
                GUI.contentColor = prev;
            }
        }
        EditorGUILayout.EndScrollView();
        EditorGUILayout.EndVertical();
    }

    // ── Diagnostic Snapshot Export ───────────────────────────────────────────

    private void ExportDiagnosticSnapshot(RobotController robot)
    {
        if (robot == null) return;
        robot.EnsureInitialized();

        if (!Directory.Exists(SnapshotDir))
            Directory.CreateDirectory(SnapshotDir);

        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        string jsonPath       = Path.Combine(SnapshotDir, $"robot_snapshot_{stamp}.json");
        string mdPath         = Path.Combine(SnapshotDir, $"robot_snapshot_{stamp}.md");
        string latestJsonPath = Path.Combine(SnapshotDir, "robot_latest_snapshot.json");
        string latestMdPath   = Path.Combine(SnapshotDir, "robot_latest_snapshot.md");

        var motor  = robot.Motor;
        var sensor = robot.Sensor;
        var runner = robot.Runner;
        var world  = sensor != null ? sensor.World : VoxelWorldManager.Instance;

        Vector3 pos = robot.transform.position;
        Vector3Int cell = sensor != null ? sensor.OccupiedBlock() : Vector3Int.FloorToInt(pos);
        Vector3Int facing = sensor != null ? sensor.FacingDirection() : Vector3Int.forward;
        float driftXZ = Mathf.Sqrt(Mathf.Pow(pos.x - (cell.x + 0.5f), 2f) + Mathf.Pow(pos.z - (cell.z + 0.5f), 2f));

        var pAhead  = sensor != null ? sensor.ProbeAhead()  : default;
        var pBehind = sensor != null ? sensor.ProbeBehind() : default;
        var pLeft   = sensor != null ? sensor.ProbeLeft()   : default;
        var pRight  = sensor != null ? sensor.ProbeRight()  : default;
        var pAbove  = sensor != null ? sensor.ProbeAbove()  : default;
        var pBelow  = sensor != null ? sensor.ProbeBelow()  : default;

        var prevCulture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
        // Build JSON
        var js = new StringBuilder(2048);
        js.AppendLine("{");
        js.AppendLine($"  \"timestampUtc\": \"{DateTime.UtcNow:O}\",");
        js.AppendLine($"  \"deviceName\": \"{EscapeJson(robot.DeviceName)}\",");
        js.AppendLine($"  \"isPlaying\": {(Application.isPlaying ? "true" : "false")},");
        js.AppendLine($"  \"worldPosition\": [{pos.x:F4}, {pos.y:F4}, {pos.z:F4}],");
        js.AppendLine($"  \"gridCell\": [{cell.x}, {cell.y}, {cell.z}],");
        js.AppendLine($"  \"facing\": [{facing.x}, {facing.y}, {facing.z}],");
        js.AppendLine($"  \"driftXZ\": {driftXZ:F5},");
        js.AppendLine($"  \"motor\": {{");
        js.AppendLine($"    \"state\": \"{(motor != null ? motor.State.ToString() : "None")}\",");
        js.AppendLine($"    \"isGrounded\": {(motor != null && motor.IsGrounded ? "true" : "false")},");
        js.AppendLine($"    \"moveSpeed\": {(motor != null ? motor.MoveSpeed : 0f):F3},");
        js.AppendLine($"    \"turnSpeed\": {(motor != null ? motor.TurnSpeed : 0f):F3},");
        js.AppendLine($"    \"jumpHeight\": {(motor != null ? motor.JumpHeight : 0f):F3},");
        js.AppendLine($"    \"stepHeight\": {(motor != null ? motor.StepHeight : 0f):F3},");
        js.AppendLine($"    \"enableStepOver\": {(motor != null && motor.EnableStepOver ? "true" : "false")},");
        js.AppendLine($"    \"stepsCompleted\": {(motor != null ? motor.TotalStepsCompleted : 0)},");
        js.AppendLine($"    \"stallCount\": {(motor != null ? motor.TotalStallCount : 0)},");
        js.AppendLine($"    \"stepOverRecoveries\": {(motor != null ? motor.TotalStepOverRecoveries : 0)},");
        js.AppendLine($"    \"chunkSeamsCrossed\": {(motor != null ? motor.TotalChunkSeamsCrossed : 0)}");
        js.AppendLine("  },");
        js.AppendLine($"  \"lastDiagnostic\": {{");
        js.AppendLine($"    \"hasFailure\": {(motor != null && motor.LastDiagnostic.HasFailure ? "true" : "false")},");
        js.AppendLine($"    \"reason\": \"{EscapeJson(motor != null ? motor.LastDiagnostic.FailureReason : "")}\",");
        js.AppendLine($"    \"blockId\": {(motor != null ? motor.LastDiagnostic.BlockedBlockId : 0)},");
        js.AppendLine($"    \"blockName\": \"{EscapeJson(motor != null ? motor.LastDiagnostic.BlockedBlockName : "")}\",");
        js.AppendLine($"    \"colliderName\": \"{EscapeJson(motor != null ? motor.LastDiagnostic.BlockingColliderName : "")}\",");
        js.AppendLine($"    \"colliderLayer\": \"{EscapeJson(motor != null ? motor.LastDiagnostic.BlockingColliderLayer : "")}\"");
        js.AppendLine("  },");
        js.AppendLine("  \"sensors\": {");
        AppendProbeJson(js, "ahead",  pAhead,  true);
        AppendProbeJson(js, "behind", pBehind, true);
        AppendProbeJson(js, "left",   pLeft,   true);
        AppendProbeJson(js, "right",  pRight,  true);
        AppendProbeJson(js, "above",  pAbove,  true);
        AppendProbeJson(js, "below",  pBelow,  false);
        js.AppendLine("  },");
        js.AppendLine($"  \"physicsBubble\": {{");
        js.AppendLine($"    \"inBubble\": {(world != null && world.IsInPhysicsBubble(cell.x, cell.z) ? "true" : "false")},");
        js.AppendLine($"    \"chunkLoaded\": {(world != null && world.IsChunkLoaded(cell.x, cell.z) ? "true" : "false")},");
        js.AppendLine($"    \"chunkPhysicsReady\": {(world != null && world.IsChunkPhysicsReady(cell.x, cell.y - 1, cell.z) ? "true" : "false")}");
        js.AppendLine("  },");
        js.AppendLine($"  \"scriptRunner\": {{");
        js.AppendLine($"    \"status\": \"{(runner != null ? runner.Status.ToString() : "None")}\",");
        js.AppendLine($"    \"threadAlive\": {(runner != null && runner.IsThreadAlive ? "true" : "false")},");
        js.AppendLine($"    \"lastError\": \"{EscapeJson(runner != null ? runner.LastError : "")}\"");
        js.AppendLine("  }");
        js.AppendLine("}");

        // Build Markdown
        var md = new StringBuilder(1536);
        md.AppendLine($"# Robot Diagnostic Snapshot — `{robot.DeviceName}`");
        md.AppendLine($"- **Timestamp (UTC):** {DateTime.UtcNow:O}");
        md.AppendLine($"- **Position:** `({pos.x:F3}, {pos.y:F3}, {pos.z:F3})` | **Grid Cell:** `({cell.x}, {cell.y}, {cell.z})` | **Drift XZ:** `{driftXZ * 1000f:F2} mm`");
        md.AppendLine($"- **Motor:** `{motor?.State}` | Grounded=`{motor?.IsGrounded}` | Speed=`{motor?.MoveSpeed:F2}` | StepHeight=`{motor?.StepHeight:F3}m`");
        md.AppendLine($"- **Counters:** Steps=`{motor?.TotalStepsCompleted}`, Stalls=`{motor?.TotalStallCount}`, Step-Over Recoveries=`{motor?.TotalStepOverRecoveries}`, Chunk Seams=`{motor?.TotalChunkSeamsCrossed}`");
        md.AppendLine($"- **Last Failure:** `{(motor != null && motor.LastDiagnostic.HasFailure ? motor.LastDiagnostic.FormatSummary() : "None")}`");
        md.AppendLine($"- **ScriptRunner:** `{(runner != null ? runner.Status.ToString() : "None")}` | ThreadAlive=`{runner?.IsThreadAlive}`");
        md.AppendLine();
        md.AppendLine("## 6-Direction Sensor Matrix");
        md.AppendLine("| Direction | Cell | Block | Height | Passable Clutter | Blocked | Physics Ready |");
        md.AppendLine("|---|---|---|---:|:---:|:---:|:---:|");
        AppendProbeMd(md, "Ahead",  pAhead);
        AppendProbeMd(md, "Behind", pBehind);
        AppendProbeMd(md, "Left",   pLeft);
        AppendProbeMd(md, "Right",  pRight);
        AppendProbeMd(md, "Above",  pAbove);
        AppendProbeMd(md, "Below",  pBelow);

        File.WriteAllText(jsonPath, js.ToString(), Encoding.UTF8);
        File.WriteAllText(mdPath, md.ToString(), Encoding.UTF8);
        File.WriteAllText(latestJsonPath, js.ToString(), Encoding.UTF8);
        File.WriteAllText(latestMdPath, md.ToString(), Encoding.UTF8);

        _lastStatusBanner = $"Exported snapshot to {jsonPath} & {mdPath}";
        Debug.Log($"[RobotInspectorWindow] {_lastStatusBanner}");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prevCulture;
        }
    }

    private static void AppendProbeJson(StringBuilder sb, string dir, VoxelBodySensor.VoxelCellProbe p, bool comma)
    {
        sb.Append($"    \"{dir}\": {{ \"cell\": [{p.Cell.x},{p.Cell.y},{p.Cell.z}], \"blockId\": {p.BlockId}, \"blockName\": \"{EscapeJson(p.BlockName)}\", \"height\": {p.BlockHeight:F4}, \"passableClutter\": {(p.IsPassableClutter ? "true" : "false")}, \"blocked\": {(p.IsBlocked ? "true" : "false")}, \"unloaded\": {(p.IsUnloadedChunk ? "true" : "false")}, \"physicsReady\": {(p.IsPhysicsReady ? "true" : "false")} }}");
        sb.AppendLine(comma ? "," : "");
    }

    private static void AppendProbeMd(StringBuilder sb, string dir, VoxelBodySensor.VoxelCellProbe p)
    {
        sb.AppendLine($"| {dir} | `({p.Cell.x}, {p.Cell.y}, {p.Cell.z})` | `#{p.BlockId}` {p.BlockName} | {p.BlockHeight:F3}m | {p.IsPassableClutter} | {p.IsBlocked} | {p.IsPhysicsReady} |");
    }

    // ── GUI Helpers ──────────────────────────────────────────────────────────

    private static void DrawKeyVal(string key, string val)
    {
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField(key, EditorStyles.miniBoldLabel, GUILayout.Width(76f));
        EditorGUILayout.LabelField(val, EditorStyles.miniLabel);
        EditorGUILayout.EndHorizontal();
    }

    private static void DrawStateBadge(string label, VoxelGridMotor.MotorState state)
    {
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel, GUILayout.Width(76f));
        Color prev = GUI.color;
        GUI.color = RobotDebugOverlay.GetMotorStateColor(state);
        EditorGUILayout.LabelField(state.ToString().ToUpperInvariant(), EditorStyles.boldLabel);
        GUI.color = prev;
        EditorGUILayout.EndHorizontal();
    }

    private static void DrawProbeRow(
        string dirLabel,
        VoxelBodySensor.VoxelCellProbe probe,
        VoxelBodySensor sensor,
        Vector3Int dir,
        bool isHoriz,
        bool isBelow)
    {
        bool jumpable = isHoriz && probe.IsBlocked && !probe.IsUnloadedChunk &&
                        sensor.CanJumpInDirection(dir, out _, out _);

        string status;
        Color col;
        if (isBelow)
        {
            status = probe.IsBlocked ? "GROUND OK" : "OPEN DROP";
            col    = probe.IsBlocked ? new Color(0.35f, 0.95f, 0.50f) : new Color(1f, 0.58f, 0.25f);
        }
        else if (probe.IsUnloadedChunk)
        {
            status = "UNLOADED";
            col    = new Color(1f, 0.45f, 0.45f);
        }
        else if (probe.IsPassableClutter)
        {
            status = "CLUTTER (OK)";
            col    = new Color(0.35f, 0.92f, 0.98f);
        }
        else if (jumpable)
        {
            status = "JUMPABLE";
            col    = new Color(1f, 0.88f, 0.25f);
        }
        else if (probe.IsBlocked)
        {
            status = "BLOCKED";
            col    = new Color(1f, 0.40f, 0.40f);
        }
        else
        {
            status = "CLEAR";
            col    = new Color(0.35f, 0.95f, 0.50f);
        }

        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField(dirLabel, EditorStyles.miniBoldLabel, GUILayout.Width(56f));

        Color prev = GUI.color;
        GUI.color = col;
        EditorGUILayout.LabelField(status, EditorStyles.boldLabel, GUILayout.Width(96f));
        GUI.color = prev;

        EditorGUILayout.LabelField(
            $"({probe.Cell.x},{probe.Cell.y},{probe.Cell.z})  #{probe.BlockId} {probe.BlockName}  h={probe.BlockHeight:F3}m  phys={(probe.IsPhysicsReady ? "Y" : "N")}",
            EditorStyles.miniLabel);
        EditorGUILayout.EndHorizontal();
    }

    private static VoxelBlockRegistry ResolveBlockRegistry(VoxelBodySensor sensor)
    {
        var w = sensor != null ? sensor.World : VoxelWorldManager.Instance;
        if (w != null && w.Settings != null && w.Settings.blockRegistry != null)
            return w.Settings.blockRegistry;
        if (VoxelBlockRegistry.Instance != null)
            return VoxelBlockRegistry.Instance;
        return AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>(
            "Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset");
    }

    private static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }
}
