using System;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsFeatureRoom — A rare, hand-authored landmark ("unique room") stamped
//  into the Backrooms. Fully data-driven: a landmark is a footprint plus an
//  ordered list of BRUSHES edited in the Inspector. No code needed to add one.
//
//  A brush fills a box (or a repeated lattice of boxes) with one block — or with
//  AIR when no block is assigned, which is how you carve space. Brushes run top to
//  bottom, so later brushes paint over earlier ones:
//    1. carve the volume, 2. restore the ceiling, 3. lay a light grid, 4. add pillars…
//
//  Vertical placement is relative to the dimension's floor, so landmarks keep
//  working if the generator's ceiling height changes:
//    FullFreeHeight — every free air layer between floor and ceiling
//    FreeVolume     — a custom slice (offset.y / size.y, 0 = first air layer)
//    CeilingLayer   — the ceiling tile layer
//    FloorLayer     — the carpet layer
//
//  The reference dossier asks for furniture-free spaces, so the bundled landmarks
//  are architecture only (halls, counters, beams) — but nothing stops you from
//  painting anything you like.
// ─────────────────────────────────────────────────────────────────────────────

public enum LandmarkLayer
{
    FullFreeHeight,
    FreeVolume,
    CeilingLayer,
    FloorLayer,
    PlenumLayer
}

[Serializable]
public class LandmarkBrush
{
    [Tooltip("Label shown in the Inspector list.")]
    public string label = "Brush";

    public LandmarkLayer layer = LandmarkLayer.FullFreeHeight;

    [Tooltip("Offset of the box from the landmark origin. X/Z in blocks; Y (FreeVolume only) above the first air layer.")]
    public Vector3Int offset = Vector3Int.zero;

    [Tooltip("Box size. X/Z in blocks; Y is used by FreeVolume only.")]
    public Vector3Int size = new Vector3Int(1, 1, 1);

    [Tooltip("How many copies along X / Z (1,1 = a single box).")]
    public Vector2Int repeat = new Vector2Int(1, 1);

    [Tooltip("Distance in blocks from one copy's origin to the next, along X / Z.")]
    public Vector2Int spacing = new Vector2Int(4, 4);

    [Tooltip("Block to paint. Leave EMPTY to paint air (carve).")]
    public VoxelBlockType block;

    [Tooltip("Optional multi-cell micro-voxel assembly (e.g. 2x1x1 desk). When assigned, overrides 'block' and stamps all rotated cells.")]
    public MicroVoxelMultiBlockTemplate multiBlock;

    [Tooltip("4-way cardinal Y-rotation (0=+Z, 1=+X, 2=-Z, 3=-X) for directional custom micro-voxel blocks.")]
    [Range(0, 3)]
    public byte rotationY = 0;

    [Tooltip("When true, this brush places a decorative prop (furniture/fixture) rather than a structural wall — excluded from minimap/BFS wall classification.")]
    public bool isDecorativeProp = false;

    [HideInInspector]
    public string managedTag;
}

[CreateAssetMenu(fileName = "Room_Landmark", menuName = "VoxelWorld/Backrooms/Feature Room (Landmark)")]
public class BackroomsFeatureRoom : ScriptableObject
{
    [Header("Identity & Theme")]
    public string roomName = "Landmark";

    [Tooltip("Determines which zone theme can spawn this landmark (prevents standard office rooms appearing inside Poolrooms).")]
    public BackroomsZoneTheme requiredTheme = BackroomsZoneTheme.Standard;

    [Header("Footprint (blocks)")]
    [Tooltip("Bounding box on X. Used for placement only — brushes may paint anywhere.")]
    [Range(6, 48)] public int width = 24;

    [Tooltip("Bounding box on Z.")]
    [Range(6, 48)] public int length = 24;

    [Header("Rarity")]
    [Tooltip("Relative weight among the generator's landmarks.")]
    [Range(0.1f, 5.0f)] public float rarityWeight = 1.0f;

    [Header("Connectivity")]
    [Tooltip("Automatically carves North & South approach corridors (with T-crossbars) so the landmark always connects into the surrounding maze.")]
    public bool carveAccessCorridors = true;

    [Range(0, 24)]
    public int accessCorridorLength = 20;

    [Range(2, 4)]
    public int accessCorridorWidth = 3;

    [Header("Vertical Override (Optional)")]
    [Tooltip("Raises the room ceiling above the dimension's default height (e.g., 4 for a double-height atrium), while keeping a sealed 1-block plenum and roof bedrock cap.")]
    [Range(0, 6)]
    public int extraCeilingHeight = 0;

    [Header("Brushes (applied in order)")]
    public LandmarkBrush[] brushes = new LandmarkBrush[0];

