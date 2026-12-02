using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelWorldManager — Central orchestrator for the voxel world system.
//
//  UNIFIED HIGH-PERFORMANCE PIPELINE (Phases 0–3, enabled via useBurstBrgPipeline):
//  1. 3-Tier Quantized LOD Rings (zero overlap, zero gaps):
//       • LOD 0 (1×1×1, editable, caves, ores, trees) out to lod0RadiusInChunks
//       • LOD 1 (2×2×2, 32m super-columns, surface+water+canopy) out to lod1RadiusInChunks
//       • LOD 2 (4×4×4, 64m mega-columns, heightmap+water) out to viewDistanceInChunks
//  2. Burst SIMD Overworld + LOD generation with 4-block coarse climate blending.
//  3. 16×16×16 vertical subchunks meshed off-thread via Burst Binary Greedy
//     Meshing into 16-byte VoxelPackedVertex buffers + Texture2DArray.
//  4. Unity 6 BatchRendererGroup (BRG) GPU-driven rendering with URP shadows,
//     depth, and Burst BFS 15-bit Cave Occlusion Culling (0 chunk GameObjects!).
//  5. Distance-gated Physics Bubble (radius 3 around player + radius 1 around
//     active VoxelGridMotor robots) with async Physics.BakeMesh(EntityId) jobs.
//  6. Retains Phase 0 GameObject fallback when useBurstBrgPipeline == false.
// ─────────────────────────────────────────────────────────────────────────────

public class VoxelWorldManager : MonoBehaviour, IChunkNeighbourSampler
{
    public static VoxelWorldManager Instance { get; private set; }

    // ── Inspector ─────────────────────────────────────────────────────────────
    [Header("Dimension & Profile")]
    [SerializeField] private DimensionProfile currentDimensionProfile;

    [Header("Settings")]
    [SerializeField] private VoxelWorldSettings settings;
    [SerializeField] private WorldGenerator worldGenerator;

    [Header("Scene references")]
    [Tooltip("Leave Player Transform field empty in the Inspector if you're using the bootstrapper — it'll wait for AttachPlayer() instead of streaming around nothing at Start().")]
    [SerializeField] private Transform playerTransform;
    [SerializeField] private GameObject chunkPrefab;
    [Tooltip("Optional GridSystem for procedural MultiPartEntity cell-occupancy registration (auto-resolved if left unassigned).")]
    [SerializeField] private GridSystem gridSystem;

    // ── Core State ────────────────────────────────────────────────────────────
    private readonly Dictionary<Vector2Int, VoxelChunkData> _chunkDataCache = new();
    private readonly HashSet<Vector2Int>                    _modifiedChunks = new();
    private readonly ChunkEntitySpawner                     _entitySpawner  = new();
    private Transform                                       _proceduralEntityRoot;

    // BRG Subchunk Engine (Phases 1–3 primary path)
    private VoxelSubchunkEngine          _subchunkEngine;
    private readonly HashSet<Vector2Int> _activeBrgColumns = new();
    private readonly HashSet<VoxelSubchunkEngine.LodCellKey> _desiredLodCells = new();

    // Legacy / Fallback GameObject chunks (used only when useBurstBrgPipeline == false)
    private readonly Dictionary<Vector2Int, VoxelChunk> _activeChunks = new();
    private readonly Queue<VoxelChunk>                  _pool         = new();
    private ChunkMeshScheduler                          _meshScheduler;
    private readonly List<CompletedMeshResult>          _drainMeshBuffer = new(64);
    private readonly Queue<CompletedMeshResult>         _pendingUploads  = new(64);
    private readonly List<VoxelChunk>                   _bakingChunks    = new(32);

    // Streaming sets (LOD0)
    private HashSet<Vector2Int>          _desiredActiveChunks = new();
    private HashSet<Vector2Int>          _desiredDataChunks   = new();
    private readonly HashSet<Vector2Int> _pendingActivation   = new();
    private readonly Queue<Vector2Int>   _readyToActivate     = new();
    private readonly HashSet<Vector2Int> _readyToActivateSet  = new();

    // Background data generation scheduler
    private ChunkGenerationScheduler _scheduler;
    private readonly List<(Vector2Int coord, VoxelChunkData data)> _drainDataBuffer = new(64);

    // Distance-gated Physics Bubble & Shadow Casting tracking
    private readonly HashSet<Vector2Int> _activeColliderChunks = new();
    private readonly HashSet<Vector2Int> _activeShadowChunks   = new();

    // Reusable scratch collections
    private readonly List<Vector2Int> _scratchCoords   = new(256);
    private readonly List<Vector2Int> _scratchToRemove = new(64);

    // Streaming focus tracking
    private Vector2Int _lastPlayerChunkCoord = new Vector2Int(int.MinValue, int.MinValue);
    private Vector2Int _currentFocusCoord    = Vector2Int.zero;
    private int        _lastViewDistance     = -1;
    private int        _lastLod0Radius       = -1;
    private int        _lastLod1Radius       = -1;
    private bool       _lastEnableLod        = false;
    private bool       _isBootstrapMode      = false;
    private float      _nextDynamicBubbleCheckTime;
    private float      _nextFocusSyncTime;
    private readonly Dictionary<int, Vector2Int> _lastMotorChunkCoords = new(16);

    // Seeds & init guard
    private int  _seed;
    private int  _masterSeed;
    private bool _initialized = false;

    private static readonly Vector2Int[] OrthogonalOffsets =
    {
        new(-1,  0),
        new( 1,  0),
        new( 0, -1),
        new( 0,  1)
    };

    private bool UseBrgPipeline => settings != null && settings.useBurstBrgPipeline && _subchunkEngine != null;

    // ── Public Accessors & HUD Telemetry ──────────────────────────────────────
    public DimensionProfile   CurrentDimensionProfile => currentDimensionProfile;
    public VoxelWorldSettings Settings                => settings;
    public WorldGenerator     WorldGenerator          => worldGenerator;
    public Transform          PlayerTransform         => playerTransform;
    public ChunkEntitySpawner EntitySpawner           => _entitySpawner;
    public int                Seed                    => _seed;
    public int                MasterSeed              => _masterSeed;

    public bool IsBrgActive           => UseBrgPipeline;
    public int ActiveChunkCount       => UseBrgPipeline ? _activeBrgColumns.Count : _activeChunks.Count;
    public int CachedChunkCount       => _chunkDataCache.Count;
    public int GenQueueCount          => _scheduler != null ? _scheduler.PendingCount : 0;
    public int RebuildQueueCount      => UseBrgPipeline
        ? (_subchunkEngine.PendingSubchunkMeshes + _subchunkEngine.PendingLodJobs + _readyToActivate.Count)
        : ((_meshScheduler != null ? _meshScheduler.PendingCount : 0) + _pendingUploads.Count + _readyToActivate.Count);
    public int ActiveColliderCount    => UseBrgPipeline ? _subchunkEngine.ActiveColliderSubchunks : _activeColliderChunks.Count;
    public int ActiveShadowChunkCount => _activeShadowChunks.Count;
    public int BrgSubchunkCount       => UseBrgPipeline ? _subchunkEngine.TotalBrgSubchunks : 0;
    public int VisibleLod0Subchunks   => UseBrgPipeline ? _subchunkEngine.VisibleLod0Subchunks : 0;
    public int Lod1ColumnCount        => UseBrgPipeline ? _subchunkEngine.LiveLod1Columns : 0;
    public int Lod2ColumnCount        => UseBrgPipeline ? _subchunkEngine.LiveLod2Columns : 0;

    private int ResolveDimensionSeed(DimensionProfile profile, VoxelWorldSettings dimensionSettings)
    {
        int baseSeed = dimensionSettings != null && dimensionSettings.seed != 0 ? dimensionSettings.seed : _masterSeed;
        return DimensionSeed.Derive(baseSeed, profile.dimensionId, profile.seedSalt);
    }

    // ── Unity lifecycle ───────────────────────────────────────────────────────

    private void Awake()
    {
        Instance = this;
        EnsureInitialized();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        _entitySpawner.ClearAll(gridSystem, clearSuppressions: true);
        _scheduler?.CancelAndClear();
        _meshScheduler?.CancelAndClear();
        ClearPendingUploads();
        _subchunkEngine?.Dispose();
        _subchunkEngine = null;
        VoxelAtlasArrayBuilder.DisposeAll();
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;

        if (currentDimensionProfile != null)
        {
            if (settings == null) settings = currentDimensionProfile.settings;
            if (worldGenerator == null) worldGenerator = currentDimensionProfile.generator;
        }

        ValidateReferences();
        if (settings != null && settings.blockRegistry != null)
            settings.blockRegistry.Initialize();

        _masterSeed = settings != null && settings.seed != 0 ? settings.seed : Random.Range(1, int.MaxValue);
        _seed = currentDimensionProfile != null ? ResolveDimensionSeed(currentDimensionProfile, settings) : _masterSeed;

        if (worldGenerator != null)
            worldGenerator.Prepare();

        int chunkLayer = chunkPrefab != null ? chunkPrefab.layer : 11;
        _subchunkEngine = new VoxelSubchunkEngine(transform, chunkLayer);
        if (settings != null && settings.useBurstBrgPipeline)
            _subchunkEngine.ConfigureDimension(settings, worldGenerator, _seed);

        CreateSchedulers();
        _initialized = true;
    }

