using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Stopwatch = System.Diagnostics.Stopwatch;

// ─────────────────────────────────────────────────────────────────────────────
//  RobotLifecycleVerifier — End-to-end headless & Play-Mode verification suite
//  for PyBridge programmable robots (Robot_A, VoxelGridMotor, VoxelBodySensor,
//  RobotAPI, ScriptRunner, DeviceRegistry, DeviceBus, GridSystem, PlacedItem).
//
//  Menu: GridBasedSandbox > PyBridge > Run Robot Verification Suite
//  CLI:  -executeMethod RobotLifecycleVerifier.RunHeadless
//
//  Outputs:
//    Logs/PyBridge/robot_verification_report.json
//    Logs/PyBridge/robot_verification_report.md
// ─────────────────────────────────────────────────────────────────────────────

public static class RobotLifecycleVerifier
{
    private const string ReportDir          = "Logs/PyBridge";
    private const string JsonReportPath     = "Logs/PyBridge/robot_verification_report.json";
    private const string MarkdownReportPath = "Logs/PyBridge/robot_verification_report.md";

    private const string RobotAPrefabPath       = "Assets/Prefabs/PythonEntities/Robot_A.prefab";
    private const string BackroomsGenPath       = "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset";
    private const string BackroomsSettingsPath  = "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset";
    private const string BlockRegistryPath      = "Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset";

    private const float FixedDt = 0.02f; // 50 Hz deterministic physics step

    private sealed class SuiteResult
    {
        public string Name;
        public bool   Passed;
        public double DurationMs;
        public string Summary;
        public readonly List<string> Details = new();
        public readonly Dictionary<string, string> Metrics = new();
    }

    private sealed class HarnessContext : IDisposable
    {
        public GameObject        Root;
        public VoxelWorldManager WorldManager;
        public GridSystem        GridSystem;
        public Transform         ColliderContainer;
        public VoxelWorldSettings Settings;
        public VoxelBlockRegistry Registry;

        private readonly Dictionary<Vector2Int, GameObject> _chunkColliderGos = new();
        private readonly List<Mesh>                         _ownedMeshes      = new();
        private readonly List<GameObject>                   _spawnedRobots    = new();
        private int _chunkLayer;

        public HarnessContext(VoxelWorldSettings settings, WorldGenerator generator = null, int seed = 12345, Action<Vector2Int> onEnsureCollider = null)
        {
            Settings = settings;
            Registry = settings != null ? settings.blockRegistry : null;
            Registry?.Initialize();

            _chunkLayer = LayerMask.NameToLayer("Chunk");
            if (_chunkLayer < 0) _chunkLayer = 11;

            Root = new GameObject("RobotVerifierHarness");
            WorldManager = Root.AddComponent<VoxelWorldManager>();
            GridSystem   = Root.AddComponent<GridSystem>();
            GridSystem.cellSize = 1f;
            GridSystem.gridOffset = Vector3.zero;
            GridSystem.snapToCenter = true;

            var colGo = new GameObject("ChunkColliders");
            colGo.transform.SetParent(Root.transform, false);
            ColliderContainer = colGo.transform;

            WorldManager.InitializeHeadlessTestHarness(
                settings,
                generator,
                seed,
                onEnsureCollider ?? (coord => RebuildChunkCollider(coord)));
        }

        public VoxelChunkData CreateFlatFloorChunk(Vector2Int coord, byte floorBlockId, int floorWorldY = 1)
        {
            var data = new VoxelChunkData(coord, Settings.chunkWidth, Settings.TotalWorldHeight);
            int lyFloor = Settings.WorldYToLocal(floorWorldY);
            for (int lx = 0; lx < Settings.chunkWidth; lx++)
            for (int lz = 0; lz < Settings.chunkWidth; lz++)
            {
                data.SetBlock(lx, lyFloor, lz, floorBlockId);
            }
            WorldManager.InjectTestChunk(data, colliderReady: false);
            return data;
        }

        public void SetBlock(int wx, int wy, int wz, byte id, byte rotY = 0)
        {
            int cw = Settings.chunkWidth;
            int cx = wx >= 0 ? wx / cw : (wx - cw + 1) / cw;
            int cz = wz >= 0 ? wz / cw : (wz - cw + 1) / cw;
            var coord = new Vector2Int(cx, cz);

            if (!WorldManager.TryGetCachedChunk(coord, out VoxelChunkData data))
            {
                data = new VoxelChunkData(coord, cw, Settings.TotalWorldHeight);
                WorldManager.InjectTestChunk(data, colliderReady: false);
            }

            int lx = wx - data.WorldOriginX;
            int ly = Settings.WorldYToLocal(wy);
            int lz = wz - data.WorldOriginZ;
            if (data.IsInBounds(lx, ly, lz))
                data.SetBlock(lx, ly, lz, id, rotY);
        }

        public void RebuildChunkCollider(Vector2Int coord)
        {
            if (!WorldManager.TryGetCachedChunk(coord, out VoxelChunkData data) || data == null)
                return;

            if (_chunkColliderGos.TryGetValue(coord, out GameObject existing) && existing != null)
            {
                UnityEngine.Object.DestroyImmediate(existing);
                _chunkColliderGos.Remove(coord);
            }

            Mesh colMesh = BuildChunkColliderMesh(data, Settings, WorldManager);
            var go = new GameObject($"TestChunkCol_{coord.x}_{coord.y}");
            go.layer = _chunkLayer;
            go.transform.SetParent(ColliderContainer, false);
            go.transform.position = Vector3.zero;
            go.AddComponent<VoxelTerrainCollider>();

            if (colMesh != null && colMesh.vertexCount > 0)
            {
                _ownedMeshes.Add(colMesh);
                var mc = go.AddComponent<MeshCollider>();
                mc.cookingOptions = MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.UseFastMidphase;
                mc.sharedMesh = colMesh;
            }

            _chunkColliderGos[coord] = go;
            WorldManager.SetTestChunkColliderReady(coord, true);
            Physics.SyncTransforms();
        }

        public void RebuildAllChunkColliders(IEnumerable<Vector2Int> coords)
        {
            foreach (var c in coords)
                RebuildChunkCollider(c);
        }

        public RobotController SpawnRobot(GameObject prefab, Vector3Int gridCell, float yawDeg = 0f, bool bindGrid = false)
        {
            Vector3 worldPos = new Vector3(gridCell.x + 0.5f, gridCell.y, gridCell.z + 0.5f);
            Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
            GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, rot);
            _spawnedRobots.Add(go);

            var rc = go.GetComponentInChildren<RobotController>(true);
            if (rc != null)
            {
                rc.EnsureInitialized();
                rc.Sensor?.SetWorld(WorldManager);
                if (rc.Runner != null) rc.Runner.Verbose = false;
                // Ensure OnEnable registration has fired in Edit Mode
                DeviceRegistry.Register(rc);
                if (!VoxelGridMotor.ActiveMotors.Contains(rc.Motor))
                    VoxelGridMotor.ActiveMotors.Add(rc.Motor);

                if (bindGrid)
                {
                    var placed = go.GetComponent<PlacedItem>();
                    if (placed == null) placed = go.AddComponent<PlacedItem>();
                    GridSystem.PlaceObjectInCell(gridCell, go);
                    rc.BindGridOccupancy(GridSystem, gridCell);
                }
            }

            Physics.SyncTransforms();
            return rc;
        }

