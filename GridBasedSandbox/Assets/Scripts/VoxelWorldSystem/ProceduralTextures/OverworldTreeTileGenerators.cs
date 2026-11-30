using System;

// ─────────────────────────────────────────────────────────────────────────────
//  OverworldTreeTileGenerators — Deterministic pixel-art procedural tile
//  generators for Overworld logs (vertical bark + concentric cut growth rings)
//  and cutout foliage leaves (Oak, Pine/Spruce, and Birch).
//
//  Designed for crisp 16×16 Overworld texel cohesion (matching Stone, Dirt,
//  Grass, Sand, Water in Block Atlast.png) while scaling cleanly to 32×32 and
//  64×64 previews in ProceduralTextureLabWindow.
//
//  CUTOUT MIPMAP SAFETY:
//  Every transparent pixel (A == 0) stores deep foliage interior RGB rather
//  than black (0,0,0) or white (255,255,255) so Texture2DArray mipmaps never
//  develop dark or bright halo fringes at mid/far distances.
// ─────────────────────────────────────────────────────────────────────────────

internal static class OverworldTreeTileHelpers
{
    public static int Mod(int v, int m)
    {
        int r = v % m;
        return r < 0 ? r + m : r;
    }

    public static float WrapDist(float a, float b, float period)
    {
        float d = Math.Abs(a - b);
        if (d > period * 0.5f) d = period - d;
        return d;
    }

    /// <summary>
    /// Stamps a toroidally wrapped pixel-art leaf cluster rosette onto a canvas.
    /// Produces crisp top-left sunlit shading and deep lower-right underside shadows
    /// with organic multi-pixel silhouettes rather than random salt-and-pepper noise.
    /// </summary>
    public static void StampLeafCluster(
        ProceduralPixelCanvas canvas,
        float cx, float cy,
        float rx, float ry,
        Rgba32 shadowCol, Rgba32 baseCol, Rgba32 hiCol, Rgba32 fleckCol,
        int seed, int salt,
        bool spiky = false)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        int maxRx = (int)Math.Ceiling(rx) + 1;
        int maxRy = (int)Math.Ceiling(ry) + 1;
        int icx = (int)Math.Floor(cx);
        int icy = (int)Math.Floor(cy);

