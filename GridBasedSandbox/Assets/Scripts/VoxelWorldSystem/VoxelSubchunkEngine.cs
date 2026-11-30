using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch = System.Diagnostics.Stopwatch;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelTerrainCollider — Lightweight collider marker attached to pooled
//  Physics Bubble subchunk collider proxies (layer = VoxelChunk layer).
// ─────────────────────────────────────────────────────────────────────────────

public class VoxelTerrainCollider : MonoBehaviour { }

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelSubchunkEngine — Unified Phase 1 + 2 + 3 High-Performance Engine:
//    • 16×16×16 vertical subchunks with uniform-section skipping
//    • Off-thread Burst Binary Greedy Meshing into 16-byte VoxelPackedVertex
//    • Zero-copy Mesh.AllocateWritableMeshData / ApplyAndDisposeWritableMeshData
//    • Runtime Texture2DArray slicing + BRG packed opaque & water shaders
//    • Unity 6 BatchRendererGroup (BRG) GPU-driven rendering (0 GameObjects!)
//    • Burst BFS 15-bit Cave Occlusion Culling (VoxelVisibilityGraph)
//    • 3-Tier Quantized LOD Rings: LOD0 (1³) / LOD1 (2³, 32m) / LOD2 (4³, 64m)
//    • Distance-gated Physics Bubble with async Physics.BakeMesh(EntityId) jobs
// ─────────────────────────────────────────────────────────────────────────────

public sealed class VoxelSubchunkEngine : IDisposable
{
    public const int SUBCHUNK_SIZE = 16;
    private const int MAX_CONCURRENT_SUBCHUNK_JOBS = 16;
    private const int MAX_CONCURRENT_LOD_JOBS      = 8;

    private const MeshColliderCookingOptions FastCookingOptions =
        MeshColliderCookingOptions.CookForFasterSimulation |
        MeshColliderCookingOptions.UseFastMidphase;

    // ── Keys ──────────────────────────────────────────────────────────────────

    public readonly struct SubchunkKey : IEquatable<SubchunkKey>
    {
        public readonly int CX, SY, CZ;
        public SubchunkKey(int cx, int sy, int cz) { CX = cx; SY = sy; CZ = cz; }
        public bool Equals(SubchunkKey o) => CX == o.CX && SY == o.SY && CZ == o.CZ;
        public override bool Equals(object obj) => obj is SubchunkKey k && Equals(k);
        public override int GetHashCode() => unchecked(((CX * 73856093) ^ (SY * 19349663) ^ (CZ * 83492791)));
    }

    public readonly struct LodCellKey : IEquatable<LodCellKey>
    {
        public readonly byte LodLevel; // 1 or 2
        public readonly int  CellX;    // in LOD cell units (CellX * 16 * lodScale = world block X)
        public readonly int  CellZ;

        public LodCellKey(byte lodLevel, int cellX, int cellZ)
        {
            LodLevel = lodLevel;
            CellX    = cellX;
            CellZ    = cellZ;
        }

        public bool Equals(LodCellKey o) => LodLevel == o.LodLevel && CellX == o.CellX && CellZ == o.CellZ;
        public override bool Equals(object obj) => obj is LodCellKey k && Equals(k);
        public override int GetHashCode() => unchecked(((LodLevel * 397) ^ (CellX * 73856093) ^ (CellZ * 83492791)));
    }

    // ── Live Subchunk / LOD Records ──────────────────────────────────────────

    private sealed class LiveSubchunk
    {
        public SubchunkKey Key;
        public Mesh        RenderMesh;
        public Mesh        CustomRenderMesh;
        public int         BrgSlot = -1;
        public ushort      VisMask15 = 0x7FFF;
        public int         Version;
        public bool        HasSolid;
        public bool        HasWater;
        public bool        HasCutout;
        public bool        HasCustom;
        public Bounds      LocalBounds;

        // Physics Bubble collider (null when outside bubble or no solid)
        public Mesh        ColliderMesh;
        public GameObject  ColliderGo;
        public MeshCollider MeshCollider;
        public JobHandle   BakeHandle;
        public bool        IsBaking;
        public bool        HasActiveCollider;
    }

    private sealed class LiveLodColumn
    {
        public LodCellKey        Key;
        public readonly List<Mesh> Meshes   = new(4);
        public readonly List<int>  BrgSlots = new(4);
    }

    // ── Reusable Burst Job Slots (Zero Steady-State NativeArray Allocations) ─

    private sealed class SubchunkJobSlot : IDisposable
    {
        public bool                          InUse;
        public SubchunkKey                   Key;
        public int                           Version;
        public bool                          BuildCollider;
        public bool                          HighPriority;
        public bool                          HasRotations;
        public bool                          HasBlockLight;
        public JobHandle                     Handle;
        public NativeArray<byte>             PaddedBlocks;
        public NativeArray<byte>             PaddedRotations;
        public NativeArray<byte>             PaddedLightR;
        public NativeArray<byte>             PaddedLightG;
        public NativeArray<byte>             PaddedLightB;
        public NativeList<VoxelPackedVertex> OutVertices;
        public NativeList<int>               OutSolidIndices;
        public NativeList<int>               OutWaterIndices;
        public NativeList<int>               OutCutoutIndices;
        public NativeList<float3>            OutColVertices;
        public NativeList<int>               OutColIndices;
        public NativeReference<SubchunkMeshSummary> OutSummary;

        // Secondary custom micro-voxel staged results (populated on main thread only when HasCustomBlocks != 0)
        public bool                          BuiltCustomMesh;
        public Bounds                        CustomLocalBounds;

        public SubchunkJobSlot()
        {
            int padVol = 18 * 18 * 18;
            PaddedBlocks     = new NativeArray<byte>(padVol, Allocator.Persistent);
            PaddedRotations  = new NativeArray<byte>(padVol, Allocator.Persistent);
            PaddedLightR     = new NativeArray<byte>(padVol, Allocator.Persistent);
            PaddedLightG     = new NativeArray<byte>(padVol, Allocator.Persistent);
            PaddedLightB     = new NativeArray<byte>(padVol, Allocator.Persistent);
            OutVertices      = new NativeList<VoxelPackedVertex>(1024, Allocator.Persistent);
            OutSolidIndices  = new NativeList<int>(1536, Allocator.Persistent);
            OutWaterIndices  = new NativeList<int>(256, Allocator.Persistent);
            OutCutoutIndices = new NativeList<int>(512, Allocator.Persistent);
            OutColVertices   = new NativeList<float3>(512, Allocator.Persistent);
            OutColIndices    = new NativeList<int>(768, Allocator.Persistent);
            OutSummary       = new NativeReference<SubchunkMeshSummary>(Allocator.Persistent);
        }

        public void Dispose()
        {
            if (InUse) { Handle.Complete(); InUse = false; }
            if (PaddedBlocks.IsCreated)     PaddedBlocks.Dispose();
            if (PaddedRotations.IsCreated)  PaddedRotations.Dispose();
            if (PaddedLightR.IsCreated)     PaddedLightR.Dispose();
            if (PaddedLightG.IsCreated)     PaddedLightG.Dispose();
            if (PaddedLightB.IsCreated)     PaddedLightB.Dispose();
            if (OutVertices.IsCreated)      OutVertices.Dispose();
            if (OutSolidIndices.IsCreated)  OutSolidIndices.Dispose();
            if (OutWaterIndices.IsCreated)  OutWaterIndices.Dispose();
            if (OutCutoutIndices.IsCreated) OutCutoutIndices.Dispose();
            if (OutColVertices.IsCreated)   OutColVertices.Dispose();
            if (OutColIndices.IsCreated)    OutColIndices.Dispose();
            if (OutSummary.IsCreated)       OutSummary.Dispose();
        }
    }

    private sealed class LodJobSlot : IDisposable
    {
        public bool                          InUse;
        public LodCellKey                    Key;
        public int                           LodScaleXZ;
        public int                           WorldHeight;
        public int                           Stage; // 1 = async exact heightmap/skirt gen, 2 = Burst greedy mesh slices
        public System.Threading.Tasks.Task   Stage1Task;
        public volatile bool                 Stage1Done;
        public volatile bool                 Stage1Failed;
        public int                           CurrentSection;
        public int                           MaxSection;
        public JobHandle                     Handle;
        public byte[]                        ExactLodColumn; // 18 * 18 * WorldHeight (reused forever, zero GC)
        public NativeArray<byte>             PaddedSlice;    // 18×18×18 slice copied into Burst mesher
        public NativeList<VoxelPackedVertex> OutVertices;
        public NativeList<int>               OutSolidIndices;
        public NativeList<int>               OutWaterIndices;
        public NativeList<int>               OutCutoutIndices;
        public NativeList<float3>            DummyColVerts;
        public NativeList<int>               DummyColIndices;
        public NativeReference<SubchunkMeshSummary> OutSummary;
        public LiveLodColumn                 BuildingColumn;

        public LodJobSlot()
        {
            PaddedSlice      = new NativeArray<byte>(18 * 18 * 18, Allocator.Persistent);
            OutVertices      = new NativeList<VoxelPackedVertex>(512, Allocator.Persistent);
            OutSolidIndices  = new NativeList<int>(768, Allocator.Persistent);
            OutWaterIndices  = new NativeList<int>(128, Allocator.Persistent);
            OutCutoutIndices = new NativeList<int>(256, Allocator.Persistent);
            DummyColVerts    = new NativeList<float3>(1, Allocator.Persistent);
            DummyColIndices  = new NativeList<int>(1, Allocator.Persistent);
            OutSummary       = new NativeReference<SubchunkMeshSummary>(Allocator.Persistent);
        }

        public void EnsureColumnCapacity(int worldHeight)
        {
            int needed = 18 * 18 * worldHeight;
            if (ExactLodColumn == null || ExactLodColumn.Length < needed)
                ExactLodColumn = new byte[needed];
        }

