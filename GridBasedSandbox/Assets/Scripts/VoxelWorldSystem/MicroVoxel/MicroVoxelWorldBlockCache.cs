using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelWorldBlockCache — Pre-compiled runtime templates for static custom
//  micro-voxel world blocks (slabs, stairs, anvils, props).
//
//  Provides exact 4-way Y-rotation (0°, 90°, 180°, 270°), outer-face neighbor
//  culling, RGB Backrooms block lighting sampling, and greedy collider box
//  stamping into 16×16×16 subchunk meshes with zero per-block GameObjects.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class MicroVoxelBlockTemplate
{
    public byte                      BlockId;
    public MicroVoxelCompiledMeshData VisualData;
    public List<Bounds>              ColliderBoxes;
    public byte                      BaseFaceOcclusionMask;
    public bool                      Supports4WayRotation;
    public bool                      IsEmissive;
    public bool                      HasSelectiveEmissive;
}

public sealed class MicroVoxelWorldBlockCache
{
    private readonly MicroVoxelBlockTemplate[] _templates = new MicroVoxelBlockTemplate[256];
    public bool HasAnyCustomBlocks { get; private set; }

    public MicroVoxelWorldBlockCache(VoxelBlockRegistry registry)
    {
        Rebuild(registry);
    }

    public void Rebuild(VoxelBlockRegistry registry)
    {
        for (int i = 0; i < 256; i++) _templates[i] = null;
        HasAnyCustomBlocks = false;
        if (registry == null) return;

        var list = registry.RegisteredBlocks;
        for (int i = 0; i < list.Count; i++)
        {
            VoxelBlockType def = list[i];
            if (def == null || def.blockId == 0 || !def.IsCustomMesh) continue;

            MicroVoxelModelAsset model = def.microVoxelModel;
            model.EnsureValid();

            // Static world blocks always compile in VertexColors mode into [0, 1]^3
            // so every custom block shares ONE BRG material with zero texture switching.
            MicroVoxelTextureMode prevMode = model.textureMode;
            model.textureMode = MicroVoxelTextureMode.VertexColors;
            MicroVoxelCompiledModel compiled = MicroVoxelMeshCompiler.CompileCombined(
                model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);
            model.textureMode = prevMode;

            if (compiled.Parts.Count == 0) continue;

            List<Bounds> boxes = MicroVoxelColliderGenerator.GenerateCombinedBoxes(
                model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);

            _templates[def.blockId] = new MicroVoxelBlockTemplate
            {
                BlockId               = def.blockId,
                VisualData            = compiled.Parts[0],
                ColliderBoxes         = boxes,
                BaseFaceOcclusionMask = compiled.CombinedFaceOcclusionMask,
                Supports4WayRotation  = def.supports4WayRotation,
                IsEmissive            = def.isEmissive,
                HasSelectiveEmissive  = compiled.Parts[0].HasSelectiveEmissiveFaces
            };
            HasAnyCustomBlocks = true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MicroVoxelBlockTemplate GetTemplate(byte blockId) => _templates[blockId];

    // ── 4-Way Y-Rotation Math (Matches Unity Quaternion.Euler(0, rotY*90, 0)) ─

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int RotateFaceDirY(int faceDir, int rotY)
    {
        if (faceDir < 2 || (rotY & 3) == 0) return faceDir;
        int r = rotY & 3;
        return r switch
        {
            // +90° Y: +Z(2)->+X(5)->-Z(3)->-X(4)->+Z(2)
            1 => faceDir switch { 2 => 5, 5 => 3, 3 => 4, _ => 2 },
            // 180° Y: +Z(2)<->-Z(3), -X(4)<->+X(5)
            2 => faceDir switch { 2 => 3, 3 => 2, 4 => 5, _ => 4 },
            // 270° Y: +Z(2)->-X(4)->-Z(3)->+X(5)->+Z(2)
            _ => faceDir switch { 2 => 4, 4 => 3, 3 => 5, _ => 2 }
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte RotateOcclusionMaskY(byte baseMask, int rotY)
    {
        int r = rotY & 3;
        if (r == 0 || baseMask == 0 || baseMask == 0x3F) return baseMask;

        byte outMask = (byte)(baseMask & 0x03); // +Y and -Y unchanged
        for (int f = 2; f < 6; f++)
        {
            if ((baseMask & (1 << f)) != 0)
                outMask |= (byte)(1 << RotateFaceDirY(f, r));
        }
        return outMask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 RotateBlockLocalPosY(Vector3 p, int rotY)
    {
        return (rotY & 3) switch
        {
            1 => new Vector3(p.z, p.y, 1f - p.x),
            2 => new Vector3(1f - p.x, p.y, 1f - p.z),
            3 => new Vector3(1f - p.z, p.y, p.x),
            _ => p
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 RotateNormalY(Vector3 n, int rotY)
    {
        return (rotY & 3) switch
        {
            1 => new Vector3(n.z, n.y, -n.x),
            2 => new Vector3(-n.x, n.y, -n.z),
            3 => new Vector3(-n.z, n.y, n.x),
            _ => n
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Bounds RotateBlockBoundsY(Bounds b, int rotY)
    {
        int r = rotY & 3;
        if (r == 0) return b;
        Vector3 c = RotateBlockLocalPosY(b.center, r);
        Vector3 s = (r == 1 || r == 3) ? new Vector3(b.size.z, b.size.y, b.size.x) : b.size;
        return new Bounds(c, s);
    }

    /// <summary>
    /// Computes the cardinal 4-way Y rotation (0..3) from a horizontal camera look direction
    /// so authored +Z faces away from the player (e.g., stairs ascend forward).
    /// </summary>
    public static byte ForwardToCardinalRotY(Vector3 forward)
    {
        if (Mathf.Abs(forward.z) >= Mathf.Abs(forward.x))
            return forward.z >= 0f ? (byte)0 : (byte)2;
        return forward.x >= 0f ? (byte)1 : (byte)3;
    }

    // ── Subchunk Secondary Mesh + Collider Stamper (Called by VoxelSubchunkEngine) ─

    public void BuildSubchunkCustomGeometry(
        NativeArray<byte> paddedBlocks,
        NativeArray<byte> paddedRotations,
        bool hasRotations,
        NativeArray<BurstBlockMeta> blockMeta,
        bool hasBlockLight,
        NativeArray<byte> paddedLightR,
        NativeArray<byte> paddedLightG,
        NativeArray<byte> paddedLightB,
        bool buildCollider,
        List<Vector3> outVerts,
        List<Vector3> outNormals,
        List<Color32> outColors,
        List<Vector2> outUVs,
        List<Vector4> outLightUVs,
        List<int>     outIndices,
        NativeList<float3> outColVerts,
        NativeList<int>    outColIndices,
        out Bounds localBounds)
    {
        outVerts.Clear();
        outNormals.Clear();
        outColors.Clear();
        outUVs.Clear();
        outLightUVs.Clear();
        outIndices.Clear();

        const int SIZE   = 16;
        const int PADDED = 18;

        Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

        for (int lx = 0; lx < SIZE; lx++)
        {
            int px = lx + 1;
            for (int lz = 0; lz < SIZE; lz++)
            {
                int pz = lz + 1;
                int colBase = (px * PADDED + pz) * PADDED;

                for (int ly = 0; ly < SIZE; ly++)
                {
                    int py = ly + 1;
                    byte id = paddedBlocks[colBase + py];
                    if (id == 0) continue;

                    MicroVoxelBlockTemplate tpl = _templates[id];
                    if (tpl == null) continue;

                    byte rotY = (hasRotations && tpl.Supports4WayRotation)
                        ? (byte)(paddedRotations[colBase + py] & 3)
                        : (byte)0;

                    // Compute 6-bit mask of world neighbors that completely occlude each outer face
                    byte neighborFullMask = 0;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px, py + 1, pz, 0)) neighborFullMask |= 1 << 0;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px, py - 1, pz, 1)) neighborFullMask |= 1 << 1;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px, py, pz + 1, 2)) neighborFullMask |= 1 << 2;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px, py, pz - 1, 3)) neighborFullMask |= 1 << 3;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px - 1, py, pz, 4)) neighborFullMask |= 1 << 4;
                    if (DoesNeighborOcclude(paddedBlocks, paddedRotations, hasRotations, blockMeta, px + 1, py, pz, 5)) neighborFullMask |= 1 << 5;

                    // Sample RGB block light at this cell (needed for non-emissive blocks AND selective-emissive housings!)
                    float lr = 0f, lg = 0f, lb = 0f;
                    if (hasBlockLight && (!tpl.IsEmissive || tpl.HasSelectiveEmissive))
                    {
                        SampleBlockLightRGB(paddedLightR, paddedLightG, paddedLightB, px, py, pz, out lr, out lg, out lb);
                    }

                    Vector3 blockOrigin = new Vector3(lx, ly, lz);
                    StampVisualTemplate(
                        tpl, blockOrigin, rotY, neighborFullMask, lr, lg, lb,
                        outVerts, outNormals, outColors, outUVs, outLightUVs, outIndices,
                        ref bMin, ref bMax);

                    if (buildCollider && tpl.ColliderBoxes != null)
                        StampColliderTemplateNative(tpl.ColliderBoxes, blockOrigin, rotY, outColVerts, outColIndices);
                }
            }
        }

