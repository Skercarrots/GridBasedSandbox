using System;
using System.Collections.Generic;

// ─────────────────────────────────────────────────────────────────────────────
//  IProceduralTileGenerator + Catalog + Preview/Atlas Builders
// ─────────────────────────────────────────────────────────────────────────────

public interface IProceduralTileGenerator
{
    string Id { get; }
    string DisplayName { get; }
    string Category { get; }
    bool IsSeamlessExpected { get; }
    void Generate(ProceduralPixelCanvas canvas, int seed);
}

public static class ProceduralTileCatalog
{
    public static IReadOnlyList<IProceduralTileGenerator> GetOverworldTreeGenerators()
    {
        return new IProceduralTileGenerator[]
        {
            new OverworldOakLogSideTileGenerator(),
            new OverworldOakLogTopTileGenerator(),
            new OverworldOakLeavesTileGenerator(),
            new OverworldPineLogSideTileGenerator(),
            new OverworldPineLogTopTileGenerator(),
            new OverworldPineLeavesTileGenerator(),
            new OverworldBirchLogSideTileGenerator(),
            new OverworldBirchLogTopTileGenerator(),
            new OverworldBirchLeavesTileGenerator(),
        };
    }

    /// <summary>
    /// Canonical 8x8 Overworld tree tile layout in Block Atlast.png (Rows 0..1).
    /// Preserves all existing Overworld terrain tiles at (0,0) Stone, (1,0) Dirt,
    /// (2,0) Grass Top, (3,0) Sand, (0,1) Water, (2,1) Grass Side, and leaves
    /// Rows 2..3 free for Backrooms compatibility and (3,3)/(7,7) pure white.
    /// </summary>
    public static IReadOnlyList<(IProceduralTileGenerator gen, int col, int row)> GetOverworldTreeAtlasLayout()
    {
        return new (IProceduralTileGenerator, int, int)[]
        {
            (new OverworldOakLogSideTileGenerator(),   1, 1),
            (new OverworldOakLogTopTileGenerator(),    3, 1),
            (new OverworldOakLeavesTileGenerator(),    4, 0),
            (new OverworldPineLogSideTileGenerator(),  5, 0),
            (new OverworldPineLogTopTileGenerator(),   6, 0),
            (new OverworldPineLeavesTileGenerator(),   7, 0),
            (new OverworldBirchLogSideTileGenerator(), 4, 1),
            (new OverworldBirchLogTopTileGenerator(),  5, 1),
            (new OverworldBirchLeavesTileGenerator(),  6, 1),
        };
    }

    public static IReadOnlyList<IProceduralTileGenerator> GetBackroomsGenerators()
    {
        return new IProceduralTileGenerator[]
        {
            new BackroomsWallpaperTileGenerator(),
            new BackroomsDarkWallpaperTileGenerator(),
            new BackroomsCarpetTileGenerator(),
            new BackroomsStainedCarpetTileGenerator(),
            new BackroomsCeilingTileGenerator(),
            new BackroomsFluorescentLightTileGenerator(),
            new BackroomsRedLightTileGenerator(),
            new BackroomsMetalPanelTileGenerator(),
            new BackroomsPlenumTileGenerator(),
            new BackroomsConcreteWallTileGenerator(),
            new BackroomsIndustrialFloorTileGenerator(),
            new BackroomsPoolTileGenerator(),
            new BackroomsPoolFloorTileGenerator(),
            new BackroomsDrainGrateTileGenerator(),
        };
    }

    public static IReadOnlyList<IProceduralTileGenerator> GetAllGenerators()
    {
        var all = new List<IProceduralTileGenerator>();
        all.AddRange(GetOverworldTreeGenerators());
        all.AddRange(GetBackroomsGenerators());
        return all;
    }

