using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Stopwatch = System.Diagnostics.Stopwatch;

// ─────────────────────────────────────────────────────────────────────────────
//  ProjectHealthVerifier — Master unified verification & smoke-test suite for
//  GridBasedSandbox.
//
//  Menu: GridBasedSandbox > Verify All (Master Health Suite)
//  CLI:  Unity.exe -batchmode -nographics -projectPath <proj>
//        -executeMethod ProjectHealthVerifier.RunAllHeadless
//
//  Covers:
//    0. Lockfile Guard (Temp/UnityLockfile) & Zero Console Error Gate
//    1. Broken Reference & Scene/Prefab/SO Integrity Audit
//    2. Automated Gameplay, Dimension, UI & Overworld Robot/Trace Smoke Test
//    3. DeterminismVerifier (Overworld 3x3 chunk determinism)
//    4. OverworldTreeVerifier (trees, cutout foliage & BRG meshing)
//    5. MicroVoxelAuthoringVerifier (Phase 1+2+3 recipes, multi-cell, emission)
//    6. BackroomsPhase3Verifier (atlas, zones, connectivity, landmarks)
//    7. LightingUpgradeVerifier (shaders, contact AO, URP shadows & volume)
//    8. RobotLifecycleVerifier (5-suite full robot lifecycle & stress test)
//
//  Outputs:
//    Logs/ProjectHealth/health_report.md
//    Logs/ProjectHealth/health_report.json
// ─────────────────────────────────────────────────────────────────────────────

public static class ProjectHealthVerifier
{
    public const string ReportDir          = "Logs/ProjectHealth";
    public const string MarkdownReportPath = "Logs/ProjectHealth/health_report.md";
    public const string JsonReportPath     = "Logs/ProjectHealth/health_report.json";

    private sealed class CheckResult
    {
        public string Name;
        public bool   Passed;
        public double DurationMs;
        public string Summary;
        public readonly List<string> Details = new();
    }

    // ── Public Entry Points ──────────────────────────────────────────────────

    [MenuItem("GridBasedSandbox/Verify All (Master Health Suite)", false, 1)]
    public static void RunFromMenu()
    {
        bool ok = RunAll(out string md, out string json);
        WriteReports(md, json);
        if (ok) Debug.Log(md);
        else Debug.LogError(md);

        if (!Application.isBatchMode)
        {
            EditorUtility.DisplayDialog(
                ok ? "Master Project Health — ALL PASSED" : "Master Project Health — FAILED",
                $"Report written to:\n{MarkdownReportPath}\n{JsonReportPath}\n\nSee Console for full summary.",
                "OK");
        }
    }

    public static void RunAllHeadless()
    {
        bool ok = RunAll(out string md, out string json);
        WriteReports(md, json);
        Debug.Log(md);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    /// <summary>
    /// Checks whether <c>Temp/UnityLockfile</c> is actively held by another interactive Unity Editor
    /// instance and returns an actionable message when blocked.
    /// </summary>
    public static bool CheckLockfileGuard(out string diagnostic)
    {
        string lockPath = Path.GetFullPath("Temp/UnityLockfile");
        if (!File.Exists(lockPath))
        {
            diagnostic = "No UnityLockfile present (clear).";
            return true;
        }

        // Current Unity process naturally owns Temp/UnityLockfile while running.
        // Detect if a *second* Unity process is open against this project.
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("Unity");
            int curPid = System.Diagnostics.Process.GetCurrentProcess().Id;
            int otherUnityCount = 0;
            for (int i = 0; i < procs.Length; i++)
            {
                if (procs[i].Id != curPid) otherUnityCount++;
            }

            if (otherUnityCount > 0)
            {
                diagnostic = $"Warning: Temp/UnityLockfile exists and {otherUnityCount} other Unity process(es) are running. Close interactive Unity Editor before running external batchmode commands.";
                return false;
            }

            diagnostic = $"Temp/UnityLockfile owned by current Unity process (PID {curPid}).";
            return true;
        }
        catch (Exception ex)
        {
            diagnostic = $"Lockfile check note: {ex.Message}";
            return true;
        }
    }