    // Block IDs, rotations & optional multi-block assemblies baked on the main thread (Generate() runs on worker threads)
    [NonSerialized] private byte[] _blockIds;
    [NonSerialized] private byte[] _rotations;
    [NonSerialized] private BakedMultiBlockCell[][] _multiBlockCells;

    /// <summary>Bakes brush block IDs, rotations, and multi-block cells. Main thread only; called by the generator's Prepare().</summary>
    public void Bake()
    {
        int count = brushes != null ? brushes.Length : 0;
        _blockIds        = new byte[count];
        _rotations       = new byte[count];
        _multiBlockCells = new BakedMultiBlockCell[count][];
        for (int i = 0; i < count; i++)
        {
            var br = brushes[i];
            _blockIds[i]        = br != null && br.block != null ? br.block.blockId : (byte)0;
            _rotations[i]       = br != null ? (byte)(br.rotationY & 3) : (byte)0;
            _multiBlockCells[i] = br != null && br.multiBlock != null ? br.multiBlock.BakeCells() : null;
        }
    }

    /// <summary>
    /// Paints the landmark into a chunk. Deterministic and chunk-border safe: every chunk overlapping the
    /// footprint paints only its own slice. carpetLocalY = chunk-local Y of the carpet layer.
    /// </summary>
    public void Stamp(
        VoxelChunkData chunk,
        int roomOriginX,
        int roomOriginZ,
        int carpetLocalY,
        int freeHeight,
        byte defaultCarpetId = 20,
        byte defaultCeilingId = 22,
        byte defaultLightId = 23,
        byte defaultWallpaperId = 21,
        byte defaultBedrockId = 6)
    {
        if (brushes == null || brushes.Length == 0) return;
        if (_blockIds == null || _blockIds.Length != brushes.Length ||
            _rotations == null || _rotations.Length != brushes.Length ||
            _multiBlockCells == null || _multiBlockCells.Length != brushes.Length)
            Bake();

        int firstAirY = carpetLocalY + 1;
        int baseCeilingY = carpetLocalY + 1 + freeHeight;
        int extraH = Mathf.Max(0, extraCeilingHeight);
        int ceilingY = extraH > 0 ? Mathf.Min(chunk.Height - 3, baseCeilingY + extraH) : baseCeilingY;

        // Carve guaranteed North/South approach tunnels + East-West T-crossbars before room brushes run
        if (carveAccessCorridors && accessCorridorLength > 0)
        {
            StampAccessCorridors(chunk, roomOriginX, roomOriginZ, carpetLocalY, firstAirY, baseCeilingY,
                defaultCarpetId, defaultCeilingId, defaultLightId);
        }

        // For double-height atriums, clear the old base ceiling/plenum/bedrock inside the footprint,
        // enclose upper perimeter walls above baseCeilingY, and cap cleanly with a 1-block plenum + bedrock.
        if (extraH > 0)
        {
            int x0 = roomOriginX, x1 = roomOriginX + width;
            int z0 = roomOriginZ, z1 = roomOriginZ + length;
            FillBox(chunk, x0, x1, z0, z1, baseCeilingY, ceilingY - 1, 0);

            // Seal upper perimeter walls above baseCeilingY so players never see into the surrounding plenum
            FillBox(chunk, x0, x0 + 1, z0, z1, baseCeilingY, ceilingY - 1, defaultWallpaperId);
            FillBox(chunk, x1 - 1, x1, z0, z1, baseCeilingY, ceilingY - 1, defaultWallpaperId);
            FillBox(chunk, x0, x1, z0, z0 + 1, baseCeilingY, ceilingY - 1, defaultWallpaperId);
            FillBox(chunk, x0, x1, z1 - 1, z1, baseCeilingY, ceilingY - 1, defaultWallpaperId);

            // 1-block non-walkable plenum + unbreakable roof bedrock cap
            FillBox(chunk, x0, x1, z0, z1, ceilingY, ceilingY, defaultCeilingId);
            FillBox(chunk, x0, x1, z0, z1, ceilingY + 1, ceilingY + 1, 0);
            FillBox(chunk, x0, x1, z0, z1, ceilingY + 2, ceilingY + 2, defaultBedrockId);
        }

        for (int b = 0; b < brushes.Length; b++)
        {
            LandmarkBrush brush = brushes[b];
            if (brush == null) continue;

            int yMin, yMax;
            switch (brush.layer)
            {
                case LandmarkLayer.FullFreeHeight:
                    yMin = firstAirY;
                    yMax = ceilingY - 1;
                    break;
                case LandmarkLayer.FreeVolume:
                    yMin = firstAirY + brush.offset.y;
                    yMax = yMin + Mathf.Max(1, brush.size.y) - 1;
                    break;
                case LandmarkLayer.CeilingLayer:
                    yMin = yMax = ceilingY;
                    break;
                case LandmarkLayer.PlenumLayer:
                    yMin = yMax = ceilingY + 1;
                    break;
                default: // FloorLayer (supports negative offset.y & multi-block size.y for recessed 1-2 deep pools)
                    yMin = carpetLocalY + brush.offset.y;
                    yMax = yMin + Mathf.Max(1, brush.size.y) - 1;
                    break;
            }

            int repeatX = Mathf.Max(1, brush.repeat.x);
            int repeatZ = Mathf.Max(1, brush.repeat.y);
            int sizeX = Mathf.Max(1, brush.size.x);
            int sizeZ = Mathf.Max(1, brush.size.z);

            BakedMultiBlockCell[] mbCells = _multiBlockCells[b];
            for (int rx = 0; rx < repeatX; rx++)
            {
                for (int rz = 0; rz < repeatZ; rz++)
                {
                    int bx0 = roomOriginX + brush.offset.x + rx * brush.spacing.x;
                    int bz0 = roomOriginZ + brush.offset.z + rz * brush.spacing.y;

                    if (mbCells != null && mbCells.Length > 0)
                    {
                        byte rotY = _rotations[b];
                        for (int ci = 0; ci < mbCells.Length; ci++)
                        {
                            var cell = mbCells[ci];
                            Vector3Int ro = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(cell.Offset, rotY);
                            int cx = bx0 + ro.x;
                            int cy = yMin + ro.y;
                            int cz = bz0 + ro.z;
                            FillBox(chunk, cx, cx + 1, cz, cz + 1, cy, cy, cell.BlockId, rotY);
                        }
                    }
                    else
                    {
                        FillBox(chunk, bx0, bx0 + sizeX, bz0, bz0 + sizeZ, yMin, yMax, _blockIds[b], _rotations[b]);
                    }
                }
            }
        }
    }