    /// <summary>
    /// Canonical 8x8 atlas layout for BackroomsBlockAtlas.png.
    /// NOTE: Tile (3,3) is intentionally skipped because VoxelBlockType.PlaceholderTile == (3,3).
    /// Rows 0..1 are reserved for Overworld tiles; (7,7) is pure white placeholder.
    /// </summary>
    public static IReadOnlyList<(IProceduralTileGenerator gen, int col, int row)> GetBackroomsAtlasLayout()
    {
        return new (IProceduralTileGenerator, int, int)[]
        {
            (new BackroomsWallpaperTileGenerator(),        0, 2),
            (new BackroomsDarkWallpaperTileGenerator(),    1, 2),
            (new BackroomsCarpetTileGenerator(),           2, 2),
            (new BackroomsStainedCarpetTileGenerator(),    3, 2),
            (new BackroomsCeilingTileGenerator(),          4, 2),
            (new BackroomsFluorescentLightTileGenerator(), 5, 2),
            (new BackroomsRedLightTileGenerator(),         6, 2),
            (new BackroomsMetalPanelTileGenerator(),       7, 2),
            (new BackroomsPlenumTileGenerator(),           0, 3),
            (new BackroomsConcreteWallTileGenerator(),     1, 3),
            (new BackroomsIndustrialFloorTileGenerator(),  2, 3),
            // (3, 3) deliberately reserved/skipped!
            (new BackroomsPoolTileGenerator(),             4, 3),
            (new BackroomsPoolFloorTileGenerator(),        5, 3),
            (new BackroomsDrainGrateTileGenerator(),       6, 3),
        };
    }
}

public static class ProceduralPreviewBuilder
{
    /// <summary>
    /// Builds a zoomed, labeled contact sheet displaying every tile at high magnification.
    /// Transparent cutout pixels are composited onto a soft sky-checkerboard backdrop.
    /// </summary>
    public static ProceduralPixelCanvas BuildContactSheet(
        IReadOnlyList<IProceduralTileGenerator> generators,
        int tileSize = 32,
        int zoom = 6,
        int cols = 3,
        int seed = 1337,
        string headerTitle = null)
    {
        int count = generators.Count;
        int rows = Math.Max(1, (count + cols - 1) / cols);
        int tilePx = tileSize * zoom;
        int cellPad = 16;
        int labelH = 26;
        int headerH = 38;
        int cellW = tilePx + cellPad * 2;
        int cellH = tilePx + labelH + cellPad * 2;

        string title = string.IsNullOrEmpty(headerTitle)
            ? $"PROCEDURAL TILES {tileSize}X{tileSize} (SEED {seed})"
            : $"{headerTitle} {tileSize}X{tileSize} (SEED {seed})";

        var sheet = new ProceduralPixelCanvas(cols * cellW + cellPad, rows * cellH + headerH + cellPad);
        sheet.Fill(Rgba32.Rgb(20, 22, 26));
        sheet.DrawText(cellPad, 12, title, Rgba32.Rgb(235, 215, 130), 2);

        for (int i = 0; i < count; i++)
        {
            var gen = generators[i];
            int col = i % cols;
            int row = i / cols;

            int cx = cellPad + col * cellW;
            int cy = headerH + row * cellH;

            sheet.FillRect(cx, cy, cellW - cellPad, cellH - cellPad, Rgba32.Rgb(32, 35, 42));
            sheet.StrokeRect(cx, cy, cellW - cellPad, cellH - cellPad, 1, Rgba32.Rgb(60, 66, 78));

            var tile = new ProceduralPixelCanvas(tileSize, tileSize);
            gen.Generate(tile, seed);
            var zoomed = tile.UpscaleNearest(zoom);
            sheet.BlitOverCheckerboard(zoomed, cx + cellPad / 2, cy + 6, Math.Max(4, zoom));

            sheet.DrawText(cx + cellPad / 2, cy + 12 + tilePx, gen.DisplayName, Rgba32.Rgb(220, 226, 235), 1);
        }

        return sheet;
    }

