using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsPhase3Verifier — Automated verification suite for Phase 2B & 3:
//    1. Phase 2B Environment & Lighting Controls (no sun leak, linear fog auto-fit,
//       camera solid-color match, color temperature tint evaluation)
//    2. 8x8 Backrooms Atlas & 13 Procedural Tiles (ids 20..32, white (3,3)/(7,7),
//       tile seam continuity & Overworld 4x4 preservation)
//    3. World Diversity across 1024x1024 (all 4 Continents, 9 Zones, 4 Layouts)
//    4. 5-Seed 192x192 Global BFS Connectivity (>= 98% reachable, 100% Special Rooms)
//    5. Double-Height Atrium / Pool Basin Vertical Cap Integrity & Chunk Determinism
//
//  Menu: GridBasedSandbox > Backrooms > Run Phase 3 Verification Suite
// ─────────────────────────────────────────────────────────────────────────────

public static class BackroomsPhase3Verifier
{
    [MenuItem("GridBasedSandbox/Backrooms/Run Phase 3 Verification Suite")]
    public static void RunFromMenu()
    {
        bool passed = RunAllTests(out string report);
        if (passed) Debug.Log(report);
        else Debug.LogError(report);

        EditorUtility.DisplayDialog(
            passed ? "Backrooms Phase 3 — PASSED" : "Backrooms Phase 3 — FAILED",
            passed ? "All Phase 2B & Phase 3 checks passed. See Console for full metrics."
                   : "One or more Phase 3 checks failed. See Console for details.",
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
        sb.AppendLine("=== BACKROOMS PHASE 3 VERIFICATION SUITE ===");

        var gen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var settings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        var envBackrooms = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>(
            "Assets/ScriptableObjects/Voxel World/Dimensions/Env_Backrooms_L0.asset");
        var envOverworld = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>(
            "Assets/ScriptableObjects/Voxel World/Dimensions/Env_Overworld.asset");

        if (gen == null || settings == null || envBackrooms == null || envOverworld == null)
        {
            sb.AppendLine("FAIL: Could not load required Backrooms/Environment assets.");
            report = sb.ToString();
            return false;
        }

        gen.Prepare();
        settings.blockRegistry?.Initialize();

        bool ok = true;
        ok &= TestPhase2BEnvironment(envBackrooms, envOverworld, sb);
        ok &= Test8x8AtlasAndBlocks(settings, sb);
        ok &= TestBiomeAndLayoutDiversity(gen, sb);
        ok &= TestConnectivityAndLandmarks(gen, settings, sb);
        ok &= TestAtriumVerticalCapAndDeterminism(gen, settings, sb);

        sb.AppendLine();
        sb.AppendLine(ok ? "OVERALL RESULT: ALL PHASE 3 CHECKS PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool TestPhase2BEnvironment(
        DimensionEnvironmentProfile backEnv,
        DimensionEnvironmentProfile owEnv,
        StringBuilder sb)
    {
        Color warm = DimensionEnvironmentProfile.EvaluateTemperatureTint(0.8f);
        Color cool = DimensionEnvironmentProfile.EvaluateTemperatureTint(-0.8f);
        Color neutral = DimensionEnvironmentProfile.EvaluateTemperatureTint(0f);

        bool envOk =
            !backEnv.enableDirectionalLight &&
            backEnv.matchCameraBackgroundToFog &&
            backEnv.autoFitFogToViewDistance &&
            backEnv.fogMode == FogMode.Linear &&
            backEnv.voxelLightIntensity > 0f &&
            owEnv.enableDirectionalLight &&
            !owEnv.matchCameraBackgroundToFog &&
            warm.r > warm.b &&
            cool.b > cool.r &&
            Mathf.Abs(neutral.r - 1f) < 0.01f;

        sb.AppendLine($"[{(envOk ? "PASS" : "FAIL")}] Phase 2B Env & Temp Controls: " +
                      $"DirLight={backEnv.enableDirectionalLight}, MatchBg={backEnv.matchCameraBackgroundToFog}, " +
                      $"AutoFog={backEnv.autoFitFogToViewDistance}, FogMode={backEnv.fogMode}, " +
                      $"Warm=({warm.r:F2},{warm.b:F2}), Cool=({cool.r:F2},{cool.b:F2})");
        return envOk;
    }

    private static bool Test8x8AtlasAndBlocks(VoxelWorldSettings settings, StringBuilder sb)
    {
        var reg = settings.blockRegistry;
        var gens = ProceduralTileCatalog.GetBackroomsGenerators();
        var layout = ProceduralTileCatalog.GetBackroomsAtlasLayout();

        bool allBlocksValid = reg != null && settings.atlasSize == 8;
        int missingIds = 0;
        int forbiddenSlot = 0;
        for (byte id = 20; id <= 33; id++)
        {
            var bt = reg != null ? reg.GetBlock(id) : null;
            if (bt == null)
            {
                missingIds++;
                continue;
            }
            if (bt.defaultTile == VoxelBlockType.PlaceholderTile)
                forbiddenSlot++;
        }

        var atlas = ProceduralPreviewBuilder.BuildBackrooms8x8Atlas(null, 32, 1337);
        bool white33 = atlas.GetPixel(3 * 32 + 16, 3 * 32 + 16).R == 255;
        bool white77 = atlas.GetPixel(7 * 32 + 16, 7 * 32 + 16).R == 255;

        bool seamOk = true;
        foreach (var g in gens)
        {
            if (!g.IsSeamlessExpected) continue;
            var canvas = new ProceduralPixelCanvas(32, 32);
            g.Generate(canvas, 1337);
            float edgeDiff = 0f;
            for (int k = 0; k < 32; k++)
            {
                edgeDiff += Mathf.Abs(canvas.GetPixel(0, k).Luminance - canvas.GetPixel(31, k).Luminance);
                edgeDiff += Mathf.Abs(canvas.GetPixel(k, 0).Luminance - canvas.GetPixel(k, 31).Luminance);
            }
            edgeDiff /= 64f;
            if (edgeDiff > 0.085f) seamOk = false;
        }

        bool pass = allBlocksValid && missingIds == 0 && forbiddenSlot == 0 &&
                    gens.Count == 14 && layout.Count == 14 && white33 && white77 && seamOk;

        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] 8x8 Atlas & 14 Procedural Blocks: " +
                      $"AtlasSize={settings.atlasSize}, Tiles={gens.Count}, MissingIDs={missingIds}, " +
                      $"ForbiddenSlot={forbiddenSlot}, White33={white33}, White77={white77}, Seamless={seamOk}");
        return pass;
    }