    private void CreateSchedulers()
    {
        _scheduler?.CancelAndClear();
        _meshScheduler?.CancelAndClear();

        if (worldGenerator != null && settings != null)
        {
            _scheduler = new ChunkGenerationScheduler(worldGenerator, settings, _seed, settings.maxConcurrentChunkGenerations);
            if (!settings.useBurstBrgPipeline)
                _meshScheduler = new ChunkMeshScheduler(settings);
            else
                _meshScheduler = null;
        }
    }

    /// <summary>
    /// Switches the active dimension cleanly across both BRG and fallback paths.
    /// </summary>
    public void SwitchDimension(DimensionProfile newProfile, Dictionary<Vector2Int, VoxelChunkData> targetCache)
    {
        if (newProfile == null)
        {
            Debug.LogError("[VoxelWorldManager] Cannot switch to null DimensionProfile!");
            return;
        }

        // 1. Cancel background schedulers & clear renderers / procedural entities
        _entitySpawner.ClearAll(ResolveGridSystem(), clearSuppressions: true);
        _scheduler?.CancelAndClear();
        _meshScheduler?.CancelAndClear();
        ClearPendingUploads();
        _subchunkEngine?.ClearAllRenderData();

        // 2. Unload legacy active chunks into pool
        _scratchCoords.Clear();
        foreach (var coord in _activeChunks.Keys)
            _scratchCoords.Add(coord);
        for (int i = 0; i < _scratchCoords.Count; i++)
            UnloadLegacyChunk(_scratchCoords[i]);

        _activeChunks.Clear();
        _activeBrgColumns.Clear();
        _desiredActiveChunks.Clear();
        _desiredDataChunks.Clear();
        _desiredLodCells.Clear();
        _pendingActivation.Clear();
        _readyToActivate.Clear();
        _readyToActivateSet.Clear();
        _activeColliderChunks.Clear();
        _activeShadowChunks.Clear();
        _bakingChunks.Clear();
        _modifiedChunks.Clear();

        // 3. Swap profile, settings, generator
        currentDimensionProfile = newProfile;
        settings                = newProfile.settings;
        worldGenerator          = newProfile.generator;

        if (settings != null && settings.blockRegistry != null)
            settings.blockRegistry.Initialize();

        _seed = ResolveDimensionSeed(newProfile, settings);

        if (worldGenerator != null)
            worldGenerator.Prepare();

        // 4. Swap chunk data cache reference
        _chunkDataCache.Clear();
        if (targetCache != null)
        {
            foreach (var kvp in targetCache)
                _chunkDataCache[kvp.Key] = kvp.Value;
        }

        // 5. Reconfigure BRG engine & fresh schedulers
        if (settings != null && settings.useBurstBrgPipeline && _subchunkEngine != null)
            _subchunkEngine.ConfigureDimension(settings, worldGenerator, _seed);

        CreateSchedulers();

        // 6. Reset player tracking coord
        _lastPlayerChunkCoord = new Vector2Int(int.MinValue, int.MinValue);
        _lastViewDistance     = -1;
        _isBootstrapMode      = false;
    }

    public void ExportChunkDataCache(Dictionary<Vector2Int, VoxelChunkData> destination)
    {
        if (destination == null) return;
        destination.Clear();
        foreach (var kvp in _chunkDataCache)
            destination[kvp.Key] = kvp.Value;
    }

    private void Start()
    {
        if (playerTransform != null)
            UpdateStreamingFromPlayer(force: true);
    }

    private void Update()
    {
        if (playerTransform != null)
            UpdateStreamingFromPlayer(force: false);

        SyncSchedulerFocusIfDue();
        DrainGeneratedChunks();
        ProcessReadyActivations();

        if (UseBrgPipeline)
        {
            _subchunkEngine.Tick(
                _chunkDataCache,
                IsInPhysicsBubble,
                IsInShadowRange,
                ResolveActiveCamera(),
                _isBootstrapMode);
        }
        else
        {
            DrainBuiltMeshesLegacy();
            FinalizeCompletedColliderBakesLegacy();
        }

        if (VoxelGridMotor.ActiveMotors.Count > 0)
        {
            bool anyMotorCrossedChunk = CheckAnyMotorChunkChanged();
            if (anyMotorCrossedChunk || Time.unscaledTime >= _nextDynamicBubbleCheckTime)
            {
                _nextDynamicBubbleCheckTime = Time.unscaledTime + 0.25f;
                RefreshPhysicsAndShadowBubbles(immediateForMotors: anyMotorCrossedChunk);
            }
        }
    }

    private bool CheckAnyMotorChunkChanged()
    {
        if (settings == null) return false;
        bool changed = false;
        var motors = VoxelGridMotor.ActiveMotors;
        for (int i = 0; i < motors.Count; i++)
        {
            VoxelGridMotor motor = motors[i];
            if (motor == null) continue;
            int id = motor.GetInstanceID();
            Vector2Int cur = WorldToChunkCoord(motor.transform.position);
            if (!_lastMotorChunkCoords.TryGetValue(id, out Vector2Int prev) || prev != cur)
            {
                _lastMotorChunkCoords[id] = cur;
                changed = true;
            }
        }
        if (_lastMotorChunkCoords.Count > motors.Count + 16)
            _lastMotorChunkCoords.Clear();
        return changed;
    }

    public void ForceRefreshStreaming()
    {
        if (playerTransform != null)
            UpdateStreamingFromPlayer(force: true);
    }

    /// <summary>Rebuilds all currently active chunks (used by DevMenu Debug Ores / Rebuild).</summary>
    public void RebuildAllActiveChunks()
    {
        if (UseBrgPipeline)
        {
            foreach (var coord in _activeBrgColumns)
            {
                if (_chunkDataCache.TryGetValue(coord, out VoxelChunkData data))
                    _subchunkEngine.EnqueueColumn(coord, data, _chunkDataCache, IsInPhysicsBubble(coord), highPriority: false);
            }
            // Refresh LOD rings so debug mode updates distant rings too
            _subchunkEngine.UpdateDesiredLodRings(null);
            _subchunkEngine.UpdateDesiredLodRings(_desiredLodCells);
        }
        else
        {
            foreach (var coord in _activeChunks.Keys)
                EnqueueRebuild(coord);
        }
    }

    // ── Streaming & 3-Tier Quantized LOD Ring Planning ────────────────────────

    private void UpdateStreamingFromPlayer(bool force)
    {
        Vector2Int playerChunkCoord = WorldToChunkCoord(playerTransform.position);
        int currentViewDist = settings != null ? settings.viewDistanceInChunks : 8;
        int currentLod0     = settings != null ? settings.lod0RadiusInChunks : 12;
        int currentLod1     = settings != null ? settings.lod1RadiusInChunks : 24;
        bool currentUseLod  = settings != null && settings.enableLodRings;

        if (!force &&
            playerChunkCoord == _lastPlayerChunkCoord &&
            currentViewDist  == _lastViewDistance &&
            currentLod0      == _lastLod0Radius &&
            currentLod1      == _lastLod1Radius &&
            currentUseLod    == _lastEnableLod)
            return;

        _lastPlayerChunkCoord = playerChunkCoord;
        _lastViewDistance     = currentViewDist;
        _lastLod0Radius       = currentLod0;
        _lastLod1Radius       = currentLod1;
        _lastEnableLod        = currentUseLod;
        _currentFocusCoord    = playerChunkCoord;
        _isBootstrapMode      = false;

        UpdateStreamingAround(playerChunkCoord, currentViewDist, circular: true);
        RefreshPhysicsAndShadowBubbles();
        EnforceCacheBudget();
    }

    private void SyncSchedulerFocusIfDue()
    {
        if (Time.unscaledTime < _nextFocusSyncTime) return;
        _nextFocusSyncTime = Time.unscaledTime + 0.2f;

        Vector3 forward = ResolveLookForward();
        _scheduler?.UpdateFocusAndPrune(_currentFocusCoord, forward, null);
        _meshScheduler?.UpdateFocusAndPrune(_currentFocusCoord, forward, null);
    }

    private Camera ResolveActiveCamera()
    {
        if (WorldRaycaster.Instance != null && WorldRaycaster.Instance.PlayerCamera != null)
            return WorldRaycaster.Instance.PlayerCamera;
        return Camera.main;
    }

    private Vector3 ResolveLookForward()
    {
        Camera cam = ResolveActiveCamera();
        if (cam != null) return cam.transform.forward;
        return playerTransform != null ? playerTransform.forward : Vector3.forward;
    }

    private static int FloorDiv(int a, int b)
        => a >= 0 ? a / b : (a - b + 1) / b;