        for (int dy = -maxRy; dy <= maxRy; dy++)
        for (int dx = -maxRx; dx <= maxRx; dx++)
        {
            int px = Mod(icx + dx, w);
            int py = Mod(icy + dy, h);

            float nx = (icx + dx + 0.5f - cx) / Math.Max(0.5f, rx);
            float ny = (icy + dy + 0.5f - cy) / Math.Max(0.5f, ry);

            float metric;
            if (spiky)
            {
                // Diamond/chevron conifer needle tuft metric
                float ax = Math.Abs(nx);
                float ay = Math.Abs(ny);
                metric = (ax + ay) * 0.72f + (nx * nx + ny * ny) * 0.32f;
            }
            else
            {
                // Rounded organic broad-leaf lobe metric
                metric = nx * nx + ny * ny;
            }

            float jitter = (ProceduralTextureNoise.Hash01(seed, px, py, salt) - 0.5f) * 0.28f;
            if (metric + jitter > 1.0f) continue;

            // Directional pixel shading: upper-left sunlit, lower-right deep shaded
            float shade = -nx * 0.45f - ny * 0.60f;
            float roll = ProceduralTextureNoise.Hash01(seed, px, py, salt + 17);

            Rgba32 col;
            if (shade > 0.34f && roll > 0.42f)
                col = fleckCol;
            else if (shade > 0.08f)
                col = hiCol;
            else if (shade > -0.30f)
                col = baseCol;
            else
                col = shadowCol;

            canvas.SetPixel(px, py, col);
        }
    }

    /// <summary>
    /// Shared concentric cut-log growth ring renderer used by Oak, Pine, and Birch top/bottom tiles.
    /// Produces a textured outer bark perimeter matching the side tile, pale sapwood band,
    /// slightly organic concentric growth rings, darker heartwood core, and subtle radial check lines.
    /// </summary>
    public static void GenerateLogTop(
        ProceduralPixelCanvas canvas,
        int seed,
        int salt,
        Rgba32 barkDark,
        Rgba32 barkMid,
        Rgba32 cambium,
        Rgba32 sapwoodLight,
        Rgba32 sapwoodMid,
        Rgba32 ringLine,
        Rgba32 heartwood,
        Rgba32 heartCore,
        float ringFrequency,
        bool birchLenticels = false)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        float halfW = (w - 1) * 0.5f;
        float halfH = (h - 1) * 0.5f;
        float invHalf = 1f / Math.Max(1f, Math.Min(halfW, halfH));
        int barkPx = Math.Max(1, w / 16);

        float phaseA = ProceduralTextureNoise.Hash01(seed, 1, 2, salt) * 6.283185f;
        float phaseB = ProceduralTextureNoise.Hash01(seed, 3, 4, salt) * 6.283185f;
        float crackAngle = ProceduralTextureNoise.Hash01(seed, 5, 6, salt) * 6.283185f;

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int edgeDist = Math.Min(Math.Min(x, w - 1 - x), Math.Min(y, h - 1 - y));
            float grain = (ProceduralTextureNoise.Hash01(seed, x, y, salt + 11) - 0.5f) * 12f;

            // Outer textured bark rind
            if (edgeDist < barkPx)
            {
                bool corner = (x < barkPx || x >= w - barkPx) && (y < barkPx || y >= h - barkPx);
                float barkVar = ProceduralTextureNoise.Hash01(seed, x, y, salt + 19);
                Rgba32 col;
                if (birchLenticels)
                {
                    // Birch bark rind is predominantly creamy-white with sparse dark lenticel flecks
                    if (!corner && barkVar > 0.84f)
                        col = barkDark;
                    else if (corner || barkVar < 0.22f)
                        col = Rgba32.Lerp(barkMid, barkDark, 0.20f);
                    else
                        col = barkMid;
                }
                else if (corner || barkVar < 0.42f)
                {
                    col = barkDark;
                }
                else
                {
                    col = barkMid;
                }

                canvas.SetPixel(x, y, col.Offset((int)(grain * 0.5f), (int)(grain * 0.5f), (int)(grain * 0.4f)));
                continue;
            }

            // Inner cambium ring just inside outer bark
            bool onInnerRim = edgeDist == barkPx;
            float nx = (x - halfW) * invHalf;
            float ny = (y - halfH) * invHalf;
            float dist = (float)Math.Sqrt(nx * nx + ny * ny);
            float angle = (float)Math.Atan2(ny, nx);

            // Organic radial wobble so growth rings look natural instead of sterile circles
            float wobble = 0.045f * (float)Math.Sin(angle * 3f + phaseA)
                         + 0.025f * (float)Math.Sin(angle * 5f + phaseB);
            float r = dist + wobble;

            // Corner outer-wood taper into inner cambium rim
            if (onInnerRim && dist > 0.92f)
            {
                canvas.SetPixel(x, y, Rgba32.Lerp(barkMid, cambium, 0.55f).Offset((int)(grain * 0.5f), (int)(grain * 0.4f), (int)(grain * 0.3f)));
                continue;
            }

            if (onInnerRim)
            {
                float rimT = ProceduralTextureNoise.Hash01(seed, x, y, salt + 23);
                Rgba32 col = Rgba32.Lerp(cambium, sapwoodMid, 0.35f + rimT * 0.25f);
                canvas.SetPixel(x, y, col.Offset((int)(grain * 0.5f), (int)(grain * 0.45f), (int)(grain * 0.35f)));
                continue;
            }

            // Concentric growth rings with distinct heartwood vs sapwood shading
            float ringWave = (float)Math.Sin(r * ringFrequency * Math.PI * 2f);
            bool isDarkRing = ringWave > 0.38f;

            Rgba32 wood;
            if (r < 0.20f)
            {
                wood = heartCore;
            }
            else if (r < 0.52f)
            {
                wood = isDarkRing ? Rgba32.Lerp(heartwood, ringLine, 0.72f) : Rgba32.Lerp(heartwood, sapwoodMid, 0.30f);
            }
            else
            {
                wood = isDarkRing ? ringLine : Rgba32.Lerp(sapwoodMid, sapwoodLight, ProceduralTextureNoise.Clamp01((r - 0.50f) * 2.1f));
            }

            // Subtle radial drying check / medullary ray
            float angDiff = Math.Abs((float)Math.Atan2(Math.Sin(angle - crackAngle), Math.Cos(angle - crackAngle)));
            if (r > 0.14f && r < 0.74f && angDiff < 0.11f)
                wood = Rgba32.Lerp(wood, barkDark, 0.40f);

            int d = (int)grain;
            canvas.SetPixel(x, y, wood.Offset(d, (int)(d * 0.85f), (int)(d * 0.65f)));
        }
    }

    /// <summary>
    /// Enforces a clean, well-distributed cutout pore ratio (targetMin..targetMax) on leaf tiles
    /// so every seed looks airy close-up while preserving dense lush mipmaps at distance.
    /// Transparent pixels retain deep interior foliage RGB to prevent mipmap fringing.
    /// </summary>
    public static void BalanceLeafCutoutPores(
        ProceduralPixelCanvas canvas,
        Rgba32 transparentRgb,
        Rgba32 fallbackShadow,
        float targetMinRatio,
        float targetMaxRatio,
        int seed,
        int salt)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        int total = w * h;
        int scale = Math.Max(1, w / 16);

        // 1. Prevent 2x2+ clumped transparent holes (keeps dappled 1-2px pores with zero repeating gaps & lush mipmaps!)
        for (int gy = 0; gy < h; gy += scale)
        for (int gx = 0; gx < w; gx += scale)
        {
            bool a00 = canvas.GetPixelWrapped(gx,         gy        ).A < 128;
            bool a10 = canvas.GetPixelWrapped(gx + scale, gy        ).A < 128;
            bool a01 = canvas.GetPixelWrapped(gx,         gy + scale).A < 128;
            bool a11 = canvas.GetPixelWrapped(gx + scale, gy + scale).A < 128;

            if (a00 && a10 && a01 && a11)
            {
                int pick = (int)(ProceduralTextureNoise.Hash01(seed, gx, gy, salt + 41) * 4f) & 3;
                int fx = gx + ((pick & 1) != 0 ? scale : 0);
                int fy = gy + ((pick & 2) != 0 ? scale : 0);
                for (int dy = 0; dy < scale; dy++)
                for (int dx = 0; dx < scale; dx++)
                    canvas.SetPixelWrapped(fx + dx, fy + dy, fallbackShadow);
            }
        }

        // Also break up 3-in-a-row horizontal/vertical transparent runs so pores stay crisp & airy
        for (int gy = 0; gy < h; gy += scale)
        for (int gx = 0; gx < w; gx += scale)
        {
            if (canvas.GetPixelWrapped(gx, gy).A < 128 &&
                canvas.GetPixelWrapped(gx + scale, gy).A < 128 &&
                canvas.GetPixelWrapped(gx + scale * 2, gy).A < 128)
            {
                for (int dy = 0; dy < scale; dy++)
                for (int dx = 0; dx < scale; dx++)
                    canvas.SetPixelWrapped(gx + scale + dx, gy + dy, fallbackShadow);
            }
            if (canvas.GetPixelWrapped(gx, gy).A < 128 &&
                canvas.GetPixelWrapped(gx, gy + scale).A < 128 &&
                canvas.GetPixelWrapped(gx, gy + scale * 2).A < 128)
            {
                for (int dy = 0; dy < scale; dy++)
                for (int dx = 0; dx < scale; dx++)
                    canvas.SetPixelWrapped(gx + dx, gy + scale + dy, fallbackShadow);
            }
        }

        // Count current transparent pixels
        int transparentCount = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (canvas.GetPixel(x, y).A < 128) transparentCount++;
        }

        int minTarget = (int)(total * targetMinRatio);
        int maxTarget = (int)(total * targetMaxRatio);

        // 2. If too dense (not enough cutout breathing room), punch small natural 1x1 (scaled) pores
        //    preferentially in shadowed crevice pixels so sunlit leaf silhouettes stay crisp
        int guard = 0;
        while (transparentCount < minTarget && guard < 128)
        {
            guard++;
            int gx = (int)(ProceduralTextureNoise.Hash01(seed, guard, 1, salt + 55) * (w / scale));
            int gy = (int)(ProceduralTextureNoise.Hash01(seed, guard, 2, salt + 56) * (h / scale));
            int px = gx * scale;
            int py = gy * scale;

            Rgba32 cur = canvas.GetPixel(px, py);
            if (cur.A < 128) continue;

            // Prefer darker crevice pixels and avoid creating big merged holes
            int transNeighbors = 0;
            if (canvas.GetPixelWrapped(px - scale, py).A < 128) transNeighbors++;
            if (canvas.GetPixelWrapped(px + scale, py).A < 128) transNeighbors++;
            if (canvas.GetPixelWrapped(px, py - scale).A < 128) transNeighbors++;
            if (canvas.GetPixelWrapped(px, py + scale).A < 128) transNeighbors++;
            if (transNeighbors >= 2) continue;

            if (cur.Luminance > 0.45f && guard < 64) continue;

            for (int dy = 0; dy < scale; dy++)
            for (int dx = 0; dx < scale; dx++)
            {
                if (canvas.GetPixelWrapped(px + dx, py + dy).A >= 128)
                {
                    canvas.SetPixelWrapped(px + dx, py + dy, transparentRgb);
                    transparentCount++;
                }
            }
        }

        // 3. If too sparse (too many cutout holes), fill isolated pores with deep interior shadow foliage
        guard = 0;
        while (transparentCount > maxTarget && guard < 256)
        {
            guard++;
            int gx = (int)(ProceduralTextureNoise.Hash01(seed, guard, 3, salt + 71) * (w / scale));
            int gy = (int)(ProceduralTextureNoise.Hash01(seed, guard, 4, salt + 72) * (h / scale));
            int px = gx * scale;
            int py = gy * scale;

            if (canvas.GetPixel(px, py).A >= 128) continue;

            for (int dy = 0; dy < scale; dy++)
            for (int dx = 0; dx < scale; dx++)
            {
                if (canvas.GetPixelWrapped(px + dx, py + dy).A < 128)
                {
                    canvas.SetPixelWrapped(px + dx, py + dy, fallbackShadow);
                    transparentCount--;
                }
            }
        }

        // 4. Guarantee every transparent pixel carries deep foliage RGB with alpha == 0 (never black/white fringe!)
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (canvas.GetPixel(x, y).A < 128)
                canvas.SetPixel(x, y, transparentRgb);
        }
    }
}

