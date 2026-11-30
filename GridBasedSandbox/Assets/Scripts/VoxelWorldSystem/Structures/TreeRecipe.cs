using System;
using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  TreeRecipe — Procedural generator for natural, organic voxel trees.
//  Create via: Assets > Create > GridBasedSandbox/Voxel World/Structures/Tree Recipe
//
//  Produces distinct biome-appropriate silhouettes:
//  • Oak / Broadleaf (Ellipsoid): multi-lobe layered spreading crown following
//    upper branch forks, subtle root flares, and organic hanging leaf fringes.
//  • Birch (Ellipsoid tall): slender airy vertical crown with dappled foliage.
//  • Pine / Spruce (LayeredCone): crisp 1-block tapered spire with scalloped,
//    tiered evergreen whorls and drooping bough tips.
//  • Savanna / Acacia (Umbrella): leaning forked trunk with broad feathered
//    flat-top leaf plates.
//  • Tall Fantasy (ClusteredBlobs): tapered buttressed trunk with arching
//    limbs, sculpted multi-tier crowns, and cascading hanging leaf drapes.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "TreeRecipe_New", menuName = "GridBasedSandbox/Voxel World/Structures/Tree Recipe")]
public class TreeRecipe : StructureRecipe
{
    public enum CanopyShape
    {
        [Tooltip("Layered, organic dome canopy that integrates upper branch forks.")]
        Ellipsoid,

        [Tooltip("Sharp-spired tiered conical whorls (pine, spruce, fir).")]
        LayeredCone,

        [Tooltip("Sculpted multi-tiered crowns scattered across sweeping branches.")]
        ClusteredBlobs,

        [Tooltip("Broad, feathered flat-topped umbrella canopy (savanna, acacia).")]
        Umbrella
    }

    [Header("Trunk")]
    [Tooltip("Minimum trunk height in blocks.")]
    [Range(3, 30)] public int trunkMinHeight = 5;

    [Tooltip("Maximum trunk height in blocks.")]
    [Range(3, 30)] public int trunkMaxHeight = 8;

    [Tooltip("Trunk thickness: 1 = 1×1 column, 2 = 2×2 thick, 3 = 3×3 massive.")]
    [Range(1, 3)] public int trunkThickness = 1;

    [Tooltip("Trunk taper: fraction of upper trunk that narrows smoothly toward the top.")]
    [Range(0f, 0.5f)] public float trunkTaper = 0f;

    [Tooltip("Trunk lean amount (horizontal shift per vertical block).")]
    [Range(0f, 0.4f)] public float trunkLean = 0.05f;

    [Header("Branches")]
    [Tooltip("Number of primary branches extending from upper trunk.")]
    [Range(0, 8)] public int branchCount = 3;

    [Tooltip("Upward angle of branches in degrees (0 = horizontal, 90 = vertical).")]
    [Range(15f, 75f)] public float branchAngle = 42f;

    [Tooltip("Length of primary branches in blocks.")]
    [Range(1, 8)] public int branchLength = 2;

    [Tooltip("Recursive branching levels (0 = no sub-branches, 1..2 = sub-twigs).")]
    [Range(0, 2)] public int branchDepth = 0;

    [Header("Root Flare")]
    [Tooltip("Extra log buttresses placed around the trunk base to anchor it into terrain.")]
    [Range(0, 3)] public int rootFlareRadius = 1;

    [Tooltip("Organic density of asymmetrical root buttresses around the trunk base.")]
    [Range(0f, 1f)] public float rootFlareChance = 0.6f;

    [Header("Canopy")]
    [Tooltip("Overall silhouette of the foliage.")]
    public CanopyShape canopyShape = CanopyShape.Ellipsoid;

    [Tooltip("Horizontal leaf radius along X.")]
    [Range(1, 8)] public int canopyRadiusX = 3;

    [Tooltip("Vertical leaf radius along Y.")]
    [Range(1, 8)] public int canopyRadiusY = 3;

    [Tooltip("Horizontal leaf radius along Z.")]
    [Range(1, 8)] public int canopyRadiusZ = 3;

    [Tooltip("Vertical offset of main canopy center relative to trunk top.")]
    [Range(-3, 3)] public int canopyVerticalOffset = 0;

    [Tooltip("Organic radial lobe undulation (0 = smooth geometric, 0.4 = natural irregular).")]
    [Range(0f, 0.85f)] public float canopyIrregularity = 0.35f;

    [Tooltip("Fraction of exterior shell leaf blocks randomly eroded for crisp feathered edges.")]
    [Range(0f, 0.5f)] public float leafDensityErosion = 0.16f;

    [Tooltip("Chance for outer underside canopy leaves to form natural hanging leaf clusters.")]
    [Range(0f, 0.6f)] public float hangingLeafChance = 0.16f;

    [Tooltip("Minimum Y height above trunk base where foliage/hanging leaves may appear.")]
    [Range(1, 6)] public int minCanopyClearanceY = 2;

