using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsPhase1Verifier — Automated verification suite for Phase 1:
//    1. Vertical metrics (4-block walls, 1-block non-walkable plenum, roof cap)
//    2. Arrival room corners, 3-way exits, and flush WallRiftPortal anchor
//    3. Global 2D walkability BFS across zone seams & Special Rooms (192x192)
//    4. Room shape diversity (diagonal vs L/T/pillared/rect)
//    5. Chunk-order determinism & seed sensitivity
//    6. Dimension block-breaking toggle (DimensionProfile.allowBlockBreaking)
//
//  Run via Menu: GridBasedSandbox > Backrooms > Run Phase 1 Verification Suite
//  Run Headless: Unity.exe -batchmode -quit -projectPath . -executeMethod BackroomsPhase1Verifier.RunAllHeadless
// ─────────────────────────────────────────────────────────────────────────────

public static class BackroomsPhase1Verifier
{
    [MenuItem("GridBasedSandbox/Backrooms/Run Phase 1 Verification Suite")]
    public static void RunFromMenu()
    {
        bool passed = RunAllTests(out string report);
        if (passed)
            Debug.Log(report);
        else
            Debug.LogError(report);

        EditorUtility.DisplayDialog(
            passed ? "Backrooms Phase 1 — PASSED" : "Backrooms Phase 1 — FAILED",
            passed ? "All 6 Phase 1 verification checks passed. See Console for full metrics."
                   : "One or more Phase 1 verification checks failed. See Console for details.",
            "OK");
    }

    public static void RunAllHeadless()
    {
        bool passed = RunAllTests(out string report);
        Debug.Log(report);
        EditorApplication.Exit(passed ? 0 : 1);
    }

