using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelMeshCompiler — Pure C# zero-internal-face binary/greedy mesher
//  for MicroVoxelPart and MicroVoxelModelAsset.
//
//  • Emits faces ONLY where a solid micro-voxel borders an empty cell (0) or
//    the outer [0..resolution-1] boundary — strictly ZERO internal faces.
//  • Runs axis-constancy-aware 2D greedy rectangle merging per slice:
//      - VertexColors mode: merges coplanar faces with matching color & AO.
//      - BakedPointTexture mode: merges coplanar faces across different colors
//        (matching AO only) and delegates pixel packing to MicroVoxelTextureBaker.
//  • Records per-quad outer-boundary face tags (0..5 or 255=interior) so Phase 3
//    world subchunks can cull flush outer micro-voxel faces against solid neighbors.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class MicroVoxelCompiledMeshData
{
    public string        PartName;
    public int           PartId;
    public int           ParentPartId;
    public Vector3       PivotInModelUnits; // pivot / resolution in [0..1]
    public int           SolidVoxelCount;
    public int           QuadCount;
    public byte          FaceOcclusionMask;
    /// <summary>True when at least one palette color on the source model was flagged emissive (selective per-face self-lit).</summary>
    public bool          HasSelectiveEmissiveFaces;

    public List<Vector3> Positions = new(256);
    public List<Vector3> Normals   = new(256);
    public List<Color32> Colors    = new(256);
    public List<Vector2> UVs       = new(256);
    /// <summary>rgb = baked block light (0 for standalone), a = directional faceShade * microAO.</summary>
    public List<Vector4> LightUVs  = new(256);
    public List<int>     Indices   = new(384);
    /// <summary>Per-quad (count == QuadCount): 0..5 if flush on outer [0..1] block face, else 255.</summary>
    public List<byte>    QuadOuterFace = new(64);

    public Bounds LocalBounds;

    public int VertexCount   => Positions.Count;
    public int TriangleCount => Indices.Count / 3;

    public Mesh BuildUnityMesh(string meshName = null)
    {
        var mesh = new Mesh
        {
            name        = string.IsNullOrEmpty(meshName) ? (PartName ?? "MicroVoxelMesh") : meshName,
            indexFormat = Positions.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
        };
        ApplyToMesh(mesh);
        return mesh;
    }

    public void ApplyToMesh(Mesh mesh)
    {
        if (mesh == null) return;
        mesh.Clear();
        if (Positions.Count == 0 || Indices.Count == 0)
        {
            mesh.bounds = new Bounds(Vector3.zero, Vector3.zero);
            return;
        }

        mesh.indexFormat = Positions.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(Positions);
        mesh.SetNormals(Normals);
        mesh.SetColors(Colors);
        mesh.SetUVs(0, UVs);
        mesh.SetUVs(1, LightUVs);
        mesh.SetTriangles(Indices, 0, calculateBounds: false);
        mesh.bounds = LocalBounds;
    }
}

public sealed class MicroVoxelCompiledModel
{
    public List<MicroVoxelCompiledMeshData> Parts = new();
    public Texture2D                        BakedAtlas;
    public int                              BakedAtlasSize;
    public byte                             CombinedFaceOcclusionMask;
    public int                              TotalQuads;
    public int                              TotalTriangles;
    public int                              TotalVertices;
    public int                              TotalSolidVoxels;
}

public static class MicroVoxelMeshCompiler
{
    // Exact directional shade table matching VoxelChunkPacked.shader
    private static readonly float[] FaceShades   = { 1.00f, 0.84f, 0.88f, 0.86f, 0.78f, 0.80f };
    // Subtle micro-voxel AO curve (crisp crevice depth without over-darkening 1/16 steps)
    private static readonly float[] MicroAoCurve = { 0.72f, 0.82f, 0.91f, 1.00f };

    private static readonly Vector3[] FaceNormalVecs =
    {
        Vector3.up,      // 0: +Y
        Vector3.down,    // 1: -Y
        Vector3.forward, // 2: +Z
        Vector3.back,    // 3: -Z
        Vector3.left,    // 4: -X
        Vector3.right    // 5: +X
    };

