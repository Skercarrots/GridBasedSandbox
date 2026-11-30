using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BurstBlockMeta — Unmanaged 256-entry block metadata table baked once from
//  VoxelBlockRegistry for zero-overhead Burst Jobs (meshing, LOD, lighting).
// ─────────────────────────────────────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential)]
public struct BurstBlockMeta
{
    public const byte FLAG_EXISTS      = 1 << 0;
    public const byte FLAG_SOLID       = 1 << 1;
    public const byte FLAG_TRANSPARENT = 1 << 2;
    public const byte FLAG_EMISSIVE    = 1 << 3;
    public const byte FLAG_CUSTOM_MESH      = 1 << 4;
    public const byte FLAG_CUTOUT           = 1 << 5;
    public const byte FLAG_CASTS_CONTACT_AO = 1 << 6;

    public byte    Flags;
    public byte    LightEmission;
    public byte    LightR;
    public byte    LightG;
    public byte    LightB;
    public byte    TileTop;
    public byte    TileBottom;
    public byte    TileFront;
    public byte    TileBack;
    public byte    TileLeft;
    public byte    TileRight;
    /// <summary>6-bit mask of 100% solid outer faces (+Y,-Y,+Z,-Z,-X,+X). Repurposes previous _pad byte (0 struct size growth).</summary>
    public byte    FaceOcclusionMask;
    public Color32 VertexColor;

    public bool Exists        { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_EXISTS) != 0; }
    public bool IsSolid       { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_SOLID) != 0; }
    public bool IsTransparent { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_TRANSPARENT) != 0; }
    public bool IsEmissive    { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_EMISSIVE) != 0; }
    public bool IsCustomMesh   { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_CUSTOM_MESH) != 0; }
    public bool IsCutout       { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_CUTOUT) != 0; }
    public bool CastsContactAO { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Flags & FLAG_CASTS_CONTACT_AO) != 0; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte RotateOcclusionMaskY(byte mask, byte rotY)
    {
        int r = rotY & 3;
        if (r == 0 || mask == 0 || mask == 0x3F) return mask;

        byte outMask = (byte)(mask & 0x03);
        int b2 = (mask >> 2) & 1; // +Z
        int b3 = (mask >> 3) & 1; // -Z
        int b4 = (mask >> 4) & 1; // -X
        int b5 = (mask >> 5) & 1; // +X

        if (r == 1)      outMask |= (byte)((b2 << 5) | (b5 << 3) | (b3 << 4) | (b4 << 2));
        else if (r == 2) outMask |= (byte)((b2 << 3) | (b3 << 2) | (b4 << 5) | (b5 << 4));
        else             outMask |= (byte)((b2 << 4) | (b4 << 3) | (b3 << 5) | (b5 << 2));
        return outMask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetTileSlice(int face)
    {
        return face switch
        {
            0 => TileTop,
            1 => TileBottom,
            2 => TileFront,
            3 => TileBack,
            4 => TileLeft,
            _ => TileRight
        };
    }

    public static NativeArray<BurstBlockMeta> BakeFromRegistry(VoxelBlockRegistry registry, int atlasSize, Allocator allocator)
    {
        var table = new NativeArray<BurstBlockMeta>(256, allocator);
        if (registry == null) return table;

        atlasSize = math.max(1, atlasSize);
        BlockRenderMeta[] managed = registry.FastMetaTable;
        for (int i = 0; i < 256; i++)
        {
            ref readonly BlockRenderMeta m = ref managed[i];
            if (!m.Exists) continue;

            byte flags = FLAG_EXISTS;
            if (m.IsSolid)       flags |= FLAG_SOLID;
            if (m.IsTransparent) flags |= FLAG_TRANSPARENT;
            if (m.IsEmissive)    flags |= FLAG_EMISSIVE;
            if (m.IsCustomMesh)   flags |= FLAG_CUSTOM_MESH;
            if (m.IsCutout)       flags |= FLAG_CUTOUT;
            if (m.CastsContactAO) flags |= FLAG_CASTS_CONTACT_AO;

            table[i] = new BurstBlockMeta
            {
                Flags             = flags,
                LightEmission     = m.LightEmission,
                LightR            = m.LightR,
                LightG            = m.LightG,
                LightB            = m.LightB,
                TileTop           = ToSlice(m.GetTileForFace(0, atlasSize), atlasSize),
                TileBottom        = ToSlice(m.GetTileForFace(1, atlasSize), atlasSize),
                TileFront         = ToSlice(m.GetTileForFace(2, atlasSize), atlasSize),
                TileBack          = ToSlice(m.GetTileForFace(3, atlasSize), atlasSize),
                TileLeft          = ToSlice(m.GetTileForFace(4, atlasSize), atlasSize),
                TileRight         = ToSlice(m.GetTileForFace(5, atlasSize), atlasSize),
                FaceOcclusionMask = m.FaceOcclusionMask,
                VertexColor       = (Color32)m.VertexColor
            };
        }

        return table;
    }

    private static byte ToSlice(Vector2Int tile, int atlasSize)
    {
        int col = math.clamp(tile.x, 0, atlasSize - 1);
        int row = math.clamp(tile.y, 0, atlasSize - 1);
        int slice = row * atlasSize + col;
        return (byte)math.clamp(slice, 0, 255);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelPackedVertex — 16-byte cache-aligned vertex (4× smaller than 64B).
//  4 vertices (1 quad) = 64 bytes = 1 single GPU cache line.
//  UVs and normals are computed in the vertex shader (zero UV/normal bytes).
// ─────────────────────────────────────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential)]
public struct VoxelPackedVertex
{
    // Float16x4: x, y, z in [0..16] (exact 1/8th step for 0.875 water), w = faceDir + ao*8 + isEmissive*32
    public half4   PosAndFlags;
    // UNorm8x4: full 24-bit RGB placeholder/biome tint
    public Color32 Color;
    // UInt32: bits 0..7 = tileSlice, 8..11 = lightR, 12..15 = lightG, 16..19 = lightB
    public uint    PackedMeta;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VoxelPackedVertex Pack(
        float x, float y, float z,
        int faceDir, int ao, bool isEmissive,
        byte tileSlice, Color32 color,
        int lightR, int lightG, int lightB)
    {
        int wBits = (faceDir & 7) | ((ao & 3) << 3) | (isEmissive ? 32 : 0);
        uint meta = (uint)tileSlice
                  | ((uint)(lightR & 15) << 8)
                  | ((uint)(lightG & 15) << 12)
                  | ((uint)(lightB & 15) << 16);

        return new VoxelPackedVertex
        {
            PosAndFlags = new half4((half)x, (half)y, (half)z, (half)wBits),
            Color       = color,
            PackedMeta  = meta
        };
    }
}