        public void Dispose()
        {
            ScriptRunner.StopAllActiveRunners();

            for (int i = 0; i < _spawnedRobots.Count; i++)
            {
                if (_spawnedRobots[i] != null)
                    UnityEngine.Object.DestroyImmediate(_spawnedRobots[i]);
            }
            _spawnedRobots.Clear();

            for (int i = 0; i < _ownedMeshes.Count; i++)
            {
                if (_ownedMeshes[i] != null)
                    UnityEngine.Object.DestroyImmediate(_ownedMeshes[i]);
            }
            _ownedMeshes.Clear();

            if (Root != null)
                UnityEngine.Object.DestroyImmediate(Root);

            VoxelGridMotor.ActiveMotors.Clear();
            DeviceRegistry.Clear();
            DeviceBus.Clear();
        }
    }

    // ── Public Entry Points ──────────────────────────────────────────────────

    [MenuItem("GridBasedSandbox/PyBridge/Run Robot Verification Suite", false, 41)]
    public static void RunFromMenu()
    {
        bool passed = RunAllSuites(out string markdownReport, out string jsonReport);
        WriteReports(markdownReport, jsonReport);

        if (passed) Debug.Log(markdownReport);
        else Debug.LogError(markdownReport);

        if (!Application.isBatchMode)
        {
            EditorUtility.DisplayDialog(
                passed ? "Robot Verification Suite — PASSED" : "Robot Verification Suite — FAILED",
                $"Report written to:\n{MarkdownReportPath}\n{JsonReportPath}\n\nSee Console for full summary.",
                "OK");
        }
    }

    public static void RunHeadless()
    {
        bool passed = RunAllSuites(out string markdownReport, out string jsonReport);
        WriteReports(markdownReport, jsonReport);

        Debug.Log(markdownReport);
        EditorApplication.Exit(passed ? 0 : 1);
    }

    public static bool RunAllSuites(out string markdownReport, out string jsonReport)
    {
        var prevCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var totalSw = Stopwatch.StartNew();
        var results = new List<SuiteResult>();

        SimulationMode prevSimMode = Physics.simulationMode;
        string prevScenePath = SceneManager.GetActiveScene().path;
        bool createdTempScene = false;
        bool allPassed = true;

        try
        {
            // Isolate physics in a clean empty scene when running in Edit Mode / batchmode
            if (!Application.isPlaying)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                createdTempScene = true;
                Physics.simulationMode = SimulationMode.Script;
            }

            // Ensure Robot_A & Robot_Test prefabs are upgraded cleanly before verifying
            GameObject robotPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RobotAPrefabPath);
            var backroomsGen       = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(BackroomsGenPath);
            var backroomsSettings  = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(BackroomsSettingsPath);
            var blockRegistry      = AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>(BlockRegistryPath);

            if (robotPrefab == null || backroomsGen == null || backroomsSettings == null || blockRegistry == null)
            {
                var errRes = new SuiteResult
                {
                    Name = "0. Asset Pre-Flight",
                    Passed = false,
                    Summary = $"Missing core assets: robotPrefab={robotPrefab != null}, backroomsGen={backroomsGen != null}, backroomsSettings={backroomsSettings != null}, blockRegistry={blockRegistry != null}"
                };
                results.Add(errRes);
                allPassed = false;
            }
            else
            {
                blockRegistry.Initialize();
                backroomsGen.Prepare();

                results.Add(RunSuite1_SpawnRegistrationCleanup(robotPrefab, backroomsSettings));
                results.Add(RunSuite2_LocomotionAndSnapPrecision(robotPrefab, backroomsSettings));
                results.Add(RunSuite3_SensorAccuracyAndClutter(robotPrefab, backroomsSettings, blockRegistry));
                results.Add(RunSuite4_StressMazeAutonomy(robotPrefab, backroomsGen, backroomsSettings, blockRegistry));
                results.Add(RunSuite5_ScriptRunnerLifecycle(robotPrefab, backroomsSettings));

                for (int i = 0; i < results.Count; i++)
                    allPassed &= results[i].Passed;
            }
        }
        catch (Exception ex)
        {
            allPassed = false;
            results.Add(new SuiteResult
            {
                Name = "Unhandled Exception",
                Passed = false,
                Summary = ex.ToString()
            });
        }
        finally
        {
            ScriptRunner.StopAllActiveRunners();
            VoxelGridMotor.ActiveMotors.Clear();
            DeviceRegistry.Clear();
            DeviceBus.Clear();

            if (!Application.isPlaying)
                Physics.simulationMode = prevSimMode;

            if (createdTempScene && !Application.isBatchMode && !string.IsNullOrEmpty(prevScenePath) && File.Exists(prevScenePath))
            {
                try { EditorSceneManager.OpenScene(prevScenePath, OpenSceneMode.Single); } catch { }
            }
        }

        totalSw.Stop();
        markdownReport = BuildMarkdownReport(results, allPassed, totalSw.Elapsed.TotalMilliseconds);
        jsonReport     = BuildJsonReport(results, allPassed, totalSw.Elapsed.TotalMilliseconds);
        CultureInfo.CurrentCulture = prevCulture;
        return allPassed;
    }

    // ── SUITE 1: Spawn, Registration & Cleanup ───────────────────────────────

    private static SuiteResult RunSuite1_SpawnRegistrationCleanup(GameObject robotPrefab, VoxelWorldSettings settings)
    {
        var sw = Stopwatch.StartNew();
        var res = new SuiteResult { Name = "1. Spawn, Registration & Cleanup" };

        DeviceRegistry.Clear();
        DeviceBus.Clear();

        using var h = new HarnessContext(settings);
        h.CreateFlatFloorChunk(Vector2Int.zero, floorBlockId: 20, floorWorldY: 1);
        h.RebuildChunkCollider(Vector2Int.zero);

        // Prefab structure check
        var prefabCtrl    = robotPrefab.GetComponent<RobotController>();
        var prefabOverlay = robotPrefab.GetComponent<RobotDebugOverlay>();
        var prefabBox     = robotPrefab.GetComponent<BoxCollider>();
        bool prefabRootOk = prefabCtrl != null && prefabOverlay != null && prefabBox != null &&
                            prefabBox.sharedMaterial != null;
        res.Details.Add($"Prefab root check: RobotControllerOnRoot={prefabCtrl != null}, DebugOverlay={prefabOverlay != null}, BoxCollider={prefabBox != null}");

        // 1. Spawn Robot_A #1 and Robot_A #2
        var r1 = h.SpawnRobot(robotPrefab, new Vector3Int(2, 2, 2), yawDeg: 0f, bindGrid: true);
        var r2 = h.SpawnRobot(robotPrefab, new Vector3Int(4, 2, 2), yawDeg: 0f, bindGrid: true);

        bool namingOk = r1 != null && r2 != null &&
                        r1.DeviceName == "Robot_A" &&
                        r2.DeviceName == "Robot_A_2" &&
                        DeviceRegistry.Count == 2 &&
                        ReferenceEquals(DeviceRegistry.Get("Robot_A"), r1) &&
                        ReferenceEquals(DeviceRegistry.Get("Robot_A_2"), r2);
        res.Details.Add($"Duplicate naming: r1='{r1?.DeviceName}', r2='{r2?.DeviceName}', registryCount={DeviceRegistry.Count}");

        bool initialGridOk = h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 2)) &&
                             h.GridSystem.IsCellOccupied(new Vector3Int(4, 2, 2)) &&
                             h.GridSystem.GetOccupiedCellCount() == 2;

        // 2. Move r1 forward 1 cell: verify GridSystem cell transfers with zero ghost cell
        SettleRobots(new[] { r1, r2 }, 0.3f);
        bool stepStarted = r1.MoveForward();
        PumpUntilIdle(new[] { r1, r2 }, 3f);

        Vector3Int r1CellAfter = r1.CurrentGridCell;
        bool gridMovedOk = stepStarted &&
                           r1CellAfter == new Vector3Int(2, 2, 3) &&
                           !h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 2)) &&
                           h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 3)) &&
                           h.GridSystem.GetOccupiedCellCount() == 2;
        res.Details.Add($"Grid cell tracking after step: cell={r1CellAfter}, oldCellFree={!h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 2))}, newCellOcc={h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 3))}");

        // 3. PlacedItem removal via GridSystem.RemoveObjectFromCell
        h.GridSystem.RemoveObjectFromCell(new Vector3Int(2, 2, 3));
        bool placedRemovalOk = (r1 == null) &&
                               !h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 3)) &&
                               DeviceRegistry.Get("Robot_A") == null &&
                               DeviceRegistry.Count == 1;
        res.Details.Add($"PlacedItem removal: destroyed={r1 == null}, cellCleared={!h.GridSystem.IsCellOccupied(new Vector3Int(2, 2, 3))}, regCount={DeviceRegistry.Count}");

        // 4. Rename r2 at runtime and DestroyImmediate directly — verify zero leaked devices or ghost grid cells
        r2.gameObject.name = "Robot_A_RenamedBeforeDestroy";
        UnityEngine.Object.DestroyImmediate(r2.gameObject);
        bool destroyCleanupOk = DeviceRegistry.Count == 0 &&
                                !h.GridSystem.IsCellOccupied(new Vector3Int(4, 2, 2)) &&
                                h.GridSystem.GetOccupiedCellCount() == 0;
        res.Details.Add($"Direct Destroy cleanup (after rename): regCount={DeviceRegistry.Count}, gridOccupied={h.GridSystem.GetOccupiedCellCount()}");

        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        res.Passed = prefabRootOk && namingOk && initialGridOk && gridMovedOk && placedRemovalOk && destroyCleanupOk;
        res.Metrics["leakedDevices"]   = DeviceRegistry.Count.ToString();
        res.Metrics["ghostGridCells"]  = h.GridSystem.GetOccupiedCellCount().ToString();
        res.Summary = res.Passed
            ? "Prefab root intact, Robot_A / Robot_A_2 duplicate naming, live GridSystem cell transfer, PlacedItem removal & Destroy cleanup verified (0 leaks)."
            : $"Failed: prefab={prefabRootOk}, naming={namingOk}, initGrid={initialGridOk}, gridMove={gridMovedOk}, placedRm={placedRemovalOk}, destroyClean={destroyCleanupOk}";
        return res;
    }

    // ── SUITE 2: Grid Locomotion & Snap Precision ────────────────────────────

    private static SuiteResult RunSuite2_LocomotionAndSnapPrecision(GameObject robotPrefab, VoxelWorldSettings settings)
    {
        var sw = Stopwatch.StartNew();
        var res = new SuiteResult { Name = "2. Grid Locomotion & Snap Precision" };

        DeviceRegistry.Clear();
        DeviceBus.Clear();

        int ensurePhysicsCalls = 0;
        HarnessContext harnessRef = null;

        using var h = new HarnessContext(settings, onEnsureCollider: coord =>
        {
            ensurePhysicsCalls++;
            harnessRef?.RebuildChunkCollider(coord);
        });
        harnessRef = h;

        // 2x2 chunk floor (chunks (0,0), (1,0), (0,1), (1,1)) so robot crosses X=15->16 and Z=15->16 chunk borders!
        h.CreateFlatFloorChunk(new Vector2Int(0, 0), floorBlockId: 20, floorWorldY: 1);
        h.CreateFlatFloorChunk(new Vector2Int(1, 0), floorBlockId: 20, floorWorldY: 1);
        h.CreateFlatFloorChunk(new Vector2Int(0, 1), floorBlockId: 20, floorWorldY: 1);
        h.CreateFlatFloorChunk(new Vector2Int(1, 1), floorBlockId: 20, floorWorldY: 1);

        // Place a 1-block climbable step at (18, 2, 16) and a second step behind at (17, 2, 16) + (17, 3, 16)
        // Wait: after climbing (18, 2, 16) facing +X, robot stands at (18, 3, 16) facing +X.
        // Putting a 2-high block behind at (17, 2, 16) & (17, 3, 16) gives a 1-block step UP behind (to Y=4 at (17, 4, 16))!
        // Wait: (17, 2, 16) must be open while approaching (18, 2, 16)! So instead put the climb stairs along +Z:
        // Robot ends flat loop at (17, 2, 16) facing +Z:
        //   step 1 ahead: (17, 2, 17) -> jump_forward lands on (17, 3, 17)!
        //   step 2 behind: robot stands on (17, 3, 17), steps forward to (17, 3, 18) on a 2-block platform,
        //   OR step up onto (17, 2, 17) (Y=3), then jump_back onto (17, 3, 16) (Wait: (17,3,16) is empty -> robot climbs a block at (17,3,18) after turning, or jump_back onto (17, 3, 16)? No, we can place (17, 2, 17) and (17, 2, 18)+(17, 3, 18):
        //   Approach from (17, 2, 16) facing +Z:
        //     1) jump_forward() -> lands on (17, 3, 17)
        //     2) turn_right(); turn_right() (now facing -Z!)
        //     3) jump_back() -> jumps backward (+Z) onto (17, 4, 18)!
        h.SetBlock(17, 2, 17, 20);
        h.SetBlock(17, 2, 18, 20);
        h.SetBlock(17, 3, 18, 20);

        // Rebuild chunks (0,0), (0,1), (1,1) upfront; leave chunk (1,0) intentionally unbaked so
        // crossing into (1,0) exercises EnsurePhysicsReadyAt on-demand collider baking!
        h.RebuildChunkCollider(new Vector2Int(0, 0));
        h.RebuildChunkCollider(new Vector2Int(0, 1));
        h.RebuildChunkCollider(new Vector2Int(1, 1));

        var robot = h.SpawnRobot(robotPrefab, new Vector3Int(13, 2, 14), yawDeg: 90f); // Facing +X toward chunk seam x=16
        SettleRobots(new[] { robot }, 0.35f);

        // Execute 60+ moves, back-moves, turns, jump, jump_forward, and jump_back through real IronPython ScriptRunner!
        string pyScript = @"
robot.wait_until_grounded(3.0)
robot.set_speed(7.0)
robot.set_turn_speed(540.0)

total = 0
# 4 loops crossing X=15<->16 and Z=15<->16 chunk borders (4 * 12 = 48 moves + 16 turns = 64 commands)
for lap in range(4):
    total += robot.move(4)        # X: 13 -> 17 (crosses chunk border X=16!)
    robot.turn_left()             # facing +Z
    total += robot.move(2)        # Z: 14 -> 16 (crosses chunk border Z=16!)
    robot.turn_left()             # facing -X
    total += robot.move(4)        # X: 17 -> 13 (crosses X=16 back!)
    robot.turn_left()             # facing -Z
    total += robot.move(2)        # Z: 16 -> 14 (crosses Z=16 back!)
    robot.turn_left()             # facing +X again

# Move to (17, 2, 16) using move + move_back + turns
total += robot.move(5)            # X: 13 -> 18
total += robot.move_back(1)       # X: 18 -> 17
robot.turn_left()                 # facing +Z
total += robot.move(2)            # Z: 14 -> 16

# In-place jump check
j0 = robot.jump()

# Jump forward onto 1-block step at (17, 2, 17) -> land at (17, 3, 17)
j1 = robot.jump_forward()

# Turn 180° (now facing -Z) and jump_back onto 1-block higher step at (17, 3, 18) -> land at (17, 4, 18)
robot.turn_right()
robot.turn_right()
j2 = robot.jump_back()

robot.report('moves', str(total))
robot.report('j0', str(j0))
robot.report('j1', str(j1))
robot.report('j2', str(j2))
";

        robot.Runner.SetTimeout(0f);
        robot.Runner.RunScript(pyScript);

        float maxDriftXZ = 0f;
        float maxYawDrift = 0f;
        int animSyncViolations = 0;
        int idleSnapshots = 0;
        int driftLogCount = 0;

        bool finished = PumpUntilScriptsFinish(
            new[] { robot },
            maxSimSeconds: 45f,
            maxWallSeconds: 20f,
            onTick: () =>
            {
                // Whenever motor transitions to idle between Python commands, check exact grid snap precision!
                if (!robot.IsAnimating && robot.Motor.IsGrounded)
                {
                    idleSnapshots++;
                    Vector3 p = robot.transform.position;
                    Vector3Int c = robot.Sensor.OccupiedBlock();
                    float dx = p.x - (c.x + 0.5f);
                    float dz = p.z - (c.z + 0.5f);
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d > 0.01f && driftLogCount < 3)
                    {
                        driftLogCount++;
                        var rb = robot.GetComponent<Rigidbody>();
                        Debug.LogWarning($"[Verifier-Suite2] Idle drift spike d={d:F5}m pos={p:F4} rbPos={(rb != null ? rb.position : Vector3.zero):F4} vel={robot.Motor.CurrentVelocity:F4} cell={c} state={robot.Motor.State} steps={robot.Motor.TotalStepsCompleted}");
                    }
                    if (d > maxDriftXZ) maxDriftXZ = d;

                    float yaw = robot.transform.eulerAngles.y;
                    float nearest90 = Mathf.Round(yaw / 90f) * 90f;
                    float yDiff = Mathf.Abs(Mathf.DeltaAngle(yaw, nearest90));
                    if (yDiff > maxYawDrift) maxYawDrift = yDiff;
                }
            });

        // Final settle check
        SettleRobots(new[] { robot }, 0.2f);
        Vector3 finalPos = robot.transform.position;
        Vector3Int finalCell = robot.Sensor.OccupiedBlock();
        float finalDriftXZ = Mathf.Sqrt(
            Mathf.Pow(finalPos.x - (finalCell.x + 0.5f), 2f) +
            Mathf.Pow(finalPos.z - (finalCell.z + 0.5f), 2f));
        if (finalDriftXZ > maxDriftXZ) maxDriftXZ = finalDriftXZ;

        string movesStr = DeviceBus.GetStatus(robot.DeviceName, "moves");
        int reportedMoves = int.TryParse(movesStr, out int m) ? m : 0;
        bool j0Ok = DeviceBus.GetStatus(robot.DeviceName, "j0") == "True";
        bool j1Ok = DeviceBus.GetStatus(robot.DeviceName, "j1") == "True";
        bool j2Ok = DeviceBus.GetStatus(robot.DeviceName, "j2") == "True";

        bool finalCellOk = finalCell == new Vector3Int(17, 4, 18);
        bool driftOk     = maxDriftXZ <= 0.01f && maxYawDrift <= 0.5f;
        bool movesOk     = reportedMoves == 56;
        bool jumpsOk     = j0Ok && j1Ok && j2Ok;
        bool seamsOk     = robot.Motor.TotalChunkSeamsCrossed >= 8 && ensurePhysicsCalls >= 1;
        bool noStalls    = robot.Motor.TotalStallCount == 0 && animSyncViolations == 0;

        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        res.Passed = finished && robot.Runner.Status == ScriptRunner.ScriptStatus.Completed &&
                     finalCellOk && driftOk && movesOk && jumpsOk && seamsOk && noStalls;

        res.Metrics["movesCompleted"]      = reportedMoves.ToString();
        res.Metrics["totalMotorSteps"]     = robot.Motor.TotalStepsCompleted.ToString();
        res.Metrics["maxDriftXZ_m"]        = maxDriftXZ.ToString("F5");
        res.Metrics["maxYawDrift_deg"]     = maxYawDrift.ToString("F3");
        res.Metrics["chunkSeamsCrossed"]   = robot.Motor.TotalChunkSeamsCrossed.ToString();
        res.Metrics["onDemandChunkBakes"]  = ensurePhysicsCalls.ToString();
        res.Metrics["stalls"]              = robot.Motor.TotalStallCount.ToString();
        res.Metrics["finalCell"]           = finalCell.ToString();

        res.Details.Add($"Moves={reportedMoves}/56, Jumps(inPlace={j0Ok}, fwd={j1Ok}, back={j2Ok}), FinalCell={finalCell} (expected (17,4,18))");
        res.Details.Add($"Precision: maxDriftXZ={maxDriftXZ:F5}m (limit <=0.01m), maxYawDrift={maxYawDrift:F3}deg, idleChecks={idleSnapshots}");
        res.Details.Add($"Chunk seams crossed={robot.Motor.TotalChunkSeamsCrossed}, EnsurePhysicsReadyAt bakes={ensurePhysicsCalls}, stalls={robot.Motor.TotalStallCount}");

        res.Summary = res.Passed
            ? $"60+ moves/turns/jumps across chunk seams passed: maxDriftXZ={maxDriftXZ:F4}m (<=0.01m), maxYawDrift={maxYawDrift:F2}°, seams={robot.Motor.TotalChunkSeamsCrossed}, 0 stalls."
            : $"Failed: finished={finished}, status={robot.Runner.Status}, err='{robot.Runner.LastError}', cell={finalCell}, moves={reportedMoves}/56, j=({j0Ok},{j1Ok},{j2Ok}), drift={maxDriftXZ:F4}m, stalls={robot.Motor.TotalStallCount}";
        return res;
    }

    // ── SUITE 3: Sensor Accuracy Matrix & Flat Clutter Walk-Over ─────────────

    private static SuiteResult RunSuite3_SensorAccuracyAndClutter(
        GameObject robotPrefab,
        VoxelWorldSettings settings,
        VoxelBlockRegistry registry)
    {
        var sw = Stopwatch.StartNew();
        var res = new SuiteResult { Name = "3. Sensor Accuracy Matrix & Flat Clutter Walk-Over" };

        DeviceRegistry.Clear();
        DeviceBus.Clear();

        using var h = new HarnessContext(settings);
        h.CreateFlatFloorChunk(new Vector2Int(0, 0), floorBlockId: 20, floorWorldY: 1);

        // Resolve real Backrooms block IDs from BlockRegistry
        byte wallId          = 21; // Backrooms_Wallpaper
        byte carpetId        = 20; // Backrooms_Carpet
        byte deskLeftId      = FindBlockId(registry, "Backrooms_OfficeDesk_x0_y0_z0", 70);
        byte deskRightId     = FindBlockId(registry, "Backrooms_OfficeDesk_x1_y0_z0", 71);
        byte singlePaperId   = FindBlockId(registry, "Backrooms_SinglePaperSheet",    84);
        byte twoPapersId     = FindBlockId(registry, "Backrooms_TwoLoosePapers",      85);
        byte scatteredId     = FindBlockId(registry, "Backrooms_ScatteredPapers",     83);
        byte crumpledId      = FindBlockId(registry, "Backrooms_CrumpledPapers",      86);
        byte droppedBinderId = FindBlockId(registry, "Backrooms_DroppedBinderStack",  87);

        // Station A (robot at (3, 2, 3), facing +Z):
        //   Ahead  (3,2,4): 1-block step (carpet) -> blocked=True, can_jump_ahead=True
        //   Behind (3,2,2): 2-block wall -> blocked=True, can_jump_behind=False
        //   Left   (2,2,3): clear air -> blocked=False
        //   Right  (4,2,3): Backrooms_OfficeDesk multi-cell (4,2,3) & (5,2,3) -> blocked=True!
        //   Above  (3,3,3): clear air -> blocked=False, can_jump=True
        //   Below  (3,1,3): carpet -> blocked=True
        h.SetBlock(3, 2, 4, carpetId);
        h.SetBlock(3, 2, 2, wallId);
        h.SetBlock(3, 3, 2, wallId);
        h.SetBlock(4, 2, 3, deskLeftId,  rotY: 0);
        h.SetBlock(5, 2, 3, deskRightId, rotY: 0);

        // Station B (ceiling headroom test at (8, 2, 3)): block at (8, 3, 3) -> above=True, can_jump=False
        h.SetBlock(8, 3, 3, wallId);

        // Station C (drop/pit test at (10, 2, 3)): carve floor at (10, 1, 3) -> below=False
        h.SetBlock(10, 1, 3, 0);

        // Station D (Flat Floor Paper Clutter Runway at Z=8, X=2..9, Y=2):
        // Place ALL 5 real floor paper/binder micro-voxel props in sequence WITH cooked micro-voxel MeshColliders!
        h.SetBlock(3, 2, 8, singlePaperId,   rotY: 0);
        h.SetBlock(4, 2, 8, twoPapersId,     rotY: 1);
        h.SetBlock(5, 2, 8, scatteredId,     rotY: 2);
        h.SetBlock(6, 2, 8, crumpledId,      rotY: 3);
        h.SetBlock(7, 2, 8, droppedBinderId, rotY: 0);

        h.RebuildChunkCollider(new Vector2Int(0, 0));

        // 1. Test Station A via Python RobotAPI
        var robot = h.SpawnRobot(robotPrefab, new Vector3Int(3, 2, 3), yawDeg: 0f); // facing +Z
        SettleRobots(new[] { robot }, 0.3f);

        string pyStationA = @"
s = robot.surroundings()
robot.report('s_ahead',  str(s.ahead))
robot.report('s_behind', str(s.behind))
robot.report('s_left',   str(s.left))
robot.report('s_right',  str(s.right))
robot.report('s_above',  str(s.above))
robot.report('s_below',  str(s.below))
robot.report('i_ahead',  str(robot.is_blocked_ahead()))
robot.report('i_behind', str(robot.is_blocked_behind()))
robot.report('i_left',   str(robot.is_blocked_left()))
robot.report('i_right',  str(robot.is_blocked_right()))
robot.report('i_above',  str(robot.is_blocked_above()))
robot.report('i_below',  str(robot.is_blocked_below()))
robot.report('cj',       str(robot.can_jump()))
robot.report('cja',      str(robot.can_jump_ahead()))
robot.report('cjb',      str(robot.can_jump_behind()))
# Turn right toward Backrooms_OfficeDesk and confirm move(1) is cleanly blocked (0 steps)
robot.turn_right()
m_desk = robot.move(1)
robot.report('m_desk', str(m_desk))
";
        robot.Runner.SetTimeout(0f);
        robot.Runner.RunScript(pyStationA);
        bool stationADone = PumpUntilScriptsFinish(new[] { robot }, 10f, 10f);

        bool stationAOk =
            stationADone &&
            DeviceBus.GetStatus(robot.DeviceName, "s_ahead")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "s_behind") == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "s_left")   == "False" &&
            DeviceBus.GetStatus(robot.DeviceName, "s_right")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "s_above")  == "False" &&
            DeviceBus.GetStatus(robot.DeviceName, "s_below")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "i_ahead")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "i_behind") == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "i_left")   == "False" &&
            DeviceBus.GetStatus(robot.DeviceName, "i_right")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "i_above")  == "False" &&
            DeviceBus.GetStatus(robot.DeviceName, "i_below")  == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "cj")       == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "cja")      == "True"  &&
            DeviceBus.GetStatus(robot.DeviceName, "cjb")      == "False" &&
            DeviceBus.GetStatus(robot.DeviceName, "m_desk")   == "0";

        bool deskDiagOk = robot.LastDiagnostic.HasFailure &&
                          robot.LastDiagnostic.BlockedBlockId == deskLeftId &&
                          robot.LastDiagnostic.BlockedBlockName.IndexOf("Office Desk", StringComparison.OrdinalIgnoreCase) >= 0;

        // Also check second half of multi-cell desk at (5, 2, 3)
        var deskRightProbe = robot.Sensor.ProbeCell(new Vector3Int(5, 2, 3));
        bool deskRightOk = deskRightProbe.IsBlocked && deskRightProbe.BlockId == deskRightId;

        res.Details.Add($"Station A (walls/step/desk): ok={stationAOk}, deskDiag='{robot.LastDiagnostic.FormatSummary()}', deskRightBlocked={deskRightOk}");

        // 2. Test Station B (ceiling headroom) & Station C (open drop)
        TeleportRobot(robot, new Vector3Int(8, 2, 3), 0f);
        bool ceilingOk = robot.Sensor.IsBlockedAbove() && !robot.Sensor.CanJump() && !robot.Sensor.CanJumpAhead();

        TeleportRobot(robot, new Vector3Int(10, 2, 3), 0f);
        bool pitOk = !robot.Sensor.IsBlockedBelow();

        res.Details.Add($"Station B/C: ceilingBlocked={ceilingOk}, pitBelowFalse={pitOk}");

        // 3. Test Station D (Walk right across all 5 cooked flat floor paper/binder micro-voxel props!)
        TeleportRobot(robot, new Vector3Int(2, 2, 8), 90f); // facing +X down the paper runway
        SettleRobots(new[] { robot }, 0.3f);
        robot.Motor.ResetTelemetryCounters();
        robot.Motor.ClearDiagnostic();

        // Assert every single one of the 5 floor paper props is classified as passable clutter
        byte[] paperIds = { singlePaperId, twoPapersId, scatteredId, crumpledId, droppedBinderId };
        bool allPapersClassifiedPassable = true;
        for (int i = 0; i < paperIds.Length; i++)
        {
            var p = robot.Sensor.ProbeCell(new Vector3Int(3 + i, 2, 8));
            bool okCell = !p.IsBlocked && p.IsPassableClutter && p.BlockId == paperIds[i];
            allPapersClassifiedPassable &= okCell;
            res.Details.Add($"Clutter cell ({3 + i},2,8): #{p.BlockId} '{p.BlockName}' h={p.BlockHeight:F4}m passable={p.IsPassableClutter} blocked={p.IsBlocked}");
        }

        string pyRunway = @"