// ═════════════════════════════════════════════════════════════════════════════
//  1. OAK / FOREST LOG & LEAVES
// ═════════════════════════════════════════════════════════════════════════════

public sealed class OverworldOakLogSideTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_oak_log_side";
    public string DisplayName => "OAK LOG SIDE";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var creviceCol = Rgba32.Rgb(58, 39, 23);
        var furrowCol  = Rgba32.Rgb(82, 56, 33);
        var barkMid    = Rgba32.Rgb(108, 76, 46);
        var ridgeHi    = Rgba32.Rgb(132, 96, 59);
        var fleckHi    = Rgba32.Rgb(148, 110, 70);
        var mossCol    = Rgba32.Rgb(84, 106, 54);

        // 4 meandering vertical bark ridge columns that wrap seamlessly in X and Y
        const int ridgeCount = 4;
        float[] phase = new float[ridgeCount];
        for (int i = 0; i < ridgeCount; i++)
            phase[i] = ProceduralTextureNoise.Hash01(seed, i, 7, 301) * 6.283185f;

        for (int y = 0; y < h; y++)
        {
            float v = (float)y / h;
            for (int x = 0; x < w; x++)
            {
                float u = (float)x / w;

                // Vertical periodic meander warp (zero seam at y=0 / y=h)
                float warp = 0.055f * (float)Math.Sin(v * 6.283185f + phase[0])
                           + 0.030f * (float)Math.Sin(v * 12.56637f + phase[1] + u * 6.283185f);
                float ridgePhase = (u + warp) * ridgeCount;
                float frac = ridgePhase - (float)Math.Floor(ridgePhase); // 0..1 across each bark ridge

                // Bark ridge cross-section: deep crevice near 0.0, lit bevel at 0.25..0.55, mid plate at 0.55..0.85
                float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, Math.Max(2, w / 4), 2, seed, 311);
                float vertStreak = ProceduralTextureNoise.SeamlessValueNoise(x, y / 2, w, Math.Max(1, h / 2), Math.Max(2, w / 8), seed, 317);

                // Periodic horizontal plate cracks staggered per ridge column
                int ridgeIdx = OverworldTreeTileHelpers.Mod((int)Math.Floor(ridgePhase), ridgeCount);
                int crackRow = (int)(ProceduralTextureNoise.Hash01(seed, ridgeIdx, 3, 323) * h);
                int crackRow2 = (crackRow + h / 2) % h;
                bool plateBreak = (y == crackRow || y == crackRow2) && frac > 0.12f && frac < 0.88f;

                Rgba32 col;
                if (frac < 0.16f || (frac > 0.92f && vertStreak < 0.55f))
                {
                    col = creviceCol;
                }
                else if (plateBreak)
                {
                    col = furrowCol;
                }
                else if (frac < 0.30f)
                {
                    col = furrowCol;
                }
                else if (frac < 0.58f)
                {
                    col = (fbm > 0.58f) ? fleckHi : ridgeHi;
                }
                else if (frac < 0.80f)
                {
                    col = barkMid;
                }
                else
                {
                    col = furrowCol;
                }

                // Subtle vertical bark fiber grain
                float grain = (ProceduralTextureNoise.Hash01(seed, x, y, 331) - 0.5f) * 12f;
                col = col.Offset((int)grain, (int)(grain * 0.85f), (int)(grain * 0.65f));

                // Sparse organic lichen/moss flecks nestled inside damp bark crevices
                if (frac < 0.24f)
                {
                    float mossNoise = ProceduralTextureNoise.SeamlessValueNoise(x, y, w, h, Math.Max(2, w / 4), seed, 347);
                    float mossPick = ProceduralTextureNoise.Hash01(seed, x, y, 349);
                    if (mossNoise > 0.68f && mossPick > 0.62f)
                        col = Rgba32.Lerp(col, mossCol, 0.72f);
                }

                canvas.SetPixel(x, y, col);
            }
        }
    }
}