        public void Dispose()
        {
            if (InUse)
            {
                if (Stage == 1 && !Stage1Done)
                    try { Stage1Task?.Wait(); } catch { }
                else if (Stage == 2)
                    Handle.Complete();
            }
            InUse = false;
            if (PaddedSlice.IsCreated)      PaddedSlice.Dispose();
            if (OutVertices.IsCreated)      OutVertices.Dispose();
            if (OutSolidIndices.IsCreated)  OutSolidIndices.Dispose();
            if (OutWaterIndices.IsCreated)  OutWaterIndices.Dispose();
            if (OutCutoutIndices.IsCreated) OutCutoutIndices.Dispose();
            if (DummyColVerts.IsCreated)    DummyColVerts.Dispose();
            if (DummyColIndices.IsCreated)  DummyColIndices.Dispose();
            if (OutSummary.IsCreated)       OutSummary.Dispose();
        }
    }

    private struct BakeColliderJob : IJob
    {
        public EntityId                   MeshId;
        public MeshColliderCookingOptions CookingOptions;
        public void Execute() => Physics.BakeMesh(MeshId, false, CookingOptions);
    }

    private struct PendingSubchunkReq
    {
        public SubchunkKey Key;
        public bool        BuildCollider;
        public bool        HighPriority;
    }

    // ── Core Fields ───────────────────────────────────────────────────────────

    private readonly Transform _colliderRoot;
    private readonly int       _chunkLayer;

    private VoxelWorldSettings _settings;
    private WorldGenerator     _generator;
    private int                _seed;

    private Material            _packedOpaqueMat;
    private Material            _packedCutoutMat;
    private Material            _packedWaterMat;
    private Material            _customMicroVoxelMat;
    private NativeArray<BurstBlockMeta> _burstBlockMeta;
    private NativeArray<byte>   _emptyLightBuf;

    private VoxelBatchRenderer   _brg;
    private VoxelVisibilityGraph _visGraph;

    // Live structures
    private readonly Dictionary<SubchunkKey, LiveSubchunk>       _liveSubchunks  = new();
    private readonly Dictionary<Vector2Int, List<LiveSubchunk>>  _columnSubchunks = new();
    private readonly Dictionary<LodCellKey, LiveLodColumn>       _liveLodColumns = new();
    private readonly HashSet<LodCellKey>                         _desiredLodKeys = new();

    // Queues
    private readonly Queue<PendingSubchunkReq>   _prioritySubQueue   = new(32);
    private readonly List<PendingSubchunkReq>    _normalSubQueue     = new(512);
    private readonly HashSet<SubchunkKey>        _queuedSubKeys      = new();
    private readonly List<LodCellKey>            _pendingLodQueue    = new(256);
    private readonly HashSet<LodCellKey>         _queuedLodKeys      = new();

    // Job slot pools
    private readonly SubchunkJobSlot[] _subJobSlots = new SubchunkJobSlot[MAX_CONCURRENT_SUBCHUNK_JOBS];
    private readonly LodJobSlot[]      _lodJobSlots = new LodJobSlot[MAX_CONCURRENT_LOD_JOBS];
    private readonly List<LiveSubchunk> _bakingColliders = new(64);

    // Object pools
    private readonly Stack<Mesh>       _meshPool       = new(512);
    private readonly Stack<Mesh>       _customMeshPool = new(64);
    private readonly Stack<GameObject> _colliderPool   = new(64);

    // Reusable main-thread scratch buffers for secondary custom micro-voxel subchunk meshes
    private readonly List<Vector3> _customVerts    = new(1024);
    private readonly List<Vector3> _customNormals  = new(1024);
    private readonly List<Color32> _customColors   = new(1024);
    private readonly List<Vector2> _customUVs      = new(1024);
    private readonly List<Vector4> _customLightUVs = new(1024);
    private readonly List<int>     _customIndices  = new(1536);

    // Reusable light BFS scratch for Backrooms / emissive sections
    private byte[] _bfsSolid, _bfsR, _bfsG, _bfsB;
    private bool[] _bfsInQ;
    private readonly Queue<int> _bfsQueue = new(256);

    // Reusable temp buffers for main-thread batch uploads
    private readonly List<SubchunkJobSlot> _finishedSubSlots = new(MAX_CONCURRENT_SUBCHUNK_JOBS);
    private readonly List<Mesh>            _batchUploadMeshes = new(32);
    private readonly List<LodCellKey>      _scratchLodRemove  = new(64);

    private Vector2Int _focusChunk;
    private int        _lod0ActiveChunks;
    private int        _lastGlobalBoundsRadius;
    private int        _lod1ColumnCount;
    private int        _lod2ColumnCount;
    private int        _activeColliderCount;
    private bool       _disposed;

    // ── Telemetry ─────────────────────────────────────────────────────────────

    public int TotalBrgSubchunks       => _brg != null ? _brg.ActiveSlotCount : 0;
    public int LiveLod0Subchunks       => _liveSubchunks.Count;
    public int LiveLod1Columns         => _lod1ColumnCount;
    public int LiveLod2Columns         => _lod2ColumnCount;
    public int ActiveColliderSubchunks => _activeColliderCount;
    public int VisibleLod0Subchunks    => _visGraph != null ? _visGraph.LastVisibleLod0Count : 0;
    public int PendingSubchunkMeshes   => _prioritySubQueue.Count + _normalSubQueue.Count + CountActiveSubJobs();
    public int PendingLodJobs          => _pendingLodQueue.Count + CountActiveLodJobs();
    public bool IsReady                => _brg != null && _burstBlockMeta.IsCreated;

    // ── Initialization & Dimension Swap ──────────────────────────────────────

    public VoxelSubchunkEngine(Transform parentRoot, int chunkLayer)
    {
        _chunkLayer = chunkLayer;

        var rootGo = new GameObject("VoxelPhysicsColliders");
        rootGo.transform.SetParent(parentRoot, false);
        _colliderRoot = rootGo.transform;

        _visGraph      = new VoxelVisibilityGraph();
        _emptyLightBuf = new NativeArray<byte>(0, Allocator.Persistent);

        for (int i = 0; i < _subJobSlots.Length; i++) _subJobSlots[i] = new SubchunkJobSlot();
        for (int i = 0; i < _lodJobSlots.Length; i++) _lodJobSlots[i] = new LodJobSlot();
    }

    public void ConfigureDimension(VoxelWorldSettings settings, WorldGenerator generator, int seed)
    {
        ClearAllRenderData();

        _settings  = settings;
        _generator = generator;
        _seed      = seed;

        if (_burstBlockMeta.IsCreated) _burstBlockMeta.Dispose();
        if (settings != null && settings.blockRegistry != null)
            _burstBlockMeta = BurstBlockMeta.BakeFromRegistry(settings.blockRegistry, settings.atlasSize, Allocator.Persistent);

        RebuildPackedMaterials(settings);

        if (_brg == null)
            _brg = new VoxelBatchRenderer(_packedOpaqueMat, _packedWaterMat, _chunkLayer, _customMicroVoxelMat, _packedCutoutMat);
        else
            _brg.SetMaterials(_packedOpaqueMat, _packedWaterMat, _customMicroVoxelMat, _packedCutoutMat);
    }

    /// <summary>Re-bakes BurstBlockMeta and custom micro-voxel templates after an in-editor live re-export.</summary>
    public void RefreshBlockRegistryMetadata()
    {
        if (_settings == null || _settings.blockRegistry == null) return;
        _settings.blockRegistry.Initialize();
        if (_burstBlockMeta.IsCreated) _burstBlockMeta.Dispose();
        _burstBlockMeta = BurstBlockMeta.BakeFromRegistry(_settings.blockRegistry, _settings.atlasSize, Allocator.Persistent);
    }

    private void RebuildPackedMaterials(VoxelWorldSettings settings)
    {
        if (_packedOpaqueMat     != null) { UnityEngine.Object.Destroy(_packedOpaqueMat);     _packedOpaqueMat     = null; }
        if (_packedCutoutMat     != null) { UnityEngine.Object.Destroy(_packedCutoutMat);     _packedCutoutMat     = null; }
        if (_packedWaterMat      != null) { UnityEngine.Object.Destroy(_packedWaterMat);      _packedWaterMat      = null; }
        if (_customMicroVoxelMat != null) { UnityEngine.Object.Destroy(_customMicroVoxelMat); _customMicroVoxelMat = null; }
        if (settings == null) return;

        Texture srcAtlas = null;
        Color baseTint   = Color.white;
        if (settings.chunkMaterial != null)
        {
            srcAtlas = settings.chunkMaterial.HasProperty("_BaseMap")
                ? settings.chunkMaterial.GetTexture("_BaseMap")
                : settings.chunkMaterial.mainTexture;
            if (settings.chunkMaterial.HasProperty("_BaseColor"))
                baseTint = settings.chunkMaterial.GetColor("_BaseColor");
        }

        Texture2DArray tileArray = VoxelAtlasArrayBuilder.GetOrBuild(srcAtlas, settings.atlasSize);

        Shader opaqueShader = settings.packedChunkShader != null
            ? settings.packedChunkShader
            : Shader.Find("Universal Render Pipeline/Voxel/ChunkPacked");
        if (opaqueShader == null)
        {
            Debug.LogError("[VoxelSubchunkEngine] Could not find shader 'Universal Render Pipeline/Voxel/ChunkPacked'!");
            return;
        }

        _packedOpaqueMat = new Material(opaqueShader)
        {
            name             = "VoxelChunkPacked_Runtime",
            enableInstancing = true
        };
        if (tileArray != null) _packedOpaqueMat.SetTexture("_TileArray", tileArray);
        _packedOpaqueMat.SetColor("_BaseColor", baseTint);

        _packedCutoutMat = new Material(opaqueShader)
        {
            name             = "VoxelChunkPackedCutout_Runtime",
            enableInstancing = true,
            renderQueue      = (int)RenderQueue.AlphaTest
        };
        _packedCutoutMat.EnableKeyword("_ALPHATEST_ON");
        _packedCutoutMat.SetOverrideTag("RenderType", "TransparentCutout");
        if (tileArray != null) _packedCutoutMat.SetTexture("_TileArray", tileArray);
        _packedCutoutMat.SetColor("_BaseColor", baseTint);
        _packedCutoutMat.SetFloat("_Cutoff", 0.5f);

        Shader waterShader = settings.packedWaterShader != null
            ? settings.packedWaterShader
            : Shader.Find("Universal Render Pipeline/Voxel/WaterPacked");
        if (waterShader != null)
        {
            Color waterTint = new Color(0.9f, 0.95f, 1f, 0.65f);
            if (settings.waterMaterial != null && settings.waterMaterial.HasProperty("_BaseColor"))
                waterTint = settings.waterMaterial.GetColor("_BaseColor");

            _packedWaterMat = new Material(waterShader)
            {
                name             = "VoxelWaterPacked_Runtime",
                enableInstancing = true
            };
            if (tileArray != null) _packedWaterMat.SetTexture("_TileArray", tileArray);
            _packedWaterMat.SetColor("_BaseColor", waterTint);
        }

        Shader microShader = settings.microVoxelShader != null
            ? settings.microVoxelShader
            : Shader.Find("Universal Render Pipeline/Voxel/MicroVoxel");
        if (microShader != null)
        {
            _customMicroVoxelMat = new Material(microShader)
            {
                name             = "VoxelMicroVoxel_Runtime",
                enableInstancing = true
            };
            if (_customMicroVoxelMat.HasProperty("_BaseColor"))          _customMicroVoxelMat.SetColor("_BaseColor", Color.white);
            if (_customMicroVoxelMat.HasProperty("_IgnoreVoxelGlobals")) _customMicroVoxelMat.SetFloat("_IgnoreVoxelGlobals", 0f);
        }
    }

