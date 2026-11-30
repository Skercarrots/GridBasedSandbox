// VoxelBodySensor.cs
// Reusable "what's around me" query for any device standing in the voxel
// grid. Assumes the device's own pivot is at its feet, aligned to the same
// convention VoxelWorldManager.GetSpawnPosition() uses: integer world Y,
// X/Z at a block-center (n + 0.5). VoxelGridMotor keeps a device aligned to
// this after every completed step, so this sensor's block math is exact —
// integer lookups into VoxelWorldManager with full awareness of passable
// low-profile micro-voxel floor clutter (e.g. Backrooms loose paper sheets)
// and chunk load/physics readiness.

using System.Collections.Generic;
using UnityEngine;

public class VoxelBodySensor : MonoBehaviour
{
    [Tooltip("Leave empty to use VoxelWorldManager.Instance.")]
    [SerializeField] private VoxelWorldManager world;

    [Header("Passable Clutter & Chunk Rules")]
    [Tooltip("When true, low-profile floor-resting micro-voxel clutter (e.g., flat paper sheets) is treated as passable instead of a full-height wall.")]
    [SerializeField] private bool treatPassableFloorClutterAsClear = true;

    [Tooltip("Maximum normalized block height (in meters per 1m cell) automatically treated as walk-over floor clutter when VoxelBlockType.robotPassability is Auto.")]
    [Range(0f, 0.45f)]
    [SerializeField] private float passableClutterMaxHeight = BlockRenderMeta.DefaultPassableClutterMaxHeight;

    [Tooltip("When true, unloaded chunks report as blocked horizontally so robots never walk off the loaded world into void.")]
    [SerializeField] private bool blockOnUnloadedChunks = true;

    [Tooltip("Optional explicit block IDs forced to be passable walk-over clutter at runtime.")]
    [SerializeField] private List<byte> forcedPassableBlockIds = new();

    [Tooltip("Optional explicit block IDs forced to always block robots at runtime.")]
    [SerializeField] private List<byte> forcedBlockingBlockIds = new();

    // Plain snapshot struct — cheap to build once per Scan() call instead of
    // six separate calls out to Python/back for a script that wants "all of it".
    public readonly struct Surroundings
    {
        public readonly bool Ahead, Behind, Left, Right, Above, Below;
        public Surroundings(bool ahead, bool behind, bool left, bool right, bool above, bool below)
        {
            Ahead = ahead; Behind = behind; Left = left; Right = right; Above = above; Below = below;
        }
    }

    /// <summary>Rich diagnostic snapshot of a single probed voxel cell.</summary>
    public readonly struct VoxelCellProbe
    {
        public readonly Vector3Int Cell;
        public readonly byte       BlockId;
        public readonly string     BlockName;
        public readonly bool       IsSolidVoxel;
        public readonly bool       IsPassableClutter;
        public readonly bool       IsBlocked;
        public readonly bool       IsUnloadedChunk;
        public readonly bool       IsPhysicsReady;
        public readonly float      BlockHeight;

        public VoxelCellProbe(
            Vector3Int cell,
            byte blockId,
            string blockName,
            bool isSolidVoxel,
            bool isPassableClutter,
            bool isBlocked,
            bool isUnloadedChunk,
            bool isPhysicsReady,
            float blockHeight)
        {
            Cell              = cell;
            BlockId           = blockId;
            BlockName         = blockName;
            IsSolidVoxel      = isSolidVoxel;
            IsPassableClutter = isPassableClutter;
            IsBlocked         = isBlocked;
            IsUnloadedChunk   = isUnloadedChunk;
            IsPhysicsReady    = isPhysicsReady;
            BlockHeight       = blockHeight;
        }
    }

    public VoxelWorldManager World => world != null ? world : VoxelWorldManager.Instance;

    public bool TreatPassableFloorClutterAsClear
    {
        get => treatPassableFloorClutterAsClear;
        set => treatPassableFloorClutterAsClear = value;
    }

    public float PassableClutterMaxHeight
    {
        get => passableClutterMaxHeight;
        set => passableClutterMaxHeight = Mathf.Clamp(value, 0f, 0.45f);
    }

    public bool BlockOnUnloadedChunks
    {
        get => blockOnUnloadedChunks;
        set => blockOnUnloadedChunks = value;
    }

    public IReadOnlyList<byte> ForcedPassableBlockIds => forcedPassableBlockIds;
    public IReadOnlyList<byte> ForcedBlockingBlockIds => forcedBlockingBlockIds;

    public void SetWorld(VoxelWorldManager worldManager) => world = worldManager;

    /// <summary>
    /// Overrides passability for a specific block ID at runtime:
    /// <c>true</c> = always passable, <c>false</c> = always blocking, <c>null</c> = default/Auto rule.
    /// </summary>
    public void SetBlockPassabilityOverride(byte blockId, bool? forcePassable)
    {
        if (blockId == 0) return;
        forcedPassableBlockIds.Remove(blockId);
        forcedBlockingBlockIds.Remove(blockId);

        if (forcePassable == true)
            forcedPassableBlockIds.Add(blockId);
        else if (forcePassable == false)
            forcedBlockingBlockIds.Add(blockId);
    }

