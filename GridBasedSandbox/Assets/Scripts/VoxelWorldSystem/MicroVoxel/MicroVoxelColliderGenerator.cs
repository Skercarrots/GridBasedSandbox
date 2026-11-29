using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelColliderGenerator — Pure runtime 3D greedy box decomposition for
//  micro-voxel grids. Collapses solid sub-voxels into a minimal set of
//  axis-aligned Bounds (for compound BoxColliders on entities or fast baked
//  collider meshes in world subchunks).
// ─────────────────────────────────────────────────────────────────────────────

public static class MicroVoxelColliderGenerator
{
    /// <summary>
    /// Runs 3D greedy box merging over <paramref name="voxels"/> (length res^3)
    /// and appends minimal axis-aligned collider boxes into <paramref name="output"/>.
    /// </summary>
    public static List<Bounds> GenerateGreedyBoxes(
        byte[] voxels,
        int res,
        Vector3 originOffset,
        List<Bounds> output = null)
    {
        output ??= new List<Bounds>(16);
        output.Clear();

        if (voxels == null || voxels.Length < res * res * res)
            return output;

        var visited = new bool[res * res * res];
        float invRes = 1f / res;

        for (int y = 0; y < res; y++)
        for (int z = 0; z < res; z++)
        for (int x = 0; x < res; x++)
        {
            int startIdx = MicroVoxelPart.GetIndex(x, y, z, res);
            if (visited[startIdx] || voxels[startIdx] == 0)
                continue;

            // 1. Expand along +X
            int sizeX = 1;
            while (x + sizeX < res)
            {
                int idx = MicroVoxelPart.GetIndex(x + sizeX, y, z, res);
                if (visited[idx] || voxels[idx] == 0) break;
                sizeX++;
            }

            // 2. Expand along +Z across [x .. x + sizeX - 1]
            int sizeZ = 1;
            while (z + sizeZ < res)
            {
                bool rowOk = true;
                for (int dx = 0; dx < sizeX; dx++)
                {
                    int idx = MicroVoxelPart.GetIndex(x + dx, y, z + sizeZ, res);
                    if (visited[idx] || voxels[idx] == 0) { rowOk = false; break; }
                }
                if (!rowOk) break;
                sizeZ++;
            }

            // 3. Expand along +Y across the [sizeX × sizeZ] footprint
            int sizeY = 1;
            while (y + sizeY < res)
            {
                bool planeOk = true;
                for (int dz = 0; dz < sizeZ && planeOk; dz++)
                for (int dx = 0; dx < sizeX; dx++)
                {
                    int idx = MicroVoxelPart.GetIndex(x + dx, y + sizeY, z + dz, res);
                    if (visited[idx] || voxels[idx] == 0) { planeOk = false; break; }
                }
                if (!planeOk) break;
                sizeY++;
            }

            // Mark entire 3D box visited
            for (int dy = 0; dy < sizeY; dy++)
            for (int dz = 0; dz < sizeZ; dz++)
            for (int dx = 0; dx < sizeX; dx++)
                visited[MicroVoxelPart.GetIndex(x + dx, y + dy, z + dz, res)] = true;

            Vector3 size = new Vector3(sizeX * invRes, sizeY * invRes, sizeZ * invRes);
            Vector3 center = new Vector3(
                (x + sizeX * 0.5f) * invRes,
                (y + sizeY * 0.5f) * invRes,
                (z + sizeZ * 0.5f) * invRes) + originOffset;

            output.Add(new Bounds(center, size));
        }

        return output;
    }

    /// <summary>Generates greedy boxes across the combined occupancy grid of an entire model.</summary>
    public static List<Bounds> GenerateCombinedBoxes(
        MicroVoxelModelAsset model,
        MicroVoxelOriginMode originMode = MicroVoxelOriginMode.BlockCornerZeroToOne,
        bool visibleOnly = false)
    {
        model.EnsureValid();
        byte[] grid = model.BuildCombinedGrid(visibleOnly, out _);
        Vector3 offset = MicroVoxelMeshCompiler.ComputeOriginOffset(originMode, Vector3.zero, model.resolution);
        return GenerateGreedyBoxes(grid, model.resolution, offset);
    }

    /// <summary>Generates greedy boxes for a single part in the requested origin space.</summary>
    public static List<Bounds> GeneratePartBoxes(
        MicroVoxelPart part,
        int res,
        MicroVoxelOriginMode originMode = MicroVoxelOriginMode.PartPivotLocal)
    {
        if (part == null) return new List<Bounds>();
        part.EnsureStorage(res);
        Vector3 offset = MicroVoxelMeshCompiler.ComputeOriginOffset(originMode, part.pivot, res);
        return GenerateGreedyBoxes(part.voxels, res, offset);
    }

    /// <summary>
    /// Appends watertight outward-wound box triangles (8 verts, 36 indices per box)
    /// for use in cooked MeshColliders or subchunk physics mesh merging.
    /// </summary>
    public static void AppendBoxTriangles(
        IReadOnlyList<Bounds> boxes,
        Vector3 worldOffset,
        List<Vector3> outVertices,
        List<int> outIndices)
    {
        if (boxes == null || boxes.Count == 0) return;

        for (int i = 0; i < boxes.Count; i++)
        {
            Bounds b = boxes[i];
            Vector3 min = b.min + worldOffset;
            Vector3 max = b.max + worldOffset;

            int v0 = outVertices.Count;
            outVertices.Add(new Vector3(min.x, min.y, min.z)); // 0
            outVertices.Add(new Vector3(max.x, min.y, min.z)); // 1
            outVertices.Add(new Vector3(max.x, max.y, min.z)); // 2
            outVertices.Add(new Vector3(min.x, max.y, min.z)); // 3
            outVertices.Add(new Vector3(min.x, min.y, max.z)); // 4
            outVertices.Add(new Vector3(max.x, min.y, max.z)); // 5
            outVertices.Add(new Vector3(max.x, max.y, max.z)); // 6
            outVertices.Add(new Vector3(min.x, max.y, max.z)); // 7

            // Outward CW in Unity left-handed space:
            // -Z (0, 3, 2, 1)
            AddQuad(outIndices, v0 + 0, v0 + 3, v0 + 2, v0 + 1);
            // +Z (5, 6, 7, 4)
            AddQuad(outIndices, v0 + 5, v0 + 6, v0 + 7, v0 + 4);
            // -X (4, 7, 3, 0)
            AddQuad(outIndices, v0 + 4, v0 + 7, v0 + 3, v0 + 0);
            // +X (1, 2, 6, 5)
            AddQuad(outIndices, v0 + 1, v0 + 2, v0 + 6, v0 + 5);
            // +Y (3, 7, 6, 2)
            AddQuad(outIndices, v0 + 3, v0 + 7, v0 + 6, v0 + 2);
            // -Y (4, 0, 1, 5)
            AddQuad(outIndices, v0 + 4, v0 + 0, v0 + 1, v0 + 5);
        }
    }

    public static Mesh BuildColliderMesh(IReadOnlyList<Bounds> boxes, string meshName = "MicroVoxelCollider")
    {
        var verts = new List<Vector3>((boxes?.Count ?? 0) * 8);
        var tris  = new List<int>((boxes?.Count ?? 0) * 36);
        AppendBoxTriangles(boxes, Vector3.zero, verts, tris);

        var mesh = new Mesh
        {
            name        = meshName,
            indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
        };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void AddQuad(List<int> indices, int a, int b, int c, int d)
    {
        indices.Add(a); indices.Add(b); indices.Add(c);
        indices.Add(a); indices.Add(c); indices.Add(d);
    }
}