    private void UpdateStreamingAround(Vector2Int centerChunkCoord, int range, bool circular)
    {
        _currentFocusCoord = centerChunkCoord;

        bool canUseLodRings = circular
            && UseBrgPipeline
            && settings.enableLodRings
            && (currentDimensionProfile == null || !currentDimensionProfile.isEnclosed)
            && worldGenerator is OverworldGenerator
            && range > settings.lod0RadiusInChunks;

        var desiredActive = new HashSet<Vector2Int>();
        var desiredData   = new HashSet<Vector2Int>();
        _desiredLodCells.Clear();

        int effectiveLod0Radius = range;

        if (canUseLodRings)
        {
            // Exact crack-free, overlap-free quantized 3-tier partition:
            //   4×4 mega-cells -> either LOD2 (64m) OR 4×(2×2 super-cells)
            //   2×2 super-cells -> either LOD1 (32m) OR 4×(1×1 LOD0 chunks)
            int r0 = Mathf.Max(4, (Mathf.Min(range, settings.lod0RadiusInChunks) / 2) * 2);
            int r1 = Mathf.Max(r0, (Mathf.Min(range, settings.lod1RadiusInChunks) / 4) * 4);
            int r2 = ((range + 3) / 4) * 4;
            effectiveLod0Radius = r0 + 2;

            int q0x = FloorDiv(centerChunkCoord.x, 2) * 2;
            int q0z = FloorDiv(centerChunkCoord.y, 2) * 2;
            int q1x = FloorDiv(centerChunkCoord.x, 4) * 4;
            int q1z = FloorDiv(centerChunkCoord.y, 4) * 4;

            int centerMx = q1x / 4;
            int centerMz = q1z / 4;
            int megaSpan = r2 / 4 + 1;

            int r0Sq = r0 * r0;
            int r1Sq = r1 * r1;
            int r2Sq = r2 * r2;

            int q0CenterX = q0x + 1;
            int q0CenterZ = q0z + 1;
            int q1CenterX = q1x + 2;
            int q1CenterZ = q1z + 2;

            for (int dmx = -megaSpan; dmx <= megaSpan; dmx++)
            {
                int mx = centerMx + dmx;
                int mcx = mx * 4 + 2;
                int mdx = mcx - q1CenterX;

                for (int dmz = -megaSpan; dmz <= megaSpan; dmz++)
                {
                    int mz = centerMz + dmz;
                    int mcz = mz * 4 + 2;
                    int mdz = mcz - q1CenterZ;

                    int d2Mega = mdx * mdx + mdz * mdz;
                    if (d2Mega > r2Sq) continue;

                    if (d2Mega > r1Sq)
                    {
                        _desiredLodCells.Add(new VoxelSubchunkEngine.LodCellKey(2, mx, mz));
                    }
                    else
                    {
                        // Subdivide into 4 exact 2×2 super-cells
                        for (int ox = 0; ox < 2; ox++)
                        for (int oz = 0; oz < 2; oz++)
                        {
                            int sx = mx * 2 + ox;
                            int sz = mz * 2 + oz;
                            int scx = sx * 2 + 1;
                            int scz = sz * 2 + 1;
                            int sdx = scx - q0CenterX;
                            int sdz = scz - q0CenterZ;

                            if (sdx * sdx + sdz * sdz <= r0Sq)
                            {
                                // Subdivide into 4 exact 1×1 LOD0 chunks
                                for (int ix = 0; ix < 2; ix++)
                                for (int iz = 0; iz < 2; iz++)
                                {
                                    var c = new Vector2Int(sx * 2 + ix, sz * 2 + iz);
                                    desiredActive.Add(c);
                                }
                            }
                            else
                            {
                                _desiredLodCells.Add(new VoxelSubchunkEngine.LodCellKey(1, sx, sz));
                            }
                        }
                    }
                }
            }

            // Data ring = every LOD0 chunk + its 4 orthogonal neighbors for 100% seamless border culling
            foreach (var c in desiredActive)
            {
                desiredData.Add(c);
                desiredData.Add(new Vector2Int(c.x - 1, c.y));
                desiredData.Add(new Vector2Int(c.x + 1, c.y));
                desiredData.Add(new Vector2Int(c.x, c.y - 1));
                desiredData.Add(new Vector2Int(c.x, c.y + 1));
            }
        }
        else
        {
            int dataRange = range + 1;
            int activeRadiusSq = range * range;
            int dataRadiusSq   = dataRange * dataRange;

            for (int dx = -dataRange; dx <= dataRange; dx++)
            {
                for (int dz = -dataRange; dz <= dataRange; dz++)
                {
                    int distSq = dx * dx + dz * dz;
                    if (circular && distSq > dataRadiusSq) continue;

                    var coord = new Vector2Int(centerChunkCoord.x + dx, centerChunkCoord.y + dz);
                    desiredData.Add(coord);

                    bool inActive = circular
                        ? (distSq <= activeRadiusSq)
                        : (Mathf.Abs(dx) <= range && Mathf.Abs(dz) <= range);

                    if (inActive)
                        desiredActive.Add(coord);
                }
            }
        }

        // ── Unload LOD0 chunks outside desiredActive ──────────────────────────
        _scratchToRemove.Clear();
        if (UseBrgPipeline)
        {
            foreach (var coord in _activeBrgColumns)
            {
                if (!desiredActive.Contains(coord))
                    _scratchToRemove.Add(coord);
            }
            for (int i = 0; i < _scratchToRemove.Count; i++)
                UnloadBrgColumn(_scratchToRemove[i]);

            int sectionCount = (settings.TotalWorldHeight + VoxelChunkData.SECTION_HEIGHT - 1) / VoxelChunkData.SECTION_HEIGHT;
            _subchunkEngine.UpdateFocus(centerChunkCoord, effectiveLod0Radius, sectionCount, settings.minHeight);
            _subchunkEngine.UpdateDesiredLodRings(_desiredLodCells);
        }
        else
        {
            foreach (var coord in _activeChunks.Keys)
            {
                if (!desiredActive.Contains(coord))
                    _scratchToRemove.Add(coord);
            }
            for (int i = 0; i < _scratchToRemove.Count; i++)
                UnloadLegacyChunk(_scratchToRemove[i]);
        }

        // Prune pending activation set
        _scratchToRemove.Clear();
        foreach (var coord in _pendingActivation)
        {
            if (!desiredActive.Contains(coord))
                _scratchToRemove.Add(coord);
        }
        for (int i = 0; i < _scratchToRemove.Count; i++)
            _pendingActivation.Remove(_scratchToRemove[i]);

        _desiredActiveChunks = desiredActive;
        _desiredDataChunks   = desiredData;

        // Prune out-of-range queued work from background schedulers
        Vector3 forward = ResolveLookForward();
        _scheduler?.UpdateFocusAndPrune(centerChunkCoord, forward, _desiredDataChunks);
        _meshScheduler?.UpdateFocusAndPrune(centerChunkCoord, forward, _desiredActiveChunks);

        // ── Request missing chunk DATA, closest-first ─────────────────────────
        _scratchCoords.Clear();
        foreach (var coord in _desiredDataChunks)
        {
            if (!_chunkDataCache.ContainsKey(coord))
                _scratchCoords.Add(coord);
        }

        if (_scratchCoords.Count > 0)
        {
            SortByDistance(_scratchCoords, centerChunkCoord);
            _scheduler?.EnqueueBatch(_scratchCoords);
        }

        // ── Activate desiredActive LOD0 chunks whose neighbors are ready ──────
        _scratchCoords.Clear();
        foreach (var coord in _desiredActiveChunks)
        {
            if (IsColumnActive(coord)) continue;

            if (_chunkDataCache.ContainsKey(coord) && HasAllOrthogonalNeighborsCached(coord))
            {
                _pendingActivation.Remove(coord);
                _scratchCoords.Add(coord);
            }
            else
            {
                _pendingActivation.Add(coord);
            }
        }

        if (_scratchCoords.Count > 0)
        {
            SortByDistance(_scratchCoords, centerChunkCoord);
            for (int i = 0; i < _scratchCoords.Count; i++)
                QueueForActivation(_scratchCoords[i]);
        }
    }

    private bool IsColumnActive(Vector2Int coord)
        => UseBrgPipeline ? _activeBrgColumns.Contains(coord) : _activeChunks.ContainsKey(coord);

    private static void SortByDistance(List<Vector2Int> coords, Vector2Int center)
    {
        coords.Sort((a, b) =>
        {
            int da = (a.x - center.x) * (a.x - center.x) + (a.y - center.y) * (a.y - center.y);
            int db = (b.x - center.x) * (b.x - center.x) + (b.y - center.y) * (b.y - center.y);
            return da.CompareTo(db);
        });
    }

    private bool HasAllOrthogonalNeighborsCached(Vector2Int coord)
    {
        return _chunkDataCache.ContainsKey(new Vector2Int(coord.x - 1, coord.y))
            && _chunkDataCache.ContainsKey(new Vector2Int(coord.x + 1, coord.y))
            && _chunkDataCache.ContainsKey(new Vector2Int(coord.x, coord.y - 1))
            && _chunkDataCache.ContainsKey(new Vector2Int(coord.x, coord.y + 1));
    }