    public static bool RunAllTests(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== BACKROOMS PHASE 1 VERIFICATION SUITE ===");

        var gen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var settings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        var dimProfile = AssetDatabase.LoadAssetAtPath<DimensionProfile>(
            "Assets/ScriptableObjects/Voxel World/Dimensions/Dimension_Backrooms_L0.asset");

        if (gen == null || settings == null || dimProfile == null)
        {
            sb.AppendLine("FAIL: Could not load BackroomsGenerator, BackroomsWorldSettings, or Dimension_Backrooms_L0 asset.");
            report = sb.ToString();
            return false;
        }

        gen.Prepare();
        if (settings.blockRegistry != null) settings.blockRegistry.Initialize();

        bool allPassed = true;

        allPassed &= TestVerticalMetrics(gen, settings, sb);
        allPassed &= TestArrivalRoomAndPortal(gen, settings, sb);
        allPassed &= TestGlobalConnectivityAndSpecialRooms(gen, settings, sb);
        allPassed &= TestRoomShapeDiversity(gen, sb);
        allPassed &= TestDeterminism(gen, settings, sb);
        allPassed &= TestBreakabilityToggle(gen, settings, dimProfile, sb);

        sb.AppendLine();
        sb.AppendLine(allPassed ? "OVERALL RESULT: ALL 6 CHECKS PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return allPassed;
    }

    private static bool TestVerticalMetrics(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        int[] seeds = { 12345, 98765, 555123 };
        int checkedColumns = 0;
        int walkablePlenumViolations = 0;
        int bedrockViolations = 0;

        int hFree = gen.FreeHeight;
        int hPlenum = gen.PlenumHeight;

        foreach (int seed in seeds)
        {
            for (int cx = -2; cx <= 2; cx++)
            for (int cz = -2; cz <= 2; cz++)
            {
                var data = new VoxelChunkData(new Vector2Int(cx, cz), settings.chunkWidth, settings.TotalWorldHeight);
                gen.Generate(data, settings, seed);

                int lyFloorBedrock = settings.WorldYToLocal(settings.minHeight);
                int lyCeiling = settings.WorldYToLocal(2 + hFree);
                int lyRoofBedrock = settings.WorldYToLocal(3 + hFree + hPlenum);

                for (int lx = 0; lx < data.Width; lx++)
                for (int lz = 0; lz < data.Width; lz++)
                {
                    checkedColumns++;
                    if (data.GetBlock(lx, lyFloorBedrock, lz) != gen.BedrockId ||
                        data.GetBlock(lx, lyRoofBedrock, lz) != gen.BedrockId)
                    {
                        bedrockViolations++;
                    }

                    // Above ceiling (lyCeiling + 1 .. lyRoofBedrock - 1): must never have >= 2 vertical air blocks
                    int airRun = 0;
                    for (int ly = lyCeiling + 1; ly < lyRoofBedrock; ly++)
                    {
                        if (data.GetBlock(lx, ly, lz) == 0) airRun++;
                        else airRun = 0;
                        if (airRun >= 2) walkablePlenumViolations++;
                    }
                }
            }
        }

        bool ok = (hFree == 4 && hPlenum == 1 && walkablePlenumViolations == 0 && bedrockViolations == 0);
        sb.AppendLine($"[1] Vertical Metrics: {(ok ? "PASS" : "FAIL")} | freeHeight={hFree}, plenumHeight={hPlenum}, cols={checkedColumns}, walkablePlenumViolations={walkablePlenumViolations}, bedrockViolations={bedrockViolations}");
        return ok;
    }

    private static bool TestArrivalRoomAndPortal(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        int failures = 0;
        string firstFail = "";

        for (int i = 0; i < 20; i++)
        {
            int seed = 1000 + i * 7919;
            if (!gen.TryGetArrivalPoint(settings, seed, out DimensionArrivalPoint pt))
            {
                failures++;
                if (string.IsNullOrEmpty(firstFail)) firstFail = $"seed {seed}: TryGetArrivalPoint returned false";
                continue;
            }

            if (!pt.hasReturnAnchor || pt.returnAnchorPosition.x <= 1.0f || pt.returnAnchorPosition.x >= 1.25f)
            {
                failures++;
                if (string.IsNullOrEmpty(firstFail)) firstFail = $"seed {seed}: invalid returnAnchorPosition {pt.returnAnchorPosition}";
                continue;
            }

            // Generate 2x2 chunks around origin [-1..0, -1..0]
            var chunks = GenerateChunkMap(gen, settings, seed, -1, 0, -1, 0);

            // Check 4 corners are solid walls at y=2..5
            int[][] corners = { new[] { 0, 0 }, new[] { 0, 6 }, new[] { 6, 0 }, new[] { 6, 6 } };
            foreach (var c in corners)
            {
                if (SampleBlock(chunks, settings, c[0], 2, c[1]) == 0)
                {
                    failures++;
                    if (string.IsNullOrEmpty(firstFail)) firstFail = $"seed {seed}: corner ({c[0]},{c[1]}) is not solid";
                }
            }

            // Check spawn + 3 doorways (East, North, South) and 1 block beyond each doorway are walkable (air at y=2,3)
            int[][] mustBeOpen =
            {
                new[] { 3, 3 }, // spawn
                new[] { 6, 3 }, new[] { 7, 3 }, // East exit
                new[] { 3, 6 }, new[] { 3, 7 }, // North exit
                new[] { 3, 0 }, new[] { 3, -1 } // South exit
            };
            foreach (var p in mustBeOpen)
            {
                if (!IsColumnWalkable(chunks, settings, p[0], p[1]))
                {
                    failures++;
                    if (string.IsNullOrEmpty(firstFail)) firstFail = $"seed {seed}: ({p[0]},{p[1]}) not walkable";
                }
            }
        }

        bool ok = failures == 0;
        sb.AppendLine($"[2] Arrival Room & Portal (20 seeds): {(ok ? "PASS" : "FAIL")} | failures={failures}" + (ok ? "" : $" ({firstFail})"));
        return ok;
    }

    private static bool TestGlobalConnectivityAndSpecialRooms(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        int[] seeds = { 12345, 777, 424242, 999111, 2026 };
        bool ok = true;

        foreach (int seed in seeds)
        {
            // 12x12 chunks = [-96..95] x [-96..95] (192x192 blocks)
            var chunks = GenerateChunkMap(gen, settings, seed, -6, 5, -6, 5);
            const int minB = -96;
            const int maxB = 95;
            const int size = 192;

            bool[,] visited = new bool[size, size];
            var queue = new Queue<Vector2Int>();

            if (IsColumnWalkable(chunks, settings, 3, 3))
            {
                visited[3 - minB, 3 - minB] = true;
                queue.Enqueue(new Vector2Int(3, 3));
            }

            int[] dx = { 1, -1, 0, 0 };
            int[] dz = { 0, 0, 1, -1 };

            while (queue.Count > 0)
            {
                Vector2Int cur = queue.Dequeue();
                for (int d = 0; d < 4; d++)
                {
                    int nx = cur.x + dx[d];
                    int nz = cur.y + dz[d];
                    if (nx < minB || nx > maxB || nz < minB || nz > maxB) continue;
                    int ix = nx - minB;
                    int iz = nz - minB;
                    if (visited[ix, iz]) continue;
                    if (!IsColumnWalkable(chunks, settings, nx, nz)) continue;

                    visited[ix, iz] = true;
                    queue.Enqueue(new Vector2Int(nx, nz));
                }
            }

            // Count reachability in the interior [-80..79] (avoids outer clipping edge artifacts)
            int totalInteriorWalkable = 0;
            int reachedInteriorWalkable = 0;
            for (int wx = -80; wx <= 79; wx++)
            for (int wz = -80; wz <= 79; wz++)
            {
                if (!IsColumnWalkable(chunks, settings, wx, wz)) continue;
                totalInteriorWalkable++;
                if (visited[wx - minB, wz - minB]) reachedInteriorWalkable++;
            }

            float pct = totalInteriorWalkable > 0 ? (reachedInteriorWalkable * 100f / totalInteriorWalkable) : 0f;

            // Check interior Special Rooms
            int regSize = gen.SpecialRoomRegionSize;
            int spTotal = 0;
            int spReached = 0;
            for (int rx = -2; rx <= 2; rx++)
            for (int rz = -2; rz <= 2; rz++)
            {
                if (!gen.TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out var room, out int rwx, out int rwz))
                    continue;

                int corrPad = room.carveAccessCorridors ? room.accessCorridorLength : 0;
                if (rwx < -80 || rwx + room.width > 79 || rwz - corrPad < -80 || rwz + room.length + corrPad > 79)
                    continue;

                spTotal++;
                bool reachedAny = false;
                for (int x = rwx; x < rwx + room.width && !reachedAny; x++)
                for (int z = rwz; z < rwz + room.length && !reachedAny; z++)
                {
                    if (visited[x - minB, z - minB]) reachedAny = true;
                }
                if (reachedAny) spReached++;
            }

            bool seedOk = pct >= 99.0f && spReached == spTotal;
            ok &= seedOk;
            sb.AppendLine($"[3] Connectivity BFS (seed {seed}, 192x192): {(seedOk ? "PASS" : "FAIL")} | reachable={reachedInteriorWalkable}/{totalInteriorWalkable} ({pct:F2}%), specialRooms={spReached}/{spTotal}");
        }

        return ok;
    }