    public void UpdateFocus(Vector2Int centerChunk, int lod0Radius, int sectionCount, int minWorldY)
    {
        bool centerChanged = _focusChunk != centerChunk;
        _focusChunk = centerChunk;

        int boundsRadiusChunks = Mathf.Max(lod0Radius, _settings != null ? _settings.viewDistanceInChunks : lod0Radius) + 4;
        if (centerChanged || _lod0ActiveChunks != lod0Radius || _lastGlobalBoundsRadius != boundsRadiusChunks)
        {
            _lastGlobalBoundsRadius = boundsRadiusChunks;
            if (_brg != null)
            {
                float halfXZ = boundsRadiusChunks * SUBCHUNK_SIZE;
                float worldH = Mathf.Max(SUBCHUNK_SIZE, sectionCount * SUBCHUNK_SIZE);
                var boundsCenter = new Vector3(
                    (centerChunk.x + 0.5f) * SUBCHUNK_SIZE,
                    minWorldY + worldH * 0.5f,
                    (centerChunk.y + 0.5f) * SUBCHUNK_SIZE);
                var boundsSize = new Vector3(halfXZ * 2f, worldH + 48f, halfXZ * 2f);
                _brg.UpdateGlobalBounds(new Bounds(boundsCenter, boundsSize));
            }
        }

        if (centerChanged || _lod0ActiveChunks != lod0Radius)
        {
            _lod0ActiveChunks = lod0Radius;
            _visGraph.EnsureGrid(centerChunk.x, centerChunk.y, lod0Radius, sectionCount, minWorldY);

            // Re-populate existing live LOD0 subchunks into the recentered visibility grid
            foreach (var kvp in _liveSubchunks)
            {
                LiveSubchunk sub = kvp.Value;
                _visGraph.SetCell(sub.Key.CX, sub.Key.SY, sub.Key.CZ, sub.VisMask15, sub.BrgSlot);
            }
        }
    }

    // ── Column / Subchunk Enqueueing & Removal ────────────────────────────────

    public void EnqueueColumn(
        Vector2Int coord, VoxelChunkData data,
        Dictionary<Vector2Int, VoxelChunkData> cache,
        bool buildCollider, bool highPriority)
    {
        if (data == null || _settings == null || !_burstBlockMeta.IsCreated) return;

        bool[] fullOpaqueTbl = _settings.blockRegistry.FullOpaqueCubeTable;
        int secCount = data.SectionCount;

        cache.TryGetValue(new Vector2Int(coord.x - 1, coord.y), out var nW);
        cache.TryGetValue(new Vector2Int(coord.x + 1, coord.y), out var nE);
        cache.TryGetValue(new Vector2Int(coord.x, coord.y - 1), out var nS);
        cache.TryGetValue(new Vector2Int(coord.x, coord.y + 1), out var nN);

        for (int sy = 0; sy < secCount; sy++)
        {
            var key = new SubchunkKey(coord.x, sy, coord.y);

            // Fast uniform-air skip (0 mesh work, open in cave visibility graph)
            if (!data.SectionHasBlocks(sy))
            {
                RemoveSingleSubchunk(key, 0x7FFF);
                continue;
            }

            // Fast buried-solid skip: only for uniform FULL 1×1×1 opaque cubes (never skips custom micro-voxel blocks!)
            if (data.IsSectionUniformSolid(sy, fullOpaqueTbl) &&
                (sy == 0 || data.IsSectionUniformSolid(sy - 1, fullOpaqueTbl)) &&
                (sy + 1 < secCount && data.IsSectionUniformSolid(sy + 1, fullOpaqueTbl)) &&
                (nW != null && nW.IsSectionUniformSolid(sy, fullOpaqueTbl)) &&
                (nE != null && nE.IsSectionUniformSolid(sy, fullOpaqueTbl)) &&
                (nS != null && nS.IsSectionUniformSolid(sy, fullOpaqueTbl)) &&
                (nN != null && nN.IsSectionUniformSolid(sy, fullOpaqueTbl)))
            {
                RemoveSingleSubchunk(key, 0);
                continue;
            }

            EnqueueSubchunk(key, buildCollider, highPriority);
        }
    }

    public void EnqueueSubchunk(SubchunkKey key, bool buildCollider, bool highPriority)
    {
        var req = new PendingSubchunkReq { Key = key, BuildCollider = buildCollider, HighPriority = highPriority };
        if (highPriority)
        {
            _prioritySubQueue.Enqueue(req);
            _queuedSubKeys.Add(key);
            return;
        }

        if (_queuedSubKeys.Add(key))
        {
            _normalSubQueue.Add(req);
        }
        else if (buildCollider)
        {
            // Upgrade existing queued entry if it now needs a collider
            for (int i = 0; i < _normalSubQueue.Count; i++)
            {
                if (_normalSubQueue[i].Key.Equals(key))
                {
                    var r = _normalSubQueue[i];
                    r.BuildCollider = true;
                    _normalSubQueue[i] = r;
                    break;
                }
            }
        }
    }

    public void UnloadColumn(Vector2Int coord)
    {
        if (_columnSubchunks.TryGetValue(coord, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                LiveSubchunk sub = list[i];
                ReleaseSubchunkResources(sub);
                _liveSubchunks.Remove(sub.Key);
                _visGraph.SetCell(sub.Key.CX, sub.Key.SY, sub.Key.CZ, 0x7FFF, -1);
            }
            list.Clear();
            _columnSubchunks.Remove(coord);
        }

        // Prune queued normal subchunks for this column
        int write = 0;
        for (int i = 0; i < _normalSubQueue.Count; i++)
        {
            var r = _normalSubQueue[i];
            if (r.Key.CX == coord.x && r.Key.CZ == coord.y)
            {
                _queuedSubKeys.Remove(r.Key);
            }
            else
            {
                _normalSubQueue[write++] = r;
            }
        }
        if (write < _normalSubQueue.Count)
            _normalSubQueue.RemoveRange(write, _normalSubQueue.Count - write);
    }

    public bool IsColumnReady(Vector2Int coord, VoxelChunkData data, bool requireCollider)
    {
        if (data == null) return false;

        // Check none of this column's subchunks are still pending or in-flight
        for (int i = 0; i < _subJobSlots.Length; i++)
        {
            if (_subJobSlots[i].InUse && _subJobSlots[i].Key.CX == coord.x && _subJobSlots[i].Key.CZ == coord.y)
                return false;
        }
        foreach (var q in _prioritySubQueue)
            if (q.Key.CX == coord.x && q.Key.CZ == coord.y) return false;
        for (int i = 0; i < _normalSubQueue.Count; i++)
            if (_normalSubQueue[i].Key.CX == coord.x && _normalSubQueue[i].Key.CZ == coord.y) return false;

        if (requireCollider && _columnSubchunks.TryGetValue(coord, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                LiveSubchunk sub = list[i];
                if (!sub.HasSolid && !sub.HasCutout && !sub.HasCustom) continue;
                if (sub.IsBaking) FinalizeSubchunkCollider(sub, forceComplete: true);
                if (!sub.HasActiveCollider) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns true if the subchunk covering <paramref name="worldY"/> in chunk <paramref name="coord"/>
    /// has no solid/custom geometry OR has an active, finalized PhysX MeshCollider (forcing completion of
    /// an in-flight bake when <paramref name="forceFinalize"/> is true).
    /// </summary>
    public bool IsSubchunkColliderReady(Vector2Int coord, int worldY, bool forceFinalize = false)
    {
        if (_settings == null) return false;
        int ly = _settings.WorldYToLocal(worldY);
        int sy = ly >> 4;
        var key = new SubchunkKey(coord.x, sy, coord.y);

        // If this specific subchunk is currently queued or meshing, it is not ready yet.
        for (int i = 0; i < _subJobSlots.Length; i++)
        {
            if (_subJobSlots[i].InUse && _subJobSlots[i].Key.Equals(key))
                return false;
        }
        if (_queuedSubKeys.Contains(key))
            return false;

        if (!_liveSubchunks.TryGetValue(key, out LiveSubchunk sub))
            return true; // Uniform air or buried uniform solid with no exposed faces

        if (!sub.HasSolid && !sub.HasCutout && !sub.HasCustom)
            return true;

        if (forceFinalize && sub.IsBaking)
            FinalizeSubchunkCollider(sub, forceComplete: true);

        return sub.HasActiveCollider;
    }

    /// <summary>Forces completion of any in-flight collider bakes for chunk column <paramref name="coord"/>.</summary>
    public void ForceFinalizeColumnColliders(Vector2Int coord)
    {
        if (!_columnSubchunks.TryGetValue(coord, out var list)) return;
        for (int i = 0; i < list.Count; i++)
        {
            LiveSubchunk sub = list[i];
            if (sub.IsBaking)
            {
                FinalizeSubchunkCollider(sub, forceComplete: true);
                _bakingColliders.Remove(sub);
            }
        }
    }

    public void UpdateColumnShadowCasting(Vector2Int coord, bool castShadows)
    {
        if (!_columnSubchunks.TryGetValue(coord, out var list)) return;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].BrgSlot >= 0)
                _brg.SetShadowCasting(list[i].BrgSlot, castShadows);
        }
    }

