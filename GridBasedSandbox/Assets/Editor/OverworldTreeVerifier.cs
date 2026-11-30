using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  OverworldTreeVerifier — Automated Editor verification suite for the upgraded
//  Overworld tree textures, cutout foliage BRG pipeline, tree recipes, and
//  Overworld chunk determinism.
//
//  Menu: GridBasedSandbox > Voxel World > Verify Trees & Cutout Foliage
// ─────────────────────────────────────────────────────────────────────────────

public static class OverworldTreeVerifier
{
    [MenuItem("GridBasedSandbox/Voxel World/Verify Trees & Cutout Foliage")]
    public static void RunFromMenu()
    {
        bool passed = RunAllTests(out string report);
        if (passed) Debug.Log(report);
        else Debug.LogError(report);

        EditorUtility.DisplayDialog(
            passed ? "Overworld Trees & Cutout — PASSED" : "Overworld Trees & Cutout — FAILED",
            passed ? "All texture, atlas, BRG cutout meshing, tree silhouette, and determinism checks passed. See Console for details."
                   : "One or more verification checks failed. See Console for details.",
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
        sb.AppendLine("=== OVERWORLD TREES & CUTOUT FOLIAGE VERIFICATION ===");

        var settings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");
        var generator = AssetDatabase.LoadAssetAtPath<OverworldGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/OverworldGenerator.asset");

        if (settings == null || generator == null || settings.blockRegistry == null)
        {
            sb.AppendLine("FAIL: Could not load Overworld WorldSettings, BlockRegistry, or OverworldGenerator.");
            report = sb.ToString();
            return false;
        }

        settings.blockRegistry.Initialize();

        bool ok = true;
        ok &= TestProceduralTreeTiles(sb);
        ok &= TestAtlasAndBlockWiring(settings, sb);
        ok &= TestBurstCutoutGreedyMesher(settings, sb);
        ok &= TestTreeRecipesAndBounds(sb);
        ok &= TestOverworldDeterminism(generator, settings, sb);

        sb.AppendLine();
        sb.AppendLine(ok ? "OVERALL RESULT: ALL CHECKS PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    private static bool TestProceduralTreeTiles(StringBuilder sb)
    {
        var gens = ProceduralTileCatalog.GetOverworldTreeGenerators();
        bool detOk = true;
        bool haloOk = true;
        bool cutoutRangeOk = true;

        foreach (var g in gens)
        {
            var a = new ProceduralPixelCanvas(16, 16);
            var b = new ProceduralPixelCanvas(16, 16);
            g.Generate(a, 1337);
            g.Generate(b, 1337);

            for (int i = 0; i < a.Rgba.Length; i++)
            {
                if (a.Rgba[i] != b.Rgba[i]) { detOk = false; break; }
            }

            int trans = 0;
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                var px = a.GetPixel(x, y);
                if (px.A == 0)
                {
                    trans++;
                    if ((px.R == 0 && px.G == 0 && px.B == 0) || (px.R == 255 && px.G == 255 && px.B == 255))
                        haloOk = false;
                }
            }

            bool isLeaf = g.Id.Contains("leaves");
            if (isLeaf && (trans < 25 || trans > 75)) cutoutRangeOk = false;
            if (!isLeaf && trans != 0) cutoutRangeOk = false;
        }

        bool pass = gens.Count == 9 && detOk && haloOk && cutoutRangeOk;
        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] Procedural Tree Tiles: Count={gens.Count}/9, Deterministic={detOk}, ZeroHaloRGB={haloOk}, CutoutRatioOK={cutoutRangeOk}");
        return pass;
    }

    private static bool TestAtlasAndBlockWiring(VoxelWorldSettings settings, StringBuilder sb)
    {
        var reg = settings.blockRegistry;
        var logOak    = reg.GetBlock(7);
        var leafOak   = reg.GetBlock(8);
        var logPine   = reg.GetBlock(16);
        var leafPine  = reg.GetBlock(17);
        var logBirch  = reg.GetBlock(18);
        var leafBirch = reg.GetBlock(19);

        bool allPresent = logOak != null && leafOak != null && logPine != null && leafPine != null && logBirch != null && leafBirch != null;
        if (!allPresent)
        {
            sb.AppendLine("[FAIL] Atlas & Block Wiring: Missing one or more log/leaf block definitions in BlockRegistry.");
            return false;
        }

        bool ringsTopBottomOnly =
            VerifyLogFaces(logOak, settings.atlasSize) &&
            VerifyLogFaces(logPine, settings.atlasSize) &&
            VerifyLogFaces(logBirch, settings.atlasSize);

        bool cutoutFlagsOk =
            !logOak.isCutout && !logPine.isCutout && !logBirch.isCutout &&
            leafOak.isCutout && leafPine.isCutout && leafBirch.isCutout &&
            !leafOak.isTransparent && !leafPine.isTransparent && !leafBirch.isTransparent &&
            leafOak.isSolid && leafPine.isSolid && leafBirch.isSolid &&
            leafOak.ResolvedFaceOcclusionMask == 0 &&
            leafPine.ResolvedFaceOcclusionMask == 0 &&
            leafBirch.ResolvedFaceOcclusionMask == 0 &&
            !reg.FullOpaqueCubeTable[8] && !reg.FullOpaqueCubeTable[17] && !reg.FullOpaqueCubeTable[19];

        // Verify unique non-overlapping tile slots across terrain + tree blocks
        var usedSlots = new HashSet<Vector2Int>();
        bool noOverlaps = true;
        Vector2Int[] uniqueTiles =
        {
            reg.GetBlock(1).GetTileForFace(0, settings.atlasSize), // Stone
            reg.GetBlock(2).GetTileForFace(0, settings.atlasSize), // Dirt
            reg.GetBlock(3).GetTileForFace(0, settings.atlasSize), // Grass Top
            reg.GetBlock(3).GetTileForFace(2, settings.atlasSize), // Grass Side
            reg.GetBlock(4).GetTileForFace(0, settings.atlasSize), // Sand
            reg.GetBlock(5).GetTileForFace(0, settings.atlasSize), // Water
            logOak.GetTileForFace(2, settings.atlasSize),
            logOak.GetTileForFace(0, settings.atlasSize),
            leafOak.GetTileForFace(0, settings.atlasSize),
            logPine.GetTileForFace(2, settings.atlasSize),
            logPine.GetTileForFace(0, settings.atlasSize),
            leafPine.GetTileForFace(0, settings.atlasSize),
            logBirch.GetTileForFace(2, settings.atlasSize),
            logBirch.GetTileForFace(0, settings.atlasSize),
            leafBirch.GetTileForFace(0, settings.atlasSize),
        };
        foreach (var t in uniqueTiles)
        {
            if (t == VoxelBlockType.PlaceholderTile || t == new Vector2Int(settings.atlasSize - 1, settings.atlasSize - 1) || !usedSlots.Add(t))
                noOverlaps = false;
        }

        bool pass = settings.atlasSize == 8 && ringsTopBottomOnly && cutoutFlagsOk && noOverlaps;
        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] Atlas & Block Wiring: AtlasSize={settings.atlasSize}, RingsTopBottomOnly={ringsTopBottomOnly}, CutoutFlagsOK={cutoutFlagsOk}, NoOverlaps={noOverlaps}");
        return pass;
    }