        localBounds = outVerts.Count > 0
            ? new Bounds((bMin + bMax) * 0.5f, bMax - bMin)
            : new Bounds(Vector3.zero, Vector3.zero);
    }

    public static void StampVisualTemplate(
        MicroVoxelBlockTemplate tpl,
        Vector3 blockOrigin,
        byte rotY,
        byte neighborFullMask,
        float lr, float lg, float lb,
        List<Vector3> outVerts,
        List<Vector3> outNormals,
        List<Color32> outColors,
        List<Vector2> outUVs,
        List<Vector4> outLightUVs,
        List<int>     outIndices,
        ref Vector3 bMin, ref Vector3 bMax)
    {
        MicroVoxelCompiledMeshData vd = tpl.VisualData;
        if (vd == null || vd.QuadCount == 0) return;

        int quadCount = vd.QuadCount;
        bool wholeBlockEmissive = tpl.IsEmissive && !tpl.HasSelectiveEmissive;
        bool selectiveEmissive  = tpl.HasSelectiveEmissive;

        for (int q = 0; q < quadCount; q++)
        {
            byte outerFace = vd.QuadOuterFace[q];
            if (outerFace < 6)
            {
                int worldFace = RotateFaceDirY(outerFace, rotY);
                if ((neighborFullMask & (1 << worldFace)) != 0)
                    continue; // Flush outer micro-voxel quad hidden against solid neighbor block!
            }

            int srcV = q * 4;
            int dstV = outVerts.Count;

            for (int c = 0; c < 4; c++)
            {
                Vector3 pos = RotateBlockLocalPosY(vd.Positions[srcV + c], rotY) + blockOrigin;
                Vector3 nrm = RotateNormalY(vd.Normals[srcV + c], rotY);

                bMin = Vector3.Min(bMin, pos);
                bMax = Vector3.Max(bMax, pos);

                outVerts.Add(pos);
                outNormals.Add(nrm);
                outColors.Add(vd.Colors[srcV + c]);
                outUVs.Add(vd.UVs[srcV + c]);

                float srcAlpha = vd.LightUVs[srcV + c].w;
                bool vertSelfLit = wholeBlockEmissive || (selectiveEmissive && srcAlpha > 1.5f);
                if (vertSelfLit)
                    outLightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
                else
                    outLightUVs.Add(new Vector4(lr, lg, lb, srcAlpha));
            }

            int srcIdx = q * 6;
            for (int k = 0; k < 6; k++)
                outIndices.Add(dstV + (vd.Indices[srcIdx + k] - srcV));
        }
    }

    public static void StampColliderTemplateNative(
        List<Bounds> boxes, Vector3 blockOrigin, byte rotY,
        NativeList<float3> outVerts, NativeList<int> outIndices)
    {
        for (int i = 0; i < boxes.Count; i++)
        {
            Bounds b = RotateBlockBoundsY(boxes[i], rotY);
            float3 min = (float3)(b.min + blockOrigin);
            float3 max = (float3)(b.max + blockOrigin);

            int v0 = outVerts.Length;
            outVerts.Add(new float3(min.x, min.y, min.z));
            outVerts.Add(new float3(max.x, min.y, min.z));
            outVerts.Add(new float3(max.x, max.y, min.z));
            outVerts.Add(new float3(min.x, max.y, min.z));
            outVerts.Add(new float3(min.x, min.y, max.z));
            outVerts.Add(new float3(max.x, min.y, max.z));
            outVerts.Add(new float3(max.x, max.y, max.z));
            outVerts.Add(new float3(min.x, max.y, max.z));

            AddQuadNative(outIndices, v0 + 0, v0 + 3, v0 + 2, v0 + 1); // -Z
            AddQuadNative(outIndices, v0 + 5, v0 + 6, v0 + 7, v0 + 4); // +Z
            AddQuadNative(outIndices, v0 + 4, v0 + 7, v0 + 3, v0 + 0); // -X
            AddQuadNative(outIndices, v0 + 1, v0 + 2, v0 + 6, v0 + 5); // +X
            AddQuadNative(outIndices, v0 + 3, v0 + 7, v0 + 6, v0 + 2); // +Y
            AddQuadNative(outIndices, v0 + 4, v0 + 0, v0 + 1, v0 + 5); // -Y
        }
    }

    private static void AddQuadNative(NativeList<int> idx, int a, int b, int c, int d)
    {
        idx.Add(a); idx.Add(b); idx.Add(c);
        idx.Add(a); idx.Add(c); idx.Add(d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DoesNeighborOcclude(
        NativeArray<byte> paddedBlocks,
        NativeArray<byte> paddedRotations,
        bool hasRotations,
        NativeArray<BurstBlockMeta> blockMeta,
        int nx, int ny, int nz, int myFaceDir)
    {
        const int PADDED = 18;
        int idx = (nx * PADDED + nz) * PADDED + ny;
        byte nbId = paddedBlocks[idx];
        if (nbId == 0) return false;

        BurstBlockMeta nbMeta = blockMeta[nbId];
        if (!nbMeta.Exists || !nbMeta.IsSolid || nbMeta.IsTransparent || nbMeta.IsCutout) return false;
        if (!nbMeta.IsCustomMesh) return true;

        byte mask = nbMeta.FaceOcclusionMask;
        if (mask == 0) return false;
        if (hasRotations && mask != 0x3F)
            mask = RotateOcclusionMaskY(mask, paddedRotations[idx]);

        return (mask & (1 << (myFaceDir ^ 1))) != 0;
    }

    private static void SampleBlockLightRGB(
        NativeArray<byte> rArr, NativeArray<byte> gArr, NativeArray<byte> bArr,
        int px, int py, int pz, out float lr, out float lg, out float lb)
    {
        const int PADDED = 18;
        int idx = (px * PADDED + pz) * PADDED + py;
        int r = rArr[idx], g = gArr[idx], b = bArr[idx];

        // If custom block cell itself didn't hold light (e.g. full-face custom cube), take max of 6 neighbors
        if ((r | g | b) == 0)
        {
            int[] dx = { 0, 0, 0, 0, -1, 1 };
            int[] dy = { 1, -1, 0, 0, 0, 0 };
            int[] dz = { 0, 0, 1, -1, 0, 0 };
            for (int f = 0; f < 6; f++)
            {
                int nIdx = ((px + dx[f]) * PADDED + (pz + dz[f])) * PADDED + (py + dy[f]);
                if (rArr[nIdx] > r) r = rArr[nIdx];
                if (gArr[nIdx] > g) g = gArr[nIdx];
                if (bArr[nIdx] > b) b = bArr[nIdx];
            }
        }

        const float inv15 = 1f / 15f;
        lr = r * inv15;
        lg = g * inv15;
        lb = b * inv15;
    }
}