public sealed class OverworldOakLogTopTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_oak_log_top";
    public string DisplayName => "OAK LOG TOP";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => false;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        OverworldTreeTileHelpers.GenerateLogTop(
            canvas, seed, salt: 360,
            barkDark:     Rgba32.Rgb(64, 43, 25),
            barkMid:      Rgba32.Rgb(106, 74, 44),
            cambium:      Rgba32.Rgb(132, 98, 62),
            sapwoodLight: Rgba32.Rgb(208, 174, 122),
            sapwoodMid:   Rgba32.Rgb(186, 150, 98),
            ringLine:     Rgba32.Rgb(148, 110, 68),
            heartwood:    Rgba32.Rgb(162, 122, 76),
            heartCore:    Rgba32.Rgb(132, 94, 56),
            ringFrequency: 3.1f);
    }
}

public sealed class OverworldOakLeavesTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_oak_leaves";
    public string DisplayName => "OAK LEAVES";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        float scale = w / 16f;

        // Deep forest green RGB on transparent pixels prevents mipmap haloing!
        var cutoutVoid = new Rgba32(34, 72, 26, 0);
        var deepLeaf   = Rgba32.Rgb(34, 74, 26);
        var darkLeaf   = Rgba32.Rgb(48, 98, 34);
        var midLeaf    = Rgba32.Rgb(68, 128, 44);
        var sunlitLeaf = Rgba32.Rgb(94, 156, 56);
        var hiFleck    = Rgba32.Rgb(126, 180, 72);

        canvas.Fill(cutoutVoid);

        // Layer 1: Background deep shadowed leaf clusters on a 4×4 jittered toroidal grid
        const int bgGrid = 4;
        for (int gy = 0; gy < bgGrid; gy++)
        for (int gx = 0; gx < bgGrid; gx++)
        {
            float cx = (gx + 0.16f + 0.68f * ProceduralTextureNoise.Hash01(seed, gx, gy, 402)) * (w / (float)bgGrid);
            float cy = (gy + 0.16f + 0.68f * ProceduralTextureNoise.Hash01(seed, gx, gy, 403)) * (h / (float)bgGrid);
            float rx = (1.55f + 0.45f * ProceduralTextureNoise.Hash01(seed, gx, gy, 404)) * scale;
            float ry = (1.50f + 0.45f * ProceduralTextureNoise.Hash01(seed, gx, gy, 405)) * scale;

            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, rx, ry,
                deepLeaf, darkLeaf, midLeaf, midLeaf,
                seed, 410 + gx * 7 + gy * 13);
        }

        // Layer 2: Mid overlapping oak foliage rosettes
        const int midGrid = 4;
        for (int gy = 0; gy < midGrid; gy++)
        for (int gx = 0; gx < midGrid; gx++)
        {
            if (ProceduralTextureNoise.Hash01(seed, gx, gy, 431) < 0.22f) continue;
            float cx = ((gx + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 432) - 0.5f) * 0.6f) * (w / (float)midGrid);
            float cy = ((gy + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 433) - 0.5f) * 0.6f) * (h / (float)midGrid);
            float rx = (1.45f + 0.40f * ProceduralTextureNoise.Hash01(seed, gx, gy, 434)) * scale;
            float ry = (1.35f + 0.40f * ProceduralTextureNoise.Hash01(seed, gx, gy, 435)) * scale;

            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, rx, ry,
                darkLeaf, midLeaf, sunlitLeaf, hiFleck,
                seed, 440 + gx * 11 + gy * 19);
        }

        // Layer 3: Crisp sunlit crown highlight tips
        const int hiCount = 7;
        for (int i = 0; i < hiCount; i++)
        {
            float cx = ProceduralTextureNoise.Hash01(seed, i, 1, 471) * w;
            float cy = ProceduralTextureNoise.Hash01(seed, i, 2, 472) * h;
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 1.05f * scale, 0.95f * scale,
                midLeaf, sunlitLeaf, hiFleck, hiFleck,
                seed, 480 + i * 17);
        }

        // Guarantee clean 16–22% cutout alpha pores with zero mipmap bleed
        OverworldTreeTileHelpers.BalanceLeafCutoutPores(canvas, cutoutVoid, darkLeaf, 0.16f, 0.22f, seed, 495);
    }
}