    public bool? GetBlockPassabilityOverride(byte blockId)
    {
        if (forcedPassableBlockIds.Contains(blockId)) return true;
        if (forcedBlockingBlockIds.Contains(blockId)) return false;
        return null;
    }

    public void ClearPassabilityOverrides()
    {
        forcedPassableBlockIds.Clear();
        forcedBlockingBlockIds.Clear();
    }

    // ── Individual checks ────────────────────────────────────────────────

    public bool IsBlockedAhead()  => ProbeAhead().IsBlocked;
    public bool IsBlockedBehind() => ProbeBehind().IsBlocked;
    public bool IsBlockedLeft()   => ProbeLeft().IsBlocked;
    public bool IsBlockedRight()  => ProbeRight().IsBlocked;
    public bool IsBlockedAbove()  => ProbeAbove().IsBlocked;
    public bool IsBlockedBelow()  => ProbeBelow().IsBlocked;

    public VoxelCellProbe ProbeAhead()  => ProbeCell(OccupiedBlock() + FacingDirection(), forGroundSupport: false);
    public VoxelCellProbe ProbeBehind() => ProbeCell(OccupiedBlock() - FacingDirection(), forGroundSupport: false);
    public VoxelCellProbe ProbeLeft()   => ProbeCell(OccupiedBlock() - RightDirection(),  forGroundSupport: false);
    public VoxelCellProbe ProbeRight()  => ProbeCell(OccupiedBlock() + RightDirection(),  forGroundSupport: false);
    public VoxelCellProbe ProbeAbove()  => ProbeCell(OccupiedBlock() + Vector3Int.up,     forGroundSupport: false);
    public VoxelCellProbe ProbeBelow()  => ProbeCell(OccupiedBlock() + Vector3Int.down,   forGroundSupport: true);

    /// <summary>Returns the top height (in meters) of passable floor clutter inside <paramref name="cell"/>, or 0 if none.</summary>
    public float GetCellClutterTopHeight(Vector3Int cell)
    {
        var probe = ProbeCell(cell, forGroundSupport: false);
        return probe.IsPassableClutter ? probe.BlockHeight : 0f;
    }

    /// <summary>Returns true if <paramref name="blockId"/> is classified as walk-over floor clutter under current sensor rules.</summary>
    public bool IsPassableClutterBlock(byte blockId)
    {
        if (blockId == 0) return false;
        if (forcedBlockingBlockIds.Contains(blockId)) return false;
        if (forcedPassableBlockIds.Contains(blockId)) return true;
        if (!treatPassableFloorClutterAsClear) return false;

        var w = World;
        var reg = w != null && w.Settings != null ? w.Settings.blockRegistry : VoxelBlockRegistry.Instance;
        return reg != null && reg.IsPassableFloorClutter(blockId, passableClutterMaxHeight);
    }

    /// <summary>Full diagnostic probe of a single world voxel cell.</summary>
    public VoxelCellProbe ProbeCell(Vector3Int block, bool forGroundSupport = false)
    {
        var w = World;
        if (w == null)
        {
            // No voxel world manager (e.g. flat plane test scene) — fail open rather than freeze a script.
            return new VoxelCellProbe(block, 0, "NoWorld", false, false, false, false, true, 0f);
        }

        if (!w.IsChunkLoaded(block.x, block.z))
        {
            bool unloadedBlocked = !forGroundSupport && blockOnUnloadedChunks;
            return new VoxelCellProbe(
                block, 0, "UnloadedChunk",
                isSolidVoxel: false,
                isPassableClutter: false,
                isBlocked: unloadedBlocked,
                isUnloadedChunk: true,
                isPhysicsReady: false,
                blockHeight: 0f);
        }

        byte id = w.GetBlockAt(block.x, block.y, block.z);
        bool physicsReady = w.IsChunkPhysicsReady(block.x, block.y, block.z);

        if (id == 0)
        {
            return new VoxelCellProbe(block, 0, "Air", false, false, false, false, physicsReady, 0f);
        }

        VoxelBlockRegistry reg = w.Settings != null ? w.Settings.blockRegistry : VoxelBlockRegistry.Instance;
        bool rawSolid = reg != null ? reg.IsSolid(id) : true;
        float height = reg != null ? reg.GetBlockHeightNormalized(id) : (rawSolid ? 1f : 0f);
        VoxelBlockType def = reg != null ? reg.GetBlock(id) : null;
        string blockName = def != null ? def.blockName : $"Block#{id}";

        bool passableClutter = rawSolid && IsPassableClutterBlock(id);
        bool isBlocked = rawSolid && !passableClutter;

        return new VoxelCellProbe(
            block, id, blockName,
            isSolidVoxel: rawSolid,
            isPassableClutter: passableClutter,
            isBlocked: isBlocked,
            isUnloadedChunk: false,
            isPhysicsReady: physicsReady,
            blockHeight: height);
    }

