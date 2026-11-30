using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelBlockPlacer  — Bridges player input with VoxelWorldManager.
//
//  CHANGED: Cross-occupancy check against GridSystem.
//  PlaceBlock() now refuses to place a voxel block in any cell that GridSystem
//  considers occupied by a live entity (robot, decorative object, etc.).
//  This fixes the bug where you could place solid terrain through a robot's
//  body. The check is one GridSystem.IsCellOccupied() call — cheap, no physics
//  queries, no extra raycasts. It works because GridSystem.cellSize = 1 and
//  gridOffset = (0,0,0) by convention, so grid cell indices are identical to
//  the integer block coordinates the voxel world uses.
//
//  RemoveBlock() intentionally has NO matching check — removing the block under
//  an entity is fine (the entity falls, physics handles it). The block being
//  removed is terrain, not the entity's cell. Accidental entity removal is
//  already prevented by chunkLayer filtering — hitting an entity's collider
//  doesn't register as a terrain hit, so RemoveBlock() never fires.
//
//  (Original header preserved below)
//
//  DESIGN INTENT
//  Your existing SimpleObjectPlacer/GridSystem are left UNTOUCHED.
//  This script is a NEW, parallel placer that handles voxel blocks only.
//  Both can coexist in the same scene; the inventory system is shared.
// ─────────────────────────────────────────────────────────────────────────────