// ═════════════════════════════════════════════════════════════════════════════
//  2. PINE / SPRUCE LOG & NEEDLE LEAVES
// ═════════════════════════════════════════════════════════════════════════════

public sealed class OverworldPineLogSideTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_pine_log_side";
    public string DisplayName => "PINE LOG SIDE";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var deepFissure = Rgba32.Rgb(44, 29, 21);
        var darkPlate   = Rgba32.Rgb(66, 44, 31);
        var midBark     = Rgba32.Rgb(90, 62, 43);
        var russetRidge = Rgba32.Rgb(116, 80, 56);
        var flakeHi     = Rgba32.Rgb(132, 94, 68);

        // Tighter, flakier 4-column scaly conifer bark with phase offset so x=0 never forms a straight line
        const int colCount = 4;
        float phaseA = ProceduralTextureNoise.Hash01(seed, 1, 9, 505) * 6.283185f;
        float phaseB = ProceduralTextureNoise.Hash01(seed, 2, 9, 506) * 6.283185f;

        for (int y = 0; y < h; y++)
        {
            float v = (float)y / h;
            for (int x = 0; x < w; x++)
            {
                float u = (float)x / w;
                float warp = 0.065f * (float)Math.Sin(v * 6.283185f + phaseA)
                           + 0.035f * (float)Math.Sin(v * 12.56637f + phaseB + u * 6.283185f);
                float cp = (u + 0.13f + warp) * colCount;
                int colIdx = OverworldTreeTileHelpers.Mod((int)Math.Floor(cp), colCount);
                float frac = cp - (float)Math.Floor(cp);

                // Scaly staggered vertical bark plates (3 plates high per column)
                float plateY = (v * 3f + ProceduralTextureNoise.Hash01(seed, colIdx, 1, 511) * 3f) % 3f;
                int plateIdx = (int)Math.Floor(plateY);
                float plateFrac = plateY - plateIdx;

                float plateTone = ProceduralTextureNoise.Hash01(seed, colIdx, plateIdx, 517);
                float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, Math.Max(2, w / 4), 2, seed, 519);

                Rgba32 col;
                if (frac < 0.16f || plateFrac < 0.13f)
                {
                    col = deepFissure;
                }
                else if (frac < 0.30f)
                {
                    col = darkPlate;
                }
                else if (frac < 0.62f)
                {
                    if (plateFrac < 0.36f && plateTone > 0.35f)
                        col = fbm > 0.52f ? flakeHi : russetRidge;
                    else
                        col = plateTone > 0.40f ? russetRidge : midBark;
                }
                else if (frac < 0.84f)
                {
                    col = midBark;
                }
                else
                {
                    col = darkPlate;
                }

                float grain = (ProceduralTextureNoise.Hash01(seed, x, y, 523) - 0.5f) * 12f;
                canvas.SetPixel(x, y, col.Offset((int)grain, (int)(grain * 0.8f), (int)(grain * 0.65f)));
            }
        }
    }
}

