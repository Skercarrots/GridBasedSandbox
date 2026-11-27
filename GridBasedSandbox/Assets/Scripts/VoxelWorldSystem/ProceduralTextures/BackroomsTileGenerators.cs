using System;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsTileGenerators — 9 art-directed procedural 32x32 textures for
//  The Backrooms Level 0 and its industrial/decayed sub-zones.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class BackroomsWallpaperTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_wallpaper";
    public string DisplayName => "WALLPAPER";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol   = Rgba32.Rgb(212, 189, 104);
        var stripeCol = Rgba32.Rgb(196, 172, 89);
        var motifCol  = Rgba32.Rgb(181, 155, 72);
        var trimCol   = Rgba32.Rgb(170, 146, 68);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Subtle alternating 8px vertical wallpaper panel stripes
            int stripePhase = x % 8;
            Rgba32 col = (stripePhase >= 1 && stripePhase <= 3) ? stripeCol : baseCol;

            // Classic Backrooms repeating arrow/diamond damask motif (half-drop 16x16 grid)
            int mx = (x + (y / 16) * 8) % 16;
            int my = y % 16;
            int dx = Math.Abs(mx - 8);
            int dy = Math.Abs(my - 8);
            bool onDiamond = (dx + dy == 4) || (dx + dy == 3 && (dx == 0 || dy == 0));
            bool onStem = (mx == 8 && my >= 2 && my <= 13);
            if (onDiamond || onStem)
                col = Rgba32.Lerp(col, motifCol, 0.72f);

            // Subtle vinyl/paper grain + damp vertical mottling
            float grain = (ProceduralTextureNoise.Hash01(seed, x, y, 11) - 0.5f) * 10f;
            float damp = (ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 2, seed, 22) - 0.5f) * 14f;
            int delta = (int)(grain + damp);

            // Faint wallpaper seam line every 32px (x == 0)
            if (x == 0) col = Rgba32.Lerp(col, trimCol, 0.35f);

            canvas.SetPixel(x, y, col.Offset(delta, delta, (int)(delta * 0.7f)));
        }
    }
}

public sealed class BackroomsDarkWallpaperTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_dark_wallpaper";
    public string DisplayName => "DARK WALLPAPER";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol   = Rgba32.Rgb(106, 90, 58);
        var stripeCol = Rgba32.Rgb(89, 75, 47);
        var motifCol  = Rgba32.Rgb(74, 62, 38);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int stripePhase = x % 8;
            Rgba32 col = (stripePhase >= 1 && stripePhase <= 3) ? stripeCol : baseCol;

            int mx = (x + (y / 16) * 8) % 16;
            int my = y % 16;
            int dx = Math.Abs(mx - 8);
            int dy = Math.Abs(my - 8);
            if ((dx + dy == 4) || (mx == 8 && my >= 2 && my <= 13))
                col = Rgba32.Lerp(col, motifCol, 0.65f);

            // Soft vertical water-damage streaks & musty mottling (smooth blend, no harsh cutoffs)
            float streak = ProceduralTextureNoise.SeamlessFbm(x * 2, y / 2, w, h, 8, 2, seed, 31);
            float blotch = ProceduralTextureNoise.SeamlessBlotch(x, y, w, h, 2, seed, 35);
            float grime = ProceduralTextureNoise.Clamp01((streak - 0.35f) * 0.7f + blotch * 0.35f);
            col = Rgba32.Lerp(col, col.Scale(0.76f), grime * 0.65f);

            int grain = (int)((ProceduralTextureNoise.Hash01(seed, x, y, 39) - 0.5f) * 10f);
            canvas.SetPixel(x, y, col.Offset(grain, grain, (int)(grain * 0.8f)));
        }
    }
}