    private void StampAccessCorridors(
        VoxelChunkData chunk, int roomOriginX, int roomOriginZ,
        int carpetLocalY, int firstAirY, int ceilingY,
        byte carpetId, byte ceilingId, byte lightId)
    {
        int corrW = Mathf.Clamp(accessCorridorWidth, 2, 4);
        int corrLen = Mathf.Max(1, accessCorridorLength);
        int cx0 = roomOriginX + (width - corrW) / 2;
        int cx1 = cx0 + corrW;
        int tunnelTopY = Mathf.Min(ceilingY - 1, firstAirY + 2); // 3 blocks tall doorway/tunnel

        // South stem: [roomOriginZ - corrLen, roomOriginZ)
        CarveTunnelBox(chunk, cx0, cx1, roomOriginZ - corrLen, roomOriginZ, carpetLocalY, firstAirY, tunnelTopY, ceilingY, carpetId, ceilingId, lightId);
        // North stem: [roomOriginZ + length, roomOriginZ + length + corrLen)
        CarveTunnelBox(chunk, cx0, cx1, roomOriginZ + length, roomOriginZ + length + corrLen, carpetLocalY, firstAirY, tunnelTopY, ceilingY, carpetId, ceilingId, lightId);

        // East-West T-crossbars at stem tips (36 blocks wide guarantees intersecting vertical corridors)
        int centerX = roomOriginX + width / 2;
        int crossX0 = centerX - 18;
        int crossX1 = centerX + 18;

        int southTipZ0 = roomOriginZ - corrLen;
        CarveTunnelBox(chunk, crossX0, crossX1, southTipZ0, southTipZ0 + corrW, carpetLocalY, firstAirY, tunnelTopY, ceilingY, carpetId, ceilingId, lightId);

        int northTipZ0 = roomOriginZ + length + corrLen - corrW;
        CarveTunnelBox(chunk, crossX0, crossX1, northTipZ0, northTipZ0 + corrW, carpetLocalY, firstAirY, tunnelTopY, ceilingY, carpetId, ceilingId, lightId);
    }

    private static void CarveTunnelBox(
        VoxelChunkData chunk, int x0, int x1, int z0, int z1,
        int carpetLocalY, int firstAirY, int tunnelTopY, int ceilingY,
        byte carpetId, byte ceilingId, byte lightId)
    {
        FillBox(chunk, x0, x1, z0, z1, carpetLocalY, carpetLocalY, carpetId);
        FillBox(chunk, x0, x1, z0, z1, firstAirY, tunnelTopY, 0);
        FillBox(chunk, x0, x1, z0, z1, ceilingY, ceilingY, ceilingId);

        // Periodic fluorescent lights down the approach tunnel
        int chunkMinX = chunk.WorldOriginX;
        int chunkMinZ = chunk.WorldOriginZ;
        int startX = Mathf.Max(x0, chunkMinX);
        int endX   = Mathf.Min(x1, chunkMinX + chunk.Width);
        int startZ = Mathf.Max(z0, chunkMinZ);
        int endZ   = Mathf.Min(z1, chunkMinZ + chunk.Width);
        if (ceilingY >= 0 && ceilingY < chunk.Height)
        {
            for (int wx = startX; wx < endX; wx++)
            {
                for (int wz = startZ; wz < endZ; wz++)
                {
                    int m = (wx + wz) % 6;
                    if (m < 0) m += 6;
                    if (m == 0)
                        chunk.SetBlock(wx - chunkMinX, ceilingY, wz - chunkMinZ, lightId);
                }
            }
        }
    }