    private struct SliceCell
    {
        public bool Valid;
        public byte ColorIndex;
        public bool IsEmissive;
        public byte AoPacked;  // ao0 | (ao1<<2) | (ao2<<4) | (ao3<<6)
        public bool CanMergeU;
        public bool CanMergeV;
    }

    // ── Public Entry Points ───────────────────────────────────────────────────

    /// <summary>
    /// Compiles all parts of <paramref name="model"/> combined into ONE single mesh
    /// (used for Static Voxel Blocks and unified static previews).
    /// </summary>
    public static MicroVoxelCompiledModel CompileCombined(
        MicroVoxelModelAsset model,
        MicroVoxelOriginMode originMode = MicroVoxelOriginMode.BlockCornerZeroToOne,
        bool visibleOnly = false)
    {
        model.EnsureValid();
        byte[] grid = model.BuildCombinedGrid(visibleOnly, out Dictionary<int, byte> faceOverrides);

        var result = new MicroVoxelCompiledModel();
        Vector3 originOffset = ComputeOriginOffset(originMode, Vector3.zero, model.resolution);

        var bakedQuads = model.textureMode == MicroVoxelTextureMode.BakedPointTexture
            ? new List<MicroVoxelBakedQuadRect>(128)
            : null;

        var data = CompileGrid(
            grid, faceOverrides, model.resolution, model.palette, model.paletteEmissive,
            model.textureMode, model.enableMicroAO, originOffset,
            partName: model.name, partId: 0, parentPartId: -1, pivotModelUnits: Vector3.zero,
            targetMeshIndex: 0, bakedQuads: bakedQuads);

        result.Parts.Add(data);
        result.CombinedFaceOcclusionMask = data.FaceOcclusionMask;
        result.TotalQuads                = data.QuadCount;
        result.TotalTriangles            = data.TriangleCount;
        result.TotalVertices             = data.VertexCount;
        result.TotalSolidVoxels          = data.SolidVoxelCount;

        if (bakedQuads != null)
        {
            var uvLists = new List<List<Vector2>> { data.UVs };
            result.BakedAtlas = MicroVoxelTextureBaker.BakeAtlas(bakedQuads, uvLists, out int atlasSize);
            result.BakedAtlasSize = atlasSize;
        }

        return result;
    }

    /// <summary>
    /// Compiles each part of <paramref name="model"/> into its own optimized sub-mesh
    /// (sharing one single baked Texture2D atlas when <see cref="MicroVoxelTextureMode.BakedPointTexture"/> is selected).
    /// </summary>
    public static MicroVoxelCompiledModel CompileMultiPart(
        MicroVoxelModelAsset model,
        MicroVoxelOriginMode originMode = MicroVoxelOriginMode.PartPivotLocal,
        bool visibleOnly = false)
    {
        model.EnsureValid();
        int res = model.resolution;

        var result = new MicroVoxelCompiledModel
        {
            CombinedFaceOcclusionMask = model.ComputeFaceOcclusionMask()
        };

        var bakedQuads = model.textureMode == MicroVoxelTextureMode.BakedPointTexture
            ? new List<MicroVoxelBakedQuadRect>(256)
            : null;
        var uvLists = new List<List<Vector2>>(model.parts.Count);

        for (int i = 0; i < model.parts.Count; i++)
        {
            var part = model.parts[i];
            if (part == null || (visibleOnly && !part.visible)) continue;
            part.EnsureStorage(res);

            Dictionary<int, byte> overrides = BuildPartOverrideMap(part);
            Vector3 originOffset = ComputeOriginOffset(originMode, part.pivot, res);

            var data = CompileGrid(
                part.voxels, overrides, res, model.palette, model.paletteEmissive,
                model.textureMode, model.enableMicroAO, originOffset,
                partName: part.partName,
                partId: part.partId,
                parentPartId: part.parentPartId,
                pivotModelUnits: part.pivot / res,
                targetMeshIndex: result.Parts.Count,
                bakedQuads: bakedQuads);

            result.Parts.Add(data);
            uvLists.Add(data.UVs);
            result.TotalQuads       += data.QuadCount;
            result.TotalTriangles   += data.TriangleCount;
            result.TotalVertices    += data.VertexCount;
            result.TotalSolidVoxels += data.SolidVoxelCount;
        }

        if (bakedQuads != null && uvLists.Count > 0)
        {
            result.BakedAtlas     = MicroVoxelTextureBaker.BakeAtlas(bakedQuads, uvLists, out int atlasSize);
            result.BakedAtlasSize = atlasSize;
        }

        return result;
    }