public sealed class BackroomsCarpetTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_carpet";
    public string DisplayName => "CARPET";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol = Rgba32.Rgb(126, 114, 70);
        var loopHi  = Rgba32.Rgb(140, 127, 80);
        var loopLo  = Rgba32.Rgb(106, 95, 58);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Boucle loop cross-hatch micro-weave (2x2 woven tufts)
            bool weaveA = ((x + y) & 1) == 0;
            bool weaveB = ((x & 3) == 0 && (y & 1) == 1);
            Rgba32 col = weaveA ? Rgba32.Lerp(baseCol, loopHi, 0.45f) : Rgba32.Lerp(baseCol, loopLo, 0.45f);
            if (weaveB) col = Rgba32.Lerp(col, loopLo, 0.35f);

            // Damp mottled foot-traffic shading + fiber noise
            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 3, seed, 51);
            float fiber = (ProceduralTextureNoise.Hash01(seed, x, y, 52) - 0.5f) * 14f;
            int delta = (int)((fbm - 0.5f) * 22f + fiber);

            canvas.SetPixel(x, y, col.Offset(delta, (int)(delta * 0.95f), (int)(delta * 0.7f)));
        }
    }
}

public sealed class BackroomsStainedCarpetTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_stained_carpet";
    public string DisplayName => "STAINED CARPET";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        // Start from identical boucle carpet weave, then overlay toroidal damp water stains
        new BackroomsCarpetTileGenerator().Generate(canvas, seed);

        int w = canvas.Width, h = canvas.Height;
        var stainDark = Rgba32.Rgb(64, 56, 33);
        var stainMid  = Rgba32.Rgb(86, 76, 46);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float blotch = ProceduralTextureNoise.SeamlessBlotch(x, y, w, h, 1, seed, 63);
            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 3, seed, 67);
            float mask = ProceduralTextureNoise.Smoothstep(ProceduralTextureNoise.Clamp01(blotch * 0.60f + fbm * 0.55f - 0.25f));

            Rgba32 cur = canvas.GetPixel(x, y);
            Rgba32 stainCol = Rgba32.Lerp(stainMid, stainDark, mask);
            cur = Rgba32.Lerp(cur, stainCol, mask * 0.78f);

            canvas.SetPixel(x, y, cur);
        }
    }
}

public sealed class BackroomsCeilingTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_ceiling";
    public string DisplayName => "CEILING TILE";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => false; // Framed acoustic drop-ceiling grid tile

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var tBarCol   = Rgba32.Rgb(186, 186, 178);
        var bevelCol  = Rgba32.Rgb(146, 146, 138);
        var tileFace  = Rgba32.Rgb(210, 207, 194);
        var pinhole   = Rgba32.Rgb(158, 155, 143);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Outer 1px T-bar grid frame
            if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
            {
                canvas.SetPixel(x, y, tBarCol);
                continue;
            }
            // Inner 1px recessed shadow lip
            if (x == 1 || y == 1 || x == w - 2 || y == h - 2)
            {
                canvas.SetPixel(x, y, bevelCol);
                continue;
            }

            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 2, seed, 81);
            int delta = (int)((fbm - 0.5f) * 14f);
            Rgba32 col = tileFace.Offset(delta, delta, (int)(delta * 1.1f));

            // Acoustic mineral-fiber pinholes
            float pinRoll = ProceduralTextureNoise.Hash01(seed, x, y, 83);
            if (pinRoll > 0.87f)
                col = Rgba32.Lerp(col, pinhole, 0.70f);
            else if (pinRoll < 0.08f)
                col = col.Offset(6, 6, 4);

            // Soft organic moisture yellowing near edges (feathered radial + noise, no hard square)
            float edgeDist = Math.Min(Math.Min(x, w - 1 - x), Math.Min(y, h - 1 - y)) / 10f;
            float edgeTint = ProceduralTextureNoise.Clamp01(1f - edgeDist) * fbm * 0.35f;
            col = Rgba32.Lerp(col, Rgba32.Rgb(190, 180, 144), edgeTint);

            canvas.SetPixel(x, y, col);
        }
    }
}

public sealed class BackroomsFluorescentLightTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_light";
    public string DisplayName => "FLUORESCENT LIGHT";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => false;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var frameOuter = Rgba32.Rgb(166, 168, 162);
        var frameInner = Rgba32.Rgb(98, 100, 96);
        var diffuser   = Rgba32.Rgb(245, 242, 212);
        var tubeCore   = Rgba32.Rgb(255, 254, 240);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
            {
                canvas.SetPixel(x, y, frameOuter);
                continue;
            }
            if (x <= 2 || y <= 2 || x >= w - 3 || y >= h - 3)
            {
                canvas.SetPixel(x, y, frameInner);
                continue;
            }

            // Two bright internal fluorescent tubes running horizontally inside the acrylic lens
            float ny = (float)y / h;
            float tubeA = Math.Max(0f, 1f - Math.Abs(ny - 0.34f) * 6.5f);
            float tubeB = Math.Max(0f, 1f - Math.Abs(ny - 0.66f) * 6.5f);
            float glow = ProceduralTextureNoise.Clamp01(Math.Max(tubeA, tubeB));

            Rgba32 col = Rgba32.Lerp(diffuser, tubeCore, glow);

            // Subtle parabolic louver lines every 4px
            if (x % 6 == 0) col = col.Scale(0.95f);

            canvas.SetPixel(x, y, col);
        }
    }
}

public sealed class BackroomsRedLightTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_red_light";
    public string DisplayName => "RED LIGHT";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => false;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var housing    = Rgba32.Rgb(64, 68, 74);
        var recess     = Rgba32.Rgb(34, 36, 40);
        var redOuter   = Rgba32.Rgb(196, 32, 26);
        var redCore    = Rgba32.Rgb(255, 76, 62);
        var redHot     = Rgba32.Rgb(255, 165, 138);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (x <= 1 || y <= 1 || x >= w - 2 || y >= h - 2)
            {
                canvas.SetPixel(x, y, housing);
                continue;
            }
            if (x == 2 || y == 2 || x == w - 3 || y == h - 3)
            {
                canvas.SetPixel(x, y, recess);
                continue;
            }

            // Protective industrial grille bars across the hazard fixture
            if (y == h / 3 || y == (2 * h) / 3)
            {
                canvas.SetPixel(x, y, recess);
                continue;
            }

            // Dual horizontal red emergency fluorescent tubes behind protective grille
            float ny = (float)y / h;
            float tubeA = Math.Max(0f, 1f - Math.Abs(ny - 0.33f) * 6.0f);
            float tubeB = Math.Max(0f, 1f - Math.Abs(ny - 0.67f) * 6.0f);
            float edgeFade = 1f - Math.Abs((x + 0.5f) / w - 0.5f) * 0.45f;
            float glow = ProceduralTextureNoise.Clamp01(Math.Max(tubeA, tubeB) * edgeFade);

            Rgba32 col = Rgba32.Lerp(redOuter, redCore, glow);
            if (glow > 0.68f)
                col = Rgba32.Lerp(col, redHot, (glow - 0.68f) * 2.4f);

            canvas.SetPixel(x, y, col);
        }
    }
}

public sealed class BackroomsMetalPanelTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_metal_panel";
    public string DisplayName => "METAL PANEL";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => false; // Panel with beveled border & corner rivets

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol  = Rgba32.Rgb(68, 74, 82);
        var darkEdge = Rgba32.Rgb(42, 46, 52);
        var hiEdge   = Rgba32.Rgb(96, 104, 114);
        var rivetHi  = Rgba32.Rgb(118, 126, 136);
        var rivetLo  = Rgba32.Rgb(36, 40, 45);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
            {
                canvas.SetPixel(x, y, darkEdge);
                continue;
            }
            if (x == 1 || y == 1)
            {
                canvas.SetPixel(x, y, hiEdge);
                continue;
            }
            if (x == w - 2 || y == h - 2)
            {
                canvas.SetPixel(x, y, darkEdge);
                continue;
            }

            // Horizontal brushed steel grain
            float brush = (ProceduralTextureNoise.Hash01(seed, x / 4, y, 101) - 0.5f) * 14f;
            float fbm = (ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 2, seed, 103) - 0.5f) * 12f;
            int delta = (int)(brush + fbm);
            canvas.SetPixel(x, y, baseCol.Offset(delta, delta, delta));
        }

        // 4 corner rivets
        int[] rx = { 4, w - 6 };
        int[] ry = { 4, h - 6 };
        foreach (int px in rx)
        foreach (int py in ry)
        {
            canvas.SetPixel(px, py, rivetHi);
            canvas.SetPixel(px + 1, py, hiEdge);
            canvas.SetPixel(px, py + 1, hiEdge);
            canvas.SetPixel(px + 1, py + 1, rivetLo);
        }
    }
}

