using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelChunkData  — Pure data container for one chunk column.
//  NO MonoBehaviour. Safe to construct and populate on background threads.
//
//  Memory Layout (Flat 1D, Y-contiguous):
//    _blocks[(lx * Width + lz) * Height + ly]
//    Because vertical column scans (generation, cave carving, meshing, surface
//    queries) iterate ly innermost, Y-contiguous layout streams sequentially
//    through L1 cache lines and eliminates CLR 3D multi-dim array overhead.
//
//  Section Occupancy & Light Emitter Tracking:
//    • _sectionHasBlocks tracks per-16-block vertical occupancy so meshing
//      skips empty sky sections completely.
//    • _emissiveState caches whether this chunk contains any light-emitting
//      blocks (computed off-thread after Generate), eliminating redundant
//      full-column scans on Overworld chunks during meshing.
// ─────────────────────────────────────────────────────────────────────────────

public class VoxelChunkData
{
    public const int SECTION_HEIGHT = 16;

    // ── Public identity ───────────────────────────────────────────────────────
    public readonly Vector2Int ChunkCoord;   // (cx, cz) in chunk-space
    public readonly int        Width;
    public readonly int        Height;

    // ── Raw block storage (flat 1D, Y innermost) ──────────────────────────────
    private readonly byte[] _blocks;
    private readonly bool[] _sectionHasBlocks;
    // Uniform-section shortcut: 255 = mixed, 0 = all Air, 1..254 = single uniform block ID
    private readonly byte[] _sectionUniformBlock;

    // Sparse per-block 4-way Y-rotation table (0..3 -> 0°/90°/180°/270°).
    // Remains null (zero bytes allocated) for chunks containing only standard unrotated terrain!
    private readonly object _rotLock = new();
    private Dictionary<int, byte> _blockRotations;

    // Incremented on block edits so async mesh jobs can detect stale snapshots.
    private volatile int _version;

    // -1 = unknown, 0 = verified no light-emitting blocks, 1 = contains light emitter(s).
    private volatile int _emissiveState = -1;
    private volatile uint _emissiveSectionMask;

    // Bitmask of sections dirty for incremental subchunk remeshing
    public uint DirtySectionMask { get; set; } = uint.MaxValue;

    // ── Dirty flag — set when blocks change so the renderer knows to rebuild ──
    public bool IsDirty { get; set; } = true;

    public int Version => _version;

    /// <summary>Direct access to flat Y-contiguous storage: index = (lx * Width + lz) * Height + ly.</summary>
    public byte[] RawBlocks => _blocks;

    /// <summary>True if at least one block in this chunk has a non-zero 4-way Y-rotation (1..3).</summary>
    public bool HasBlockRotations
    {
        get
        {
            if (_blockRotations == null) return false;
            lock (_rotLock) return _blockRotations.Count > 0;
        }
    }

    /// <summary>Returns the 4-way Y-rotation (0..3) of the block at local (lx, ly, lz), or 0 if unrotated.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetBlockRotation(int lx, int ly, int lz)
    {
        if (_blockRotations == null) return 0;
        if ((uint)lx >= (uint)Width || (uint)ly >= (uint)Height || (uint)lz >= (uint)Width)
            return 0;
        int idx = (lx * Width + lz) * Height + ly;
        lock (_rotLock)
            return _blockRotations.TryGetValue(idx, out byte r) ? r : (byte)0;
    }

    // ── Constructor ───────────────────────────────────────────────────────────
    public VoxelChunkData(Vector2Int coord, int width, int height)
    {
        ChunkCoord = coord;
        Width      = width;
        Height     = height;
        _blocks    = new byte[width * width * height];

        int sectionCount = (height + SECTION_HEIGHT - 1) / SECTION_HEIGHT;
        _sectionHasBlocks    = new bool[sectionCount];
        _sectionUniformBlock = new byte[sectionCount];
    }

    // ── Block accessors ───────────────────────────────────────────────────────

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetColumnOffset(int lx, int lz) => (lx * Width + lz) * Height;

    /// <summary>Unchecked fast read for validated local coordinates.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetBlockUnchecked(int lx, int ly, int lz)
        => _blocks[(lx * Width + lz) * Height + ly];