    private static bool VerifyLogFaces(VoxelBlockType log, int atlasSize)
    {
        var top   = log.GetTileForFace(0, atlasSize);
        var bot   = log.GetTileForFace(1, atlasSize);
        var front = log.GetTileForFace(2, atlasSize);
        var back  = log.GetTileForFace(3, atlasSize);
        var left  = log.GetTileForFace(4, atlasSize);
        var right = log.GetTileForFace(5, atlasSize);
        return !log.IsPlaceholder && top == bot && front == back && back == left && left == right && top != front;
    }

    private static bool TestBurstCutoutGreedyMesher(VoxelWorldSettings settings, StringBuilder sb)
    {
        var blockMeta = BurstBlockMeta.BakeFromRegistry(settings.blockRegistry, settings.atlasSize, Allocator.TempJob);
        var padded    = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var empty     = new NativeArray<byte>(0, Allocator.TempJob);
        var verts     = new NativeList<VoxelPackedVertex>(256, Allocator.TempJob);
        var solidIdx  = new NativeList<int>(256, Allocator.TempJob);
        var waterIdx  = new NativeList<int>(64, Allocator.TempJob);
        var cutoutIdx = new NativeList<int>(256, Allocator.TempJob);
        var colVerts  = new NativeList<float3>(256, Allocator.TempJob);
        var colIdx    = new NativeList<int>(256, Allocator.TempJob);
        var summary   = new NativeReference<SubchunkMeshSummary>(Allocator.TempJob);

        try
        {
            // Build a 1x1 Grass block at (5, 5, 5) completely surrounded on all 6 faces by Cutout Leaves (id 8):
            // If leaves wrongly occluded terrain, Grass would emit 0 solid faces (X-ray hole!).
            // With proper cutout occlusion, Grass MUST emit all 6 solid faces (36 indices),
            // and the 6 adjacent leaves must emit cutout faces on all air-facing sides while culling the flush inner face against Grass!
            static int PIdx(int px, int py, int pz) => (px * 18 + pz) * 18 + py;
            padded[PIdx(5, 5, 5)] = 3; // Grass
            padded[PIdx(5, 6, 5)] = 8; // Oak Leaves (+Y)
            padded[PIdx(5, 4, 5)] = 8; // Oak Leaves (-Y)
            padded[PIdx(5, 5, 6)] = 8; // Oak Leaves (+Z)
            padded[PIdx(5, 5, 4)] = 8; // Oak Leaves (-Z)
            padded[PIdx(4, 5, 5)] = 8; // Oak Leaves (-X)
            padded[PIdx(6, 5, 5)] = 8; // Oak Leaves (+X)

            var job = new BurstBinaryGreedyMeshJob
            {
                PaddedBlocks     = padded,
                PaddedRotations  = empty,
                BlockMeta        = blockMeta,
                PaddedLightR     = empty,
                PaddedLightG     = empty,
                PaddedLightB     = empty,
                HasRotations     = false,
                HasBlockLight    = false,
                BuildCollider    = true,
                DebugOresOnly    = false,
                WaterHeight      = settings.waterHeight,
                OutVertices      = verts,
                OutSolidIndices  = solidIdx,
                OutWaterIndices  = waterIdx,
                OutCutoutIndices = cutoutIdx,
                OutColVertices   = colVerts,
                OutColIndices    = colIdx,
                OutSummary       = summary
            };

            job.Run();
            var sum = summary.Value;

            // Grass (6 faces * 6 indices = 36) MUST all be emitted despite 6 surrounding cutout leaves!
            // Each of the 6 leaves has 5 exposed faces (the 1 face flush against solid Grass is culled) => 30 quads * 6 = 180 cutout indices!
            // Watertight outer collider hull has 30 exposed outer leaf faces (0 internal Grass<->Leaf walls) => 180 collider indices!
            bool solidIntact    = sum.SolidIndexCount == 36;
            bool cutoutExact    = sum.CutoutIndexCount == 180;
            bool colliderExact  = sum.ColIndexCount == 180;
            bool visOpen        = sum.VisibilityMask15 == 0x7FFF && sum.IsFullyOpaque == 0;
            bool pass           = solidIntact && cutoutExact && colliderExact && visOpen;

            sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] Burst Cutout Greedy Mesher: SolidIdx={sum.SolidIndexCount}/36, CutoutIdx={sum.CutoutIndexCount}/180, ColIdx={sum.ColIndexCount}/180, VisMask=0x{sum.VisibilityMask15:X4}");
            return pass;
        }
        finally
        {
            blockMeta.Dispose();
            padded.Dispose();
            empty.Dispose();
            verts.Dispose();
            solidIdx.Dispose();
            waterIdx.Dispose();
            cutoutIdx.Dispose();
            colVerts.Dispose();
            colIdx.Dispose();
            summary.Dispose();
        }
    }

    private static bool TestTreeRecipesAndBounds(StringBuilder sb)
    {
        string[] recipeGuids = AssetDatabase.FindAssets("t:TreeRecipe");
        int tested = 0;
        int outOfExtent = 0;
        int emptyTrees = 0;

        foreach (string guid in recipeGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var recipe = AssetDatabase.LoadAssetAtPath<TreeRecipe>(path);
            if (recipe == null) continue;

            int maxExt = recipe.MaxExtent;
            byte logId = recipe.logBlock != null ? recipe.logBlock.blockId : (byte)7;
            for (int seed = 100; seed < 120; seed++)
            {
                tested++;
                var data = recipe.GenerateData(seed);
                if (data == null || data.blocks == null || data.blocks.Length < 10)
                {
                    emptyTrees++;
                    continue;
                }

                var logSet = new HashSet<Vector3Int>();
                bool exceeded = false;
                for (int i = 0; i < data.blocks.Length; i++)
                {
                    var o = data.blocks[i].offset;
                    if (Mathf.Abs(o.x) > maxExt || Mathf.Abs(o.z) > maxExt) exceeded = true;
                    if (data.blocks[i].blockId == logId) logSet.Add(o);
                }
                if (exceeded) outOfExtent++;

                // Verify 6-connected log skeleton (no disconnected floating branches/roots)
                var visited = new HashSet<Vector3Int>();
                var q = new Queue<Vector3Int>();
                if (logSet.Contains(Vector3Int.zero)) { visited.Add(Vector3Int.zero); q.Enqueue(Vector3Int.zero); }
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    Vector3Int[] nb =
                    {
                        cur + Vector3Int.right, cur + Vector3Int.left,
                        cur + Vector3Int.up,    cur + Vector3Int.down,
                        cur + Vector3Int.forward, cur + Vector3Int.back
                    };
                    for (int d = 0; d < 6; d++)
                        if (logSet.Contains(nb[d]) && visited.Add(nb[d])) q.Enqueue(nb[d]);
                }
                if (visited.Count != logSet.Count) emptyTrees++;
            }
        }

        bool pass = tested > 0 && outOfExtent == 0 && emptyTrees == 0;
        sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] Tree Recipes & MaxExtent Safety: Tested={tested} variants ({recipeGuids.Length} recipes), OutOfExtent={outOfExtent}, Empty={emptyTrees}");
        return pass;
    }

    private static bool TestOverworldDeterminism(OverworldGenerator gen, VoxelWorldSettings settings, StringBuilder sb)
    {
        bool passed = DeterminismVerifier.RunVerification(gen, settings, 1337, 3, Vector2Int.zero, out string detReport);
        sb.AppendLine($"[{(passed ? "PASS" : "FAIL")}] DeterminismVerifier (3x3 chunks, seed=1337): {(passed ? "100% IDENTICAL" : "MISMATCH")}");
        if (!passed) sb.AppendLine(detReport);
        return passed;
    }
}
