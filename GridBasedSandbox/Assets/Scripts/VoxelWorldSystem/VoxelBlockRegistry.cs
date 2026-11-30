using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BlockRenderMeta — Pre-baked value-type snapshot of a VoxelBlockType's hot
//  meshing/lighting properties. Stored in a flat 256-entry array inside
//  VoxelBlockRegistry so meshing and light propagation never touch managed
//  Dictionaries, ScriptableObject getters, or per-block HSV color hashing.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct BlockRenderMeta
{
    public readonly bool       Exists;
    public readonly bool       IsSolid;
    public readonly bool       IsTransparent;
    public readonly bool       IsCutout;
    public readonly bool       IsEmissive;
    public readonly bool       IsCustomMesh;
    public readonly byte       FaceOcclusionMask;
    public readonly bool       IsFullOpaqueCube;
    public readonly bool       CastsContactAO;
    public readonly byte       LightEmission;
    public readonly byte       LightR;
    public readonly byte       LightG;
    public readonly byte       LightB;
    public readonly bool       IsPlaceholder;
    public readonly Color      VertexColor;
    public readonly Vector2Int DefaultTile;
    public readonly Vector2Int TileTop;
    public readonly Vector2Int TileBottom;
    public readonly Vector2Int TileFront;
    public readonly Vector2Int TileBack;
    public readonly Vector2Int TileLeft;
    public readonly Vector2Int TileRight;

    public BlockRenderMeta(VoxelBlockType def)
    {
        Exists            = true;
        IsSolid           = def.isSolid;
        IsTransparent     = def.isTransparent;
        IsCutout          = def.isCutout;
        IsEmissive        = def.isEmissive;
        IsCustomMesh      = def.IsCustomMesh;
        FaceOcclusionMask = def.ResolvedFaceOcclusionMask;
        IsFullOpaqueCube  = def.isSolid && !def.isTransparent && !def.isCutout && !def.IsCustomMesh;
        CastsContactAO    = def.IsCustomMesh && ComputeModelCastsContactAO(def.microVoxelModel);
        LightEmission     = def.lightEmission;
        LightR        = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.r), 0, 15);
        LightG        = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.g), 0, 15);
        LightB        = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.b), 0, 15);
        IsPlaceholder = def.IsPlaceholder;
        VertexColor   = IsPlaceholder ? def.ResolvedPlaceholderColor : Color.white;
        DefaultTile   = def.defaultTile;
        TileTop       = def.tileTop;
        TileBottom    = def.tileBottom;
        TileFront     = def.tileFront;
        TileBack      = def.tileBack;
        TileLeft      = def.tileLeft;
        TileRight     = def.tileRight;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2Int GetTileForFace(int faceIndex, int atlasSize)
    {
        if (IsPlaceholder)
        {
            int maxIdx = atlasSize > 1 ? atlasSize - 1 : 0;
            return new Vector2Int(maxIdx, maxIdx);
        }

        Vector2Int candidate = faceIndex switch
        {
            0 => TileTop,
            1 => TileBottom,
            2 => TileFront,
            3 => TileBack,
            4 => TileLeft,
            5 => TileRight,
            _ => DefaultTile
        };
        return candidate.x < 0 ? DefaultTile : candidate;
    }

    /// <summary>
    /// Evaluates whether a custom micro-voxel model is a bulky floor-resting prop
    /// (desks, cabinets, chairs, boxes, coolers, dividers, planters) that should cast
    /// soft 1-notch contact AO onto directly touching terrain floor/wall corners.
    /// Excludes flat floor papers, wall-mounted boards/post-its, hanging signs, and thin lamps.
    /// </summary>
    private static bool ComputeModelCastsContactAO(MicroVoxelModelAsset model)
    {
        if (model == null) return false;
        model.EnsureValid();
        int res = model.resolution;
        if (res <= 0) return false;

        byte[] grid = model.BuildCombinedGrid(visibleOnly: false, out _);
        if (grid == null || grid.Length < res * res * res) return false;

        int minY = res;
        int maxY = -1;
        int totalSolid = 0;

        for (int x = 0; x < res; x++)
        {
            for (int z = 0; z < res; z++)
            {
                int colBase = (x * res + z) * res;
                for (int y = 0; y < res; y++)
                {
                    if (grid[colBase + y] == 0) continue;
                    totalSolid++;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (totalSolid == 0) return false;
        int minVolume = (res * res * res) / 14; // ~7% of 1m^3 (292 voxels at res=16)
        return minY <= 1 && maxY >= (res >> 1) && totalSolid >= minVolume;
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelBlockRegistry  — ScriptableObject that maps byte IDs → VoxelBlockType.
//  Create ONE per project via: Assets > Create > VoxelWorld > Block Registry
//
//  USAGE
//    1. Add all your VoxelBlockType SOs to the `blocks` list.
//    2. Assign this registry to VoxelWorldSettings.
//    3. Any system calls VoxelBlockRegistry.GetBlock(id) at runtime.
//
//  RULES
//    • blockId 0 is Air — must always exist in the list.
//    • IDs must be unique; the editor logs a warning if not.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "BlockRegistry", menuName = "VoxelWorld/Block Registry")]
public class VoxelBlockRegistry : ScriptableObject
{
    [SerializeField] private List<VoxelBlockType> blocks = new();

    // Flat 256-entry tables built once in Initialize() — O(1) direct indexing,
    // zero dictionary hashing, safe for concurrent reads on worker threads.
    private VoxelBlockType[]  _blocksById;
    private bool[]            _isSolid;
    private bool[]            _isFullOpaqueCube;
    private byte[]            _lightEmission;
    private BlockRenderMeta[] _fastMeta;
    private MicroVoxelWorldBlockCache _customBlockCache;
    private int               _count;

    /// <summary>True if at least one registered block emits light (lightEmission > 0).</summary>
    public bool HasEmissiveBlocks { get; private set; }

    /// <summary>True if at least one registered block uses a custom MicroVoxelModelAsset.</summary>
    public bool HasCustomMeshBlocks { get; private set; }

    // ── Singleton-style accessor (runtime only) ───────────────────────────────
    private static VoxelBlockRegistry _instance;
    public static VoxelBlockRegistry Instance => _instance;

    /// <summary>Call this once from VoxelWorldManager.Awake().</summary>
    public void Initialize()
    {
        _instance = this;

        var blocksById       = new VoxelBlockType[256];
        var isSolid          = new bool[256];
        var isFullOpaqueCube = new bool[256];
        var lightEmission    = new byte[256];
        var fastMeta         = new BlockRenderMeta[256];
        int count            = 0;
        bool hasEmissive     = false;
        bool hasCustom       = false;

        for (int i = 0; i < blocks.Count; i++)
        {
            VoxelBlockType block = blocks[i];
            if (block == null) continue;

            byte id = block.blockId;
            if (blocksById[id] != null)
            {
                Debug.LogWarning($"[VoxelBlockRegistry] Duplicate blockId {id} on '{block.blockName}'. Skipping.");
                continue;
            }

            blocksById[id]       = block;
            isSolid[id]          = id != 0 && block.isSolid;
            isFullOpaqueCube[id] = id != 0 && block.isSolid && !block.isTransparent && !block.isCutout && !block.IsCustomMesh;
            lightEmission[id]    = block.lightEmission;
            fastMeta[id]         = new BlockRenderMeta(block);
            count++;

            if (block.lightEmission > 0) hasEmissive = true;
            if (block.IsCustomMesh)      hasCustom   = true;
        }

        if (blocksById[0] == null)
            Debug.LogError("[VoxelBlockRegistry] No Air block (id 0) found! Add a VoxelBlockType with blockId = 0.");

        // Publish built tables atomically so background threads always see consistent arrays.
        _isSolid            = isSolid;
        _isFullOpaqueCube   = isFullOpaqueCube;
        _lightEmission      = lightEmission;
        _fastMeta           = fastMeta;
        _count              = count;
        HasEmissiveBlocks   = hasEmissive;
        HasCustomMeshBlocks = hasCustom;
        _blocksById         = blocksById;
        _customBlockCache   = hasCustom ? new MicroVoxelWorldBlockCache(this) : null;
    }

    /// <summary>Pre-compiled templates for custom micro-voxel blocks (null when none are registered).</summary>
    public MicroVoxelWorldBlockCache CustomBlockCache
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_blocksById == null) Initialize();
            return _customBlockCache;
        }
    }

    // ── Fast table accessors (hot path: meshing & lighting) ───────────────────

    public bool[] SolidTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_isSolid == null) Initialize();
            return _isSolid;
        }
    }

    /// <summary>True only for full 1×1×1 opaque cubes (false for air, water, and custom micro-voxel blocks).</summary>
    public bool[] FullOpaqueCubeTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_isFullOpaqueCube == null) Initialize();
            return _isFullOpaqueCube;
        }
    }

    public byte[] LightEmissionTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_lightEmission == null) Initialize();
            return _lightEmission;
        }
    }

    public BlockRenderMeta[] FastMetaTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_fastMeta == null) Initialize();
            return _fastMeta;
        }
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Returns the block definition for the given id, or null for Air/unknown.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VoxelBlockType GetBlock(byte id)
    {
        if (_blocksById == null) Initialize();
        return _blocksById[id];
    }

    /// <summary>Returns true if the block at this id is solid (should cull neighbours).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSolid(byte id)
    {
        if (id == 0) return false;
        if (_isSolid == null) Initialize();
        return _isSolid[id];
    }

    public int Count => _count;

    /// <summary>Returns the underlying registered block list.</summary>
    public IReadOnlyList<VoxelBlockType> RegisteredBlocks => blocks;
}
