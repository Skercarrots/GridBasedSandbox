using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  ChunkNeighborhood3x3 — Allocation-free struct holding direct references to
//  a chunk and its 8 horizontal neighbors. Enables O(1), 100% thread-safe
//  cross-chunk sampling on worker threads with zero Dictionary access.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct ChunkNeighborhood3x3
{
    public readonly VoxelChunkData NW, N, NE;
    public readonly VoxelChunkData W,  C, E;
    public readonly VoxelChunkData SW, S, SE;

    public ChunkNeighborhood3x3(
        VoxelChunkData nw, VoxelChunkData n, VoxelChunkData ne,
        VoxelChunkData w,  VoxelChunkData c, VoxelChunkData e,
        VoxelChunkData sw, VoxelChunkData s, VoxelChunkData se)
    {
        NW = nw; N = n; NE = ne;
        W  = w;  C = c; E  = e;
        SW = sw; S = s; SE = se;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Sample(int lx, int ly, int lz, int w, int h)
    {
        if ((uint)ly >= (uint)h) return 0;

        // Fast interior path (~85%+ of lookups)
        if ((uint)lx < (uint)w && (uint)lz < (uint)w)
            return C.GetBlockUnchecked(lx, ly, lz);

        int ox = 0;
        if (lx < 0) { ox = -1; lx += w; }
        else if (lx >= w) { ox = 1; lx -= w; }

        int oz = 0;
        if (lz < 0) { oz = -1; lz += w; }
        else if (lz >= w) { oz = 1; lz -= w; }

        if ((uint)lx >= (uint)w || (uint)lz >= (uint)w)
            return 0;

        VoxelChunkData target = GetNeighbor(ox, oz);
        return target != null ? target.GetBlockUnchecked(lx, ly, lz) : (byte)0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte SampleRotation(int lx, int ly, int lz, int w, int h)
    {
        if ((uint)ly >= (uint)h) return 0;

        if ((uint)lx < (uint)w && (uint)lz < (uint)w)
            return C.GetBlockRotation(lx, ly, lz);

        int ox = 0;
        if (lx < 0) { ox = -1; lx += w; }
        else if (lx >= w) { ox = 1; lx -= w; }

        int oz = 0;
        if (lz < 0) { oz = -1; lz += w; }
        else if (lz >= w) { oz = 1; lz -= w; }

        if ((uint)lx >= (uint)w || (uint)lz >= (uint)w)
            return 0;

        VoxelChunkData target = GetNeighbor(ox, oz);
        return target != null ? target.GetBlockRotation(lx, ly, lz) : (byte)0;
    }

    public bool AnyHasBlockRotations()
    {
        if (C != null && C.HasBlockRotations) return true;
        if (N != null && N.HasBlockRotations) return true;
        if (S != null && S.HasBlockRotations) return true;
        if (E != null && E.HasBlockRotations) return true;
        if (W != null && W.HasBlockRotations) return true;
        if (NE != null && NE.HasBlockRotations) return true;
        if (NW != null && NW.HasBlockRotations) return true;
        if (SE != null && SE.HasBlockRotations) return true;
        if (SW != null && SW.HasBlockRotations) return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private VoxelChunkData GetNeighbor(int ox, int oz)
    {
        if (oz < 0)
            return ox < 0 ? SW : (ox > 0 ? SE : S);
        if (oz > 0)
            return ox < 0 ? NW : (ox > 0 ? NE : N);
        return ox < 0 ? W : (ox > 0 ? E : C);
    }

    public bool AnyHasLightEmitters(VoxelBlockRegistry registry)
    {
        if (C != null && C.HasLightEmitters(registry)) return true;
        if (N != null && N.HasLightEmitters(registry)) return true;
        if (S != null && S.HasLightEmitters(registry)) return true;
        if (E != null && E.HasLightEmitters(registry)) return true;
        if (W != null && W.HasLightEmitters(registry)) return true;
        if (NE != null && NE.HasLightEmitters(registry)) return true;
        if (NW != null && NW.HasLightEmitters(registry)) return true;
        if (SE != null && SE.HasLightEmitters(registry)) return true;
        if (SW != null && SW.HasLightEmitters(registry)) return true;
        return false;
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  MeshBuilderBuffers & Pool — Reusable geometry + lighting scratch buffers
//  eliminating repeated List<T> resizing and byte[] GC churn per chunk build.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class MeshBuilderBuffers
{
    public readonly List<Vector3> Vertices       = new(8192);
    public readonly List<Vector3> Normals        = new(8192);
    public readonly List<int>     SolidTriangles = new(12288);
    public readonly List<int>     WaterTriangles = new(1024);
    public readonly List<Vector2> UVs            = new(8192);
    public readonly List<Vector4> LightUVs       = new(8192);
    public readonly List<Color>   Colors         = new(8192);
    public readonly List<Vector3> ColVertices    = new(4096);
    public readonly List<int>     ColTriangles   = new(6144);

    // Reusable block-light BFS scratch arrays (grown on demand)
    public byte[] LightSolid;
    public byte[] LightR;
    public byte[] LightG;
    public byte[] LightB;
    public bool[] LightInQueue;
    public readonly Queue<int> LightQueue = new(256);

    public void ClearGeometry()
    {
        Vertices.Clear();
        Normals.Clear();
        SolidTriangles.Clear();
        WaterTriangles.Clear();
        UVs.Clear();
        LightUVs.Clear();
        Colors.Clear();
        ColVertices.Clear();
        ColTriangles.Clear();
    }

    public void EnsureLightCapacity(int total)
    {
        if (LightSolid == null || LightSolid.Length < total)
        {
            LightSolid   = new byte[total];
            LightR       = new byte[total];
            LightG       = new byte[total];
            LightB       = new byte[total];
            LightInQueue = new bool[total];
        }
        else
        {
            Array.Clear(LightSolid, 0, total);
            Array.Clear(LightR, 0, total);
            Array.Clear(LightG, 0, total);
            Array.Clear(LightB, 0, total);
            Array.Clear(LightInQueue, 0, total);
        }
        LightQueue.Clear();
    }
}

public static class MeshBuilderBufferPool
{
    private const int MAX_POOLED = 24;
    private static readonly ConcurrentBag<MeshBuilderBuffers> _pool = new();

    public static MeshBuilderBuffers Rent()
    {
        if (_pool.TryTake(out var buf))
        {
            buf.ClearGeometry();
            return buf;
        }
        return new MeshBuilderBuffers();
    }

    public static void Return(MeshBuilderBuffers buf)
    {
        if (buf == null) return;
        if (_pool.Count < MAX_POOLED)
        {
            buf.ClearGeometry();
            _pool.Add(buf);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelMeshBuilder — Thread-safe voxel mesh builder.
//
//  PHASE 0 OPTIMIZATIONS
//  • Zero-allocation pooled MeshBuilderBuffers across worker threads.
//  • Flat 1D Y-contiguous raw block access + O(1) 256-entry BlockRenderMeta table.
//  • O(1) cached HasLightEmitters check eliminates Overworld full-column emissive scan.
//  • Precomputed 6×4 AO tangent/corner lookup tables (zero per-vertex branching).
//  • Explicit face normals + tight AABB bounds (eliminates main-thread
//    Mesh.RecalculateNormals() and Mesh.RecalculateBounds()).
//  • Optional buildCollider flag skips collider geometry for distant chunks.
//  • Automatic UInt32 index format when vertex count exceeds 65,000.
// ─────────────────────────────────────────────────────────────────────────────

public static class VoxelMeshBuilder
{
    // ── Face directions (matches VoxelBlockType face index 0..5) ─────────────
    // 0=Top  1=Bottom  2=Front(+Z)  3=Back(−Z)  4=Left(−X)  5=Right(+X)
    private static readonly Vector3Int[] FaceNormals =
    {
        Vector3Int.up,    Vector3Int.down,
        Vector3Int.forward, new Vector3Int(0, 0, -1),
        new Vector3Int(-1, 0, 0), Vector3Int.right
    };

    private static readonly Vector3[] FaceNormalsVec3 =
    {
        Vector3.up,      Vector3.down,
        Vector3.forward, Vector3.back,
        Vector3.left,    Vector3.right
    };

    private static readonly Vector3[,] FaceVertices =
    {
        // Top (+Y)
        { new(0,1,0), new(0,1,1), new(1,1,1), new(1,1,0) },
        // Bottom (−Y)
        { new(0,0,0), new(1,0,0), new(1,0,1), new(0,0,1) },
        // Front (+Z)
        { new(0,0,1), new(1,0,1), new(1,1,1), new(0,1,1) },
        // Back (−Z)
        { new(1,0,0), new(0,0,0), new(0,1,0), new(1,1,0) },
        // Left (−X)
        { new(0,0,0), new(0,0,1), new(0,1,1), new(0,1,0) },
        // Right (+X)
        { new(1,0,1), new(1,0,0), new(1,1,0), new(1,1,1) },
    };

    private static readonly Vector2[,] FaceUVCorners =
    {
        // Top
        { new(0,0), new(0,1), new(1,1), new(1,0) },
        // Bottom
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Front (+Z)
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Back (−Z)
        { new(1,0), new(0,0), new(0,1), new(1,1) },
        // Left (−X)
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Right (+X)
        { new(1,0), new(0,0), new(0,1), new(1,1) },
    };

    // Precomputed AO side1 / side2 / corner offsets for all 6 faces × 4 vertices
    private static readonly Vector3Int[] AoS1 = new Vector3Int[24];
    private static readonly Vector3Int[] AoS2 = new Vector3Int[24];
    private static readonly Vector3Int[] AoC  = new Vector3Int[24];

    private const float UV_INSET = 0.001f;

    private static readonly float[] FaceShades = { 1.00f, 0.84f, 0.88f, 0.86f, 0.78f, 0.80f };
    private static readonly float[] AoCurve    = { 0.50f, 0.67f, 0.84f, 1.00f };

    private static readonly int[] CardinalDX = { 1, -1, 0,  0, 0,  0 };
    private static readonly int[] CardinalDY = { 0,  0, 1, -1, 0,  0 };
    private static readonly int[] CardinalDZ = { 0,  0, 0,  0, 1, -1 };

    static VoxelMeshBuilder()
    {
        for (int face = 0; face < 6; face++)
        {
            Vector3Int dir = FaceNormals[face];
            for (int v = 0; v < 4; v++)
            {
                Vector3 vo = FaceVertices[face, v];
                int tx = dir.x == 0 ? (vo.x > 0.5f ? 1 : -1) : 0;
                int ty = dir.y == 0 ? (vo.y > 0.5f ? 1 : -1) : 0;
                int tz = dir.z == 0 ? (vo.z > 0.5f ? 1 : -1) : 0;

                Vector3Int s1, s2;
                if (dir.x != 0)
                {
                    s1 = new Vector3Int(0, ty, 0);
                    s2 = new Vector3Int(0, 0, tz);
                }
                else if (dir.y != 0)
                {
                    s1 = new Vector3Int(tx, 0, 0);
                    s2 = new Vector3Int(0, 0, tz);
                }
                else
                {
                    s1 = new Vector3Int(tx, 0, 0);
                    s2 = new Vector3Int(0, ty, 0);
                }

                int idx = face * 4 + v;
                AoS1[idx] = s1;
                AoS2[idx] = s2;
                AoC[idx]  = s1 + s2;
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  High-Performance Off-Thread Entry Point (Zero Dictionary / Pooled Buffers)
    // ─────────────────────────────────────────────────────────────────────────

    public static MeshData BuildFast(
        VoxelChunkData           chunk,
        in ChunkNeighborhood3x3  neighbors,
        VoxelWorldSettings       settings,
        bool                     buildCollider,
        MeshBuilderBuffers       buffers)
    {
        return BuildInternal(chunk, in neighbors, null, settings, buildCollider, buffers);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Backward-Compatible Entry Point (Legacy / Editor Callers)
    // ─────────────────────────────────────────────────────────────────────────

    public static MeshData Build(
        VoxelChunkData         chunk,
        VoxelWorldSettings     settings,
        IChunkNeighbourSampler sampler)
    {
        var neighbors = new ChunkNeighborhood3x3(null, null, null, null, chunk, null, null, null, null);
        var buffers   = new MeshBuilderBuffers();
        return BuildInternal(chunk, in neighbors, sampler, settings, buildCollider: true, buffers);
    }

    private static MeshData BuildInternal(
        VoxelChunkData           chunk,
        in ChunkNeighborhood3x3  neighbors,
        IChunkNeighbourSampler   legacySampler,
        VoxelWorldSettings       settings,
        bool                     buildCollider,
        MeshBuilderBuffers       buffers)
    {
        VoxelBlockRegistry registry  = settings.blockRegistry;
        bool[]             solidTbl  = registry.FullOpaqueCubeTable;
        BlockRenderMeta[]  metaTbl   = registry.FastMetaTable;
        MicroVoxelWorldBlockCache customCache = registry.CustomBlockCache;
        float              tileSize  = settings.TileUVSize;
        int                atlasSize = settings.atlasSize > 1 ? settings.atlasSize : 1;
        float              waterH    = settings.waterHeight;
        bool               debugOres = settings.debugOresOnly;
        byte[]             debugIds  = debugOres ? settings.debugOreBlockIds : null;

        int w = chunk.Width;
        int h = chunk.Height;
        int sectionCount = chunk.SectionCount;
        byte[] blocks = chunk.RawBlocks;

        var vertices       = buffers.Vertices;
        var normals        = buffers.Normals;
        var solidTriangles = buffers.SolidTriangles;
        var waterTriangles = buffers.WaterTriangles;
        var uvs            = buffers.UVs;
        var lightUVs       = buffers.LightUVs;
        var colors         = buffers.Colors;
        var colVertices    = buffers.ColVertices;
        var colTriangles   = buffers.ColTriangles;

        bool hasBlockLight = ComputeBlockLightVolume(
            chunk, in neighbors, legacySampler, settings, registry, solidTbl, metaTbl, buffers,
            out int lightPad);

        byte[] lightR = hasBlockLight ? buffers.LightR : null;
        byte[] lightG = hasBlockLight ? buffers.LightG : null;
        byte[] lightB = hasBlockLight ? buffers.LightB : null;
        int lightVolX = w + lightPad * 2;
        int lightVolZ = w + lightPad * 2;

        // Track tight AABB of emitted vertices
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        int ao0 = 3, ao1 = 3, ao2 = 3, ao3 = 3;
        bool useNeighbors = legacySampler == null;

        for (int lx = 0; lx < w; lx++)
        {
            for (int lz = 0; lz < w; lz++)
            {
                int colBase = (lx * w + lz) * h;

                for (int section = 0; section < sectionCount; section++)
                {
                    if (!chunk.SectionHasBlocks(section)) continue;

                    int lyStart = section * VoxelChunkData.SECTION_HEIGHT;
                    int lyEnd   = lyStart + VoxelChunkData.SECTION_HEIGHT;
                    if (lyEnd > h) lyEnd = h;

                    for (int ly = lyStart; ly < lyEnd; ly++)
                    {
                        byte id = blocks[colBase + ly];
                        if (id == 0) continue;

                        if (debugOres)
                        {
                            bool isOre = false;
                            if (debugIds != null && debugIds.Length > 0)
                            {
                                for (int oi = 0; oi < debugIds.Length; oi++)
                                    if (id == debugIds[oi]) { isOre = true; break; }
                            }
                            else { isOre = id >= 11; }
                            if (!isOre) continue;
                        }

                        ref readonly BlockRenderMeta meta = ref metaTbl[id];
                        if (!meta.Exists) continue;

                        if (meta.IsCustomMesh)
                        {
                            MicroVoxelBlockTemplate tpl = customCache?.GetTemplate(id);
                            if (tpl != null)
                            {
                                byte rotY = tpl.Supports4WayRotation ? chunk.GetBlockRotation(lx, ly, lz) : (byte)0;
                                byte nbMask = 0;
                                for (int f = 0; f < 6; f++)
                                {
                                    Vector3Int d = FaceNormals[f];
                                    byte nbId = useNeighbors
                                        ? neighbors.Sample(lx + d.x, ly + d.y, lz + d.z, w, h)
                                        : SampleLegacy(chunk, legacySampler, lx + d.x, ly + d.y, lz + d.z, settings);
                                    if (nbId != 0 && metaTbl[nbId].Exists && metaTbl[nbId].IsSolid && !metaTbl[nbId].IsTransparent)
                                    {
                                        byte nOcc = metaTbl[nbId].FaceOcclusionMask;
                                        if (metaTbl[nbId].IsCustomMesh && nOcc != 0 && nOcc != 0x3F && useNeighbors)
                                            nOcc = MicroVoxelWorldBlockCache.RotateOcclusionMaskY(nOcc, neighbors.SampleRotation(lx + d.x, ly + d.y, lz + d.z, w, h));
                                        if ((nOcc & (1 << (f ^ 1))) != 0)
                                            nbMask |= (byte)(1 << f);
                                    }
                                }

                                float lr = 0f, lg = 0f, lb = 0f;
                                if (hasBlockLight && (!tpl.IsEmissive || tpl.HasSelectiveEmissive))
                                {
                                    int lIdx = ((lx + lightPad) * lightVolZ + (lz + lightPad)) * h + ly;
                                    if ((uint)lIdx < (uint)lightR.Length)
                                    {
                                        lr = lightR[lIdx] * (1f / 15f);
                                        lg = lightG[lIdx] * (1f / 15f);
                                        lb = lightB[lIdx] * (1f / 15f);
                                    }
                                }

                                // Stamp custom micro-voxel mesh into legacy chunk using placeholder white atlas tile UV
                                var origin = new Vector3(lx, ly, lz);
                                int vStart = vertices.Count;
                                int maxTile = atlasSize > 1 ? atlasSize - 1 : 0;
                                Vector2 whiteUV = new Vector2((maxTile + 0.5f) * tileSize, 1f - (maxTile + 0.5f) * tileSize);
                                MicroVoxelCompiledMeshData vd = tpl.VisualData;
                                bool wholeEmissive = tpl.IsEmissive && !tpl.HasSelectiveEmissive;
                                bool selEmissive   = tpl.HasSelectiveEmissive;
                                for (int q = 0; q < vd.QuadCount; q++)
                                {
                                    byte of = vd.QuadOuterFace[q];
                                    if (of < 6 && (nbMask & (1 << MicroVoxelWorldBlockCache.RotateFaceDirY(of, rotY))) != 0)
                                        continue;
                                    int srcV = q * 4;
                                    int dstV = vertices.Count;
                                    for (int c = 0; c < 4; c++)
                                    {
                                        vertices.Add(MicroVoxelWorldBlockCache.RotateBlockLocalPosY(vd.Positions[srcV + c], rotY) + origin);
                                        normals.Add(MicroVoxelWorldBlockCache.RotateNormalY(vd.Normals[srcV + c], rotY));
                                        colors.Add((Color)vd.Colors[srcV + c]);
                                        uvs.Add(whiteUV);
                                        float srcA = vd.LightUVs[srcV + c].w;
                                        bool vertEm = wholeEmissive || (selEmissive && srcA > 1.5f);
                                        lightUVs.Add(vertEm
                                            ? new Vector4(1f, 1f, 1f, 2f)
                                            : new Vector4(lr, lg, lb, srcA));
                                    }
                                    int srcIdx = q * 6;
                                    for (int k = 0; k < 6; k++)
                                        solidTriangles.Add(dstV + (vd.Indices[srcIdx + k] - srcV));
                                }

                                if (vertices.Count > vStart)
                                {
                                    if (lx < minX) minX = lx; if (ly < minY) minY = ly; if (lz < minZ) minZ = lz;
                                    if (lx + 1 > maxX) maxX = lx + 1; if (ly + 1 > maxY) maxY = ly + 1; if (lz + 1 > maxZ) maxZ = lz + 1;
                                }

                                if (buildCollider && tpl.ColliderBoxes != null)
                                {
                                    var rotatedBoxes = new List<Bounds>(tpl.ColliderBoxes.Count);
                                    for (int bi = 0; bi < tpl.ColliderBoxes.Count; bi++)
                                        rotatedBoxes.Add(MicroVoxelWorldBlockCache.RotateBlockBoundsY(tpl.ColliderBoxes[bi], rotY));
                                    MicroVoxelColliderGenerator.AppendBoxTriangles(rotatedBoxes, origin, colVertices, colTriangles);
                                }
                            }
                            continue;
                        }

                        bool isWater    = meta.IsTransparent;
                        bool isEmissive = meta.IsEmissive;
                        bool isSolidBlk = meta.IsSolid;

                        bool isWaterSurface = false;
                        if (isWater)
                        {
                            byte aboveId = (ly + 1 < h) ? blocks[colBase + ly + 1] : (byte)0;
                            isWaterSurface = (aboveId != id);
                        }

                        bool emittedAnyFace = false;
                        Color vertColor = meta.VertexColor;
                        var blockOrigin = new Vector3(lx, ly, lz);

                        for (int face = 0; face < 6; face++)
                        {
                            Vector3Int dir = FaceNormals[face];
                            int nx = lx + dir.x;
                            int ny = ly + dir.y;
                            int nz = lz + dir.z;

                            byte neighbourId = useNeighbors
                                ? neighbors.Sample(nx, ny, nz, w, h)
                                : SampleLegacy(chunk, legacySampler, nx, ny, nz, settings);

                            // Solid opaque neighbour (or custom block with matching full outer face) culls the face
                            if (solidTbl[neighbourId]) continue;
                            if (neighbourId != 0 && metaTbl[neighbourId].IsCustomMesh)
                            {
                                byte nOcc = metaTbl[neighbourId].FaceOcclusionMask;
                                if (nOcc != 0)
                                {
                                    if (nOcc != 0x3F && useNeighbors)
                                        nOcc = MicroVoxelWorldBlockCache.RotateOcclusionMaskY(nOcc, neighbors.SampleRotation(nx, ny, nz, w, h));
                                    if ((nOcc & (1 << (face ^ 1))) != 0) continue;
                                }
                            }

                            // Transparent / fluid block culls faces against identical fluid
                            if (isWater && neighbourId == id) continue;

                            emittedAnyFace = true;
                            int baseVertex = vertices.Count;
                            float faceShade = FaceShades[face];
                            Vector3 faceNormal = FaceNormalsVec3[face];
                            int aoTableBase = face * 4;

                            for (int v = 0; v < 4; v++)
                            {
                                Vector3 vertOffset = FaceVertices[face, v];
                                Vector3 posOffset = vertOffset;
                                if (isWater && isWaterSurface && posOffset.y > 0.5f)
                                    posOffset.y = waterH;

                                vertices.Add(blockOrigin + posOffset);
                                normals.Add(faceNormal);
                                colors.Add(vertColor);

                                if (isEmissive)
                                {
                                    SetCornerAO(v, 3, ref ao0, ref ao1, ref ao2, ref ao3);
                                    lightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
                                    continue;
                                }

                                int aoIdx = aoTableBase + v;
                                Vector3Int s1Off = AoS1[aoIdx];
                                Vector3Int s2Off = AoS2[aoIdx];
                                Vector3Int cOff  = AoC[aoIdx];

                                byte s1Id, s2Id, cId;
                                if (useNeighbors)
                                {
                                    s1Id = neighbors.Sample(nx + s1Off.x, ny + s1Off.y, nz + s1Off.z, w, h);
                                    s2Id = neighbors.Sample(nx + s2Off.x, ny + s2Off.y, nz + s2Off.z, w, h);
                                    cId  = neighbors.Sample(nx + cOff.x,  ny + cOff.y,  nz + cOff.z,  w, h);
                                }
                                else
                                {
                                    s1Id = SampleLegacy(chunk, legacySampler, nx + s1Off.x, ny + s1Off.y, nz + s1Off.z, settings);
                                    s2Id = SampleLegacy(chunk, legacySampler, nx + s2Off.x, ny + s2Off.y, nz + s2Off.z, settings);
                                    cId  = SampleLegacy(chunk, legacySampler, nx + cOff.x,  ny + cOff.y,  nz + cOff.z,  settings);
                                }

                                bool s1Solid = solidTbl[s1Id];
                                bool s2Solid = solidTbl[s2Id];
                                bool cSolid  = solidTbl[cId];

                                float shade = faceShade;
                                if (!isWater)
                                {
                                    int ao = (s1Solid && s2Solid) ? 0 : (3 - ((s1Solid ? 1 : 0) + (s2Solid ? 1 : 0) + (cSolid ? 1 : 0)));
                                    SetCornerAO(v, ao, ref ao0, ref ao1, ref ao2, ref ao3);
                                    shade *= AoCurve[ao];
                                }
                                else
                                {
                                    SetCornerAO(v, 3, ref ao0, ref ao1, ref ao2, ref ao3);
                                }

                                if (hasBlockLight)
                                {
                                    SampleSmoothedLight(
                                        nx, ny, nz,
                                        s1Off, s2Off, cOff,
                                        s1Solid, s2Solid, cSolid,
                                        lightPad, lightVolX, h, lightVolZ,
                                        lightR, lightG, lightB,
                                        out float lr, out float lg, out float lb);
                                    lightUVs.Add(new Vector4(lr, lg, lb, shade));
                                }
                                else
                                {
                                    lightUVs.Add(new Vector4(0f, 0f, 0f, shade));
                                }
                            }

                            if (isWater)
                            {
                                waterTriangles.Add(baseVertex);
                                waterTriangles.Add(baseVertex + 1);
                                waterTriangles.Add(baseVertex + 2);
                                waterTriangles.Add(baseVertex);
                                waterTriangles.Add(baseVertex + 2);
                                waterTriangles.Add(baseVertex + 3);
                            }
                            else if (!isEmissive && (ao0 + ao2 < ao1 + ao3))
                            {
                                // Flip quad diagonal to eliminate AO interpolation artifacts across corners
                                solidTriangles.Add(baseVertex + 1);
                                solidTriangles.Add(baseVertex + 2);
                                solidTriangles.Add(baseVertex + 3);
                                solidTriangles.Add(baseVertex + 1);
                                solidTriangles.Add(baseVertex + 3);
                                solidTriangles.Add(baseVertex);
                            }
                            else
                            {
                                solidTriangles.Add(baseVertex);
                                solidTriangles.Add(baseVertex + 1);
                                solidTriangles.Add(baseVertex + 2);
                                solidTriangles.Add(baseVertex);
                                solidTriangles.Add(baseVertex + 2);
                                solidTriangles.Add(baseVertex + 3);
                            }

                            Vector2Int tile = meta.GetTileForFace(face, atlasSize);
                            float uMin = tile.x       * tileSize + UV_INSET;
                            float uMax = (tile.x + 1) * tileSize - UV_INSET;
                            float vMax = 1f - tile.y       * tileSize - UV_INSET;
                            float vMin = 1f - (tile.y + 1) * tileSize + UV_INSET;
                            float uSpan = uMax - uMin;
                            float vSpan = vMax - vMin;

                            for (int v = 0; v < 4; v++)
                            {
                                Vector2 corner = FaceUVCorners[face, v];
                                float u = uMin + uSpan * corner.x;

                                float cornerY = corner.y;
                                if (isWater && isWaterSurface && face >= 2 && cornerY > 0.5f)
                                    cornerY = waterH;

                                float vCoord = vMin + vSpan * cornerY;
                                uvs.Add(new Vector2(u, vCoord));
                            }

                            bool nbFullSolidCol = neighbourId != 0 && metaTbl[neighbourId].Exists
                                && metaTbl[neighbourId].IsSolid && !metaTbl[neighbourId].IsTransparent && !metaTbl[neighbourId].IsCustomMesh;
                            if (buildCollider && isSolidBlk && !nbFullSolidCol)
                            {
                                int baseColVertex = colVertices.Count;
                                colVertices.Add(blockOrigin + FaceVertices[face, 0]);
                                colVertices.Add(blockOrigin + FaceVertices[face, 1]);
                                colVertices.Add(blockOrigin + FaceVertices[face, 2]);
                                colVertices.Add(blockOrigin + FaceVertices[face, 3]);

                                colTriangles.Add(baseColVertex);
                                colTriangles.Add(baseColVertex + 1);
                                colTriangles.Add(baseColVertex + 2);
                                colTriangles.Add(baseColVertex);
                                colTriangles.Add(baseColVertex + 2);
                                colTriangles.Add(baseColVertex + 3);
                            }
                        }

                        if (emittedAnyFace)
                        {
                            if (lx < minX) minX = lx;
                            if (ly < minY) minY = ly;
                            if (lz < minZ) minZ = lz;
                            if (lx + 1 > maxX) maxX = lx + 1;
                            if (ly + 1 > maxY) maxY = ly + 1;
                            if (lz + 1 > maxZ) maxZ = lz + 1;
                        }
                    }
                }
            }
        }

        Bounds bounds;
        if (vertices.Count > 0)
        {
            var bMin = new Vector3(minX, minY, minZ);
            var bMax = new Vector3(maxX, maxY, maxZ);
            bounds = new Bounds((bMin + bMax) * 0.5f, bMax - bMin);
        }
        else
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
        }

        bool hasSeparateCol = buildCollider && colVertices.Count != vertices.Count;
        return new MeshData(
            vertices, normals, solidTriangles, waterTriangles, uvs, colors,
            hasSeparateCol ? colVertices : null,
            hasSeparateCol ? colTriangles : null,
            lightUVs,
            bounds,
            buildCollider,
            buffers);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetCornerAO(int v, int ao, ref int ao0, ref int ao1, ref int ao2, ref int ao3)
    {
        switch (v)
        {
            case 0: ao0 = ao; break;
            case 1: ao1 = ao; break;
            case 2: ao2 = ao; break;
            default: ao3 = ao; break;
        }
    }

    // ── Block Light Propagation (6-neighbor BFS with O(1) Overworld skip) ────

    private static bool ComputeBlockLightVolume(
        VoxelChunkData          chunk,
        in ChunkNeighborhood3x3 neighbors,
        IChunkNeighbourSampler  legacySampler,
        VoxelWorldSettings      settings,
        VoxelBlockRegistry      registry,
        bool[]                  solidTbl,
        BlockRenderMeta[]       metaTbl,
        MeshBuilderBuffers      buffers,
        out int                 pad)
    {
        pad = 0;

        if (registry == null || !registry.HasEmissiveBlocks)
            return false;

        int w = chunk.Width;
        int h = chunk.Height;
        bool useNeighbors = legacySampler == null;

        // O(1) cached emissive check!
        // Tall worlds (Overworld): skip immediately unless this chunk itself contains a light emitter.
        if (h > 32)
        {
            if (!chunk.HasLightEmitters(registry))
                return false;
            pad = 8;
        }
        else
        {
            // Enclosed short worlds (Backrooms): check 3×3 neighborhood in O(1)
            if (useNeighbors && !neighbors.AnyHasLightEmitters(registry))
                return false;
            pad = 12;
        }

        int vx = w + pad * 2;
        int vz = w + pad * 2;
        int total = vx * h * vz;

        buffers.EnsureLightCapacity(total);
        byte[] solid   = buffers.LightSolid;
        byte[] lightR  = buffers.LightR;
        byte[] lightG  = buffers.LightG;
        byte[] lightB  = buffers.LightB;
        bool[] inQueue = buffers.LightInQueue;
        var queue      = buffers.LightQueue;

        int strideZ = h;
        int strideX = h * vz;

        for (int ix = 0; ix < vx; ix++)
        {
            int lx = ix - pad;
            for (int iz = 0; iz < vz; iz++)
            {
                int lz = iz - pad;
                int colBase = ix * strideX + iz * strideZ;

                for (int ly = 0; ly < h; ly++)
                {
                    byte id = useNeighbors
                        ? neighbors.Sample(lx, ly, lz, w, h)
                        : SampleLegacy(chunk, legacySampler, lx, ly, lz, settings);
                    if (id == 0) continue;

                    ref readonly BlockRenderMeta meta = ref metaTbl[id];
                    if (!meta.Exists) continue;

                    int idx = colBase + ly;
                    if (meta.IsSolid) solid[idx] = 1;

                    if (meta.LightEmission > 0)
                    {
                        byte er = meta.LightR;
                        byte eg = meta.LightG;
                        byte eb = meta.LightB;
                        if ((er | eg | eb) != 0)
                        {
                            lightR[idx] = er;
                            lightG[idx] = eg;
                            lightB[idx] = eb;
                            queue.Enqueue(idx);
                            inQueue[idx] = true;
                        }
                    }
                }
            }
        }

        if (queue.Count == 0)
            return false;

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            inQueue[idx] = false;

            byte cr = lightR[idx];
            byte cg = lightG[idx];
            byte cb = lightB[idx];

            byte nr = cr > 1 ? (byte)(cr - 1) : (byte)0;
            byte ng = cg > 1 ? (byte)(cg - 1) : (byte)0;
            byte nb = cb > 1 ? (byte)(cb - 1) : (byte)0;
            if ((nr | ng | nb) == 0) continue;

            int ix  = idx / strideX;
            int rem = idx - ix * strideX;
            int iz  = rem / strideZ;
            int ly  = rem - iz * strideZ;

            for (int d = 0; d < 6; d++)
            {
                int nix = ix + CardinalDX[d];
                int nly = ly + CardinalDY[d];
                int niz = iz + CardinalDZ[d];
                if ((uint)nix >= (uint)vx || (uint)nly >= (uint)h || (uint)niz >= (uint)vz) continue;

                int nidx = nix * strideX + niz * strideZ + nly;
                if (solid[nidx] != 0) continue;

                bool changed = false;
                if (nr > lightR[nidx]) { lightR[nidx] = nr; changed = true; }
                if (ng > lightG[nidx]) { lightG[nidx] = ng; changed = true; }
                if (nb > lightB[nidx]) { lightB[nidx] = nb; changed = true; }

                if (changed && !inQueue[nidx])
                {
                    queue.Enqueue(nidx);
                    inQueue[nidx] = true;
                }
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SampleSmoothedLight(
        int nx, int ny, int nz,
        Vector3Int s1Off, Vector3Int s2Off, Vector3Int cOff,
        bool s1Solid, bool s2Solid, bool cSolid,
        int pad, int vx, int h, int vz,
        byte[] lightR, byte[] lightG, byte[] lightB,
        out float outR, out float outG, out float outB)
    {
        float sumR = 0f, sumG = 0f, sumB = 0f;
        int count = 0;

        AccumulateLightCell(nx, ny, nz, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!s1Solid)
            AccumulateLightCell(nx + s1Off.x, ny + s1Off.y, nz + s1Off.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!s2Solid)
            AccumulateLightCell(nx + s2Off.x, ny + s2Off.y, nz + s2Off.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!cSolid && !(s1Solid && s2Solid))
            AccumulateLightCell(nx + cOff.x, ny + cOff.y, nz + cOff.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);

        if (count == 0)
        {
            outR = outG = outB = 0f;
            return;
        }

        float inv = 1f / (15f * count);
        outR = sumR * inv;
        outG = sumG * inv;
        outB = sumB * inv;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AccumulateLightCell(
        int lx, int ly, int lz,
        int pad, int vx, int h, int vz,
        byte[] lightR, byte[] lightG, byte[] lightB,
        ref float sumR, ref float sumG, ref float sumB, ref int count)
    {
        int ix = lx + pad;
        int iz = lz + pad;
        if ((uint)ix >= (uint)vx || (uint)ly >= (uint)h || (uint)iz >= (uint)vz) return;

        int idx = (ix * vz + iz) * h + ly;
        sumR += lightR[idx];
        sumG += lightG[idx];
        sumB += lightB[idx];
        count++;
    }

    // ── Legacy fallback sampler ───────────────────────────────────────────────

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte SampleLegacy(
        VoxelChunkData         chunk,
        IChunkNeighbourSampler sampler,
        int lx, int ly, int lz,
        VoxelWorldSettings     settings)
    {
        if ((uint)ly >= (uint)chunk.Height) return 0;

        if ((uint)lx < (uint)chunk.Width && (uint)lz < (uint)chunk.Width)
            return chunk.GetBlockUnchecked(lx, ly, lz);

        if (sampler == null) return 0;

        int wx = chunk.WorldOriginX + lx;
        int wy = settings.LocalYToWorld(ly);
        int wz = chunk.WorldOriginZ + lz;
        return sampler.GetBlockAt(wx, wy, wz);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  MeshData  — Plain data struct, no Unity API during construction.
//  Built off-thread into pooled buffers; call ApplyToMesh() on the main thread,
//  then return MeshData.Buffers to MeshBuilderBufferPool.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct MeshData
{
    public readonly List<Vector3>      Vertices;
    public readonly List<Vector3>      Normals;
    public readonly List<int>          SolidTriangles;
    public readonly List<int>          WaterTriangles;
    public readonly List<Vector2>      UVs;
    public readonly List<Color>        Colors;
    public readonly List<Vector4>      LightUVs;
    public readonly List<Vector3>      ColliderVertices;
    public readonly List<int>          ColliderTriangles;
    public readonly Bounds             Bounds;
    public readonly bool               HasColliderData;
    public readonly MeshBuilderBuffers Buffers;

    public MeshData(
        List<Vector3> v, List<Vector3> n, List<int> solidTri, List<int> waterTri,
        List<Vector2> u, List<Color> c, List<Vector3> colV, List<int> colT,
        List<Vector4> lightUVs, Bounds bounds, bool hasColliderData, MeshBuilderBuffers buffers)
    {
        Vertices          = v;
        Normals           = n;
        SolidTriangles    = solidTri;
        WaterTriangles    = waterTri;
        UVs               = u;
        Colors            = c;
        LightUVs          = lightUVs;
        ColliderVertices  = colV;
        ColliderTriangles = colT;
        Bounds            = bounds;
        HasColliderData   = hasColliderData;
        Buffers           = buffers;
    }

    public bool IsEmpty             => Vertices == null || Vertices.Count == 0;
    public bool HasWater            => WaterTriangles != null && WaterTriangles.Count > 0;
    public bool HasSolid            => SolidTriangles != null && SolidTriangles.Count > 0;
    public bool HasSeparateCollider => ColliderVertices != null && ColliderVertices.Count > 0;

    /// <summary>Pushes the data into a Unity Mesh with explicit normals and bounds (no RecalculateNormals).</summary>
    public void ApplyToMesh(Mesh mesh)
    {
        mesh.Clear(keepVertexLayout: true);
        if (IsEmpty) return;

        mesh.indexFormat = Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;

        mesh.SetVertices(Vertices);
        if (Normals != null && Normals.Count == Vertices.Count)
            mesh.SetNormals(Normals);
        mesh.SetUVs(0, UVs);
        if (LightUVs != null && LightUVs.Count > 0)
            mesh.SetUVs(1, LightUVs);
        if (Colors != null && Colors.Count > 0)
            mesh.SetColors(Colors);

        if (HasWater && HasSolid)
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(SolidTriangles, 0, calculateBounds: false);
            mesh.SetTriangles(WaterTriangles, 1, calculateBounds: false);
        }
        else if (HasWater)
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(Array.Empty<int>(), 0, calculateBounds: false);
            mesh.SetTriangles(WaterTriangles, 1, calculateBounds: false);
        }
        else
        {
            mesh.subMeshCount = 1;
            mesh.SetTriangles(SolidTriangles, 0, calculateBounds: false);
        }

        if (Normals == null || Normals.Count != Vertices.Count)
            mesh.RecalculateNormals();

        mesh.bounds = Bounds;
    }

    /// <summary>Pushes solid-only collider data into a Unity Mesh. Call on the main thread only.</summary>
    public void ApplyToColliderMesh(Mesh colMesh)
    {
        colMesh.Clear(keepVertexLayout: true);
        if (ColliderVertices == null || ColliderVertices.Count == 0) return;

        colMesh.indexFormat = ColliderVertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        colMesh.SetVertices(ColliderVertices);
        colMesh.SetTriangles(ColliderTriangles, 0, calculateBounds: false);
        colMesh.bounds = Bounds;
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  IChunkNeighbourSampler  — Abstraction that lets the mesh builder query
//  block data from neighbouring chunks without knowing about the chunk manager.
// ─────────────────────────────────────────────────────────────────────────────

public interface IChunkNeighbourSampler
{
    /// <summary>Returns the block id at world-space block coordinate (wx, wy, wz).</summary>
    byte GetBlockAt(int wx, int wy, int wz);
}