    /// <summary>Computes the model-space vertex offset for the chosen origin mode.</summary>
    public static Vector3 ComputeOriginOffset(MicroVoxelOriginMode originMode, Vector3 partPivotSubVoxels, int res)
    {
        return originMode switch
        {
            MicroVoxelOriginMode.EntityBottomCenter => new Vector3(-0.5f, 0f, -0.5f),
            MicroVoxelOriginMode.PartPivotLocal     => -(partPivotSubVoxels / res),
            _                                       => Vector3.zero
        };
    }

    // ── Core Grid Mesher (Internal Face Culling + 2D Greedy Quad Merging) ─────

    private static MicroVoxelCompiledMeshData CompileGrid(
        byte[] grid,
        Dictionary<int, byte> faceOverrides,
        int res,
        List<Color32> palette,
        List<bool> paletteEmissive,
        MicroVoxelTextureMode textureMode,
        bool enableMicroAO,
        Vector3 originOffset,
        string partName,
        int partId,
        int parentPartId,
        Vector3 pivotModelUnits,
        int targetMeshIndex,
        List<MicroVoxelBakedQuadRect> bakedQuads)
    {
        bool hasAnyEmissivePalette = HasAnyEmissive(paletteEmissive, palette != null ? palette.Count : 0);
        var output = new MicroVoxelCompiledMeshData
        {
            PartName                  = partName,
            PartId                    = partId,
            ParentPartId              = parentPartId,
            PivotInModelUnits         = pivotModelUnits,
            FaceOcclusionMask         = MicroVoxelModelAsset.ComputeFaceOcclusionMask(grid, res),
            HasSelectiveEmissiveFaces = hasAnyEmissivePalette
        };

        int solidCount = 0;
        for (int i = 0; i < grid.Length; i++)
            if (grid[i] != 0) solidCount++;
        output.SolidVoxelCount = solidCount;

        if (solidCount == 0)
        {
            output.LocalBounds = new Bounds(originOffset, Vector3.zero);
            return output;
        }

        float invRes = 1f / res;
        bool bakedTexMode = textureMode == MicroVoxelTextureMode.BakedPointTexture && bakedQuads != null;
        var slice = new SliceCell[res * res];

        Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

        // Sweep all 6 face directions: 0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X
        for (int face = 0; face < 6; face++)
        {
            Vector3Int nDir = MicroVoxelOperations.FaceNormals[face];

            for (int d = 0; d < res; d++)
            {
                bool anyInSlice = false;
                Array.Clear(slice, 0, slice.Length);

                for (int v = 0; v < res; v++)
                {
                    int rowBase = v * res;
                    for (int u = 0; u < res; u++)
                    {
                        SliceToVoxel(face, d, u, v, out int vx, out int vy, out int vz);
                        byte baseCol = SampleSolid(grid, res, vx, vy, vz);
                        if (baseCol == 0) continue;

                        // Strict internal face culling: skip if neighbor along face normal is solid
                        int nx = vx + nDir.x;
                        int ny = vy + nDir.y;
                        int nz = vz + nDir.z;
                        if (SampleSolid(grid, res, nx, ny, nz) != 0)
                            continue;

                        byte faceColor = ResolveFaceColor(baseCol, vx, vy, vz, face, res, faceOverrides);
                        bool isEmissiveFace = hasAnyEmissivePalette && IsColorEmissive(paletteEmissive, faceColor);

                        int ao0, ao1, ao2, ao3;
                        if (enableMicroAO && !isEmissiveFace)
                        {
                            ao0 = ComputeCornerAO(grid, res, face, 0, nx, ny, nz);
                            ao1 = ComputeCornerAO(grid, res, face, 1, nx, ny, nz);
                            ao2 = ComputeCornerAO(grid, res, face, 2, nx, ny, nz);
                            ao3 = ComputeCornerAO(grid, res, face, 3, nx, ny, nz);
                        }
                        else
                        {
                            ao0 = ao1 = ao2 = ao3 = 3;
                        }

                        GetCornerUVConstancy(face, ao0, ao1, ao2, ao3, out bool canU, out bool canV);

                        slice[rowBase + u] = new SliceCell
                        {
                            Valid      = true,
                            ColorIndex = faceColor,
                            IsEmissive = isEmissiveFace,
                            AoPacked   = (byte)(ao0 | (ao1 << 2) | (ao2 << 4) | (ao3 << 6)),
                            CanMergeU  = canU,
                            CanMergeV  = canV
                        };
                        anyInSlice = true;
                    }
                }

                if (!anyInSlice) continue;

                // Is this slice flush on the outer [0..1] boundary of the block?
                byte outerBoundaryTag = IsSliceOuterBoundary(face, d, res) ? (byte)face : (byte)255;

                // 2D Greedy Rectangle Merge
                for (int v = 0; v < res; v++)
                {
                    int rowBase = v * res;
                    for (int u = 0; u < res; )
                    {
                        SliceCell start = slice[rowBase + u];
                        if (!start.Valid) { u++; continue; }

                        int w = 1;
                        if (start.CanMergeU)
                        {
                            while (u + w < res && CellsCanMerge(in start, in slice[rowBase + u + w], bakedTexMode))
                                w++;
                        }

                        int h = 1;
                        if (start.CanMergeV)
                        {
                            while (v + h < res)
                            {
                                int nextRow = (v + h) * res;
                                bool rowOk = true;
                                for (int k = 0; k < w; k++)
                                {
                                    if (!CellsCanMerge(in start, in slice[nextRow + u + k], bakedTexMode))
                                    {
                                        rowOk = false;
                                        break;
                                    }
                                }
                                if (!rowOk) break;
                                h++;
                            }
                        }

                        // Capture per-texel colors BEFORE clearing slice when baking a crisp Texture2D
                        Color32[] quadPixels = null;
                        if (bakedTexMode)
                        {
                            quadPixels = new Color32[w * h];
                            for (int dv = 0; dv < h; dv++)
                            {
                                int r = (v + dv) * res + u;
                                int dstR = dv * w;
                                for (int du = 0; du < w; du++)
                                    quadPixels[dstR + du] = ResolvePaletteColor(palette, slice[r + du].ColorIndex);
                            }
                        }

                        // Clear merged rectangle
                        for (int dv = 0; dv < h; dv++)
                        {
                            int r = (v + dv) * res + u;
                            for (int du = 0; du < w; du++)
                                slice[r + du].Valid = false;
                        }

                        EmitQuad(
                            output, face, d, u, v, w, h, invRes, originOffset,
                            in start, palette, bakedTexMode, outerBoundaryTag,
                            targetMeshIndex, quadPixels, bakedQuads,
                            ref bMin, ref bMax);

                        u += w;
                    }
                }
            }
        }

        output.LocalBounds = output.Positions.Count > 0
            ? new Bounds((bMin + bMax) * 0.5f, bMax - bMin)
            : new Bounds(originOffset, Vector3.zero);

        return output;
    }

