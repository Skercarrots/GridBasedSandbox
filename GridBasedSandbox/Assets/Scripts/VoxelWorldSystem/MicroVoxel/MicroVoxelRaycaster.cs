using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelRaycaster — Exact, allocation-free 3D Amanatides & Woo DDA raycast
//  against micro-voxel grids in [0, 1]^3 model space. Zero Physics / Collider
//  dependencies, usable both in the Unity Editor viewport and a future in-game
//  runtime micro-voxel editor.
// ─────────────────────────────────────────────────────────────────────────────

public struct MicroVoxelHit
{
    public bool       Hit;
    public bool       HitFloorPlane;
    public int        PartIndex;
    /// <summary>Solid voxel coordinate hit; for floor plane hits, (x, -1, z) so VoxelCoord + HitNormal = (x, 0, z).</summary>
    public Vector3Int VoxelCoord;
    public Vector3Int HitNormal;
    /// <summary>0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X.</summary>
    public int        FaceDir;
    public float      Distance;
    public Vector3    HitPoint;

    public Vector3Int AdjacentPlacementCoord => VoxelCoord + HitNormal;
}

public static class MicroVoxelRaycaster
{
    /// <summary>
    /// Raycasts <paramref name="modelRay"/> (in [0, 1]^3 model space) against all visible
    /// parts of <paramref name="model"/> (or only <paramref name="restrictToPartIndex"/> if >= 0).
    /// Falls back to the Y = 0 floor grid inside [0, 1] × [0, 1] when <paramref name="includeFloorFallback"/> is true.
    /// </summary>
    public static MicroVoxelHit Raycast(
        MicroVoxelModelAsset model,
        Ray modelRay,
        int restrictToPartIndex = -1,
        bool includeFloorFallback = true)
    {
        var best = new MicroVoxelHit { Distance = float.MaxValue, PartIndex = -1 };
        if (model == null) return best;

        int res = model.resolution;
        if (model.parts != null)
        {
            for (int i = 0; i < model.parts.Count; i++)
            {
                if (restrictToPartIndex >= 0 && i != restrictToPartIndex) continue;
                var part = model.parts[i];
                if (part == null || !part.visible) continue;

                if (RaycastGrid(part.voxels, res, modelRay, i, out MicroVoxelHit hit) && hit.Distance < best.Distance)
                    best = hit;
            }
        }

        if (!best.Hit && includeFloorFallback)
        {
            if (TryRaycastFloorPlane(modelRay, res, out MicroVoxelHit floorHit))
                return floorHit;
        }

        return best;
    }

