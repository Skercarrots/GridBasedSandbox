using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelMultiGrid — Unified multi-cell voxel sculpting grid
//  ([0 .. sx*res - 1] × [0 .. sy*res - 1] × [0 .. sz*res - 1]) used by
//  MicroVoxelRecipeCompiler to execute declarative CSG recipes spanning
//  multiple 1×1×1 world blocks, slice occupied cells cleanly into linked
//  MicroVoxelPart / MicroVoxelModelAsset sub-blocks, and render unified
//  multi-cell icons and 4-view QA contact sheets via exact 3D DDA raycasting.
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public sealed class MicroVoxelMultiGrid
    {
        public readonly int        Resolution;
        public readonly Vector3Int GridSize;
        public readonly int        SizeX;
        public readonly int        SizeY;
        public readonly int        SizeZ;
        public readonly byte[]     Voxels;
        public readonly Dictionary<long, byte> FaceOverrides = new Dictionary<long, byte>();

        public MicroVoxelMultiGrid(Vector3Int gridSize, int resolution)
        {
            Resolution = MicroVoxelModelAsset.SanitizeResolution(resolution);
            GridSize   = new Vector3Int(
                Mathf.Clamp(gridSize.x, 1, 4),
                Mathf.Clamp(gridSize.y, 1, 4),
                Mathf.Clamp(gridSize.z, 1, 4));
            SizeX  = GridSize.x * Resolution;
            SizeY  = GridSize.y * Resolution;
            SizeZ  = GridSize.z * Resolution;
            Voxels = new byte[SizeX * SizeY * SizeZ];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetIndex(int x, int y, int z) => (x * SizeZ + z) * SizeY + y;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long FaceKey(int voxelIndex, int faceDir) => ((long)voxelIndex << 3) | (uint)(faceDir & 7);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool InBounds(int x, int y, int z)
            => (uint)x < (uint)SizeX && (uint)y < (uint)SizeY && (uint)z < (uint)SizeZ;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte GetVoxel(int x, int y, int z)
        {
            if (!InBounds(x, y, z)) return 0;
            return Voxels[GetIndex(x, y, z)];
        }

        public bool SetVoxel(int x, int y, int z, byte colorIndex)
        {
            if (!InBounds(x, y, z)) return false;
            int idx = GetIndex(x, y, z);
            bool removedOv = RemoveFaceOverridesForVoxel(idx);
            if (Voxels[idx] == colorIndex && !removedOv) return false;
            Voxels[idx] = colorIndex;
            return true;
        }

        public byte GetFaceColor(int x, int y, int z, int faceDir)
        {
            byte baseCol = GetVoxel(x, y, z);
            if (baseCol == 0) return 0;
            if (FaceOverrides.Count > 0 &&
                FaceOverrides.TryGetValue(FaceKey(GetIndex(x, y, z), faceDir), out byte ov) && ov != 0)
                return ov;
            return baseCol;
        }

        public bool SetFaceColor(int x, int y, int z, int faceDir, byte colorIndex)
        {
            if (colorIndex == 0 || (uint)faceDir >= 6u || !InBounds(x, y, z)) return false;
            int idx = GetIndex(x, y, z);
            byte baseCol = Voxels[idx];
            if (baseCol == 0) return false;

            long key = FaceKey(idx, faceDir);
            if (colorIndex == baseCol)
                return FaceOverrides.Remove(key);

            if (FaceOverrides.TryGetValue(key, out byte cur) && cur == colorIndex)
                return false;
            FaceOverrides[key] = colorIndex;
            return true;
        }

        private bool RemoveFaceOverridesForVoxel(int idx)
        {
            if (FaceOverrides.Count == 0) return false;
            bool removed = false;
            for (int f = 0; f < 6; f++)
            {
                if (FaceOverrides.Remove(FaceKey(idx, f)))
                    removed = true;
            }
            return removed;
        }

        public int CountSolidVoxels()
        {
            int count = 0;
            for (int i = 0; i < Voxels.Length; i++)
                if (Voxels[i] != 0) count++;
            return count;
        }

        public bool TryComputeIntBounds(out Vector3Int min, out Vector3Int max)
        {
            min = new Vector3Int(SizeX, SizeY, SizeZ);
            max = new Vector3Int(-1, -1, -1);

            for (int x = 0; x < SizeX; x++)
            for (int z = 0; z < SizeZ; z++)
            {
                int col = (x * SizeZ + z) * SizeY;
                for (int y = 0; y < SizeY; y++)
                {
                    if (Voxels[col + y] == 0) continue;
                    if (x < min.x) min.x = x; if (x > max.x) max.x = x;
                    if (y < min.y) min.y = y; if (y > max.y) max.y = y;
                    if (z < min.z) min.z = z; if (z > max.z) max.z = z;
                }
            }

            return max.x >= 0;
        }

        public bool TryComputeWorldBounds(out Vector3 minWorld, out Vector3 maxWorld)
        {
            minWorld = Vector3.zero;
            maxWorld = new Vector3(GridSize.x, GridSize.y, GridSize.z);
            if (!TryComputeIntBounds(out Vector3Int mn, out Vector3Int mx)) return false;

            float inv = 1f / Resolution;
            minWorld = new Vector3(mn.x * inv, mn.y * inv, mn.z * inv);
            maxWorld = new Vector3((mx.x + 1) * inv, (mx.y + 1) * inv, (mx.z + 1) * inv);
            return true;
        }

        // ── Symmetry & Declarative CSG Operations ────────────────────────────

        public void CollectSymmetryCoords(
            Vector3Int coord, bool mirrorX, bool mirrorY, bool mirrorZ,
            List<(Vector3Int pos, bool fx, bool fy, bool fz)> results)
        {
            results.Clear();
            int maxX = SizeX - 1;
            int maxY = SizeY - 1;
            int maxZ = SizeZ - 1;

            for (int mx = 0; mx <= (mirrorX ? 1 : 0); mx++)
            for (int my = 0; my <= (mirrorY ? 1 : 0); my++)
            for (int mz = 0; mz <= (mirrorZ ? 1 : 0); mz++)
            {
                bool fx = mx == 1;
                bool fy = my == 1;
                bool fz = mz == 1;
                var p = new Vector3Int(
                    fx ? (maxX - coord.x) : coord.x,
                    fy ? (maxY - coord.y) : coord.y,
                    fz ? (maxZ - coord.z) : coord.z);

                if (!InBounds(p.x, p.y, p.z)) continue;

                bool dup = false;
                for (int i = 0; i < results.Count; i++)
                {
                    if (results[i].pos == p) { dup = true; break; }
                }
                if (!dup) results.Add((p, fx, fy, fz));
            }
        }

        public void SetVoxelWithMirror(Vector3Int coord, byte colorIndex, bool mx, bool my, bool mz)
        {
            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
            CollectSymmetryCoords(coord, mx, my, mz, sym);
            for (int i = 0; i < sym.Count; i++)
            {
                var p = sym[i].pos;
                SetVoxel(p.x, p.y, p.z, colorIndex);
            }
        }

        public void FillBox(Vector3Int a, Vector3Int b, byte colorIndex, bool mx, bool my, bool mz)
        {
            int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, SizeZ - 1);

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
            for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
            for (int z = minZ; z <= maxZ; z++)
            {
                CollectSymmetryCoords(new Vector3Int(x, y, z), mx, my, mz, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var p = sym[i].pos;
                    SetVoxel(p.x, p.y, p.z, colorIndex);
                }
            }
        }

        public void FillFrame(Vector3Int a, Vector3Int b, int thickness, byte colorIndex, bool mx, bool my, bool mz)
        {
            int t = Mathf.Max(1, thickness);
            int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, SizeZ - 1);

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
            for (int x = minX; x <= maxX; x++)
            {
                bool onX = (x - minX) < t || (maxX - x) < t;
                for (int y = minY; y <= maxY; y++)
                {
                    bool onY = (y - minY) < t || (maxY - y) < t;
                    for (int z = minZ; z <= maxZ; z++)
                    {
                        bool onZ = (z - minZ) < t || (maxZ - z) < t;
                        if ((onX ? 1 : 0) + (onY ? 1 : 0) + (onZ ? 1 : 0) < 2) continue;

                        CollectSymmetryCoords(new Vector3Int(x, y, z), mx, my, mz, sym);
                        for (int i = 0; i < sym.Count; i++)
                        {
                            var p = sym[i].pos;
                            SetVoxel(p.x, p.y, p.z, colorIndex);
                        }
                    }
                }
            }
        }

        public void FillCylinder(
            int axis, Vector2 centerPerp, float radius, int axisMin, int axisMax,
            byte colorIndex, bool hollow, bool mx, bool my, bool mz)
        {
            if (radius <= 0f) return;
            int axisLen = axis == 0 ? SizeX : (axis == 1 ? SizeY : SizeZ);
            int uLen    = axis == 0 ? SizeY : SizeX;
            int vLen    = axis == 2 ? SizeY : SizeZ;

            int aMin = Mathf.Clamp(Mathf.Min(axisMin, axisMax), 0, axisLen - 1);
            int aMax = Mathf.Clamp(Mathf.Max(axisMin, axisMax), 0, axisLen - 1);
            float rSq = radius * radius;
            float innerR = Mathf.Max(0f, radius - 1f);
            float innerRSq = innerR * innerR;

            int uMin = Mathf.Clamp(Mathf.FloorToInt(centerPerp.x - radius), 0, uLen - 1);
            int uMax = Mathf.Clamp(Mathf.CeilToInt(centerPerp.x + radius), 0, uLen - 1);
            int vMin = Mathf.Clamp(Mathf.FloorToInt(centerPerp.y - radius), 0, vLen - 1);
            int vMax = Mathf.Clamp(Mathf.CeilToInt(centerPerp.y + radius), 0, vLen - 1);

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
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

                    CollectSymmetryCoords(coord, mx, my, mz, sym);
                    for (int i = 0; i < sym.Count; i++)
                    {
                        var p = sym[i].pos;
                        SetVoxel(p.x, p.y, p.z, colorIndex);
                    }
                }
            }
        }

        public void FillEllipsoid(Vector3 center, Vector3 radii, byte colorIndex, bool hollow, bool mx, bool my, bool mz)
        {
            if (radii.x <= 0f || radii.y <= 0f || radii.z <= 0f) return;

            int minX = Mathf.Clamp(Mathf.FloorToInt(center.x - radii.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.CeilToInt(center.x + radii.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt(center.y - radii.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.CeilToInt(center.y + radii.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.FloorToInt(center.z - radii.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.CeilToInt(center.z + radii.z), 0, SizeZ - 1);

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

                CollectSymmetryCoords(new Vector3Int(x, y, z), mx, my, mz, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var p = sym[i].pos;
                    SetVoxel(p.x, p.y, p.z, colorIndex);
                }
            }
        }

        public void FillWedge(
            Vector3Int a, Vector3Int b, MicroVoxelOperations.WedgeSlopeDir slopeDir,
            bool invertY, byte colorIndex, bool mx, bool my, bool mz)
        {
            int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, SizeZ - 1);

            float spanX = maxX - minX + 1;
            float spanY = maxY - minY + 1;
            float spanZ = maxZ - minZ + 1;

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
            {
                float t = slopeDir switch
                {
                    MicroVoxelOperations.WedgeSlopeDir.PlusZ  => ((z - minZ) + 0.5f) / spanZ,
                    MicroVoxelOperations.WedgeSlopeDir.MinusZ => ((maxZ - z) + 0.5f) / spanZ,
                    MicroVoxelOperations.WedgeSlopeDir.PlusX  => ((x - minX) + 0.5f) / spanX,
                    _                                         => ((maxX - x) + 0.5f) / spanX
                };

                for (int y = minY; y <= maxY; y++)
                {
                    float hNorm = invertY
                        ? ((maxY - y) + 0.5f) / spanY
                        : ((y - minY) + 0.5f) / spanY;
                    if (hNorm > t + 1e-4f) continue;

                    CollectSymmetryCoords(new Vector3Int(x, y, z), mx, my, mz, sym);
                    for (int i = 0; i < sym.Count; i++)
                    {
                        var p = sym[i].pos;
                        SetVoxel(p.x, p.y, p.z, colorIndex);
                    }
                }
            }
        }

        public void DrawLine(Vector3Int from, Vector3Int to, float radius, byte colorIndex, bool mx, bool my, bool mz)
        {
            Vector3 a = new Vector3(from.x, from.y, from.z);
            Vector3 b = new Vector3(to.x, to.y, to.z);
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) * 2f));
            int rInt = Mathf.Max(0, Mathf.FloorToInt(radius));
            float rSq = radius * radius;

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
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
                    if (rInt > 0 && (dx * dx + dy * dy + dz * dz) > rSq + 1e-4f) continue;
                    var c = new Vector3Int(cx + dx, cy + dy, cz + dz);
                    if (!InBounds(c.x, c.y, c.z)) continue;

                    CollectSymmetryCoords(c, mx, my, mz, sym);
                    for (int i = 0; i < sym.Count; i++)
                    {
                        var p = sym[i].pos;
                        SetVoxel(p.x, p.y, p.z, colorIndex);
                    }
                }
            }
        }

        public void PaintBoxFace(
            Vector3Int a, Vector3Int b, int faceDir, byte colorIndex,
            bool exposedOnly, bool mx, bool my, bool mz)
        {
            if (colorIndex == 0 || (uint)faceDir >= 6u) return;
            int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, SizeZ - 1);

            var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
            for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
            for (int z = minZ; z <= maxZ; z++)
            {
                if (GetVoxel(x, y, z) == 0) continue;
                CollectSymmetryCoords(new Vector3Int(x, y, z), mx, my, mz, sym);
                for (int i = 0; i < sym.Count; i++)
                {
                    var (p, fx, fy, fz) = sym[i];
                    if (GetVoxel(p.x, p.y, p.z) == 0) continue;
                    int mf = MicroVoxelOperations.MirrorFaceDir(faceDir, fx, fy, fz);
                    if (exposedOnly)
                    {
                        Vector3Int nb = p + MicroVoxelOperations.FaceNormals[mf];
                        if (GetVoxel(nb.x, nb.y, nb.z) != 0) continue;
                    }
                    SetFaceColor(p.x, p.y, p.z, mf, colorIndex);
                }
            }
        }

        public void DitherColorInBox(Vector3Int a, Vector3Int b, byte targetColor, byte altColor, float chance, int seed)
        {
            if (altColor == 0 || chance <= 0f) return;
            int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, SizeX - 1);
            int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, SizeX - 1);
            int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, SizeY - 1);
            int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, SizeY - 1);
            int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, SizeZ - 1);
            int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, SizeZ - 1);

            uint threshold = (uint)(Mathf.Clamp01(chance) * 65535f);
            for (int x = minX; x <= maxX; x++)
            for (int y = minY; y <= maxY; y++)
            for (int z = minZ; z <= maxZ; z++)
            {
                byte cur = GetVoxel(x, y, z);
                if (cur == 0) continue;
                if (targetColor != 0 && cur != targetColor) continue;

                unchecked
                {
                    uint h = (uint)seed * 374761393u + (uint)x * 668265263u + (uint)y * 2147483647u + (uint)z * 1274126177u;
                    h = (h ^ (h >> 13)) * 1274126177u;
                    h ^= h >> 16;
                    if ((h & 0xFFFFu) < threshold)
                        SetVoxel(x, y, z, altColor);
                }
            }
        }

        public void Hollow()
        {
            var toRemove = new List<int>();
            for (int x = 1; x < SizeX - 1; x++)
            for (int z = 1; z < SizeZ - 1; z++)
            for (int y = 1; y < SizeY - 1; y++)
            {
                if (GetVoxel(x, y, z) == 0) continue;
                if (GetVoxel(x + 1, y, z) != 0 && GetVoxel(x - 1, y, z) != 0 &&
                    GetVoxel(x, y + 1, z) != 0 && GetVoxel(x, y - 1, z) != 0 &&
                    GetVoxel(x, y, z + 1) != 0 && GetVoxel(x, y, z - 1) != 0)
                {
                    toRemove.Add(GetIndex(x, y, z));
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                int idx = toRemove[i];
                Voxels[idx] = 0;
                RemoveFaceOverridesForVoxel(idx);
            }
        }

        public void FillInteriorCavities(byte colorIndex)
        {
            if (colorIndex == 0) return;
            var exteriorAir = new bool[Voxels.Length];
            var queue = new Queue<Vector3Int>(SizeX * SizeZ * 2);

            void TrySeed(int x, int y, int z)
            {
                int idx = GetIndex(x, y, z);
                if (exteriorAir[idx] || Voxels[idx] != 0) return;
                exteriorAir[idx] = true;
                queue.Enqueue(new Vector3Int(x, y, z));
            }

            for (int x = 0; x < SizeX; x++)
            for (int z = 0; z < SizeZ; z++)
            {
                TrySeed(x, 0, z);
                TrySeed(x, SizeY - 1, z);
            }
            for (int x = 0; x < SizeX; x++)
            for (int y = 0; y < SizeY; y++)
            {
                TrySeed(x, y, 0);
                TrySeed(x, y, SizeZ - 1);
            }
            for (int y = 0; y < SizeY; y++)
            for (int z = 0; z < SizeZ; z++)
            {
                TrySeed(0, y, z);
                TrySeed(SizeX - 1, y, z);
            }

            while (queue.Count > 0)
            {
                Vector3Int c = queue.Dequeue();
                for (int f = 0; f < 6; f++)
                {
                    Vector3Int n = c + MicroVoxelOperations.FaceNormals[f];
                    if (!InBounds(n.x, n.y, n.z)) continue;
                    int idx = GetIndex(n.x, n.y, n.z);
                    if (exteriorAir[idx] || Voxels[idx] != 0) continue;
                    exteriorAir[idx] = true;
                    queue.Enqueue(n);
                }
            }

            for (int i = 0; i < Voxels.Length; i++)
            {
                if (Voxels[i] == 0 && !exteriorAir[i])
                    Voxels[i] = colorIndex;
            }
        }

        public void Nudge(Vector3Int delta)
        {
            if (delta == Vector3Int.zero) return;
            var dst = new byte[Voxels.Length];
            var dstOv = new Dictionary<long, byte>();

            for (int x = 0; x < SizeX; x++)
            for (int z = 0; z < SizeZ; z++)
            for (int y = 0; y < SizeY; y++)
            {
                byte v = GetVoxel(x, y, z);
                if (v == 0) continue;
                int nx = x + delta.x, ny = y + delta.y, nz = z + delta.z;
                if (!InBounds(nx, ny, nz)) continue;

                int dstIdx = GetIndex(nx, ny, nz);
                dst[dstIdx] = v;
                for (int f = 0; f < 6; f++)
                {
                    byte fc = GetFaceColor(x, y, z, f);
                    if (fc != 0 && fc != v)
                        dstOv[FaceKey(dstIdx, f)] = fc;
                }
            }

            Array.Copy(dst, Voxels, Voxels.Length);
            FaceOverrides.Clear();
            foreach (var kvp in dstOv) FaceOverrides[kvp.Key] = kvp.Value;
        }

        public void ReplaceColor(byte oldColor, byte newColor)
        {
            if (oldColor == 0 || newColor == 0 || oldColor == newColor) return;
            for (int i = 0; i < Voxels.Length; i++)
                if (Voxels[i] == oldColor) Voxels[i] = newColor;

            if (FaceOverrides.Count > 0)
            {
                var keys = new List<long>(FaceOverrides.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    long k = keys[i];
                    if (FaceOverrides[k] != oldColor) continue;
                    int vIdx = (int)(k >> 3);
                    if ((uint)vIdx < (uint)Voxels.Length && Voxels[vIdx] == newColor)
                        FaceOverrides.Remove(k);
                    else
                        FaceOverrides[k] = newColor;
                }
            }
        }

        // ── Cell Slicer ──────────────────────────────────────────────────────

        /// <summary>
        /// Slices the 1×1×1 block cell at <paramref name="cx"/>, <paramref name="cy"/>, <paramref name="cz"/>
        /// into a standard <see cref="MicroVoxelPart"/> of size <see cref="Resolution"/>³.
        /// Returns null if the cell contains zero solid voxels.
        /// </summary>
        public MicroVoxelPart SliceToPart(int cx, int cy, int cz)
        {
            if ((uint)cx >= (uint)GridSize.x || (uint)cy >= (uint)GridSize.y || (uint)cz >= (uint)GridSize.z)
                return null;

            int res = Resolution;
            int ox = cx * res;
            int oy = cy * res;
            int oz = cz * res;

            var voxels = new byte[res * res * res];
            var overrides = new List<MicroVoxelFacePaint>();
            int solidCount = 0;

            for (int lx = 0; lx < res; lx++)
            for (int lz = 0; lz < res; lz++)
            for (int ly = 0; ly < res; ly++)
            {
                int gx = ox + lx;
                int gy = oy + ly;
                int gz = oz + lz;
                byte v = GetVoxel(gx, gy, gz);
                if (v == 0) continue;

                solidCount++;
                int localIdx = MicroVoxelPart.GetIndex(lx, ly, lz, res);
                voxels[localIdx] = v;

                if (FaceOverrides.Count > 0)
                {
                    int globalIdx = GetIndex(gx, gy, gz);
                    for (int f = 0; f < 6; f++)
                    {
                        if (FaceOverrides.TryGetValue(FaceKey(globalIdx, f), out byte ov) && ov != 0 && ov != v)
                            overrides.Add(new MicroVoxelFacePaint(localIdx, (byte)f, ov));
                    }
                }
            }

            if (solidCount == 0) return null;

            return new MicroVoxelPart
            {
                partId        = 1,
                partName      = "base",
                parentPartId  = -1,
                pivot         = new Vector3(res * 0.5f, 0f, res * 0.5f),
                visible       = true,
                voxels        = voxels,
                faceOverrides = overrides
            };
        }

        // ── Exact 3D Amanatides & Woo DDA Raycast (World Space [0..GridSize]) ─

        public bool Raycast(Ray worldRay, out MicroVoxelHit hit)
        {
            hit = default;
            Vector3 dir = worldRay.direction;
            if (dir.sqrMagnitude < 1e-10f) return false;
            dir.Normalize();

            int res = Resolution;
            Vector3 origin = worldRay.origin * res;
            Vector3 boxMax = new Vector3(SizeX, SizeY, SizeZ);

            if (!IntersectAABB(origin, dir, Vector3.zero, boxMax, out float tEnter, out float tExit, out Vector3Int entryNormal))
                return false;
            if (tExit < 0f) return false;

            float tStart = Mathf.Max(0f, tEnter);
            Vector3 startPos = origin + dir * (tStart + 1e-4f);

            int x = Mathf.Clamp(Mathf.FloorToInt(startPos.x), 0, SizeX - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(startPos.y), 0, SizeY - 1);
            int z = Mathf.Clamp(Mathf.FloorToInt(startPos.z), 0, SizeZ - 1);

            if (Voxels[GetIndex(x, y, z)] != 0)
            {
                Vector3Int n = entryNormal != Vector3Int.zero ? entryNormal : DominantReverseNormal(dir);
                hit = new MicroVoxelHit
                {
                    Hit           = true,
                    HitFloorPlane = false,
                    PartIndex     = 0,
                    VoxelCoord    = new Vector3Int(x, y, z),
                    HitNormal     = n,
                    FaceDir       = MicroVoxelOperations.NormalToFaceDir(n),
                    Distance      = tStart / res,
                    HitPoint      = (origin + dir * tStart) / res
                };
                return true;
            }

            int stepX = dir.x > 0f ? 1 : (dir.x < 0f ? -1 : 0);
            int stepY = dir.y > 0f ? 1 : (dir.y < 0f ? -1 : 0);
            int stepZ = dir.z > 0f ? 1 : (dir.z < 0f ? -1 : 0);

            float tDeltaX = stepX != 0 ? Mathf.Abs(1f / dir.x) : float.MaxValue;
            float tDeltaY = stepY != 0 ? Mathf.Abs(1f / dir.y) : float.MaxValue;
            float tDeltaZ = stepZ != 0 ? Mathf.Abs(1f / dir.z) : float.MaxValue;

            float tMaxX = stepX != 0 ? ((stepX > 0 ? x + 1 : x) - origin.x) / dir.x : float.MaxValue;
            float tMaxY = stepY != 0 ? ((stepY > 0 ? y + 1 : y) - origin.y) / dir.y : float.MaxValue;
            float tMaxZ = stepZ != 0 ? ((stepZ > 0 ? z + 1 : z) - origin.z) / dir.z : float.MaxValue;

            int maxSteps = SizeX + SizeY + SizeZ + 8;
            for (int s = 0; s < maxSteps; s++)
            {
                float tHit;
                Vector3Int n;

                if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
                {
                    tHit = tMaxX; x += stepX; tMaxX += tDeltaX;
                    n = new Vector3Int(-stepX, 0, 0);
                }
                else if (tMaxY <= tMaxZ)
                {
                    tHit = tMaxY; y += stepY; tMaxY += tDeltaY;
                    n = new Vector3Int(0, -stepY, 0);
                }
                else
                {
                    tHit = tMaxZ; z += stepZ; tMaxZ += tDeltaZ;
                    n = new Vector3Int(0, 0, -stepZ);
                }

                if (!InBounds(x, y, z)) return false;

                if (Voxels[GetIndex(x, y, z)] != 0)
                {
                    hit = new MicroVoxelHit
                    {
                        Hit           = true,
                        HitFloorPlane = false,
                        PartIndex     = 0,
                        VoxelCoord    = new Vector3Int(x, y, z),
                        HitNormal     = n,
                        FaceDir       = MicroVoxelOperations.NormalToFaceDir(n),
                        Distance      = tHit / res,
                        HitPoint      = (origin + dir * tHit) / res
                    };
                    return true;
                }
            }

            return false;
        }

        private static bool IntersectAABB(
            Vector3 origin, Vector3 dir, Vector3 min, Vector3 max,
            out float tNear, out float tFar, out Vector3Int entryNormal)
        {
            tNear = float.MinValue;
            tFar  = float.MaxValue;
            entryNormal = Vector3Int.zero;

            for (int axis = 0; axis < 3; axis++)
            {
                float o = origin[axis];
                float d = dir[axis];
                float mn = min[axis];
                float mx = max[axis];

                if (Mathf.Abs(d) < 1e-8f)
                {
                    if (o < mn || o > mx) return false;
                }
                else
                {
                    float invD = 1f / d;
                    float t1 = (mn - o) * invD;
                    float t2 = (mx - o) * invD;
                    int sign = -1;
                    if (t1 > t2) { (t1, t2) = (t2, t1); sign = 1; }

                    if (t1 > tNear)
                    {
                        tNear = t1;
                        entryNormal = axis == 0
                            ? new Vector3Int(sign, 0, 0)
                            : axis == 1
                                ? new Vector3Int(0, sign, 0)
                                : new Vector3Int(0, 0, sign);
                    }
                    if (t2 < tFar) tFar = t2;
                    if (tNear > tFar) return false;
                }
            }
            return true;
        }

        private static Vector3Int DominantReverseNormal(Vector3 dir)
        {
            float ax = Mathf.Abs(dir.x), ay = Mathf.Abs(dir.y), az = Mathf.Abs(dir.z);
            if (ay >= ax && ay >= az) return new Vector3Int(0, dir.y > 0f ? -1 : 1, 0);
            if (ax >= az)             return new Vector3Int(dir.x > 0f ? -1 : 1, 0, 0);
            return new Vector3Int(0, 0, dir.z > 0f ? -1 : 1);
        }
    }
}