public sealed class OverworldPineLogTopTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_pine_log_top";
    public string DisplayName => "PINE LOG TOP";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => false;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        OverworldTreeTileHelpers.GenerateLogTop(
            canvas, seed, salt: 540,
            barkDark:     Rgba32.Rgb(42, 27, 19),
            barkMid:      Rgba32.Rgb(76, 52, 36),
            cambium:      Rgba32.Rgb(108, 76, 50),
            sapwoodLight: Rgba32.Rgb(186, 146, 98),
            sapwoodMid:   Rgba32.Rgb(164, 124, 80),
            ringLine:     Rgba32.Rgb(118, 82, 50),
            heartwood:    Rgba32.Rgb(136, 94, 58),
            heartCore:    Rgba32.Rgb(102, 68, 40),
            ringFrequency: 3.6f);
    }
}

public sealed class OverworldPineLeavesTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_pine_leaves";
    public string DisplayName => "PINE LEAVES";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        float scale = w / 16f;

        var cutoutVoid = new Rgba32(22, 50, 38, 0);
        var deepNeedle = Rgba32.Rgb(22, 50, 38);
        var darkNeedle = Rgba32.Rgb(34, 72, 54);
        var midNeedle  = Rgba32.Rgb(48, 94, 68);
        var blueSpruce = Rgba32.Rgb(66, 118, 86);
        var pineTipHi  = Rgba32.Rgb(90, 140, 106);

        canvas.Fill(cutoutVoid);

        // Layer 1: Dense alpine needle bough base (spiky diamond tufts)
        const int bgGrid = 4;
        for (int gy = 0; gy < bgGrid; gy++)
        for (int gx = 0; gx < bgGrid; gx++)
        {
            if (ProceduralTextureNoise.Hash01(seed, gx, gy, 601) < 0.10f) continue;
            float cx = (gx + 0.15f + 0.70f * ProceduralTextureNoise.Hash01(seed, gx, gy, 602)) * (w / (float)bgGrid);
            float cy = (gy + 0.15f + 0.70f * ProceduralTextureNoise.Hash01(seed, gx, gy, 603)) * (h / (float)bgGrid);
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 1.85f * scale, 1.70f * scale,
                deepNeedle, darkNeedle, midNeedle, midNeedle,
                seed, 610 + gx * 9 + gy * 15, spiky: true);
        }

        // Layer 2: Layered blue-spruce needle sprigs
        const int midGrid = 4;
        for (int gy = 0; gy < midGrid; gy++)
        for (int gx = 0; gx < midGrid; gx++)
        {
            if (ProceduralTextureNoise.Hash01(seed, gx, gy, 631) < 0.18f) continue;
            float cx = ((gx + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 632) - 0.5f) * 0.55f) * (w / (float)midGrid);
            float cy = ((gy + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 633) - 0.5f) * 0.55f) * (h / (float)midGrid);
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 1.55f * scale, 1.40f * scale,
                darkNeedle, midNeedle, blueSpruce, pineTipHi,
                seed, 640 + gx * 13 + gy * 21, spiky: true);
        }

        // Layer 3: Crisp diagonal pine needle highlight flecks
        for (int i = 0; i < 8; i++)
        {
            int px = (int)(ProceduralTextureNoise.Hash01(seed, i, 1, 661) * w);
            int py = (int)(ProceduralTextureNoise.Hash01(seed, i, 2, 662) * h);
            int s = Math.Max(1, (int)scale);
            for (int k = 0; k < s; k++)
            {
                canvas.SetPixelWrapped(px + k, py + k, pineTipHi);
                canvas.SetPixelWrapped(px + k + s, py + k, blueSpruce);
            }
        }

        // Conifers are denser than broadleaves (~13–18% cutout pores)
        OverworldTreeTileHelpers.BalanceLeafCutoutPores(canvas, cutoutVoid, darkNeedle, 0.13f, 0.18f, seed, 695);
    }
}

