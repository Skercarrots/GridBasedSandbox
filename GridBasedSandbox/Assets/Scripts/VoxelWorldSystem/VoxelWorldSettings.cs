using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelWorldSettings  — Single SO that holds every tunable knob.
//  Create via: Assets > Create > VoxelWorld > World Settings
//
//  Keep one instance per "world profile" (e.g. overworld, cave, test level).
//  Assign it to a DimensionProfile, which VoxelWorldManager reads from.
//
//  CHANGED FROM THE ORIGINAL
//  • chunkHeight is gone — it used to be a separate field you had to keep
//    manually in sync with minHeight/maxHeight (easy to forget and silently
//    break world generation). Chunk height is now always TotalWorldHeight,
//    computed from minHeight/maxHeight, so there's nothing to desync.
//  • noiseScale/octaves/persistence/lacunarity moved to OverworldGenerator's
//    "Continentalness" noise layer — height shaping is generator-specific now,
//    not a global setting, since different dimensions may want different shapes.
//  • Added waterBlock/stoneBlock/seaLevel so generators reference real block
//    assets instead of hardcoding byte IDs that can drift from the registry.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "WorldSettings", menuName = "VoxelWorld/World Settings")]
public class VoxelWorldSettings : ScriptableObject
{
    // ── Block Registry ────────────────────────────────────────────────────────
    [Header("Block Registry")]
    public VoxelBlockRegistry blockRegistry;

    // ── Global Blocks ─────────────────────────────────────────────────────────
    [Header("Global Blocks")]
    [Tooltip("Used below sea level for any column whose biome doesn't specify its own water.")]
    public VoxelBlockType waterBlock;

    [Tooltip("Used below every biome's subsurface layer.")]
    public VoxelBlockType stoneBlock;

    [Tooltip("World-space Y at and below which above-surface air becomes water.")]
    public int seaLevel = 0;

    // ── Chunk Dimensions ──────────────────────────────────────────────────────
    [Header("Chunk Dimensions")]
    [Tooltip("Number of blocks per chunk on X and Z axes.")]
    public int chunkWidth = 16;

    // ── World Height ──────────────────────────────────────────────────────────
    [Header("World Height Limits")]
    [Tooltip("Minimum block Y in world space (inclusive).")]
    public int minHeight = -64;

    [Tooltip("Maximum block Y in world space (inclusive).")]
    public int maxHeight = 192;

    // ── Streaming / View Distance ─────────────────────────────────────────────
    [Header("Streaming")]
    [Tooltip("How many chunks are loaded around the player on X and Z (in chunk units).")]
    [Range(1, 64)] public int viewDistanceInChunks = 4;

    [Tooltip("Max chunks remeshed per frame — controls hitching vs latency trade-off. " +
             "Chunk DATA generation is no longer bound by this; see VoxelWorldManager.")]
    [Range(1, 8)] public int maxChunkBuildsPerFrame = 2;

    [Tooltip("Maximum main-thread milliseconds spent uploading finished chunk meshes per frame.")]
    [Range(0.5f, 8f)] public float meshUploadBudgetMs = 2.0f;

    [Tooltip("Radius (in chunks) around the player that receives active PhysX MeshColliders. " +
             "Distant chunks render visually with zero PhysX cooking or broadphase overhead.")]
    [Range(1, 8)] public int physicsCollisionRadiusInChunks = 3;

    // ── Burst + BRG + LOD Rings (Phases 1–3) ─────────────────────────────────
    [Header("High-Performance Engine (Burst + BRG + LOD)")]
    [Tooltip("Enables 16×16×16 subchunks, Burst Binary Greedy Meshing, Texture2DArray packed vertices, and Unity 6 BatchRendererGroup.")]
    public bool useBurstBrgPipeline = true;

    [Tooltip("Enables 3-tier quantized LOD rings (LOD0 1×1×1, LOD1 2×2×2, LOD2 4×4×4) on open outdoor dimensions for 32–64+ chunk render distances.")]
    public bool enableLodRings = true;

