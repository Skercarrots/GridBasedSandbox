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
        worldManager.TrySetBlock(blockPos.x, blockPos.y, blockPos.z, id, rotY);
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