    public static bool RunAll(out string markdownReport, out string jsonReport)
    {
        var prevCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var totalSw = Stopwatch.StartNew();
        var results = new List<CheckResult>(10);
        var unexpectedErrors = new List<string>();
        bool insideRobotVerifier = false;

        void LogHook(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;

            // Allow ONLY the two intentional Python syntax/runtime isolation probes inside RobotLifecycleVerifier Suite 5c
            if (insideRobotVerifier && condition != null &&
                condition.Contains("[Python Error]") &&
                (condition.Contains("SyntaxError: invalid syntax") ||
                 condition.Contains("ZeroDivisionError: Attempted to divide by zero")))
            {
                return;
            }

            string firstLine = string.IsNullOrEmpty(condition) ? "(empty error)" : condition.Split('\n')[0];
            unexpectedErrors.Add($"[{type}] {firstLine}");
        }

        Application.logMessageReceived += LogHook;
        bool allPassed = true;

        try
        {
            // 0. Lockfile Guard
            bool lockOk = CheckLockfileGuard(out string lockMsg);
            results.Add(new CheckResult
            {
                Name = "0. Unity Lockfile Guard",
                Passed = lockOk,
                DurationMs = 0.1,
                Summary = lockMsg
            });

            // 1. Broken Reference & Scene/Prefab/SO Integrity Audit
            results.Add(RunCheck("1. Scene, Prefab & Asset Integrity Audit", RunAssetAndSceneIntegrityAudit));

            // 2. Automated Gameplay, Dimension, UI & Overworld Robot/Trace Smoke Test
            results.Add(RunCheck("2. Gameplay, Dimension, UI & Robot Trace Smoke Test", RunGameplayAndUiSmokeTest));

            // 3. DeterminismVerifier (Overworld 3x3)
            results.Add(RunCheck("3. DeterminismVerifier (Overworld 3x3)", (List<string> details, out string summary) =>
            {
                var gen = AssetDatabase.LoadAssetAtPath<OverworldGenerator>("Assets/ScriptableObjects/Voxel World/Generators/OverworldGenerator.asset");
                var set = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>("Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");
                bool ok = DeterminismVerifier.RunVerification(gen, set, 1337, 3, Vector2Int.zero, out string rep);
                details.Add(TrimReportPreview(rep));
                summary = ok ? "Overworld 3x3 sequential vs shuffled hashes 100% identical." : "Overworld determinism mismatch.";
                return ok;
            }));

            // 4. OverworldTreeVerifier
            results.Add(RunCheck("4. OverworldTreeVerifier", (List<string> details, out string summary) =>
            {
                bool ok = OverworldTreeVerifier.RunAllTests(out string rep);
                details.Add(TrimReportPreview(rep));
                summary = ok ? "Procedural tree tiles, 8x8 atlas, BRG cutout meshing & 20-seed recipes passed." : "Overworld tree verification failed.";
                return ok;
            }));

            // 5. MicroVoxelAuthoringVerifier
            results.Add(RunCheck("5. MicroVoxelAuthoringVerifier", (List<string> details, out string summary) =>
            {
                bool ok = MicroVoxelAuthoringVerifier.RunAllTests(out string rep);
                details.Add(TrimReportPreview(rep));
                summary = ok ? "Micro-Voxel Phase 1+2+3 authoring, multi-cell & selective emission passed." : "Micro-Voxel authoring verification failed.";
                return ok;
            }));

            // 6. BackroomsPhase3Verifier
            results.Add(RunCheck("6. BackroomsPhase3Verifier", (List<string> details, out string summary) =>
            {
                bool ok = BackroomsPhase3Verifier.RunAllTests(out string rep);
                details.Add(TrimReportPreview(rep));
                summary = ok ? "Backrooms environment, 8x8 atlas, diversity, 5-seed connectivity & landmarks passed." : "Backrooms Phase 3 verification failed.";
                return ok;
            }));

            // 7. LightingUpgradeVerifier
            results.Add(RunCheck("7. LightingUpgradeVerifier", (List<string> details, out string summary) =>
            {
                bool ok = LightingUpgradeVerifier.RunAllTests(out string rep);
                details.Add(TrimReportPreview(rep));
                summary = ok ? "Shaders, contact AO, trilinear RGB light, URP shadows & Global Volume passed." : "Lighting verification failed.";
                return ok;
            }));

            // 8. RobotLifecycleVerifier
            results.Add(RunCheck("8. RobotLifecycleVerifier", (List<string> details, out string summary) =>
            {
                insideRobotVerifier = true;
                try
                {
                    bool ok = RobotLifecycleVerifier.RunAllSuites(out string mdRep, out string jsonRep);
                    // Persist updated robot verification reports too
                    Directory.CreateDirectory("Logs/PyBridge");
                    File.WriteAllText("Logs/PyBridge/robot_verification_report.md", mdRep, Encoding.UTF8);
                    File.WriteAllText("Logs/PyBridge/robot_verification_report.json", jsonRep, Encoding.UTF8);
                    details.Add(TrimReportPreview(mdRep));
                    summary = ok ? "All 5 PyBridge robot lifecycle, sensor, Backrooms autonomy & ScriptRunner suites passed." : "Robot lifecycle verification failed.";
                    return ok;
                }
                finally
                {
                    insideRobotVerifier = false;
                }
            }));
        }
        finally
        {
            Application.logMessageReceived -= LogHook;
        }

        // 9. Zero Console Error Gate (final gate over the entire run)
        bool zeroErrorsOk = unexpectedErrors.Count == 0;
        var errGate = new CheckResult
        {
            Name = "9. Zero Console Error Gate",
            Passed = zeroErrorsOk,
            DurationMs = 0.1,
            Summary = zeroErrorsOk
                ? "0 unexpected LogType.Error / Exception / Assert messages across all suites."
                : $"Detected {unexpectedErrors.Count} unexpected console error(s)!"
        };
        for (int i = 0; i < Mathf.Min(unexpectedErrors.Count, 12); i++)
            errGate.Details.Add(unexpectedErrors[i]);
        results.Add(errGate);

        for (int i = 0; i < results.Count; i++)
            allPassed &= results[i].Passed;

        totalSw.Stop();
        markdownReport = BuildMarkdown(results, allPassed, totalSw.Elapsed.TotalMilliseconds);
        jsonReport     = BuildJson(results, allPassed, totalSw.Elapsed.TotalMilliseconds);
        CultureInfo.CurrentCulture = prevCulture;
        return allPassed;
    }