    private void QueueForActivation(Vector2Int coord)
    {
        if (IsColumnActive(coord)) return;
        if (_readyToActivateSet.Add(coord))
            _readyToActivate.Enqueue(coord);
    }

    // ── Chunk Load / Unload ───────────────────────────────────────────────────

    private void ActivateColumn(Vector2Int coord, VoxelChunkData data)
    {
        bool castShadows  = IsInShadowRange(coord);
        bool wantCollider = IsInPhysicsBubble(coord);

        if (castShadows)  _activeShadowChunks.Add(coord);
        if (wantCollider) _activeColliderChunks.Add(coord);

        if (UseBrgPipeline)
        {
            _activeBrgColumns.Add(coord);
            _subchunkEngine.EnqueueColumn(coord, data, _chunkDataCache, buildCollider: wantCollider, highPriority: _isBootstrapMode);
        }
        else
        {
            VoxelChunk chunk = GetOrCreateChunkObject();
            chunk.gameObject.SetActive(true);
            chunk.SetData(data, settings, settings.chunkMaterial);
            chunk.SetShadowCasting(castShadows);
            _activeChunks[coord] = chunk;
            DispatchMeshBuildLegacy(coord, chunk, buildCollider: wantCollider, highPriority: _isBootstrapMode);
        }

        _entitySpawner.OnChunkActivated(
            coord, data, worldGenerator, settings, _seed,
            ResolveGridSystem(), EnsureProceduralEntityRoot(),
            IsSolidBlock, SampleBlockLightAt);
    }

    private void UnloadBrgColumn(Vector2Int coord)
    {
        if (!_activeBrgColumns.Remove(coord)) return;
        _entitySpawner.OnChunkUnloaded(coord, ResolveGridSystem());
        _activeColliderChunks.Remove(coord);
        _activeShadowChunks.Remove(coord);
        _subchunkEngine.UnloadColumn(coord);
    }

    private void UnloadLegacyChunk(Vector2Int coord)
    {
        if (!_activeChunks.TryGetValue(coord, out VoxelChunk chunk)) return;

        _entitySpawner.OnChunkUnloaded(coord, ResolveGridSystem());
        _activeColliderChunks.Remove(coord);
        _activeShadowChunks.Remove(coord);
        _bakingChunks.Remove(chunk);

        chunk.Reset();
        chunk.gameObject.SetActive(false);
        _pool.Enqueue(chunk);
        _activeChunks.Remove(coord);
    }

    private GridSystem ResolveGridSystem()
    {
        if (gridSystem == null)
            gridSystem = FindFirstObjectByType<GridSystem>();
        return gridSystem;
    }

    private Transform EnsureProceduralEntityRoot()
    {
        if (_proceduralEntityRoot == null)
        {
            var rootGo = new GameObject("ProceduralEntities");
            rootGo.transform.SetParent(transform, false);
            _proceduralEntityRoot = rootGo.transform;
        }
        return _proceduralEntityRoot;
    }

    private VoxelChunkData GetOrGenerateChunkData(Vector2Int coord)
    {
        if (!_chunkDataCache.TryGetValue(coord, out VoxelChunkData data))
        {
            data = new VoxelChunkData(coord, settings.chunkWidth, settings.TotalWorldHeight);
            worldGenerator.Generate(data, settings, _seed);
            data.PrecomputeLightEmitterFlag(settings.blockRegistry);
            _chunkDataCache[coord] = data;
        }
        return data;
    }

    // ── Frame Pipelines ───────────────────────────────────────────────────────

    private void DrainGeneratedChunks()
    {
        if (_scheduler == null) return;

        _drainDataBuffer.Clear();
        _scheduler.DrainCompleted(_drainDataBuffer, 128);
        if (_drainDataBuffer.Count == 0) return;

        for (int i = 0; i < _drainDataBuffer.Count; i++)
        {
            var (coord, data) = _drainDataBuffer[i];
            if (!_chunkDataCache.ContainsKey(coord))
                _chunkDataCache[coord] = data;
        }

        for (int i = 0; i < _drainDataBuffer.Count; i++)
        {
            Vector2Int coord = _drainDataBuffer[i].coord;
            TryPromotePendingActivation(coord);
            for (int d = 0; d < 4; d++)
                TryPromotePendingActivation(coord + OrthogonalOffsets[d]);
        }
    }

    private void TryPromotePendingActivation(Vector2Int coord)
    {
        if (!_pendingActivation.Contains(coord)) return;
        if (IsColumnActive(coord))
        {
            _pendingActivation.Remove(coord);
            return;
        }

        if (_chunkDataCache.ContainsKey(coord) && HasAllOrthogonalNeighborsCached(coord))
        {
            _pendingActivation.Remove(coord);
            QueueForActivation(coord);
        }
    }

    private void ProcessReadyActivations()
    {
        if (_readyToActivate.Count == 0) return;

        int maxPerFrame = _isBootstrapMode ? 64 : (UseBrgPipeline ? 32 : 16);
        int activated = 0;

        while (_readyToActivate.Count > 0 && activated < maxPerFrame)
        {
            Vector2Int coord = _readyToActivate.Dequeue();
            _readyToActivateSet.Remove(coord);

            if (!_desiredActiveChunks.Contains(coord)) continue;
            if (IsColumnActive(coord)) continue;
            if (!_chunkDataCache.TryGetValue(coord, out VoxelChunkData data)) continue;

            ActivateColumn(coord, data);
            activated++;
        }
    }

    // ── Legacy Fallback Mesh Path (when useBurstBrgPipeline == false) ─────────

    private void DispatchMeshBuildLegacy(Vector2Int coord, VoxelChunk chunk, bool buildCollider, bool highPriority)
    {
        if (_meshScheduler == null || chunk == null || chunk.Data == null) return;

        chunk.IsMeshDirty = true;
        ChunkNeighborhood3x3 neighbors = CaptureNeighborhood3x3(coord, chunk.Data);
        var req = new MeshBuildRequest(coord, chunk.Data, in neighbors, chunk.Data.Version, buildCollider, highPriority);
        _meshScheduler.Enqueue(in req);
    }