    public void UpdateColumnCollision(Vector2Int coord, bool wantCollider, bool immediate)
    {
        if (!_columnSubchunks.TryGetValue(coord, out var list)) return;

        for (int i = 0; i < list.Count; i++)
        {
            LiveSubchunk sub = list[i];
            if (!wantCollider)
            {
                ReleaseColliderProxy(sub);
                continue;
            }

            if ((!sub.HasSolid && !sub.HasCutout && !sub.HasCustom) || sub.HasActiveCollider || sub.IsBaking) continue;

            if (sub.ColliderMesh != null && sub.ColliderMesh.vertexCount > 0)
            {
                ScheduleColliderBake(sub, immediate);
            }
            else
            {
                // Subchunk was originally meshed outside the physics bubble → quick Burst collider rebuild
                EnqueueSubchunk(sub.Key, buildCollider: true, highPriority: true);
            }
        }
    }

    // ── 3-Tier LOD Ring Management ────────────────────────────────────────────

    public void UpdateDesiredLodRings(HashSet<LodCellKey> newDesiredLodKeys)
    {
        _desiredLodKeys.Clear();
        if (newDesiredLodKeys != null)
        {
            foreach (var k in newDesiredLodKeys)
                _desiredLodKeys.Add(k);
        }

        // Unload live LOD columns outside desired set
        _scratchLodRemove.Clear();
        foreach (var k in _liveLodColumns.Keys)
        {
            if (!_desiredLodKeys.Contains(k))
                _scratchLodRemove.Add(k);
        }
        for (int i = 0; i < _scratchLodRemove.Count; i++)
            UnloadLodColumn(_scratchLodRemove[i]);

        // Prune queued LOD keys
        int write = 0;
        for (int i = 0; i < _pendingLodQueue.Count; i++)
        {
            var k = _pendingLodQueue[i];
            if (_desiredLodKeys.Contains(k))
                _pendingLodQueue[write++] = k;
            else
                _queuedLodKeys.Remove(k);
        }
        if (write < _pendingLodQueue.Count)
            _pendingLodQueue.RemoveRange(write, _pendingLodQueue.Count - write);

        // Enqueue missing LOD columns (LOD1 closer than LOD2)
        if (_generator is OverworldGenerator)
        {
            foreach (var k in _desiredLodKeys)
            {
                if (_liveLodColumns.ContainsKey(k)) continue;
                if (_queuedLodKeys.Add(k))
                    _pendingLodQueue.Add(k);
            }
        }
    }

    // ── Per-Frame Pump (Burst Dispatch → Batched MeshDataArray Upload → BRG) ──

    public void Tick(
        Dictionary<Vector2Int, VoxelChunkData> cache,
        Func<Vector2Int, bool> isInPhysicsBubble,
        Func<Vector2Int, bool> isInShadowRange,
        Camera cullingCamera,
        bool isBootstrap)
    {
        if (_disposed || _brg == null || _settings == null) return;

        // 1. Complete & batch-upload finished Burst LOD0 subchunk jobs within frame budget
        double budgetMs = isBootstrap ? 8.0 : Mathf.Clamp(_settings.meshUploadBudgetMs, 0.5f, 8f);
        Stopwatch sw = Stopwatch.StartNew();

        CompleteFinishedSubchunkJobs(cache, isInPhysicsBubble, isInShadowRange, isBootstrap, budgetMs, sw);

        // 2. Complete finished LOD1/LOD2 jobs
        CompleteFinishedLodJobs(budgetMs, sw);

        // 3. Schedule new Burst LOD0 subchunk jobs into free slots
        SchedulePendingSubchunkJobs(cache, isInPhysicsBubble);

        // 4. Schedule new Burst LOD1/LOD2 jobs into free slots
        if (!isBootstrap)
            SchedulePendingLodJobs();

        // 5. Finalize completed async Physics.BakeMesh collider jobs
        FinalizePendingColliders(forceComplete: isBootstrap);

        // 6. Flush newly registered/updated BRG transforms to GPU & run BFS Cave Culling
        _brg.FlushTransformsToGPU();
        _visGraph.UpdateVisibility(cullingCamera, _brg, _settings.enableCaveOcclusionCulling && !isBootstrap);
    }

    // ── LOD0 Subchunk Scheduling & Zero-Copy Batched Upload ───────────────────

    private void SchedulePendingSubchunkJobs(
        Dictionary<Vector2Int, VoxelChunkData> cache,
        Func<Vector2Int, bool> isInPhysicsBubble)
    {
        if (!_burstBlockMeta.IsCreated) return;

        BuildDebugOreMask(out ulong oreMask0, out ulong oreMask1);
        VoxelBlockRegistry registry = _settings.blockRegistry;
        bool debugOres = _settings.debugOresOnly;
        float waterH   = _settings.waterHeight;

        for (int slotIdx = 0; slotIdx < _subJobSlots.Length; slotIdx++)
        {
            SubchunkJobSlot slot = _subJobSlots[slotIdx];
            if (slot.InUse) continue;

            if (!TryPopNextSubchunkReq(out PendingSubchunkReq req))
                break;

            var colCoord = new Vector2Int(req.Key.CX, req.Key.CZ);
            if (!cache.TryGetValue(colCoord, out VoxelChunkData center) || center == null)
                continue;

            int sy = req.Key.SY;
            if (sy < 0 || sy >= center.SectionCount) continue;

            // Gather 3×3 horizontal neighborhood directly into 18×18×18 L1-friendly NativeArray
            cache.TryGetValue(new Vector2Int(colCoord.x - 1, colCoord.y + 1), out var nw);
            cache.TryGetValue(new Vector2Int(colCoord.x,     colCoord.y + 1), out var n);
            cache.TryGetValue(new Vector2Int(colCoord.x + 1, colCoord.y + 1), out var ne);
            cache.TryGetValue(new Vector2Int(colCoord.x - 1, colCoord.y),     out var w);
            cache.TryGetValue(new Vector2Int(colCoord.x + 1, colCoord.y),     out var e);
            cache.TryGetValue(new Vector2Int(colCoord.x - 1, colCoord.y - 1), out var sw);
            cache.TryGetValue(new Vector2Int(colCoord.x,     colCoord.y - 1), out var s);
            cache.TryGetValue(new Vector2Int(colCoord.x + 1, colCoord.y - 1), out var se);

            var nb = new ChunkNeighborhood3x3(nw, n, ne, w, center, e, sw, s, se);
            FillPaddedSubchunkBlocks(center, in nb, sy, slot.PaddedBlocks);

            // O(1) rotation gate: zero overhead when no blocks in the 3×3 neighborhood are rotated
            bool hasRot = nb.AnyHasBlockRotations();
            if (hasRot)
                FillPaddedSubchunkRotations(center, in nb, sy, slot.PaddedRotations);

            // O(1) emissive gate (9 cached volatile int reads): skips BFS completely on unlit Overworld chunks,
            // while allowing player-placed emissive props to cross chunk boundaries cleanly in all dimensions.
            bool hasLight = false;
            if (registry != null && registry.HasEmissiveBlocks && nb.AnyHasLightEmitters(registry))
            {
                hasLight = ComputeSubchunkBlockLight(center, in nb, sy, registry, slot.PaddedLightR, slot.PaddedLightG, slot.PaddedLightB);
            }

            bool wantCol = req.BuildCollider || isInPhysicsBubble(colCoord);

            slot.InUse         = true;
            slot.Key           = req.Key;
            slot.Version       = center.Version;
            slot.BuildCollider = wantCol;
            slot.HighPriority  = req.HighPriority;
            slot.HasRotations  = hasRot;
            slot.HasBlockLight = hasLight;
            slot.BuiltCustomMesh = false;

            var job = new BurstBinaryGreedyMeshJob
            {
                PaddedBlocks    = slot.PaddedBlocks,
                PaddedRotations = hasRot ? slot.PaddedRotations : _emptyLightBuf,
                BlockMeta       = _burstBlockMeta,
                PaddedLightR    = hasLight ? slot.PaddedLightR : _emptyLightBuf,
                PaddedLightG    = hasLight ? slot.PaddedLightG : _emptyLightBuf,
                PaddedLightB    = hasLight ? slot.PaddedLightB : _emptyLightBuf,
                HasRotations    = hasRot,
                HasBlockLight   = hasLight,
                BuildCollider   = wantCol,
                DebugOresOnly   = debugOres,
                DebugOreMask0   = oreMask0,
                DebugOreMask1   = oreMask1,
                WaterHeight     = waterH,
                OutVertices      = slot.OutVertices,
                OutSolidIndices  = slot.OutSolidIndices,
                OutWaterIndices  = slot.OutWaterIndices,
                OutCutoutIndices = slot.OutCutoutIndices,
                OutColVertices   = slot.OutColVertices,
                OutColIndices    = slot.OutColIndices,
                OutSummary       = slot.OutSummary
            };

            slot.Handle = job.Schedule();
        }
    }

