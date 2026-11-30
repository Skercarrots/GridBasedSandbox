using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelMultiBlockTemplate — Pure runtime ScriptableObject defining a
//  multi-cell micro-voxel assembly (e.g. 2×1×1 office desk, 1×2×1 vending
//  machine, 2×2×1 shelving unit) sliced into synchronized 1×1×1 VoxelBlockTypes.
//
//  Provides exact 4-way Y-rotation offset math matching
//  MicroVoxelWorldBlockCache.RotateBlockLocalPosY and StructureData.Rotate90
//  for seamless sub-block alignment across rotations and chunk borders.
// ─────────────────────────────────────────────────────────────────────────────

[Serializable]
public struct MultiBlockCellEntry
{
    [Tooltip("Cell offset relative to the assembly origin (0,0,0) in unrotated (rotY=0) space.")]
    public Vector3Int     localOffset;

    [Tooltip("Sliced 1×1×1 VoxelBlockType occupying this cell.")]
    public VoxelBlockType blockType;

    [Tooltip("Cached numeric blockId (synced during export / BakeCells).")]
    public byte           blockId;
}

/// <summary>Thread-safe plain-value snapshot of one multi-block cell for worker-thread world generation.</summary>
public readonly struct BakedMultiBlockCell
{
    public readonly int  OffsetX;
    public readonly int  OffsetY;
    public readonly int  OffsetZ;
    public readonly byte BlockId;

    public BakedMultiBlockCell(int ox, int oy, int oz, byte blockId)
    {
        OffsetX = ox;
        OffsetY = oy;
        OffsetZ = oz;
        BlockId = blockId;
    }

    public Vector3Int Offset => new Vector3Int(OffsetX, OffsetY, OffsetZ);
}

[CreateAssetMenu(fileName = "MultiBlock_New", menuName = "VoxelWorld/Micro-Voxel Multi-Block Template")]
public class MicroVoxelMultiBlockTemplate : ScriptableObject
{
    [Header("Assembly Metadata")]
    public string     assemblyName         = "MultiBlock";
    public Vector3Int gridSize             = Vector3Int.one;
    public Vector3Int anchorOffset         = Vector3Int.zero;
    public bool       supports4WayRotation = true;

    [Header("Sliced Sub-Block Cells")]
    public List<MultiBlockCellEntry> cells = new();

    [Header("Linked Generated Assets")]
    public VoxelStructureTemplate linkedStructureTemplate;
    public ItemData               linkedItemData;

    /// <summary>
    /// Rotates a discrete integer cell offset clockwise around +Y by rotY × 90°,
    /// matching MicroVoxelWorldBlockCache.RotateBlockLocalPosY so sub-block seams
    /// align seamlessly across all 4 cardinal orientations:
    ///   rotY=0: ( dx, dy,  dz)
    ///   rotY=1: ( dz, dy, -dx)
    ///   rotY=2: (-dx, dy, -dz)
    ///   rotY=3: (-dz, dy,  dx)
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3Int RotateCellOffsetY(Vector3Int offset, int rotY)
    {
        return (rotY & 3) switch
        {
            1 => new Vector3Int( offset.z, offset.y, -offset.x),
            2 => new Vector3Int(-offset.x, offset.y, -offset.z),
            3 => new Vector3Int(-offset.z, offset.y,  offset.x),
            _ => offset
        };
    }

    /// <summary>
    /// Returns the primary anchor cell's blockId (localOffset == anchorOffset, or first valid cell).
    /// </summary>
    public byte GetPrimaryBlockId()
    {
        if (cells == null || cells.Count == 0) return 0;
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].localOffset == anchorOffset)
                return cells[i].blockType != null ? cells[i].blockType.blockId : cells[i].blockId;
        }
        return cells[0].blockType != null ? cells[0].blockType.blockId : cells[0].blockId;
    }

    /// <summary>Maximum horizontal extent from origin in any cardinal direction (used for chunk-border padding).</summary>
    public int MaxHorizontalReach()
    {
        if (cells == null || cells.Count == 0) return 0;
        int maxR = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            var o = cells[i].localOffset;
            int r = Mathf.Max(Mathf.Abs(o.x), Mathf.Abs(o.z));
            if (r > maxR) maxR = r;
        }
        return maxR;
    }

    /// <summary>Bakes a thread-safe plain-value array of valid cells. Call on main thread during Prepare().</summary>
    public BakedMultiBlockCell[] BakeCells()
    {
        if (cells == null || cells.Count == 0) return Array.Empty<BakedMultiBlockCell>();
        var list = new List<BakedMultiBlockCell>(cells.Count);
        for (int i = 0; i < cells.Count; i++)
        {
            var e = cells[i];
            byte id = e.blockType != null ? e.blockType.blockId : e.blockId;
            if (id == 0) continue;
            list.Add(new BakedMultiBlockCell(e.localOffset.x, e.localOffset.y, e.localOffset.z, id));
        }
        return list.ToArray();
    }
}
