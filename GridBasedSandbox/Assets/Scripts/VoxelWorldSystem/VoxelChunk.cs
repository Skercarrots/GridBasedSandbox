using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelChunk  — MonoBehaviour that represents one loaded chunk in the scene.
//
//  PHASE 0 OPTIMIZATIONS
//  • Zero-GC cached Material[] arrays instead of per-apply allocations.
//  • Distance-gated shadow casting (off beyond ShadowDistance).
//  • Distance-gated MeshCollider with off-thread Physics.BakeMesh() IJob so
//    PhysX never stalls the main thread and distant chunks carry zero collision.
//  • Disables unused URP per-object motion vectors, light probes, and
//    reflection probes on static voxel terrain chunks.
// ─────────────────────────────────────────────────────────────────────────────

[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
[RequireComponent(typeof(MeshCollider))]
public class VoxelChunk : MonoBehaviour
{
    // ── Async PhysX Bake Job ──────────────────────────────────────────────────
    private struct BakeMeshColliderJob : IJob
    {
        public EntityId                   MeshId;
        public MeshColliderCookingOptions CookingOptions;

        public void Execute()
        {
            Physics.BakeMesh(MeshId, false, CookingOptions);
        }
    }

    private const MeshColliderCookingOptions FastVoxelCookingOptions =
        MeshColliderCookingOptions.CookForFasterSimulation |
        MeshColliderCookingOptions.UseFastMidphase;

    // ── Components ────────────────────────────────────────────────────────────
    private MeshFilter         _filter;
    private MeshRenderer       _renderer;
    private MeshCollider       _collider;
    private Mesh               _renderMesh;
    private Mesh               _colliderMesh;
    private VoxelWorldSettings _settings;

    // Cached material arrays — zero GC allocation on ApplyMesh
    private readonly Material[] _singleMat = new Material[1];
    private readonly Material[] _dualMats  = new Material[2];

    // Async bake state
    private JobHandle _bakeHandle;
    private bool      _isBakeInFlight;
    private Mesh      _pendingBakeMesh;

    // Mesh & state flags
    private bool _hasSolid;
    private bool _hasWater;
    private bool _hasSeparateColliderMesh;
    private bool _hasActiveCollider;
    private bool _castShadows = true;

    // ── Data ──────────────────────────────────────────────────────────────────
    public VoxelChunkData Data { get; private set; }

    // ── State ─────────────────────────────────────────────────────────────────
    public bool IsMeshDirty        { get; set; } = false;
    public bool HasAppliedMesh     { get; private set; } = false;
    public bool HasActiveCollider  => _hasActiveCollider;
    public bool IsColliderBaking   => _isBakeInFlight;
    public bool HasSolidGeometry   => _hasSolid;
    public bool HasWaterGeometry   => _hasWater;
    public bool IsCastingShadows   => _castShadows;

    // ── Unity setup ───────────────────────────────────────────────────────────
    private void Awake()
    {
        _filter   = GetComponent<MeshFilter>();
        _renderer = GetComponent<MeshRenderer>();
        _collider = GetComponent<MeshCollider>();

        _renderMesh = new Mesh { name = "ChunkMesh" };
        _renderMesh.MarkDynamic();
        _filter.sharedMesh = _renderMesh;

        // Static voxel terrain does not need motion vectors or dynamic probe blending
        _renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        _renderer.lightProbeUsage            = LightProbeUsage.Off;
        _renderer.reflectionProbeUsage       = ReflectionProbeUsage.Off;
        _renderer.shadowCastingMode          = ShadowCastingMode.Off;
        _castShadows = false;

        // Match cookingOptions to BakeMeshColliderJob so PhysX gets a 100% cache hit
        _collider.cookingOptions = FastVoxelCookingOptions;
        _collider.sharedMesh     = null;
        _collider.enabled        = false;
    }

    private void OnDestroy()
    {
        CancelPendingBake();
        if (_renderMesh != null)   Destroy(_renderMesh);
        if (_colliderMesh != null) Destroy(_colliderMesh);
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Attaches chunk data and positions the GameObject in the world.</summary>
    public void SetData(VoxelChunkData data, VoxelWorldSettings settings, Material material)
    {
        CancelPendingBake();

        Data       = data;
        _settings  = settings;
        IsMeshDirty = true;
        HasAppliedMesh = false;
        _hasSolid = false;
        _hasWater = false;
        _hasSeparateColliderMesh = false;
        _hasActiveCollider = false;

        _singleMat[0] = material;
        _renderer.sharedMaterials = _singleMat;
        _collider.sharedMesh = null;
        _collider.enabled    = false;

        transform.position = new Vector3(
            data.WorldOriginX,
            settings.minHeight,
            data.WorldOriginZ);

        #if UNITY_EDITOR
        gameObject.name = $"Chunk_{data.ChunkCoord.x}_{data.ChunkCoord.y}";
        #endif
    }

    /// <summary>Enables or disables shadow casting based on distance from player.</summary>
    public void SetShadowCasting(bool enabled)
    {
        if (_castShadows == enabled) return;
        _castShadows = enabled;
        _renderer.shadowCastingMode = enabled ? ShadowCastingMode.On : ShadowCastingMode.Off;
    }

    /// <summary>Pushes new mesh data onto the chunk mesh and optionally schedules async collider bake.</summary>
    public void ApplyMesh(in MeshData meshData, bool wantCollider = true, bool immediateCollider = false)
    {
        // Must complete any in-flight PhysX bake before modifying _renderMesh / _colliderMesh!
        CancelPendingBake();

        meshData.ApplyToMesh(_renderMesh);

        _hasSolid = meshData.HasSolid;
        _hasWater = meshData.HasWater;
        HasAppliedMesh = true;

        Material chunkMat = _settings != null && _settings.chunkMaterial != null ? _settings.chunkMaterial : _singleMat[0];
        Material waterMat = _settings != null ? _settings.waterMaterial : null;

        if (_hasWater && waterMat != null)
        {
            _dualMats[0] = chunkMat;
            _dualMats[1] = waterMat;
            _renderer.sharedMaterials = _dualMats;
        }
        else
        {
            _singleMat[0] = chunkMat;
            _renderer.sharedMaterials = _singleMat;
        }

        // Update separate collider mesh if solid-only data was generated
        if (meshData.HasSeparateCollider)
        {
            if (_colliderMesh == null)
            {
                _colliderMesh = new Mesh { name = "ChunkColliderMesh" };
                _colliderMesh.MarkDynamic();
            }
            meshData.ApplyToColliderMesh(_colliderMesh);
            _hasSeparateColliderMesh = true;
        }
        else
        {
            _hasSeparateColliderMesh = false;
            if (_colliderMesh != null) _colliderMesh.Clear();
        }

        if (wantCollider && _hasSolid)
        {
            Mesh colTarget = _hasSeparateColliderMesh ? _colliderMesh : (!_hasWater ? _renderMesh : null);
            if (colTarget != null && colTarget.vertexCount > 0)
            {
                ScheduleColliderBake(colTarget, immediateCollider);
            }
            else
            {
                ClearCollider();
            }
        }
        else
        {
            ClearCollider();
        }

        IsMeshDirty = false;
    }

    /// <summary>
    /// Updates whether this chunk should have an active PhysX MeshCollider (inside Physics Bubble).
    /// Returns true if the chunk needs a collider-inclusive mesh rebuild (only when chunk has
    /// water/non-solid blocks and was originally built without a separate collider mesh).
    /// </summary>
    public bool UpdateCollisionState(bool wantCollider, bool immediateCollider = false)
    {
        if (!wantCollider)
        {
            if (_hasActiveCollider || _isBakeInFlight || _collider.enabled)
                ClearCollider();
            return false;
        }

        if (!HasAppliedMesh || !_hasSolid)
            return false;

        if (_hasActiveCollider || _isBakeInFlight)
            return false;

        if (_hasSeparateColliderMesh && _colliderMesh != null && _colliderMesh.vertexCount > 0)
        {
            ScheduleColliderBake(_colliderMesh, immediateCollider);
            return false;
        }

        if (!_hasWater && _renderMesh != null && _renderMesh.vertexCount > 0)
        {
            ScheduleColliderBake(_renderMesh, immediateCollider);
            return false;
        }

        // Chunk has water AND no separate solid-only collider mesh yet → request rebuild
        return true;
    }

    /// <summary>Completes an in-flight async Physics.BakeMesh job if finished and assigns it to MeshCollider.</summary>
    public bool TryFinalizeColliderBake(bool forceComplete = false)
    {
        if (!_isBakeInFlight) return false;
        if (!forceComplete && !_bakeHandle.IsCompleted) return false;

        _bakeHandle.Complete();
        _isBakeInFlight = false;

        Mesh baked = _pendingBakeMesh;
        _pendingBakeMesh = null;

        if (baked != null && baked.vertexCount > 0 && Data != null)
        {
            _collider.sharedMesh = null;
            _collider.sharedMesh = baked;
            _collider.enabled    = true;
            _hasActiveCollider   = true;
            return true;
        }

        ClearCollider();
        return false;
    }

    /// <summary>Clears the chunk for reuse by the pool.</summary>
    public void Reset()
    {
        CancelPendingBake();

        Data       = null;
        _settings  = null;
        _hasSolid  = false;
        _hasWater  = false;
        _hasSeparateColliderMesh = false;
        _hasActiveCollider = false;
        HasAppliedMesh     = false;
        IsMeshDirty        = false;

        if (_renderMesh != null) _renderMesh.Clear(keepVertexLayout: true);
        if (_colliderMesh != null) _colliderMesh.Clear(keepVertexLayout: true);
        _collider.sharedMesh = null;
        _collider.enabled    = false;
        SetShadowCasting(false);

        #if UNITY_EDITOR
        gameObject.name = "Chunk_Pooled";
        #endif
    }

    // ── Internal Collider Helpers ─────────────────────────────────────────────

    private void ScheduleColliderBake(Mesh targetMesh, bool immediate)
    {
        CancelPendingBake();

        _pendingBakeMesh = targetMesh;
        var job = new BakeMeshColliderJob
        {
            MeshId         = targetMesh.GetEntityId(),
            CookingOptions = FastVoxelCookingOptions
        };

        _bakeHandle     = job.Schedule();
        _isBakeInFlight = true;

        if (immediate)
        {
            TryFinalizeColliderBake(forceComplete: true);
        }
    }

    private void ClearCollider()
    {
        CancelPendingBake();
        if (_collider != null)
        {
            if (_collider.sharedMesh != null) _collider.sharedMesh = null;
            if (_collider.enabled) _collider.enabled = false;
        }
        _hasActiveCollider = false;
    }

    private void CancelPendingBake()
    {
        if (_isBakeInFlight)
        {
            _bakeHandle.Complete();
            _isBakeInFlight = false;
        }
        _pendingBakeMesh = null;
    }

    // ── Block editing (world-facing) ──────────────────────────────────────────

    public bool TrySetBlockWorld(int wx, int wy, int wz, byte id, VoxelWorldSettings settings)
    {
        if (Data == null) return false;

        Vector3Int local = Data.WorldToLocal(wx, wy, wz, settings.minHeight);
        if (!Data.IsInBounds(local.x, local.y, local.z)) return false;

        Data.SetBlock(local.x, local.y, local.z, id);
        IsMeshDirty = true;
        return true;
    }

    public byte GetBlockWorld(int wx, int wy, int wz, VoxelWorldSettings settings)
    {
        if (Data == null) return 0;
        Vector3Int local = Data.WorldToLocal(wx, wy, wz, settings.minHeight);
        return Data.GetBlock(local.x, local.y, local.z);
    }
}