    private void CompleteFinishedSubchunkJobs(
        Dictionary<Vector2Int, VoxelChunkData> cache,
        Func<Vector2Int, bool> isInPhysicsBubble,
        Func<Vector2Int, bool> isInShadowRange,
        bool isBootstrap,
        double budgetMs,
        Stopwatch sw)
    {
        _finishedSubSlots.Clear();
        for (int i = 0; i < _subJobSlots.Length; i++)
        {
            SubchunkJobSlot slot = _subJobSlots[i];
            if (!slot.InUse) continue;
            if (slot.HighPriority || isBootstrap || slot.Handle.IsCompleted)
            {
                slot.Handle.Complete();
                _finishedSubSlots.Add(slot);
            }
        }

        if (_finishedSubSlots.Count == 0) return;

        // 0. For any subchunk containing custom micro-voxel blocks (HasCustomBlocks != 0),
        //    stamp its secondary custom mesh + append its greedy collider box triangles into
        //    slot.OutColVertices/Indices BEFORE counting batch MeshDataArray uploads!
        MicroVoxelWorldBlockCache customCache = _settings?.blockRegistry?.CustomBlockCache;
        for (int i = 0; i < _finishedSubSlots.Count; i++)
        {
            SubchunkJobSlot slot = _finishedSubSlots[i];
            SubchunkMeshSummary sum = slot.OutSummary.Value;
            slot.BuiltCustomMesh = false;

            if (sum.HasCustomBlocks == 0 || customCache == null || !customCache.HasAnyCustomBlocks)
                continue;

            var colCoord = new Vector2Int(slot.Key.CX, slot.Key.CZ);
            if (!cache.TryGetValue(colCoord, out VoxelChunkData cur) || cur == null || cur.Version != slot.Version)
                continue;

            bool wantCol = slot.BuildCollider && isInPhysicsBubble(colCoord);
            customCache.BuildSubchunkCustomGeometry(
                slot.PaddedBlocks,
                slot.PaddedRotations,
                slot.HasRotations,
                _burstBlockMeta,
                slot.HasBlockLight,
                slot.PaddedLightR,
                slot.PaddedLightG,
                slot.PaddedLightB,
                wantCol,
                _customVerts, _customNormals, _customColors, _customUVs, _customLightUVs, _customIndices,
                slot.OutColVertices, slot.OutColIndices,
                out Bounds customBounds);

            if (_customIndices.Count > 0)
            {
                LiveSubchunk sub = GetOrCreateLiveSubchunk(slot.Key);
                if (sub.CustomRenderMesh == null) sub.CustomRenderMesh = RentCustomMesh();
                ApplyCustomMeshData(sub.CustomRenderMesh, _customVerts, _customNormals, _customColors, _customUVs, _customLightUVs, _customIndices, customBounds);
                slot.BuiltCustomMesh   = true;
                slot.CustomLocalBounds = customBounds;
            }
        }

        // First count how many finished slots actually produce visual + collider meshes so we
        // can batch them into ONE single Mesh.AllocateWritableMeshData() call!
        int visualCount = 0;
        int colCount    = 0;
        for (int i = 0; i < _finishedSubSlots.Count; i++)
        {
            SubchunkJobSlot slot = _finishedSubSlots[i];
            SubchunkMeshSummary sum = slot.OutSummary.Value;
            if (sum.HasAnyGeometry != 0) visualCount++;
            if (slot.BuildCollider && slot.OutColIndices.Length > 0) colCount++;
        }

        int totalMeshes = visualCount + colCount;
        Mesh.MeshDataArray meshDataArray = totalMeshes > 0 ? Mesh.AllocateWritableMeshData(totalMeshes) : default;
        _batchUploadMeshes.Clear();
        int mdCursor = 0;

        try
        {
            for (int i = 0; i < _finishedSubSlots.Count; i++)
            {
                SubchunkJobSlot slot = _finishedSubSlots[i];
                slot.InUse = false;

                var colCoord = new Vector2Int(slot.Key.CX, slot.Key.CZ);
                SubchunkMeshSummary sum = slot.OutSummary.Value;

                // Discard stale version if chunk was unloaded or edited again mid-job
                if (!cache.TryGetValue(colCoord, out VoxelChunkData currentData) ||
                    currentData == null ||
                    currentData.Version != slot.Version)
                {
                    continue;
                }

                if (sum.HasAnyGeometry == 0 && !slot.BuiltCustomMesh)
                {
                    RemoveSingleSubchunk(slot.Key, sum.VisibilityMask15);
                    continue;
                }

                LiveSubchunk sub = GetOrCreateLiveSubchunk(slot.Key);
                sub.Version   = slot.Version;
                sub.VisMask15 = sum.VisibilityMask15;
                sub.HasSolid  = sum.SolidIndexCount > 0;
                sub.HasWater  = sum.WaterIndexCount > 0;
                sub.HasCutout = sum.CutoutIndexCount > 0;
                sub.HasCustom = slot.BuiltCustomMesh;

                if (!slot.BuiltCustomMesh && sub.CustomRenderMesh != null)
                {
                    ReturnCustomMesh(sub.CustomRenderMesh);
                    sub.CustomRenderMesh = null;
                }

                if (sum.HasAnyGeometry != 0)
                {
                    Vector3 bMin = sum.BoundsMin;
                    Vector3 bMax = sum.BoundsMax;
                    sub.LocalBounds = new Bounds((bMin + bMax) * 0.5f, bMax - bMin);
                    if (slot.BuiltCustomMesh)
                        sub.LocalBounds.Encapsulate(slot.CustomLocalBounds);

                    if (sub.RenderMesh == null) sub.RenderMesh = RentMesh();
                    VoxelMeshDataUploader.PopulatePackedMeshData(
                        meshDataArray[mdCursor++],
                        slot.OutVertices.AsArray(),
                        slot.OutSolidIndices.AsArray(),
                        slot.OutWaterIndices.AsArray(),
                        slot.OutCutoutIndices.AsArray(),
                        in sub.LocalBounds);
                    _batchUploadMeshes.Add(sub.RenderMesh);
                }
                else
                {
                    // Custom-only subchunk (e.g., floating anvil/slab in an empty sky subchunk)
                    sub.LocalBounds = slot.CustomLocalBounds;
                    if (sub.RenderMesh != null)
                    {
                        ReturnMesh(sub.RenderMesh);
                        sub.RenderMesh = null;
                    }
                }

                if (slot.BuildCollider && slot.OutColIndices.Length > 0 && isInPhysicsBubble(colCoord))
                {
                    // Must complete any previous bake before overwriting ColliderMesh!
                    if (sub.IsBaking)
                    {
                        sub.BakeHandle.Complete();
                        sub.IsBaking = false;
                    }
                    if (sub.ColliderMesh == null) sub.ColliderMesh = RentMesh();
                    VoxelMeshDataUploader.PopulateColliderMeshData(
                        meshDataArray[mdCursor++],
                        slot.OutColVertices.AsArray(),
                        slot.OutColIndices.AsArray(),
                        in sub.LocalBounds);
                    _batchUploadMeshes.Add(sub.ColliderMesh);
                }
                else
                {
                    ReleaseColliderProxy(sub);
                }
            }

            if (_batchUploadMeshes.Count > 0)
            {
                // Shrink-safe: if any stale slots were skipped, apply only populated meshes
                if (_batchUploadMeshes.Count == totalMeshes)
                {
                    Mesh.ApplyAndDisposeWritableMeshData(meshDataArray, _batchUploadMeshes, VoxelMeshDataUploader.FastUploadFlags);
                    totalMeshes = 0; // disposed!
                }
                else
                {
                    // Fallback when a stale slot skipped mid-batch
                    for (int m = _batchUploadMeshes.Count; m < totalMeshes; m++)
                        _batchUploadMeshes.Add(RentMesh());
                    Mesh.ApplyAndDisposeWritableMeshData(meshDataArray, _batchUploadMeshes, VoxelMeshDataUploader.FastUploadFlags);
                    for (int m = mdCursor; m < _batchUploadMeshes.Count; m++)
                        ReturnMesh(_batchUploadMeshes[m]);
                    totalMeshes = 0;
                }
            }
        }
        finally
        {
            if (totalMeshes > 0)
                meshDataArray.Dispose();
        }

        // Now register/update finalized meshes in BRG + schedule async Physics.BakeMesh!
        int minY = _settings.minHeight;
        for (int i = 0; i < _finishedSubSlots.Count; i++)
        {
            SubchunkJobSlot slot = _finishedSubSlots[i];
            if (!_liveSubchunks.TryGetValue(slot.Key, out LiveSubchunk sub))
                continue;
            if (sub.RenderMesh == null && !sub.HasCustom)
                continue;
            if (sub.Version != slot.Version) continue;

            if (sub.RenderMesh != null) sub.RenderMesh.bounds = sub.LocalBounds;
            var colCoord = new Vector2Int(slot.Key.CX, slot.Key.CZ);
            float3 worldOrigin = new float3(slot.Key.CX * SUBCHUNK_SIZE, minY + slot.Key.SY * SUBCHUNK_SIZE, slot.Key.CZ * SUBCHUNK_SIZE);
            bool castShadows = isInShadowRange(colCoord);

            if (sub.BrgSlot < 0)
            {
                sub.BrgSlot = _brg.RegisterSubchunk(
                    sub.RenderMesh, worldOrigin, new float3(1f, 1f, 1f), in sub.LocalBounds,
                    lodLevel: 0, sub.HasSolid, sub.HasWater, castShadows,
                    sub.CustomRenderMesh, sub.HasCustom, sub.HasCutout);
            }
            else
            {
                _brg.UpdateSubchunk(
                    sub.BrgSlot, sub.RenderMesh, worldOrigin, new float3(1f, 1f, 1f), in sub.LocalBounds,
                    sub.HasSolid, sub.HasWater, castShadows,
                    sub.CustomRenderMesh, sub.HasCustom, sub.HasCutout);
            }

            _visGraph.SetCell(slot.Key.CX, slot.Key.SY, slot.Key.CZ, sub.VisMask15, sub.BrgSlot);

            if (sub.ColliderMesh != null && sub.ColliderMesh.vertexCount > 0 && isInPhysicsBubble(colCoord))
            {
                sub.ColliderMesh.bounds = sub.LocalBounds;
                ScheduleColliderBake(sub, immediate: slot.HighPriority || isBootstrap);
            }
        }
    }

    // ── Exact-Y LOD1 (2×1×2) / LOD2 (4×1×4) Pipeline ─────────────────────────