public sealed class BackroomsPlenumTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_plenum";
    public string DisplayName => "PLENUM DUCT";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol = Rgba32.Rgb(38, 41, 46);
        var ridge   = Rgba32.Rgb(52, 56, 63);
        var groove  = Rgba32.Rgb(26, 28, 32);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Corrugated HVAC duct ribs every 4px
            int rib = y % 4;
            Rgba32 col = rib == 0 ? ridge : (rib == 2 ? groove : baseCol);
            int grain = (int)((ProceduralTextureNoise.Hash01(seed, x, y, 121) - 0.5f) * 8f);
            canvas.SetPixel(x, y, col.Offset(grain, grain, grain));
        }
    }
}

public sealed class BackroomsConcreteWallTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_concrete_wall";
    public string DisplayName => "CONCRETE WALL";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol = Rgba32.Rgb(116, 118, 114);
        var seamCol = Rgba32.Rgb(86, 88, 85);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 3, seed, 141);
            float pit = ProceduralTextureNoise.Hash01(seed, x, y, 142);
            int delta = (int)((fbm - 0.5f) * 26f + (pit - 0.5f) * 10f);
            Rgba32 col = baseCol.Offset(delta, delta, delta);

            // Poured formwork horizontal lift seam & subtle tie-hole dots (interior rows for 0/31 seam continuity)
            if (y == h / 4 || y == (3 * h) / 4)
                col = Rgba32.Lerp(col, seamCol, 0.55f);
            if ((x == 6 || x == w - 7) && (y == h / 4 - 4 || y == (3 * h) / 4 - 4))
                col = seamCol;

            canvas.SetPixel(x, y, col);
        }
    }
}

public sealed class BackroomsIndustrialFloorTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_industrial_floor";
    public string DisplayName => "INDUSTRIAL FLOOR";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var baseCol  = Rgba32.Rgb(64, 67, 70);
        var treadHi  = Rgba32.Rgb(76, 80, 84);
        var oilStain = Rgba32.Rgb(42, 43, 40);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Subtle anti-slip diamond/cross micro-tread + worn concrete speckle
            bool tread = ((x + y) % 4 == 0) && ((x - y + 64) % 4 == 0);
            Rgba32 col = tread ? treadHi : baseCol;

            float fbm = ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 3, seed, 161);
            float blotch = ProceduralTextureNoise.SeamlessBlotch(x, y, w, h, 2, seed, 162);
            float oil = ProceduralTextureNoise.Smoothstep(ProceduralTextureNoise.Clamp01(blotch * 0.65f + (fbm - 0.4f) * 0.5f));

            col = Rgba32.Lerp(col, oilStain, oil * 0.6f);
            int grain = (int)((ProceduralTextureNoise.Hash01(seed, x, y, 163) - 0.5f) * 10f);
            canvas.SetPixel(x, y, col.Offset(grain, grain, grain));
        }
    }
}

public sealed class BackroomsPoolTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_pool_tile";
    public string DisplayName => "POOL TILE";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var groutCol = Rgba32.Rgb(166, 198, 202);
        var tileBase = Rgba32.Rgb(224, 240, 240);
        var tileHi   = Rgba32.Rgb(236, 248, 247);

        int cell = Math.Max(4, w / 4);
        int half = cell / 2;
        int tilesPerEdge = Math.Max(1, w / cell);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int sx = (x + half) % w;
            int sy = (y + half) % h;
            bool onGrout = (sx % cell == 0) || (sy % cell == 0);
            if (onGrout)
            {
                canvas.SetPixel(x, y, groutCol);
                continue;
            }

            int tx = (sx / cell) % tilesPerEdge;
            int ty = (sy / cell) % tilesPerEdge;
            float tileVar = (ProceduralTextureNoise.Hash01(seed, tx, ty, 181) - 0.5f) * 10f;
            bool bevel = (sx % cell == 1) || (sy % cell == 1);
            Rgba32 col = bevel ? tileHi : tileBase;
            canvas.SetPixel(x, y, col.Offset((int)tileVar, (int)tileVar, (int)tileVar));
        }
    }
}