// ═════════════════════════════════════════════════════════════════════════════
//  3. BIRCH LOG & SPRING LEAVES
// ═════════════════════════════════════════════════════════════════════════════

public sealed class OverworldBirchLogSideTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_birch_log_side";
    public string DisplayName => "BIRCH LOG SIDE";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        int scale = Math.Max(1, w / 16);

        var creamHi   = Rgba32.Rgb(234, 230, 218);
        var creamBase = Rgba32.Rgb(218, 212, 198);
        var paperShade = Rgba32.Rgb(196, 189, 173);
        var tanPeel   = Rgba32.Rgb(166, 152, 130);
        var lenticel  = Rgba32.Rgb(52, 48, 44);
        var lenticelSoft = Rgba32.Rgb(98, 92, 84);
        var knotDark  = Rgba32.Rgb(38, 34, 32);

        // 1. Soft papery horizontal-banded cream bark base (seamless in X and Y)
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float band = ProceduralTextureNoise.SeamlessValueNoise(x / 2, y, Math.Max(1, w / 2), h, Math.Max(2, h / 4), seed, 701);
            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, Math.Max(2, w / 4), 2, seed, 707);
            float grain = (ProceduralTextureNoise.Hash01(seed, x, y, 711) - 0.5f) * 10f;

            Rgba32 col = band > 0.60f
                ? Rgba32.Lerp(creamBase, creamHi, (band - 0.60f) * 2.5f)
                : Rgba32.Lerp(paperShade, creamBase, band / 0.60f);

            if (fbm < 0.30f)
                col = Rgba32.Lerp(col, tanPeel, (0.30f - fbm) * 1.4f);

            canvas.SetPixel(x, y, col.Offset((int)grain, (int)grain, (int)(grain * 0.9f)));
        }

        // 2. Iconic horizontal charcoal lenticel dashes (wrapped horizontally for zero seams)
        const int dashCount = 9;
        for (int i = 0; i < dashCount; i++)
        {
            int sx = (int)(ProceduralTextureNoise.Hash01(seed, i, 1, 721) * 16);
            int sy = (int)(ProceduralTextureNoise.Hash01(seed, i, 2, 722) * 16);
            int len = 2 + (int)(ProceduralTextureNoise.Hash01(seed, i, 3, 723) * 3.5f); // 2..5 texels wide

            for (int dx = 0; dx < len; dx++)
            {
                bool isEnd = (dx == 0 || dx == len - 1) && len >= 3;
                Rgba32 dc = isEnd ? lenticelSoft : lenticel;
                for (int py = 0; py < scale; py++)
                for (int px = 0; px < scale; px++)
                {
                    canvas.SetPixelWrapped((sx + dx) * scale + px, sy * scale + py, dc);
                }
            }
        }

        // 3. One subtle natural dark birch knot with delicate tan collar (avoids vertical dot repetition)
        {
            int kx = (int)(ProceduralTextureNoise.Hash01(seed, 0, 11, 741) * 16);
            int ky = (int)(ProceduralTextureNoise.Hash01(seed, 0, 12, 742) * 16);

            for (int dx = -1; dx <= 2; dx++)
            for (int py = 0; py < scale; py++)
            for (int px = 0; px < scale; px++)
            {
                int wx = OverworldTreeTileHelpers.Mod((kx + dx) * scale + px, w);
                int wy = OverworldTreeTileHelpers.Mod(ky * scale + py, h);
                canvas.BlendPixel(wx, wy, tanPeel, 0.50f);
            }

            for (int dx = 0; dx < 2; dx++)
            for (int py = 0; py < scale; py++)
            for (int px = 0; px < scale; px++)
                canvas.SetPixelWrapped((kx + dx) * scale + px, ky * scale + py, dx == 0 ? knotDark : lenticel);
        }
    }
}