    private delegate bool CheckAction(List<string> details, out string summary);

    private static CheckResult RunCheck(string name, CheckAction action)
    {
        var sw = Stopwatch.StartNew();
        var res = new CheckResult { Name = name };
        try
        {
            res.Passed = action(res.Details, out string summary);
            res.Summary = summary ?? (res.Passed ? "Passed." : "Failed.");
        }
        catch (Exception ex)
        {
            res.Passed = false;
            res.Summary = $"Exception: {ex.Message}";
            res.Details.Add(ex.ToString());
        }
        sw.Stop();
        res.DurationMs = sw.Elapsed.TotalMilliseconds;
        return res;
    }

    // ── Check 1: Broken Reference & Scene/Prefab/SO Integrity Audit ──────────

    private static bool RunAssetAndSceneIntegrityAudit(List<string> details, out string summary)
    {
        bool ok = true;
        int totalMissingScripts = 0;
        int totalBrokenRefs = 0;

        string prevScene = SceneManager.GetActiveScene().path;
        try
        {
            // A. Scan Main.unity
            Scene mainScene = EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            if (!mainScene.IsValid())
            {
                details.Add("FAIL: Could not open Assets/Scenes/Main.unity");
                ok = false;
            }
            else
            {
                int sceneMissing = 0, sceneBroken = 0;
                bool hasWorldMgr = false, hasGrid = false, hasRaycaster = false, hasDirLight = false;
                foreach (var root in mainScene.GetRootGameObjects())
                {
                    ScanHierarchyIntegrity(root, "Main.unity", ref sceneMissing, ref sceneBroken, details);
                    if (root.GetComponentInChildren<VoxelWorldManager>(true) != null) hasWorldMgr = true;
                    if (root.GetComponentInChildren<GridSystem>(true) != null) hasGrid = true;
                    if (root.GetComponentInChildren<WorldRaycaster>(true) != null) hasRaycaster = true;
                    foreach (var l in root.GetComponentsInChildren<Light>(true))
                        if (l.type == LightType.Directional) hasDirLight = true;
                }
                totalMissingScripts += sceneMissing;
                totalBrokenRefs += sceneBroken;
                bool mainReqOk = hasWorldMgr && hasGrid && hasRaycaster && hasDirLight;
                ok &= (sceneMissing == 0 && sceneBroken == 0 && mainReqOk);
                details.Add($"Main.unity: missingScripts={sceneMissing}, brokenRefs={sceneBroken}, worldMgr={hasWorldMgr}, grid={hasGrid}, raycaster={hasRaycaster}, sun={hasDirLight}");
            }

            // B. Scan Player.prefab & Robot_A.prefab
            string[] prefabPaths =
            {
                "Assets/Prefabs/Player.prefab",
                "Assets/Prefabs/PythonEntities/Robot_A.prefab",
                "Assets/Resources/UI/UIRoot.prefab"
            };

            foreach (string path in prefabPaths)
            {
                GameObject pf = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (pf == null)
                {
                    details.Add($"FAIL: Missing prefab {path}");
                    ok = false;
                    continue;
                }
                int ms = 0, br = 0;
                ScanHierarchyIntegrity(pf, Path.GetFileName(path), ref ms, ref br, details);
                totalMissingScripts += ms;
                totalBrokenRefs += br;
                ok &= (ms == 0 && br == 0);

                if (path.EndsWith("Robot_A.prefab"))
                {
                    int devCount = 0;
                    foreach (var mb in pf.GetComponentsInChildren<MonoBehaviour>(true))
                        if (mb is IScriptableDevice) devCount++;
                    bool singleDev = devCount == 1 && pf.GetComponent<RobotController>() != null;
                    ok &= singleDev;
                    details.Add($"Robot_A.prefab: missingScripts={ms}, brokenRefs={br}, IScriptableDeviceCount={devCount} (onRoot={pf.GetComponent<RobotController>() != null})");
                }
                else
                {
                    details.Add($"{Path.GetFileName(path)}: missingScripts={ms}, brokenRefs={br}");
                }
            }

            // C. Scan Core ScriptableObjects
            string[] assetPaths =
            {
                "Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset",
                "Assets/Resources/DimensionRegistry.asset",
                "Assets/ScriptableObjects/Voxel World/Biome Definitions/BiomeRegistry.asset",
                "Assets/Resources/DevMenuItemPalette.asset"
            };

            foreach (string path in assetPaths)
            {
                UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (asset == null)
                {
                    details.Add($"FAIL: Missing ScriptableObject {path}");
                    ok = false;
                    continue;
                }

                int br = ScanObjectBrokenRefs(asset, Path.GetFileName(path), details);
                totalBrokenRefs += br;
                ok &= (br == 0);

                if (asset is VoxelBlockRegistry bReg)
                {
                    bReg.Initialize();
                    bool bOk = bReg.GetBlock(0) != null && bReg.GetBlock(3) != null && bReg.GetBlock(20) != null && bReg.GetBlock(70) != null;
                    ok &= bOk;
                    details.Add($"BlockRegistry.asset: blocks={bReg.RegisteredBlocks.Count}, coreIdsOk={bOk}, brokenRefs={br}");
                }
                else if (asset is DimensionRegistry dReg)
                {
                    dReg.Initialize();
                    bool dOk = dReg.GetDimension("overworld") != null && dReg.GetDimension("backrooms_level0") != null;
                    ok &= dOk;
                    details.Add($"DimensionRegistry.asset: overworld+backrooms={dOk}, brokenRefs={br}");
                }
                else if (asset is BiomeRegistry biomeReg)
                {
                    bool bioOk = biomeReg.Biomes != null && biomeReg.Biomes.Count >= 4;
                    ok &= bioOk;
                    details.Add($"BiomeRegistry.asset: biomes={(biomeReg.Biomes != null ? biomeReg.Biomes.Count : 0)}, brokenRefs={br}");
                }
                else if (asset is DevMenuItemPalette pal)
                {
                    bool pOk = pal.items != null && pal.items.Count > 0;
                    ok &= pOk;
                    details.Add($"DevMenuItemPalette.asset: entries={(pal.items != null ? pal.items.Count : 0)}, brokenRefs={br}");
                }
            }
        }
        finally
        {
            if (!Application.isBatchMode && !string.IsNullOrEmpty(prevScene) && File.Exists(prevScene))
            {
                try { EditorSceneManager.OpenScene(prevScene, OpenSceneMode.Single); } catch { }
            }
        }

        summary = ok
            ? $"Main.unity, Player/Robot/UIRoot prefabs, and all 4 registries passed (0 missing scripts, 0 broken refs)."
            : $"Audit failed: missingScripts={totalMissingScripts}, brokenRefs={totalBrokenRefs}.";
        return ok;
    }