    /// <summary>
    /// Builds a 3x3 tiled sheet for every generator to visually expose any tiling seams.
    /// </summary>
    public static ProceduralPixelCanvas BuildTilingVerificationSheet(
        IReadOnlyList<IProceduralTileGenerator> generators,
        int tileSize = 32,
        int zoom = 2,
        int cols = 3,
        int seed = 1337,
        string headerTitle = null)
    {
        int count = generators.Count;
        int rows = Math.Max(1, (count + cols - 1) / cols);
        int tiledPx = tileSize * 3 * zoom;
        int pad = 14;
        int labelH = 22;
        int headerH = 38;
        int cellW = tiledPx + pad * 2;
        int cellH = tiledPx + labelH + pad * 2;

        string title = string.IsNullOrEmpty(headerTitle)
            ? "3X3 SEAMLESS TILING CHECK"
            : $"{headerTitle} 3X3 TILING CHECK";

        var sheet = new ProceduralPixelCanvas(cols * cellW + pad, rows * cellH + headerH + pad);
        sheet.Fill(Rgba32.Rgb(18, 20, 24));
        sheet.DrawText(pad, 12, title, Rgba32.Rgb(120, 220, 240), 2);

        for (int i = 0; i < count; i++)
        {
            var gen = generators[i];
            int col = i % cols;
            int row = i / cols;

            int cx = pad + col * cellW;
            int cy = headerH + row * cellH;

            sheet.FillRect(cx, cy, cellW - pad, cellH - pad, Rgba32.Rgb(28, 31, 37));

            var tile = new ProceduralPixelCanvas(tileSize, tileSize);
            gen.Generate(tile, seed);
            var tiled = tile.Tile(3, 3).UpscaleNearest(zoom);
            sheet.BlitOverCheckerboard(tiled, cx + pad / 2, cy + 6, Math.Max(4, zoom * 2));

            string tag = gen.IsSeamlessExpected ? "SEAMLESS" : "FRAMED";
            sheet.DrawText(cx + pad / 2, cy + 10 + tiledPx, $"{gen.DisplayName} ({tag})", Rgba32.Rgb(200, 208, 220), 1);
        }

        return sheet;
    }

    /// <summary>
    /// Builds the 8x8 Overworld Block Atlast.png (128x128 at 16px/tile by default), preserving all
    /// existing terrain tiles in (0,0) Stone, (1,0) Dirt, (2,0) Grass Top, (3,0) Sand, (0,1) Water,
    /// and (2,1) Grass Side from <paramref name="existingOverworld"/> (either legacy 4x4 or 8x8),
    /// baking all procedural Overworld tree tiles into Rows 0..1 without overlapping existing slots,
    /// and guaranteeing (3,3) and (7,7) stay pure white placeholder tiles.
    /// </summary>
    public static ProceduralPixelCanvas BuildOverworld8x8Atlas(
        ProceduralPixelCanvas existingOverworld,
        int existingGridSize = 4,
        int tileSize = 16,
        int seed = 1337)
    {
        const int atlasGrid = 8;
        int totalPx = atlasGrid * tileSize;
        var atlas = new ProceduralPixelCanvas(totalPx, totalPx);
        atlas.Fill(Rgba32.Rgb(255, 255, 255));

        if (existingOverworld != null && existingGridSize > 0)
        {
            int srcTileW = Math.Max(1, existingOverworld.Width / existingGridSize);
            int srcTileH = Math.Max(1, existingOverworld.Height / existingGridSize);

            // Preserve the 6 original Overworld terrain tiles at their exact canonical (col, row) addresses
            (int col, int row)[] preserved =
            {
                (0, 0), // Stone
                (1, 0), // Dirt
                (2, 0), // Grass Top
                (3, 0), // Sand
                (0, 1), // Water
                (2, 1), // Grass Side
            };

            foreach (var (c, r) in preserved)
            {
                if (c >= existingGridSize || r >= existingGridSize) continue;
                var sub = new ProceduralPixelCanvas(srcTileW, srcTileH);
                for (int y = 0; y < srcTileH; y++)
                for (int x = 0; x < srcTileW; x++)
                    sub.SetPixel(x, y, existingOverworld.GetPixel(c * srcTileW + x, r * srcTileH + y));

                if (srcTileW == tileSize && srcTileH == tileSize)
                {
                    atlas.Blit(sub, c * tileSize, r * tileSize);
                }
                else
                {
                    // Nearest-neighbor resample (works for both upscaling and downscaling)
                    for (int dy = 0; dy < tileSize; dy++)
                    for (int dx = 0; dx < tileSize; dx++)
                    {
                        int sx = dx * srcTileW / tileSize;
                        int sy = dy * srcTileH / tileSize;
                        atlas.SetPixel(c * tileSize + dx, r * tileSize + dy, sub.GetPixel(sx, sy));
                    }
                }
            }
        }

        // Bake all Overworld tree tiles cleanly into Rows 0..1
        foreach (var (gen, col, row) in ProceduralTileCatalog.GetOverworldTreeAtlasLayout())
        {
            if (gen == null) continue;
            var tile = new ProceduralPixelCanvas(tileSize, tileSize);
            gen.Generate(tile, seed);
            atlas.Blit(tile, col * tileSize, row * tileSize);
        }

        // Guarantee reserved placeholder tiles (3,3) and (7,7) stay pure white
        atlas.FillRect(3 * tileSize, 3 * tileSize, tileSize, tileSize, Rgba32.Rgb(255, 255, 255));
        atlas.FillRect(7 * tileSize, 7 * tileSize, tileSize, tileSize, Rgba32.Rgb(255, 255, 255));
        return atlas;
    }