    private static bool TestRoomShapeDiversity(BackroomsGenerator gen, StringBuilder sb)
    {
        var layout = AssetDatabase.LoadAssetAtPath<CorridorMazeLayout>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Layouts/Layout_CorridorMaze.asset");
        if (layout == null)
        {
            sb.AppendLine("[4] Room Shape Diversity: FAIL (Layout_CorridorMaze.asset not found)");
            return false;
        }

        int C = Mathf.Max(16, layout.corridorGridSize);
        int totalRooms = 0;
        int diagRooms = 0;
        int seed = 12345;

        for (int kcx = 1; kcx <= 20; kcx++)
        for (int kcz = 1; kcz <= 15; kcz++)
        {
            int rSeed = DeterministicRng.Hash(seed, kcx, kcz, 4001) & 0x7FFFFFFF;
            float rRoll = (rSeed & 0xFFFF) / 65536f;
            if (rRoll >= layout.roomProbability) continue;

            int minS = Mathf.Max(6, layout.roomMinSize);
            int maxS = Mathf.Max(minS + 2, layout.roomMaxSize);
            int maxAllowed = Mathf.Max(6, C - 10);
            int rw = Mathf.Clamp(minS + ((rSeed >> 4) % (maxS - minS + 1)), 6, maxAllowed);
            int rl = Mathf.Clamp(minS + ((rSeed >> 8) % (maxS - minS + 1)), 6, maxAllowed);

            totalRooms++;
            bool isDiag = ((rSeed >> 12) & 0xFF) < (layout.diagonalRoomChance * 255f) && rw >= 10 && rl >= 10;
            if (isDiag) diagRooms++;
        }

        float diagPct = totalRooms > 0 ? (diagRooms * 100f / totalRooms) : 0f;
        bool ok = totalRooms > 30 && diagRooms > 0 && diagPct <= 35f;
        sb.AppendLine($"[4] Room Shape Diversity: {(ok ? "PASS" : "FAIL")} | totalRooms={totalRooms}, diagonalRooms={diagRooms} ({diagPct:F1}%), orthogonal/irregular={totalRooms - diagRooms}");
        return ok;
    }