    private static void ScanHierarchyIntegrity(GameObject root, string label, ref int missingScripts, ref int brokenRefs, List<string> details)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            int m = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
            if (m > 0)
            {
                missingScripts += m;
                details.Add($"MISSING SCRIPT: {label}/{t.name} ({m})");
            }
        }
        foreach (Component c in root.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            brokenRefs += ScanObjectBrokenRefs(c, $"{label}/{c.gameObject.name}.{c.GetType().Name}", details);
        }
    }

    private static int ScanObjectBrokenRefs(UnityEngine.Object obj, string label, List<string> details)
    {
        int broken = 0;
        var so = new SerializedObject(obj);
        SerializedProperty prop = so.GetIterator();
        while (prop.NextVisible(true))
        {
            if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                prop.objectReferenceValue == null &&
                prop.objectReferenceInstanceIDValue != 0)
            {
                broken++;
                details.Add($"BROKEN REF: {label}.{prop.propertyPath}");
            }
        }
        return broken;
    }

    // ── Check 2: Automated Gameplay, Dimension, UI & Robot Trace Smoke Test ──

    private static bool RunGameplayAndUiSmokeTest(List<string> details, out string summary)
    {
        SimulationMode prevSimMode = Physics.simulationMode;
        bool prevAllowBatchTrace = RobotTraceLogger.AllowInBatchMode;
        bool prevGlobalTrace = RobotTraceLogger.GlobalTraceEnabled;

        GameObject harnessRoot = null;
        GameObject playerGo    = null;
        GameObject robotGo     = null;
        GameObject uiGo        = null;
        Mesh floorMesh         = null;

        try
        {
            if (!Application.isPlaying)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Physics.simulationMode = SimulationMode.Script;
            }

            var owSettings  = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>("Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");
            var owGen       = AssetDatabase.LoadAssetAtPath<OverworldGenerator>("Assets/ScriptableObjects/Voxel World/Generators/OverworldGenerator.asset");
            var dimRegistry = AssetDatabase.LoadAssetAtPath<DimensionRegistry>("Assets/Resources/DimensionRegistry.asset");
            var playerPf    = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player.prefab");
            var robotPf     = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/PythonEntities/Robot_A.prefab");
            var uiRootPf    = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Resources/UI/UIRoot.prefab");

            if (owSettings == null || owGen == null || dimRegistry == null || playerPf == null || robotPf == null || uiRootPf == null)
            {
                summary = "Missing core gameplay/UI prefabs or registries.";
                return false;
            }

            dimRegistry.Initialize();
            owSettings.blockRegistry.Initialize();

            // 1. Set up headless Overworld terrain chunk + MeshCollider + GridSystem
            harnessRoot = new GameObject("HealthSmokeHarness");
            var wm   = harnessRoot.AddComponent<VoxelWorldManager>();
            var grid = harnessRoot.AddComponent<GridSystem>();
            grid.cellSize = 1f; grid.gridOffset = Vector3.zero; grid.snapToCenter = true;

            wm.InitializeHeadlessTestHarness(owSettings, owGen, 2026);
            var chunk = new VoxelChunkData(Vector2Int.zero, owSettings.chunkWidth, owSettings.TotalWorldHeight);
            int lyFloor = owSettings.WorldYToLocal(10);
            for (int lx = 0; lx < 16; lx++)
            for (int lz = 0; lz < 16; lz++)
                chunk.SetBlock(lx, lyFloor, lz, 3); // Overworld Grass
            wm.InjectTestChunk(chunk, colliderReady: true);

            // Flat 16x16 floor collider on Chunk layer (11)
            int chunkLayer = LayerMask.NameToLayer("Chunk");
            if (chunkLayer < 0) chunkLayer = 11;
            var colGo = new GameObject("OverworldSmokeFloor");
            colGo.transform.SetParent(harnessRoot.transform, false);
            colGo.layer = chunkLayer;
            colGo.AddComponent<VoxelTerrainCollider>();
            floorMesh = BuildFlatTopQuadMesh(0f, 16f, 11f);
            var mc = colGo.AddComponent<MeshCollider>();
            mc.sharedMesh = floorMesh;
            Physics.SyncTransforms();

            // 2. Player spawn, grounding, and movement smoke check
            playerGo = UnityEngine.Object.Instantiate(playerPf, new Vector3(2.5f, 11.05f, 2.5f), Quaternion.identity);
            var playerRb = playerGo.GetComponent<Rigidbody>();
            playerRb.useGravity = true;
            playerRb.freezeRotation = true;
            for (int i = 0; i < 20; i++) Physics.Simulate(0.02f);
            bool playerGroundedOk = playerGo.transform.position.y >= 10.90f && playerGo.transform.position.y <= 11.20f;

            // Player horizontal step check
            playerRb.linearVelocity = new Vector3(4.3f, 0f, 0f);
            for (int i = 0; i < 15; i++) Physics.Simulate(0.02f);
            bool playerMoveOk = playerGo.transform.position.x > 3.5f;
            playerRb.linearVelocity = Vector3.zero;
            details.Add($"Player smoke: grounded={playerGroundedOk} (y={playerGo.transform.position.y:F2}), moved={playerMoveOk} (x={playerGo.transform.position.x:F2})");

            // 3. Block placement & removal + GridSystem entity occupancy guard (VoxelBlockPlacer)
            Vector3Int testBlockCell = new Vector3Int(10, 11, 10);
            bool setPlaced = wm.TrySetBlock(testBlockCell.x, testBlockCell.y, testBlockCell.z, 1); // Stone
            bool verifyPlaced = wm.GetBlockAt(testBlockCell.x, testBlockCell.y, testBlockCell.z) == 1;
            bool setRemoved = wm.TrySetBlock(testBlockCell.x, testBlockCell.y, testBlockCell.z, 0);
            bool verifyRemoved = wm.GetBlockAt(testBlockCell.x, testBlockCell.y, testBlockCell.z) == 0;
            bool blockEditOk = setPlaced && verifyPlaced && setRemoved && verifyRemoved;
            details.Add($"VoxelBlockPlacer/World edit smoke: placed={verifyPlaced}, removed={verifyRemoved}");

            // 4. Dimension switch metadata & environment check (overworld <-> backrooms_level0)
            var owProfile = dimRegistry.GetDimension("overworld");
            var brProfile = dimRegistry.GetDimension("backrooms_level0");
            int owSeed = DimensionSeed.Derive(2026, owProfile.dimensionId, owProfile.seedSalt);
            int brSeed = DimensionSeed.Derive(2026, brProfile.dimensionId, brProfile.seedSalt);
            var envCtrl = harnessRoot.AddComponent<DimensionEnvironmentController>();
            envCtrl.ApplyEnvironment(brProfile.environmentProfile, immediate: true);
            bool brSunOff = Mathf.Approximately(Shader.GetGlobalFloat("_VoxelDisableMainLight"), 1f);
            envCtrl.ApplyEnvironment(owProfile.environmentProfile, immediate: true);
            bool owSunOn = Mathf.Approximately(Shader.GetGlobalFloat("_VoxelDisableMainLight"), 0f);
            bool dimSwitchOk = owProfile != null && brProfile != null && owSeed != brSeed && brSunOff && owSunOn;
            details.Add($"Dimension switch smoke: owSeed={owSeed}, brSeed={brSeed}, brSunOff={brSunOff}, owSunOn={owSunOn}");

            // 5. UI Window toggle & GameState input gating check
            uiGo = UnityEngine.Object.Instantiate(uiRootPf);
            var uiMgr  = uiGo.GetComponentInChildren<UIManager>(true);
            var devWin = uiGo.GetComponentInChildren<DevMenuController>(true);
            var ideWin = uiGo.GetComponentInChildren<InGameIDEController>(true);
            bool uiRefsOk = uiMgr != null && devWin != null && ideWin != null;
            GameState.IsDevMenuOpen = false;
            GameState.IsIDEOpen = false;
            GameState.IsQuickMenuOpen = false;
            GameState.LastUICloseFrame = -1;
            GameState.IsDevMenuOpen = true;
            bool uiBlocksInputWhenOpen = GameState.IsAnyUIOpen;
            GameState.IsDevMenuOpen = false;
            GameState.IsIDEOpen = true;
            bool ideBlocksInputWhenOpen = GameState.IsAnyUIOpen;
            GameState.IsIDEOpen = false;
            bool uiRestoresWhenClosed = !GameState.IsAnyUIOpen;
            bool uiSmokeOk = uiRefsOk && uiBlocksInputWhenOpen && ideBlocksInputWhenOpen && uiRestoresWhenClosed;
            details.Add($"UI smoke: refsOk={uiRefsOk}, devBlocks={uiBlocksInputWhenOpen}, ideBlocks={ideBlocksInputWhenOpen}, restores={uiRestoresWhenClosed}");

            // 6. Overworld continuous multi-voxel RobotAPI walk (move(5)) + RobotTraceLogger check!
            DeviceRegistry.Clear();
            DeviceBus.Clear();
            RobotTraceLogger.GlobalTraceEnabled = true;
            RobotTraceLogger.AllowInBatchMode   = true;

            robotGo = UnityEngine.Object.Instantiate(robotPf, new Vector3(3.5f, 11f, 8.5f), Quaternion.Euler(0f, 90f, 0f));
            var rc = robotGo.GetComponent<RobotController>();
            rc.EnsureInitialized();
            rc.Sensor.SetWorld(wm);
            rc.Runner.Verbose = false;
            DeviceRegistry.Register(rc);
            if (!VoxelGridMotor.ActiveMotors.Contains(rc.Motor))
                VoxelGridMotor.ActiveMotors.Add(rc.Motor);

            for (int i = 0; i < 15; i++) { rc.Motor.TickFixed(0.02f); Physics.Simulate(0.02f); }
            rc.Motor.ResetTelemetryCounters();

            // Run continuous 5-voxel Overworld walk through IronPython RobotAPI
            rc.Runner.SetTimeout(0f);
            rc.Runner.RunScript("robot.set_speed(5.0)\nn = robot.move(5)\nrobot.report('ow_moved', str(n))\n");

            int midWalkZeroVelTicks = 0;
            bool seenMoving = false;
            var wallSw = Stopwatch.StartNew();
            for (int t = 0; t < 500 && wallSw.Elapsed.TotalSeconds < 10.0; t++)
            {
                rc.Runner.TickMainThread(0.02f);
                rc.Motor.TickFixed(0.02f);
                Physics.Simulate(0.02f);

                if (rc.Motor.State == VoxelGridMotor.MotorState.Moving)
                {
                    seenMoving = true;
                    float horizSpeed = new Vector2(rc.Motor.CurrentVelocity.x, rc.Motor.CurrentVelocity.z).magnitude;
                    if (horizSpeed < 0.5f && rc.Motor.TotalStepsCompleted < 5)
                        midWalkZeroVelTicks++;
                }

                if (!rc.Runner.IsScriptRunning && !rc.Runner.IsThreadAlive && !rc.IsAnimating)
                    break;
                if (!rc.IsAnimating)
                    System.Threading.Thread.Sleep(1);
            }
            rc.Runner.TickMainThread(0.02f);

            int owMoved = int.TryParse(DeviceBus.GetStatus(rc.DeviceName, "ow_moved"), out int m) ? m : 0;
            Vector3Int finalCell = rc.CurrentGridCell;
            float driftXZ = Mathf.Sqrt(
                Mathf.Pow(rc.transform.position.x - (finalCell.x + 0.5f), 2f) +
                Mathf.Pow(rc.transform.position.z - (finalCell.z + 0.5f), 2f));

            string tracePath = rc.TraceLogger != null ? rc.TraceLogger.CurrentTracePath : string.Empty;
            bool traceExists = !string.IsNullOrEmpty(tracePath) && File.Exists(tracePath);
            string traceContent = traceExists ? File.ReadAllText(tracePath) : string.Empty;
            bool traceValid = traceExists &&
                              traceContent.Contains("World Seed:") &&
                              traceContent.Contains("MoveForward") &&
                              traceContent.Contains("Surroundings");

            bool robotSmokeOk = seenMoving && owMoved == 5 && finalCell == new Vector3Int(8, 11, 8) &&
                                driftXZ <= 0.01f && midWalkZeroVelTicks == 0 && traceValid;
            details.Add($"Overworld Robot smooth walk + Trace: moved={owMoved}/5, cell={finalCell}, drift={driftXZ:F5}m, midWalkStops={midWalkZeroVelTicks}, traceValid={traceValid} ({tracePath})");

            bool allOk = playerGroundedOk && playerMoveOk && blockEditOk && dimSwitchOk && uiSmokeOk && robotSmokeOk;
            summary = allOk
                ? $"Player grounding/move, block place/remove, Overworld<->Backrooms switch, UI gating, continuous Overworld move(5) (0 mid-walk stops, drift {driftXZ:F4}m) & step-by-step trace file verified."
                : $"Smoke failure: player={playerGroundedOk && playerMoveOk}, blockEdit={blockEditOk}, dim={dimSwitchOk}, ui={uiSmokeOk}, robot={robotSmokeOk}.";
            return allOk;
        }
        finally
        {
            ScriptRunner.StopAllActiveRunners();
            RobotTraceLogger.AllowInBatchMode   = prevAllowBatchTrace;
            RobotTraceLogger.GlobalTraceEnabled = prevGlobalTrace;
            GameState.IsDevMenuOpen = false;
            GameState.IsIDEOpen = false;
            GameState.IsQuickMenuOpen = false;
            GameState.LastUICloseFrame = -1;
            DeviceRegistry.Clear();
            DeviceBus.Clear();
            VoxelGridMotor.ActiveMotors.Clear();

            if (robotGo != null)     UnityEngine.Object.DestroyImmediate(robotGo);
            if (playerGo != null)    UnityEngine.Object.DestroyImmediate(playerGo);
            if (uiGo != null)        UnityEngine.Object.DestroyImmediate(uiGo);
            if (harnessRoot != null) UnityEngine.Object.DestroyImmediate(harnessRoot);
            if (floorMesh != null)   UnityEngine.Object.DestroyImmediate(floorMesh);

            if (!Application.isPlaying)
                Physics.simulationMode = prevSimMode;
        }
    }

    private static Mesh BuildFlatTopQuadMesh(float minXZ, float maxXZ, float y)
    {
        var mesh = new Mesh { name = "SmokeFloorQuad" };
        mesh.SetVertices(new[]
        {
            new Vector3(minXZ, y, minXZ),
            new Vector3(minXZ, y, maxXZ),
            new Vector3(maxXZ, y, maxXZ),
            new Vector3(maxXZ, y, minXZ)
        });
        mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static string TrimReportPreview(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "(no output)";
        string[] lines = raw.Replace("\r", "").Split('\n');
        var sb = new StringBuilder();
        int added = 0;
        for (int i = 0; i < lines.Length && added < 8; i++)
        {
            string l = lines[i].Trim();
            if (string.IsNullOrEmpty(l)) continue;
            if (added > 0) sb.Append(" | ");
            sb.Append(l);
            added++;
        }
        return sb.ToString();
    }

    // ── Report Writers ───────────────────────────────────────────────────────

    private static void WriteReports(string md, string json)
    {
        if (!Directory.Exists(ReportDir))
            Directory.CreateDirectory(ReportDir);
        File.WriteAllText(MarkdownReportPath, md, Encoding.UTF8);
        File.WriteAllText(JsonReportPath, json, Encoding.UTF8);
    }

    private static string BuildMarkdown(List<CheckResult> results, bool allPassed, double totalMs)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("# GridBasedSandbox — Master Project Health Report");
        sb.AppendLine();
        sb.AppendLine($"- **Timestamp (UTC):** {DateTime.UtcNow:O}");
        sb.AppendLine($"- **Unity Version:** {Application.unityVersion}");
        sb.AppendLine($"- **Mode:** {(Application.isBatchMode ? "Headless (-batchmode)" : "Editor")}");
        sb.AppendLine($"- **Overall Result:** **{(allPassed ? "PASS" : "FAIL")}** ({totalMs:F0} ms)");
        sb.AppendLine();
        sb.AppendLine("## Suite Matrix");
        sb.AppendLine("| Check | Status | Duration | Summary |");
        sb.AppendLine("|---|:---:|---:|---|");
        foreach (var r in results)
            sb.AppendLine($"| {r.Name} | {(r.Passed ? "PASS" : "FAIL")} | {r.DurationMs:F0} ms | {r.Summary.Replace("|", "/")} |");

        sb.AppendLine();
        sb.AppendLine("## Detailed Notes");
        foreach (var r in results)
        {
            sb.AppendLine($"### [{(r.Passed ? "PASS" : "FAIL")}] {r.Name}");
            foreach (var d in r.Details)
                sb.AppendLine($"- {d}");
            sb.AppendLine();
        }
        sb.AppendLine(allPassed
            ? "OVERALL RESULT: ALL PROJECT HEALTH CHECKS PASSED"
            : "OVERALL RESULT: ONE OR MORE PROJECT HEALTH CHECKS FAILED");
        return sb.ToString();
    }

    private static string BuildJson(List<CheckResult> results, bool allPassed, double totalMs)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("{");
        sb.AppendLine($"  \"timestampUtc\": \"{JsonEsc(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture))}\",");
        sb.AppendLine($"  \"unityVersion\": \"{JsonEsc(Application.unityVersion)}\",");
        sb.AppendLine($"  \"allPassed\": {(allPassed ? "true" : "false")},");
        sb.AppendLine($"  \"totalDurationMs\": {totalMs.ToString("F2", CultureInfo.InvariantCulture)},");
        sb.AppendLine("  \"checks\": [");
        for (int i = 0; i < results.Count; i++)
        {
            var r = results[i];
            sb.AppendLine("    {");
            sb.AppendLine($"      \"name\": \"{JsonEsc(r.Name)}\",");
            sb.AppendLine($"      \"passed\": {(r.Passed ? "true" : "false")},");
            sb.AppendLine($"      \"durationMs\": {r.DurationMs.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"      \"summary\": \"{JsonEsc(r.Summary)}\"");
            sb.Append("    }");
            sb.AppendLine(i + 1 < results.Count ? "," : "");
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string JsonEsc(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }
}
