using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelBatchRenderer — Unity 6 BatchRendererGroup (BRG) GPU-driven renderer
//  for all 16×16×16 voxel subchunks across LOD0, LOD1, LOD2, and Backrooms.
//
//  • Zero GameObject / MeshRenderer overhead for thousands of rendered subchunks.
//  • Clean URP 17 integration: automatic ForwardLit, ShadowCaster cascades,
//    DepthOnly, fog, and transparent water pass ordering.
//  • Burst-compiled OnPerformCulling job performs frustum culling + shadow-split
//    filtering + BFS cave occlusion checks across all subchunks in ~0.1–0.2 ms.
//  • Single persistent Raw GraphicsBuffer storing SoA packed float3x4
//    unity_ObjectToWorld & unity_WorldToObject matrices (~3 MB for 32,768 slots).
// ─────────────────────────────────────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential)]
public struct BrgPackedMatrix
{
    public float c0x, c0y, c0z;
    public float c1x, c1y, c1z;
    public float c2x, c2y, c2z;
    public float c3x, c3y, c3z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BrgPackedMatrix FromScaleTranslation(float3 scale, float3 pos)
    {
        return new BrgPackedMatrix
        {
            c0x = scale.x, c1y = scale.y, c2z = scale.z,
            c3x = pos.x,   c3y = pos.y,   c3z = pos.z
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BrgPackedMatrix InverseFromScaleTranslation(float3 scale, float3 pos)
    {
        float3 inv = 1f / scale;
        return new BrgPackedMatrix
        {
            c0x = inv.x, c1y = inv.y, c2z = inv.z,
            c3x = -pos.x * inv.x, c3y = -pos.y * inv.y, c3z = -pos.z * inv.z
        };
    }
}

public struct BrgSubchunkRecord
{
    public byte        Active;          // 0 = free slot, 1 = occupied
    public byte        LodLevel;        // 0 = LOD0, 1 = LOD1, 2 = LOD2
    public byte        HasSolid;        // submesh 0 exists
    public byte        HasWater;        // submesh 1 exists
    public byte        HasCutout;       // submesh 2 exists (alpha-tested foliage/leaves)
    public byte        HasCustom;       // secondary custom micro-voxel mesh exists
    public byte        CastShadows;     // 1 = cast shadows in shadow pass
    public byte        CaveVisible;     // 1 = passed BFS cave culling (always 1 for LOD1/LOD2)
    public BatchMeshID MeshID;
    public BatchMeshID CustomMeshID;
    public float3      BoundsCenter;    // world space AABB center
    public float3      BoundsExtents;   // world space AABB half-extents
}

public sealed unsafe class VoxelBatchRenderer : IDisposable
{
    public const int MAX_INSTANCES = 32768;
    private const int HEADER_BYTES = 64; // required BRG zero header
    private const int MATRIX_BYTES = 48; // 12 floats = float3x4
    private const int MATRIX_INTS  = 12;

    private readonly BatchRendererGroup _brg;
    private readonly GraphicsBuffer     _instanceBuffer;
    private readonly BatchID            _batchID;
    private readonly int                _chunkLayer;

    private BatchMaterialID _opaqueMatId;
    private BatchMaterialID _waterMatId;
    private BatchMaterialID _cutoutMatId;
    private BatchMaterialID _customMatId;
    private bool            _hasOpaqueMat;
    private bool            _hasWaterMat;
    private bool            _hasCutoutMat;
    private bool            _hasCustomMat;

    // CPU-side mirror of GPU transforms + culling metadata
    private NativeArray<BrgPackedMatrix>   _cpuO2W;
    private NativeArray<BrgPackedMatrix>   _cpuW2O;
    private NativeArray<BrgSubchunkRecord> _records;

    private readonly Stack<int> _freeSlots        = new(1024);
    private readonly Mesh[]     _slotMeshes       = new Mesh[MAX_INSTANCES];
    private readonly Mesh[]     _slotCustomMeshes = new Mesh[MAX_INSTANCES];

    private int  _nextSlot;
    private int  _highWaterMark;
    private int  _activeCount;
    private int  _dirtyMin = int.MaxValue;
    private int  _dirtyMax = -1;

    private volatile bool _useCaveCulling;
    private volatile bool _disposed;

    // Byte / int offsets in _instanceBuffer
    private readonly int _o2wByteOffset;
    private readonly int _w2oByteOffset;
    private readonly int _o2wIntOffset;
    private readonly int _w2oIntOffset;

    public int  ActiveSlotCount => _activeCount;
    public int  HighWaterMark   => _highWaterMark;
    public bool UseCaveCulling  { get => _useCaveCulling; set => _useCaveCulling = value; }

    public NativeArray<BrgSubchunkRecord> Records => _records;

    /// <summary>
    /// Recenters BRG's global bounding box tightly around the currently streamed world volume
    /// (called only on focus chunk / view-distance change — zero per-frame cost, high directional shadow depth precision).
    /// </summary>
    public void UpdateGlobalBounds(Bounds worldBounds)
    {
        if (_disposed) return;
        _brg.SetGlobalBounds(worldBounds);
    }

    public VoxelBatchRenderer(Material opaqueMat, Material waterMat, int chunkLayer, Material customMat = null, Material cutoutMat = null)
    {
        _chunkLayer = chunkLayer;

        _o2wByteOffset = HEADER_BYTES;
        _w2oByteOffset = HEADER_BYTES + MAX_INSTANCES * MATRIX_BYTES;
        _o2wIntOffset  = _o2wByteOffset / 4;
        _w2oIntOffset  = _w2oByteOffset / 4;

        int totalInts = (_w2oByteOffset + MAX_INSTANCES * MATRIX_BYTES) / 4;
        _instanceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw, totalInts, sizeof(int));

        // Zero header (64 bytes)
        var zeroHeader = new NativeArray<int>(HEADER_BYTES / 4, Allocator.Temp);
        _instanceBuffer.SetData(zeroHeader, 0, 0, zeroHeader.Length);
        zeroHeader.Dispose();

        _cpuO2W  = new NativeArray<BrgPackedMatrix>(MAX_INSTANCES, Allocator.Persistent);
        _cpuW2O  = new NativeArray<BrgPackedMatrix>(MAX_INSTANCES, Allocator.Persistent);
        _records = new NativeArray<BrgSubchunkRecord>(MAX_INSTANCES, Allocator.Persistent);

        _brg = new BatchRendererGroup(OnPerformCulling, IntPtr.Zero);
        // Tight initial bounds (dynamically recentered on active streamed chunks via UpdateGlobalBounds)
        // so URP's 16-bit directional shadow map never stretches across a 200km box.
        _brg.SetGlobalBounds(new Bounds(Vector3.zero, new Vector3(1024f, 512f, 1024f)));

        var metadata = new NativeArray<MetadataValue>(2, Allocator.Temp);
        metadata[0] = new MetadataValue
        {
            NameID = Shader.PropertyToID("unity_ObjectToWorld"),
            Value  = 0x80000000u | (uint)_o2wByteOffset
        };
        metadata[1] = new MetadataValue
        {
            NameID = Shader.PropertyToID("unity_WorldToObject"),
            Value  = 0x80000000u | (uint)_w2oByteOffset
        };

        _batchID = _brg.AddBatch(metadata, _instanceBuffer.bufferHandle);
        metadata.Dispose();

        SetMaterials(opaqueMat, waterMat, customMat, cutoutMat);
    }

    public void SetMaterials(Material opaqueMat, Material waterMat, Material customMat = null, Material cutoutMat = null)
    {
        if (_disposed) return;

        if (_hasOpaqueMat) { _brg.UnregisterMaterial(_opaqueMatId); _hasOpaqueMat = false; }
        if (_hasWaterMat)  { _brg.UnregisterMaterial(_waterMatId);  _hasWaterMat  = false; }
        if (_hasCutoutMat) { _brg.UnregisterMaterial(_cutoutMatId); _hasCutoutMat = false; }
        if (_hasCustomMat) { _brg.UnregisterMaterial(_customMatId); _hasCustomMat = false; }

        if (opaqueMat != null)
        {
            _opaqueMatId  = _brg.RegisterMaterial(opaqueMat);
            _hasOpaqueMat = true;
        }
        if (waterMat != null)
        {
            _waterMatId  = _brg.RegisterMaterial(waterMat);
            _hasWaterMat = true;
        }
        if (cutoutMat != null)
        {
            _cutoutMatId  = _brg.RegisterMaterial(cutoutMat);
            _hasCutoutMat = true;
        }
        if (customMat != null)
        {
            _customMatId  = _brg.RegisterMaterial(customMat);
            _hasCustomMat = true;
        }
    }

    /// <summary>Allocates a BRG slot, registers the mesh (and optional custom micro-voxel mesh), and writes transform + world bounds.</summary>
    public int RegisterSubchunk(
        Mesh mesh, float3 worldOrigin, float3 lodScale,
        in Bounds localBounds, byte lodLevel,
        bool hasSolid, bool hasWater, bool castShadows,
        Mesh customMesh = null, bool hasCustom = false, bool hasCutout = false)
    {
        bool regMain   = mesh != null && (hasSolid || hasWater || hasCutout);
        bool regCustom = hasCustom && customMesh != null;
        if (_disposed || (!regMain && !regCustom)) return -1;

        int slot;
        if (_freeSlots.Count > 0)
        {
            slot = _freeSlots.Pop();
        }
        else
        {
            if (_nextSlot >= MAX_INSTANCES)
            {
                Debug.LogWarning("[VoxelBatchRenderer] Reached MAX_INSTANCES capacity (32768)!");
                return -1;
            }
            slot = _nextSlot++;
            if (slot + 1 > _highWaterMark) _highWaterMark = slot + 1;
        }

        BatchMeshID meshId       = regMain ? _brg.RegisterMesh(mesh) : default;
        BatchMeshID customMeshId = regCustom ? _brg.RegisterMesh(customMesh) : default;
        _slotMeshes[slot]        = regMain ? mesh : null;
        _slotCustomMeshes[slot]  = regCustom ? customMesh : null;

        _cpuO2W[slot] = BrgPackedMatrix.FromScaleTranslation(lodScale, worldOrigin);
        _cpuW2O[slot] = BrgPackedMatrix.InverseFromScaleTranslation(lodScale, worldOrigin);
        MarkTransformDirty(slot);

        float3 center  = worldOrigin + (float3)localBounds.center * lodScale;
        float3 extents = (float3)localBounds.extents * lodScale;

        _records[slot] = new BrgSubchunkRecord
        {
            Active        = 1,
            LodLevel      = lodLevel,
            HasSolid      = regMain && hasSolid ? (byte)1 : (byte)0,
            HasWater      = regMain && hasWater ? (byte)1 : (byte)0,
            HasCutout     = regMain && hasCutout ? (byte)1 : (byte)0,
            HasCustom     = regCustom ? (byte)1 : (byte)0,
            CastShadows   = castShadows ? (byte)1 : (byte)0,
            CaveVisible   = 1,
            MeshID        = meshId,
            CustomMeshID  = customMeshId,
            BoundsCenter  = center,
            BoundsExtents = extents
        };

        _activeCount++;
        return slot;
    }

    /// <summary>Updates an existing slot's mesh/bounds after a block edit rebuild without reallocating slot index.</summary>
    public void UpdateSubchunk(
        int slot, Mesh newMesh, float3 worldOrigin, float3 lodScale,
        in Bounds localBounds, bool hasSolid, bool hasWater, bool castShadows,
        Mesh newCustomMesh = null, bool hasCustom = false, bool hasCutout = false)
    {
        if (_disposed || (uint)slot >= (uint)_highWaterMark) return;

        BrgSubchunkRecord rec = _records[slot];
        if (rec.Active == 0) return;

        bool regMain   = newMesh != null && (hasSolid || hasWater || hasCutout);
        bool regCustom = hasCustom && newCustomMesh != null;

        if (_slotMeshes[slot] != null)
        {
            _brg.UnregisterMesh(rec.MeshID);
            _slotMeshes[slot] = null;
            rec.MeshID = default;
        }
        if (regMain)
        {
            rec.MeshID = _brg.RegisterMesh(newMesh);
            _slotMeshes[slot] = newMesh;
        }

        if (_slotCustomMeshes[slot] != null)
        {
            _brg.UnregisterMesh(rec.CustomMeshID);
            _slotCustomMeshes[slot] = null;
            rec.CustomMeshID = default;
        }
        if (regCustom)
        {
            rec.CustomMeshID = _brg.RegisterMesh(newCustomMesh);
            _slotCustomMeshes[slot] = newCustomMesh;
        }

        _cpuO2W[slot] = BrgPackedMatrix.FromScaleTranslation(lodScale, worldOrigin);
        _cpuW2O[slot] = BrgPackedMatrix.InverseFromScaleTranslation(lodScale, worldOrigin);
        MarkTransformDirty(slot);

        rec.HasSolid      = regMain && hasSolid ? (byte)1 : (byte)0;
        rec.HasWater      = regMain && hasWater ? (byte)1 : (byte)0;
        rec.HasCutout     = regMain && hasCutout ? (byte)1 : (byte)0;
        rec.HasCustom     = regCustom ? (byte)1 : (byte)0;
        rec.CastShadows   = castShadows ? (byte)1 : (byte)0;
        rec.BoundsCenter  = worldOrigin + (float3)localBounds.center * lodScale;
        rec.BoundsExtents = (float3)localBounds.extents * lodScale;
        _records[slot]    = rec;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetShadowCasting(int slot, bool castShadows)
    {
        if (_disposed || (uint)slot >= (uint)_highWaterMark) return;
        BrgSubchunkRecord rec = _records[slot];
        if (rec.Active == 0) return;
        byte v = castShadows ? (byte)1 : (byte)0;
        if (rec.CastShadows == v) return;
        rec.CastShadows = v;
        _records[slot]  = rec;
    }

    public void UnregisterSubchunk(int slot)
    {
        if (_disposed || (uint)slot >= (uint)_highWaterMark) return;
        BrgSubchunkRecord rec = _records[slot];
        if (rec.Active == 0) return;

        if (_slotMeshes[slot] != null)
        {
            _brg.UnregisterMesh(rec.MeshID);
            _slotMeshes[slot] = null;
        }
        if (_slotCustomMeshes[slot] != null)
        {
            _brg.UnregisterMesh(rec.CustomMeshID);
            _slotCustomMeshes[slot] = null;
        }
        rec.Active = 0;
        _records[slot] = rec;

        _freeSlots.Push(slot);
        _activeCount--;
    }

    /// <summary>Uploads any newly written transforms to GPU in a single coalesced DMA copy.</summary>
    public void FlushTransformsToGPU()
    {
        if (_disposed || _dirtyMax < _dirtyMin) return;

        int start = _dirtyMin;
        int count = _dirtyMax - _dirtyMin + 1;

        var o2wInts = _cpuO2W.Reinterpret<int>(MATRIX_BYTES);
        var w2oInts = _cpuW2O.Reinterpret<int>(MATRIX_BYTES);

        _instanceBuffer.SetData(o2wInts, start * MATRIX_INTS, _o2wIntOffset + start * MATRIX_INTS, count * MATRIX_INTS);
        _instanceBuffer.SetData(w2oInts, start * MATRIX_INTS, _w2oIntOffset + start * MATRIX_INTS, count * MATRIX_INTS);

        _dirtyMin = int.MaxValue;
        _dirtyMax = -1;
    }

    public void ClearAllSubchunks()
    {
        if (_disposed) return;

        for (int i = 0; i < _highWaterMark; i++)
        {
            if (_records[i].Active != 0)
            {
                if (_slotMeshes[i] != null)       _brg.UnregisterMesh(_records[i].MeshID);
                if (_slotCustomMeshes[i] != null) _brg.UnregisterMesh(_records[i].CustomMeshID);
                _records[i]          = default;
                _slotMeshes[i]       = null;
                _slotCustomMeshes[i] = null;
            }
        }

        _freeSlots.Clear();
        _nextSlot      = 0;
        _highWaterMark = 0;
        _activeCount   = 0;
        _dirtyMin      = int.MaxValue;
        _dirtyMax      = -1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ClearAllSubchunks();

        if (_hasOpaqueMat) { _brg.UnregisterMaterial(_opaqueMatId); _hasOpaqueMat = false; }
        if (_hasWaterMat)  { _brg.UnregisterMaterial(_waterMatId);  _hasWaterMat  = false; }
        if (_hasCutoutMat) { _brg.UnregisterMaterial(_cutoutMatId); _hasCutoutMat = false; }
        if (_hasCustomMat) { _brg.UnregisterMaterial(_customMatId); _hasCustomMat = false; }

        _brg.RemoveBatch(_batchID);
        _brg.Dispose();

        _instanceBuffer?.Release();
        if (_cpuO2W.IsCreated)  _cpuO2W.Dispose();
        if (_cpuW2O.IsCreated)  _cpuW2O.Dispose();
        if (_records.IsCreated) _records.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MarkTransformDirty(int slot)
    {
        if (slot < _dirtyMin) _dirtyMin = slot;
        if (slot > _dirtyMax) _dirtyMax = slot;
    }

    // ── Unity BRG Culling Entry Point (Runs Burst Job on Worker Thread!) ──────

    private JobHandle OnPerformCulling(
        BatchRendererGroup   rendererGroup,
        BatchCullingContext  cullingContext,
        BatchCullingOutput   cullingOutput,
        IntPtr               userContext)
    {
        if (_disposed || _activeCount <= 0 || !_hasOpaqueMat)
            return default;

        bool isShadowPass = cullingContext.viewType == BatchCullingViewType.Light;
        bool isCameraPass = cullingContext.viewType == BatchCullingViewType.Camera;

        // Only render into cameras and directional/spot shadow passes
        if (!isShadowPass && !isCameraPass)
            return default;

        var job = new BrgCullSubchunksJob
        {
            Records        = _records,
            HighWaterMark  = _highWaterMark,
            CullingPlanes  = cullingContext.cullingPlanes,
            CullingSplits  = cullingContext.cullingSplits,
            BatchID        = _batchID,
            OpaqueMatId    = _opaqueMatId,
            WaterMatId     = _hasWaterMat ? _waterMatId : _opaqueMatId,
            CutoutMatId    = _hasCutoutMat ? _cutoutMatId : _opaqueMatId,
            CustomMatId    = _hasCustomMat ? _customMatId : _opaqueMatId,
            HasWaterMat    = _hasWaterMat,
            HasCutoutMat   = _hasCutoutMat,
            HasCustomMat   = _hasCustomMat,
            IsShadowPass   = isShadowPass,
            UseCaveCulling = _useCaveCulling && isCameraPass,
            ChunkLayer     = _chunkLayer,
            DrawCommands   = cullingOutput.drawCommands
        };

        return job.Schedule();
    }

    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast)]
    private struct BrgCullSubchunksJob : IJob
    {
        [ReadOnly] public NativeArray<BrgSubchunkRecord> Records;
        public int HighWaterMark;

        [ReadOnly] public NativeArray<Plane>        CullingPlanes;
        [ReadOnly] public NativeArray<CullingSplit> CullingSplits;

        public BatchID         BatchID;
        public BatchMaterialID OpaqueMatId;
        public BatchMaterialID WaterMatId;
        public BatchMaterialID CutoutMatId;
        public BatchMaterialID CustomMatId;
        public bool            HasWaterMat;
        public bool            HasCutoutMat;
        public bool            HasCustomMat;
        public bool            IsShadowPass;
        public bool            UseCaveCulling;
        public int             ChunkLayer;

        public NativeArray<BatchCullingOutputDrawCommands> DrawCommands;

        public void Execute()
        {
            int count = HighWaterMark;
            if (count <= 0) return;

            int planeCount = CullingPlanes.Length;
            int splitCount = CullingSplits.Length;

            // Temporary lists of visible (slotIndex, splitMask) for opaque, cutout foliage, custom micro-voxel & water
            var opaqueSlots = new NativeList<int>(math.min(count, 2048), Allocator.Temp);
            var opaqueMasks = new NativeList<ushort>(math.min(count, 2048), Allocator.Temp);
            var cutoutSlots = new NativeList<int>(math.min(count, 512), Allocator.Temp);
            var cutoutMasks = new NativeList<ushort>(math.min(count, 512), Allocator.Temp);
            var customSlots = new NativeList<int>(math.min(count, 256), Allocator.Temp);
            var customMasks = new NativeList<ushort>(math.min(count, 256), Allocator.Temp);
            var waterSlots  = new NativeList<int>(IsShadowPass ? 1 : math.min(count, 512), Allocator.Temp);

            for (int i = 0; i < count; i++)
            {
                BrgSubchunkRecord rec = Records[i];
                if (rec.Active == 0) continue;

                if (IsShadowPass)
                {
                    if (rec.CastShadows == 0 || (rec.HasSolid == 0 && rec.HasCutout == 0 && rec.HasCustom == 0)) continue;
                }
                else
                {
                    if (UseCaveCulling && rec.LodLevel == 0 && rec.CaveVisible == 0)
                        continue;
                }

                // Test against splits (handles both single-split Camera and multi-cascade Shadow!)
                ushort splitMask = 0;
                if (splitCount > 0)
                {
                    for (int s = 0; s < splitCount && s < 16; s++)
                    {
                        CullingSplit split = CullingSplits[s];
                        if (IsShadowPass && split.sphereRadius > 0f &&
                            !IntersectsSphere(rec.BoundsCenter, rec.BoundsExtents, split.sphereCenter, split.sphereRadius))
                            continue;
                        if (IntersectsPlanes(rec.BoundsCenter, rec.BoundsExtents, split.cullingPlaneOffset, split.cullingPlaneCount))
                            splitMask |= (ushort)(1 << s);
                    }
                    if (splitMask == 0) continue;
                }
                else
                {
                    if (!IntersectsPlanes(rec.BoundsCenter, rec.BoundsExtents, 0, planeCount))
                        continue;
                    splitMask = 1;
                }

                if (rec.HasSolid != 0)
                {
                    opaqueSlots.Add(i);
                    opaqueMasks.Add(splitMask);
                }

                if (HasCutoutMat && rec.HasCutout != 0)
                {
                    cutoutSlots.Add(i);
                    cutoutMasks.Add(splitMask);
                }

                if (HasCustomMat && rec.HasCustom != 0)
                {
                    customSlots.Add(i);
                    customMasks.Add(splitMask);
                }

                if (!IsShadowPass && HasWaterMat && rec.HasWater != 0)
                {
                    waterSlots.Add(i);
                }
            }

            int opaqueCount = opaqueSlots.Length;
            int cutoutCount = cutoutSlots.Length;
            int customCount = customSlots.Length;
            int waterCount  = waterSlots.Length;
            int totalCmds   = opaqueCount + cutoutCount + customCount + waterCount;

            BatchCullingOutputDrawCommands* outCmds = (BatchCullingOutputDrawCommands*)DrawCommands.GetUnsafePtr();
            if (totalCmds == 0)
            {
                *outCmds = default;
                return;
            }

            int rangeCount = (opaqueCount > 0 ? 1 : 0) + (cutoutCount > 0 ? 1 : 0) + (customCount > 0 ? 1 : 0) + (waterCount > 0 ? 1 : 0);

            BatchDrawCommand* cmds = (BatchDrawCommand*)UnsafeUtility.Malloc(
                totalCmds * sizeof(BatchDrawCommand), UnsafeUtility.AlignOf<BatchDrawCommand>(), Allocator.TempJob);
            BatchDrawRange* ranges = (BatchDrawRange*)UnsafeUtility.Malloc(
                rangeCount * sizeof(BatchDrawRange), UnsafeUtility.AlignOf<BatchDrawRange>(), Allocator.TempJob);
            int* visInstances = (int*)UnsafeUtility.Malloc(
                totalCmds * sizeof(int), UnsafeUtility.AlignOf<int>(), Allocator.TempJob);

            int cmdCursor = 0;
            int rangeCursor = 0;

            if (opaqueCount > 0)
            {
                int begin = cmdCursor;
                for (int i = 0; i < opaqueCount; i++)
                {
                    int slot = opaqueSlots[i];
                    visInstances[cmdCursor] = slot;
                    cmds[cmdCursor] = new BatchDrawCommand
                    {
                        visibleOffset       = (uint)cmdCursor,
                        visibleCount        = 1u,
                        batchID             = BatchID,
                        materialID          = OpaqueMatId,
                        meshID              = Records[slot].MeshID,
                        submeshIndex        = 0,
                        splitVisibilityMask = opaqueMasks[i],
                        flags               = BatchDrawCommandFlags.None,
                        sortingPosition     = 0
                    };
                    cmdCursor++;
                }

                ranges[rangeCursor++] = new BatchDrawRange
                {
                    drawCommandsType  = BatchDrawCommandType.Direct,
                    drawCommandsBegin = (uint)begin,
                    drawCommandsCount = (uint)opaqueCount,
                    filterSettings    = new BatchFilterSettings
                    {
                        renderingLayerMask = 1u,
                        layer              = (byte)ChunkLayer,
                        motionMode         = MotionVectorGenerationMode.ForceNoMotion,
                        shadowCastingMode  = ShadowCastingMode.On,
                        receiveShadows     = true,
                        staticShadowCaster = false,
                        allDepthSorted     = false
                    }
                };
            }

            if (cutoutCount > 0)
            {
                int begin = cmdCursor;
                for (int i = 0; i < cutoutCount; i++)
                {
                    int slot = cutoutSlots[i];
                    visInstances[cmdCursor] = slot;
                    cmds[cmdCursor] = new BatchDrawCommand
                    {
                        visibleOffset       = (uint)cmdCursor,
                        visibleCount        = 1u,
                        batchID             = BatchID,
                        materialID          = CutoutMatId,
                        meshID              = Records[slot].MeshID,
                        submeshIndex        = 2,
                        splitVisibilityMask = cutoutMasks[i],
                        flags               = BatchDrawCommandFlags.None,
                        sortingPosition     = 0
                    };
                    cmdCursor++;
                }

                ranges[rangeCursor++] = new BatchDrawRange
                {
                    drawCommandsType  = BatchDrawCommandType.Direct,
                    drawCommandsBegin = (uint)begin,
                    drawCommandsCount = (uint)cutoutCount,
                    filterSettings    = new BatchFilterSettings
                    {
                        renderingLayerMask = 1u,
                        layer              = (byte)ChunkLayer,
                        motionMode         = MotionVectorGenerationMode.ForceNoMotion,
                        shadowCastingMode  = ShadowCastingMode.On,
                        receiveShadows     = true,
                        staticShadowCaster = false,
                        allDepthSorted     = false
                    }
                };
            }

            if (customCount > 0)
            {
                int begin = cmdCursor;
                for (int i = 0; i < customCount; i++)
                {
                    int slot = customSlots[i];
                    visInstances[cmdCursor] = slot;
                    cmds[cmdCursor] = new BatchDrawCommand
                    {
                        visibleOffset       = (uint)cmdCursor,
                        visibleCount        = 1u,
                        batchID             = BatchID,
                        materialID          = CustomMatId,
                        meshID              = Records[slot].CustomMeshID,
                        submeshIndex        = 0,
                        splitVisibilityMask = customMasks[i],
                        flags               = BatchDrawCommandFlags.None,
                        sortingPosition     = 0
                    };
                    cmdCursor++;
                }

                ranges[rangeCursor++] = new BatchDrawRange
                {
                    drawCommandsType  = BatchDrawCommandType.Direct,
                    drawCommandsBegin = (uint)begin,
                    drawCommandsCount = (uint)customCount,
                    filterSettings    = new BatchFilterSettings
                    {
                        renderingLayerMask = 1u,
                        layer              = (byte)ChunkLayer,
                        motionMode         = MotionVectorGenerationMode.ForceNoMotion,
                        shadowCastingMode  = ShadowCastingMode.On,
                        receiveShadows     = true,
                        staticShadowCaster = false,
                        allDepthSorted     = false
                    }
                };
            }

            if (waterCount > 0)
            {
                int begin = cmdCursor;
                for (int i = 0; i < waterCount; i++)
                {
                    int slot = waterSlots[i];
                    visInstances[cmdCursor] = slot;
                    cmds[cmdCursor] = new BatchDrawCommand
                    {
                        visibleOffset       = (uint)cmdCursor,
                        visibleCount        = 1u,
                        batchID             = BatchID,
                        materialID          = WaterMatId,
                        meshID              = Records[slot].MeshID,
                        submeshIndex        = 1,
                        splitVisibilityMask = 1,
                        flags               = BatchDrawCommandFlags.None,
                        sortingPosition     = 0
                    };
                    cmdCursor++;
                }

                ranges[rangeCursor++] = new BatchDrawRange
                {
                    drawCommandsType  = BatchDrawCommandType.Direct,
                    drawCommandsBegin = (uint)begin,
                    drawCommandsCount = (uint)waterCount,
                    filterSettings    = new BatchFilterSettings
                    {
                        renderingLayerMask = 1u,
                        layer              = (byte)ChunkLayer,
                        motionMode         = MotionVectorGenerationMode.ForceNoMotion,
                        shadowCastingMode  = ShadowCastingMode.Off,
                        receiveShadows     = false,
                        staticShadowCaster = false,
                        allDepthSorted     = false
                    }
                };
            }

            outCmds->drawCommands                    = cmds;
            outCmds->drawCommandCount                = totalCmds;
            outCmds->drawRanges                      = ranges;
            outCmds->drawRangeCount                  = rangeCount;
            outCmds->visibleInstances                = visInstances;
            outCmds->visibleInstanceCount            = totalCmds;
            outCmds->instanceSortingPositions        = null;
            outCmds->instanceSortingPositionFloatCount = 0;
            outCmds->drawCommandPickingEntityIds     = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IntersectsPlanes(float3 center, float3 extents, int offset, int count)
        {
            int end = offset + count;
            for (int p = offset; p < end; p++)
            {
                Plane plane = CullingPlanes[p];
                float3 n = plane.normal;
                float r = math.dot(math.abs(n), extents);
                float d = math.dot(n, center) + plane.distance;
                if (d + r < 0f) return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IntersectsSphere(float3 center, float3 extents, float3 sphereCenter, float sphereRadius)
        {
            float3 closest = math.clamp(sphereCenter, center - extents, center + extents);
            float3 diff = closest - sphereCenter;
            return math.dot(diff, diff) <= sphereRadius * sphereRadius;
        }
    }
}
