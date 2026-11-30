using System;
using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelOperations — Pure runtime sculpting, painting, symmetry, flood-fill,
//  transform, and starter-shape operations on MicroVoxelPart / MicroVoxelModelAsset.
//  Zero UnityEditor dependencies so both the EditorWindow and a future in-game
//  UIWindow modeler execute identical deterministic edits.
// ─────────────────────────────────────────────────────────────────────────────

public static class MicroVoxelOperations
{
    public static readonly Vector3Int[] FaceNormals =
    {
        new Vector3Int( 0,  1,  0), // 0: +Y
        new Vector3Int( 0, -1,  0), // 1: -Y
        new Vector3Int( 0,  0,  1), // 2: +Z
        new Vector3Int( 0,  0, -1), // 3: -Z
        new Vector3Int(-1,  0,  0), // 4: -X
        new Vector3Int( 1,  0,  0), // 5: +X
    };

    /// <summary>Converts a cardinal normal to face index 0..5.</summary>
    public static int NormalToFaceDir(Vector3Int n)
    {
        if (n.y > 0) return 0;
        if (n.y < 0) return 1;
        if (n.z > 0) return 2;
        if (n.z < 0) return 3;
        if (n.x < 0) return 4;
        return 5;
    }

    /// <summary>Returns the opposite face index (0↔1, 2↔3, 4↔5).</summary>
    public static int OppositeFace(int faceDir) => faceDir ^ 1;

    /// <summary>Mirrors a face index across the enabled symmetry axes.</summary>
    public static int MirrorFaceDir(int faceDir, bool flipX, bool flipY, bool flipZ)
    {
        Vector3Int n = FaceNormals[Mathf.Clamp(faceDir, 0, 5)];
        if (flipX) n.x = -n.x;
        if (flipY) n.y = -n.y;
        if (flipZ) n.z = -n.z;
        return NormalToFaceDir(n);
    }

    /// <summary>
    /// Collects all unique symmetry-mirrored voxel coordinates for <paramref name="coord"/>
    /// (up to 8 entries when X, Y, and Z mirrors are all enabled).
    /// </summary>
    public static void CollectSymmetryCoords(
        Vector3Int coord, int res, bool mirrorX, bool mirrorY, bool mirrorZ,
        List<(Vector3Int pos, bool fx, bool fy, bool fz)> results)
    {
        results.Clear();
        int max = res - 1;

        for (int mx = 0; mx <= (mirrorX ? 1 : 0); mx++)
        for (int my = 0; my <= (mirrorY ? 1 : 0); my++)
        for (int mz = 0; mz <= (mirrorZ ? 1 : 0); mz++)
        {
            bool fx = mx == 1;
            bool fy = my == 1;
            bool fz = mz == 1;
            var p = new Vector3Int(
                fx ? (max - coord.x) : coord.x,
                fy ? (max - coord.y) : coord.y,
                fz ? (max - coord.z) : coord.z);

            if ((uint)p.x >= (uint)res || (uint)p.y >= (uint)res || (uint)p.z >= (uint)res)
                continue;

            bool dup = false;
            for (int i = 0; i < results.Count; i++)
            {
                if (results[i].pos == p) { dup = true; break; }
            }
            if (!dup) results.Add((p, fx, fy, fz));
        }
    }

    /// <summary>Applies an N×N×N cubic brush centered on <paramref name="center"/> with optional symmetry.</summary>
    public static bool ApplyVoxelBrush(
        MicroVoxelPart part, int res, Vector3Int center, int brushSize, byte colorIndex,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        int halfMin = -(brushSize - 1) / 2;
        int halfMax = brushSize / 2;
        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int dx = halfMin; dx <= halfMax; dx++)
        for (int dy = halfMin; dy <= halfMax; dy++)
        for (int dz = halfMin; dz <= halfMax; dz++)
        {
            var c = new Vector3Int(center.x + dx, center.y + dy, center.z + dz);
            if ((uint)c.x >= (uint)res || (uint)c.y >= (uint)res || (uint)c.z >= (uint)res)
                continue;

            CollectSymmetryCoords(c, res, mirrorX, mirrorY, mirrorZ, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var p = sym[i].pos;
                if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                    changed = true;
            }
        }