public sealed class BackroomsPoolFloorTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_pool_floor";
    public string DisplayName => "POOL FLOOR";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => true;

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var groutCol = Rgba32.Rgb(140, 182, 188);
        var tileBase = Rgba32.Rgb(198, 228, 228);

        int cell = Math.Max(4, w / 8);
        int half = cell / 2;
        int tilesPerEdge = Math.Max(1, w / cell);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int sx = (x + half) % w;
            int sy = (y + half) % h;
            if ((sx % cell == 0) || (sy % cell == 0))
            {
                canvas.SetPixel(x, y, groutCol);
                continue;
            }

            int tx = (sx / cell) % tilesPerEdge;
            int ty = (sy / cell) % tilesPerEdge;
            float varT = (ProceduralTextureNoise.Hash01(seed, tx, ty, 201) - 0.5f) * 14f;
            float shimmer = (ProceduralTextureNoise.SeamlessFbm(x, y, w, h, 8, 2, seed, 202) - 0.5f) * 10f;
            int d = (int)(varT + shimmer);
            canvas.SetPixel(x, y, tileBase.Offset((int)(d * 0.8f), d, d));
        }
    }
}

public sealed class BackroomsDrainGrateTileGenerator : IProceduralTileGenerator
{
    public string Id => "backrooms_drain_grate";
    public string DisplayName => "DRAIN GRATE";
    public string Category => "Backrooms";
    public bool IsSeamlessExpected => false; // Framed threshold trench drain grate

    public void Generate(ProceduralPixelCanvas canvas, int seed)
    {
        int w = canvas.Width, h = canvas.Height;
        var dampTile   = Rgba32.Rgb(166, 198, 202);
        var rimHi      = Rgba32.Rgb(142, 152, 158);
        var rimDark    = Rgba32.Rgb(58, 63, 68);
        var barSteel   = Rgba32.Rgb(108, 115, 122);
        var barHi      = Rgba32.Rgb(132, 140, 148);
        var slotVoid   = Rgba32.Rgb(18, 22, 25);
        var screwHead  = Rgba32.Rgb(160, 168, 174);

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            // Outer 2px damp ceramic collar so it seats naturally next to Poolrooms floor
            if (x < 2 || y < 2 || x >= w - 2 || y >= h - 2)
            {
                int grain = (int)((ProceduralTextureNoise.Hash01(seed, x, y, 221) - 0.5f) * 10f);
                canvas.SetPixel(x, y, dampTile.Offset(grain, grain, grain));
                continue;
            }

            // Metal housing frame (x,y in [2..w-3])
            if (x == 2 || y == 2 || x == w - 3 || y == h - 3)
            {
                canvas.SetPixel(x, y, rimDark);
                continue;
            }
            if (x == 3 || y == 3)
            {
                canvas.SetPixel(x, y, rimHi);
                continue;
            }
            if (x == w - 4 || y == h - 4)
            {
                canvas.SetPixel(x, y, rimDark);
                continue;
            }

            // Center crossbeam stiffener + recessed parallel drainage slots
            int innerX = x - 4;
            int innerY = y - 4;
            int innerW = w - 8;
            int innerH = h - 8;
            bool onSideBar = innerY < 2 || innerY >= innerH - 2;
            bool onCenterBar = Math.Abs(innerX - innerW / 2) <= 0;

            if (onSideBar || onCenterBar)
            {
                int brush = (int)((ProceduralTextureNoise.Hash01(seed, x, y / 2, 222) - 0.5f) * 12f);
                canvas.SetPixel(x, y, barSteel.Offset(brush, brush, brush));
                continue;
            }

            int modY = innerY % 4;
            if (modY == 0)
                canvas.SetPixel(x, y, barHi);
            else if (modY == 1)
                canvas.SetPixel(x, y, barSteel);
            else
                canvas.SetPixel(x, y, slotVoid);
        }

        // Corner fastener screws on the top/bottom side bars
        int[] sx = { 5, w - 7 };
        int[] sy = { 5, h - 7 };
        foreach (int px in sx)
        foreach (int py in sy)
        {
            canvas.SetPixel(px, py, screwHead);
            canvas.SetPixel(px + 1, py + 1, rimDark);
        }
    }
}