    /// <summary>
    /// Evaluates whether (wx, wz) falls inside this landmark's footprint or its carved access corridors
    /// for map & editor preview visualization.
    /// </summary>
    public bool TryEvaluateMapCell(int roomOriginX, int roomOriginZ, int wx, int wz, out bool isWall, out bool isFloor, out bool isAccessCorridor)
    {
        isWall = false;
        isFloor = false;
        isAccessCorridor = false;

        int lx = wx - roomOriginX;
        int lz = wz - roomOriginZ;

        if (lx >= 0 && lx < width && lz >= 0 && lz < length)
        {
            if (brushes != null)
            {
                for (int i = 0; i < brushes.Length; i++)
                {
                    var b = brushes[i];
                    if (b == null || b.isDecorativeProp || (b.layer != LandmarkLayer.FullFreeHeight && b.layer != LandmarkLayer.FreeVolume))
                        continue;

                    int repX = Mathf.Max(1, b.repeat.x);
                    int repZ = Mathf.Max(1, b.repeat.y);
                    int sx = Mathf.Max(1, b.size.x);
                    int sz = Mathf.Max(1, b.size.z);

                    for (int rx = 0; rx < repX; rx++)
                    {
                        for (int rz = 0; rz < repZ; rz++)
                        {
                            int bx0 = b.offset.x + rx * b.spacing.x;
                            int bz0 = b.offset.y * 0 + b.offset.z + rz * b.spacing.y;
                            if (lx >= bx0 && lx < bx0 + sx && lz >= bz0 && lz < bz0 + sz)
                            {
                                bool solid = (_blockIds != null && i < _blockIds.Length)
                                    ? _blockIds[i] != 0
                                    : !ReferenceEquals(b.block, null);
                                isWall = solid;
                                isFloor = !solid;
                            }
                        }
                    }
                }
            }
            if (!isWall) isFloor = true;
            return true;
        }

        if (carveAccessCorridors && accessCorridorLength > 0)
        {
            int corrW = Mathf.Clamp(accessCorridorWidth, 2, 4);
            int corrLen = Mathf.Max(1, accessCorridorLength);
            int cx0 = roomOriginX + (width - corrW) / 2;
            int cx1 = cx0 + corrW;
            int centerX = roomOriginX + width / 2;
            int crossX0 = centerX - 18;
            int crossX1 = centerX + 18;

            bool inSouthStem = wx >= cx0 && wx < cx1 && wz >= roomOriginZ - corrLen && wz < roomOriginZ;
            bool inNorthStem = wx >= cx0 && wx < cx1 && wz >= roomOriginZ + length && wz < roomOriginZ + length + corrLen;
            bool inSouthCross = wx >= crossX0 && wx < crossX1 && wz >= roomOriginZ - corrLen && wz < roomOriginZ - corrLen + corrW;
            bool inNorthCross = wx >= crossX0 && wx < crossX1 && wz >= roomOriginZ + length + corrLen - corrW && wz < roomOriginZ + length + corrLen;

            if (inSouthStem || inNorthStem || inSouthCross || inNorthCross)
            {
                isAccessCorridor = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>Fills the part of [x0,x1) × [z0,z1) × [yMin,yMax] that falls inside this chunk.</summary>
    private static void FillBox(VoxelChunkData chunk, int x0, int x1, int z0, int z1, int yMin, int yMax, byte id, byte rotationY = 0)
    {
        int chunkMinX = chunk.WorldOriginX;
        int chunkMinZ = chunk.WorldOriginZ;

        int startX = Mathf.Max(x0, chunkMinX);
        int endX   = Mathf.Min(x1, chunkMinX + chunk.Width);
        int startZ = Mathf.Max(z0, chunkMinZ);
        int endZ   = Mathf.Min(z1, chunkMinZ + chunk.Width);
        if (startX >= endX || startZ >= endZ) return;

        int y0 = Mathf.Max(0, yMin);
        int y1 = Mathf.Min(chunk.Height - 1, yMax);

        for (int wx = startX; wx < endX; wx++)
        {
            for (int wz = startZ; wz < endZ; wz++)
            {
                for (int y = y0; y <= y1; y++)
                    chunk.SetBlock(wx - chunkMinX, y, wz - chunkMinZ, id, rotationY);
            }
        }
    }
}