    /// <summary>Returns the block id at local (x, y, z). Returns 0 (Air) for out-of-bounds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetBlock(int lx, int ly, int lz)
    {
        if ((uint)lx >= (uint)Width || (uint)ly >= (uint)Height || (uint)lz >= (uint)Width)
            return 0;
        return _blocks[(lx * Width + lz) * Height + ly];
    }

    /// <summary>Sets the block id at local (lx, ly, lz) (unrotated) and marks the chunk dirty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetBlock(int lx, int ly, int lz, byte id)
        => SetBlock(lx, ly, lz, id, 0);

    /// <summary>Sets the block id and optional 4-way Y-rotation (0..3) at local (lx, ly, lz) and marks the chunk dirty.</summary>
    public void SetBlock(int lx, int ly, int lz, byte id, byte rotationY)
    {
        if ((uint)lx >= (uint)Width || (uint)ly >= (uint)Height || (uint)lz >= (uint)Width)
            return;

        int idx = (lx * Width + lz) * Height + ly;
        byte prev = _blocks[idx];
        byte normRot = id == 0 ? (byte)0 : (byte)(rotationY & 3);
        byte prevRot = GetBlockRotation(lx, ly, lz);

        if (prev == id && prevRot == normRot) return;

        _blocks[idx] = id;
        if (normRot != 0)
        {
            lock (_rotLock)
            {
                _blockRotations ??= new Dictionary<int, byte>(8);
                _blockRotations[idx] = normRot;
            }
        }
        else if (_blockRotations != null)
        {
            lock (_rotLock) _blockRotations.Remove(idx);
        }

        IsDirty = true;
        _version++;

        int sec = ly >> 4;
        _sectionUniformBlock[sec] = 255; // mixed
        if (sec < 32)
            DirtySectionMask |= (1u << sec);

        if (id != 0)
        {
            _sectionHasBlocks[sec] = true;
            _emissiveState = -1; // may have introduced an emitter
        }
        else if (_emissiveState == 1)
        {
            _emissiveState = -1; // may have removed the last emitter
        }
    }

    // ── Coordinate helpers ────────────────────────────────────────────────────

    /// <summary>World block X origin of this chunk.</summary>
    public int WorldOriginX => ChunkCoord.x * Width;

    /// <summary>World block Z origin of this chunk.</summary>
    public int WorldOriginZ => ChunkCoord.y * Width;