    /// <summary>
    /// Exact 3D DDA traversal of a single res^3 grid occupying [0, 1]^3 in model space.
    /// </summary>
    public static bool RaycastGrid(byte[] voxels, int res, Ray modelRay, int partIndex, out MicroVoxelHit hit)
    {
        hit = default;
        if (voxels == null || voxels.Length < res * res * res)
            return false;

        Vector3 dir = modelRay.direction;
        if (dir.sqrMagnitude < 1e-10f) return false;
        dir.Normalize();

        // Scale ray into continuous voxel coordinates [0..res]^3
        Vector3 origin = modelRay.origin * res;
        Vector3 boxMin = Vector3.zero;
        Vector3 boxMax = new Vector3(res, res, res);

        if (!IntersectAABB(origin, dir, boxMin, boxMax, out float tEnter, out float tExit, out Vector3Int entryNormal))
            return false;

        if (tExit < 0f) return false;

        float tStart = Mathf.Max(0f, tEnter);
        // Tiny push inside the box so FloorToInt lands cleanly in the entry cell
        Vector3 startPos = origin + dir * (tStart + 1e-4f);

        int x = Mathf.Clamp(Mathf.FloorToInt(startPos.x), 0, res - 1);
        int y = Mathf.Clamp(Mathf.FloorToInt(startPos.y), 0, res - 1);
        int z = Mathf.Clamp(Mathf.FloorToInt(startPos.z), 0, res - 1);

        // Immediate hit on boundary entry voxel
        if (voxels[MicroVoxelPart.GetIndex(x, y, z, res)] != 0)
        {
            Vector3Int n = entryNormal != Vector3Int.zero ? entryNormal : DominantReverseNormal(dir);
            hit = new MicroVoxelHit
            {
                Hit           = true,
                HitFloorPlane = false,
                PartIndex     = partIndex,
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

        float nextBoundaryX = stepX > 0 ? (x + 1) : x;
        float nextBoundaryY = stepY > 0 ? (y + 1) : y;
        float nextBoundaryZ = stepZ > 0 ? (z + 1) : z;

        float tMaxX = stepX != 0 ? (nextBoundaryX - origin.x) / dir.x : float.MaxValue;
        float tMaxY = stepY != 0 ? (nextBoundaryY - origin.y) / dir.y : float.MaxValue;
        float tMaxZ = stepZ != 0 ? (nextBoundaryZ - origin.z) / dir.z : float.MaxValue;

        int maxSteps = res * 3 + 4;
        for (int s = 0; s < maxSteps; s++)
        {
            float tHit;
            Vector3Int n;

            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                tHit = tMaxX;
                x += stepX;
                tMaxX += tDeltaX;
                n = new Vector3Int(-stepX, 0, 0);
            }
            else if (tMaxY <= tMaxZ)
            {
                tHit = tMaxY;
                y += stepY;
                tMaxY += tDeltaY;
                n = new Vector3Int(0, -stepY, 0);
            }
            else
            {
                tHit = tMaxZ;
                z += stepZ;
                tMaxZ += tDeltaZ;
                n = new Vector3Int(0, 0, -stepZ);
            }

            if ((uint)x >= (uint)res || (uint)y >= (uint)res || (uint)z >= (uint)res)
                return false;

            if (voxels[MicroVoxelPart.GetIndex(x, y, z, res)] != 0)
            {
                hit = new MicroVoxelHit
                {
                    Hit           = true,
                    HitFloorPlane = false,
                    PartIndex     = partIndex,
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

    public static bool TryRaycastFloorPlane(Ray modelRay, int res, out MicroVoxelHit hit)
    {
        hit = default;
        if (Mathf.Abs(modelRay.direction.y) < 1e-5f)
            return false;

        float t = -modelRay.origin.y / modelRay.direction.y;
        if (t <= 0f) return false;

        Vector3 pt = modelRay.origin + modelRay.direction * t;
        if (pt.x < 0f || pt.x > 1f || pt.z < 0f || pt.z > 1f)
            return false;

        int vx = Mathf.Clamp(Mathf.FloorToInt(pt.x * res), 0, res - 1);
        int vz = Mathf.Clamp(Mathf.FloorToInt(pt.z * res), 0, res - 1);

        hit = new MicroVoxelHit
        {
            Hit           = true,
            HitFloorPlane = true,
            PartIndex     = -1,
            VoxelCoord    = new Vector3Int(vx, -1, vz), // AdjacentPlacementCoord => (vx, 0, vz)
            HitNormal     = Vector3Int.up,
            FaceDir       = 0,
            Distance      = t,
            HitPoint      = pt
        };
        return true;
    }

    /// <summary>Intersects a ray with an infinite plane defined by point and normal.</summary>
    public static bool TryIntersectPlane(Ray ray, Vector3 planePoint, Vector3 planeNormal, out Vector3 hitPoint)
    {
        float denom = Vector3.Dot(ray.direction, planeNormal);
        if (Mathf.Abs(denom) < 1e-5f)
        {
            hitPoint = default;
            return false;
        }
        float t = Vector3.Dot(planePoint - ray.origin, planeNormal) / denom;
        if (t < 0f)
        {
            hitPoint = default;
            return false;
        }
        hitPoint = ray.origin + ray.direction * t;
        return true;
    }

    /// <summary>
    /// Computes the scalar parameter along axis (axisOrigin + s * axisDir) closest to <paramref name="ray"/>.
    /// Useful for 3D Box Extrude normal pulls and interactive Pivot axis gizmos.
    /// </summary>
    public static float ClosestParamOnAxis(Ray ray, Vector3 axisOrigin, Vector3 axisDir)
    {
        Vector3 u = axisDir.normalized;
        Vector3 v = ray.direction.normalized;
        Vector3 w = axisOrigin - ray.origin;

        float b = Vector3.Dot(u, v);
        float d = Vector3.Dot(u, w);
        float e = Vector3.Dot(v, w);
        float denom = 1f - b * b;

        if (denom < 1e-5f) return 0f;
        return (b * e - d) / denom;
    }

    private static bool IntersectAABB(
        Vector3 origin, Vector3 dir, Vector3 min, Vector3 max,
        out float tEnter, out float tExit, out Vector3Int entryNormal)
    {
        tEnter = float.MinValue;
        tExit  = float.MaxValue;
        entryNormal = Vector3Int.zero;

        // X slab
        if (!TestSlab(origin.x, dir.x, min.x, max.x, Vector3Int.left, Vector3Int.right, ref tEnter, ref tExit, ref entryNormal))
            return false;
        // Y slab
        if (!TestSlab(origin.y, dir.y, min.y, max.y, Vector3Int.down, Vector3Int.up, ref tEnter, ref tExit, ref entryNormal))
            return false;
        // Z slab
        if (!TestSlab(origin.z, dir.z, min.z, max.z, new Vector3Int(0, 0, -1), Vector3Int.forward, ref tEnter, ref tExit, ref entryNormal))
            return false;

        return tEnter <= tExit;
    }

    private static bool TestSlab(
        float o, float d, float min, float max,
        Vector3Int negNormal, Vector3Int posNormal,
        ref float tEnter, ref float tExit, ref Vector3Int entryNormal)
    {
        if (Mathf.Abs(d) < 1e-8f)
            return o >= min && o <= max;

        float invD = 1f / d;
        float t1 = (min - o) * invD;
        float t2 = (max - o) * invD;
        Vector3Int n = negNormal;

        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
            n = posNormal;
        }

        if (t1 > tEnter)
        {
            tEnter      = t1;
            entryNormal = n;
        }
        if (t2 < tExit)
            tExit = t2;

        return tEnter <= tExit;
    }

    private static Vector3Int DominantReverseNormal(Vector3 dir)
    {
        float ax = Mathf.Abs(dir.x);
        float ay = Mathf.Abs(dir.y);
        float az = Mathf.Abs(dir.z);
        if (ax >= ay && ax >= az) return dir.x > 0f ? Vector3Int.left : Vector3Int.right;
        if (ay >= az)             return dir.y > 0f ? Vector3Int.down : Vector3Int.up;
        return dir.z > 0f ? new Vector3Int(0, 0, -1) : Vector3Int.forward;
    }
}
