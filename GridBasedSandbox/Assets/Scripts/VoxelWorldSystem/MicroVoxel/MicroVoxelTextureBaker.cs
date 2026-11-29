using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelTextureBaker — Packs greedy-merged micro-voxel quad faces into a
//  single crisp point-filtered RGBA32 Texture2D atlas with a 1-texel extruded
//  gutter border per rectangle to eliminate UV bleeding at quad seams.
//  Pure runtime C# (no UnityEditor dependencies).
// ─────────────────────────────────────────────────────────────────────────────

public sealed class MicroVoxelBakedQuadRect
{
    public int       FaceDir;
    public int       Width;   // in micro-voxel texels (w)
    public int       Height;  // in micro-voxel texels (h)
    public int       TargetMeshIndex;
    public int       FirstVertexIndex; // index of the 4 quad vertices in TargetMesh's UV list
    public Color32[] Pixels;           // length Width * Height, index = dv * Width + du
}

public static class MicroVoxelTextureBaker
{
    private struct PackedSlot
    {
        public MicroVoxelBakedQuadRect Quad;
        public int X; // inner pixel X (after 1px gutter)
        public int Y; // inner pixel Y (after 1px gutter)
    }

    /// <summary>
    /// Packs all <paramref name="quads"/> into a smallest power-of-two square Texture2D
    /// (FilterMode.Point, no mipmaps, 1px extruded gutter) and writes exact UVs into
    /// <paramref name="meshUvLists"/>[quad.TargetMeshIndex].
    /// </summary>
    public static Texture2D BakeAtlas(
        List<MicroVoxelBakedQuadRect> quads,
        IList<List<Vector2>> meshUvLists,
        out int atlasSize)
    {
        atlasSize = 16;
        if (quads == null || quads.Count == 0)
        {
            var empty = CreatePointTexture(16);
            var fill  = new Color32[16 * 16];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(255, 255, 255, 255);
            empty.SetPixels32(fill);
            empty.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return empty;
        }

        // Sort tallest-first (then widest-first) for compact shelf packing
        var sorted = new List<MicroVoxelBakedQuadRect>(quads);
        sorted.Sort((a, b) =>
        {
            int cmp = b.Height.CompareTo(a.Height);
            return cmp != 0 ? cmp : b.Width.CompareTo(a.Width);
        });

        // Estimate lower-bound power-of-two atlas size
        long totalArea = 0;
        int maxDim = 16;
        for (int i = 0; i < sorted.Count; i++)
        {
            int pw = sorted[i].Width + 2;
            int ph = sorted[i].Height + 2;
            totalArea += (long)pw * ph;
            if (pw > maxDim) maxDim = pw;
            if (ph > maxDim) maxDim = ph;
        }

        int size = NextPowerOfTwo(Mathf.Max(maxDim, Mathf.CeilToInt(Mathf.Sqrt(totalArea))));
        var placed = new List<PackedSlot>(sorted.Count);

        while (size <= 4096)
        {
            if (TryShelfPack(sorted, size, placed))
                break;
            size <<= 1;
        }

        atlasSize = size;
        var pixels = new Color32[size * size];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new Color32(0, 0, 0, 255);

        float invSize = 1f / size;

        for (int i = 0; i < placed.Count; i++)
        {
            PackedSlot slot = placed[i];
            MicroVoxelBakedQuadRect q = slot.Quad;
            int w = q.Width;
            int h = q.Height;
            int ox = slot.X;
            int oy = slot.Y;

            // 1. Copy interior texels
            for (int dv = 0; dv < h; dv++)
            {
                int dstRow = (oy + dv) * size + ox;
                int srcRow = dv * w;
                for (int du = 0; du < w; du++)
                    pixels[dstRow + du] = q.Pixels[srcRow + du];
            }

            // 2. Extrude 1px gutter border around all 4 edges + 4 corners (eliminates seam bleed!)
            for (int du = 0; du < w; du++)
            {
                pixels[(oy - 1) * size + (ox + du)] = q.Pixels[du];                     // bottom edge
                pixels[(oy + h) * size + (ox + du)] = q.Pixels[(h - 1) * w + du];       // top edge
            }
            for (int dv = 0; dv < h; dv++)
            {
                pixels[(oy + dv) * size + (ox - 1)] = q.Pixels[dv * w];                 // left edge
                pixels[(oy + dv) * size + (ox + w)] = q.Pixels[dv * w + (w - 1)];       // right edge
            }
            pixels[(oy - 1) * size + (ox - 1)] = q.Pixels[0];                           // BL corner
            pixels[(oy - 1) * size + (ox + w)] = q.Pixels[w - 1];                       // BR corner
            pixels[(oy + h) * size + (ox - 1)] = q.Pixels[(h - 1) * w];                 // TL corner
            pixels[(oy + h) * size + (ox + w)] = q.Pixels[(h - 1) * w + (w - 1)];       // TR corner

            // 3. Write exact UV corners matching MicroVoxelMeshCompiler.ComputeQuadPositions vertex order
            float u0 = ox * invSize;
            float u1 = (ox + w) * invSize;
            float v0 = oy * invSize;
            float v1 = (oy + h) * invSize;

            List<Vector2> uvList = meshUvLists[q.TargetMeshIndex];
            int vi = q.FirstVertexIndex;

            switch (q.FaceDir)
            {
                case 0: // +Y: p0=(0,0), p1=(0,h), p2=(w,h), p3=(w,0)
                    uvList[vi + 0] = new Vector2(u0, v0);
                    uvList[vi + 1] = new Vector2(u0, v1);
                    uvList[vi + 2] = new Vector2(u1, v1);
                    uvList[vi + 3] = new Vector2(u1, v0);
                    break;
                case 3: // -Z: p0=(w,0), p1=(0,0), p2=(0,h), p3=(w,h)
                case 5: // +X: p0=(w,0), p1=(0,0), p2=(0,h), p3=(w,h)
                    uvList[vi + 0] = new Vector2(u1, v0);
                    uvList[vi + 1] = new Vector2(u0, v0);
                    uvList[vi + 2] = new Vector2(u0, v1);
                    uvList[vi + 3] = new Vector2(u1, v1);
                    break;
                default: // 1 (-Y), 2 (+Z), 4 (-X): p0=(0,0), p1=(w,0), p2=(w,h), p3=(0,h)
                    uvList[vi + 0] = new Vector2(u0, v0);
                    uvList[vi + 1] = new Vector2(u1, v0);
                    uvList[vi + 2] = new Vector2(u1, v1);
                    uvList[vi + 3] = new Vector2(u0, v1);
                    break;
            }
        }

        Texture2D tex = CreatePointTexture(size);
        tex.SetPixels32(pixels);
        tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
        return tex;
    }