    private static void EmitQuad(
        MicroVoxelCompiledMeshData output,
        int face, int d, int u, int v, int w, int h,
        float invRes, Vector3 originOffset,
        in SliceCell cell,
        List<Color32> palette,
        bool bakedTexMode,
        byte outerBoundaryTag,
        int targetMeshIndex,
        Color32[] quadPixels,
        List<MicroVoxelBakedQuadRect> bakedQuads,
        ref Vector3 bMin, ref Vector3 bMax)
    {
        ComputeQuadPositions(face, d, u, v, w, h, invRes, originOffset, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3);

        bMin = Vector3.Min(bMin, Vector3.Min(Vector3.Min(p0, p1), Vector3.Min(p2, p3)));
        bMax = Vector3.Max(bMax, Vector3.Max(Vector3.Max(p0, p1), Vector3.Max(p2, p3)));

        Vector3 normal = FaceNormalVecs[face];
        // In BakedPointTexture mode, vertex color stays white so texture carries exact RGB without double-tinting
        Color32 vertColor = bakedTexMode
            ? new Color32(255, 255, 255, 255)
            : ResolvePaletteColor(palette, cell.ColorIndex);

        int ao0 = (cell.AoPacked)      & 3;
        int ao1 = (cell.AoPacked >> 2) & 3;
        int ao2 = (cell.AoPacked >> 4) & 3;
        int ao3 = (cell.AoPacked >> 6) & 3;

        float faceShade = FaceShades[face];
        int baseV = output.Positions.Count;

        output.Positions.Add(p0);
        output.Positions.Add(p1);
        output.Positions.Add(p2);
        output.Positions.Add(p3);

        output.Normals.Add(normal);
        output.Normals.Add(normal);
        output.Normals.Add(normal);
        output.Normals.Add(normal);

        output.Colors.Add(vertColor);
        output.Colors.Add(vertColor);
        output.Colors.Add(vertColor);
        output.Colors.Add(vertColor);

        // Placeholder UVs (overwritten by MicroVoxelTextureBaker when bakedTexMode is true)
        output.UVs.Add(new Vector2(0f, 0f));
        output.UVs.Add(new Vector2(0f, 1f));
        output.UVs.Add(new Vector2(1f, 1f));
        output.UVs.Add(new Vector2(1f, 0f));

        if (cell.IsEmissive)
        {
            // LightUVs.a = 2.0 (> 1.5) triggers self-lit emissive path in VoxelMicroVoxel.shader
            output.LightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
            output.LightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
            output.LightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
            output.LightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
        }
        else
        {
            output.LightUVs.Add(new Vector4(0f, 0f, 0f, faceShade * MicroAoCurve[ao0]));
            output.LightUVs.Add(new Vector4(0f, 0f, 0f, faceShade * MicroAoCurve[ao1]));
            output.LightUVs.Add(new Vector4(0f, 0f, 0f, faceShade * MicroAoCurve[ao2]));
            output.LightUVs.Add(new Vector4(0f, 0f, 0f, faceShade * MicroAoCurve[ao3]));
        }

        // Flip diagonal when needed to eliminate AO interpolation creases
        if (ao0 + ao2 < ao1 + ao3)
        {
            output.Indices.Add(baseV + 1);
            output.Indices.Add(baseV + 2);
            output.Indices.Add(baseV + 3);
            output.Indices.Add(baseV + 1);
            output.Indices.Add(baseV + 3);
            output.Indices.Add(baseV + 0);
        }
        else
        {
            output.Indices.Add(baseV + 0);
            output.Indices.Add(baseV + 1);
            output.Indices.Add(baseV + 2);
            output.Indices.Add(baseV + 0);
            output.Indices.Add(baseV + 2);
            output.Indices.Add(baseV + 3);
        }

        output.QuadOuterFace.Add(outerBoundaryTag);
        output.QuadCount++;

        if (bakedTexMode && bakedQuads != null && quadPixels != null)
        {
            bakedQuads.Add(new MicroVoxelBakedQuadRect
            {
                FaceDir          = face,
                Width            = w,
                Height           = h,
                TargetMeshIndex  = targetMeshIndex,
                FirstVertexIndex = baseV,
                Pixels           = quadPixels
            });
        }
    }