    // ── Jump-specific spatial checks ──────────────────────────────────────
    // HEADROOM CALCULATION & CEILING CLEARANCE:
    // With jump apex h = 1.25 units and robot collider height 0.95:
    //   Takeoff feet: Y = 0, head = 0.95
    //   Jump apex feet: Y = 1.25, apex head = 2.20
    //   1. Y+1 MUST be clear to launch.
    //   2. Y+2 MUST be clear (bottom face at 2.0 < apex head 2.20).
    //   3. For directional jumps, landing cell (dir + Y+1) and landing headroom (dir + Y+2) MUST be clear.

    /// <summary>Can the robot perform a vertical jump in place? Checks 2 blocks of headroom (Y+1 and Y+2).</summary>
    public bool CanJump() => CanJump(out _, out _);

    public bool CanJump(out VoxelCellProbe blockingProbe, out string reason)
    {
        Vector3Int pos = OccupiedBlock();

        blockingProbe = ProbeCell(pos + Vector3Int.up);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(Y+1)" : "HeadroomBlocked(Y+1)";
            return false;
        }

        blockingProbe = ProbeCell(pos + Vector3Int.up * 2);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(Y+2)" : "ApexHeadroomBlocked(Y+2)";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Can the robot jump forward and land on top of a 1-block step ahead?</summary>
    public bool CanJumpAhead() => CanJumpInDirection(FacingDirection(), out _, out _);

    public bool CanJumpAhead(out VoxelCellProbe blockingProbe, out string reason)
        => CanJumpInDirection(FacingDirection(), out blockingProbe, out reason);

    /// <summary>Can the robot jump backward and land on top of a 1-block step behind?</summary>
    public bool CanJumpBehind() => CanJumpInDirection(-FacingDirection(), out _, out _);

    public bool CanJumpBehind(out VoxelCellProbe blockingProbe, out string reason)
        => CanJumpInDirection(-FacingDirection(), out blockingProbe, out reason);

    /// <summary>Checks whether jumping in an arbitrary cardinal horizontal direction <paramref name="cardinalDir"/> is clear.</summary>
    public bool CanJumpInDirection(Vector3Int cardinalDir, out VoxelCellProbe blockingProbe, out string reason)
    {
        Vector3Int pos = OccupiedBlock();

        // 1. Takeoff headroom
        blockingProbe = ProbeCell(pos + Vector3Int.up);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(Y+1)" : "HeadroomBlocked(Y+1)";
            return false;
        }

        blockingProbe = ProbeCell(pos + Vector3Int.up * 2);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(Y+2)" : "ApexHeadroomBlocked(Y+2)";
            return false;
        }

        // 2. Landing cell (dir + Y+1)
        blockingProbe = ProbeCell(pos + cardinalDir + Vector3Int.up);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(Landing)" : "LandingBlocked(Dir+Y1)";
            return false;
        }

        // 3. Standing headroom at destination (dir + Y+2)
        blockingProbe = ProbeCell(pos + cardinalDir + Vector3Int.up * 2);
        if (blockingProbe.IsBlocked)
        {
            reason = blockingProbe.IsUnloadedChunk ? "UnloadedChunk(LandingHeadroom)" : "LandingHeadroomBlocked(Dir+Y2)";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    public Surroundings Scan() => new Surroundings(
        IsBlockedAhead(), IsBlockedBehind(), IsBlockedLeft(), IsBlockedRight(),
        IsBlockedAbove(), IsBlockedBelow());

    // ── Grid math ────────────────────────────────────────────────────────

    /// <summary>
    /// The voxel cell this device's body currently occupies (feet position).
    /// X / Z use FloorToInt (block centres are at n + 0.5).
    /// Y uses RoundToInt to absorb minor contact/paper-step Y offsets (e.g. 1.975 or 2.125 → 2).
    /// </summary>
    public Vector3Int OccupiedBlock()
    {
        Vector3 p = transform.position;
        return new Vector3Int(
            Mathf.FloorToInt(p.x),
            Mathf.RoundToInt(p.y),
            Mathf.FloorToInt(p.z)
        );
    }

    public Vector3Int FacingDirection() => RoundToCardinal(transform.forward);
    public Vector3Int RightDirection()  => RoundToCardinal(transform.right);

    private bool IsSolid(Vector3Int block) => ProbeCell(block, forGroundSupport: false).IsBlocked;

    private static Vector3Int RoundToCardinal(Vector3 dir)
    {
        return Mathf.Abs(dir.x) > Mathf.Abs(dir.z)
            ? new Vector3Int((int)Mathf.Sign(dir.x), 0, 0)
            : new Vector3Int(0, 0, (int)Mathf.Sign(dir.z));
    }
}