public sealed class OverworldBirchLogTopTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_birch_log_top";
    public string DisplayName => "BIRCH LOG TOP";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => false;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        OverworldTreeTileHelpers.GenerateLogTop(
            canvas, seed, salt: 760,
            barkDark:     Rgba32.Rgb(58, 54, 49),
            barkMid:      Rgba32.Rgb(224, 218, 206),
            cambium:      Rgba32.Rgb(186, 168, 134),
            sapwoodLight: Rgba32.Rgb(226, 204, 160),
            sapwoodMid:   Rgba32.Rgb(208, 184, 138),
            ringLine:     Rgba32.Rgb(176, 148, 102),
            heartwood:    Rgba32.Rgb(192, 164, 118),
            heartCore:    Rgba32.Rgb(162, 134, 92),
            ringFrequency: 2.9f,
            birchLenticels: true);
    }
}

public sealed class OverworldBirchLeavesTileGenerator : IProceduralTileGenerator
{
    public string Id => "overworld_birch_leaves";
    public string DisplayName => "BIRCH LEAVES";
    public string Category => "Overworld Trees";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        float scale = w / 16f;

        var cutoutVoid = new Rgba32(54, 92, 32, 0);
        var deepOlive  = Rgba32.Rgb(54, 92, 32);
        var midBirch   = Rgba32.Rgb(78, 128, 42);
        var freshGreen = Rgba32.Rgb(106, 158, 54);
        var sunlitLime = Rgba32.Rgb(138, 184, 68);
        var brightTip  = Rgba32.Rgb(166, 206, 86);

        canvas.Fill(cutoutVoid);

        // Layer 1: Dainty airy birch leaf clusters
        const int bgGrid = 4;
        for (int gy = 0; gy < bgGrid; gy++)
        for (int gx = 0; gx < bgGrid; gx++)
        {
            if (ProceduralTextureNoise.Hash01(seed, gx, gy, 801) < 0.18f) continue;
            float cx = (gx + 0.20f + 0.60f * ProceduralTextureNoise.Hash01(seed, gx, gy, 802)) * (w / (float)bgGrid);
            float cy = (gy + 0.20f + 0.60f * ProceduralTextureNoise.Hash01(seed, gx, gy, 803)) * (h / (float)bgGrid);
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 1.50f * scale, 1.45f * scale,
                deepOlive, midBirch, freshGreen, freshGreen,
                seed, 810 + gx * 7 + gy * 11);
        }

        // Layer 2: Bright sunlit leaf clusters
        const int midGrid = 4;
        for (int gy = 0; gy < midGrid; gy++)
        for (int gx = 0; gx < midGrid; gx++)
        {
            if (ProceduralTextureNoise.Hash01(seed, gx, gy, 831) < 0.24f) continue;
            float cx = ((gx + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 832) - 0.5f) * 0.65f) * (w / (float)midGrid);
            float cy = ((gy + 0.5f) % midGrid + (ProceduralTextureNoise.Hash01(seed, gx, gy, 833) - 0.5f) * 0.65f) * (h / (float)midGrid);
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 1.30f * scale, 1.25f * scale,
                midBirch, freshGreen, sunlitLime, brightTip,
                seed, 840 + gx * 13 + gy * 17);
        }

        // Layer 3: Sunlit shimmering crown flecks
        for (int i = 0; i < 8; i++)
        {
            float cx = ProceduralTextureNoise.Hash01(seed, i, 1, 861) * w;
            float cy = ProceduralTextureNoise.Hash01(seed, i, 2, 862) * h;
            OverworldTreeTileHelpers.StampLeafCluster(
                canvas, cx, cy, 0.95f * scale, 0.90f * scale,
                freshGreen, sunlitLime, brightTip, brightTip,
                seed, 870 + i * 19);
        }

        // Birches are slightly airier (~19–24% cutout pores)
        OverworldTreeTileHelpers.BalanceLeafCutoutPores(canvas, cutoutVoid, midBirch, 0.19f, 0.24f, seed, 895);
    }
}