    private static bool TestBiomeAndLayoutDiversity(BackroomsGenerator gen, StringBuilder sb)
    {
        var seenContinents = new HashSet<string>();
        var seenZones = new HashSet<string>();
        var seenLayouts = new HashSet<string>();

        int[] seeds = { 12345, 98765, 555123 };
        foreach (int seed in seeds)
        {
            for (int wx = -640; wx <= 640; wx += 32)
            for (int wz = -640; wz <= 640; wz += 32)
            {
                var cell = gen.EvaluateCell(wx, wz, seed, false);
                if (cell.continent != null) seenContinents.Add(cell.continent.continentName);
                if (cell.zone != null)
                {
                    seenZones.Add(cell.zone.zoneName);
                    if (cell.zone.layout != null)
                        seenLayouts.Add(cell.zone.layout.GetType().Name);
                }
            }
        }

        bool pass = seenContinents.Count == 4 && seenZones.Count == 9 && seenLayouts.Count == 5;
        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] World Diversity: " +
                      $"Continents={seenContinents.Count}/4, Zones={seenZones.Count}/9, Layouts={seenLayouts.Count}/5");
        return pass;
    }

    private static bool TestConnectivityAndLandmarks(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        int[] seeds = { 12345, 22222, 555123, 77777, 98765 };
        int w = settings.chunkWidth;
        const int cMin = -6, cMax = 5; // 12x12 chunks = [-96..95] (192x192 blocks)
        int size = (cMax - cMin + 1) * w;
        int minW = cMin * w;

        int lyWalkFloor = settings.WorldYToLocal(1);
        int lyStand = settings.WorldYToLocal(2);
        int lyHead = settings.WorldYToLocal(3);

        double worstPct = 100.0;
        int spTotal = 0;
        int spReached = 0;
        var seenSpecialRooms = new HashSet<string>();
        int regSize = gen.SpecialRoomRegionSize;

        foreach (int seed in seeds)
        {
            bool[,] walkable = new bool[size, size];

            for (int cx = cMin; cx <= cMax; cx++)
            for (int cz = cMin; cz <= cMax; cz++)
            {
                var chunk = new VoxelChunkData(new Vector2Int(cx, cz), w, settings.TotalWorldHeight);
                gen.Generate(chunk, settings, seed);

                for (int lx = 0; lx < w; lx++)
                for (int lz = 0; lz < w; lz++)
                {
                    int gx = cx * w + lx - minW;
                    int gz = cz * w + lz - minW;
                    byte floorId = chunk.GetBlock(lx, lyWalkFloor, lz);
                    byte b1 = chunk.GetBlock(lx, lyStand, lz);
                    byte b2 = chunk.GetBlock(lx, lyHead, lz);
                    walkable[gx, gz] = (b1 == 0 && b2 == 0 && floorId != 0);
                }
            }

            bool[,] visited = new bool[size, size];
            var queue = new Queue<Vector2Int>();
            int sx = 3 - minW, sz = 3 - minW;
            if (!walkable[sx, sz])
            {
                sb.AppendLine($"FAIL: Arrival (3,3) unwalkable in seed {seed}");
                return false;
            }

            visited[sx, sz] = true;
            queue.Enqueue(new Vector2Int(sx, sz));
            int[] dx = { 1, -1, 0, 0 };
            int[] dz = { 0, 0, 1, -1 };

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                for (int d = 0; d < 4; d++)
                {
                    int nx = cur.x + dx[d];
                    int nz = cur.y + dz[d];
                    if (nx < 0 || nx >= size || nz < 0 || nz >= size) continue;
                    if (!visited[nx, nz] && walkable[nx, nz])
                    {
                        visited[nx, nz] = true;
                        queue.Enqueue(new Vector2Int(nx, nz));
                    }
                }
            }

            // Evaluate interior [-80..79] to avoid outer border clipping artifacts
            int totalWalkable = 0;
            int reached = 0;
            for (int wx = -80; wx <= 79; wx++)
            for (int wz = -80; wz <= 79; wz++)
            {
                int gx = wx - minW, gz = wz - minW;
                if (!walkable[gx, gz]) continue;
                totalWalkable++;
                if (visited[gx, gz]) reached++;
            }

            double pct = totalWalkable > 0 ? (reached * 100.0 / totalWalkable) : 0.0;
            if (pct < worstPct) worstPct = pct;

            for (int rx = -2; rx <= 2; rx++)
            for (int rz = -2; rz <= 2; rz++)
            {
                if (!gen.TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out var room, out int rwx, out int rwz))
                    continue;

                seenSpecialRooms.Add(room.roomName);
                int corrPad = room.carveAccessCorridors ? room.accessCorridorLength : 0;
                if (rwx < -80 || rwx + room.width > 79 || rwz - corrPad < -80 || rwz + room.length + corrPad > 79)
                    continue;

                spTotal++;
                bool reachedAny = false;
                for (int x = rwx; x < rwx + room.width && !reachedAny; x++)
                for (int z = rwz; z < rwz + room.length && !reachedAny; z++)
                {
                    if (visited[x - minW, z - minW]) reachedAny = true;
                }
                if (reachedAny) spReached++;
            }
        }

        // Scan wider regions to ensure all unique landmark archetypes appear & verify theme isolation
        int themeMismatches = 0;
        for (int seed = 100; seed <= 150; seed++)
        {
            for (int rx = -10; rx <= 10; rx++)
            for (int rz = -10; rz <= 10; rz++)
            {
                if (!gen.TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out var r, out int rwx, out int rwz))
                    continue;
                seenSpecialRooms.Add(r.roomName);
                var cz = gen.GetZoneAt(rwx + r.width / 2, rwz + r.length / 2, seed);
                var cTheme = cz != null ? cz.theme : BackroomsZoneTheme.Standard;
                if (r.requiredTheme != cTheme) themeMismatches++;
            }
        }

        double specialPct = spTotal > 0 ? (spReached * 100.0 / spTotal) : 100.0;
        bool pass = worstPct >= 98.0 && spReached == spTotal && seenSpecialRooms.Count == gen.SpecialRooms.Count && themeMismatches == 0;

        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] 5-Seed Connectivity & Landmarks: " +
                      $"WorstReach={worstPct:F2}%, InteriorSpecialRooms={spReached}/{spTotal} ({specialPct:F1}%), " +
                      $"UniqueLandmarksSeen={seenSpecialRooms.Count}/{gen.SpecialRooms.Count}, ThemeMismatches={themeMismatches}");
        return pass;
    }

    private static bool TestAtriumVerticalCapAndDeterminism(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        bool foundAtrium = false;
        int atriumCenterX = 0, atriumCenterZ = 0, atriumSeed = 100, extraH = 0;
        int regSize = gen.SpecialRoomRegionSize;
        for (int seed = 100; seed <= 160 && !foundAtrium; seed++)
        {
            for (int rx = -8; rx <= 8 && !foundAtrium; rx++)
            for (int rz = -8; rz <= 8 && !foundAtrium; rz++)
            {
                if (gen.TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out var room, out int ox, out int oz) && room.extraCeilingHeight > 0)
                {
                    foundAtrium = true;
                    atriumCenterX = ox + room.width / 2;
                    atriumCenterZ = oz + room.length / 2;
                    atriumSeed = seed;
                    extraH = room.extraCeilingHeight;
                }
            }
        }

        bool atriumCapOk = false;
        if (foundAtrium)
        {
            int w = settings.chunkWidth;
            int cx = atriumCenterX >= 0 ? atriumCenterX / w : (atriumCenterX - w + 1) / w;
            int cz = atriumCenterZ >= 0 ? atriumCenterZ / w : (atriumCenterZ - w + 1) / w;
            var chunk = new VoxelChunkData(new Vector2Int(cx, cz), w, settings.TotalWorldHeight);
            gen.Generate(chunk, settings, atriumSeed);

            int lx = atriumCenterX - chunk.WorldOriginX;
            int lz = atriumCenterZ - chunk.WorldOriginZ;

            int topBedrock = -1;
            for (int ly = chunk.Height - 1; ly >= 1; ly--)
            {
                if (chunk.GetBlock(lx, ly, lz) == gen.BedrockId) { topBedrock = ly; break; }
            }

            int expectedRoofY = settings.WorldYToLocal(3 + gen.FreeHeight + gen.PlenumHeight + extraH);
            atriumCapOk = topBedrock == expectedRoofY &&
                          chunk.GetBlock(lx, topBedrock - 1, lz) == 0 &&
                          chunk.GetBlock(lx, topBedrock - 2, lz) != 0;
        }

        // Chunk determinism across diverse coords
        bool detOk = true;
        var coords = new[] { new Vector2Int(0, 0), new Vector2Int(6, 0), new Vector2Int(-4, 5), new Vector2Int(14, -9) };
        var fwd = new Dictionary<Vector2Int, VoxelChunkData>();
        for (int i = 0; i < coords.Length; i++)
        {
            var d = new VoxelChunkData(coords[i], settings.chunkWidth, settings.TotalWorldHeight);
            gen.Generate(d, settings, 555123);
            fwd[coords[i]] = d;
        }
        for (int i = coords.Length - 1; i >= 0; i--)
        {
            var d2 = new VoxelChunkData(coords[i], settings.chunkWidth, settings.TotalWorldHeight);
            gen.Generate(d2, settings, 555123);
            var d1 = fwd[coords[i]];
            for (int x = 0; x < d1.Width; x++)
            for (int y = 0; y < d1.Height; y++)
            for (int z = 0; z < d1.Width; z++)
                if (d1.GetBlock(x, y, z) != d2.GetBlock(x, y, z)) detOk = false;
        }

        bool pass = foundAtrium && atriumCapOk && detOk;
        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] Double-Height Atrium Cap & Determinism: " +
                      $"FoundAtrium={foundAtrium}, Sealed1BlockPlenumCap={atriumCapOk}, Determinism={detOk}");
        return pass;
    }
}