    [Tooltip("Full-detail editable LOD0 radius in chunks (quantized to multiples of 2). Beyond this, exact-Y LOD1 (2×1×2) takes over.")]
    [Range(4, 32)] public int lod0RadiusInChunks = 18;

    [Tooltip("Mid-range exact-Y LOD1 (2×1×2) outer radius in chunks (quantized to multiples of 4). Beyond this, exact-Y LOD2 (4×1×4) covers out to viewDistanceInChunks.")]
    [Range(8, 64)] public int lod1RadiusInChunks = 32;

    [Tooltip("Enables Minecraft/Sodium-style BFS 15-bit subchunk cave occlusion culling for LOD0 subchunks.")]
    public bool enableCaveOcclusionCulling = true;

    [Tooltip("Optional explicit reference to VoxelChunkPacked.shader so standalone builds always include it.")]
    public Shader packedChunkShader;

    [Tooltip("Optional explicit reference to VoxelWaterPacked.shader so standalone builds always include it.")]
    public Shader packedWaterShader;

    [Tooltip("Optional explicit reference to VoxelMicroVoxel.shader so standalone builds always include custom micro-voxel block rendering.")]
    public Shader microVoxelShader;

    // ── Generation ─────────────────────────────────────────────────────────────
    [Header("Generation")]
    [Tooltip("Master seed. 0 = random at runtime.")]
    public int seed = 0;

    [Tooltip("Max chunks generated in parallel on background threads. 0 = auto " +
             "(processor count − 1). Generate() itself no longer touches the main " +
             "thread at all; this only caps worker-thread count. Mesh building is " +
             "still budgeted separately by maxChunkBuildsPerFrame above, since it " +
             "must run on the main thread.")]
    public int maxConcurrentChunkGenerations = 0;

    // ── Texture Atlas ─────────────────────────────────────────────────────────
    [Header("Texture Atlas")]
    [Tooltip("Number of tiles in one row/column of the atlas texture.")]
    [Range(1, 32)] public int atlasSize = 4;

    // ── Render Material ───────────────────────────────────────────────────────
    [Header("Rendering")]
    [Tooltip("Material that holds the block atlas texture. Must use a shader with vertex colours if you want tinting.")]
    public Material chunkMaterial;

    [Tooltip("Transparent material for water and fluid blocks. If unset, uses chunkMaterial.")]
    public Material waterMaterial;

    [Tooltip("Height of water surface relative to full block (Minecraft default is 14/16 = 0.875).")]
    [Range(0.5f, 1f)] public float waterHeight = 0.875f;

    // ── Debug ──────────────────────────────────────────────────────────────────
    [Header("Debug")]
    [Tooltip("When true, only ore blocks are rendered (everything else becomes invisible). " +
             "Useful for verifying ore distribution and vein shapes in the world.")]
    public bool debugOresOnly = false;

    [Tooltip("Block IDs considered 'ore' for the debugOresOnly filter. " +
             "If empty when debugOresOnly is true, all blocks with ID >= 11 are shown.")]
    public byte[] debugOreBlockIds = { 11, 12, 13, 14 };

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>UV size of one tile in a square atlas.</summary>
    public float TileUVSize => 1f / atlasSize;

    /// <summary>Total block height of the world (minHeight to maxHeight inclusive). This
    /// is what chunk data arrays are sized to — change minHeight/maxHeight and every
    /// new chunk picks it up automatically.</summary>
    public int TotalWorldHeight => maxHeight - minHeight + 1;

    /// <summary>Converts a world-space block Y to a local chunk slice index.</summary>
    public int WorldYToLocal(int worldY) => worldY - minHeight;

    /// <summary>Converts a local Y slice back to world-space block Y.</summary>
    public int LocalYToWorld(int localY) => localY + minHeight;
}