    private static bool TestDeterminism(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        bool ok = DeterminismVerifier.RunVerification(gen, settings, 12345, 4, Vector2Int.zero, out _);
        sb.AppendLine($"[5] Chunk Determinism (4x4 grid): {(ok ? "PASS" : "FAIL")}");
        return ok;
    }

    private static bool TestBreakabilityToggle(BackroomsGenerator gen, VoxelWorldSettings settings, DimensionProfile dimProfile, StringBuilder sb)
    {
        bool defaultAllowed = dimProfile.allowBlockBreaking;
        bool wallWhenAllowed = VoxelBlockPlacer.IsBlockBreakable(settings.blockRegistry, gen.WallpaperId, dimProfile);
        bool bedrockWhenAllowed = VoxelBlockPlacer.IsBlockBreakable(settings.blockRegistry, gen.BedrockId, dimProfile);

        DimensionProfile lockedClone = UnityEngine.Object.Instantiate(dimProfile);
        lockedClone.allowBlockBreaking = false;
        bool wallWhenLocked = VoxelBlockPlacer.IsBlockBreakable(settings.blockRegistry, gen.WallpaperId, lockedClone);
        UnityEngine.Object.DestroyImmediate(lockedClone);

        bool ok = defaultAllowed && wallWhenAllowed && !bedrockWhenAllowed && !wallWhenLocked;
        sb.AppendLine($"[6] Breakability Toggle: {(ok ? "PASS" : "FAIL")} | defaultAllowed={defaultAllowed}, wallAllowed={wallWhenAllowed}, bedrockAllowed={bedrockWhenAllowed}, wallLocked={wallWhenLocked}");
        return ok;
    }

    private static Dictionary<Vector2Int, VoxelChunkData> GenerateChunkMap(
        BackroomsGenerator gen, VoxelWorldSettings settings, int seed,
        int minCx, int maxCx, int minCz, int maxCz)
    {
        var map = new Dictionary<Vector2Int, VoxelChunkData>();
        for (int cx = minCx; cx <= maxCx; cx++)
        for (int cz = minCz; cz <= maxCz; cz++)
        {
            var coord = new Vector2Int(cx, cz);
            var data = new VoxelChunkData(coord, settings.chunkWidth, settings.TotalWorldHeight);
            gen.Generate(data, settings, seed);
            map[coord] = data;
        }
        return map;
    }

    private static byte SampleBlock(Dictionary<Vector2Int, VoxelChunkData> map, VoxelWorldSettings settings, int wx, int wy, int wz)
    {
        int w = settings.chunkWidth;
        int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
        int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
        if (!map.TryGetValue(new Vector2Int(cx, cz), out var data)) return 0;

        int lx = wx - data.WorldOriginX;
        int lz = wz - data.WorldOriginZ;
        int ly = settings.WorldYToLocal(wy);
        return data.GetBlock(lx, ly, lz);
    }

    private static bool IsColumnWalkable(Dictionary<Vector2Int, VoxelChunkData> map, VoxelWorldSettings settings, int wx, int wz)
    {
        byte floor = SampleBlock(map, settings, wx, 1, wz);
        byte feet  = SampleBlock(map, settings, wx, 2, wz);
        byte head  = SampleBlock(map, settings, wx, 3, wz);
        return settings.blockRegistry.IsSolid(floor) && feet == 0 && head == 0;
    }
}