    // ── Exact Coordinate & Winding Helpers (Matches BurstBinaryGreedyMesher) ─

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SliceToVoxel(int face, int d, int u, int v, out int x, out int y, out int z)
    {
        switch (face)
        {
            case 0:
            case 1: // Y slice: u=x, v=z, d=y
                x = u; y = d; z = v; return;
            case 2:
            case 3: // Z slice: u=x, v=y, d=z
                x = u; y = v; z = d; return;
            default: // X slice: u=z, v=y, d=x
                x = d; y = v; z = u; return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSliceOuterBoundary(int face, int d, int res)
    {
        return face switch
        {
            0 => d == res - 1, // +Y
            1 => d == 0,       // -Y
            2 => d == res - 1, // +Z
            3 => d == 0,       // -Z
            4 => d == 0,       // -X
            _ => d == res - 1  // +X
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeQuadPositions(
        int face, int d, int u, int v, int w, int h,
        float invRes, Vector3 offset,
        out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3)
    {
        float u0 = u * invRes;
        float u1 = (u + w) * invRes;
        float v0 = v * invRes;
        float v1 = (v + h) * invRes;

        switch (face)
        {
            case 0: // +Y (u=x, v=z, d=y)
            {
                float y = (d + 1) * invRes;
                p0 = new Vector3(u0, y, v0) + offset;
                p1 = new Vector3(u0, y, v1) + offset;
                p2 = new Vector3(u1, y, v1) + offset;
                p3 = new Vector3(u1, y, v0) + offset;
                return;
            }
            case 1: // -Y (u=x, v=z, d=y)
            {
                float y = d * invRes;
                p0 = new Vector3(u0, y, v0) + offset;
                p1 = new Vector3(u1, y, v0) + offset;
                p2 = new Vector3(u1, y, v1) + offset;
                p3 = new Vector3(u0, y, v1) + offset;
                return;
            }
            case 2: // +Z (u=x, v=y, d=z)
            {
                float z = (d + 1) * invRes;
                p0 = new Vector3(u0, v0, z) + offset;
                p1 = new Vector3(u1, v0, z) + offset;
                p2 = new Vector3(u1, v1, z) + offset;
                p3 = new Vector3(u0, v1, z) + offset;
                return;
            }
            case 3: // -Z (u=x, v=y, d=z)
            {
                float z = d * invRes;
                p0 = new Vector3(u1, v0, z) + offset;
                p1 = new Vector3(u0, v0, z) + offset;
                p2 = new Vector3(u0, v1, z) + offset;
                p3 = new Vector3(u1, v1, z) + offset;
                return;
            }
            case 4: // -X (u=z, v=y, d=x)
            {
                float x = d * invRes;
                p0 = new Vector3(x, v0, u0) + offset;
                p1 = new Vector3(x, v0, u1) + offset;
                p2 = new Vector3(x, v1, u1) + offset;
                p3 = new Vector3(x, v1, u0) + offset;
                return;
            }
            default: // 5: +X (u=z, v=y, d=x)
            {
                float x = (d + 1) * invRes;
                p0 = new Vector3(x, v0, u1) + offset;
                p1 = new Vector3(x, v0, u0) + offset;
                p2 = new Vector3(x, v1, u0) + offset;
                p3 = new Vector3(x, v1, u1) + offset;
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CellsCanMerge(in SliceCell a, in SliceCell b, bool bakedTexMode)
    {
        if (!b.Valid) return false;
        if (a.IsEmissive != b.IsEmissive || a.AoPacked != b.AoPacked || a.CanMergeU != b.CanMergeU || a.CanMergeV != b.CanMergeV)
            return false;
        return bakedTexMode || a.ColorIndex == b.ColorIndex;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetCornerUVConstancy(int face, int ao0, int ao1, int ao2, int ao3, out bool constU, out bool constV)
    {
        if (face == 0)
        {
            constU = (ao0 == ao3) && (ao1 == ao2);
            constV = (ao0 == ao1) && (ao3 == ao2);
        }
        else
        {
            constU = (ao0 == ao1) && (ao3 == ao2);
            constV = (ao0 == ao3) && (ao1 == ao2);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ComputeCornerAO(byte[] grid, int res, int face, int corner, int nx, int ny, int nz)
    {
        GetFaceCornerOffsets(face, corner, out Vector3Int s1, out Vector3Int s2);
        Vector3Int c = s1 + s2;

        bool s1Solid = SampleSolid(grid, res, nx + s1.x, ny + s1.y, nz + s1.z) != 0;
        bool s2Solid = SampleSolid(grid, res, nx + s2.x, ny + s2.y, nz + s2.z) != 0;
        bool cSolid  = SampleSolid(grid, res, nx + c.x,  ny + c.y,  nz + c.z)  != 0;

        return (s1Solid && s2Solid) ? 0 : (3 - ((s1Solid ? 1 : 0) + (s2Solid ? 1 : 0) + (cSolid ? 1 : 0)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetFaceCornerOffsets(int face, int v, out Vector3Int s1, out Vector3Int s2)
    {
        switch (face)
        {
            case 0: // +Y
                s1 = new Vector3Int(v >= 2 ? 1 : -1, 0, 0);
                s2 = new Vector3Int(0, 0, (v == 1 || v == 2) ? 1 : -1);
                return;
            case 1: // -Y
                s1 = new Vector3Int((v == 1 || v == 2) ? 1 : -1, 0, 0);
                s2 = new Vector3Int(0, 0, v >= 2 ? 1 : -1);
                return;
            case 2: // +Z
                s1 = new Vector3Int((v == 1 || v == 2) ? 1 : -1, 0, 0);
                s2 = new Vector3Int(0, v >= 2 ? 1 : -1, 0);
                return;
            case 3: // -Z
                s1 = new Vector3Int((v == 0 || v == 3) ? 1 : -1, 0, 0);
                s2 = new Vector3Int(0, v >= 2 ? 1 : -1, 0);
                return;
            case 4: // -X
                s1 = new Vector3Int(0, v >= 2 ? 1 : -1, 0);
                s2 = new Vector3Int(0, 0, (v == 1 || v == 2) ? 1 : -1);
                return;
            default: // 5 (+X)
                s1 = new Vector3Int(0, v >= 2 ? 1 : -1, 0);
                s2 = new Vector3Int(0, 0, (v == 0 || v == 3) ? 1 : -1);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte SampleSolid(byte[] grid, int res, int x, int y, int z)
    {
        if ((uint)x >= (uint)res || (uint)y >= (uint)res || (uint)z >= (uint)res)
            return 0;
        return grid[(x * res + z) * res + y];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ResolveFaceColor(
        byte baseColor, int x, int y, int z, int faceDir, int res, Dictionary<int, byte> faceOverrides)
    {
        if (faceOverrides != null && faceOverrides.Count > 0)
        {
            int idx = MicroVoxelPart.GetIndex(x, y, z, res);
            if (faceOverrides.TryGetValue(MicroVoxelPart.FaceKey(idx, faceDir), out byte ov) && ov != 0)
                return ov;
        }
        return baseColor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasAnyEmissive(List<bool> paletteEmissive, int paletteCount)
    {
        if (paletteEmissive == null || paletteEmissive.Count <= 1) return false;
        int limit = paletteCount > 0 ? Mathf.Min(paletteEmissive.Count, paletteCount) : paletteEmissive.Count;
        for (int i = 1; i < limit; i++)
            if (paletteEmissive[i]) return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsColorEmissive(List<bool> paletteEmissive, byte idx)
        => idx != 0 && paletteEmissive != null && idx < paletteEmissive.Count && paletteEmissive[idx];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color32 ResolvePaletteColor(List<Color32> palette, byte idx)
    {
        if (palette == null || idx == 0 || idx >= palette.Count)
            return new Color32(255, 0, 255, 255);
        Color32 c = palette[idx];
        c.a = 255;
        return c;
    }

    private static Dictionary<int, byte> BuildPartOverrideMap(MicroVoxelPart part)
    {
        if (part.faceOverrides == null || part.faceOverrides.Count == 0)
            return null;

        var map = new Dictionary<int, byte>(part.faceOverrides.Count);
        for (int i = 0; i < part.faceOverrides.Count; i++)
        {
            var fp = part.faceOverrides[i];
            if (fp.colorIndex != 0 && fp.faceDir < 6)
                map[MicroVoxelPart.FaceKey(fp.voxelIndex, fp.faceDir)] = fp.colorIndex;
        }
        return map;
    }
}