        return changed;
    }

    /// <summary>Fills or carves (colorIndex == 0) an inclusive axis-aligned box with optional symmetry.</summary>
    public static bool FillBox(
        MicroVoxelPart part, int res, Vector3Int a, Vector3Int b, byte colorIndex,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        {
            CollectSymmetryCoords(new Vector3Int(x, y, z), res, mirrorX, mirrorY, mirrorZ, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var p = sym[i].pos;
                if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                    changed = true;
            }
        }

        return changed;
    }

    // ── Geometric CSG Primitives (Code/Recipe Authoring & Future In-Game Tools) ─

    /// <summary>Direction toward which a wedge/ramp rises in Y.</summary>
    public enum WedgeSlopeDir
    {
        PlusZ  = 0,
        MinusZ = 1,
        PlusX  = 2,
        MinusX = 3
    }

    /// <summary>
    /// Fills or carves (colorIndex == 0) the 12 wireframe edges of an inclusive box [a..b]
    /// with edge cross-section <paramref name="thickness"/> (useful for frames, tables, cages, lanterns).
    /// </summary>
    public static bool FillFrame(
        MicroVoxelPart part, int res, Vector3Int a, Vector3Int b, int thickness, byte colorIndex,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        int t = Mathf.Max(1, thickness);
        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        {
            bool onX = (x - minX) < t || (maxX - x) < t;
            for (int y = minY; y <= maxY; y++)
            {
                bool onY = (y - minY) < t || (maxY - y) < t;
                for (int z = minZ; z <= maxZ; z++)
                {
                    bool onZ = (z - minZ) < t || (maxZ - z) < t;
                    // On an edge iff at least 2 of the 3 axes are within thickness of a boundary face
                    int edgeHits = (onX ? 1 : 0) + (onY ? 1 : 0) + (onZ ? 1 : 0);
                    if (edgeHits < 2) continue;

                    CollectSymmetryCoords(new Vector3Int(x, y, z), res, mirrorX, mirrorY, mirrorZ, sym);
                    for (int i = 0; i < sym.Count; i++)
                    {
                        var p = sym[i].pos;
                        if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                            changed = true;
                    }
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Fills or carves an axis-aligned cylinder (axis: 0=X, 1=Y, 2=Z).
    /// <paramref name="centerPerp"/> is in continuous [0..res] sub-voxel units (e.g. (8, 8) is exact center of 16³):
    ///   axis=0 (X): centerPerp = (y, z)
    ///   axis=1 (Y): centerPerp = (x, z)
    ///   axis=2 (Z): centerPerp = (x, y)
    /// </summary>
    public static bool FillCylinder(
        MicroVoxelPart part, int res, int axis, Vector2 centerPerp, float radius,
        int axisMin, int axisMax, byte colorIndex, bool hollow,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null || radius <= 0f) return false;
        part.EnsureStorage(res);

        int aMin = Mathf.Clamp(Mathf.Min(axisMin, axisMax), 0, res - 1);
        int aMax = Mathf.Clamp(Mathf.Max(axisMin, axisMax), 0, res - 1);
        float rSq = radius * radius;
        float innerR = Mathf.Max(0f, radius - 1f);
        float innerRSq = innerR * innerR;

        int uMin = Mathf.Clamp(Mathf.FloorToInt(centerPerp.x - radius), 0, res - 1);
        int uMax = Mathf.Clamp(Mathf.CeilToInt(centerPerp.x + radius), 0, res - 1);
        int vMin = Mathf.Clamp(Mathf.FloorToInt(centerPerp.y - radius), 0, res - 1);
        int vMax = Mathf.Clamp(Mathf.CeilToInt(centerPerp.y + radius), 0, res - 1);

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int a = aMin; a <= aMax; a++)
        for (int u = uMin; u <= uMax; u++)
        {
            float du = (u + 0.5f) - centerPerp.x;
            for (int v = vMin; v <= vMax; v++)
            {
                float dv = (v + 0.5f) - centerPerp.y;
                float dSq = du * du + dv * dv;
                if (dSq > rSq + 1e-4f) continue;
                if (hollow && dSq < innerRSq - 1e-4f) continue;

                Vector3Int coord = axis == 0
                    ? new Vector3Int(a, u, v)
                    : axis == 1
                        ? new Vector3Int(u, a, v)
                        : new Vector3Int(u, v, a);

                CollectSymmetryCoords(coord, res, mirrorX, mirrorY, mirrorZ, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var p = sym[i].pos;
                    if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                        changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Fills or carves a 3D ellipsoid/sphere with continuous center and radii in [0..res] sub-voxel space.
    /// </summary>
    public static bool FillEllipsoid(
        MicroVoxelPart part, int res, Vector3 center, Vector3 radii, byte colorIndex, bool hollow,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null || radii.x <= 0f || radii.y <= 0f || radii.z <= 0f) return false;
        part.EnsureStorage(res);

        int minX = Mathf.Clamp(Mathf.FloorToInt(center.x - radii.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.CeilToInt(center.x + radii.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.FloorToInt(center.y - radii.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.CeilToInt(center.y + radii.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.FloorToInt(center.z - radii.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.CeilToInt(center.z + radii.z), 0, res - 1);

        float invRx = 1f / radii.x;
        float invRy = 1f / radii.y;
        float invRz = 1f / radii.z;

        bool IsInside(int vx, int vy, int vz)
        {
            float nx = ((vx + 0.5f) - center.x) * invRx;
            float ny = ((vy + 0.5f) - center.y) * invRy;
            float nz = ((vz + 0.5f) - center.z) * invRz;
            return nx * nx + ny * ny + nz * nz <= 1.0001f;
        }

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        {
            if (!IsInside(x, y, z)) continue;

            if (hollow &&
                IsInside(x + 1, y, z) && IsInside(x - 1, y, z) &&
                IsInside(x, y + 1, z) && IsInside(x, y - 1, z) &&
                IsInside(x, y, z + 1) && IsInside(x, y, z - 1))
                continue;

            CollectSymmetryCoords(new Vector3Int(x, y, z), res, mirrorX, mirrorY, mirrorZ, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var p = sym[i].pos;
                if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                    changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Fills or carves a sloped ramp/wedge inside inclusive [a..b].
    /// When <paramref name="invertY"/> is false, the wedge sits flat on minY and rises toward <paramref name="slopeDir"/>.
    /// When <paramref name="invertY"/> is true, it sits flat against maxY (overhang/arch bevel).
    /// </summary>
    public static bool FillWedge(
        MicroVoxelPart part, int res, Vector3Int a, Vector3Int b, WedgeSlopeDir slopeDir,
        bool invertY, byte colorIndex, bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        float spanX = maxX - minX + 1;
        float spanY = maxY - minY + 1;
        float spanZ = maxZ - minZ + 1;

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int z = minZ; z <= maxZ; z++)
        {
            float t = slopeDir switch
            {
                WedgeSlopeDir.PlusZ  => ((z - minZ) + 0.5f) / spanZ,
                WedgeSlopeDir.MinusZ => ((maxZ - z) + 0.5f) / spanZ,
                WedgeSlopeDir.PlusX  => ((x - minX) + 0.5f) / spanX,
                _                    => ((maxX - x) + 0.5f) / spanX
            };

            for (int y = minY; y <= maxY; y++)
            {
                float hNorm = invertY
                    ? ((maxY - y) + 0.5f) / spanY
                    : ((y - minY) + 0.5f) / spanY;

                if (hNorm > t + 1e-4f) continue;

                CollectSymmetryCoords(new Vector3Int(x, y, z), res, mirrorX, mirrorY, mirrorZ, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var p = sym[i].pos;
                    if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                        changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Draws a 3D line/pipe segment from <paramref name="from"/> to <paramref name="to"/>
    /// with optional spherical cross-section <paramref name="radius"/> (0 = 1-voxel thin line).
    /// </summary>
    public static bool DrawLine(
        MicroVoxelPart part, int res, Vector3Int from, Vector3Int to, float radius, byte colorIndex,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        Vector3 a = new Vector3(from.x, from.y, from.z);
        Vector3 b = new Vector3(to.x, to.y, to.z);
        int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) * 2f));
        int rInt = Mathf.Max(0, Mathf.FloorToInt(radius));
        float rSq = radius * radius;

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int s = 0; s <= steps; s++)
        {
            float t = (float)s / steps;
            Vector3 pt = Vector3.Lerp(a, b, t);
            int cx = Mathf.RoundToInt(pt.x);
            int cy = Mathf.RoundToInt(pt.y);
            int cz = Mathf.RoundToInt(pt.z);

            for (int dx = -rInt; dx <= rInt; dx++)
            for (int dy = -rInt; dy <= rInt; dy++)
            for (int dz = -rInt; dz <= rInt; dz++)
            {
                if (rInt > 0 && (dx * dx + dy * dy + dz * dz) > rSq + 1e-4f)
                    continue;

                var c = new Vector3Int(cx + dx, cy + dy, cz + dz);
                if ((uint)c.x >= (uint)res || (uint)c.y >= (uint)res || (uint)c.z >= (uint)res)
                    continue;

                CollectSymmetryCoords(c, res, mirrorX, mirrorY, mirrorZ, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var p = sym[i].pos;
                    if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                        changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Paints a specific cardinal face (0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X) on all existing
    /// solid voxels inside inclusive [a..b]. When <paramref name="exposedOnly"/> is true,
    /// skips faces occluded by an adjacent solid voxel in the same part.
    /// </summary>
    public static bool PaintBoxFace(
        MicroVoxelPart part, int res, Vector3Int a, Vector3Int b, int faceDir, byte colorIndex,
        bool exposedOnly, bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null || colorIndex == 0 || (uint)faceDir >= 6u) return false;
        part.EnsureStorage(res);

        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        {
            if (part.GetVoxel(x, y, z, res) == 0) continue;

            CollectSymmetryCoords(new Vector3Int(x, y, z), res, mirrorX, mirrorY, mirrorZ, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var (p, fx, fy, fz) = sym[i];
                if (part.GetVoxel(p.x, p.y, p.z, res) == 0) continue;

                int mf = MirrorFaceDir(faceDir, fx, fy, fz);
                if (exposedOnly)
                {
                    Vector3Int nb = p + FaceNormals[mf];
                    if (part.GetVoxel(nb.x, nb.y, nb.z, res) != 0) continue;
                }

                if (part.SetFaceColor(p.x, p.y, p.z, mf, res, colorIndex))
                    changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Deterministically dithers existing solid voxels inside inclusive [a..b] from
    /// <paramref name="targetColor"/> (or any solid voxel if 0) to <paramref name="altColor"/>
    /// with probability <paramref name="chance"/> (0..1) using a pure integer coordinate hash.
    /// </summary>
    public static bool DitherColorInBox(
        MicroVoxelPart part, int res, Vector3Int a, Vector3Int b,
        byte targetColor, byte altColor, float chance, int seed)
    {
        if (part == null || altColor == 0 || chance <= 0f) return false;
        part.EnsureStorage(res);

        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        uint threshold = (uint)(Mathf.Clamp01(chance) * 65535f);
        bool changed = false;

        for (int x = minX; x <= maxX; x++)
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        {
            byte cur = part.GetVoxel(x, y, z, res);
            if (cur == 0) continue;
            if (targetColor != 0 && cur != targetColor) continue;

            unchecked
            {
                uint h = (uint)seed * 374761393u + (uint)x * 668265263u + (uint)y * 2147483647u + (uint)z * 1274126177u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                if ((h & 0xFFFFu) < threshold)
                {
                    if (part.SetVoxel(x, y, z, res, altColor))
                        changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Paints existing solid voxels (whole voxel or single face) in an N×N×N brush footprint.
    /// </summary>
    public static bool ApplyPaintBrush(
        MicroVoxelPart part, int res, Vector3Int center, int faceDir, int brushSize,
        byte colorIndex, bool paintSingleFaceOnly,
        bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null || colorIndex == 0) return false;
        part.EnsureStorage(res);

        int halfMin = -(brushSize - 1) / 2;
        int halfMax = brushSize / 2;
        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        bool changed = false;

        // When painting single face, expand brush along the face's 2 tangent axes only!
        Vector3Int n = FaceNormals[Mathf.Clamp(faceDir, 0, 5)];
        int minX = (paintSingleFaceOnly && n.x != 0) ? 0 : halfMin;
        int maxX = (paintSingleFaceOnly && n.x != 0) ? 0 : halfMax;
        int minY = (paintSingleFaceOnly && n.y != 0) ? 0 : halfMin;
        int maxY = (paintSingleFaceOnly && n.y != 0) ? 0 : halfMax;
        int minZ = (paintSingleFaceOnly && n.z != 0) ? 0 : halfMin;
        int maxZ = (paintSingleFaceOnly && n.z != 0) ? 0 : halfMax;

        for (int dx = minX; dx <= maxX; dx++)
        for (int dy = minY; dy <= maxY; dy++)
        for (int dz = minZ; dz <= maxZ; dz++)
        {
            var c = new Vector3Int(center.x + dx, center.y + dy, center.z + dz);
            if ((uint)c.x >= (uint)res || (uint)c.y >= (uint)res || (uint)c.z >= (uint)res)
                continue;
            if (part.GetVoxel(c.x, c.y, c.z, res) == 0)
                continue;

            CollectSymmetryCoords(c, res, mirrorX, mirrorY, mirrorZ, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var (p, fx, fy, fz) = sym[i];
                if (part.GetVoxel(p.x, p.y, p.z, res) == 0) continue;

                if (paintSingleFaceOnly)
                {
                    int mf = MirrorFaceDir(faceDir, fx, fy, fz);
                    if (part.SetFaceColor(p.x, p.y, p.z, mf, res, colorIndex))
                        changed = true;
                }
                else
                {
                    if (part.SetVoxel(p.x, p.y, p.z, res, colorIndex))
                        changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Coplanar 4-connected bucket flood-fill across exposed faces sharing the same starting color.
    /// </summary>
    public static bool BucketFillCoplanar(
        MicroVoxelPart part, int res, Vector3Int start, int faceDir, byte newColor,
        bool paintSingleFaceOnly, bool mirrorX, bool mirrorY, bool mirrorZ)
    {
        if (part == null || newColor == 0 || (uint)faceDir >= 6u) return false;
        part.EnsureStorage(res);

        var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
        CollectSymmetryCoords(start, res, mirrorX, mirrorY, mirrorZ, sym);

        bool anyChanged = false;
        for (int s = 0; s < sym.Count; s++)
        {
            var (seed, fx, fy, fz) = sym[s];
            int mf = MirrorFaceDir(faceDir, fx, fy, fz);
            if (FloodFillSingle(part, res, seed, mf, newColor, paintSingleFaceOnly))
                anyChanged = true;
        }
        return anyChanged;
    }

    private static bool FloodFillSingle(
        MicroVoxelPart part, int res, Vector3Int start, int faceDir, byte newColor, bool paintSingleFaceOnly)
    {
        if (part.GetVoxel(start.x, start.y, start.z, res) == 0) return false;

        byte targetColor = part.GetFaceColor(start.x, start.y, start.z, faceDir, res);
        if (targetColor == 0 || targetColor == newColor) return false;

        Vector3Int normal = FaceNormals[faceDir];
        GetFaceTangents(faceDir, out Vector3Int tangentU, out Vector3Int tangentV);

        var visited = new bool[res * res * res];
        var queue   = new Queue<Vector3Int>(64);
        int startIdx = MicroVoxelPart.GetIndex(start.x, start.y, start.z, res);
        visited[startIdx] = true;
        queue.Enqueue(start);

        bool changed = false;
        Vector3Int[] steps = { tangentU, -tangentU, tangentV, -tangentV };

        while (queue.Count > 0)
        {
            Vector3Int cur = queue.Dequeue();

            bool ok = paintSingleFaceOnly
                ? part.SetFaceColor(cur.x, cur.y, cur.z, faceDir, res, newColor)
                : part.SetVoxel(cur.x, cur.y, cur.z, res, newColor);
            if (ok) changed = true;

            for (int d = 0; d < 4; d++)
            {
                Vector3Int next = cur + steps[d];
                if ((uint)next.x >= (uint)res || (uint)next.y >= (uint)res || (uint)next.z >= (uint)res)
                    continue;

                int nIdx = MicroVoxelPart.GetIndex(next.x, next.y, next.z, res);
                if (visited[nIdx]) continue;
                visited[nIdx] = true;

                // Must be solid, have an exposed face in faceDir, and match targetColor
                if (part.GetVoxel(next.x, next.y, next.z, res) == 0) continue;
                Vector3Int front = next + normal;
                if (part.GetVoxel(front.x, front.y, front.z, res) != 0) continue;
                if (part.GetFaceColor(next.x, next.y, next.z, faceDir, res) != targetColor) continue;

                queue.Enqueue(next);
            }
        }

        return changed;
    }

    public static void GetFaceTangents(int faceDir, out Vector3Int u, out Vector3Int v)
    {
        switch (faceDir)
        {
            case 0:
            case 1:
                u = new Vector3Int(1, 0, 0);
                v = new Vector3Int(0, 0, 1);
                return;
            case 2:
            case 3:
                u = new Vector3Int(1, 0, 0);
                v = new Vector3Int(0, 1, 0);
                return;
            default:
                u = new Vector3Int(0, 0, 1);
                v = new Vector3Int(0, 1, 0);
                return;
        }
    }

    /// <summary>Replaces every voxel and face override matching <paramref name="oldColor"/> with <paramref name="newColor"/>.</summary>
    public static bool ReplaceColor(MicroVoxelPart part, int res, byte oldColor, byte newColor)
    {
        if (part == null || oldColor == 0 || newColor == 0 || oldColor == newColor) return false;
        part.EnsureStorage(res);

        bool changed = false;
        for (int i = 0; i < part.voxels.Length; i++)
        {
            if (part.voxels[i] == oldColor)
            {
                part.voxels[i] = newColor;
                changed = true;
            }
        }

        for (int i = part.faceOverrides.Count - 1; i >= 0; i--)
        {
            var fp = part.faceOverrides[i];
            if (fp.colorIndex == oldColor)
            {
                if ((uint)fp.voxelIndex < (uint)part.voxels.Length && part.voxels[fp.voxelIndex] == newColor)
                    part.faceOverrides.RemoveAt(i);
                else
                    part.faceOverrides[i] = new MicroVoxelFacePaint(fp.voxelIndex, fp.faceDir, newColor);
                changed = true;
            }
        }

        if (changed) part.InvalidateFaceCache();
        return changed;
    }

    /// <summary>Shifts all voxels and face overrides in a part by <paramref name="delta"/> (clipping outside [0..res-1]).</summary>
    public static bool NudgePart(MicroVoxelPart part, int res, Vector3Int delta)
    {
        if (part == null || delta == Vector3Int.zero) return false;
        part.EnsureStorage(res);

        int len = res * res * res;
        var dst = new byte[len];
        var dstOverrides = new List<MicroVoxelFacePaint>();
        bool anyMoved = false;

        for (int x = 0; x < res; x++)
        for (int z = 0; z < res; z++)
        for (int y = 0; y < res; y++)
        {
            byte v = part.GetVoxel(x, y, z, res);
            if (v == 0) continue;

            int nx = x + delta.x;
            int ny = y + delta.y;
            int nz = z + delta.z;
            if ((uint)nx >= (uint)res || (uint)ny >= (uint)res || (uint)nz >= (uint)res)
            {
                anyMoved = true;
                continue;
            }

            int dstIdx = MicroVoxelPart.GetIndex(nx, ny, nz, res);
            dst[dstIdx] = v;
            anyMoved = true;

            for (int f = 0; f < 6; f++)
            {
                byte fc = part.GetFaceColor(x, y, z, f, res);
                if (fc != 0 && fc != v)
                    dstOverrides.Add(new MicroVoxelFacePaint(dstIdx, (byte)f, fc));
            }
        }

        if (!anyMoved) return false;

        part.voxels        = dst;
        part.faceOverrides = dstOverrides;
        part.pivot = new Vector3(
            Mathf.Clamp(part.pivot.x + delta.x, 0f, res),
            Mathf.Clamp(part.pivot.y + delta.y, 0f, res),
            Mathf.Clamp(part.pivot.z + delta.z, 0f, res));
        part.InvalidateFaceCache();
        return true;
    }

    /// <summary>
    /// Rotates a part 90 degrees around axis (0=X, 1=Y, 2=Z), remapping voxels,
    /// per-face paint normals, and pivot consistently with Unity left-handed rotations.
    /// </summary>
    public static bool RotatePart90(MicroVoxelPart part, int res, int axis, bool clockwise = true)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        int steps = clockwise ? 1 : 3;
        bool hasAny = part.CountSolidVoxels() > 0;
        if (!hasAny) return false;

        for (int s = 0; s < steps; s++)
            RotatePart90Positive(part, res, axis);

        return true;
    }

    private static void RotatePart90Positive(MicroVoxelPart part, int res, int axis)
    {
        int len = res * res * res;
        var dst = new byte[len];
        var dstOverrides = new List<MicroVoxelFacePaint>();
        int max = res - 1;

        for (int x = 0; x < res; x++)
        for (int z = 0; z < res; z++)
        for (int y = 0; y < res; y++)
        {
            byte v = part.GetVoxel(x, y, z, res);
            if (v == 0) continue;

            int nx, ny, nz;
            if (axis == 0)      { nx = x;       ny = max - z; nz = y;       } // +90° X
            else if (axis == 1) { nx = z;       ny = y;       nz = max - x; } // +90° Y
            else                { nx = max - y; ny = x;       nz = z;       } // +90° Z

            int dstIdx = MicroVoxelPart.GetIndex(nx, ny, nz, res);
            dst[dstIdx] = v;

            for (int f = 0; f < 6; f++)
            {
                byte fc = part.GetFaceColor(x, y, z, f, res);
                if (fc == 0 || fc == v) continue;

                Vector3Int fn = FaceNormals[f];
                Vector3Int rn = axis == 0
                    ? new Vector3Int(fn.x, -fn.z, fn.y)
                    : axis == 1
                        ? new Vector3Int(fn.z, fn.y, -fn.x)
                        : new Vector3Int(-fn.y, fn.x, fn.z);

                dstOverrides.Add(new MicroVoxelFacePaint(dstIdx, (byte)NormalToFaceDir(rn), fc));
            }
        }

        Vector3 p = part.pivot;
        part.pivot = axis == 0
            ? new Vector3(p.x, res - p.z, p.y)
            : axis == 1
                ? new Vector3(p.z, p.y, res - p.x)
                : new Vector3(res - p.y, p.x, p.z);

        part.voxels        = dst;
        part.faceOverrides = dstOverrides;
        part.InvalidateFaceCache();
    }

    /// <summary>Removes completely enclosed interior voxels (all 6 neighbors solid inside bounds).</summary>
    public static bool HollowPart(MicroVoxelPart part, int res)
    {
        if (part == null) return false;
        part.EnsureStorage(res);

        var toRemove = new List<int>();
        for (int x = 1; x < res - 1; x++)
        for (int z = 1; z < res - 1; z++)
        for (int y = 1; y < res - 1; y++)
        {
            if (part.GetVoxel(x, y, z, res) == 0) continue;
            if (part.GetVoxel(x + 1, y, z, res) != 0 &&
                part.GetVoxel(x - 1, y, z, res) != 0 &&
                part.GetVoxel(x, y + 1, z, res) != 0 &&
                part.GetVoxel(x, y - 1, z, res) != 0 &&
                part.GetVoxel(x, y, z + 1, res) != 0 &&
                part.GetVoxel(x, y, z - 1, res) != 0)
            {
                toRemove.Add(MicroVoxelPart.GetIndex(x, y, z, res));
            }
        }

        if (toRemove.Count == 0) return false;
        for (int i = 0; i < toRemove.Count; i++)
        {
            int idx = toRemove[i];
            part.voxels[idx] = 0;
            part.RemoveFaceOverridesForVoxel(idx);
        }
        return true;
    }

    /// <summary>Fills any completely enclosed interior air cavities with <paramref name="colorIndex"/>.</summary>
    public static bool FillInteriorCavities(MicroVoxelPart part, int res, byte colorIndex)
    {
        if (part == null || colorIndex == 0) return false;
        part.EnsureStorage(res);

        int len = res * res * res;
        var exteriorAir = new bool[len];
        var queue = new Queue<Vector3Int>(res * res * 2);

        void TrySeed(int x, int y, int z)
        {
            int idx = MicroVoxelPart.GetIndex(x, y, z, res);
            if (exteriorAir[idx] || part.voxels[idx] != 0) return;
            exteriorAir[idx] = true;
            queue.Enqueue(new Vector3Int(x, y, z));
        }

        for (int a = 0; a < res; a++)
        for (int b = 0; b < res; b++)
        {
            TrySeed(a, 0, b);
            TrySeed(a, res - 1, b);
            TrySeed(a, b, 0);
            TrySeed(a, b, res - 1);
            TrySeed(0, a, b);
            TrySeed(res - 1, a, b);
        }

        while (queue.Count > 0)
        {
            Vector3Int c = queue.Dequeue();
            for (int f = 0; f < 6; f++)
            {
                Vector3Int n = c + FaceNormals[f];
                if ((uint)n.x >= (uint)res || (uint)n.y >= (uint)res || (uint)n.z >= (uint)res)
                    continue;
                int idx = MicroVoxelPart.GetIndex(n.x, n.y, n.z, res);
                if (exteriorAir[idx] || part.voxels[idx] != 0) continue;
                exteriorAir[idx] = true;
                queue.Enqueue(n);
            }
        }

        bool changed = false;
        for (int i = 0; i < len; i++)
        {
            if (part.voxels[i] == 0 && !exteriorAir[i])
            {
                part.voxels[i] = colorIndex;
                changed = true;
            }
        }
        return changed;
    }

    // ── Built-in Starter Presets (Slabs, Stairs, Anvils, Pillars, Full Cube) ─

    public enum StarterPreset
    {
        FullCube   = 0,
        BottomSlab = 1,
        Stairs     = 2,
        Anvil      = 3,
        Pillar     = 4
    }

    public static void ApplyStarterPreset(MicroVoxelPart part, int res, StarterPreset preset, byte primaryColor, byte accentColor = 4)
    {
        if (part == null) return;
        part.Clear(res);
        byte c1 = primaryColor != 0 ? primaryColor : (byte)1;
        byte c2 = accentColor != 0 ? accentColor : c1;
        int half = res / 2;

        switch (preset)
        {
            case StarterPreset.FullCube:
                FillBox(part, res, Vector3Int.zero, new Vector3Int(res - 1, res - 1, res - 1), c1, false, false, false);
                break;

            case StarterPreset.BottomSlab:
                FillBox(part, res, Vector3Int.zero, new Vector3Int(res - 1, half - 1, res - 1), c1, false, false, false);
                break;

            case StarterPreset.Stairs:
                // Bottom half full
                FillBox(part, res, Vector3Int.zero, new Vector3Int(res - 1, half - 1, res - 1), c1, false, false, false);
                // Top half back (+Z half)
                FillBox(part, res, new Vector3Int(0, half, half), new Vector3Int(res - 1, res - 1, res - 1), c1, false, false, false);
                break;

            case StarterPreset.Anvil:
            {
                int m2  = Mathf.Max(1, res / 8);      // 2 at res=16
                int m3  = Mathf.Max(1, (res * 3) / 16); // 3 at res=16
                int m4  = Mathf.Max(1, res / 4);      // 4 at res=16
                int m5  = Mathf.Max(2, (res * 5) / 16); // 5 at res=16
                int m6  = Mathf.Max(2, (res * 6) / 16); // 6 at res=16
                int m10 = Mathf.Max(3, (res * 10) / 16);// 10 at res=16
                // Base foot
                FillBox(part, res, new Vector3Int(m2, 0, m2), new Vector3Int(res - 1 - m2, m4 - 1, res - 1 - m2), c2, false, false, false);
                // Tapered lower collar
                FillBox(part, res, new Vector3Int(m3, m4, m4), new Vector3Int(res - 1 - m3, m5 - 1, res - 1 - m4), c2, false, false, false);
                // Narrow waist
                FillBox(part, res, new Vector3Int(m4, m5, m6), new Vector3Int(res - 1 - m4, m10 - 1, res - 1 - m6), c2, false, false, false);
                // Heavy top striking face
                FillBox(part, res, new Vector3Int(m3, m10, 0), new Vector3Int(res - 1 - m3, res - 1, res - 1), c1, false, false, false);
                break;
            }

            case StarterPreset.Pillar:
            {
                int inset = Mathf.Max(1, res / 4);
                int cap   = Mathf.Max(1, res / 8);
                // Base plinth & top capital
                FillBox(part, res, new Vector3Int(cap, 0, cap), new Vector3Int(res - 1 - cap, cap - 1, res - 1 - cap), c2, false, false, false);
                FillBox(part, res, new Vector3Int(cap, res - cap, cap), new Vector3Int(res - 1 - cap, res - 1, res - 1 - cap), c2, false, false, false);
                // Shaft
                FillBox(part, res, new Vector3Int(inset, cap, inset), new Vector3Int(res - 1 - inset, res - 1 - cap, res - 1 - inset), c1, false, false, false);
                break;
            }
        }
    }

    /// <summary>
    /// Builds a 2-part hinged chest preset ("base" + child "lid" with exact back-edge hinge pivot)
    /// to test multi-part rigging, live hinge preview, and PyBridge animation out of the box.
    /// </summary>
    public static void ApplyRiggedChestPreset(MicroVoxelModelAsset model)
    {
        if (model == null) return;
        model.EnsureValid();
        int res = model.resolution;
        int inset = Mathf.Max(1, res / 16);
        int lidY  = Mathf.Max(2, (res * 10) / 16);
        int topY  = Mathf.Max(lidY + 2, (res * 14) / 16);

        model.outputMode  = MicroVoxelOutputMode.MultiPartEntity;
        model.textureMode = MicroVoxelTextureMode.BakedPointTexture;
        model.parts.Clear();
        model.nextPartId = 1;

        // Create base part directly first so EnsureValid() inside AddPart() doesn't inject a duplicate empty root!
        var basePart = new MicroVoxelPart
        {
            partId       = model.nextPartId++,
            partName     = "base",
            parentPartId = -1,
            pivot        = new Vector3(res * 0.5f, 0f, res * 0.5f),
            visible      = true
        };
        basePart.EnsureStorage(res);
        model.parts.Add(basePart);
        // Hollow wooden chest box
        FillBox(basePart, res, new Vector3Int(inset, 0, inset), new Vector3Int(res - 1 - inset, lidY - 1, res - 1 - inset), 8, false, false, false);
        // Carve interior cavity
        if (res >= 16)
            FillBox(basePart, res, new Vector3Int(inset + 1, 1, inset + 1), new Vector3Int(res - 2 - inset, lidY - 1, res - 2 - inset), 0, false, false, false);
        // Metal corner trim
        FillBox(basePart, res, new Vector3Int(inset, 0, inset), new Vector3Int(res - 1 - inset, 0, res - 1 - inset), 4, false, false, false);

        var lidPart = model.AddPart("lid", basePart.partId);
        // Exact back-top hinge edge along Z = inset
        lidPart.pivot = new Vector3(res * 0.5f, lidY, inset);
        FillBox(lidPart, res, new Vector3Int(inset, lidY, inset), new Vector3Int(res - 1 - inset, topY - 1, res - 1 - inset), 7, false, false, false);
        // Gold latch on front (+Z) center of lid
        int midX0 = Mathf.Max(0, res / 2 - 1);
        int midX1 = Mathf.Min(res - 1, res / 2);
        int latchZ = Mathf.Min(res - 1, res - inset);
        FillBox(lidPart, res, new Vector3Int(midX0, Mathf.Max(0, lidY - 1), latchZ), new Vector3Int(midX1, Mathf.Min(topY - 1, lidY + 1), latchZ), 16, false, false, false);
    }
}
