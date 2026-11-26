using System;

// ─────────────────────────────────────────────────────────────────────────────
//  ProceduralTextureNoise — Deterministic, seamlessly wrapping 2D noise &
//  hashing primitives for tileable voxel textures.
// ─────────────────────────────────────────────────────────────────────────────

public static class ProceduralTextureNoise
{
    public static float Hash01(int seed, int x, int y, int salt = 0)
    {
        unchecked
        {
            int h = seed * 374761393;
            h ^= x * 668265263;
            h ^= y * 2147483647;
            h ^= salt * 1274126177;
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFF) / 65536f;
        }
    }

    /// <summary>
    /// Seamless 2D periodic value noise over [0, width) × [0, height).
    /// Guaranteed to wrap identically at x=0/width and y=0/height.
    /// </summary>
    public static float SeamlessValueNoise(int x, int y, int width, int height, int cellSize, int seed, int salt = 0)
    {
        int cs = Math.Max(1, cellSize);
        int gxCount = Math.Max(1, width / cs);
        int gyCount = Math.Max(1, height / cs);

        float fx = (float)Mod(x, width) / cs;
        float fy = (float)Mod(y, height) / cs;

        int ix0 = (int)Math.Floor(fx) % gxCount;
        int iy0 = (int)Math.Floor(fy) % gyCount;
        int ix1 = (ix0 + 1) % gxCount;
        int iy1 = (iy0 + 1) % gyCount;

        float tx = Smoothstep(fx - (float)Math.Floor(fx));
        float ty = Smoothstep(fy - (float)Math.Floor(fy));

        float v00 = Hash01(seed, ix0, iy0, salt);
        float v10 = Hash01(seed, ix1, iy0, salt);
        float v01 = Hash01(seed, ix0, iy1, salt);
        float v11 = Hash01(seed, ix1, iy1, salt);

        float a = v00 + (v10 - v00) * tx;
        float b = v01 + (v11 - v01) * tx;
        return a + (b - a) * ty;
    }

    /// <summary>
    /// Multi-octave seamless FBM in [0, 1].
    /// </summary>
    public static float SeamlessFbm(int x, int y, int width, int height, int baseCellSize, int octaves, int seed, int salt = 0)
    {
        float sum = 0f;
        float amp = 1f;
        float norm = 0f;
        int cs = Math.Max(1, baseCellSize);

        for (int o = 0; o < octaves; o++)
        {
            sum += SeamlessValueNoise(x, y, width, height, cs, seed, salt + o * 97) * amp;
            norm += amp;
            amp *= 0.5f;
            cs = Math.Max(1, cs / 2);
        }

        return norm > 0f ? sum / norm : 0.5f;
    }

    /// <summary>
    /// Toroidally wrapped cellular distance blotch mask in [0, 1] (1 = center of blotch, 0 = far away).
    /// Ideal for organic damp carpet stains and water damage.
    /// </summary>
    public static float SeamlessBlotch(int x, int y, int width, int height, int cellCount, int seed, int salt = 0)
    {
        int n = Math.Max(1, cellCount);
        float fx = (float)Mod(x, width) / width * n;
        float fy = (float)Mod(y, height) / height * n;

        int cx = (int)Math.Floor(fx);
        int cy = (int)Math.Floor(fy);
        float minDistSq = 999f;

        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int nx = Mod(cx + dx, n);
            int ny = Mod(cy + dy, n);
            float px = cx + dx + 0.15f + 0.70f * Hash01(seed, nx, ny, salt + 1);
            float py = cy + dy + 0.15f + 0.70f * Hash01(seed, nx, ny, salt + 2);
            float ddx = fx - px;
            float ddy = fy - py;
            float d2 = ddx * ddx + ddy * ddy;
            if (d2 < minDistSq) minDistSq = d2;
        }

        float dist = (float)Math.Sqrt(minDistSq);
        return Clamp01(1f - dist * 1.35f);
    }

    public static float Smoothstep(float t) => t * t * (3f - 2f * t);
    public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    private static int Mod(int v, int m)
    {
        int r = v % m;
        return r < 0 ? r + m : r;
    }
}
