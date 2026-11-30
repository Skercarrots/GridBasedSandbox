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
    public bool                      HasTopSupportSurface;
    public int                       MultiBlockGroupId;
    /// <summary>Per-quad unrotated face direction (0=+Y,1=-Y,2=+Z,3=-Z,4=-X,5=+X) derived once at Rebuild.</summary>
    public byte[]                    QuadFaceDirs;
    /// <summary>Per-vertex pure internal MicroAO (LightUV.w divided by unrotated FaceShade) so rotated world face shade + contact AO compose cleanly.</summary>
    public float[]                   VertexMicroAO;
}

public sealed class MicroVoxelWorldBlockCache
{
    // Exact directional shade table matching VoxelChunkPacked.shader & MicroVoxelMeshCompiler
    private static readonly float[] FaceShades = { 1.00f, 0.84f, 0.88f, 0.86f, 0.78f, 0.80f };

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

            MicroVoxelCompiledMeshData vd = compiled.Parts[0];
            List<Bounds> boxes = MicroVoxelColliderGenerator.GenerateCombinedBoxes(
                model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);

            PrebakeTemplateShadingMetadata(vd, out byte[] quadFaceDirs, out float[] vertexMicroAO);

            _templates[def.blockId] = new MicroVoxelBlockTemplate
            {
                BlockId               = def.blockId,
                VisualData            = vd,
                ColliderBoxes         = boxes,
                BaseFaceOcclusionMask = compiled.CombinedFaceOcclusionMask,
                Supports4WayRotation  = def.supports4WayRotation,
                IsEmissive            = def.isEmissive,
                HasSelectiveEmissive  = vd.HasSelectiveEmissiveFaces,
                HasTopSupportSurface  = ComputeHasTopSupportSurface(model),
                MultiBlockGroupId     = def.multiBlockTemplate != null ? def.multiBlockTemplate.GetInstanceID() : 0,
                QuadFaceDirs          = quadFaceDirs,
                VertexMicroAO         = vertexMicroAO
            };
            HasAnyCustomBlocks = true;
        }
    }

    private static void PrebakeTemplateShadingMetadata(
        MicroVoxelCompiledMeshData vd, out byte[] quadFaceDirs, out float[] vertexMicroAO)
    {
        int quadCount = vd.QuadCount;
        int vertCount = vd.Positions.Count;
        quadFaceDirs  = new byte[quadCount];
        vertexMicroAO = new float[vertCount];

        for (int q = 0; q < quadCount; q++)
        {
            int srcV = q * 4;
            byte faceDir = NormalToFaceDir(vd.Normals[srcV]);
            quadFaceDirs[q] = faceDir;
            float invFaceShade = 1f / FaceShades[faceDir];

            for (int c = 0; c < 4; c++)
            {
                int v = srcV + c;
                float rawW = vd.LightUVs[v].w;
                if (rawW > 1.5f)
                    vertexMicroAO[v] = 2.0f; // sentinel for self-lit selective emissive vertex
                else if (rawW > 0.001f)
                    vertexMicroAO[v] = Mathf.Clamp(rawW * invFaceShade, 0.45f, 1.0f);
                else
                    vertexMicroAO[v] = 1.0f;
            }
        }
    }

    private static bool ComputeHasTopSupportSurface(MicroVoxelModelAsset model)
    {
        if (model == null) return false;
        int res = model.resolution;
        if (res <= 0) return false;

        byte[] grid = model.BuildCombinedGrid(visibleOnly: false, out _);
        if (grid == null || grid.Length < res * res * res) return false;

        int topY = res - 1;
        int topSolid = 0;
        for (int x = 0; x < res; x++)
        {
            for (int z = 0; z < res; z++)
            {
                if (grid[(x * res + z) * res + topY] != 0)
                    topSolid++;
            }
        }

        return topSolid * 100 >= res * res * 35; // >= 35% solid tabletop coverage at y = res-1
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte NormalToFaceDir(Vector3 n)
    {
        float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
        if (ay >= ax && ay >= az) return n.y >= 0f ? (byte)0 : (byte)1;
        if (az >= ax)             return n.z >= 0f ? (byte)2 : (byte)3;
        return n.x >= 0f ? (byte)5 : (byte)4;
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

                    Vector3 blockOrigin = new Vector3(lx, ly, lz);
                    StampVisualTemplateWorldAware(
                        tpl, blockOrigin, rotY, neighborFullMask,
                        paddedBlocks, blockMeta,
                        hasBlockLight, paddedLightR, paddedLightG, paddedLightB,
                        px, py, pz,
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

    private void StampVisualTemplateWorldAware(
        MicroVoxelBlockTemplate tpl,
        Vector3 blockOrigin,
        byte rotY,
        byte neighborFullMask,
        NativeArray<byte> paddedBlocks,
        NativeArray<BurstBlockMeta> blockMeta,
        bool hasBlockLight,
        NativeArray<byte> paddedLightR,
        NativeArray<byte> paddedLightG,
        NativeArray<byte> paddedLightB,
        int px, int py, int pz,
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
        bool sampleLight        = hasBlockLight && (!tpl.IsEmissive || selectiveEmissive);
        byte[] quadFaceDirs     = tpl.QuadFaceDirs;
        float[] vertexMicroAO   = tpl.VertexMicroAO;
        int selfGroupId         = tpl.MultiBlockGroupId;

        for (int q = 0; q < quadCount; q++)
        {
            byte outerFace = vd.QuadOuterFace[q];
            if (outerFace < 6)
            {
                int cullWorldFace = RotateFaceDirY(outerFace, rotY);
                if ((neighborFullMask & (1 << cullWorldFace)) != 0)
                    continue; // Flush outer micro-voxel quad hidden against solid neighbor block!
            }

            int srcV = q * 4;
            int dstV = outVerts.Count;

            int baseFace       = quadFaceDirs != null ? quadFaceDirs[q] : NormalToFaceDir(vd.Normals[srcV]);
            int worldFace      = RotateFaceDirY(baseFace, rotY);
            float worldFaceShd = FaceShades[worldFace];

            float s0 = 1f, s1 = 1f, s2 = 1f, s3 = 1f;

            for (int c = 0; c < 4; c++)
            {
                int sv = srcV + c;
                Vector3 localPos = RotateBlockLocalPosY(vd.Positions[sv], rotY);
                Vector3 pos      = localPos + blockOrigin;
                Vector3 nrm      = RotateNormalY(vd.Normals[sv], rotY);

                bMin = Vector3.Min(bMin, pos);
                bMax = Vector3.Max(bMax, pos);

                outVerts.Add(pos);
                outNormals.Add(nrm);
                outColors.Add(vd.Colors[sv]);
                outUVs.Add(vd.UVs[sv]);

                float srcAlpha = vd.LightUVs[sv].w;
                bool vertSelfLit = wholeBlockEmissive || (selectiveEmissive && srcAlpha > 1.5f);
                if (vertSelfLit)
                {
                    outLightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
                }
                else
                {
                    float microAO   = vertexMicroAO != null ? vertexMicroAO[sv] : (srcAlpha > 0.001f ? Mathf.Clamp(srcAlpha / FaceShades[baseFace], 0.45f, 1.0f) : 1.0f);
                    float contactAO = ComputeVertexWorldContactAO(paddedBlocks, blockMeta, px, py, pz, selfGroupId, localPos, worldFace);
                    float finalShd  = Mathf.Clamp(worldFaceShd * microAO * contactAO, 0.25f, 1.0f);

                    float lr = 0f, lg = 0f, lb = 0f;
                    if (sampleLight)
                    {
                        SampleTrilinearBlockLightRGB(
                            paddedBlocks, blockMeta,
                            paddedLightR, paddedLightG, paddedLightB,
                            px, py, pz, localPos, nrm,
                            out lr, out lg, out lb);
                    }

                    outLightUVs.Add(new Vector4(lr, lg, lb, finalShd));
                    if (c == 0) s0 = finalShd;
                    else if (c == 1) s1 = finalShd;
                    else if (c == 2) s2 = finalShd;
                    else s3 = finalShd;
                }
            }

            // Flip quad diagonal based on final combined microAO * worldContactAO to eliminate shading creases
            if (!wholeBlockEmissive && (s0 + s2 < s1 + s3))
            {
                outIndices.Add(dstV + 1);
                outIndices.Add(dstV + 2);
                outIndices.Add(dstV + 3);
                outIndices.Add(dstV + 1);
                outIndices.Add(dstV + 3);
                outIndices.Add(dstV + 0);
            }
            else
            {
                outIndices.Add(dstV + 0);
                outIndices.Add(dstV + 1);
                outIndices.Add(dstV + 2);
                outIndices.Add(dstV + 0);
                outIndices.Add(dstV + 2);
                outIndices.Add(dstV + 3);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float GetContactOccluderWeight(
        NativeArray<byte> paddedBlocks,
        NativeArray<BurstBlockMeta> blockMeta,
        int nx, int ny, int nz,
        int oyOffset,
        int selfGroupId)
    {
        const int PADDED = 18;
        byte nbId = paddedBlocks[(nx * PADDED + nz) * PADDED + ny];
        if (nbId == 0) return 0f;

        BurstBlockMeta m = blockMeta[nbId];
        if (!m.Exists || !m.IsSolid || m.IsTransparent || m.IsCutout) return 0f;
        if (!m.IsCustomMesh) return 1.0f;

        MicroVoxelBlockTemplate nbTpl = _templates[nbId];
        if (nbTpl == null) return 0f;
        if (selfGroupId != 0 && nbTpl.MultiBlockGroupId == selfGroupId) return 0f;
        if (nbTpl.BaseFaceOcclusionMask == 0x3F) return 1.0f;
        if (oyOffset == -1 && nbTpl.HasTopSupportSurface) return 0.60f;
        return 0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SmoothFalloff(float dist, float radius)
    {
        if (dist >= radius) return 0f;
        float t = 1f - dist / radius;
        return t * t * (3f - 2f * t);
    }

    private float ComputeVertexWorldContactAO(
        NativeArray<byte> paddedBlocks,
        NativeArray<BurstBlockMeta> blockMeta,
        int px, int py, int pz,
        int selfGroupId,
        Vector3 localPos,
        int worldFace)
    {
        // Determine normal offset, tangent axes, and distances in [0, 1]
        int ndx = 0, ndy = 0, ndz = 0;
        int udx = 0, udy = 0, udz = 0;
        int vdx = 0, vdy = 0, vdz = 0;
        float pu, pv, dFront;

        switch (worldFace)
        {
            case 0: // +Y (u=X, v=Z)
                ndy = 1; udx = 1; vdz = 1;
                pu = localPos.x; pv = localPos.z; dFront = 1f - localPos.y;
                break;
            case 1: // -Y (u=X, v=Z)
                ndy = -1; udx = 1; vdz = 1;
                pu = localPos.x; pv = localPos.z; dFront = localPos.y;
                break;
            case 2: // +Z (u=X, v=Y)
                ndz = 1; udx = 1; vdy = 1;
                pu = localPos.x; pv = localPos.y; dFront = 1f - localPos.z;
                break;
            case 3: // -Z (u=X, v=Y)
                ndz = -1; udx = 1; vdy = 1;
                pu = localPos.x; pv = localPos.y; dFront = localPos.z;
                break;
            case 4: // -X (u=Z, v=Y)
                ndx = -1; udz = 1; vdy = 1;
                pu = localPos.z; pv = localPos.y; dFront = localPos.x;
                break;
            default: // 5: +X (u=Z, v=Y)
                ndx = 1; udz = 1; vdy = 1;
                pu = localPos.z; pv = localPos.y; dFront = 1f - localPos.x;
                break;
        }

        const float R_TAN   = 0.45f;
        const float R_FRONT = 0.35f;

        // Visibility weights ensure only occluders protruding into the vertex's +normal hemisphere cast AO:
        //   sameSliceVis  = 0 when flush at boundary (dFront=0), ramps to 1 when recessed inside cell
        //   frontSliceVis = 1 near outer boundary (dFront<=0.5), fades out when deep inside cell
        float sameSliceVis  = Mathf.Clamp01(dFront * 2.5f);
        float frontSliceVis = Mathf.Clamp01((1f - dFront) * 2.0f);

        // Tangent U proximity (-u or +u)
        int suSign = 0;
        float occU = 0f;
        float fallUNeg = SmoothFalloff(pu, R_TAN);
        float fallUPos = SmoothFalloff(1f - pu, R_TAN);
        if (fallUNeg > 0f || fallUPos > 0f)
        {
            if (fallUNeg >= fallUPos)
            {
                suSign = -1;
                float wSame  = sameSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px - udx, py - udy, pz - udz, -udy, selfGroupId) * sameSliceVis
                    : 0f;
                float wFront = frontSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx - udx, py + ndy - udy, pz + ndz - udz, ndy - udy, selfGroupId) * frontSliceVis
                    : 0f;
                occU = Mathf.Max(wSame, wFront) * fallUNeg;
            }
            else
            {
                suSign = 1;
                float wSame  = sameSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + udx, py + udy, pz + udz, udy, selfGroupId) * sameSliceVis
                    : 0f;
                float wFront = frontSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx + udx, py + ndy + udy, pz + ndz + udz, ndy + udy, selfGroupId) * frontSliceVis
                    : 0f;
                occU = Mathf.Max(wSame, wFront) * fallUPos;
            }
        }

        // Tangent V proximity (-v or +v)
        int svSign = 0;
        float occV = 0f;
        float fallVNeg = SmoothFalloff(pv, R_TAN);
        float fallVPos = SmoothFalloff(1f - pv, R_TAN);
        if (fallVNeg > 0f || fallVPos > 0f)
        {
            if (fallVNeg >= fallVPos)
            {
                svSign = -1;
                float wSame  = sameSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px - vdx, py - vdy, pz - vdz, -vdy, selfGroupId) * sameSliceVis
                    : 0f;
                float wFront = frontSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx - vdx, py + ndy - vdy, pz + ndz - vdz, ndy - vdy, selfGroupId) * frontSliceVis
                    : 0f;
                occV = Mathf.Max(wSame, wFront) * fallVNeg;
            }
            else
            {
                svSign = 1;
                float wSame  = sameSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + vdx, py + vdy, pz + vdz, vdy, selfGroupId) * sameSliceVis
                    : 0f;
                float wFront = frontSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx + vdx, py + ndy + vdy, pz + ndz + vdz, ndy + vdy, selfGroupId) * frontSliceVis
                    : 0f;
                occV = Mathf.Max(wSame, wFront) * fallVPos;
            }
        }

        // Diagonal corner proximity when near both U and V boundaries (e.g. room floor+wall corner)
        float occCorner = 0f;
        if (suSign != 0 && svSign != 0)
        {
            float cornerFall = (suSign < 0 ? fallUNeg : fallUPos) * (svSign < 0 ? fallVNeg : fallVPos);
            if (cornerFall > 0.001f)
            {
                int cx = suSign * udx + svSign * vdx;
                int cy = suSign * udy + svSign * vdy;
                int cz = suSign * udz + svSign * vdz;
                float wSame  = sameSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + cx, py + cy, pz + cz, cy, selfGroupId) * sameSliceVis
                    : 0f;
                float wFront = frontSliceVis > 0.001f
                    ? GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx + cx, py + ndy + cy, pz + ndz + cz, ndy + cy, selfGroupId) * frontSliceVis
                    : 0f;
                occCorner = Mathf.Max(wSame, wFront) * cornerFall;
            }
        }

        // Direct facing-surface proximity (e.g. tight gap behind cabinet against wall, or underside near floor)
        float occFront = 0f;
        float fallFront = SmoothFalloff(dFront, R_FRONT);
        if (fallFront > 0.001f)
        {
            float wDirect = GetContactOccluderWeight(paddedBlocks, blockMeta, px + ndx, py + ndy, pz + ndz, ndy, selfGroupId);
            occFront = wDirect * fallFront;
        }

        float combined = Mathf.Clamp01(occU * 0.72f + occV * 0.72f + occCorner * 0.30f + occFront * 0.60f);
        return 1.0f - 0.44f * combined;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSolidNonEmitter(byte id, NativeArray<BurstBlockMeta> blockMeta)
    {
        if (id == 0) return false;
        BurstBlockMeta m = blockMeta[id];
        return m.Exists && m.IsSolid && !m.IsTransparent && !m.IsCutout && !m.IsCustomMesh && m.LightEmission == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AccumulateLightCorner(
        NativeArray<byte> paddedBlocks, NativeArray<BurstBlockMeta> blockMeta,
        NativeArray<byte> rArr, NativeArray<byte> gArr, NativeArray<byte> bArr,
        int cx, int cy, int cz, float w,
        ref float sumR, ref float sumG, ref float sumB, ref float wSum)
    {
        const int PADDED = 18;
        int idx = (cx * PADDED + cz) * PADDED + cy;
        if (IsSolidNonEmitter(paddedBlocks[idx], blockMeta))
            return;

        sumR += w * rArr[idx];
        sumG += w * gArr[idx];
        sumB += w * bArr[idx];
        wSum += w;
    }

    private static void SampleTrilinearBlockLightRGB(
        NativeArray<byte> paddedBlocks,
        NativeArray<BurstBlockMeta> blockMeta,
        NativeArray<byte> rArr, NativeArray<byte> gArr, NativeArray<byte> bArr,
        int px, int py, int pz,
        Vector3 localPos, Vector3 normal,
        out float lr, out float lg, out float lb)
    {
        // Normal-biased cell-center sample coordinate in padded [0..17] space:
        // gives directional gradients across opposite prop faces and avoids wall-interior bleed.
        float fx = Mathf.Clamp((px + localPos.x + normal.x * 0.25f) - 0.5f, 0f, 16.999f);
        float fy = Mathf.Clamp((py + localPos.y + normal.y * 0.25f) - 0.5f, 0f, 16.999f);
        float fz = Mathf.Clamp((pz + localPos.z + normal.z * 0.25f) - 0.5f, 0f, 16.999f);

        int x0 = (int)fx; float tx = fx - x0; int x1 = x0 + 1;
        int y0 = (int)fy; float ty = fy - y0; int y1 = y0 + 1;
        int z0 = (int)fz; float tz = fz - z0; int z1 = z0 + 1;

        float wx0 = 1f - tx, wx1 = tx;
        float wy0 = 1f - ty, wy1 = ty;
        float wz0 = 1f - tz, wz1 = tz;

        float sumR = 0f, sumG = 0f, sumB = 0f, wSum = 0f;

        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x0, y0, z0, wx0 * wy0 * wz0, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x1, y0, z0, wx1 * wy0 * wz0, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x0, y1, z0, wx0 * wy1 * wz0, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x1, y1, z0, wx1 * wy1 * wz0, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x0, y0, z1, wx0 * wy0 * wz1, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x1, y0, z1, wx1 * wy0 * wz1, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x0, y1, z1, wx0 * wy1 * wz1, ref sumR, ref sumG, ref sumB, ref wSum);
        AccumulateLightCorner(paddedBlocks, blockMeta, rArr, gArr, bArr, x1, y1, z1, wx1 * wy1 * wz1, ref sumR, ref sumG, ref sumB, ref wSum);

        const float inv15 = 1f / 15f;
        if (wSum > 0.0001f)
        {
            float scale = inv15 / wSum;
            lr = sumR * scale;
            lg = sumG * scale;
            lb = sumB * scale;
            return;
        }

        // Zero-GC fallback if all 8 corners are solid non-emitters
        SampleBlockLightRGB(rArr, gArr, bArr, px, py, pz, out lr, out lg, out lb);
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

        // If custom block cell itself didn't hold light (e.g. full-face custom cube), take max of 6 neighbors (zero GC)
        if ((r | g | b) == 0)
        {
            MaxNeighborLight(rArr, gArr, bArr, px, py + 1, pz, ref r, ref g, ref b);
            MaxNeighborLight(rArr, gArr, bArr, px, py - 1, pz, ref r, ref g, ref b);
            MaxNeighborLight(rArr, gArr, bArr, px, py, pz + 1, ref r, ref g, ref b);
            MaxNeighborLight(rArr, gArr, bArr, px, py, pz - 1, ref r, ref g, ref b);
            MaxNeighborLight(rArr, gArr, bArr, px - 1, py, pz, ref r, ref g, ref b);
            MaxNeighborLight(rArr, gArr, bArr, px + 1, py, pz, ref r, ref g, ref b);
        }

        const float inv15 = 1f / 15f;
        lr = r * inv15;
        lg = g * inv15;
        lb = b * inv15;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MaxNeighborLight(
        NativeArray<byte> rArr, NativeArray<byte> gArr, NativeArray<byte> bArr,
        int nx, int ny, int nz, ref int r, ref int g, ref int b)
    {
        const int PADDED = 18;
        int nIdx = (nx * PADDED + nz) * PADDED + ny;
        if (rArr[nIdx] > r) r = rArr[nIdx];
        if (gArr[nIdx] > g) g = gArr[nIdx];
        if (bArr[nIdx] > b) b = bArr[nIdx];
    }
}