    private ChunkNeighborhood3x3 CaptureNeighborhood3x3(Vector2Int c, VoxelChunkData center)
    {
        _chunkDataCache.TryGetValue(new Vector2Int(c.x - 1, c.y + 1), out var nw);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x,     c.y + 1), out var n);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x + 1, c.y + 1), out var ne);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x - 1, c.y),     out var w);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x + 1, c.y),     out var e);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x - 1, c.y - 1), out var sw);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x,     c.y - 1), out var s);
        _chunkDataCache.TryGetValue(new Vector2Int(c.x + 1, c.y - 1), out var se);
        return new ChunkNeighborhood3x3(nw, n, ne, w, center, e, sw, s, se);
    }

    public void EnqueueRebuild(Vector2Int coord)
    {
        if (UseBrgPipeline)
        {
            if (_activeBrgColumns.Contains(coord) && _chunkDataCache.TryGetValue(coord, out VoxelChunkData data))
                _subchunkEngine.EnqueueColumn(coord, data, _chunkDataCache, IsInPhysicsBubble(coord), highPriority: false);
            return;
        }

        if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk) && chunk.Data != null)
            DispatchMeshBuildLegacy(coord, chunk, buildCollider: IsInPhysicsBubble(coord), highPriority: false);
    }

    private void DrainBuiltMeshesLegacy()
    {
        if (_meshScheduler != null)
        {
            _drainMeshBuffer.Clear();
            _meshScheduler.DrainCompleted(_drainMeshBuffer, 64);

            for (int i = 0; i < _drainMeshBuffer.Count; i++)
            {
                CompletedMeshResult res = _drainMeshBuffer[i];
                if (res.HighPriority)
                    ApplyCompletedMeshResultLegacy(in res, immediateCollider: true);
                else
                    _pendingUploads.Enqueue(res);
            }
        }

        if (_pendingUploads.Count == 0) return;

        double budgetMs = _isBootstrapMode
            ? 8.0
            : (settings != null ? Mathf.Clamp(settings.meshUploadBudgetMs, 0.5f, 8f) : 2.0);

        Stopwatch sw = Stopwatch.StartNew();
        int uploaded = 0;

        while (_pendingUploads.Count > 0)
        {
            if (uploaded > 0 && sw.Elapsed.TotalMilliseconds >= budgetMs)
                break;

            CompletedMeshResult res = _pendingUploads.Dequeue();
            if (ApplyCompletedMeshResultLegacy(in res, immediateCollider: _isBootstrapMode))
                uploaded++;
        }
    }

    private bool ApplyCompletedMeshResultLegacy(in CompletedMeshResult res, bool immediateCollider)
    {
        bool applied = false;
        try
        {
            if (_activeChunks.TryGetValue(res.Coord, out VoxelChunk chunk) &&
                chunk.Data != null &&
                chunk.Data.Version == res.Version)
            {
                bool wantCollider = IsInPhysicsBubble(res.Coord);
                chunk.ApplyMesh(in res.MeshData, wantCollider: wantCollider, immediateCollider: immediateCollider);

                if (chunk.IsColliderBaking && !_bakingChunks.Contains(chunk))
                    _bakingChunks.Add(chunk);

                if (wantCollider)
                {
                    _activeColliderChunks.Add(res.Coord);
                    if (!res.HasColliderData && chunk.HasWaterGeometry && chunk.HasSolidGeometry)
                        DispatchMeshBuildLegacy(res.Coord, chunk, buildCollider: true, highPriority: true);
                }
                else
                {
                    _activeColliderChunks.Remove(res.Coord);
                }

                applied = true;
            }
        }
        finally
        {
            MeshBuilderBufferPool.Return(res.MeshData.Buffers);
        }

        return applied;
    }

    private void FinalizeCompletedColliderBakesLegacy()
    {
        for (int i = _bakingChunks.Count - 1; i >= 0; i--)
        {
            VoxelChunk chunk = _bakingChunks[i];
            if (chunk == null || !chunk.IsColliderBaking)
            {
                _bakingChunks.RemoveAt(i);
                continue;
            }

            if (chunk.TryFinalizeColliderBake(forceComplete: _isBootstrapMode))
                _bakingChunks.RemoveAt(i);
        }
    }

    private void ClearPendingUploads()
    {
        while (_pendingUploads.Count > 0)
        {
            var res = _pendingUploads.Dequeue();
            MeshBuilderBufferPool.Return(res.MeshData.Buffers);
        }
    }

    // ── Distance-Gated Physics Bubble & Shadow Range ──────────────────────────

    private int GetPhysicsRadius()
        => settings != null ? Mathf.Max(1, settings.physicsCollisionRadiusInChunks) : 3;

    private int GetShadowChunkRadius()
    {
        int chunkW = settings != null ? Mathf.Max(1, settings.chunkWidth) : 16;
        float shadowDist = 0f;
        var urp = (QualitySettings.renderPipeline as UniversalRenderPipelineAsset)
               ?? (GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset);
        if (urp != null)
            shadowDist = urp.shadowDistance;
        if (shadowDist <= 0.1f)
            shadowDist = QualitySettings.shadowDistance;
        if (shadowDist <= 0.1f)
            shadowDist = 110f;
        return Mathf.CeilToInt(shadowDist / chunkW) + 1;
    }

    public bool IsInPhysicsBubble(int wx, int wz)
        => settings != null && IsInPhysicsBubble(BlockToChunkCoord(wx, wz));

    public bool IsInPhysicsBubble(Vector2Int coord)
    {
        int physR = GetPhysicsRadius();
        if (playerTransform != null &&
            Mathf.Abs(coord.x - _currentFocusCoord.x) <= physR &&
            Mathf.Abs(coord.y - _currentFocusCoord.y) <= physR)
            return true;

        var motors = VoxelGridMotor.ActiveMotors;
        for (int i = 0; i < motors.Count; i++)
        {
            VoxelGridMotor motor = motors[i];
            if (motor == null) continue;
            Vector2Int mc = WorldToChunkCoord(motor.transform.position);
            if (Mathf.Abs(coord.x - mc.x) <= 1 && Mathf.Abs(coord.y - mc.y) <= 1)
                return true;
        }

        // During bootstrap or headless worlds with no player transform, honor _currentFocusCoord bubble
        if (playerTransform == null &&
            Mathf.Abs(coord.x - _currentFocusCoord.x) <= physR &&
            Mathf.Abs(coord.y - _currentFocusCoord.y) <= physR)
            return true;

        return false;
    }

    /// <summary>Returns true if the chunk containing world block (wx, wz) has generated data in cache.</summary>
    public bool IsChunkLoaded(int wx, int wz)
    {
        if (settings == null) return false;
        return _chunkDataCache.ContainsKey(BlockToChunkCoord(wx, wz));
    }

    /// <summary>
    /// Returns true if the chunk at (wx, wy, wz) has generated data AND its PhysX collider is baked and active
    /// (or has no solid geometry in that subchunk).
    /// </summary>
    public bool IsChunkPhysicsReady(int wx, int wy, int wz)
    {
        if (settings == null) return false;
        Vector2Int coord = BlockToChunkCoord(wx, wz);
        if (!_chunkDataCache.ContainsKey(coord)) return false;

        if (_testBypassColliderCheck)
            return _activeColliderChunks.Contains(coord);

        if (UseBrgPipeline)
        {
            if (!_activeBrgColumns.Contains(coord)) return false;
            return _subchunkEngine.IsSubchunkColliderReady(coord, wy, forceFinalize: false);
        }

        if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
        {
            if (!chunk.HasAppliedMesh || chunk.IsMeshDirty) return false;
            return !chunk.HasSolidGeometry || chunk.HasActiveCollider;
        }

        return false;
    }

    /// <summary>
    /// Ensures the chunk (and 3x3 robot physics bubble around (wx, wz)) has colliders enabled and
    /// immediately finalizes any in-flight PhysX collider bake at (wx, wy, wz) so robots crossing
    /// chunk borders never stall or drop through unbaked seams.
    /// </summary>
    public bool EnsurePhysicsReadyAt(int wx, int wy, int wz)
    {
        if (settings == null) return false;
        Vector2Int coord = BlockToChunkCoord(wx, wz);
        if (!_chunkDataCache.ContainsKey(coord)) return false;

        if (_testBypassColliderCheck)
        {
            if (!_activeColliderChunks.Contains(coord) && _onTestEnsureCollider != null)
            {
                _onTestEnsureCollider(coord);
                _activeColliderChunks.Add(coord);
            }
            return _activeColliderChunks.Contains(coord);
        }

        if (!_activeColliderChunks.Contains(coord))
            EnableCollidersAround(coord, 1, forceImmediate: true);

        if (UseBrgPipeline)
        {
            if (!_activeBrgColumns.Contains(coord)) return false;
            _subchunkEngine.ForceFinalizeColumnColliders(coord);
            return _subchunkEngine.IsSubchunkColliderReady(coord, wy, forceFinalize: true);
        }

        if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
        {
            if (chunk.IsColliderBaking)
                chunk.TryFinalizeColliderBake(forceComplete: true);
            return chunk.HasAppliedMesh && !chunk.IsMeshDirty && (!chunk.HasSolidGeometry || chunk.HasActiveCollider);
        }

        return false;
    }

    private bool IsInShadowRange(Vector2Int coord)
    {
        int sr = GetShadowChunkRadius();
        int dx = coord.x - _currentFocusCoord.x;
        int dz = coord.y - _currentFocusCoord.y;
        return (dx * dx + dz * dz) <= sr * sr;
    }

    private void RefreshPhysicsAndShadowBubbles(bool immediateForMotors = false)
    {
        // 1. Disable colliders leaving Physics Bubble
        _scratchToRemove.Clear();
        foreach (var coord in _activeColliderChunks)
        {
            if (!IsInPhysicsBubble(coord))
            {
                if (UseBrgPipeline)
                    _subchunkEngine.UpdateColumnCollision(coord, false, false);
                else if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
                    chunk.UpdateCollisionState(false);

                _scratchToRemove.Add(coord);
            }
        }
        for (int i = 0; i < _scratchToRemove.Count; i++)
            _activeColliderChunks.Remove(_scratchToRemove[i]);

        // 2. Enable colliders entering Player & Robot Physics Bubbles
        EnableCollidersAround(_currentFocusCoord, GetPhysicsRadius(), forceImmediate: false);
        var motors = VoxelGridMotor.ActiveMotors;
        for (int i = 0; i < motors.Count; i++)
        {
            VoxelGridMotor motor = motors[i];
            if (motor != null) EnableCollidersAround(WorldToChunkCoord(motor.transform.position), 1, forceImmediate: immediateForMotors);
        }

        // 3. Disable shadows leaving ShadowDistance
        _scratchToRemove.Clear();
        foreach (var coord in _activeShadowChunks)
        {
            if (!IsInShadowRange(coord))
            {
                if (UseBrgPipeline)
                    _subchunkEngine.UpdateColumnShadowCasting(coord, false);
                else if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
                    chunk.SetShadowCasting(false);

                _scratchToRemove.Add(coord);
            }
        }
        for (int i = 0; i < _scratchToRemove.Count; i++)
            _activeShadowChunks.Remove(_scratchToRemove[i]);

        // 4. Enable shadows entering ShadowDistance
        int sr = GetShadowChunkRadius();
        int srSq = sr * sr;
        for (int dx = -sr; dx <= sr; dx++)
        for (int dz = -sr; dz <= sr; dz++)
        {
            if (dx * dx + dz * dz > srSq) continue;
            var coord = new Vector2Int(_currentFocusCoord.x + dx, _currentFocusCoord.y + dz);
            if (_activeShadowChunks.Contains(coord)) continue;

            if (UseBrgPipeline)
            {
                if (_activeBrgColumns.Contains(coord))
                {
                    _subchunkEngine.UpdateColumnShadowCasting(coord, true);
                    _activeShadowChunks.Add(coord);
                }
            }
            else if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
            {
                chunk.SetShadowCasting(true);
                _activeShadowChunks.Add(coord);
            }
        }
    }

    private void EnableCollidersAround(Vector2Int center, int radius, bool forceImmediate = false)
    {
        bool immediate = forceImmediate || _isBootstrapMode;
        for (int dx = -radius; dx <= radius; dx++)
        for (int dz = -radius; dz <= radius; dz++)
        {
            var coord = new Vector2Int(center.x + dx, center.y + dz);
            if (_activeColliderChunks.Contains(coord)) continue;

            if (UseBrgPipeline)
            {
                if (!_activeBrgColumns.Contains(coord)) continue;
                _subchunkEngine.UpdateColumnCollision(coord, true, immediate: immediate);
                _activeColliderChunks.Add(coord);
            }
            else
            {
                if (!_activeChunks.TryGetValue(coord, out VoxelChunk chunk) || !chunk.HasAppliedMesh)
                    continue;

                bool needsRebuild = chunk.UpdateCollisionState(true, immediateCollider: immediate);
                if (needsRebuild)
                    DispatchMeshBuildLegacy(coord, chunk, buildCollider: true, highPriority: true);
                else if (chunk.IsColliderBaking && !_bakingChunks.Contains(chunk))
                    _bakingChunks.Add(chunk);

                _activeColliderChunks.Add(coord);
            }
        }
    }

    // ── Bounded LRU Eviction for Unmodified Chunks ────────────────────────────

    private void EnforceCacheBudget()
    {
        int maxCached = Mathf.Max(_desiredDataChunks.Count + 512, 1024);
        if (_chunkDataCache.Count <= maxCached) return;

        int targetEvictions = _chunkDataCache.Count - maxCached;
        _scratchToRemove.Clear();

        foreach (var coord in _chunkDataCache.Keys)
        {
            if (_desiredDataChunks.Contains(coord)) continue;
            if (IsColumnActive(coord)) continue;
            if (_modifiedChunks.Contains(coord)) continue;
            _scratchToRemove.Add(coord);
        }

        if (_scratchToRemove.Count == 0) return;

        Vector2Int center = _currentFocusCoord;
        _scratchToRemove.Sort((a, b) =>
        {
            int da = (a.x - center.x) * (a.x - center.x) + (a.y - center.y) * (a.y - center.y);
            int db = (b.x - center.x) * (b.x - center.x) + (b.y - center.y) * (b.y - center.y);
            return db.CompareTo(da);
        });

        int count = Mathf.Min(targetEvictions, _scratchToRemove.Count);
        for (int i = 0; i < count; i++)
            _chunkDataCache.Remove(_scratchToRemove[i]);
    }

    // ── IChunkNeighbourSampler ────────────────────────────────────────────────

    public byte GetBlockAt(int wx, int wy, int wz)
    {
        Vector2Int coord = BlockToChunkCoord(wx, wz);

        if (_chunkDataCache.TryGetValue(coord, out VoxelChunkData data))
        {
            int ly = settings.WorldYToLocal(wy);
            int lx = wx - data.WorldOriginX;
            int lz = wz - data.WorldOriginZ;
            return data.GetBlock(lx, ly, lz);
        }

        return 0;
    }

    public bool IsSolidBlock(int wx, int wy, int wz)
        => settings.blockRegistry.IsSolid(GetBlockAt(wx, wy, wz));

    /// <summary>Returns the 4-way cardinal Y-rotation (0..3) of the block at world (wx, wy, wz), or 0.</summary>
    public byte GetBlockRotationAt(int wx, int wy, int wz)
    {
        if (settings == null) return 0;
        Vector2Int coord = BlockToChunkCoord(wx, wz);
        if (_chunkDataCache.TryGetValue(coord, out VoxelChunkData data))
        {
            int lx = wx - data.WorldOriginX;
            int ly = settings.WorldYToLocal(wy);
            int lz = wz - data.WorldOriginZ;
            return data.GetBlockRotation(lx, ly, lz);
        }
        return 0;
    }

    // Reusable scratch buffers for zero-GC bounded reverse-BFS block-light sampling
    private const int LIGHT_SAMPLE_RADIUS = 14;
    private const int LIGHT_SAMPLE_DIM    = LIGHT_SAMPLE_RADIUS * 2 + 1; // 29
    private static readonly int[] LightSampleDx = { 1, -1, 0,  0, 0,  0 };
    private static readonly int[] LightSampleDy = { 0,  0, 1, -1, 0,  0 };
    private static readonly int[] LightSampleDz = { 0,  0, 0,  0, 1, -1 };
    private byte[] _lightSampleDist;
    private readonly Queue<int> _lightSampleQueue = new Queue<int>(256);

    /// <summary>
    /// Samples RGB voxel block-light [0..1] at a world position using a wall-aware,
    /// early-terminating reverse BFS (exact parity with VoxelSubchunkEngine lighting,
    /// zero permanent light-grid RAM, ~0.005 ms in Backrooms).
    /// </summary>
    public Color SampleBlockLightAt(Vector3 worldPos)
        => SampleBlockLightAt(Mathf.FloorToInt(worldPos.x), Mathf.FloorToInt(worldPos.y), Mathf.FloorToInt(worldPos.z));

    public Color SampleBlockLightAt(int wx, int wy, int wz)
    {
        if (settings == null || settings.blockRegistry == null || !settings.blockRegistry.HasEmissiveBlocks)
            return Color.black;

        var registry = settings.blockRegistry;
        BlockRenderMeta[] metaTbl = registry.FastMetaTable;

        // Fast check: if none of the 3x3 nearby chunks have any light emitters, return black immediately
        Vector2Int centerChunk = BlockToChunkCoord(wx, wz);
        bool anyEmittersNearby = false;
        for (int dx = -1; dx <= 1 && !anyEmittersNearby; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            if (_chunkDataCache.TryGetValue(new Vector2Int(centerChunk.x + dx, centerChunk.y + dz), out VoxelChunkData ch) &&
                ch != null && ch.HasLightEmitters(registry))
            {
                anyEmittersNearby = true;
                break;
            }
        }
        if (!anyEmittersNearby) return Color.black;

        return SampleBlockLightInternal(wx, wy, wz, registry, _lightSampleDist, _lightSampleQueue, out _lightSampleDist);
    }

    /// <summary>
    /// Stateless overload for sampling voxel RGB block-light [0..1] directly against any chunk data map
    /// (e.g., unit tests, editor tools, or pre-spawn probes without requiring an active scene manager).
    /// </summary>
    public static Color SampleBlockLightFromChunks(
        int wx, int wy, int wz,
        VoxelWorldSettings worldSettings,
        IReadOnlyDictionary<Vector2Int, VoxelChunkData> chunks)
    {
        if (worldSettings == null || worldSettings.blockRegistry == null || chunks == null || !worldSettings.blockRegistry.HasEmissiveBlocks)
            return Color.black;

        var registry = worldSettings.blockRegistry;
        byte SampleBlock(int bx, int by, int bz)
        {
            int cw = worldSettings.chunkWidth;
            int cx = Mathf.FloorToInt((float)bx / cw);
            int cz = Mathf.FloorToInt((float)bz / cw);
            if (!chunks.TryGetValue(new Vector2Int(cx, cz), out VoxelChunkData d) || d == null) return 0;
            int lx = bx - d.WorldOriginX;
            int ly = worldSettings.WorldYToLocal(by);
            int lz = bz - d.WorldOriginZ;
            return d.GetBlock(lx, ly, lz);
        }

        byte[] distBuf = new byte[LIGHT_SAMPLE_DIM * LIGHT_SAMPLE_DIM * LIGHT_SAMPLE_DIM];
        var queue = new Queue<int>(256);
        return SampleBlockLightCore(wx, wy, wz, registry, distBuf, queue, SampleBlock);
    }

    private Color SampleBlockLightInternal(
        int wx, int wy, int wz, VoxelBlockRegistry registry,
        byte[] distBuf, Queue<int> queue, out byte[] outDistBuf)
    {
        int vol = LIGHT_SAMPLE_DIM * LIGHT_SAMPLE_DIM * LIGHT_SAMPLE_DIM;
        if (distBuf == null || distBuf.Length < vol)
            distBuf = new byte[vol];
        else
            System.Array.Clear(distBuf, 0, vol);
        outDistBuf = distBuf;
        queue.Clear();

        return SampleBlockLightCore(wx, wy, wz, registry, distBuf, queue, GetBlockAt);
    }

    private static Color SampleBlockLightCore(
        int wx, int wy, int wz,
        VoxelBlockRegistry registry,
        byte[] distBuf,
        Queue<int> queue,
        System.Func<int, int, int, byte> sampleBlock)
    {
        BlockRenderMeta[] metaTbl = registry.FastMetaTable;

        const int R = LIGHT_SAMPLE_RADIUS;
        const int D = LIGHT_SAMPLE_DIM;
        const int StrideX = D * D;
        const int StrideZ = D;

        int bestR = 0, bestG = 0, bestB = 0;

        byte originId = sampleBlock(wx, wy, wz);
        if (originId != 0)
        {
            ref readonly BlockRenderMeta om = ref metaTbl[originId];
            if (om.Exists && om.LightEmission > 0)
            {
                bestR = om.LightR;
                bestG = om.LightG;
                bestB = om.LightB;
                if (bestR >= 15 && bestG >= 15 && bestB >= 15)
                    return new Color(1f, 1f, 1f, 1f);
            }
        }

        int centerIdx = (R * StrideX) + (R * StrideZ) + R;
        distBuf[centerIdx] = 1; // stored as dist + 1 (0 = unvisited)
        queue.Enqueue(centerIdx);

        int[] ndx = LightSampleDx;
        int[] ndy = LightSampleDy;
        int[] ndz = LightSampleDz;

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int dist = distBuf[idx] - 1;
            int nextDist = dist + 1;

            int maxPossible = 15 - nextDist;
            if (maxPossible <= 0 || (maxPossible <= bestR && maxPossible <= bestG && maxPossible <= bestB))
                break;

            int ox = idx / StrideX;
            int rem = idx - ox * StrideX;
            int oz = rem / StrideZ;
            int oy = rem - oz * StrideZ;

            int curWx = wx + (ox - R);
            int curWy = wy + (oy - R);
            int curWz = wz + (oz - R);

            for (int dir = 0; dir < 6; dir++)
            {
                int nx = ox + ndx[dir];
                int ny = oy + ndy[dir];
                int nz = oz + ndz[dir];
                if ((uint)nx >= (uint)D || (uint)ny >= (uint)D || (uint)nz >= (uint)D)
                    continue;

                int nIdx = (nx * StrideX) + (nz * StrideZ) + ny;
                if (distBuf[nIdx] != 0) continue;
                distBuf[nIdx] = (byte)(nextDist + 1);

                byte nbId = sampleBlock(curWx + ndx[dir], curWy + ndy[dir], curWz + ndz[dir]);
                if (nbId != 0)
                {
                    ref readonly BlockRenderMeta m = ref metaTbl[nbId];
                    if (m.Exists)
                    {
                        if (m.LightEmission > 0)
                        {
                            int cr = m.LightR - nextDist;
                            int cg = m.LightG - nextDist;
                            int cb = m.LightB - nextDist;
                            if (cr > bestR) bestR = cr;
                            if (cg > bestG) bestG = cg;
                            if (cb > bestB) bestB = cb;
                        }
                        if (m.IsFullOpaqueCube)
                            continue;
                    }
                }

                if (nextDist < R)
                    queue.Enqueue(nIdx);
            }
        }

        const float inv15 = 1f / 15f;
        return new Color(bestR * inv15, bestG * inv15, bestB * inv15, 1f);
    }

    /// <summary>Refreshes baked BurstBlockMeta and custom micro-voxel templates at runtime (e.g., after live editor re-export).</summary>
    public void RefreshCustomBlockCache()
    {
        if (settings != null && settings.blockRegistry != null)
            settings.blockRegistry.Initialize();
        if (UseBrgPipeline)
            _subchunkEngine.RefreshBlockRegistryMetadata();
    }

    // ── Public Block Editing API (16× Faster Single-Subchunk Remesh in BRG!) ─

    public bool TrySetBlock(int wx, int wy, int wz, byte id)
        => TrySetBlock(wx, wy, wz, id, 0);

    public bool TrySetBlock(int wx, int wy, int wz, byte id, byte rotationY)
    {
        Vector2Int coord = BlockToChunkCoord(wx, wz);
        if (!_testBypassColliderCheck && !IsColumnActive(coord)) return false;
        if (!_chunkDataCache.TryGetValue(coord, out VoxelChunkData data)) return false;

        int lx = wx - data.WorldOriginX;
        int ly = settings.WorldYToLocal(wy);
        int lz = wz - data.WorldOriginZ;
        if (!data.IsInBounds(lx, ly, lz)) return false;

        byte prevId = data.GetBlock(lx, ly, lz);
        bool hadEmittersBefore = settings.blockRegistry != null && settings.blockRegistry.HasEmissiveBlocks && data.HasLightEmitters(settings.blockRegistry);

        data.SetBlock(lx, ly, lz, id, rotationY);
        _modifiedChunks.Add(coord);

        int wMax = settings.chunkWidth - 1;

        if (UseBrgPipeline)
        {
            int sy = ly >> 4;
            int secCount = data.SectionCount;

            void EnqueueSubIfActive(int cx, int secY, int cz)
            {
                if ((uint)secY >= (uint)secCount) return;
                var c = new Vector2Int(cx, cz);
                if (!_activeBrgColumns.Contains(c)) return;
                _subchunkEngine.EnqueueSubchunk(
                    new VoxelSubchunkEngine.SubchunkKey(cx, secY, cz),
                    buildCollider: IsInPhysicsBubble(c),
                    highPriority: true);
            }

            // Check if this edit changes light emission or solid occlusion inside a lit neighborhood
            int lightRadius = 0;
            if (settings.blockRegistry != null && settings.blockRegistry.HasEmissiveBlocks)
            {
                byte[] emitTbl = settings.blockRegistry.LightEmissionTable;
                lightRadius = Mathf.Max(emitTbl[prevId], emitTbl[id]);
                if (lightRadius == 0 && settings.blockRegistry.FullOpaqueCubeTable[prevId] != settings.blockRegistry.FullOpaqueCubeTable[id])
                {
                    bool anyLit = hadEmittersBefore;
                    if (!anyLit)
                    {
                        for (int ox = -1; ox <= 1 && !anyLit; ox++)
                        for (int oz = -1; oz <= 1; oz++)
                        {
                            if (_chunkDataCache.TryGetValue(new Vector2Int(coord.x + ox, coord.y + oz), out var nch) &&
                                nch != null && nch.HasLightEmitters(settings.blockRegistry))
                            {
                                anyLit = true;
                                break;
                            }
                        }
                    }
                    if (anyLit) lightRadius = 12;
                }
            }

            if (lightRadius > 0)
            {
                int minCx = BlockToChunkCoord(wx - lightRadius, wz).x;
                int maxCx = BlockToChunkCoord(wx + lightRadius, wz).x;
                int minCz = BlockToChunkCoord(wx, wz - lightRadius).y;
                int maxCz = BlockToChunkCoord(wx, wz + lightRadius).y;
                int minSy = Mathf.Max(0, (ly - lightRadius) >> 4);
                int maxSy = Mathf.Min(secCount - 1, (ly + lightRadius) >> 4);

                for (int rcx = minCx; rcx <= maxCx; rcx++)
                for (int rcz = minCz; rcz <= maxCz; rcz++)
                for (int rsy = minSy; rsy <= maxSy; rsy++)
                    EnqueueSubIfActive(rcx, rsy, rcz);
                return true;
            }

            // Remesh ONLY the affected 16³ subchunk (and directly touching seam subchunks!)
            EnqueueSubIfActive(coord.x, sy, coord.y);
            int localInSecY = ly & 15;
            if (localInSecY == 0)  EnqueueSubIfActive(coord.x, sy - 1, coord.y);
            if (localInSecY == 15) EnqueueSubIfActive(coord.x, sy + 1, coord.y);

            if (lx == 0)    EnqueueSubIfActive(coord.x - 1, sy, coord.y);
            if (lx == wMax) EnqueueSubIfActive(coord.x + 1, sy, coord.y);
            if (lz == 0)    EnqueueSubIfActive(coord.x, sy, coord.y - 1);
            if (lz == wMax) EnqueueSubIfActive(coord.x, sy, coord.y + 1);

            if (lx == 0    && lz == 0)    EnqueueSubIfActive(coord.x - 1, sy, coord.y - 1);
            if (lx == 0    && lz == wMax) EnqueueSubIfActive(coord.x - 1, sy, coord.y + 1);
            if (lx == wMax && lz == 0)    EnqueueSubIfActive(coord.x + 1, sy, coord.y - 1);
            if (lx == wMax && lz == wMax) EnqueueSubIfActive(coord.x + 1, sy, coord.y + 1);
            return true;
        }

        // Legacy column rebuild path
        if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk))
        {
            chunk.IsMeshDirty = true;
            DispatchMeshBuildLegacy(coord, chunk, IsInPhysicsBubble(coord), highPriority: true);

            void RebuildNeighbor(Vector2Int nc)
            {
                if (_activeChunks.TryGetValue(nc, out VoxelChunk nChunk) && nChunk.Data != null)
                    DispatchMeshBuildLegacy(nc, nChunk, IsInPhysicsBubble(nc), highPriority: true);
            }

            if (lx == 0)    RebuildNeighbor(coord + new Vector2Int(-1, 0));
            if (lx == wMax) RebuildNeighbor(coord + new Vector2Int( 1, 0));
            if (lz == 0)    RebuildNeighbor(coord + new Vector2Int( 0,-1));
            if (lz == wMax) RebuildNeighbor(coord + new Vector2Int( 0, 1));
            if (lx == 0    && lz == 0)    RebuildNeighbor(coord + new Vector2Int(-1, -1));
            if (lx == 0    && lz == wMax) RebuildNeighbor(coord + new Vector2Int(-1,  1));
            if (lx == wMax && lz == 0)    RebuildNeighbor(coord + new Vector2Int( 1, -1));
            if (lx == wMax && lz == wMax) RebuildNeighbor(coord + new Vector2Int( 1,  1));
        }

        return true;
    }

    public int GetTopSolidY(int wx, int wz)
    {
        Vector2Int coord = BlockToChunkCoord(wx, wz);
        if (!_chunkDataCache.TryGetValue(coord, out VoxelChunkData data)) return settings.minHeight - 1;

        int lx = wx - data.WorldOriginX;
        int lz = wz - data.WorldOriginZ;
        bool[] solidTbl = settings.blockRegistry.SolidTable;

        for (int ly = data.Height - 1; ly >= 0; ly--)
        {
            byte id = data.GetBlock(lx, ly, lz);
            if (solidTbl[id])
                return settings.LocalYToWorld(ly);
        }
        return settings.minHeight - 1;
    }

    public Vector3 GetSpawnPosition(int wx, int wz)
    {
        EnsureInitialized();

        Vector2Int coord = BlockToChunkCoord(wx, wz);
        VoxelChunkData data = GetOrGenerateChunkData(coord);

        int lx = wx - data.WorldOriginX;
        int lz = wz - data.WorldOriginZ;

        if (currentDimensionProfile != null && currentDimensionProfile.isEnclosed &&
            TryFindEnclosedSpawn(wx, wz, currentDimensionProfile.minSpawnClearance, out Vector3 enclosedPos))
        {
            return enclosedPos;
        }

        bool[] solidTbl = settings.blockRegistry.SolidTable;
        for (int ly = data.Height - 1; ly >= 0; ly--)
        {
            byte id = data.GetBlock(lx, ly, lz);
            if (solidTbl[id])
            {
                int surfaceY = settings.LocalYToWorld(ly);
                return new Vector3(wx + 0.5f, surfaceY + 1f, wz + 0.5f);
            }
        }

        return new Vector3(wx + 0.5f, settings.minHeight + 1f, wz + 0.5f);
    }

    public bool TryGetArrivalPoint(out DimensionArrivalPoint point)
    {
        EnsureInitialized();
        point = default;
        return worldGenerator != null && settings != null &&
               worldGenerator.TryGetArrivalPoint(settings, _seed, out point);
    }

    private bool TryFindEnclosedSpawn(int wx, int wz, int minClearance, out Vector3 position)
    {
        const int maxRing = 16;

        for (int r = 0; r <= maxRing; r++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != r) continue;
                    if (TryFindEnclosedFloor(wx + dx, wz + dz, minClearance, out position)) return true;
                }
            }
        }

        position = default;
        return false;
    }

    private bool TryFindEnclosedFloor(int wx, int wz, int minClearance, out Vector3 position)
    {
        VoxelChunkData data = GetOrGenerateChunkData(BlockToChunkCoord(wx, wz));
        int lx = wx - data.WorldOriginX;
        int lz = wz - data.WorldOriginZ;
        bool[] solidTbl = settings.blockRegistry.SolidTable;

        int bestFloor = -1;
        int bestClearance = 0;

        for (int ly = 0; ly < data.Height - 1; ly++)
        {
            if (!solidTbl[data.GetBlock(lx, ly, lz)]) continue;

            int clearance = 0;
            while (ly + 1 + clearance < data.Height && data.GetBlock(lx, ly + 1 + clearance, lz) == 0)
                clearance++;

            if (clearance > bestClearance)
            {
                bestClearance = clearance;
                bestFloor = ly;
            }
        }

        if (bestFloor >= 0 && bestClearance >= minClearance)
        {
            position = new Vector3(wx + 0.5f, settings.LocalYToWorld(bestFloor) + 1f, wz + 0.5f);
            return true;
        }

        position = default;
        return false;
    }

    // ── Pre-spawn Bootstrapping ───────────────────────────────────────────────

    public void BeginAreaLoad(int wx, int wz, int radiusInChunks)
    {
        EnsureInitialized();
        _isBootstrapMode = true;
        UpdateStreamingAround(BlockToChunkCoord(wx, wz), radiusInChunks, circular: false);
        RefreshPhysicsAndShadowBubbles();
    }

    public bool IsAreaReady(int wx, int wz, int radiusInChunks, out float progress)
    {
        Vector2Int center = BlockToChunkCoord(wx, wz);
        int total = 0, ready = 0;

        for (int cx = -radiusInChunks; cx <= radiusInChunks; cx++)
        for (int cz = -radiusInChunks; cz <= radiusInChunks; cz++)
        {
            total++;
            Vector2Int coord = center + new Vector2Int(cx, cz);

            if (UseBrgPipeline)
            {
                if (_activeBrgColumns.Contains(coord) &&
                    _chunkDataCache.TryGetValue(coord, out VoxelChunkData data) &&
                    _subchunkEngine.IsColumnReady(coord, data, requireCollider: true))
                {
                    ready++;
                }
            }
            else
            {
                if (_activeChunks.TryGetValue(coord, out VoxelChunk chunk) &&
                    chunk.HasAppliedMesh &&
                    !chunk.IsMeshDirty)
                {
                    if (chunk.IsColliderBaking)
                        chunk.TryFinalizeColliderBake(forceComplete: true);

                    if (!chunk.HasSolidGeometry || chunk.HasActiveCollider)
                        ready++;
                }
            }
        }

        progress = total == 0 ? 1f : ready / (float)total;
        return ready == total;
    }

    public void AttachPlayer(Transform player)
    {
        playerTransform       = player;
        _isBootstrapMode      = false;
        _lastPlayerChunkCoord = new Vector2Int(int.MinValue, int.MinValue);
        UpdateStreamingFromPlayer(force: true);
    }

    // ── Coordinate Helpers ────────────────────────────────────────────────────

    private Vector2Int WorldToChunkCoord(Vector3 worldPos)
    {
        int cx = Mathf.FloorToInt(worldPos.x / settings.chunkWidth);
        int cz = Mathf.FloorToInt(worldPos.z / settings.chunkWidth);
        return new Vector2Int(cx, cz);
    }

    private Vector2Int BlockToChunkCoord(int wx, int wz)
    {
        int w = settings.chunkWidth;
        int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
        int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
        return new Vector2Int(cx, cz);
    }

    // ── Pool Helpers ──────────────────────────────────────────────────────────

    private VoxelChunk GetOrCreateChunkObject()
    {
        if (_pool.Count > 0)
            return _pool.Dequeue();

        GameObject go = Instantiate(chunkPrefab, transform);
        return go.GetComponent<VoxelChunk>();
    }

    // ── Headless / Verification Harness Helpers ───────────────────────────────
    private bool _testBypassColliderCheck;
    private System.Action<Vector2Int> _onTestEnsureCollider;

    /// <summary>
    /// Lightweight deterministic initialization for Edit-Mode / headless verification suites.
    /// Avoids spawning background worker threads or GPU BRG buffers while exposing the exact
    /// same GetBlockAt / IsSolidBlock / IsChunkLoaded / IsInPhysicsBubble / EnsurePhysicsReadyAt APIs.
    /// </summary>
    public void InitializeHeadlessTestHarness(
        VoxelWorldSettings testSettings,
        WorldGenerator testGenerator = null,
        int testSeed = 12345,
        System.Action<Vector2Int> onEnsureCollider = null)
    {
        Instance = this;
        settings = testSettings;
        worldGenerator = testGenerator;
        _seed = testSeed;
        _masterSeed = testSeed;
        _initialized = true;
        _testBypassColliderCheck = true;
        _onTestEnsureCollider = onEnsureCollider;

        _chunkDataCache.Clear();
        _activeColliderChunks.Clear();
        _modifiedChunks.Clear();

        if (settings != null && settings.blockRegistry != null)
            settings.blockRegistry.Initialize();
        if (worldGenerator != null)
            worldGenerator.Prepare();
    }

    public void InjectTestChunk(VoxelChunkData data, bool colliderReady = true)
    {
        if (data == null) return;
        _chunkDataCache[data.ChunkCoord] = data;
        if (colliderReady) _activeColliderChunks.Add(data.ChunkCoord);
        else _activeColliderChunks.Remove(data.ChunkCoord);
    }

    public void SetTestChunkColliderReady(Vector2Int coord, bool ready)
    {
        if (ready) _activeColliderChunks.Add(coord);
        else _activeColliderChunks.Remove(coord);
    }

    public bool TryGetCachedChunk(Vector2Int coord, out VoxelChunkData data)
        => _chunkDataCache.TryGetValue(coord, out data);

    // ── Validation ────────────────────────────────────────────────────────────

    private void ValidateReferences()
    {
        if (settings == null)
            Debug.LogError("[VoxelWorldManager] Missing VoxelWorldSettings!", this);
        if (worldGenerator == null)
            Debug.LogError("[VoxelWorldManager] Missing WorldGenerator! Assign an OverworldGenerator asset (or other WorldGenerator) in the Inspector.", this);
        if (chunkPrefab == null)
            Debug.LogError("[VoxelWorldManager] Missing chunk prefab!", this);
        if (settings != null && settings.chunkMaterial == null)
            Debug.LogWarning("[VoxelWorldManager] No chunk material assigned — chunks will be pink.", this);
    }
}