robot.wait_until_grounded(3.0)
robot.set_speed(4.0)
ahead_clear = not robot.is_blocked_ahead()
steps = robot.move(6)
robot.report('paper_ahead_clear', str(ahead_clear))
robot.report('paper_steps', str(steps))
";
        robot.Runner.RunScript(pyRunway);
        bool runwayDone = PumpUntilScriptsFinish(new[] { robot }, 15f, 10f);
        SettleRobots(new[] { robot }, 0.25f);

        int paperSteps = int.TryParse(DeviceBus.GetStatus(robot.DeviceName, "paper_steps"), out int ps) ? ps : 0;
        Vector3Int runwayFinalCell = robot.CurrentGridCell;
        float runwayDriftXZ = Mathf.Sqrt(
            Mathf.Pow(robot.transform.position.x - (runwayFinalCell.x + 0.5f), 2f) +
            Mathf.Pow(robot.transform.position.z - (runwayFinalCell.z + 0.5f), 2f));

        bool runwayWalkOk = runwayDone &&
                            DeviceBus.GetStatus(robot.DeviceName, "paper_ahead_clear") == "True" &&
                            paperSteps == 6 &&
                            runwayFinalCell == new Vector3Int(8, 2, 8) &&
                            robot.Motor.TotalStallCount == 0 &&
                            runwayDriftXZ <= 0.01f;

        res.Details.Add($"Paper runway walk-over: steps={paperSteps}/6, finalCell={runwayFinalCell}, driftXZ={runwayDriftXZ:F5}m, stalls={robot.Motor.TotalStallCount}, stepOverRecoveries={robot.Motor.TotalStepOverRecoveries}");

        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        res.Passed = stationAOk && deskDiagOk && deskRightOk && ceilingOk && pitOk && allPapersClassifiedPassable && runwayWalkOk;

        res.Metrics["paperRunwaySteps"]    = $"{paperSteps}/6";
        res.Metrics["paperWalkDriftXZ_m"]  = runwayDriftXZ.ToString("F5");
        res.Metrics["stepOverRecoveries"]  = robot.Motor.TotalStepOverRecoveries.ToString();
        res.Metrics["stalls"]              = robot.Motor.TotalStallCount.ToString();

        res.Summary = res.Passed
            ? $"All 6 sensors, jump checks, OfficeDesk multi-cell blocking, and physical walk-over across all 5 flat floor paper props (6/6 steps, {robot.Motor.TotalStepOverRecoveries} step-over recoveries, 0 stalls, drift {runwayDriftXZ:F4}m) passed."
            : $"Failed: stA={stationAOk}, deskDiag={deskDiagOk}, deskR={deskRightOk}, ceil={ceilingOk}, pit={pitOk}, papersPass={allPapersClassifiedPassable}, runway={runwayWalkOk}";
        return res;
    }

    // ── SUITE 4: Stress / Maze Autonomy Test (300+ Steps in Backrooms) ──────

    private static SuiteResult RunSuite4_StressMazeAutonomy(
        GameObject robotPrefab,
        BackroomsGenerator backroomsGen,
        VoxelWorldSettings backroomsSettings,
        VoxelBlockRegistry registry)
    {
        var sw = Stopwatch.StartNew();
        var res = new SuiteResult { Name = "4. Stress / Maze Autonomy Test (300+ Steps Backrooms)" };

        DeviceRegistry.Clear();
        DeviceBus.Clear();

        const int seed = 12345;
        backroomsGen.Prepare();

        // Locate a real Backrooms OfficeCubicles sector so the 3x3 chunk region contains
        // real desks, chairs, cubicle dividers, doorways, walls, AND scattered floor papers!
        Vector2Int baseChunk = FindBackroomsOfficeBaseChunk(backroomsGen, seed, backroomsSettings.chunkWidth);

        using var h = new HarnessContext(backroomsSettings, backroomsGen, seed);

        var coords = new List<Vector2Int>(9);
        int cw = backroomsSettings.chunkWidth;
        for (int dx = 0; dx < 3; dx++)
        for (int dz = 0; dz < 3; dz++)
        {
            var c = new Vector2Int(baseChunk.x + dx, baseChunk.y + dz);
            coords.Add(c);
            var data = new VoxelChunkData(c, cw, backroomsSettings.TotalWorldHeight);
            backroomsGen.Generate(data, backroomsSettings, seed);
            h.WorldManager.InjectTestChunk(data, colliderReady: false);
        }

        // Enclose the 48x48 perimeter with solid walls so the autonomous explorer stays inside the 3x3 region,
        // and scatter extra floor paper props onto open floor cells so the robot traverses plenty of floor clutter!
        int minWx = baseChunk.x * cw;
        int minWz = baseChunk.y * cw;
        int maxWx = minWx + cw * 3 - 1;
        int maxWz = minWz + cw * 3 - 1;
        int floorY = 1;
        int walkY  = 2;

        byte[] floorPapers =
        {
            FindBlockId(registry, "Backrooms_SinglePaperSheet",   84),
            FindBlockId(registry, "Backrooms_TwoLoosePapers",     85),
            FindBlockId(registry, "Backrooms_ScatteredPapers",    83),
            FindBlockId(registry, "Backrooms_CrumpledPapers",     86),
            FindBlockId(registry, "Backrooms_DroppedBinderStack", 87)
        };

        for (int wx = minWx; wx <= maxWx; wx++)
        {
            h.SetBlock(wx, walkY, minWz, 21);
            h.SetBlock(wx, walkY, maxWz, 21);
        }
        for (int wz = minWz; wz <= maxWz; wz++)
        {
            h.SetBlock(minWx, walkY, wz, 21);
            h.SetBlock(maxWx, walkY, wz, 21);
        }

        int seededPaperProps = 0;
        var openSpawnCandidates = new List<Vector3Int>();

        for (int wx = minWx + 1; wx < maxWx; wx++)
        for (int wz = minWz + 1; wz < maxWz; wz++)
        {
            byte fl = h.WorldManager.GetBlockAt(wx, floorY, wz);
            byte cur = h.WorldManager.GetBlockAt(wx, walkY, wz);
            if (fl != 0 && registry.IsSolid(fl) && cur == 0)
            {
                openSpawnCandidates.Add(new Vector3Int(wx, walkY, wz));
                // Deterministically add extra floor papers on ~10% of open cells to stress-test flat clutter traversal
                int hash = ((wx * 73856093) ^ (wz * 19349663) ^ seed) & 0x7FFFFFFF;
                if ((hash % 11) == 0 && openSpawnCandidates.Count > 1)
                {
                    h.SetBlock(wx, walkY, wz, floorPapers[hash % floorPapers.Length], (byte)(hash & 3));
                    seededPaperProps++;
                }
            }
        }

        h.RebuildAllChunkColliders(coords);

        // Pick the open candidate closest to the center of the 3x3 region that has at least 2 open cardinal neighbors
        Vector3Int centerRef = new Vector3Int(minWx + 24, walkY, minWz + 24);
        Vector3Int spawnCell = centerRef;
        float bestDist = float.MaxValue;
        for (int i = 0; i < openSpawnCandidates.Count; i++)
        {
            Vector3Int cand = openSpawnCandidates[i];
            if (h.WorldManager.GetBlockAt(cand.x, cand.y, cand.z) != 0) continue;
            int openNb = 0;
            if (!registry.IsBlockBlockingRobot(h.WorldManager.GetBlockAt(cand.x + 1, walkY, cand.z))) openNb++;
            if (!registry.IsBlockBlockingRobot(h.WorldManager.GetBlockAt(cand.x - 1, walkY, cand.z))) openNb++;
            if (!registry.IsBlockBlockingRobot(h.WorldManager.GetBlockAt(cand.x, walkY, cand.z + 1))) openNb++;
            if (!registry.IsBlockBlockingRobot(h.WorldManager.GetBlockAt(cand.x, walkY, cand.z - 1))) openNb++;
            if (openNb < 2) continue;

            float d = (cand - centerRef).sqrMagnitude;
            if (d < bestDist)
            {
                bestDist = d;
                spawnCell = cand;
            }
        }

        var robot = h.SpawnRobot(robotPrefab, spawnCell, yawDeg: 0f);
        SettleRobots(new[] { robot }, 0.35f);
        robot.Motor.ResetTelemetryCounters();

        // Autonomous explorer script (Tremaux / wall-hugging + pseudo-random tie-break) targeting 320 steps
        string mazeScript = @"
import random
random.seed(42)

robot.wait_until_grounded(3.0)
robot.set_speed(8.0)
robot.set_turn_speed(720.0)

target_steps = 320
steps = 0
turns = 0
guard = 0

while steps < target_steps and guard < 900:
    guard += 1
    s = robot.surroundings()

    # Prefer exploring open right branch occasionally to cover wide rooms & corridors
    if not s.ahead and (s.right or random.random() < 0.72):
        moved = robot.move(1)
        if moved > 0:
            steps += moved
        else:
            robot.turn_left()
            turns += 1
    elif not s.right:
        robot.turn_right()
        turns += 1
        moved = robot.move(1)
        steps += moved
    elif not s.left:
        robot.turn_left()
        turns += 1
        moved = robot.move(1)
        steps += moved
    elif not s.behind:
        robot.turn_right()
        robot.turn_right()
        turns += 2
        moved = robot.move(1)
        steps += moved
    else:
        break

robot.report('stress_steps', str(steps))
robot.report('stress_turns', str(turns))
";

        var visitedCells = new HashSet<Vector3Int> { spawnCell };
        var paperCellsTraversed = new HashSet<Vector3Int>();
        float maxDriftXZ = 0f;
        int stressDriftLogCount = 0;

        robot.Motor.OnGridCellChanged += (fromC, toC) =>
        {
            visitedCells.Add(toC);
            byte id = h.WorldManager.GetBlockAt(toC.x, toC.y, toC.z);
            if (id != 0 && robot.Sensor.IsPassableClutterBlock(id))
                paperCellsTraversed.Add(toC);
        };

        var navSw = Stopwatch.StartNew();
        robot.Runner.SetTimeout(0f);
        robot.Runner.RunScript(mazeScript);

        bool completed = PumpUntilScriptsFinish(
            new[] { robot },
            maxSimSeconds: 180f,
            maxWallSeconds: 45f,
            onTick: () =>
            {
                if (!robot.IsAnimating && robot.Motor.IsGrounded)
                {
                    Vector3 p = robot.transform.position;
                    Vector3Int c = robot.Sensor.OccupiedBlock();
                    float d = Mathf.Sqrt(Mathf.Pow(p.x - (c.x + 0.5f), 2f) + Mathf.Pow(p.z - (c.z + 0.5f), 2f));
                    if (d > 0.01f && stressDriftLogCount < 3)
                    {
                        stressDriftLogCount++;
                        var rb = robot.GetComponent<Rigidbody>();
                        Debug.LogWarning($"[Verifier-Suite4] Idle drift spike d={d:F5}m pos={p:F4} rbPos={(rb != null ? rb.position : Vector3.zero):F4} vel={robot.Motor.CurrentVelocity:F4} cell={c} state={robot.Motor.State} steps={robot.Motor.TotalStepsCompleted}");
                    }
                    if (d > maxDriftXZ) maxDriftXZ = d;
                }
            });
        navSw.Stop();

        int stepsCompleted = int.TryParse(DeviceBus.GetStatus(robot.DeviceName, "stress_steps"), out int sc) ? sc : 0;
        int turnsCompleted = int.TryParse(DeviceBus.GetStatus(robot.DeviceName, "stress_turns"), out int tc) ? tc : 0;
        double avgStepLatencyMs = stepsCompleted > 0 ? navSw.Elapsed.TotalMilliseconds / stepsCompleted : 0.0;

        bool stepsOk   = completed && stepsCompleted >= 300;
        bool driftOk   = maxDriftXZ <= 0.01f;
        bool stallOk   = robot.Motor.TotalStallCount == 0;
        bool coverOk   = visitedCells.Count >= 35;

        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        res.Passed = stepsOk && driftOk && stallOk && coverOk && robot.Runner.Status == ScriptRunner.ScriptStatus.Completed;

        res.Metrics["stepsCompleted"]      = stepsCompleted.ToString();
        res.Metrics["turnsCompleted"]      = turnsCompleted.ToString();
        res.Metrics["uniqueCellsVisited"]  = visitedCells.Count.ToString();
        res.Metrics["paperCellsTraversed"] = paperCellsTraversed.Count.ToString();
        res.Metrics["stepOverRecoveries"]  = robot.Motor.TotalStepOverRecoveries.ToString();
        res.Metrics["chunkSeamsCrossed"]   = robot.Motor.TotalChunkSeamsCrossed.ToString();
        res.Metrics["stallCount"]          = robot.Motor.TotalStallCount.ToString();
        res.Metrics["maxDriftXZ_m"]        = maxDriftXZ.ToString("F5");
        res.Metrics["avgStepLatency_ms"]   = avgStepLatencyMs.ToString("F2");
        res.Metrics["seededPaperProps"]    = seededPaperProps.ToString();

        res.Details.Add($"Backrooms region: chunks [{baseChunk.x}..{baseChunk.x + 2}, {baseChunk.y}..{baseChunk.y + 2}], spawn={spawnCell}, seededPapers={seededPaperProps}");
        res.Details.Add($"Steps={stepsCompleted}, Turns={turnsCompleted}, Coverage={visitedCells.Count} unique cells, PaperCellsCrossed={paperCellsTraversed.Count}");
        res.Details.Add($"Recoveries={robot.Motor.TotalStepOverRecoveries}, Seams={robot.Motor.TotalChunkSeamsCrossed}, Stalls={robot.Motor.TotalStallCount}, MaxDrift={maxDriftXZ:F5}m, AvgLatency={avgStepLatencyMs:F2}ms/step");

        res.Summary = res.Passed
            ? $"300+ step Backrooms office/corridor autonomy passed: {stepsCompleted} steps, {visitedCells.Count} unique cells, {paperCellsTraversed.Count} paper clutter cells crossed, {robot.Motor.TotalStepOverRecoveries} recoveries, {robot.Motor.TotalChunkSeamsCrossed} chunk seams, 0 stalls, maxDrift={maxDriftXZ:F4}m, avg={avgStepLatencyMs:F2}ms/step."
            : $"Failed: done={completed}, status={robot.Runner.Status}, err='{robot.Runner.LastError}', steps={stepsCompleted}, cells={visitedCells.Count}, stalls={robot.Motor.TotalStallCount}, drift={maxDriftXZ:F4}m";
        return res;
    }

    // ── SUITE 5: ScriptRunner Lifecycle, Error Isolation & DeviceBus ─────────

    private static SuiteResult RunSuite5_ScriptRunnerLifecycle(GameObject robotPrefab, VoxelWorldSettings settings)
    {
        var sw = Stopwatch.StartNew();
        var res = new SuiteResult { Name = "5. ScriptRunner Lifecycle, Error Isolation & DeviceBus" };

        DeviceRegistry.Clear();
        DeviceBus.Clear();

        using var h = new HarnessContext(settings);
        h.CreateFlatFloorChunk(Vector2Int.zero, floorBlockId: 20, floorWorldY: 1);
        h.RebuildChunkCollider(Vector2Int.zero);

        var r1 = h.SpawnRobot(robotPrefab, new Vector3Int(4, 2, 4), yawDeg: 0f);
        var r2 = h.SpawnRobot(robotPrefab, new Vector3Int(8, 2, 4), yawDeg: 0f);
        SettleRobots(new[] { r1, r2 }, 0.3f);

        // 5a. Cancel pure-Python tight infinite loop (`while True: pass`)
        r1.Runner.SetTimeout(0f);
        r1.Runner.RunScript("x = 0\nwhile True:\n    x += 1\n");
        WaitWallUntil(() => r1.Runner.IsExecutingUserCode, 10f);
        Thread.Sleep(60);
        var cancelSw = Stopwatch.StartNew();
        r1.Runner.StopScript();
        cancelSw.Stop();
        bool cancelTightLoopOk = !r1.Runner.IsScriptRunning &&
                                 !r1.Runner.IsThreadAlive &&
                                 r1.Runner.Status == ScriptRunner.ScriptStatus.Stopped &&
                                 cancelSw.Elapsed.TotalMilliseconds < 1000.0;
        res.Details.Add($"5a. Stop mid-`while True` tight loop: ok={cancelTightLoopOk}, stopMs={cancelSw.Elapsed.TotalMilliseconds:F1}, threadAlive={r1.Runner.IsThreadAlive}");

        // 5b. Cancel mid-`while True: robot.move(1)` motion loop
        r1.Runner.RunScript("robot.set_speed(2.0)\nwhile True:\n    robot.move(1)\n    robot.turn_right()\n");
        PumpSimulation(new[] { r1 }, 0.25f);
        r1.Runner.StopScript();
        Vector3Int cellAfterStop = r1.CurrentGridCell;
        float driftAfterStop = Mathf.Sqrt(
            Mathf.Pow(r1.transform.position.x - (cellAfterStop.x + 0.5f), 2f) +
            Mathf.Pow(r1.transform.position.z - (cellAfterStop.z + 0.5f), 2f));
        bool cancelMoveLoopOk = !r1.Runner.IsScriptRunning &&
                                !r1.Runner.IsThreadAlive &&
                                !r1.Motor.IsBusy &&
                                driftAfterStop <= 0.01f;
        res.Details.Add($"5b. Stop mid-movement loop: ok={cancelMoveLoopOk}, busy={r1.Motor.IsBusy}, drift={driftAfterStop:F5}m");

        // 5c. Syntax error & runtime exception isolation + recovery
        r1.Runner.RunScript("def broken_syntax(:\n    pass\n");
        PumpUntilScriptsFinish(new[] { r1 }, 5f, 5f);
        bool syntaxCaught = r1.Runner.Status == ScriptRunner.ScriptStatus.Error &&
                            !string.IsNullOrEmpty(r1.Runner.LastError) &&
                            !r1.Runner.IsThreadAlive;

        r1.Runner.RunScript("val = 1 / 0\n");
        PumpUntilScriptsFinish(new[] { r1 }, 5f, 5f);
        bool runtimeCaught = r1.Runner.Status == ScriptRunner.ScriptStatus.Error &&
                             r1.Runner.LastError.IndexOf("ZeroDivision", StringComparison.OrdinalIgnoreCase) >= 0 &&
                             !r1.Runner.IsThreadAlive;

        r1.Runner.RunScript("robot.report('isolation', 'recovered_ok')\n");
        PumpUntilScriptsFinish(new[] { r1 }, 5f, 5f);
        bool recoveredAfterError = r1.Runner.Status == ScriptRunner.ScriptStatus.Completed &&
                                   DeviceBus.GetStatus(r1.DeviceName, "isolation") == "recovered_ok";
        res.Details.Add($"5c. Error isolation: syntaxCaught={syntaxCaught}, runtimeCaught={runtimeCaught}, recovered={recoveredAfterError}");

        // 5d. Bidirectional DeviceBus messaging between 2 live robots (Robot_A <-> Robot_A_2)
        DeviceBus.Clear();
        string rxScript = @"
msg = robot.wait_for_topic('ping', 5.0)
if msg:
    robot.report('rx_from', msg.sender)
    robot.report('rx_data', msg.data)
    robot.send(msg.sender, 'pong', msg.data + '_ack')
";
        string txScript = @"
peers = robot.find_devices('robot')
robot.report('peer_count', str(len(peers)))
robot.send('Robot_A', 'ping', 'hello_bus')
reply = robot.wait_for_topic('pong', 5.0)
if reply:
    robot.report('tx_reply', reply.data)
";
        r1.Runner.RunScript(rxScript);
        r2.Runner.RunScript(txScript);
        bool busDone = PumpUntilScriptsFinish(new[] { r1, r2 }, 8f, 8f);

        bool deviceBusOk = busDone &&
                           r1.Runner.Status == ScriptRunner.ScriptStatus.Completed &&
                           r2.Runner.Status == ScriptRunner.ScriptStatus.Completed &&
                           DeviceBus.GetStatus("Robot_A", "rx_from")    == "Robot_A_2" &&
                           DeviceBus.GetStatus("Robot_A", "rx_data")    == "hello_bus" &&
                           DeviceBus.GetStatus("Robot_A_2", "tx_reply") == "hello_bus_ack" &&
                           DeviceBus.GetStatus("Robot_A_2", "peer_count") == "2";
        res.Details.Add($"5d. DeviceBus 2-robot messaging: ok={deviceBusOk}, rx='{DeviceBus.GetStatus("Robot_A", "rx_data")}', reply='{DeviceBus.GetStatus("Robot_A_2", "tx_reply")}'");

        // 5e. Clean thread shutdown on Play-Mode exit hook AND GameObject Destroy
        r1.Runner.RunScript("robot.wait_for_message(30.0)\n");
        r2.Runner.RunScript("while True:\n    robot.wait_for_message(10.0)\n");
        WaitWallUntil(() => r1.Runner.IsExecutingUserCode && r2.Runner.IsExecutingUserCode, 10f);
        Thread.Sleep(50);

        ScriptRunner.StopAllActiveRunners(); // Exact hook called on ExitingPlayMode
        bool exitHookOk = !r1.Runner.IsThreadAlive && !r2.Runner.IsThreadAlive;

        // Also test OnDisable + DestroyImmediate lifecycle (Play Mode Unity invokes OnDisable/OnDestroy on Destroy).
        // Edit-Mode SendMessage asserts (ShouldRunBehaviour) on non-ExecuteAlways scripts, so invoke OnDisable directly.
        var r2RunnerRef = r2.Runner;
        r2RunnerRef.RunScript("while True:\n    robot.wait_for_message(10.0)\n");
        WaitWallUntil(() => r2RunnerRef.IsExecutingUserCode, 10f);
        Thread.Sleep(40);
        typeof(ScriptRunner)
            .GetMethod("OnDisable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.Invoke(r2RunnerRef, null);
        UnityEngine.Object.DestroyImmediate(r2.gameObject);
        bool destroyShutdownOk = !r2RunnerRef.IsThreadAlive;

        res.Details.Add($"5e. Thread shutdown: playModeExitHook={exitHookOk}, destroyShutdown={destroyShutdownOk}");

        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        res.Passed = cancelTightLoopOk && cancelMoveLoopOk && syntaxCaught && runtimeCaught &&
                     recoveredAfterError && deviceBusOk && exitHookOk && destroyShutdownOk;

        res.Metrics["cancelTightLoop_ms"] = cancelSw.Elapsed.TotalMilliseconds.ToString("F1");
        res.Metrics["deviceBusPassed"]    = deviceBusOk.ToString();
        res.Metrics["threadsClean"]       = (exitHookOk && destroyShutdownOk).ToString();

        res.Summary = res.Passed
            ? $"ScriptRunner lifecycle passed: tight/move loop cancel ({cancelSw.Elapsed.TotalMilliseconds:F0}ms), syntax/runtime error isolation, 2-robot DeviceBus ping-pong, and zero leaked threads on Play Mode exit / Destroy."
            : $"Failed: tightCancel={cancelTightLoopOk}, moveCancel={cancelMoveLoopOk}, syntax={syntaxCaught}, runtime={runtimeCaught}, recover={recoveredAfterError}, bus={deviceBusOk}, exitHook={exitHookOk}, destroy={destroyShutdownOk}";
        return res;
    }

    // ── Simulation & MeshCollider Helpers ────────────────────────────────────

    private static void TeleportRobot(RobotController robot, Vector3Int cell, float yawDeg)
    {
        Vector3 pos = new Vector3(cell.x + 0.5f, cell.y, cell.z + 0.5f);
        Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
        var rb = robot.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = pos;
            rb.rotation = rot;
        }
        robot.transform.SetPositionAndRotation(pos, rot);
        Physics.SyncTransforms();
        robot.Motor.TickFixed(FixedDt);
    }

    private static void SettleRobots(IReadOnlyList<RobotController> robots, float simSeconds)
    {
        PumpSimulation(robots, simSeconds);
    }

    private static void PumpSimulation(IReadOnlyList<RobotController> robots, float simSeconds)
    {
        int ticks = Mathf.Max(1, Mathf.CeilToInt(simSeconds / FixedDt));
        for (int t = 0; t < ticks; t++)
        {
            for (int i = 0; i < robots.Count; i++)
            {
                var r = robots[i];
                if (r == null) continue;
                r.Runner?.TickMainThread(FixedDt);
                r.Motor?.TickFixed(FixedDt);
            }
            Physics.Simulate(FixedDt);
        }
    }

    private static void PumpUntilIdle(IReadOnlyList<RobotController> robots, float maxSimSeconds)
    {
        int maxTicks = Mathf.CeilToInt(maxSimSeconds / FixedDt);
        for (int t = 0; t < maxTicks; t++)
        {
            bool anyBusy = false;
            for (int i = 0; i < robots.Count; i++)
            {
                var r = robots[i];
                if (r == null) continue;
                r.Runner?.TickMainThread(FixedDt);
                r.Motor?.TickFixed(FixedDt);
                if (r.IsAnimating) anyBusy = true;
            }
            Physics.Simulate(FixedDt);
            if (!anyBusy && t > 2) break;
        }
    }

    private static bool PumpUntilScriptsFinish(
        IReadOnlyList<RobotController> robots,
        float maxSimSeconds,
        float maxWallSeconds,
        Action onTick = null)
    {
        var wallSw = Stopwatch.StartNew();
        float simElapsed = 0f;

        // Wait briefly for IronPython engine startup on background thread
        while (simElapsed < maxSimSeconds && wallSw.Elapsed.TotalSeconds < maxWallSeconds)
        {
            bool anyRunning = false;
            bool anyBusy    = false;

            for (int i = 0; i < robots.Count; i++)
            {
                var r = robots[i];
                if (r == null) continue;
                r.Runner?.TickMainThread(FixedDt);
                if (r.Runner != null && (r.Runner.IsScriptRunning || r.Runner.IsThreadAlive))
                    anyRunning = true;
                if (r.IsAnimating)
                    anyBusy = true;
            }

            if (!anyRunning && !anyBusy)
            {
                // Final drain pass
                for (int i = 0; i < robots.Count; i++)
                    robots[i]?.Runner?.TickMainThread(FixedDt);
                return true;
            }

            if (anyBusy)
            {
                for (int i = 0; i < robots.Count; i++)
                    robots[i]?.Motor?.TickFixed(FixedDt);
                Physics.Simulate(FixedDt);
                simElapsed += FixedDt;
                onTick?.Invoke();
            }
            else
            {
                // Give IronPython background thread a brief slice to enqueue its next command
                Thread.Sleep(1);
                // Keep physics ticking periodically while scripts wait on grounding or messages
                for (int i = 0; i < robots.Count; i++)
                    robots[i]?.Motor?.TickFixed(FixedDt);
                Physics.Simulate(FixedDt);
                onTick?.Invoke();
            }
        }

        // Timed out — stop any lingering scripts
        for (int i = 0; i < robots.Count; i++)
            robots[i]?.Runner?.StopScript();
        return false;
    }

    private static void WaitWallUntil(Func<bool> predicate, float maxSeconds)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.Elapsed.TotalSeconds < maxSeconds)
            Thread.Sleep(5);
    }

    private static byte FindBlockId(VoxelBlockRegistry reg, string assetName, byte fallbackId)
    {
        if (reg == null) return fallbackId;
        var list = reg.RegisteredBlocks;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] != null && string.Equals(list[i].name, assetName, StringComparison.OrdinalIgnoreCase))
                return list[i].blockId;
        }
        return fallbackId;
    }

    private static Vector2Int FindBackroomsOfficeBaseChunk(BackroomsGenerator gen, int seed, int chunkWidth)
    {
        for (int sx = 0; sx < 6; sx++)
        for (int sz = 0; sz < 6; sz++)
        {
            int wx = sx * 48 + 24;
            int wz = sz * 48 + 24;
            var info = gen.EvaluateCell(wx, wz, seed, false);
            if (info.zone != null && info.zone.layout is OfficeCubicleLayout)
            {
                return new Vector2Int(wx / chunkWidth - 1, wz / chunkWidth - 1);
            }
        }
        return Vector2Int.zero;
    }

    /// <summary>
    /// Builds an exact watertight MeshCollider for a single chunk matching VoxelSubchunkEngine:
    /// exposed 1x1x1 solid cube faces + rotated MicroVoxelColliderGenerator greedy boxes for custom props.
    /// </summary>
    private static Mesh BuildChunkColliderMesh(VoxelChunkData chunk, VoxelWorldSettings settings, VoxelWorldManager world)
    {
        var verts = new List<Vector3>(2048);
        var tris  = new List<int>(3072);

        VoxelBlockRegistry reg = settings.blockRegistry;
        bool[] solidTbl = reg.SolidTable;
        BlockRenderMeta[] metaTbl = reg.FastMetaTable;
        MicroVoxelWorldBlockCache customCache = reg.CustomBlockCache;

        int w = chunk.Width;
        int h = chunk.Height;
        int ox = chunk.WorldOriginX;
        int oz = chunk.WorldOriginZ;

        bool IsFullSolidNeighbor(int nwx, int nwy, int nwz)
        {
            byte nid = world.GetBlockAt(nwx, nwy, nwz);
            if (nid == 0) return false;
            ref readonly BlockRenderMeta nm = ref metaTbl[nid];
            return nm.Exists && nm.IsSolid && !nm.IsCustomMesh && !nm.IsTransparent;
        }

        for (int lx = 0; lx < w; lx++)
        for (int lz = 0; lz < w; lz++)
        for (int ly = 0; ly < h; ly++)
        {
            byte id = chunk.GetBlock(lx, ly, lz);
            if (id == 0 || !solidTbl[id]) continue;

            int wx = ox + lx;
            int wy = settings.LocalYToWorld(ly);
            int wz = oz + lz;

            ref readonly BlockRenderMeta m = ref metaTbl[id];
            if (m.IsCustomMesh && customCache != null)
            {
                var tpl = customCache.GetTemplate(id);
                if (tpl != null && tpl.ColliderBoxes != null && tpl.ColliderBoxes.Count > 0)
                {
                    byte rotY = tpl.Supports4WayRotation ? chunk.GetBlockRotation(lx, ly, lz) : (byte)0;
                    var rotatedBoxes = new List<Bounds>(tpl.ColliderBoxes.Count);
                    for (int b = 0; b < tpl.ColliderBoxes.Count; b++)
                        rotatedBoxes.Add(MicroVoxelWorldBlockCache.RotateBlockBoundsY(tpl.ColliderBoxes[b], rotY));
                    MicroVoxelColliderGenerator.AppendBoxTriangles(rotatedBoxes, new Vector3(wx, wy, wz), verts, tris);
                }
                continue;
            }

            // Standard 1x1x1 solid cube: emit exposed faces (preserving real chunk-border seams)
            Vector3 p = new Vector3(wx, wy, wz);
            if (!IsFullSolidNeighbor(wx, wy + 1, wz)) EmitQuad(verts, tris, p + new Vector3(0, 1, 0), p + new Vector3(0, 1, 1), p + new Vector3(1, 1, 1), p + new Vector3(1, 1, 0)); // +Y
            if (!IsFullSolidNeighbor(wx, wy - 1, wz)) EmitQuad(verts, tris, p + new Vector3(0, 0, 1), p + new Vector3(0, 0, 0), p + new Vector3(1, 0, 0), p + new Vector3(1, 0, 1)); // -Y
            if (!IsFullSolidNeighbor(wx, wy, wz + 1)) EmitQuad(verts, tris, p + new Vector3(1, 0, 1), p + new Vector3(1, 1, 1), p + new Vector3(0, 1, 1), p + new Vector3(0, 0, 1)); // +Z
            if (!IsFullSolidNeighbor(wx, wy, wz - 1)) EmitQuad(verts, tris, p + new Vector3(0, 0, 0), p + new Vector3(0, 1, 0), p + new Vector3(1, 1, 0), p + new Vector3(1, 0, 0)); // -Z
            if (!IsFullSolidNeighbor(wx - 1, wy, wz)) EmitQuad(verts, tris, p + new Vector3(0, 0, 1), p + new Vector3(0, 1, 1), p + new Vector3(0, 1, 0), p + new Vector3(0, 0, 0)); // -X
            if (!IsFullSolidNeighbor(wx + 1, wy, wz)) EmitQuad(verts, tris, p + new Vector3(1, 0, 0), p + new Vector3(1, 1, 0), p + new Vector3(1, 1, 1), p + new Vector3(1, 0, 1)); // +X
        }

        if (verts.Count == 0) return null;

        var mesh = new Mesh
        {
            name = $"TestChunkColMesh_{chunk.ChunkCoord.x}_{chunk.ChunkCoord.y}",
            indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
        };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void EmitQuad(List<Vector3> verts, List<int> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        int v = verts.Count;
        verts.Add(a); verts.Add(b); verts.Add(c); verts.Add(d);
        tris.Add(v + 0); tris.Add(v + 1); tris.Add(v + 2);
        tris.Add(v + 0); tris.Add(v + 2); tris.Add(v + 3);
    }

    // ── Report Writers (Markdown + JSON) ─────────────────────────────────────

    private static void WriteReports(string markdown, string json)
    {
        if (!Directory.Exists(ReportDir))
            Directory.CreateDirectory(ReportDir);

        File.WriteAllText(MarkdownReportPath, markdown, Encoding.UTF8);
        File.WriteAllText(JsonReportPath, json, Encoding.UTF8);
    }

    private static string BuildMarkdownReport(List<SuiteResult> results, bool allPassed, double totalMs)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("# PyBridge Robot Lifecycle Verification Report");
        sb.AppendLine();
        sb.AppendLine($"- **Timestamp (UTC):** {DateTime.UtcNow:O}");
        sb.AppendLine($"- **Unity Version:** {Application.unityVersion}");
        sb.AppendLine($"- **Mode:** {(Application.isBatchMode ? "Headless (-batchmode)" : (Application.isPlaying ? "Play Mode" : "Editor"))}");
        sb.AppendLine($"- **Overall Result:** **{(allPassed ? "PASS" : "FAIL")}** ({totalMs:F0} ms)");
        sb.AppendLine();
        sb.AppendLine("## Suite Summary");
        sb.AppendLine("| Suite | Status | Duration | Summary |");
        sb.AppendLine("|---|:---:|---:|---|");
        foreach (var r in results)
        {
            sb.AppendLine($"| {r.Name} | {(r.Passed ? "PASS" : "FAIL")} | {r.DurationMs:F0} ms | {r.Summary.Replace("|", "/")} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Detailed Diagnostics");
        foreach (var r in results)
        {
            sb.AppendLine($"### [{(r.Passed ? "PASS" : "FAIL")}] {r.Name}");
            if (r.Metrics.Count > 0)
            {
                sb.Append("- **Metrics:** ");
                bool first = true;
                foreach (var kv in r.Metrics)
                {
                    if (!first) sb.Append(" · ");
                    sb.Append($"`{kv.Key}={kv.Value}`");
                    first = false;
                }
                sb.AppendLine();
            }
            for (int i = 0; i < r.Details.Count; i++)
                sb.AppendLine($"- {r.Details[i]}");
            sb.AppendLine();
        }

        sb.AppendLine(allPassed
            ? "OVERALL RESULT: ALL ROBOT LIFECYCLE VERIFICATION CHECKS PASSED"
            : "OVERALL RESULT: FAILED");
        return sb.ToString();
    }

    private static string BuildJsonReport(List<SuiteResult> results, bool allPassed, double totalMs)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("{");
        sb.AppendLine($"  \"timestampUtc\": \"{DateTime.UtcNow:O}\",");
        sb.AppendLine($"  \"unityVersion\": \"{EscapeJson(Application.unityVersion)}\",");
        sb.AppendLine($"  \"batchMode\": {(Application.isBatchMode ? "true" : "false")},");
        sb.AppendLine($"  \"passed\": {(allPassed ? "true" : "false")},");
        sb.AppendLine($"  \"totalDurationMs\": {totalMs:F2},");
        sb.AppendLine("  \"suites\": [");

        for (int i = 0; i < results.Count; i++)
        {
            var r = results[i];
            sb.AppendLine("    {");
            sb.AppendLine($"      \"name\": \"{EscapeJson(r.Name)}\",");
            sb.AppendLine($"      \"passed\": {(r.Passed ? "true" : "false")},");
            sb.AppendLine($"      \"durationMs\": {r.DurationMs:F2},");
            sb.AppendLine($"      \"summary\": \"{EscapeJson(r.Summary)}\",");
            sb.Append("      \"metrics\": {");
            int mIdx = 0;
            foreach (var kv in r.Metrics)
            {
                if (mIdx++ > 0) sb.Append(", ");
                sb.Append($"\"{EscapeJson(kv.Key)}\": \"{EscapeJson(kv.Value)}\"");
            }
            sb.AppendLine("},");
            sb.Append("      \"details\": [");
            for (int d = 0; d < r.Details.Count; d++)
            {
                if (d > 0) sb.Append(", ");
                sb.Append($"\"{EscapeJson(r.Details[d])}\"");
            }
            sb.AppendLine("]");
            sb.AppendLine(i + 1 < results.Count ? "    }," : "    }");
        }

        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }
}
