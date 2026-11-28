using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelAtlasArrayBuilder — Slices any 2D block atlas Texture2D (even when
//  isReadable = false or GPU-compressed) into a mipmapped Texture2DArray with
//  WrapMode.Repeat per slice.
//
//  Why this is essential for Greedy Meshing:
//    A greedy-merged 16×16 quad cannot wrap UVs inside a 2D atlas without
//    bleeding into neighbor tiles. With Texture2DArray, each tile is its own
//    independent layer with hardware repeat tiling, clean per-tile mipmaps,
//    and zero UV_INSET bleeding artifacts.
//
//  Tile Slice Mapping (matches VoxelBlockType / VoxelMeshBuilder convention):
//    sliceIndex = tile.y * atlasSize + tile.x
//    tile.y = 0 is the TOP row of the atlas image.
// ─────────────────────────────────────────────────────────────────────────────

public static class VoxelAtlasArrayBuilder
{
    private readonly struct CacheKey : System.IEquatable<CacheKey>
    {
        public readonly int TextureId;
        public readonly int AtlasSize;

        public CacheKey(Texture tex, int atlasSize)
        {
            TextureId = tex != null ? tex.GetInstanceID() : 0;
            AtlasSize = atlasSize;
        }

        public bool Equals(CacheKey other) => TextureId == other.TextureId && AtlasSize == other.AtlasSize;
        public override bool Equals(object obj) => obj is CacheKey k && Equals(k);
        public override int GetHashCode() => (TextureId * 397) ^ AtlasSize;
    }

    private static readonly Dictionary<CacheKey, Texture2DArray> _cache = new();

    public static Texture2DArray GetOrBuild(Texture sourceTexture, int atlasSize)
    {
        if (sourceTexture == null) return null;
        atlasSize = Mathf.Max(1, atlasSize);

        var key = new CacheKey(sourceTexture, atlasSize);
        if (_cache.TryGetValue(key, out Texture2DArray existing) && existing != null)
            return existing;

        Texture2DArray built = BuildFromAtlas(sourceTexture, atlasSize);
        if (built != null)
            _cache[key] = built;
        return built;
    }

    public static void DisposeAll()
    {
        foreach (var tex in _cache.Values)
        {
            if (tex != null) Object.Destroy(tex);
        }
        _cache.Clear();
    }

    private static Texture2DArray BuildFromAtlas(Texture source, int atlasSize)
    {
        int fullW = source.width;
        int fullH = source.height;
        int tileW = Mathf.Max(1, fullW / atlasSize);
        int tileH = Mathf.Max(1, fullH / atlasSize);
        int sliceCount = atlasSize * atlasSize;

        // GPU blit into temporary sRGB RenderTexture so non-readable / compressed textures read cleanly
        RenderTexture prevRT = RenderTexture.active;
        RenderTexture tempRT = RenderTexture.GetTemporary(
            fullW, fullH, 0,
            RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.sRGB);

        Texture2D readable = null;
        try
        {
            Graphics.Blit(source, tempRT);
            RenderTexture.active = tempRT;

            readable = new Texture2D(fullW, fullH, TextureFormat.RGBA32, mipChain: false, linear: false);
            readable.ReadPixels(new Rect(0, 0, fullW, fullH), 0, 0, recalculateMipMaps: false);
            readable.Apply(updateMipmaps: false, makeNoLongerReadable: false);

            Color32[] fullPixels = readable.GetPixels32();
            Color32[] slicePixels = new Color32[tileW * tileH];

            var texArray = new Texture2DArray(
                tileW, tileH, sliceCount,
                TextureFormat.RGBA32,
                mipChain: true,
                linear: false)
            {
                name       = $"{source.name}_Tex2DArray_{atlasSize}x{atlasSize}",
                filterMode = FilterMode.Point,
                wrapMode   = TextureWrapMode.Repeat,
                anisoLevel = 4
            };

            for (int row = 0; row < atlasSize; row++)
            {
                // row 0 = TOP row of the atlas (y in Unity Texture2D starts at bottom)
                int srcOriginY = (atlasSize - 1 - row) * tileH;

                for (int col = 0; col < atlasSize; col++)
                {
                    int srcOriginX = col * tileW;
                    int sliceIdx   = row * atlasSize + col;

                    for (int py = 0; py < tileH; py++)
                    {
                        int srcRowStart = (srcOriginY + py) * fullW + srcOriginX;
                        int dstRowStart = py * tileW;
                        System.Array.Copy(fullPixels, srcRowStart, slicePixels, dstRowStart, tileW);
                    }

                    texArray.SetPixels32(slicePixels, sliceIdx, 0);
                }
            }

            texArray.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return texArray;
        }
        finally
        {
            RenderTexture.active = prevRT;
            RenderTexture.ReleaseTemporary(tempRT);
            if (readable != null) Object.Destroy(readable);
        }
    }
}