    /// <summary>Converts a world block position to a local position within this chunk.
    /// Does NOT validate bounds — caller must check IsInBounds separately if needed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3Int WorldToLocal(int wx, int wy, int wz, int minHeight)
    {
        return new Vector3Int(wx - WorldOriginX, wy - minHeight, wz - WorldOriginZ);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsInBounds(int lx, int ly, int lz)
        => (uint)lx < (uint)Width
        && (uint)ly < (uint)Height
        && (uint)lz < (uint)Width;

    // ── Bulk fill (used by terrain generator) ────────────────────────────────

    /// <summary>Fills the entire chunk with a single block id (e.g. 0 to clear).</summary>
    public void Fill(byte id)
    {
        Array.Fill(_blocks, id);
        if (_blockRotations != null)
        {
            lock (_rotLock) _blockRotations.Clear();
        }
        bool nonAir = id != 0;
        byte uniform = id == 255 ? (byte)255 : id;
        for (int s = 0; s < _sectionHasBlocks.Length; s++)
        {
            _sectionHasBlocks[s] = nonAir;
            _sectionUniformBlock[s] = uniform;
        }

        _emissiveState = nonAir ? -1 : 0;
        _emissiveSectionMask = 0u;
        DirtySectionMask = uint.MaxValue;
        _version++;
        IsDirty = true;
    }

    // ── Section occupancy, uniform-section & light-emitter cache ─────────────

    public int SectionCount => _sectionHasBlocks.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SectionHasBlocks(int sectionIndex)
        => (uint)sectionIndex < (uint)_sectionHasBlocks.Length && _sectionHasBlocks[sectionIndex];

    /// <summary>Returns 0 if all air, 1..254 if uniform single block, or 255 if mixed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetSectionUniformBlock(int sectionIndex)
        => (uint)sectionIndex < (uint)_sectionUniformBlock.Length ? _sectionUniformBlock[sectionIndex] : (byte)0;

    /// <summary>True if the given vertical 16-block section is completely uniform with a solid opaque block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSectionUniformSolid(int sectionIndex, bool[] solidTable)
    {
        if ((uint)sectionIndex >= (uint)_sectionUniformBlock.Length) return false;
        byte u = _sectionUniformBlock[sectionIndex];
        return u > 0 && u < 255 && solidTable != null && solidTable[u];
    }

    /// <summary>Full rescan of every section's occupancy and uniform-block flags.</summary>
    public void RecomputeSectionOccupancy()
    {
        int sectionCount = _sectionHasBlocks.Length;
        int w = Width;
        int h = Height;
        byte[] blocks = _blocks;
        int colCount = w * w;

        for (int s = 0; s < sectionCount; s++)
        {
            int y0 = s * SECTION_HEIGHT;
            int y1 = y0 + SECTION_HEIGHT;
            if (y1 > h) y1 = h;

            byte first = blocks[y0];
            bool uniform = true;
            bool hasNonAir = first != 0;

            for (int col = 0; col < colCount; col++)
            {
                int colBase = col * h;
                for (int ly = y0; ly < y1; ly++)
                {
                    byte b = blocks[colBase + ly];
                    if (b != 0) hasNonAir = true;
                    if (b != first) uniform = false;
                }
            }

            _sectionHasBlocks[s] = hasNonAir;
            _sectionUniformBlock[s] = !hasNonAir ? (byte)0 : (uniform && first < 255 ? first : (byte)255);
        }
    }

    /// <summary>Copies flat native block buffer produced by a Burst generator directly into this chunk.</summary>
    public void CopyFromNative(Unity.Collections.NativeArray<byte> srcBlocks, int count)
    {
        Unity.Collections.NativeArray<byte>.Copy(srcBlocks, 0, _blocks, 0, count);
        if (_blockRotations != null)
        {
            lock (_rotLock) _blockRotations.Clear();
        }
        RecomputeSectionOccupancy();
        DirtySectionMask = uint.MaxValue;
        _emissiveState = -1;
        _version++;
        IsDirty = true;
    }

    public bool SectionHasLightEmitters(int sectionIndex, VoxelBlockRegistry registry)
    {
        if (!HasLightEmitters(registry)) return false;
        if ((uint)sectionIndex >= 32u) return true;
        return (_emissiveSectionMask & (1u << sectionIndex)) != 0u;
    }

    /// <summary>
    /// Returns true if this chunk contains at least one block with lightEmission > 0.
    /// Result is cached until a block edit invalidates it; call from worker thread right
    /// after Generate() so main-thread/mesh checks are O(1).
    /// </summary>
    public bool HasLightEmitters(VoxelBlockRegistry registry)
    {
        if (registry == null || !registry.HasEmissiveBlocks)
            return false;

        int cached = _emissiveState;
        if (cached >= 0)
            return cached == 1;

        byte[] emissionTable = registry.LightEmissionTable;
        int w = Width;
        int h = Height;
        int sectionCount = _sectionHasBlocks.Length;
        byte[] blocks = _blocks;
        int colCount = w * w;

        bool found = false;
        uint secMask = 0u;
        for (int s = 0; s < sectionCount; s++)
        {
            if (!_sectionHasBlocks[s]) continue;
            byte u = _sectionUniformBlock[s];
            if (u > 0 && u < 255)
            {
                if (emissionTable[u] > 0)
                {
                    found = true;
                    if (s < 32) secMask |= (1u << s);
                }
                continue;
            }

            int y0 = s * SECTION_HEIGHT;
            int y1 = y0 + SECTION_HEIGHT;
            if (y1 > h) y1 = h;

            bool secFound = false;
            for (int col = 0; col < colCount && !secFound; col++)
            {
                int colBase = col * h;
                for (int ly = y0; ly < y1; ly++)
                {
                    byte bid = blocks[colBase + ly];
                    if (bid != 0 && emissionTable[bid] > 0)
                    {
                        secFound = true;
                        break;
                    }
                }
            }

            if (secFound)
            {
                found = true;
                if (s < 32) secMask |= (1u << s);
            }
        }

        _emissiveSectionMask = secMask;
        _emissiveState = found ? 1 : 0;
        return found;
    }

    /// <summary>Pre-computes the cached light-emitter flag (intended for background generation threads).</summary>
    public void PrecomputeLightEmitterFlag(VoxelBlockRegistry registry)
    {
        _emissiveState = -1;
        _ = HasLightEmitters(registry);
    }
}