    /// <summary>
    /// Packs selected generators into a square N x N tile atlas while reserving (N-1, N-1) as pure white placeholder.
    /// </summary>
    public static ProceduralPixelCanvas BuildAtlas(
        IReadOnlyList<(IProceduralTileGenerator gen, int col, int row)> layout,
        int atlasGridSize = 4,
        int tileSize = 32,
        int seed = 1337)
    {
        int totalPx = atlasGridSize * tileSize;
        var atlas = new ProceduralPixelCanvas(totalPx, totalPx);
        atlas.Fill(Rgba32.Rgb(255, 255, 255));

        foreach (var (gen, col, row) in layout)
        {
            if (gen == null) continue;
            var tile = new ProceduralPixelCanvas(tileSize, tileSize);
            gen.Generate(tile, seed);
            atlas.Blit(tile, col * tileSize, row * tileSize);
        }

        // Guarantee reserved bottom-right placeholder tile stays pure white
        atlas.FillRect((atlasGridSize - 1) * tileSize, (atlasGridSize - 1) * tileSize, tileSize, tileSize, Rgba32.Rgb(255, 255, 255));
        return atlas;
    }

    /// <summary>
    /// Builds the full 8x8 BackroomsBlockAtlas (256x256 at 32px/tile), optionally preserving Overworld
    /// tiles from an existing 4x4 or 8x8 Overworld atlas canvas in rows 0..1 and placing all 14 Backrooms
    /// tiles in rows 2..3.
    /// </summary>
    public static ProceduralPixelCanvas BuildBackrooms8x8Atlas(
        ProceduralPixelCanvas overworldAtlas = null,
        int tileSize = 32,
        int seed = 1337,
        int overworldGridSize = 0)
    {
        var atlas = BuildAtlas(ProceduralTileCatalog.GetBackroomsAtlasLayout(), atlasGridSize: 8, tileSize: tileSize, seed: seed);

        if (overworldAtlas != null)
        {
            // Auto-detect legacy 4x4 (64x64) vs upgraded 8x8 (128x128+) when not explicitly supplied
            int grid = overworldGridSize > 0
                ? overworldGridSize
                : (overworldAtlas.Width >= 128 ? 8 : 4);
            int srcTileW = Math.Max(1, overworldAtlas.Width / grid);
            int srcTileH = Math.Max(1, overworldAtlas.Height / grid);
            int maxCols = Math.Min(8, grid);

            // Copy rows 0..1 from Overworld atlas so Overworld terrain & trees render cleanly if placed
            for (int r = 0; r < 2; r++)
            for (int c = 0; c < maxCols; c++)
            {
                for (int dy = 0; dy < tileSize; dy++)
                for (int dx = 0; dx < tileSize; dx++)
                {
                    int sx = dx * srcTileW / tileSize;
                    int sy = dy * srcTileH / tileSize;
                    atlas.SetPixel(c * tileSize + dx, r * tileSize + dy, overworldAtlas.GetPixel(c * srcTileW + sx, r * srcTileH + sy));
                }
            }
        }

        // Keep (3,3) white too just in case anything queries PlaceholderTile=(3,3)
        atlas.FillRect(3 * tileSize, 3 * tileSize, tileSize, tileSize, Rgba32.Rgb(255, 255, 255));
        atlas.FillRect(7 * tileSize, 7 * tileSize, tileSize, tileSize, Rgba32.Rgb(255, 255, 255));
        return atlas;
    }
}