    [Header("Blocks")]
    [Tooltip("Block type used for wood / trunk / branches.")]
    public VoxelBlockType logBlock;

    [Tooltip("Block type used for leaves / foliage.")]
    public VoxelBlockType leafBlock;

    // ── Max extent calculation (strict upper bound prevents chunk-border slicing) ──

    public override int MaxExtent
    {
        get
        {
            int leanMax = Mathf.CeilToInt(trunkMaxHeight * trunkLean) + 1;
            int subBranchExtra = branchDepth > 0 ? 3 : 0;
            int irregPad = Mathf.CeilToInt(Mathf.Max(canopyRadiusX, canopyRadiusZ) * canopyIrregularity) + 2;
            int maxR = Mathf.Max(canopyRadiusX, canopyRadiusZ) + branchLength + subBranchExtra + leanMax + rootFlareRadius + irregPad;
            int maxH = trunkMaxHeight + canopyRadiusY + Mathf.Abs(canopyVerticalOffset) + 4;
            return Mathf.Max(maxR, maxH);
        }
    }

    // ── Procedural Generation (100% Deterministic, Thread-Safe) ───────────────

    public override StructureData GenerateData(int seed)
    {
        var rng = new DeterministicRng(seed);

        byte logId  = logBlock  != null ? logBlock.blockId  : (byte)7;
        byte leafId = leafBlock != null ? leafBlock.blockId : (byte)8;

        var logs   = new HashSet<Vector3Int>();
        var leaves = new HashSet<Vector3Int>();

        int minH = Mathf.Min(trunkMinHeight, trunkMaxHeight);
        int maxH = Mathf.Max(trunkMinHeight, trunkMaxHeight);
        int height = rng.NextInt(minH, maxH + 1);

        // Organic trunk lean direction & slight per-tree lean magnitude variation
        float leanAngle = rng.NextFloat(0f, Mathf.PI * 2f);
        float leanScale = trunkLean * rng.NextFloat(0.65f, 1.15f);
        float leanCos = Mathf.Cos(leanAngle);
        float leanSin = Mathf.Sin(leanAngle);

        // 1. Organic asymmetrical root flare with downhill slope anchoring (y = -1..-2 uses ReplaceAirOnly!)
        if (rootFlareRadius > 0 && rootFlareChance > 0.01f)
        {
            GenerateRootFlare(logs, trunkThickness, rootFlareRadius, rootFlareChance, ref rng);
        }

        // 2. 6-connected tapered trunk (record exact per-Y coordinates so branches attach cleanly)
        var trunkCoords = new Vector3Int[height];
        var trunkThickAtY = new int[height];
        Vector3Int prevTrunkPos = Vector3Int.zero;
        Vector3Int topCenter = Vector3Int.zero;
        int currentThickness = trunkThickness;
        int taperStartY = trunkTaper > 0.01f
            ? Mathf.Clamp(Mathf.RoundToInt(height * (1f - trunkTaper * 1.4f)), 2, height - 1)
            : height + 1;

        for (int y = 0; y < height; y++)
        {
            // Gentle curved lean (starts straighter at base, curves subtly higher up)
            float tH = height > 1 ? (float)y / (height - 1) : 0f;
            float curveFactor = tH * (0.65f + 0.35f * tH);
            int shiftX = Mathf.RoundToInt(y * leanScale * curveFactor * leanCos);
            int shiftZ = Mathf.RoundToInt(y * leanScale * curveFactor * leanSin);

            if (y >= taperStartY && currentThickness > 1)
            {
                float progress = (float)(y - taperStartY) / Mathf.Max(1, height - taperStartY);
                if (currentThickness == 3 && progress > 0.25f) currentThickness = 2;
                else if (currentThickness == 2 && progress > 0.55f) currentThickness = 1;
            }

            var curPos = new Vector3Int(shiftX, y, shiftZ);

            // Bridge horizontal step to guarantee 6-connected trunk (zero floating diagonal logs!)
            if (y > 0 && (curPos.x != prevTrunkPos.x || curPos.z != prevTrunkPos.z))
            {
                PlaceTrunkSlice(logs, prevTrunkPos.x, y, prevTrunkPos.z, currentThickness);
                if (curPos.x != prevTrunkPos.x && curPos.z != prevTrunkPos.z)
                    PlaceTrunkSlice(logs, curPos.x, y, prevTrunkPos.z, currentThickness);
            }

            PlaceTrunkSlice(logs, shiftX, y, shiftZ, currentThickness);
            trunkCoords[y] = curPos;
            trunkThickAtY[y] = currentThickness;
            prevTrunkPos = curPos;
            if (y == height - 1)
                topCenter = curPos;
        }

        // 3. 6-connected primary & secondary branches
        var branchTips = new List<Vector3Int>();
        var branchPath = new List<Vector3Int>(16);
        if (branchCount > 0 && branchLength > 0)
        {
            float baseAzimuth = rng.NextFloat(0f, Mathf.PI * 2f);
            float angleStep = (Mathf.PI * 2f) / branchCount;
            float branchRad = branchAngle * Mathf.Deg2Rad;
            float branchUp = Mathf.Sin(branchRad);
            float branchHoriz = Mathf.Cos(branchRad);

            int branchStartY = Mathf.Clamp(Mathf.RoundToInt(height * 0.55f), 2, Mathf.Max(2, height - 1));
            int branchEndY = Mathf.Max(branchStartY + 1, height);

            for (int b = 0; b < branchCount; b++)
            {
                float az = baseAzimuth + b * angleStep + rng.NextFloat(-0.32f, 0.32f);
                int attachY = rng.NextInt(branchStartY, branchEndY);
                Vector3Int trunkAtY = trunkCoords[attachY];
                int thick = trunkThickAtY[attachY];

                float cosAz = Mathf.Cos(az);
                float sinAz = Mathf.Sin(az);
                int startX = trunkAtY.x;
                int startZ = trunkAtY.z;
                if (thick == 2)
                {
                    if (cosAz >= 0f) startX += 1;
                    if (sinAz >= 0f) startZ += 1;
                }
                else if (thick == 3)
                {
                    startX += cosAz > 0.35f ? 1 : (cosAz < -0.35f ? -1 : 0);
                    startZ += sinAz > 0.35f ? 1 : (sinAz < -0.35f ? -1 : 0);
                }

                Vector3 startPos = new Vector3(startX, attachY, startZ);
                float pitchJitter = rng.NextFloat(-0.14f, 0.14f);
                Vector3 dir = new Vector3(
                    cosAz * branchHoriz,
                    Mathf.Clamp(branchUp + pitchJitter, 0.15f, 0.92f),
                    sinAz * branchHoriz
                ).normalized;

                int len = Mathf.Max(1, branchLength + rng.NextInt(-1, 2));
                branchPath.Clear();
                Vector3Int tip = RasterizeConnectedBranch(logs, startPos, dir, len, branchPath);
                branchTips.Add(tip);

                // Optional forked sub-twigs rooted directly onto an existing primary branch voxel
                if (branchDepth > 0 && branchPath.Count > 0 && rng.NextBool(0.70f))
                {
                    int subCount = branchDepth >= 2 ? 2 : 1;
                    for (int sc = 0; sc < subCount; sc++)
                    {
                        float sideSign = (subCount == 2) ? (sc == 0 ? -1f : 1f) : (rng.NextBool() ? 1f : -1f);
                        float subAz = az + sideSign * rng.NextFloat(0.45f, 0.85f);
                        Vector3 subDir = new Vector3(
                            Mathf.Cos(subAz) * branchHoriz,
                            Mathf.Clamp(branchUp * 0.65f, 0.10f, 0.75f),
                            Mathf.Sin(subAz) * branchHoriz
                        ).normalized;

                        // Pick an exact existing log voxel along the primary branch (guaranteed 6-connected!)
                        int forkIdx = sc == 0
                            ? Mathf.Clamp((branchPath.Count * 2) / 3, 0, branchPath.Count - 1)
                            : branchPath.Count - 1;
                        Vector3 forkOrigin = (Vector3)branchPath[forkIdx];
                        int subLen = Mathf.Max(1, Mathf.Min(3, len - 1));
                        Vector3Int subTip = RasterizeConnectedBranch(logs, forkOrigin, subDir, subLen, null);
                        branchTips.Add(subTip);
                    }
                }
            }
        }
        else
        {
            branchTips.Add(topCenter);
        }

        // 4. Biome-specific organic canopy generation
        Vector3Int crownCenter = new Vector3Int(
            topCenter.x + (trunkThickness == 2 && currentThickness == 2 ? 0 : 0),
            topCenter.y + canopyVerticalOffset,
            topCenter.z);

        int safeClearanceY = Mathf.Clamp(minCanopyClearanceY, 1, Mathf.Max(1, height - 1));

        switch (canopyShape)
        {
            case CanopyShape.Ellipsoid:
                GenerateOrganicBroadleafCanopy(
                    leaves, crownCenter, branchTips,
                    canopyRadiusX, canopyRadiusY, canopyRadiusZ,
                    canopyIrregularity, leafDensityErosion, hangingLeafChance, safeClearanceY, ref rng);
                break;

            case CanopyShape.LayeredCone:
                GenerateLayeredConiferCanopy(
                    leaves, logs, topCenter, height,
                    canopyRadiusX, canopyRadiusY, canopyRadiusZ,
                    canopyIrregularity, leafDensityErosion, hangingLeafChance, safeClearanceY, ref rng);
                break;

            case CanopyShape.ClusteredBlobs:
                GenerateFantasyClusteredCanopy(
                    leaves, crownCenter, branchTips,
                    canopyRadiusX, canopyRadiusY, canopyRadiusZ,
                    canopyIrregularity, leafDensityErosion, hangingLeafChance, safeClearanceY, ref rng);
                break;

            case CanopyShape.Umbrella:
                GenerateOrganicUmbrellaCanopy(
                    leaves, crownCenter, branchTips,
                    canopyRadiusX, canopyRadiusY, canopyRadiusZ,
                    canopyIrregularity, leafDensityErosion, hangingLeafChance, safeClearanceY, ref rng);
                break;
        }

        // 5. Logs always take priority over leaves, then prune any disconnected orphan 1x1 leaf flecks
        leaves.ExceptWith(logs);
        PruneOrphanLeaves(leaves, logs);

        // 6. Build canonically sorted block array for 100% cross-runtime deterministic output
        var resultList = new List<StructureBlock>(logs.Count + leaves.Count);

        Vector3Int min = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
        Vector3Int max = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);

