using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsPhase2Verifier — Automated verification suite for Phase 2:
//    1. MeshBuilder directional shading, vertex AO, emissive blocks & RGB light BFS
//    2. Dark Pockets vs Lit Hallways luminance separation & Red Light tinting
//    3. Cross-chunk light seam continuity
//    4. Overworld zero-regression check
//    5. Procedural texture determinism, contrast, luminance hierarchy & edge continuity
//
//  Menu: GridBasedSandbox > Backrooms > Run Phase 2 Verification Suite
// ─────────────────────────────────────────────────────────────────────────────

public static class BackroomsPhase2Verifier
{
    private class DictSampler : IChunkNeighbourSampler
    {
        private readonly Dictionary<Vector2Int, VoxelChunkData> _chunks;
        private readonly VoxelWorldSettings _settings;
        public DictSampler(Dictionary<Vector2Int, VoxelChunkData> chunks, VoxelWorldSettings settings)
        {
            _chunks = chunks;
            _settings = settings;
        }
        public byte GetBlockAt(int wx, int wy, int wz)
        {
            int w = _settings.chunkWidth;
            int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
            int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
            if (!_chunks.TryGetValue(new Vector2Int(cx, cz), out var d)) return 0;
            return d.GetBlock(wx - d.WorldOriginX, _settings.WorldYToLocal(wy), wz - d.WorldOriginZ);
        }
    }

    [MenuItem("GridBasedSandbox/Backrooms/Run Phase 2 Verification Suite")]
    public static void RunFromMenu()
    {
        bool passed = RunAllTests(out string report);
        if (passed) Debug.Log(report);
        else Debug.LogError(report);

        EditorUtility.DisplayDialog(
            passed ? "Backrooms Phase 2 — PASSED" : "Backrooms Phase 2 — FAILED",
            passed ? "All Phase 2 lighting, AO, Overworld, and procedural texture checks passed."
                   : "One or more Phase 2 checks failed. See Console for details.",
            "OK");
    }