    private static bool TryShelfPack(List<MicroVoxelBakedQuadRect> sorted, int atlasSize, List<PackedSlot> output)
    {
        output.Clear();
        int cursorX = 0;
        int cursorY = 0;
        int shelfHeight = 0;

        for (int i = 0; i < sorted.Count; i++)
        {
            var q = sorted[i];
            int pw = q.Width + 2;
            int ph = q.Height + 2;

            if (pw > atlasSize || ph > atlasSize)
                return false;

            if (cursorX + pw > atlasSize)
            {
                cursorX = 0;
                cursorY += shelfHeight;
                shelfHeight = 0;
            }

            if (cursorY + ph > atlasSize)
                return false;

            output.Add(new PackedSlot
            {
                Quad = q,
                X    = cursorX + 1,
                Y    = cursorY + 1
            });

            cursorX += pw;
            if (ph > shelfHeight) shelfHeight = ph;
        }

        return true;
    }

    private static Texture2D CreatePointTexture(int size)
    {
        return new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: false)
        {
            name       = "MicroVoxelAtlas",
            filterMode = FilterMode.Point,
            wrapMode   = TextureWrapMode.Clamp,
            anisoLevel = 0
        };
    }

    private static int NextPowerOfTwo(int v)
    {
        int p = 16;
        while (p < v && p < 4096) p <<= 1;
        return p;
    }
}