        foreach (var l in logs)
        {
            resultList.Add(new StructureBlock(l, logId));
            min = Vector3Int.Min(min, l);
            max = Vector3Int.Max(max, l);
        }

        foreach (var lf in leaves)
        {
            resultList.Add(new StructureBlock(lf, leafId));
            min = Vector3Int.Min(min, lf);
            max = Vector3Int.Max(max, lf);
        }

        if (resultList.Count == 0)
        {
            resultList.Add(new StructureBlock(Vector3Int.zero, logId));
            min = Vector3Int.zero;
            max = Vector3Int.zero;
        }
        else
        {
            resultList.Sort(CompareStructureBlock);
        }

        Vector3Int bounds = max - min + Vector3Int.one;
        Vector3Int anchor = Vector3Int.zero;
        return new StructureData(resultList.ToArray(), bounds, anchor, ReplaceMode.ReplaceAirOnly);
    }

    private static int CompareStructureBlock(StructureBlock a, StructureBlock b)
    {
        int c = a.offset.x.CompareTo(b.offset.x);
        if (c != 0) return c;
        c = a.offset.y.CompareTo(b.offset.y);
        if (c != 0) return c;
        return a.offset.z.CompareTo(b.offset.z);
    }

    // ── Trunk, Root & Connected Branch Helpers ───────────────────────────────

    private static void GenerateRootFlare(
        HashSet<Vector3Int> logs, int thickness, int flareRadius, float flareChance, ref DeterministicRng rng)
    {
        // Anchor trunk footprint 1 block downward into sloped terrain (ReplaceAirOnly fills only air gaps!)
        PlaceTrunkSlice(logs, 0, -1, 0, thickness);

        // Determine trunk base extents
        int minT = thickness == 3 ? -1 : 0;
        int maxT = thickness == 2 ? 1 : (thickness == 3 ? 1 : 0);
        float centerX = (minT + maxT) * 0.5f;
        float centerZ = (minT + maxT) * 0.5f;

        // 4 primary root directions + optional diagonals for thick/large flares
        int[] dirX = { 1, -1, 0,  0, 1, -1,  1, -1 };
        int[] dirZ = { 0,  0, 1, -1, 1,  1, -1, -1 };
        int dirCount = (flareRadius >= 2 || thickness >= 2) ? 8 : 4;

        for (int d = 0; d < dirCount; d++)
        {
            bool isDiag = d >= 4;
            float chance = isDiag ? flareChance * 0.50f : flareChance;
            if (rng.NextFloat() > chance) continue;

            int reach = isDiag ? Mathf.Max(1, flareRadius - 1) : rng.NextInt(1, flareRadius + 1);
            int baseX = dirX[d] > 0 ? maxT : (dirX[d] < 0 ? minT : Mathf.RoundToInt(centerX + (rng.NextBool() ? 0 : (maxT - minT))));
            int baseZ = dirZ[d] > 0 ? maxT : (dirZ[d] < 0 ? minT : Mathf.RoundToInt(centerZ + (rng.NextBool() ? 0 : (maxT - minT))));
            baseX = Mathf.Clamp(baseX, minT, maxT);
            baseZ = Mathf.Clamp(baseZ, minT, maxT);

            for (int step = 1; step <= reach; step++)
            {
                int rx = baseX + dirX[d] * step;
                int rz = baseZ + dirZ[d] * step;

                // Bridge diagonal root buttresses so every root voxel stays 6-connected to the trunk
                if (isDiag)
                {
                    int bx = baseX + dirX[d] * step;
                    int bz = baseZ + dirZ[d] * (step - 1);
                    logs.Add(new Vector3Int(bx, 0, bz));
                    logs.Add(new Vector3Int(bx, -1, bz));
                    if (thickness >= 2) logs.Add(new Vector3Int(bx, -2, bz));
                }

                logs.Add(new Vector3Int(rx, 0, rz));
                logs.Add(new Vector3Int(rx, -1, rz)); // Slope anchor (only fills air on downhill slopes)
                if (thickness >= 2)
                    logs.Add(new Vector3Int(rx, -2, rz));

                // Inner flare shoulder climbs 1 block up the trunk for organic taper
                if (step == 1 && !isDiag && (thickness >= 2 || rng.NextBool(0.40f)))
                    logs.Add(new Vector3Int(rx, 1, rz));
            }
        }
    }

    private static void PlaceTrunkSlice(HashSet<Vector3Int> logs, int x, int y, int z, int thickness)
    {
        switch (thickness)
        {
            case 1:
                logs.Add(new Vector3Int(x, y, z));
                break;
            case 2:
                logs.Add(new Vector3Int(x,     y, z));
                logs.Add(new Vector3Int(x + 1, y, z));
                logs.Add(new Vector3Int(x,     y, z + 1));
                logs.Add(new Vector3Int(x + 1, y, z + 1));
                break;
            case 3:
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    logs.Add(new Vector3Int(x + dx, y, z + dz));
                break;
        }
    }

    /// <summary>
    /// Walks along a 3D branch ray and inserts Manhattan bridge voxels whenever a step
    /// crosses diagonally so every branch is 100% 6-connected (zero floating diagonal logs).
    /// </summary>
    private static Vector3Int RasterizeConnectedBranch(
        HashSet<Vector3Int> logs, Vector3 startPos, Vector3 dir, int steps, List<Vector3Int> outPath)
    {
        Vector3 cur = startPos;
        var prev = new Vector3Int(
            Mathf.RoundToInt(cur.x),
            Mathf.RoundToInt(cur.y),
            Mathf.RoundToInt(cur.z));
        logs.Add(prev);
        outPath?.Add(prev);

        for (int s = 1; s <= steps; s++)
        {
            cur += dir;
            var next = new Vector3Int(
                Mathf.RoundToInt(cur.x),
                Mathf.RoundToInt(cur.y),
                Mathf.RoundToInt(cur.z));

            // Bridge intermediate axes if step moved along >1 axis simultaneously
            Vector3Int cursor = prev;
            if (cursor.x != next.x)
            {
                cursor.x = next.x;
                logs.Add(cursor);
                outPath?.Add(cursor);
            }
            if (cursor.z != next.z)
            {
                cursor.z = next.z;
                logs.Add(cursor);
                outPath?.Add(cursor);
            }
            if (cursor.y != next.y)
            {
                cursor.y = next.y;
                logs.Add(cursor);
                outPath?.Add(cursor);
            }

            prev = next;
        }

        return prev;
    }

    // ── Organic Canopy Generators ─────────────────────────────────────────────

    /// <summary>
    /// Shared organic dome/crown stamper: wider lower-mid waist tapering smoothly to a rounded top,
    /// modulated by deterministic azimuthal harmonics so canopies look sculpted rather than geometric.
    /// </summary>
    private static void StampOrganicDome(
        HashSet<Vector3Int> leaves,
        Vector3Int center,
        float rx, float ry, float rz,
        float irregularity,
        float erosion,
        int minY,
        float flatBottomFactor,
        ref DeterministicRng rng)
    {
        float p1 = rng.NextFloat(0f, Mathf.PI * 2f);
        float p2 = rng.NextFloat(0f, Mathf.PI * 2f);
        float p3 = rng.NextFloat(0f, Mathf.PI * 2f);

        int irx = Mathf.CeilToInt(rx * (1f + irregularity * 0.45f)) + 1;
        int iry = Mathf.CeilToInt(ry) + 1;
        int irz = Mathf.CeilToInt(rz * (1f + irregularity * 0.45f)) + 1;

        for (int dy = -iry; dy <= iry; dy++)
        {
            int wy = center.y + dy;
            if (wy < minY) continue;

            float ny = dy / Mathf.Max(0.75f, ry);
            // Softly flatten underside while tapering upper dome naturally
            float yTerm = ny < 0f ? (ny * flatBottomFactor) : ny;
            if (yTerm * yTerm > 1.15f) continue;

            // Natural crown profile: slightly fuller in lower-middle waist, gracefully tapered near apex
            float waistBoost = ny < 0f
                ? (1f + 0.12f * (1f + ny))
                : (1f - 0.18f * ny * ny);

            for (int dx = -irx; dx <= irx; dx++)
            for (int dz = -irz; dz <= irz; dz++)
            {
                float angle = Mathf.Atan2(dz, dx);
                float lobe = 1f + irregularity * (
                    0.26f * Mathf.Cos(2f * angle + p1) +
                    0.18f * Mathf.Sin(3f * angle + p2) +
                    0.10f * Mathf.Cos(angle - dy * 0.7f + p3));

                float effRx = Mathf.Max(0.75f, rx * waistBoost * lobe);
                float effRz = Mathf.Max(0.75f, rz * waistBoost * lobe);

                float nx = dx / effRx;
                float nz = dz / effRz;
                float distSq = nx * nx + yTerm * yTerm + nz * nz;

                if (distSq <= 1.02f)
                {
                    // Carve crisp organic outer silhouette without hollowing interior core
                    if (distSq > 0.74f && rng.NextFloat() < erosion) continue;
                    leaves.Add(new Vector3Int(center.x + dx, wy, center.z + dz));
                }
            }
        }
    }

    private static void AddHangingLeafClusters(
        HashSet<Vector3Int> leaves,
        float hangChance,
        int maxHangLength,
        int minY,
        ref DeterministicRng rng)
    {
        if (hangChance <= 0.001f || maxHangLength <= 0 || leaves.Count == 0) return;

        // Collect deterministic sorted list of perimeter underside candidates
        var candidates = new List<Vector3Int>();
        foreach (var p in leaves)
        {
            if (p.y <= minY) continue;
            // Must have open air directly below
            if (leaves.Contains(new Vector3Int(p.x, p.y - 1, p.z))) continue;

            // Prefer outer canopy fringes (1..3 horizontal neighbors rather than dead center)
            int horizNeighbors = 0;
            if (leaves.Contains(new Vector3Int(p.x + 1, p.y, p.z))) horizNeighbors++;
            if (leaves.Contains(new Vector3Int(p.x - 1, p.y, p.z))) horizNeighbors++;
            if (leaves.Contains(new Vector3Int(p.x, p.y, p.z + 1))) horizNeighbors++;
            if (leaves.Contains(new Vector3Int(p.x, p.y, p.z - 1))) horizNeighbors++;

            if (horizNeighbors >= 1 && horizNeighbors <= 3)
                candidates.Add(p);
        }

        candidates.Sort((a, b) =>
        {
            int c = a.x.CompareTo(b.x);
            if (c != 0) return c;
            c = a.y.CompareTo(b.y);
            if (c != 0) return c;
            return a.z.CompareTo(b.z);
        });

        for (int i = 0; i < candidates.Count; i++)
        {
            var p = candidates[i];
            if (rng.NextFloat() >= hangChance) continue;

            int drape = 1;
            if (maxHangLength >= 2 && rng.NextFloat() < 0.42f) drape = 2;
            if (maxHangLength >= 3 && drape == 2 && rng.NextFloat() < 0.35f) drape = 3;

            for (int d = 1; d <= drape; d++)
            {
                int ny = p.y - d;
                if (ny < minY) break;
                leaves.Add(new Vector3Int(p.x, ny, p.z));
            }
        }
    }

    private static void GenerateOrganicBroadleafCanopy(
        HashSet<Vector3Int> leaves,
        Vector3Int crownCenter,
        List<Vector3Int> branchTips,
        int rx, int ry, int rz,
        float irregularity,
        float erosion,
        float hangChance,
        int minY,
        ref DeterministicRng rng)
    {
        // Primary layered dome crown (slightly lifted above trunk top so lower branches peek out!)
        Vector3Int mainCenter = crownCenter + new Vector3Int(0, Mathf.Max(0, ry / 3), 0);
        StampOrganicDome(
            leaves, mainCenter,
            rx * rng.NextFloat(0.95f, 1.12f),
            ry * rng.NextFloat(0.92f, 1.08f),
            rz * rng.NextFloat(0.95f, 1.12f),
            irregularity, erosion, minY, flatBottomFactor: 1.25f, ref rng);

        // Secondary overlapping foliage sub-crowns anchored to exposed upper branch tips
        if (branchTips != null)
        {
            for (int i = 0; i < branchTips.Count; i++)
            {
                Vector3Int tip = branchTips[i];
                if (tip == crownCenter) continue;

                float subRx = Mathf.Max(1.6f, rx * rng.NextFloat(0.58f, 0.78f));
                float subRy = Mathf.Max(1.3f, ry * rng.NextFloat(0.48f, 0.68f));
                float subRz = Mathf.Max(1.6f, rz * rng.NextFloat(0.58f, 0.78f));

                StampOrganicDome(
                    leaves, tip + new Vector3Int(0, 1, 0),
                    subRx, subRy, subRz,
                    irregularity * 0.9f, erosion, minY, flatBottomFactor: 1.35f, ref rng);
            }
        }

        // Subtle organic crown top tuft so oak silhouettes aren't flat-topped
        int tuftR = Mathf.Max(1, rx - 1);
        StampOrganicDome(
            leaves, mainCenter + new Vector3Int(rng.NextInt(-1, 2), Mathf.Max(1, ry - 1), rng.NextInt(-1, 2)),
            tuftR * 0.75f, Mathf.Max(1.1f, ry * 0.45f), tuftR * 0.75f,
            irregularity, erosion * 1.1f, minY, flatBottomFactor: 1.2f, ref rng);

        AddHangingLeafClusters(leaves, hangChance, maxHangLength: 2, minY, ref rng);
    }

    private static void GenerateLayeredConiferCanopy(
        HashSet<Vector3Int> leaves,
        HashSet<Vector3Int> logs,
        Vector3Int topCenter,
        int trunkHeight,
        int maxRx, int maxRy, int maxRz,
        float irregularity,
        float erosion,
        float hangChance,
        int minY,
        ref DeterministicRng rng)
    {
        // Crisp 1-block tapered pine spire above the trunk tip
        leaves.Add(new Vector3Int(topCenter.x, topCenter.y + 2, topCenter.z));
        leaves.Add(new Vector3Int(topCenter.x, topCenter.y + 1, topCenter.z));
        leaves.Add(new Vector3Int(topCenter.x + 1, topCenter.y + 1, topCenter.z));
        leaves.Add(new Vector3Int(topCenter.x - 1, topCenter.y + 1, topCenter.z));
        leaves.Add(new Vector3Int(topCenter.x, topCenter.y + 1, topCenter.z + 1));
        leaves.Add(new Vector3Int(topCenter.x, topCenter.y + 1, topCenter.z - 1));

        // Proportional conifer foliage span (~70-78% of trunk height so tall spruces stay majestic & full)
        int desiredSpan = Mathf.Max(maxRy * 2, Mathf.RoundToInt(trunkHeight * rng.NextFloat(0.68f, 0.78f)));
        int startY = topCenter.y;
        int endY = Mathf.Max(minY, startY - desiredSpan);
        int span = Mathf.Max(1, startY - endY);

        float baseRadius = Mathf.Max(maxRx, maxRz) + (trunkHeight >= 12 ? 0.65f : 0.15f);
        float phase = rng.NextFloat(0f, Mathf.PI * 2f);

        for (int y = startY; y >= endY; y--)
        {
            int depthFromTop = startY - y;
            float t = (float)depthFromTop / span; // 0 = near apex, 1 = bottom skirt

            // Slightly convex pine cone taper with gentle tuck at very bottom skirt
            float envelope = Mathf.Pow(t, 0.82f);
            if (y == endY && span >= 5) envelope *= 0.78f;

            // Rhythmic evergreen whorls (every 3 layers: narrow neck -> medium -> wide sweeping bough)
            int whorlPhase = depthFromTop % 3;
            float whorlMult = whorlPhase == 0 ? 0.62f : (whorlPhase == 1 ? 0.88f : 1.10f);

            float r = Mathf.Max(1.05f, Mathf.Lerp(1.1f, baseRadius, envelope) * whorlMult);
            int ir = Mathf.CeilToInt(r) + 1;

            // Subtle dark interior wood bough stubs inside the widest lower whorls of tall spruces
            if (trunkHeight >= 10 && whorlPhase == 2 && r >= 2.6f && y >= endY + 2)
            {
                for (int d = 0; d < 4; d++)
                {
                    if (rng.NextFloat() < 0.45f)
                    {
                        int bx = d == 0 ? 1 : (d == 1 ? -1 : 0);
                        int bz = d == 2 ? 1 : (d == 3 ? -1 : 0);
                        logs.Add(new Vector3Int(topCenter.x + bx, y, topCenter.z + bz));
                    }
                }
            }

            for (int dx = -ir; dx <= ir; dx++)
            for (int dz = -ir; dz <= ir; dz++)
            {
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                if (dist < 0.01f)
                {
                    leaves.Add(new Vector3Int(topCenter.x, y, topCenter.z));
                    continue;
                }

                // Scalloped 4-point conifer star profile + organic angular irregularity
                float angle = Mathf.Atan2(dz, dx);
                float starIndent = 0.14f * Mathf.Cos(4f * angle + (depthFromTop / 3) * 0.78f);
                float organic = irregularity * 0.22f * Mathf.Sin(3f * angle + phase + depthFromTop * 0.5f);
                float localR = r * (1f + starIndent + organic);

                if (dist <= localR)
                {
                    if (dist > localR - 0.55f && rng.NextFloat() < erosion) continue;
                    leaves.Add(new Vector3Int(topCenter.x + dx, y, topCenter.z + dz));

                    // Drooping evergreen bough tips on outer whorl edges
                    if (whorlPhase == 2 && dist > localR - 0.85f && y - 1 >= minY && rng.NextFloat() < hangChance)
                        leaves.Add(new Vector3Int(topCenter.x + dx, y - 1, topCenter.z + dz));
                }
            }
        }
    }

    private static void GenerateFantasyClusteredCanopy(
        HashSet<Vector3Int> leaves,
        Vector3Int crownCenter,
        List<Vector3Int> branchTips,
        int rx, int ry, int rz,
        float irregularity,
        float erosion,
        float hangChance,
        int minY,
        ref DeterministicRng rng)
    {
        // Grand central sculpted upper crown (wider than tall for dramatic fantasy canopy silhouette)
        StampOrganicDome(
            leaves, crownCenter + new Vector3Int(0, 1, 0),
            rx * 1.05f, Mathf.Max(2.2f, ry * 0.78f), rz * 1.05f,
            irregularity, erosion, minY, flatBottomFactor: 1.45f, ref rng);

        // Sweeping tiered leaf domes on every primary & secondary branch tip
        if (branchTips != null)
        {
            for (int i = 0; i < branchTips.Count; i++)
            {
                var tip = branchTips[i];
                float subRx = Mathf.Max(2.0f, rx * rng.NextFloat(0.68f, 0.92f));
                float subRy = Mathf.Max(1.5f, ry * rng.NextFloat(0.45f, 0.65f));
                float subRz = Mathf.Max(2.0f, rz * rng.NextFloat(0.68f, 0.92f));

                StampOrganicDome(
                    leaves, tip + new Vector3Int(0, 1, 0),
                    subRx, subRy, subRz,
                    irregularity, erosion, minY, flatBottomFactor: 1.50f, ref rng);
            }
        }

        // Lush cascading hanging leaf drapes beneath the fantasy canopies (1..3 blocks)
        AddHangingLeafClusters(leaves, hangChance, maxHangLength: 3, minY, ref rng);
    }

    private static void GenerateOrganicUmbrellaCanopy(
        HashSet<Vector3Int> leaves,
        Vector3Int crownCenter,
        List<Vector3Int> branchTips,
        int rx, int ry, int rz,
        float irregularity,
        float erosion,
        float hangChance,
        int minY,
        ref DeterministicRng rng)
    {
        int plateThickness = Mathf.Clamp(ry, 1, 3);
        float p1 = rng.NextFloat(0f, Mathf.PI * 2f);

        // Build broad feathered flat-top acacia leaf plates over each branch tip (plus topCenter fallback)
        var centers = (branchTips != null && branchTips.Count > 0)
            ? branchTips
            : new List<Vector3Int> { crownCenter };

        for (int i = 0; i < centers.Count; i++)
        {
            Vector3Int tip = centers[i];
            float localRx = rx * rng.NextFloat(0.82f, 1.08f);
            float localRz = rz * rng.NextFloat(0.82f, 1.08f);

            for (int dy = 0; dy < plateThickness; dy++)
            {
                int wy = tip.y + dy;
                if (wy < minY) continue;

                // Broad flat lower plate, smaller softly stepped upper cap
                float layerScale = dy == 0 ? 1.0f : (dy == 1 ? 0.72f : 0.45f);
                int irx = Mathf.CeilToInt(localRx * layerScale * 1.25f) + 1;
                int irz = Mathf.CeilToInt(localRz * layerScale * 1.25f) + 1;

                for (int dx = -irx; dx <= irx; dx++)
                for (int dz = -irz; dz <= irz; dz++)
                {
                    float angle = Mathf.Atan2(dz, dx);
                    float lobe = 1f + irregularity * (0.24f * Mathf.Cos(2f * angle + p1 + i) + 0.16f * Mathf.Sin(3f * angle - p1));
                    float nx = dx / Mathf.Max(0.75f, localRx * layerScale * lobe);
                    float nz = dz / Mathf.Max(0.75f, localRz * layerScale * lobe);
                    float dSq = nx * nx + nz * nz;

                    if (dSq <= 1.0f)
                    {
                        if (dSq > 0.72f && rng.NextFloat() < erosion) continue;
                        leaves.Add(new Vector3Int(tip.x + dx, wy, tip.z + dz));
                    }
                }
            }
        }

        AddHangingLeafClusters(leaves, hangChance * 0.5f, maxHangLength: 1, minY, ref rng);
    }

    /// <summary>
    /// Removes isolated floating 1×1 leaf flecks that have zero 6-connected log or leaf neighbors
    /// after surface erosion so every tree canopy reads crisp and cohesive.
    /// </summary>
    private static void PruneOrphanLeaves(HashSet<Vector3Int> leaves, HashSet<Vector3Int> logs)
    {
        if (leaves.Count == 0) return;

        var toRemove = new List<Vector3Int>();
        foreach (var p in leaves)
        {
            if (HasAnyNeighbor(p, leaves, logs)) continue;
            toRemove.Add(p);
        }

        for (int i = 0; i < toRemove.Count; i++)
            leaves.Remove(toRemove[i]);
    }

    private static bool HasAnyNeighbor(Vector3Int p, HashSet<Vector3Int> leaves, HashSet<Vector3Int> logs)
    {
        var n0 = new Vector3Int(p.x + 1, p.y, p.z); if (leaves.Contains(n0) || logs.Contains(n0)) return true;
        var n1 = new Vector3Int(p.x - 1, p.y, p.z); if (leaves.Contains(n1) || logs.Contains(n1)) return true;
        var n2 = new Vector3Int(p.x, p.y + 1, p.z); if (leaves.Contains(n2) || logs.Contains(n2)) return true;
        var n3 = new Vector3Int(p.x, p.y - 1, p.z); if (leaves.Contains(n3) || logs.Contains(n3)) return true;
        var n4 = new Vector3Int(p.x, p.y, p.z + 1); if (leaves.Contains(n4) || logs.Contains(n4)) return true;
        var n5 = new Vector3Int(p.x, p.y, p.z - 1); if (leaves.Contains(n5) || logs.Contains(n5)) return true;
        return false;
    }
}
