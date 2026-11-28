using System;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelVisibilityGraph — Minecraft / Sodium-style Advanced Cave Culling BFS.
//
//  Uses the 15-bit face-to-face visibility bitmask computed inside
//  BurstBinaryGreedyMeshJob for every 16×16×16 LOD0 subchunk.
//  Runs a Burst-compiled monotonic BFS from the camera's subchunk through open
//  subchunk faces intersecting the camera frustum (~0.05–0.1 ms), marking
//  BrgSubchunkRecord.CaveVisible so occluded underground caves and mountains
//  never reach GPU draw submission.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class VoxelVisibilityGraph : IDisposable
{
    private int _gridDimXZ;
    private int _gridDimY;
    private int _originChunkX;
    private int _originChunkZ;
    private int _minWorldY;

    // Dense 3D grid centered on player chunk: index = (gx * _gridDimXZ + gz) * _gridDimY + gy
    private NativeArray<ushort> _visMasks;    // 0x7FFF = open air / unmeshed conservative, 0 = solid wall
    private NativeArray<int>    _brgSlots;    // -1 = no BRG mesh in this cell
    private NativeArray<Plane>  _frustumPlanes;
    private readonly Plane[]    _managedPlanes = new Plane[6];

    private Vector3    _lastCamPos;
    private Quaternion _lastCamRot;
    private bool       _dirty = true;
    private int        _lastVisibleLod0Count;

    public int LastVisibleLod0Count => _lastVisibleLod0Count;

    public void EnsureGrid(int centerChunkX, int centerChunkZ, int radiusChunks, int sectionCount, int minWorldY)
    {
        int dimXZ = radiusChunks * 2 + 1;
        int dimY  = math.max(1, sectionCount);
        int total = dimXZ * dimXZ * dimY;

        bool sizeChanged = !_visMasks.IsCreated || _gridDimXZ != dimXZ || _gridDimY != dimY;
        if (sizeChanged)
        {
            if (_visMasks.IsCreated) _visMasks.Dispose();
            if (_brgSlots.IsCreated) _brgSlots.Dispose();
            if (!_frustumPlanes.IsCreated) _frustumPlanes = new NativeArray<Plane>(6, Allocator.Persistent);

            _visMasks = new NativeArray<ushort>(total, Allocator.Persistent);
            _brgSlots = new NativeArray<int>(total, Allocator.Persistent);
            _gridDimXZ = dimXZ;
            _gridDimY  = dimY;
        }

        _originChunkX = centerChunkX - radiusChunks;
        _originChunkZ = centerChunkZ - radiusChunks;
        _minWorldY    = minWorldY;

        ClearGrid();
    }

    public void ClearGrid()
    {
        if (!_visMasks.IsCreated) return;
        int len = _visMasks.Length;
        for (int i = 0; i < len; i++)
        {
            _visMasks[i] = 0x7FFF; // conservative open until meshed subchunk sets true mask
            _brgSlots[i] = -1;
        }
        _dirty = true;
    }

    public void SetCell(int chunkX, int sectionY, int chunkZ, ushort visMask15, int brgSlot)
    {
        if (!_visMasks.IsCreated) return;
        int gx = chunkX - _originChunkX;
        int gz = chunkZ - _originChunkZ;
        if ((uint)gx >= (uint)_gridDimXZ || (uint)gz >= (uint)_gridDimXZ || (uint)sectionY >= (uint)_gridDimY)
            return;

        int idx = (gx * _gridDimXZ + gz) * _gridDimY + sectionY;
        _visMasks[idx] = visMask15;
        _brgSlots[idx] = brgSlot;
        _dirty = true;
    }

    public void MarkDirty() => _dirty = true;

    public void UpdateVisibility(Camera cam, VoxelBatchRenderer brg, bool enabled)
    {
        if (brg == null || !_visMasks.IsCreated || brg.HighWaterMark == 0) return;

        if (!enabled || cam == null)
        {
            brg.UseCaveCulling = false;
            return;
        }

        Vector3 camPos = cam.transform.position;
        Quaternion camRot = cam.transform.rotation;

        if (!_dirty &&
            (camPos - _lastCamPos).sqrMagnitude < 0.25f &&
            Quaternion.Angle(camRot, _lastCamRot) < 0.8f)
        {
            return;
        }

        _lastCamPos = camPos;
        _lastCamRot = camRot;
        _dirty      = false;

        GeometryUtility.CalculateFrustumPlanes(cam, _managedPlanes);
        for (int i = 0; i < 6; i++) _frustumPlanes[i] = _managedPlanes[i];

        brg.UseCaveCulling = true;
        var visCountRef = new NativeReference<int>(Allocator.TempJob);
        var job = new CaveCullingBfsJob
        {
            VisMasks      = _visMasks,
            BrgSlots      = _brgSlots,
            Records       = brg.Records,
            HighWaterMark = brg.HighWaterMark,
            FrustumPlanes = _frustumPlanes,
            GridDimXZ     = _gridDimXZ,
            GridDimY      = _gridDimY,
            OriginChunkX  = _originChunkX,
            OriginChunkZ  = _originChunkZ,
            MinWorldY     = _minWorldY,
            CameraPosWS   = camPos,
            OutVisibleCnt = visCountRef
        };

        job.Run();
        _lastVisibleLod0Count = visCountRef.Value;
        visCountRef.Dispose();
    }

    public void Dispose()
    {
        if (_visMasks.IsCreated)      _visMasks.Dispose();
        if (_brgSlots.IsCreated)      _brgSlots.Dispose();
        if (_frustumPlanes.IsCreated) _frustumPlanes.Dispose();
    }

    // ── Burst BFS Cave Culling Job ────────────────────────────────────────────

    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast)]
    private unsafe struct CaveCullingBfsJob : IJob
    {
        [ReadOnly] public NativeArray<ushort> VisMasks;
        [ReadOnly] public NativeArray<int>    BrgSlots;
        public NativeArray<BrgSubchunkRecord> Records;
        public int HighWaterMark;

        [ReadOnly] public NativeArray<Plane> FrustumPlanes;

        public int    GridDimXZ;
        public int    GridDimY;
        public int    OriginChunkX;
        public int    OriginChunkZ;
        public int    MinWorldY;
        public float3 CameraPosWS;

        [WriteOnly] public NativeReference<int> OutVisibleCnt;

        private struct BfsNode
        {
            public int  CellIdx;
            public byte EntryFace; // 0..5, or 6 = seed/open
            public byte DirFlags;  // 6 bits recording directions already moved
        }

        public void Execute()
        {
            int totalCells = GridDimXZ * GridDimXZ * GridDimY;
            if (totalCells <= 0) return;

            // Reset CaveVisible to 0 for LOD0 slots (keep 1 for LOD1/LOD2)
            for (int i = 0; i < HighWaterMark; i++)
            {
                BrgSubchunkRecord rec = Records[i];
                if (rec.Active != 0 && rec.LodLevel == 0)
                {
                    rec.CaveVisible = 0;
                    Records[i] = rec;
                }
            }

            int camCX = (int)math.floor(CameraPosWS.x * (1f / 16f));
            int camCZ = (int)math.floor(CameraPosWS.z * (1f / 16f));
            int camSY = (int)math.floor((CameraPosWS.y - MinWorldY) * (1f / 16f));

            int camGX = camCX - OriginChunkX;
            int camGZ = camCZ - OriginChunkZ;

            var visited = new NativeArray<byte>(totalCells, Allocator.Temp);
            var queue   = new NativeList<BfsNode>(math.min(totalCells, 4096), Allocator.Temp);
            int visibleLod0 = 0;

            // If camera is above the world ceiling (flying high), seed all frustum-visible top sky cells!
            if (camSY >= GridDimY)
            {
                int topY = GridDimY - 1;
                for (int gx = 0; gx < GridDimXZ; gx++)
                for (int gz = 0; gz < GridDimXZ; gz++)
                {
                    if (!SubchunkInFrustum(gx, topY, gz)) continue;
                    int idx = (gx * GridDimXZ + gz) * GridDimY + topY;
                    visited[idx] = 1;
                    queue.Add(new BfsNode { CellIdx = idx, EntryFace = 0, DirFlags = 0 }); // entering from +Y sky
                }
            }
            else if (camSY < 0)
            {
                // Below world floor: seed bottom layer
                for (int gx = 0; gx < GridDimXZ; gx++)
                for (int gz = 0; gz < GridDimXZ; gz++)
                {
                    if (!SubchunkInFrustum(gx, 0, gz)) continue;
                    int idx = (gx * GridDimXZ + gz) * GridDimY;
                    visited[idx] = 1;
                    queue.Add(new BfsNode { CellIdx = idx, EntryFace = 1, DirFlags = 0 });
                }
            }
            else
            {
                // Normal in-world camera: seed the camera's subchunk + immediate 1-subchunk shell
                // so grazing a subchunk border never causes a 1-frame pop.
                int gx0 = math.clamp(camGX - 1, 0, GridDimXZ - 1);
                int gx1 = math.clamp(camGX + 1, 0, GridDimXZ - 1);
                int gz0 = math.clamp(camGZ - 1, 0, GridDimXZ - 1);
                int gz1 = math.clamp(camGZ + 1, 0, GridDimXZ - 1);
                int gy0 = math.clamp(camSY - 1, 0, GridDimY - 1);
                int gy1 = math.clamp(camSY + 1, 0, GridDimY - 1);

                for (int gx = gx0; gx <= gx1; gx++)
                for (int gz = gz0; gz <= gz1; gz++)
                for (int gy = gy0; gy <= gy1; gy++)
                {
                    int idx = (gx * GridDimXZ + gz) * GridDimY + gy;
                    visited[idx] = 1;
                    queue.Add(new BfsNode { CellIdx = idx, EntryFace = 6, DirFlags = 0 });
                }
            }

            // Face mapping matches BurstBinaryGreedyMesher:
            //   0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X
            int* dX   = stackalloc int[6] { 0,  0, 0,  0, -1, 1 };
            int* dY   = stackalloc int[6] { 1, -1, 0,  0,  0, 0 };
            int* dZ   = stackalloc int[6] { 0,  0, 1, -1,  0, 0 };
            int* opp  = stackalloc int[6] { 1,  0, 3,  2,  5, 4 };

            int head = 0;
            while (head < queue.Length)
            {
                BfsNode node = queue[head++];
                int cellIdx = node.CellIdx;

                int slot = BrgSlots[cellIdx];
                if (slot >= 0 && slot < HighWaterMark)
                {
                    BrgSubchunkRecord rec = Records[slot];
                    if (rec.Active != 0 && rec.CaveVisible == 0)
                    {
                        rec.CaveVisible = 1;
                        Records[slot] = rec;
                        visibleLod0++;
                    }
                }

                ushort mask = VisMasks[cellIdx];
                if (mask == 0 && node.EntryFace != 6) continue; // completely opaque blocker

                int colIdx = cellIdx / GridDimY;
                int gy = cellIdx - colIdx * GridDimY;
                int gx = colIdx / GridDimXZ;
                int gz = colIdx - gx * GridDimXZ;

                for (int outFace = 0; outFace < 6; outFace++)
                {
                    if (outFace == node.EntryFace) continue;

                    // Horizontal monotonicity only (+Z/-Z/-X/+X cannot U-turn).
                    // Vertical (+Y/-Y) is NOT locked so sightlines can crest over hills and
                    // drop into valleys behind them (preventing black bands before LOD1!),
                    // while solid ground layers (VisMask = 0) still block underground caves.
                    if (outFace >= 2 && (node.DirFlags & (1 << opp[outFace])) != 0) continue;

                    // Visibility graph check: can sight cross from EntryFace to outFace inside this subchunk?
                    if (node.EntryFace < 6 && !FacesConnected(mask, node.EntryFace, outFace))
                        continue;

                    int ngx = gx + dX[outFace];
                    int ngy = gy + dY[outFace];
                    int ngz = gz + dZ[outFace];

                    if ((uint)ngx >= (uint)GridDimXZ || (uint)ngz >= (uint)GridDimXZ || (uint)ngy >= (uint)GridDimY)
                        continue;

                    int nIdx = (ngx * GridDimXZ + ngz) * GridDimY + ngy;
                    if (visited[nIdx] != 0) continue;

                    if (!SubchunkInFrustum(ngx, ngy, ngz)) continue;

                    visited[nIdx] = 1;
                    byte nextDirFlags = outFace >= 2
                        ? (byte)(node.DirFlags | (1 << outFace))
                        : node.DirFlags;
                    queue.Add(new BfsNode
                    {
                        CellIdx   = nIdx,
                        EntryFace = (byte)opp[outFace],
                        DirFlags  = nextDirFlags
                    });
                }
            }

            visited.Dispose();
            queue.Dispose();
            OutVisibleCnt.Value = visibleLod0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool FacesConnected(ushort mask, int fA, int fB)
        {
            if (fA == fB) return true;
            if (fA > fB) { int tmp = fA; fA = fB; fB = tmp; }
            // Pair index for 0 <= a < b < 6:
            // a=0: b=1..5 → 0..4
            // a=1: b=2..5 → 5..8
            // a=2: b=3..5 → 9..11
            // a=3: b=4..5 → 12..13
            // a=4: b=5    → 14
            int bit = fA * (11 - fA) / 2 + (fB - fA - 1);
            return (mask & (1 << bit)) != 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool SubchunkInFrustum(int gx, int gy, int gz)
        {
            float3 center = new float3(
                (OriginChunkX + gx) * 16f + 8f,
                MinWorldY + gy * 16f + 8f,
                (OriginChunkZ + gz) * 16f + 8f);
            // Conservative +4m margin so rapid rotation never clips grazing subchunks
            float3 extents = new float3(12f, 12f, 12f);

            for (int p = 0; p < 6; p++)
            {
                Plane plane = FrustumPlanes[p];
                float3 n = plane.normal;
                float r = math.dot(math.abs(n), extents);
                float d = math.dot(n, center) + plane.distance;
                if (d + r < 0f) return false;
            }
            return true;
        }
    }
}