    private void SchedulePendingLodJobs()
    {
        if (_pendingLodQueue.Count == 0 || !_burstBlockMeta.IsCreated) return;
        if (_generator is not OverworldGenerator og) return;

        int worldH = _settings.TotalWorldHeight;
        VoxelWorldSettings settingsRef = _settings;
        int seedRef = _seed;

        for (int i = 0; i < _lodJobSlots.Length; i++)
        {
            LodJobSlot slot = _lodJobSlots[i];
            if (slot.InUse) continue;

            if (!TryPopClosestLodKey(out LodCellKey key))
                break;
            if (!_desiredLodKeys.Contains(key) || _liveLodColumns.ContainsKey(key))
                continue;

            int lodScaleXZ = key.LodLevel == 1 ? 2 : 4;
            slot.EnsureColumnCapacity(worldH);

            slot.InUse          = true;
            slot.Key            = key;
            slot.LodScaleXZ     = lodScaleXZ;
            slot.WorldHeight    = worldH;
            slot.Stage          = 1;
            slot.Stage1Done     = false;
            slot.Stage1Failed   = false;
            slot.BuildingColumn = new LiveLodColumn { Key = key };

            var originBlockXZ = new Vector2Int(key.CellX * SUBCHUNK_SIZE * lodScaleXZ, key.CellZ * SUBCHUNK_SIZE * lodScaleXZ);
            LodJobSlot capturedSlot = slot;

            // Run exact Mathf.PerlinNoise + blended heightmap off-thread (never blocks main thread!)
            slot.Stage1Task = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    og.GenerateExactLodColumn(
                        originBlockXZ,
                        lodScaleXZ,
                        settingsRef,
                        seedRef,
                        capturedSlot.ExactLodColumn,
                        out int minSec,
                        out int maxSec);
                    capturedSlot.CurrentSection = minSec;
                    capturedSlot.MaxSection     = maxSec;
                }
                catch (Exception e)
                {
                    Debug.LogError($"[VoxelSubchunkEngine] LOD generation failed for {originBlockXZ}: {e}");
                    capturedSlot.Stage1Failed = true;
                }
                finally
                {
                    capturedSlot.Stage1Done = true;
                }
            });
        }
    }

    private void CompleteFinishedLodJobs(double budgetMs, Stopwatch sw)
    {
        int minY = _settings.minHeight;
        float waterH = _settings.waterHeight;
        bool debugOres = _settings.debugOresOnly;
        BuildDebugOreMask(out ulong oreMask0, out ulong oreMask1);

        for (int i = 0; i < _lodJobSlots.Length; i++)
        {
            LodJobSlot slot = _lodJobSlots[i];
            if (!slot.InUse) continue;

            if (slot.Stage == 1)
            {
                if (!slot.Stage1Done) continue;

                if (slot.Stage1Failed || !_desiredLodKeys.Contains(slot.Key))
                {
                    ReleaseLodColumn(slot.BuildingColumn);
                    slot.BuildingColumn = null;
                    slot.InUse = false;
                    continue;
                }

                if (slot.MaxSection < slot.CurrentSection)
                {
                    _liveLodColumns[slot.Key] = slot.BuildingColumn;
                    IncrementLodCount(slot.Key.LodLevel, +1);
                    slot.BuildingColumn = null;
                    slot.InUse = false;
                    continue;
                }

                slot.Stage = 2;
                DispatchNextLodMeshSlice(slot, debugOres, oreMask0, oreMask1, waterH);
                continue;
            }

            if (!slot.Handle.IsCompleted) continue;
            slot.Handle.Complete();

            if (!_desiredLodKeys.Contains(slot.Key))
            {
                ReleaseLodColumn(slot.BuildingColumn);
                slot.BuildingColumn = null;
                slot.InUse = false;
                continue;
            }

            // Stage 2: One vertical exact-Y (16-block) LOD slice finished Burst greedy meshing!
            SubchunkMeshSummary sum = slot.OutSummary.Value;
            if (sum.HasAnyGeometry != 0)
            {
                Vector3 bMin = sum.BoundsMin;
                Vector3 bMax = sum.BoundsMax;
                var localBounds = new Bounds((bMin + bMax) * 0.5f, bMax - bMin);

                Mesh mesh = RentMesh();
                var mda = Mesh.AllocateWritableMeshData(1);
                VoxelMeshDataUploader.PopulatePackedMeshData(
                    mda[0],
                    slot.OutVertices.AsArray(),
                    slot.OutSolidIndices.AsArray(),
                    slot.OutWaterIndices.AsArray(),
                    slot.OutCutoutIndices.AsArray(),
                    in localBounds);
                Mesh.ApplyAndDisposeWritableMeshData(mda, mesh, VoxelMeshDataUploader.FastUploadFlags);
                mesh.bounds = localBounds;

                int sXZ = slot.LodScaleXZ;
                // Y scale is 1.0 so sea level (Y=0.875) & terrain heights match LOD0 EXACTLY!
                float3 worldOrigin = new float3(
                    slot.Key.CellX * SUBCHUNK_SIZE * sXZ,
                    minY + slot.CurrentSection * SUBCHUNK_SIZE,
                    slot.Key.CellZ * SUBCHUNK_SIZE * sXZ);

                int brgSlot = _brg.RegisterSubchunk(
                    mesh, worldOrigin, new float3(sXZ, 1f, sXZ), in localBounds,
                    lodLevel: slot.Key.LodLevel,
                    hasSolid: sum.SolidIndexCount > 0,
                    hasWater: sum.WaterIndexCount > 0,
                    castShadows: false,
                    hasCutout: sum.CutoutIndexCount > 0);

                if (brgSlot >= 0)
                {
                    slot.BuildingColumn.Meshes.Add(mesh);
                    slot.BuildingColumn.BrgSlots.Add(brgSlot);
                }
                else
                {
                    ReturnMesh(mesh);
                }
            }

            slot.CurrentSection++;
            if (slot.CurrentSection <= slot.MaxSection)
            {
                DispatchNextLodMeshSlice(slot, debugOres, oreMask0, oreMask1, waterH);
            }
            else
            {
                _liveLodColumns[slot.Key] = slot.BuildingColumn;
                IncrementLodCount(slot.Key.LodLevel, +1);
                slot.BuildingColumn = null;
                slot.InUse = false;
            }

            if (sw.Elapsed.TotalMilliseconds >= budgetMs + 1.0)
                break;
        }
    }

    private unsafe void DispatchNextLodMeshSlice(LodJobSlot slot, bool debugOres, ulong oreMask0, ulong oreMask1, float waterH)
    {
        int secY0 = slot.CurrentSection * SUBCHUNK_SIZE;
        int worldH = slot.WorldHeight;

        byte[] src = slot.ExactLodColumn;
        byte*  dst = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(slot.PaddedSlice);

        for (int px = 0; px < 18; px++)
        {
            for (int pz = 0; pz < 18; pz++)
            {
                int srcCol = (px * 18 + pz) * worldH;
                int dstCol = (px * 18 + pz) * 18;

                for (int py = 0; py < 18; py++)
                {
                    int ly = secY0 + py - 1;
                    dst[dstCol + py] = (uint)ly < (uint)worldH ? src[srcCol + ly] : (byte)0;
                }
            }
        }

        var meshJob = new BurstBinaryGreedyMeshJob
        {
            PaddedBlocks    = slot.PaddedSlice,
            PaddedRotations = _emptyLightBuf,
            BlockMeta       = _burstBlockMeta,
            PaddedLightR    = _emptyLightBuf,
            PaddedLightG    = _emptyLightBuf,
            PaddedLightB    = _emptyLightBuf,
            HasRotations    = false,
            HasBlockLight   = false,
            BuildCollider   = false,
            DebugOresOnly   = debugOres,
            DebugOreMask0   = oreMask0,
            DebugOreMask1   = oreMask1,
            WaterHeight     = waterH,
            OutVertices      = slot.OutVertices,
            OutSolidIndices  = slot.OutSolidIndices,
            OutWaterIndices  = slot.OutWaterIndices,
            OutCutoutIndices = slot.OutCutoutIndices,
            OutColVertices   = slot.DummyColVerts,
            OutColIndices    = slot.DummyColIndices,
            OutSummary       = slot.OutSummary
        };

        slot.Handle = meshJob.Schedule();
    }

    // ── Async Physics Bubble Colliders ────────────────────────────────────────

    private void ScheduleColliderBake(LiveSubchunk sub, bool immediate)
    {
        if (sub.ColliderMesh == null || sub.ColliderMesh.vertexCount == 0) return;

        if (sub.IsBaking)
        {
            sub.BakeHandle.Complete();
            sub.IsBaking = false;
        }

        var bakeJob = new BakeColliderJob
        {
            MeshId         = sub.ColliderMesh.GetEntityId(),
            CookingOptions = FastCookingOptions
        };
        sub.BakeHandle = bakeJob.Schedule();
        sub.IsBaking   = true;

        if (immediate)
        {
            FinalizeSubchunkCollider(sub, forceComplete: true);
        }
        else if (!_bakingColliders.Contains(sub))
        {
            _bakingColliders.Add(sub);
        }
    }

    private void FinalizePendingColliders(bool forceComplete)
    {
        for (int i = _bakingColliders.Count - 1; i >= 0; i--)
        {
            LiveSubchunk sub = _bakingColliders[i];
            if (sub == null || !sub.IsBaking)
            {
                _bakingColliders.RemoveAt(i);
                continue;
            }

            if (FinalizeSubchunkCollider(sub, forceComplete))
                _bakingColliders.RemoveAt(i);
        }
    }

    private bool FinalizeSubchunkCollider(LiveSubchunk sub, bool forceComplete)
    {
        if (!sub.IsBaking) return true;
        if (!forceComplete && !sub.BakeHandle.IsCompleted) return false;

        sub.BakeHandle.Complete();
        sub.IsBaking = false;

        if (sub.ColliderMesh == null || sub.ColliderMesh.vertexCount == 0 || !_liveSubchunks.ContainsKey(sub.Key))
        {
            ReleaseColliderProxy(sub);
            return true;
        }

        if (sub.ColliderGo == null)
        {
            sub.ColliderGo = RentColliderProxy();
            sub.MeshCollider = sub.ColliderGo.GetComponent<MeshCollider>();
            sub.ColliderGo.transform.position = new Vector3(
                sub.Key.CX * SUBCHUNK_SIZE,
                _settings.minHeight + sub.Key.SY * SUBCHUNK_SIZE,
                sub.Key.CZ * SUBCHUNK_SIZE);
            sub.ColliderGo.SetActive(true);
        }

        sub.MeshCollider.sharedMesh = null;
        sub.MeshCollider.sharedMesh = sub.ColliderMesh;
        sub.MeshCollider.enabled    = true;

        if (!sub.HasActiveCollider)
        {
            sub.HasActiveCollider = true;
            _activeColliderCount++;
        }

        return true;
    }

    private void ReleaseColliderProxy(LiveSubchunk sub)
    {
        if (sub.IsBaking)
        {
            sub.BakeHandle.Complete();
            sub.IsBaking = false;
        }
        if (sub.HasActiveCollider)
        {
            sub.HasActiveCollider = false;
            _activeColliderCount = math.max(0, _activeColliderCount - 1);
        }
        if (sub.ColliderGo != null)
        {
            if (sub.MeshCollider != null)
            {
                sub.MeshCollider.sharedMesh = null;
                sub.MeshCollider.enabled    = false;
            }
            sub.ColliderGo.SetActive(false);
            _colliderPool.Push(sub.ColliderGo);
            sub.ColliderGo   = null;
            sub.MeshCollider = null;
        }
        if (sub.ColliderMesh != null)
        {
            ReturnMesh(sub.ColliderMesh);
            sub.ColliderMesh = null;
        }
    }

    private GameObject RentColliderProxy()
    {
        if (_colliderPool.Count > 0)
            return _colliderPool.Pop();

        var go = new GameObject("SubchunkCollider");
        go.layer = _chunkLayer;
        go.transform.SetParent(_colliderRoot, false);
        var mc = go.AddComponent<MeshCollider>();
        mc.cookingOptions = FastCookingOptions;
        mc.enabled = false;
        go.AddComponent<VoxelTerrainCollider>();
        return go;
    }

    // ── Subchunk Snapshot & Backrooms Block-Light BFS Helpers ─────────────────

    private static unsafe void FillPaddedSubchunkBlocks(
        VoxelChunkData center, in ChunkNeighborhood3x3 nb, int sectionY, NativeArray<byte> paddedOut)
    {
        int w  = center.Width;
        int h  = center.Height;
        int y0 = sectionY * SUBCHUNK_SIZE;
        byte* dst = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(paddedOut);

        for (int px = 0; px < 18; px++)
        {
            int lx = px - 1;
            for (int pz = 0; pz < 18; pz++)
            {
                int lz = pz - 1;
                int dstCol = (px * 18 + pz) * 18;

                // Fast interior copy path
                if ((uint)lx < (uint)w && (uint)lz < (uint)w)
                {
                    byte[] raw = center.RawBlocks;
                    int srcCol = (lx * w + lz) * h;
                    for (int py = 0; py < 18; py++)
                    {
                        int ly = y0 + py - 1;
                        dst[dstCol + py] = (uint)ly < (uint)h ? raw[srcCol + ly] : (byte)0;
                    }
                }
                else
                {
                    for (int py = 0; py < 18; py++)
                    {
                        int ly = y0 + py - 1;
                        dst[dstCol + py] = nb.Sample(lx, ly, lz, w, h);
                    }
                }
            }
        }
    }

    private static unsafe void FillPaddedSubchunkRotations(
        VoxelChunkData center, in ChunkNeighborhood3x3 nb, int sectionY, NativeArray<byte> paddedRotOut)
    {
        int w  = center.Width;
        int h  = center.Height;
        int y0 = sectionY * SUBCHUNK_SIZE;
        byte* dst = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(paddedRotOut);

        for (int px = 0; px < 18; px++)
        {
            int lx = px - 1;
            for (int pz = 0; pz < 18; pz++)
            {
                int lz = pz - 1;
                int dstCol = (px * 18 + pz) * 18;
                for (int py = 0; py < 18; py++)
                {
                    int ly = y0 + py - 1;
                    dst[dstCol + py] = nb.SampleRotation(lx, ly, lz, w, h);
                }
            }
        }
    }

    private unsafe bool ComputeSubchunkBlockLight(
        VoxelChunkData center, in ChunkNeighborhood3x3 nb, int sectionY,
        VoxelBlockRegistry registry,
        NativeArray<byte> outR, NativeArray<byte> outG, NativeArray<byte> outB)
    {
        int w  = center.Width;
        int h  = center.Height;
        int y0 = sectionY * SUBCHUNK_SIZE;

        // Vertical window clamp: in tall worlds (e.g. Overworld h=256), light from emitters
        // further than 15 blocks vertically cannot reach this 16-block section, cutting BFS volume ~5.5x.
        int yMin = h > 48 ? Math.Max(0, y0 - 15) : 0;
        int yMax = h > 48 ? Math.Min(h - 1, y0 + SUBCHUNK_SIZE - 1 + 15) : (h - 1);
        int vy   = yMax - yMin + 1;

        const int pad = 12;
        int vx    = w + pad * 2;
        int vz    = w + pad * 2;
        int total = vx * vy * vz;

        if (_bfsSolid == null || _bfsSolid.Length < total)
        {
            _bfsSolid = new byte[total];
            _bfsR     = new byte[total];
            _bfsG     = new byte[total];
            _bfsB     = new byte[total];
            _bfsInQ   = new bool[total];
        }
        else
        {
            Array.Clear(_bfsSolid, 0, total);
            Array.Clear(_bfsR, 0, total);
            Array.Clear(_bfsG, 0, total);
            Array.Clear(_bfsB, 0, total);
            Array.Clear(_bfsInQ, 0, total);
        }
        _bfsQueue.Clear();

        BlockRenderMeta[] metaTbl = registry.FastMetaTable;
        int strideZ = vy;
        int strideX = vy * vz;

        for (int ix = 0; ix < vx; ix++)
        {
            int lx = ix - pad;
            for (int iz = 0; iz < vz; iz++)
            {
                int lz = iz - pad;
                int colBase = ix * strideX + iz * strideZ;
                for (int iy = 0; iy < vy; iy++)
                {
                    int ly = yMin + iy;
                    byte id = nb.Sample(lx, ly, lz, w, h);
                    if (id == 0) continue;
                    ref readonly BlockRenderMeta m = ref metaTbl[id];
                    if (!m.Exists) continue;

                    int idx = colBase + iy;
                    if (m.IsFullOpaqueCube) _bfsSolid[idx] = 1;
                    if (m.LightEmission > 0 && (m.LightR | m.LightG | m.LightB) != 0)
                    {
                        _bfsR[idx] = m.LightR;
                        _bfsG[idx] = m.LightG;
                        _bfsB[idx] = m.LightB;
                        _bfsQueue.Enqueue(idx);
                        _bfsInQ[idx] = true;
                    }
                }
            }
        }

        if (_bfsQueue.Count == 0) return false;

        int* dx = stackalloc int[6] { 1, -1, 0,  0, 0,  0 };
        int* dy = stackalloc int[6] { 0,  0, 1, -1, 0,  0 };
        int* dz = stackalloc int[6] { 0,  0, 0,  0, 1, -1 };

        while (_bfsQueue.Count > 0)
        {
            int idx = _bfsQueue.Dequeue();
            _bfsInQ[idx] = false;

            byte nr = _bfsR[idx] > 1 ? (byte)(_bfsR[idx] - 1) : (byte)0;
            byte ng = _bfsG[idx] > 1 ? (byte)(_bfsG[idx] - 1) : (byte)0;
            byte nbVal = _bfsB[idx] > 1 ? (byte)(_bfsB[idx] - 1) : (byte)0;
            if ((nr | ng | nbVal) == 0) continue;

            int ix  = idx / strideX;
            int rem = idx - ix * strideX;
            int iz  = rem / strideZ;
            int iy  = rem - iz * strideZ;

            for (int d = 0; d < 6; d++)
            {
                int nix = ix + dx[d];
                int niy = iy + dy[d];
                int niz = iz + dz[d];
                if ((uint)nix >= (uint)vx || (uint)niy >= (uint)vy || (uint)niz >= (uint)vz) continue;

                int nidx = nix * strideX + niz * strideZ + niy;
                if (_bfsSolid[nidx] != 0) continue;

                bool chg = false;
                if (nr > _bfsR[nidx])    { _bfsR[nidx] = nr;    chg = true; }
                if (ng > _bfsG[nidx])    { _bfsG[nidx] = ng;    chg = true; }
                if (nbVal > _bfsB[nidx]) { _bfsB[nidx] = nbVal; chg = true; }
                if (chg && !_bfsInQ[nidx])
                {
                    _bfsQueue.Enqueue(nidx);
                    _bfsInQ[nidx] = true;
                }
            }
        }

        // Copy 18×18×18 section slice into NativeArrays for BurstBinaryGreedyMeshJob & MicroVoxelWorldBlockCache
        byte* dstR = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(outR);
        byte* dstG = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(outG);
        byte* dstB = (byte*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(outB);

        for (int px = 0; px < 18; px++)
        {
            int ix = (px - 1) + pad;
            for (int pz = 0; pz < 18; pz++)
            {
                int iz = (pz - 1) + pad;
                int srcCol = ix * strideX + iz * strideZ;
                int dstCol = (px * 18 + pz) * 18;
                for (int py = 0; py < 18; py++)
                {
                    int iy = (y0 + py - 1) - yMin;
                    if ((uint)iy < (uint)vy)
                    {
                        dstR[dstCol + py] = _bfsR[srcCol + iy];
                        dstG[dstCol + py] = _bfsG[srcCol + iy];
                        dstB[dstCol + py] = _bfsB[srcCol + iy];
                    }
                    else
                    {
                        dstR[dstCol + py] = 0;
                        dstG[dstCol + py] = 0;
                        dstB[dstCol + py] = 0;
                    }
                }
            }
        }

        return true;
    }

    // ── Queue / Resource / Cleanup Helpers ────────────────────────────────────

    private bool TryPopNextSubchunkReq(out PendingSubchunkReq req)
    {
        if (_prioritySubQueue.Count > 0)
        {
            req = _prioritySubQueue.Dequeue();
            _queuedSubKeys.Remove(req.Key);
            return true;
        }

        int count = _normalSubQueue.Count;
        if (count == 0)
        {
            req = default;
            return false;
        }

        // Closest column to player first
        int bestIdx = 0;
        int bestDistSq = int.MaxValue;
        int fx = _focusChunk.x;
        int fz = _focusChunk.y;
        for (int i = 0; i < count; i++)
        {
            var k = _normalSubQueue[i].Key;
            int dx = k.CX - fx;
            int dz = k.CZ - fz;
            int d2 = dx * dx + dz * dz;
            if (d2 < bestDistSq)
            {
                bestDistSq = d2;
                bestIdx = i;
            }
        }

        req = _normalSubQueue[bestIdx];
        int last = count - 1;
        _normalSubQueue[bestIdx] = _normalSubQueue[last];
        _normalSubQueue.RemoveAt(last);
        _queuedSubKeys.Remove(req.Key);
        return true;
    }

    private bool TryPopClosestLodKey(out LodCellKey key)
    {
        int count = _pendingLodQueue.Count;
        if (count == 0)
        {
            key = default;
            return false;
        }

        int bestIdx = 0;
        float bestScore = float.MaxValue;
        float fx = _focusChunk.x;
        float fz = _focusChunk.y;

        for (int i = 0; i < count; i++)
        {
            LodCellKey k = _pendingLodQueue[i];
            int scale = k.LodLevel == 1 ? 2 : 4;
            float cx = (k.CellX + 0.5f) * scale;
            float cz = (k.CellZ + 0.5f) * scale;
            float dx = cx - fx;
            float dz = cz - fz;
            // Slightly prefer LOD1 before LOD2 so inner ring fills first
            float score = dx * dx + dz * dz + (k.LodLevel == 2 ? 100f : 0f);
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }

        key = _pendingLodQueue[bestIdx];
        int last = count - 1;
        _pendingLodQueue[bestIdx] = _pendingLodQueue[last];
        _pendingLodQueue.RemoveAt(last);
        _queuedLodKeys.Remove(key);
        return true;
    }

    private LiveSubchunk GetOrCreateLiveSubchunk(SubchunkKey key)
    {
        if (_liveSubchunks.TryGetValue(key, out LiveSubchunk existing))
            return existing;

        var sub = new LiveSubchunk { Key = key };
        _liveSubchunks[key] = sub;

        var colCoord = new Vector2Int(key.CX, key.CZ);
        if (!_columnSubchunks.TryGetValue(colCoord, out var list))
        {
            list = new List<LiveSubchunk>(4);
            _columnSubchunks[colCoord] = list;
        }
        list.Add(sub);
        return sub;
    }

    private void RemoveSingleSubchunk(SubchunkKey key, ushort visMask)
    {
        if (_liveSubchunks.TryGetValue(key, out LiveSubchunk sub))
        {
            ReleaseSubchunkResources(sub);
            _liveSubchunks.Remove(key);
            var colCoord = new Vector2Int(key.CX, key.CZ);
            if (_columnSubchunks.TryGetValue(colCoord, out var list))
                list.Remove(sub);
        }
        _visGraph.SetCell(key.CX, key.SY, key.CZ, visMask, -1);
    }

    private void ReleaseSubchunkResources(LiveSubchunk sub)
    {
        ReleaseColliderProxy(sub);
        if (sub.BrgSlot >= 0 && _brg != null)
        {
            _brg.UnregisterSubchunk(sub.BrgSlot);
            sub.BrgSlot = -1;
        }
        if (sub.RenderMesh != null)
        {
            ReturnMesh(sub.RenderMesh);
            sub.RenderMesh = null;
        }
        if (sub.CustomRenderMesh != null)
        {
            ReturnCustomMesh(sub.CustomRenderMesh);
            sub.CustomRenderMesh = null;
        }
        sub.HasCustom = false;
    }

    private void UnloadLodColumn(LodCellKey key)
    {
        if (!_liveLodColumns.TryGetValue(key, out LiveLodColumn col)) return;
        ReleaseLodColumn(col);
        _liveLodColumns.Remove(key);
        IncrementLodCount(key.LodLevel, -1);
    }

    private void ReleaseLodColumn(LiveLodColumn col)
    {
        if (col == null) return;
        for (int i = 0; i < col.BrgSlots.Count; i++)
        {
            if (col.BrgSlots[i] >= 0 && _brg != null)
                _brg.UnregisterSubchunk(col.BrgSlots[i]);
        }
        for (int i = 0; i < col.Meshes.Count; i++)
            ReturnMesh(col.Meshes[i]);
        col.BrgSlots.Clear();
        col.Meshes.Clear();
    }

    private void IncrementLodCount(byte lodLevel, int delta)
    {
        if (lodLevel == 1) _lod1ColumnCount = math.max(0, _lod1ColumnCount + delta);
        else if (lodLevel == 2) _lod2ColumnCount = math.max(0, _lod2ColumnCount + delta);
    }

    private Mesh RentMesh()
    {
        if (_meshPool.Count > 0)
            return _meshPool.Pop();

        var m = new Mesh { name = "SubchunkPackedMesh" };
        m.MarkDynamic();
        return m;
    }

    private void ReturnMesh(Mesh m)
    {
        if (m == null) return;
        m.Clear(keepVertexLayout: true);
        if (_meshPool.Count < 1024)
            _meshPool.Push(m);
        else
            UnityEngine.Object.Destroy(m);
    }

    private Mesh RentCustomMesh()
    {
        if (_customMeshPool.Count > 0)
            return _customMeshPool.Pop();

        var m = new Mesh { name = "SubchunkMicroVoxelMesh" };
        m.MarkDynamic();
        return m;
    }

    private void ReturnCustomMesh(Mesh m)
    {
        if (m == null) return;
        m.Clear();
        if (_customMeshPool.Count < 256)
            _customMeshPool.Push(m);
        else
            UnityEngine.Object.Destroy(m);
    }

    private static void ApplyCustomMeshData(
        Mesh mesh,
        List<Vector3> verts, List<Vector3> normals, List<Color32> colors,
        List<Vector2> uvs, List<Vector4> lightUVs, List<int> indices,
        Bounds bounds)
    {
        mesh.Clear();
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetNormals(normals);
        mesh.SetColors(colors);
        mesh.SetUVs(0, uvs);
        mesh.SetUVs(1, lightUVs);
        mesh.SetTriangles(indices, 0, calculateBounds: false);
        mesh.bounds = bounds;
    }

    private void BuildDebugOreMask(out ulong mask0, out ulong mask1)
    {
        mask0 = 0UL;
        mask1 = 0UL;
        if (_settings == null || !_settings.debugOresOnly) return;

        if (_settings.debugOreBlockIds != null && _settings.debugOreBlockIds.Length > 0)
        {
            for (int i = 0; i < _settings.debugOreBlockIds.Length; i++)
            {
                byte id = _settings.debugOreBlockIds[i];
                if (id < 64) mask0 |= (1UL << id);
                else if (id < 128) mask1 |= (1UL << (id - 64));
            }
        }
        else
        {
            for (int id = 11; id < 64; id++) mask0 |= (1UL << id);
            mask1 = ulong.MaxValue;
        }
    }

    private int CountActiveSubJobs()
    {
        int c = 0;
        for (int i = 0; i < _subJobSlots.Length; i++) if (_subJobSlots[i].InUse) c++;
        return c;
    }

    private int CountActiveLodJobs()
    {
        int c = 0;
        for (int i = 0; i < _lodJobSlots.Length; i++) if (_lodJobSlots[i].InUse) c++;
        return c;
    }

    public void ClearAllRenderData()
    {
        // Complete all in-flight jobs before clearing!
        for (int i = 0; i < _subJobSlots.Length; i++)
        {
            if (_subJobSlots[i] != null && _subJobSlots[i].InUse)
            {
                _subJobSlots[i].Handle.Complete();
                _subJobSlots[i].InUse = false;
            }
        }
        for (int i = 0; i < _lodJobSlots.Length; i++)
        {
            if (_lodJobSlots[i] != null && _lodJobSlots[i].InUse)
            {
                if (_lodJobSlots[i].Stage == 1 && !_lodJobSlots[i].Stage1Done)
                    try { _lodJobSlots[i].Stage1Task?.Wait(); } catch { }
                else if (_lodJobSlots[i].Stage == 2)
                    _lodJobSlots[i].Handle.Complete();
                ReleaseLodColumn(_lodJobSlots[i].BuildingColumn);
                _lodJobSlots[i].BuildingColumn = null;
                _lodJobSlots[i].Stage1Task = null;
                _lodJobSlots[i].InUse = false;
            }
        }

        foreach (var sub in _liveSubchunks.Values)
            ReleaseSubchunkResources(sub);
        _liveSubchunks.Clear();
        _columnSubchunks.Clear();

        foreach (var col in _liveLodColumns.Values)
            ReleaseLodColumn(col);
        _liveLodColumns.Clear();

        _desiredLodKeys.Clear();
        _prioritySubQueue.Clear();
        _normalSubQueue.Clear();
        _queuedSubKeys.Clear();
        _pendingLodQueue.Clear();
        _queuedLodKeys.Clear();
        _bakingColliders.Clear();

        _brg?.ClearAllSubchunks();
        _visGraph?.ClearGrid();

        _lod1ColumnCount     = 0;
        _lod2ColumnCount     = 0;
        _activeColliderCount = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ClearAllRenderData();

        for (int i = 0; i < _subJobSlots.Length; i++) _subJobSlots[i]?.Dispose();
        for (int i = 0; i < _lodJobSlots.Length; i++) _lodJobSlots[i]?.Dispose();

        while (_meshPool.Count > 0)
        {
            Mesh m = _meshPool.Pop();
            if (m != null) UnityEngine.Object.Destroy(m);
        }
        while (_customMeshPool.Count > 0)
        {
            Mesh m = _customMeshPool.Pop();
            if (m != null) UnityEngine.Object.Destroy(m);
        }
        while (_colliderPool.Count > 0)
        {
            GameObject go = _colliderPool.Pop();
            if (go != null) UnityEngine.Object.Destroy(go);
        }

        if (_packedOpaqueMat     != null) UnityEngine.Object.Destroy(_packedOpaqueMat);
        if (_packedCutoutMat     != null) UnityEngine.Object.Destroy(_packedCutoutMat);
        if (_packedWaterMat      != null) UnityEngine.Object.Destroy(_packedWaterMat);
        if (_customMicroVoxelMat != null) UnityEngine.Object.Destroy(_customMicroVoxelMat);
        if (_burstBlockMeta.IsCreated) _burstBlockMeta.Dispose();
        if (_emptyLightBuf.IsCreated)  _emptyLightBuf.Dispose();

        _brg?.Dispose();
        _visGraph?.Dispose();

        if (_colliderRoot != null) UnityEngine.Object.Destroy(_colliderRoot.gameObject);
    }
}