public class VoxelBlockPlacer : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private VoxelWorldManager worldManager;
    [SerializeField] private VoxelWorldSettings settings;

    // ── CHANGED: cross-occupancy ─────────────────────────────────────────────
    [Tooltip("The scene's GridSystem. Used to prevent placing a voxel block in a " +
             "cell already occupied by a live entity. Leave empty to skip the check " +
             "(no crash — placement just won't respect entity occupancy).")]
    [SerializeField] private GridSystem gridSystem;

    [Header("Settings")]
    [Tooltip("Only WorldRaycaster hits on this layer count as terrain for placement/removal — " +
             "keeps this script from reacting to placed objects (robots, buttons, decorations) " +
             "that WorldRaycaster's own hittableLayers mask also includes.")]
    [SerializeField] private LayerMask chunkLayer;

    [Header("Default block to place (when no item selected, or item has no voxelBlockId)")]
    [SerializeField] private byte defaultBlockId = 3; // e.g. Grass

    public bool IsActive { get; set; } = true;

    // ── Public API (call from GameInputManager) ────────────────────────────

    /// <summary>
    /// Places a block in the cell ADJACENT to the hit face.
    /// Pass the blockId to place (0 = fall back to defaultBlockId).
    /// Refuses to place if a live entity (robot, decorative object) already
    /// occupies that cell — see GridSystem cross-occupancy note above.
    /// </summary>
    private const float MicroHitEpsilon = 0.005f;

    public void PlaceBlock(byte blockId = 0)
    {
        if (!IsActive || worldManager == null) return;

        if (!TryGetTerrainHit(out Vector3 point, out Vector3 normal)) return;

        // Exact hit-cell identification using a 5mm epsilon (handles thin micro-voxel slabs/anvils cleanly)
        Vector3Int hitBlockPos = WorldPointToBlockCoord(point - normal * MicroHitEpsilon);
        Vector3Int blockPos    = WorldPointToBlockCoord(point + normal * WorldRaycaster.HitBias);

        // Inset-face guard: hitting an interior face of a partial micro-voxel block (e.g., top of a bottom
        // slab at y=0.5) leaves point + normal * HitBias inside hitBlockPos. Step to the adjacent cell instead!
        if (blockPos == hitBlockPos)
            blockPos = hitBlockPos + DominantCardinalNormal(normal);

        // Avoid overwriting an existing solid block on edge grazing
        if (worldManager.IsSolidBlock(blockPos.x, blockPos.y, blockPos.z))
            return;

        // ── CHANGED: cross-occupancy guard ────────────────────────────────────
        // Block coords and GridSystem cell coords are the same integer space
        // (cellSize = 1, gridOffset = 0 — don't change these on GridSystem).
        if (gridSystem != null && gridSystem.IsCellOccupied(blockPos))
        {
            // Silent no-op: a live entity is standing in this voxel cell.
            // Don't place terrain through it.
            return;
        }

        byte id = blockId > 0 ? blockId : defaultBlockId;
        byte rotY = ResolvePlacementRotationY(id);

        VoxelWorldSettings activeSettings = (worldManager != null && worldManager.Settings != null) ? worldManager.Settings : settings;
        VoxelBlockRegistry registry = activeSettings != null ? activeSettings.blockRegistry : null;
        VoxelBlockType def = registry != null ? registry.GetBlock(id) : null;

        if (def != null && def.multiBlockTemplate != null && def.multiBlockTemplate.cells != null && def.multiBlockTemplate.cells.Count > 1)
        {
            byte mbRot = def.multiBlockTemplate.supports4WayRotation ? rotY : (byte)0;
            TryPlaceMultiBlock(worldManager, gridSystem, def.multiBlockTemplate, blockPos, mbRot);
            return;
        }

        worldManager.TrySetBlock(blockPos.x, blockPos.y, blockPos.z, id, rotY);
    }

    /// <summary>
    /// Atomically validates clearance for ALL rotated cells of a <see cref="MicroVoxelMultiBlockTemplate"/>
    /// and places every sub-block synchronized to <paramref name="rotY"/>. Returns true on success.
    /// </summary>
    public static bool TryPlaceMultiBlock(
        VoxelWorldManager world,
        GridSystem grid,
        MicroVoxelMultiBlockTemplate template,
        Vector3Int originPos,
        byte rotY)
    {
        if (world == null) return false;
        return TryPlaceMultiBlock(
            world.IsSolidBlock,
            world.TrySetBlock,
            grid, template, originPos, rotY);
    }

    public static bool TryPlaceMultiBlock(
        System.Func<int, int, int, bool> isSolidBlock,
        System.Func<int, int, int, byte, byte, bool> trySetBlock,
        GridSystem grid,
        MicroVoxelMultiBlockTemplate template,
        Vector3Int originPos,
        byte rotY)
    {
        if (isSolidBlock == null || trySetBlock == null || template == null || template.cells == null || template.cells.Count == 0)
            return false;

        byte normRot = template.supports4WayRotation ? (byte)(rotY & 3) : (byte)0;

        // Pass 1: Validate every occupied cell is air and free of grid entities (zero partial placements!)
        for (int i = 0; i < template.cells.Count; i++)
        {
            var entry = template.cells[i];
            byte cellBlockId = entry.blockType != null ? entry.blockType.blockId : entry.blockId;
            if (cellBlockId == 0) continue;

            Vector3Int pos = originPos + MicroVoxelMultiBlockTemplate.RotateCellOffsetY(entry.localOffset, normRot);
            if (isSolidBlock(pos.x, pos.y, pos.z))
                return false;
            if (grid != null && grid.IsCellOccupied(pos))
                return false;
        }

        // Pass 2: Place all sub-block cells atomically
        bool placedAny = false;
        for (int i = 0; i < template.cells.Count; i++)
        {
            var entry = template.cells[i];
            byte cellBlockId = entry.blockType != null ? entry.blockType.blockId : entry.blockId;
            if (cellBlockId == 0) continue;

            Vector3Int pos = originPos + MicroVoxelMultiBlockTemplate.RotateCellOffsetY(entry.localOffset, normRot);
            if (trySetBlock(pos.x, pos.y, pos.z, cellBlockId, normRot))
                placedAny = true;
        }

        return placedAny;
    }

    /// <summary>
    /// Breaks all linked sub-block cells of a placed multi-block assembly given ANY hit sub-block cell.
    /// </summary>
    public static bool TryRemoveMultiBlock(
        VoxelWorldManager world,
        VoxelBlockRegistry registry,
        Vector3Int hitPos,
        VoxelBlockType hitDef,
        DimensionProfile dimension = null)
    {
        if (world == null) return false;
        return TryRemoveMultiBlock(
            world.GetBlockAt,
            world.GetBlockRotationAt,
            world.TrySetBlock,
            registry, hitPos, hitDef, dimension);
    }

    public static bool TryRemoveMultiBlock(
        System.Func<int, int, int, byte> getBlockAt,
        System.Func<int, int, int, byte> getBlockRotationAt,
        System.Func<int, int, int, byte, byte, bool> trySetBlock,
        VoxelBlockRegistry registry,
        Vector3Int hitPos,
        VoxelBlockType hitDef,
        DimensionProfile dimension = null)
    {
        if (getBlockAt == null || getBlockRotationAt == null || trySetBlock == null || hitDef == null || hitDef.multiBlockTemplate == null)
            return false;
        if (!IsBlockBreakable(registry, hitDef.blockId, dimension))
            return false;

        MicroVoxelMultiBlockTemplate tpl = hitDef.multiBlockTemplate;
        byte rotY = tpl.supports4WayRotation ? (byte)(getBlockRotationAt(hitPos.x, hitPos.y, hitPos.z) & 3) : (byte)0;
        Vector3Int originPos = hitPos - MicroVoxelMultiBlockTemplate.RotateCellOffsetY(hitDef.multiBlockCellOffset, rotY);

        bool removedAny = false;
        for (int i = 0; i < tpl.cells.Count; i++)
        {
            var entry = tpl.cells[i];
            byte expectedId = entry.blockType != null ? entry.blockType.blockId : entry.blockId;
            if (expectedId == 0) continue;

            Vector3Int pos = originPos + MicroVoxelMultiBlockTemplate.RotateCellOffsetY(entry.localOffset, rotY);
            if (getBlockAt(pos.x, pos.y, pos.z) == expectedId)
            {
                if (trySetBlock(pos.x, pos.y, pos.z, 0, 0))
                    removedAny = true;
            }
        }

        return removedAny;
    }

    /// <summary>Removes (sets to Air) the block that was directly hit.</summary>
    public void RemoveBlock()
    {
        if (!IsActive || worldManager == null) return;

        if (!TryGetTerrainHit(out Vector3 point, out Vector3 normal)) return;

        // Probe 5mm into the hit surface first so thin micro-voxel rims never overshoot into neighboring cells
        Vector3Int blockPos = WorldPointToBlockCoord(point - normal * MicroHitEpsilon);
        byte existingId = worldManager.GetBlockAt(blockPos.x, blockPos.y, blockPos.z);

        if (existingId == 0)
        {
            Vector3 removePoint = point - normal * WorldRaycaster.HitBias;
            Vector3Int fallbackPos = WorldPointToBlockCoord(removePoint);
            byte fallbackId = worldManager.GetBlockAt(fallbackPos.x, fallbackPos.y, fallbackPos.z);
            if (fallbackId != 0)
            {
                blockPos = fallbackPos;
                existingId = fallbackId;
            }
            else
            {
                Vector3 deeperPoint = point - normal * (WorldRaycaster.HitBias * 1.5f);
                Vector3Int deeperPos = WorldPointToBlockCoord(deeperPoint);
                byte deeperId = worldManager.GetBlockAt(deeperPos.x, deeperPos.y, deeperPos.z);
                if (deeperId != 0)
                {
                    blockPos = deeperPos;
                    existingId = deeperId;
                }
            }
        }

        VoxelWorldSettings activeSettings = (worldManager != null && worldManager.Settings != null)
            ? worldManager.Settings
            : settings;
        VoxelBlockRegistry registry = activeSettings != null ? activeSettings.blockRegistry : null;
        DimensionProfile activeDimension = worldManager != null
            ? worldManager.CurrentDimensionProfile
            : (DimensionManager.Instance != null ? DimensionManager.Instance.CurrentDimension : null);

        if (!IsBlockBreakable(registry, existingId, activeDimension)) return;

        VoxelBlockType hitDef = registry != null ? registry.GetBlock(existingId) : null;
        if (hitDef != null && hitDef.multiBlockTemplate != null && hitDef.multiBlockTemplate.cells != null && hitDef.multiBlockTemplate.cells.Count > 1)
        {
            TryRemoveMultiBlock(worldManager, registry, blockPos, hitDef, activeDimension);
            return;
        }

        worldManager.TrySetBlock(blockPos.x, blockPos.y, blockPos.z, 0, 0);
    }

    private byte ResolvePlacementRotationY(byte blockId)
    {
        VoxelWorldSettings activeSettings = (worldManager != null && worldManager.Settings != null)
            ? worldManager.Settings
            : settings;
        VoxelBlockRegistry registry = activeSettings != null ? activeSettings.blockRegistry : null;
        if (registry == null) return 0;

        VoxelBlockType def = registry.GetBlock(blockId);
        if (def == null || !def.IsCustomMesh || !def.supports4WayRotation) return 0;

        var raycaster = WorldRaycaster.Instance;
        if (raycaster == null) return 0;

        Vector3 lookDir = raycaster.LastRay.direction;
        if (lookDir.sqrMagnitude < 1e-5f && raycaster.PlayerCamera != null)
            lookDir = raycaster.PlayerCamera.transform.forward;

        return MicroVoxelWorldBlockCache.ForwardToCardinalRotY(lookDir);
    }

    private static Vector3Int DominantCardinalNormal(Vector3 n)
    {
        float ax = Mathf.Abs(n.x);
        float ay = Mathf.Abs(n.y);
        float az = Mathf.Abs(n.z);
        if (ay >= ax && ay >= az) return n.y >= 0f ? Vector3Int.up : Vector3Int.down;
        if (ax >= az)             return n.x >= 0f ? Vector3Int.right : Vector3Int.left;
        return n.z >= 0f ? Vector3Int.forward : new Vector3Int(0, 0, -1);
    }

    // ── Public helpers ────────────────────────────────────────────────────────

    /// <summary>Returns true if the block with the given id can be broken.
    /// Use this from robot mine_* calls before attempting removal.</summary>
    public static bool IsBlockBreakable(VoxelBlockRegistry registry, byte blockId, DimensionProfile dimension = null)
    {
        if (dimension != null && !dimension.allowBlockBreaking) return false;
        if (blockId == 0) return false; // air — nothing to break
        if (registry == null) return true;
        VoxelBlockType def = registry.GetBlock(blockId);
        return def == null || !def.isUnbreakable;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private bool TryGetTerrainHit(out Vector3 point, out Vector3 normal)
    {
        var raycaster = WorldRaycaster.Instance;
        if (raycaster == null || !raycaster.HasHit || raycaster.Collider == null)
        {
            point = default;
            normal = default;
            return false;
        }

        int hitLayer = raycaster.Collider.gameObject.layer;
        bool matchesLayer = chunkLayer.value != 0 && ((1 << hitLayer) & chunkLayer.value) != 0;
        bool isChunk = raycaster.Collider.GetComponent<VoxelChunk>() != null
                    || raycaster.Collider.GetComponent<VoxelTerrainCollider>() != null;

        if (!matchesLayer && !isChunk)
        {
            point = default;
            normal = default;
            return false;
        }

        point = raycaster.Point;
        normal = raycaster.Normal;
        return true;
    }

    /// <summary>
    /// Converts a world-space float point to integer block coordinates.
    /// Uses FloorToInt for correct negative-coord handling.
    /// </summary>
    public static Vector3Int WorldPointToBlockCoord(Vector3 point)
    {
        return new Vector3Int(
            Mathf.FloorToInt(point.x),
            Mathf.FloorToInt(point.y),
            Mathf.FloorToInt(point.z));
    }
}