    public static bool RunAllTests(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== BACKROOMS PHASE 2 VERIFICATION SUITE ===");

        var gen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var backSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        var owGen = AssetDatabase.LoadAssetAtPath<OverworldGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/OverworldGenerator.asset");
        var owSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");

        if (gen == null || backSettings == null)
        {
            sb.AppendLine("FAIL: BackroomsGenerator or BackroomsWorldSettings asset not found.");
            report = sb.ToString();
            return false;
        }

        gen.Prepare();
        backSettings.blockRegistry.Initialize();

        bool ok = true;
        ok &= TestBackroomsMeshLightingAndAO(gen, backSettings, sb);
        ok &= TestDarkPocketAndRedLightSeparation(backSettings, sb);
        ok &= TestCrossChunkLightContinuity(gen, backSettings, sb);
        if (owGen != null && owSettings != null)
            ok &= TestOverworldZeroRegression(owGen, owSettings, sb);
        ok &= TestProceduralTextures(sb);

        sb.AppendLine();
        sb.AppendLine(ok ? "OVERALL RESULT: ALL PHASE 2 CHECKS PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool TestBackroomsMeshLightingAndAO(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        var chunks = new Dictionary<Vector2Int, VoxelChunkData>();
        for (int cx = -1; cx <= 1; cx++)
        for (int cz = -1; cz <= 1; cz++)
        {
            var coord = new Vector2Int(cx, cz);
            var d = new VoxelChunkData(coord, settings.chunkWidth, settings.TotalWorldHeight);
            gen.Generate(d, settings, 12345);
            chunks[coord] = d;
        }

        var sampler = new DictSampler(chunks, settings);
        MeshData md = VoxelMeshBuilder.Build(chunks[Vector2Int.zero], settings, sampler);

        int vCount = md.Vertices.Count;
        int lCount = md.LightUVs != null ? md.LightUVs.Count : 0;
        int emissiveVerts = 0;
        float minNonEmissiveShade = 99f, maxNonEmissiveShade = -1f;
        float maxFloorLight = 0f;

        for (int i = 0; i < lCount; i++)
        {
            Vector4 l = md.LightUVs[i];
            if (l.w > 1.5f)
            {
                emissiveVerts++;
            }
            else
            {
                if (l.w < minNonEmissiveShade) minNonEmissiveShade = l.w;
                if (l.w > maxNonEmissiveShade) maxNonEmissiveShade = l.w;
                float lum = (l.x + l.y + l.z) / 3f;
                if (lum > maxFloorLight) maxFloorLight = lum;
            }
        }

        bool ok = vCount > 0 && lCount == vCount && emissiveVerts > 0 &&
                  minNonEmissiveShade >= 0.35f && maxNonEmissiveShade <= 1.001f &&
                  (maxNonEmissiveShade - minNonEmissiveShade) >= 0.15f &&
                  maxFloorLight >= 0.45f;

        sb.AppendLine($"[1] Backrooms Mesh Lighting & AO: {(ok ? "PASS" : "FAIL")} | verts={vCount}, emissiveVerts={emissiveVerts}, shadeRange=[{minNonEmissiveShade:F2}..{maxNonEmissiveShade:F2}], maxBounceLight={maxFloorLight:F2}");
        return ok;
    }

    private static bool TestDarkPocketAndRedLightSeparation(VoxelWorldSettings settings, StringBuilder sb)
    {
        // Synthetic test box: floor at y=1, walls around perimeter, ceiling at y=6
        var chunk = new VoxelChunkData(Vector2Int.zero, 16, settings.TotalWorldHeight);
        for (int x = 0; x < 16; x++)
        for (int z = 0; z < 16; z++)
        {
            chunk.SetBlock(x, 1, z, 20); // Carpet
            chunk.SetBlock(x, 6, z, 22); // Ceiling
        }
        chunk.SetBlock(4, 6, 4, 23); // White fluorescent light at (4, 6, 4)

        MeshData litMd = VoxelMeshBuilder.Build(chunk, settings, null);
        float lumUnderLight = AverageTopFaceLumAt(litMd, 4, 1, 4);

        // Dark pocket (no light block)
        chunk.SetBlock(4, 6, 4, 22);
        MeshData darkMd = VoxelMeshBuilder.Build(chunk, settings, null);
        float lumInDark = AverageTopFaceLumAt(darkMd, 4, 1, 4);

        // Red hazard light
        chunk.SetBlock(4, 6, 4, 26);
        MeshData redMd = VoxelMeshBuilder.Build(chunk, settings, null);
        Vector3 redRgb = AverageTopFaceRgbAt(redMd, 4, 1, 4);

        bool ok = lumUnderLight >= 0.50f && lumInDark < 0.05f &&
                  redRgb.x > redRgb.y * 2.0f && redRgb.x > redRgb.z * 2.0f;

        sb.AppendLine($"[2] Dark Pockets & Red Light: {(ok ? "PASS" : "FAIL")} | litFloorLum={lumUnderLight:F2}, darkPocketLum={lumInDark:F2}, redLightRGB=({redRgb.x:F2},{redRgb.y:F2},{redRgb.z:F2})");
        return ok;
    }

    private static bool TestCrossChunkLightContinuity(BackroomsGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        // Put a single fluorescent light at (15, 6, 8) right on the chunk (0,0)/(1,0) border
        var chunks = new Dictionary<Vector2Int, VoxelChunkData>
        {
            [new Vector2Int(0, 0)] = new VoxelChunkData(new Vector2Int(0, 0), 16, settings.TotalWorldHeight),
            [new Vector2Int(1, 0)] = new VoxelChunkData(new Vector2Int(1, 0), 16, settings.TotalWorldHeight)
        };
        for (int cx = 0; cx <= 1; cx++)
        {
            var c = chunks[new Vector2Int(cx, 0)];
            for (int x = 0; x < 16; x++)
            for (int z = 0; z < 16; z++)
            {
                c.SetBlock(x, 1, z, 20);
                c.SetBlock(x, 6, z, 22);
            }
        }
        chunks[new Vector2Int(0, 0)].SetBlock(15, 6, 8, 23);

        var sampler = new DictSampler(chunks, settings);
        MeshData leftMd  = VoxelMeshBuilder.Build(chunks[new Vector2Int(0, 0)], settings, sampler);
        MeshData rightMd = VoxelMeshBuilder.Build(chunks[new Vector2Int(1, 0)], settings, sampler);

        float lumLeftEdge  = AverageTopFaceLumAt(leftMd, 15, 1, 8);
        float lumRightEdge = AverageTopFaceLumAt(rightMd, 0, 1, 8);

        bool ok = lumLeftEdge >= 0.50f && lumRightEdge >= 0.45f && Mathf.Abs(lumLeftEdge - lumRightEdge) <= 0.12f;
        sb.AppendLine($"[3] Cross-Chunk Light Seam: {(ok ? "PASS" : "FAIL")} | leftEdgeLum={lumLeftEdge:F2}, rightEdgeLum={lumRightEdge:F2}");
        return ok;
    }

    private static bool TestOverworldZeroRegression(OverworldGenerator owGen, VoxelWorldSettings owSettings, StringBuilder sb)
    {
        owGen.Prepare();
        owSettings.blockRegistry.Initialize();
        var data = new VoxelChunkData(Vector2Int.zero, owSettings.chunkWidth, owSettings.TotalWorldHeight);
        owGen.Generate(data, owSettings, 1346);
        MeshData md = VoxelMeshBuilder.Build(data, owSettings, null);

        bool hasLight = false;
        float minShade = 99f, maxShade = -1f;
        for (int i = 0; i < md.LightUVs.Count; i++)
        {
            Vector4 l = md.LightUVs[i];
            if (l.x > 0.001f || l.y > 0.001f || l.z > 0.001f) hasLight = true;
            if (l.w < minShade) minShade = l.w;
            if (l.w > maxShade) maxShade = l.w;
        }
        bool ok = md.Vertices.Count > 0 && md.LightUVs.Count == md.Vertices.Count && !hasLight && minShade >= 0.35f && maxShade <= 1.001f;
        sb.AppendLine($"[4] Overworld Zero-Regression: {(ok ? "PASS" : "FAIL")} | verts={md.Vertices.Count}, shadeRange=[{minShade:F2}..{maxShade:F2}]");
        return ok;
    }

    private static bool TestProceduralTextures(StringBuilder sb)
    {
        var gens = ProceduralTileCatalog.GetBackroomsGenerators();
        var lumMap = new Dictionary<string, float>();
        bool allDet = true, allContrast = true, allSeamless = true;

        foreach (var g in gens)
        {
            var a = new ProceduralPixelCanvas(32, 32);
            var b = new ProceduralPixelCanvas(32, 32);
            g.Generate(a, 1337);
            g.Generate(b, 1337);

            for (int i = 0; i < a.Rgba.Length; i++)
            {
                if (a.Rgba[i] != b.Rgba[i]) { allDet = false; break; }
            }

            float sum = 0f, sumSq = 0f;
            int n = 32 * 32;
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                float lum = a.GetPixel(x, y).Luminance;
                sum += lum;
                sumSq += lum * lum;
            }
            float mean = sum / n;
            float std = Mathf.Sqrt(Mathf.Max(0f, sumSq / n - mean * mean));
            lumMap[g.Id] = mean;
            if (std < 0.01f) allContrast = false;

            if (g.IsSeamlessExpected)
            {
                float edgeDiff = 0f;
                for (int k = 0; k < 32; k++)
                {
                    var lx = a.GetPixel(0, k); var rx = a.GetPixel(31, k);
                    var ty = a.GetPixel(k, 0); var by = a.GetPixel(k, 31);
                    edgeDiff += Mathf.Abs(lx.Luminance - rx.Luminance) + Mathf.Abs(ty.Luminance - by.Luminance);
                }
                edgeDiff /= 64f;
                if (edgeDiff > 0.085f) allSeamless = false;
            }
        }

        bool hierarchyOk =
            lumMap["backrooms_light"] > lumMap["backrooms_ceiling"] &&
            lumMap["backrooms_ceiling"] > lumMap["backrooms_wallpaper"] &&
            lumMap["backrooms_wallpaper"] > lumMap["backrooms_carpet"] &&
            lumMap["backrooms_carpet"] > lumMap["backrooms_dark_wallpaper"] &&
            lumMap["backrooms_carpet"] > lumMap["backrooms_stained_carpet"] &&
            lumMap["backrooms_metal_panel"] > lumMap["backrooms_plenum"];

        bool ok = allDet && allContrast && allSeamless && hierarchyOk;
        sb.AppendLine($"[5] Procedural Textures (9 tiles): {(ok ? "PASS" : "FAIL")} | deterministic={allDet}, contrast={allContrast}, seamless={allSeamless}, lumHierarchy={hierarchyOk}");
        return ok;
    }

    private static float AverageTopFaceLumAt(in MeshData md, int lx, int ly, int lz)
    {
        Vector3 rgb = AverageTopFaceRgbAt(md, lx, ly, lz);
        return (rgb.x + rgb.y + rgb.z) / 3f;
    }

    private static Vector3 AverageTopFaceRgbAt(in MeshData md, int lx, int ly, int lz)
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        for (int i = 0; i < md.Vertices.Count; i++)
        {
            Vector3 v = md.Vertices[i];
            if (Mathf.Abs(v.y - (ly + 1f)) < 0.02f &&
                v.x >= lx - 0.02f && v.x <= lx + 1.02f &&
                v.z >= lz - 0.02f && v.z <= lz + 1.02f)
            {
                Vector4 l = md.LightUVs[i];
                sum += new Vector3(l.x, l.y, l.z);
                count++;
            }
        }
        return count > 0 ? sum / count : Vector3.zero;
    }
}
