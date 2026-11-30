using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelSoftwareThumbnailer — Pure-CPU, zero-GPU orthographic raycast
//  renderer for MicroVoxelModelAsset.
//
//  • Works identically in Unity -batchmode -nographics (no PreviewRenderUtility).
//  • Produces crisp 128×128 isometric Sprite thumbnails for ItemData / DevMenu.
//  • Produces 768×192 4-view QA contact sheets (Iso | Front +Z | Right +X | Top +Y)
//    with [0..1]³ bounding wireframes & axis indicators so AI agents and engineers
//    can visually inspect geometry, grounding, and orientation deterministically.
// ─────────────────────────────────────────────────────────────────────────────

public static class MicroVoxelSoftwareThumbnailer
{
    private static readonly float[] FaceShades = { 1.00f, 0.72f, 0.88f, 0.84f, 0.76f, 0.82f };

    /// <summary>
    /// Renders a 128×128 CPU isometric icon PNG and imports it as a Sprite asset.
    /// </summary>
    public static Sprite RenderAndSaveIconSprite(MicroVoxelModelAsset model, string pngAssetPath, int size = 128)
    {
        if (model == null || string.IsNullOrEmpty(pngAssetPath)) return null;

        byte[] pngBytes = RenderIsometricIconPng(model, size);
        if (pngBytes == null || pngBytes.Length == 0) return null;

        string dir = Path.GetDirectoryName(pngAssetPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(pngAssetPath, pngBytes);
        AssetDatabase.ImportAsset(pngAssetPath, ImportAssetOptions.ForceUpdate);

        if (AssetImporter.GetAtPath(pngAssetPath) is TextureImporter ti)
        {
            ti.textureType        = TextureImporterType.Sprite;
            ti.spriteImportMode   = SpriteImportMode.Single;
            ti.filterMode         = FilterMode.Point;
            ti.mipmapEnabled      = false;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.alphaIsTransparency = true;
            ti.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(pngAssetPath);
    }

    /// <summary>
    /// Renders a 128×128 (default) isometric icon with transparent background directly to PNG bytes.
    /// </summary>
    public static byte[] RenderIsometricIconPng(MicroVoxelModelAsset model, int size = 128)
    {
        if (model == null) return null;
        model.EnsureValid();

        byte[] grid = model.BuildCombinedGrid(visibleOnly: false, out Dictionary<int, byte> overrides);
        int res = model.resolution;
        if (!TryComputeCombinedBounds(grid, res, out Vector3 bMin, out Vector3 bMax))
            return null;

        var pixels = new Color32[size * size];
        var depth  = new float[size * size];
        ClearBuffer(pixels, depth, new Color32(0, 0, 0, 0));

        Vector3 center = (bMin + bMax) * 0.5f;
        Vector3 ext = bMax - bMin;
        float radius = Mathf.Max(0.35f, ext.magnitude * 0.56f);

        // Front-right-top isometric angle so authored +Z (front) and +X (right) are both visible
        Vector3 camDir = new Vector3(0.75f, 0.58f, 0.85f).normalized;
        RenderOrthoPanel(
            grid, overrides, res, model.palette, model.paletteEmissive, model.enableMicroAO,
            pixels, depth, size, size,
            panelX: 0, panelY: 0, panelW: size, panelH: size,
            target: center, camOffsetDir: camDir, upHint: Vector3.up, orthoHalfExtent: radius,
            drawBoundsWireframe: false, drawAxes: false, drawFloorGrid: false);

        return EncodeBottomUpPng(pixels, size, size);
    }

    /// <summary>
    /// Renders a 4-view visual QA contact sheet (Iso | Front +Z | Right +X | Top +Y)
    /// and saves it to <paramref name="outputPngPath"/> (e.g., Logs/MicroVoxel/previews/Prop_sheet.png).
    /// </summary>
    public static bool RenderAndSaveQaContactSheet(MicroVoxelModelAsset model, string outputPngPath, int panelSize = 192)
    {
        if (model == null || string.IsNullOrEmpty(outputPngPath)) return false;

        byte[] png = RenderQaContactSheetPng(model, panelSize);
        if (png == null || png.Length == 0) return false;

        string dir = Path.GetDirectoryName(outputPngPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(outputPngPath, png);
        return true;
    }

    public static byte[] RenderQaContactSheetPng(MicroVoxelModelAsset model, int panelSize = 192)
    {
        if (model == null) return null;
        model.EnsureValid();

        byte[] grid = model.BuildCombinedGrid(visibleOnly: false, out Dictionary<int, byte> overrides);
        int res = model.resolution;

        int width  = panelSize * 4;
        int height = panelSize;

        var pixels = new Color32[width * height];
        var depth  = new float[width * height];
        ClearBuffer(pixels, depth, new Color32(28, 31, 38, 255));

        Vector3 center = new Vector3(0.5f, 0.5f, 0.5f);

        // Panel 0: Isometric 3/4 view showing Front (+Z), Right (+X), and Top (+Y)
        RenderOrthoPanel(
            grid, overrides, res, model.palette, model.paletteEmissive, model.enableMicroAO,
            pixels, depth, width, height,
            panelX: 0 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: new Vector3(0.80f, 0.62f, 0.88f).normalized,
            upHint: Vector3.up, orthoHalfExtent: 0.92f,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: true);
        DrawTinyLabel(pixels, width, height, 0 * panelSize + 6, panelSize - 12, "ISO", new Color32(235, 240, 250, 255));

        // Panel 1: Front view (camera at +Z looking toward -Z; right = -X, up = +Y)
        RenderOrthoPanel(
            grid, overrides, res, model.palette, model.paletteEmissive, model.enableMicroAO,
            pixels, depth, width, height,
            panelX: 1 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.forward,
            upHint: Vector3.up, orthoHalfExtent: 0.68f,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: false);
        DrawTinyLabel(pixels, width, height, 1 * panelSize + 6, panelSize - 12, "FRONT +Z", new Color32(120, 185, 255, 255));

        // Panel 2: Right side profile (camera at +X looking toward -X; +Z is to the left)
        RenderOrthoPanel(
            grid, overrides, res, model.palette, model.paletteEmissive, model.enableMicroAO,
            pixels, depth, width, height,
            panelX: 2 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.right,
            upHint: Vector3.up, orthoHalfExtent: 0.68f,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: false);
        DrawTinyLabel(pixels, width, height, 2 * panelSize + 6, panelSize - 12, "RIGHT +X", new Color32(255, 130, 130, 255));

        // Panel 3: Top-down plan view (camera at +Y looking down; +Z up, +X right)
        RenderOrthoPanel(
            grid, overrides, res, model.palette, model.paletteEmissive, model.enableMicroAO,
            pixels, depth, width, height,
            panelX: 3 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.up,
            upHint: Vector3.forward, orthoHalfExtent: 0.68f,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: true);
        DrawTinyLabel(pixels, width, height, 3 * panelSize + 6, panelSize - 12, "TOP +Y", new Color32(130, 245, 145, 255));

        // Vertical divider bars between panels
        Color32 sep = new Color32(68, 74, 88, 255);
        for (int p = 1; p < 4; p++)
        {
            int sx = p * panelSize;
            for (int y = 0; y < height; y++)
                pixels[y * width + sx] = sep;
        }

        return EncodeBottomUpPng(pixels, width, height);
    }

    // ── Multi-Cell Unified Icon & 4-View QA Contact Sheet ────────────────────

    /// <summary>
    /// Renders a unified isometric Sprite icon for a multi-cell <see cref="MicroVoxelAuthoring.MicroVoxelMultiGrid"/>.
    /// </summary>
    public static Sprite RenderAndSaveMultiCellIconSprite(
        MicroVoxelAuthoring.MicroVoxelMultiGrid grid,
        List<Color32> palette,
        List<bool> paletteEmissive,
        bool enableMicroAO,
        string pngAssetPath,
        int size = 128)
    {
        if (grid == null || string.IsNullOrEmpty(pngAssetPath)) return null;
        if (!grid.TryComputeWorldBounds(out Vector3 bMin, out Vector3 bMax)) return null;

        var pixels = new Color32[size * size];
        var depth  = new float[size * size];
        ClearBuffer(pixels, depth, new Color32(0, 0, 0, 0));

        Vector3 center = (bMin + bMax) * 0.5f;
        Vector3 ext = bMax - bMin;
        float radius = Mathf.Max(0.45f, ext.magnitude * 0.56f);

        Vector3 camDir = new Vector3(0.75f, 0.58f, 0.85f).normalized;
        RenderMultiCellOrthoPanel(
            grid, palette, paletteEmissive, enableMicroAO,
            pixels, depth, size, size,
            panelX: 0, panelY: 0, panelW: size, panelH: size,
            target: center, camOffsetDir: camDir, upHint: Vector3.up, orthoHalfExtent: radius,
            drawBoundsWireframe: false, drawAxes: false, drawFloorGrid: false);

        byte[] pngBytes = EncodeBottomUpPng(pixels, size, size);
        if (pngBytes == null || pngBytes.Length == 0) return null;

        string dir = Path.GetDirectoryName(pngAssetPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(pngAssetPath, pngBytes);
        AssetDatabase.ImportAsset(pngAssetPath, ImportAssetOptions.ForceUpdate);

        if (AssetImporter.GetAtPath(pngAssetPath) is TextureImporter ti)
        {
            ti.textureType        = TextureImporterType.Sprite;
            ti.spriteImportMode   = SpriteImportMode.Single;
            ti.filterMode         = FilterMode.Point;
            ti.mipmapEnabled      = false;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.alphaIsTransparency = true;
            ti.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(pngAssetPath);
    }

    /// <summary>
    /// Renders a unified 4-view QA contact sheet (Iso | Front +Z | Right +X | Top +Y)
    /// for a multi-cell assembly with [0..sx] × [0..sy] × [0..sz] unit-cell wireframes.
    /// </summary>
    public static bool RenderAndSaveMultiCellQaContactSheet(
        MicroVoxelAuthoring.MicroVoxelMultiGrid grid,
        List<Color32> palette,
        List<bool> paletteEmissive,
        bool enableMicroAO,
        string outputPngPath,
        int panelSize = 192)
    {
        if (grid == null || string.IsNullOrEmpty(outputPngPath)) return false;

        int width  = panelSize * 4;
        int height = panelSize;

        var pixels = new Color32[width * height];
        var depth  = new float[width * height];
        ClearBuffer(pixels, depth, new Color32(28, 31, 38, 255));

        Vector3 dims   = new Vector3(grid.GridSize.x, grid.GridSize.y, grid.GridSize.z);
        Vector3 center = dims * 0.5f;
        float isoExtent   = Mathf.Max(0.92f, dims.magnitude * 0.56f);
        float frontExtent = Mathf.Max(0.68f, Mathf.Max(dims.x, dims.y) * 0.65f);
        float sideExtent  = Mathf.Max(0.68f, Mathf.Max(dims.z, dims.y) * 0.65f);
        float topExtent   = Mathf.Max(0.68f, Mathf.Max(dims.x, dims.z) * 0.65f);

        RenderMultiCellOrthoPanel(
            grid, palette, paletteEmissive, enableMicroAO,
            pixels, depth, width, height,
            panelX: 0 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: new Vector3(0.80f, 0.62f, 0.88f).normalized,
            upHint: Vector3.up, orthoHalfExtent: isoExtent,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: true);
        DrawTinyLabel(pixels, width, height, 0 * panelSize + 6, panelSize - 12, "ISO", new Color32(235, 240, 250, 255));

        RenderMultiCellOrthoPanel(
            grid, palette, paletteEmissive, enableMicroAO,
            pixels, depth, width, height,
            panelX: 1 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.forward,
            upHint: Vector3.up, orthoHalfExtent: frontExtent,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: false);
        DrawTinyLabel(pixels, width, height, 1 * panelSize + 6, panelSize - 12, "FRONT +Z", new Color32(120, 185, 255, 255));

        RenderMultiCellOrthoPanel(
            grid, palette, paletteEmissive, enableMicroAO,
            pixels, depth, width, height,
            panelX: 2 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.right,
            upHint: Vector3.up, orthoHalfExtent: sideExtent,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: false);
        DrawTinyLabel(pixels, width, height, 2 * panelSize + 6, panelSize - 12, "RIGHT +X", new Color32(255, 130, 130, 255));

        RenderMultiCellOrthoPanel(
            grid, palette, paletteEmissive, enableMicroAO,
            pixels, depth, width, height,
            panelX: 3 * panelSize, panelY: 0, panelW: panelSize, panelH: panelSize,
            target: center, camOffsetDir: Vector3.up,
            upHint: Vector3.forward, orthoHalfExtent: topExtent,
            drawBoundsWireframe: true, drawAxes: true, drawFloorGrid: true);
        DrawTinyLabel(pixels, width, height, 3 * panelSize + 6, panelSize - 12, "TOP +Y", new Color32(130, 245, 145, 255));

        Color32 sep = new Color32(68, 74, 88, 255);
        for (int p = 1; p < 4; p++)
        {
            int sx = p * panelSize;
            for (int y = 0; y < height; y++)
                pixels[y * width + sx] = sep;
        }

        byte[] png = EncodeBottomUpPng(pixels, width, height);
        if (png == null || png.Length == 0) return false;

        string dir = Path.GetDirectoryName(outputPngPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputPngPath, png);
        return true;
    }

    private static void RenderMultiCellOrthoPanel(
        MicroVoxelAuthoring.MicroVoxelMultiGrid grid,
        List<Color32> palette,
        List<bool> paletteEmissive,
        bool enableMicroAO,
        Color32[] pixels,
        float[] depth,
        int imgW,
        int imgH,
        int panelX,
        int panelY,
        int panelW,
        int panelH,
        Vector3 target,
        Vector3 camOffsetDir,
        Vector3 upHint,
        float orthoHalfExtent,
        bool drawBoundsWireframe,
        bool drawAxes,
        bool drawFloorGrid)
    {
        Vector3 forward = (-camOffsetDir).normalized;
        Vector3 right = Vector3.Cross(upHint, forward);
        if (right.sqrMagnitude < 1e-6f)
            right = Vector3.Cross(Vector3.forward, forward);
        right.Normalize();
        Vector3 up = Vector3.Cross(forward, right).normalized;

        float camDist = Mathf.Max(6f, orthoHalfExtent * 4f);
        Vector3 camOriginCenter = target - forward * camDist;
        Vector3 lightDir = new Vector3(0.45f, 0.78f, 0.42f).normalized;

        for (int py = 0; py < panelH; py++)
        {
            float ny = ((py + 0.5f) / panelH) * 2f - 1f;
            int imgRow = (panelY + py) * imgW;

            for (int px = 0; px < panelW; px++)
            {
                float nx = ((px + 0.5f) / panelW) * 2f - 1f;
                Vector3 rayOrigin = camOriginCenter + right * (nx * orthoHalfExtent) + up * (ny * orthoHalfExtent);
                var ray = new Ray(rayOrigin, forward);

                if (grid.Raycast(ray, out MicroVoxelHit hit) && hit.Hit)
                {
                    byte colIdx = grid.GetFaceColor(hit.VoxelCoord.x, hit.VoxelCoord.y, hit.VoxelCoord.z, hit.FaceDir);
                    Color32 baseCol = ResolvePaletteColor(palette, colIdx);
                    bool isEmissive = colIdx != 0 && paletteEmissive != null && colIdx < paletteEmissive.Count && paletteEmissive[colIdx];

                    float lighting;
                    if (isEmissive)
                    {
                        lighting = 1.08f;
                    }
                    else
                    {
                        float shade = FaceShades[Mathf.Clamp(hit.FaceDir, 0, 5)];
                        Vector3 nrm = new Vector3(hit.HitNormal.x, hit.HitNormal.y, hit.HitNormal.z);
                        float ndl = Mathf.Clamp01(Vector3.Dot(nrm, lightDir));
                        lighting = shade * (0.76f + 0.28f * ndl);

                        if (enableMicroAO)
                            lighting *= SampleMultiHitMicroAO(grid, hit.VoxelCoord, hit.HitNormal, hit.FaceDir);
                    }

                    byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.r * lighting), 0, 255);
                    byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.g * lighting), 0, 255);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.b * lighting), 0, 255);

                    int dst = imgRow + panelX + px;
                    pixels[dst] = new Color32(r, g, b, 255);
                    depth[dst]  = hit.Distance;
                }
            }
        }

        bool Project(Vector3 p, out float sx, out float sy, out float d)
        {
            Vector3 rel = p - camOriginCenter;
            d = Vector3.Dot(rel, forward);
            float u = Vector3.Dot(rel, right) / orthoHalfExtent;
            float v = Vector3.Dot(rel, up) / orthoHalfExtent;
            sx = panelX + (u * 0.5f + 0.5f) * panelW;
            sy = panelY + (v * 0.5f + 0.5f) * panelH;
            return true;
        }

        void Line3D(Vector3 a, Vector3 b, Color32 col, bool depthTest)
        {
            Project(a, out float x0, out float y0, out float d0);
            Project(b, out float x1, out float y1, out float d1);
            DrawLine2D(pixels, depth, imgW, imgH, panelX, panelY, panelW, panelH, x0, y0, d0, x1, y1, d1, col, depthTest);
        }

        float gx = grid.GridSize.x, gy = grid.GridSize.y, gz = grid.GridSize.z;

        if (drawFloorGrid)
        {
            Color32 gridCol = new Color32(58, 64, 76, 160);
            for (int x = 1; x < grid.GridSize.x * 2; x++)
                Line3D(new Vector3(x * 0.5f, 0f, 0f), new Vector3(x * 0.5f, 0f, gz), gridCol, true);
            for (int z = 1; z < grid.GridSize.z * 2; z++)
                Line3D(new Vector3(0f, 0f, z * 0.5f), new Vector3(gx, 0f, z * 0.5f), gridCol, true);
        }

        if (drawBoundsWireframe)
        {
            Color32 boxCol = new Color32(115, 136, 165, 175);
            Color32 sliceCol = new Color32(165, 145, 95, 140);

            // Outer assembly bounding box
            Vector3 p000 = new Vector3(0, 0, 0),   p100 = new Vector3(gx, 0, 0);
            Vector3 p101 = new Vector3(gx, 0, gz), p001 = new Vector3(0, 0, gz);
            Vector3 p010 = new Vector3(0, gy, 0),  p110 = new Vector3(gx, gy, 0);
            Vector3 p111 = new Vector3(gx, gy, gz),p011 = new Vector3(0, gy, gz);

            Line3D(p000, p100, boxCol, true); Line3D(p100, p101, boxCol, true);
            Line3D(p101, p001, boxCol, true); Line3D(p001, p000, boxCol, true);
            Line3D(p010, p110, boxCol, true); Line3D(p110, p111, boxCol, true);
            Line3D(p111, p011, boxCol, true); Line3D(p011, p010, boxCol, true);
            Line3D(p000, p010, boxCol, true); Line3D(p100, p110, boxCol, true);
            Line3D(p101, p111, boxCol, true); Line3D(p001, p011, boxCol, true);

            // Subtle amber cell-slice seams at interior integer boundaries
            for (int cx = 1; cx < grid.GridSize.x; cx++)
            {
                Line3D(new Vector3(cx, 0, 0),  new Vector3(cx, 0, gz),  sliceCol, true);
                Line3D(new Vector3(cx, gy, 0), new Vector3(cx, gy, gz), sliceCol, true);
                Line3D(new Vector3(cx, 0, 0),  new Vector3(cx, gy, 0),  sliceCol, true);
                Line3D(new Vector3(cx, 0, gz), new Vector3(cx, gy, gz), sliceCol, true);
            }
            for (int cy = 1; cy < grid.GridSize.y; cy++)
            {
                Line3D(new Vector3(0, cy, 0),  new Vector3(gx, cy, 0),  sliceCol, true);
                Line3D(new Vector3(0, cy, gz), new Vector3(gx, cy, gz), sliceCol, true);
                Line3D(new Vector3(0, cy, 0),  new Vector3(0, cy, gz),  sliceCol, true);
                Line3D(new Vector3(gx, cy, 0), new Vector3(gx, cy, gz), sliceCol, true);
            }
            for (int cz = 1; cz < grid.GridSize.z; cz++)
            {
                Line3D(new Vector3(0, 0, cz),  new Vector3(gx, 0, cz),  sliceCol, true);
                Line3D(new Vector3(0, gy, cz), new Vector3(gx, gy, cz), sliceCol, true);
                Line3D(new Vector3(0, 0, cz),  new Vector3(0, gy, cz),  sliceCol, true);
                Line3D(new Vector3(gx, 0, cz), new Vector3(gx, gy, cz), sliceCol, true);
            }
        }

        if (drawAxes)
        {
            Line3D(Vector3.zero, new Vector3(0.35f, 0f, 0f), new Color32(235, 75, 75, 255), depthTest: true);
            Line3D(Vector3.zero, new Vector3(0f, 0.35f, 0f), new Color32(80, 230, 95, 255), depthTest: true);
            Line3D(Vector3.zero, new Vector3(0f, 0f, 0.35f), new Color32(85, 155, 255, 255), depthTest: true);
        }
    }

    private static float SampleMultiHitMicroAO(
        MicroVoxelAuthoring.MicroVoxelMultiGrid grid, Vector3Int cell, Vector3Int normal, int faceDir)
    {
        Vector3Int front = cell + normal;
        MicroVoxelOperations.GetFaceTangents(faceDir, out Vector3Int u, out Vector3Int v);

        int occ = 0;
        if (grid.GetVoxel(front.x + u.x, front.y + u.y, front.z + u.z) != 0) occ++;
        if (grid.GetVoxel(front.x - u.x, front.y - u.y, front.z - u.z) != 0) occ++;
        if (grid.GetVoxel(front.x + v.x, front.y + v.y, front.z + v.z) != 0) occ++;
        if (grid.GetVoxel(front.x - v.x, front.y - v.y, front.z - v.z) != 0) occ++;

        return 1f - occ * 0.065f;
    }

    // ── Orthographic CPU Raycaster & Overlay Rasterizer ──────────────────────

    private static void RenderOrthoPanel(
        byte[] grid,
        Dictionary<int, byte> overrides,
        int res,
        List<Color32> palette,
        List<bool> paletteEmissive,
        bool enableMicroAO,
        Color32[] pixels,
        float[] depth,
        int imgW,
        int imgH,
        int panelX,
        int panelY,
        int panelW,
        int panelH,
        Vector3 target,
        Vector3 camOffsetDir,
        Vector3 upHint,
        float orthoHalfExtent,
        bool drawBoundsWireframe,
        bool drawAxes,
        bool drawFloorGrid)
    {
        Vector3 forward = (-camOffsetDir).normalized;
        Vector3 right = Vector3.Cross(upHint, forward);
        if (right.sqrMagnitude < 1e-6f)
            right = Vector3.Cross(Vector3.forward, forward);
        right.Normalize();
        Vector3 up = Vector3.Cross(forward, right).normalized;

        const float camDist = 3.5f;
        Vector3 camOriginCenter = target - forward * camDist;

        // Subtle directional key light aligned slightly with viewer for clear 3D form readability
        Vector3 lightDir = new Vector3(0.45f, 0.78f, 0.42f).normalized;

        for (int py = 0; py < panelH; py++)
        {
            float ny = ((py + 0.5f) / panelH) * 2f - 1f;
            int imgRow = (panelY + py) * imgW;

            for (int px = 0; px < panelW; px++)
            {
                float nx = ((px + 0.5f) / panelW) * 2f - 1f;
                Vector3 rayOrigin = camOriginCenter + right * (nx * orthoHalfExtent) + up * (ny * orthoHalfExtent);
                var ray = new Ray(rayOrigin, forward);

                if (MicroVoxelRaycaster.RaycastGrid(grid, res, ray, 0, out MicroVoxelHit hit) && hit.Hit)
                {
                    byte colIdx = ResolveFaceColor(grid, overrides, res, hit.VoxelCoord, hit.FaceDir);
                    Color32 baseCol = ResolvePaletteColor(palette, colIdx);
                    bool isEmissive = colIdx != 0 && paletteEmissive != null && colIdx < paletteEmissive.Count && paletteEmissive[colIdx];

                    float lighting;
                    if (isEmissive)
                    {
                        lighting = 1.08f; // Self-lit glow without directional shadow darkening
                    }
                    else
                    {
                        float shade = FaceShades[Mathf.Clamp(hit.FaceDir, 0, 5)];
                        Vector3 nrm = new Vector3(hit.HitNormal.x, hit.HitNormal.y, hit.HitNormal.z);
                        float ndl = Mathf.Clamp01(Vector3.Dot(nrm, lightDir));
                        lighting = shade * (0.76f + 0.28f * ndl);

                        if (enableMicroAO)
                            lighting *= SampleHitMicroAO(grid, res, hit.VoxelCoord, hit.HitNormal, hit.FaceDir);
                    }

                    byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.r * lighting), 0, 255);
                    byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.g * lighting), 0, 255);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(baseCol.b * lighting), 0, 255);

                    int dst = imgRow + panelX + px;
                    pixels[dst] = new Color32(r, g, b, 255);
                    depth[dst]  = hit.Distance;
                }
            }
        }

        // Helper: project 3D model point to panel pixel + depth
        bool Project(Vector3 p, out float sx, out float sy, out float d)
        {
            Vector3 rel = p - camOriginCenter;
            d = Vector3.Dot(rel, forward);
            float u = Vector3.Dot(rel, right) / orthoHalfExtent;
            float v = Vector3.Dot(rel, up) / orthoHalfExtent;
            sx = panelX + (u * 0.5f + 0.5f) * panelW;
            sy = panelY + (v * 0.5f + 0.5f) * panelH;
            return true;
        }

        void Line3D(Vector3 a, Vector3 b, Color32 col, bool depthTest)
        {
            Project(a, out float x0, out float y0, out float d0);
            Project(b, out float x1, out float y1, out float d1);
            DrawLine2D(pixels, depth, imgW, imgH, panelX, panelY, panelW, panelH, x0, y0, d0, x1, y1, d1, col, depthTest);
        }

        if (drawFloorGrid)
        {
            Color32 gridCol = new Color32(58, 64, 76, 160);
            for (int i = 1; i < 4; i++)
            {
                float t = i * 0.25f;
                Line3D(new Vector3(t, 0f, 0f), new Vector3(t, 0f, 1f), gridCol, depthTest: true);
                Line3D(new Vector3(0f, 0f, t), new Vector3(1f, 0f, t), gridCol, depthTest: true);
            }
        }

        if (drawBoundsWireframe)
        {
            Color32 boxCol = new Color32(115, 136, 165, 170);
            Vector3 p000 = new Vector3(0, 0, 0), p100 = new Vector3(1, 0, 0);
            Vector3 p101 = new Vector3(1, 0, 1), p001 = new Vector3(0, 0, 1);
            Vector3 p010 = new Vector3(0, 1, 0), p110 = new Vector3(1, 1, 0);
            Vector3 p111 = new Vector3(1, 1, 1), p011 = new Vector3(0, 1, 1);

            Line3D(p000, p100, boxCol, true); Line3D(p100, p101, boxCol, true);
            Line3D(p101, p001, boxCol, true); Line3D(p001, p000, boxCol, true);
            Line3D(p010, p110, boxCol, true); Line3D(p110, p111, boxCol, true);
            Line3D(p111, p011, boxCol, true); Line3D(p011, p010, boxCol, true);
            Line3D(p000, p010, boxCol, true); Line3D(p100, p110, boxCol, true);
            Line3D(p101, p111, boxCol, true); Line3D(p001, p011, boxCol, true);
        }

        if (drawAxes)
        {
            // Origin axis stubs along [0..1]^3 edges (+X red, +Y green, +Z blue), depth-tested so silhouettes stay crisp
            Line3D(Vector3.zero, new Vector3(0.32f, 0f, 0f), new Color32(235, 75, 75, 255), depthTest: true);
            Line3D(Vector3.zero, new Vector3(0f, 0.32f, 0f), new Color32(80, 230, 95, 255), depthTest: true);
            Line3D(Vector3.zero, new Vector3(0f, 0f, 0.32f), new Color32(85, 155, 255, 255), depthTest: true);
        }
    }

    private static float SampleHitMicroAO(byte[] grid, int res, Vector3Int cell, Vector3Int normal, int faceDir)
    {
        Vector3Int front = cell + normal;
        MicroVoxelOperations.GetFaceTangents(faceDir, out Vector3Int u, out Vector3Int v);

        int occ = 0;
        if (SampleSolid(grid, res, front + u) != 0) occ++;
        if (SampleSolid(grid, res, front - u) != 0) occ++;
        if (SampleSolid(grid, res, front + v) != 0) occ++;
        if (SampleSolid(grid, res, front - v) != 0) occ++;

        return 1f - occ * 0.065f;
    }

    private static byte SampleSolid(byte[] grid, int res, Vector3Int p)
    {
        if ((uint)p.x >= (uint)res || (uint)p.y >= (uint)res || (uint)p.z >= (uint)res)
            return 0;
        return grid[(p.x * res + p.z) * res + p.y];
    }

    private static byte ResolveFaceColor(byte[] grid, Dictionary<int, byte> overrides, int res, Vector3Int cell, int faceDir)
    {
        int idx = MicroVoxelPart.GetIndex(cell.x, cell.y, cell.z, res);
        byte baseCol = grid[idx];
        if (overrides != null && overrides.Count > 0 &&
            overrides.TryGetValue(MicroVoxelPart.FaceKey(idx, faceDir), out byte ov) && ov != 0)
            return ov;
        return baseCol;
    }

    private static Color32 ResolvePaletteColor(List<Color32> palette, byte idx)
    {
        if (palette == null || idx == 0 || idx >= palette.Count)
            return new Color32(255, 0, 255, 255);
        Color32 c = palette[idx];
        c.a = 255;
        return c;
    }

    public static bool TryComputeCombinedBounds(byte[] grid, int res, out Vector3 minNorm, out Vector3 maxNorm)
    {
        minNorm = Vector3.zero;
        maxNorm = Vector3.one;
        if (grid == null || grid.Length < res * res * res) return false;

        int minX = res, minY = res, minZ = res;
        int maxX = -1,  maxY = -1,  maxZ = -1;

        for (int x = 0; x < res; x++)
        for (int z = 0; z < res; z++)
        {
            int col = (x * res + z) * res;
            for (int y = 0; y < res; y++)
            {
                if (grid[col + y] == 0) continue;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
        }

        if (maxX < 0) return false;
        float inv = 1f / res;
        minNorm = new Vector3(minX * inv, minY * inv, minZ * inv);
        maxNorm = new Vector3((maxX + 1) * inv, (maxY + 1) * inv, (maxZ + 1) * inv);
        return true;
    }

    private static void ClearBuffer(Color32[] pixels, float[] depth, Color32 bg)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = bg;
            depth[i]  = float.MaxValue;
        }
    }

    private static void DrawLine2D(
        Color32[] pixels, float[] depth, int imgW, int imgH,
        int clipX, int clipY, int clipW, int clipH,
        float x0, float y0, float d0, float x1, float y1, float d1,
        Color32 col, bool depthTest)
    {
        int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0))));
        float alpha = col.a / 255f;
        float invAlpha = 1f - alpha;

        for (int s = 0; s <= steps; s++)
        {
            float t = (float)s / steps;
            int px = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
            int py = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
            if (px < clipX || px >= clipX + clipW || py < clipY || py >= clipY + clipH) continue;
            if ((uint)px >= (uint)imgW || (uint)py >= (uint)imgH) continue;

            int idx = py * imgW + px;
            float d = Mathf.Lerp(d0, d1, t);
            if (depthTest && d > depth[idx] + 0.008f) continue;

            if (col.a >= 254)
            {
                pixels[idx] = col;
            }
            else
            {
                Color32 bg = pixels[idx];
                pixels[idx] = new Color32(
                    (byte)(col.r * alpha + bg.r * invAlpha),
                    (byte)(col.g * alpha + bg.g * invAlpha),
                    (byte)(col.b * alpha + bg.b * invAlpha),
                    255);
            }
        }
    }

    // ── Minimal 3×5 Bitmap Font for Panel Labels (Zero Font/GPU Dependency) ──

    private static void DrawTinyLabel(Color32[] pixels, int imgW, int imgH, int x, int y, string text, Color32 color)
    {
        int cursor = x;
        for (int i = 0; i < text.Length; i++)
        {
            byte[] glyph = GetGlyph3x5(char.ToUpperInvariant(text[i]));
            if (glyph != null)
            {
                for (int row = 0; row < 5; row++)
                {
                    byte bits = glyph[row];
                    int py = y + (4 - row); // bottom-up Y
                    if ((uint)py >= (uint)imgH) continue;
                    for (int col = 0; col < 3; col++)
                    {
                        if ((bits & (1 << (2 - col))) == 0) continue;
                        int px = cursor + col;
                        if ((uint)px >= (uint)imgW) continue;
                        pixels[py * imgW + px] = color;
                    }
                }
            }
            cursor += 4;
        }
    }

    private static byte[] GetGlyph3x5(char c) => c switch
    {
        'F' => new byte[] { 7, 4, 6, 4, 4 },
        'G' => new byte[] { 7, 4, 5, 5, 7 },
        'H' => new byte[] { 5, 5, 7, 5, 5 },
        'I' => new byte[] { 7, 2, 2, 2, 7 },
        'N' => new byte[] { 5, 7, 7, 5, 5 },
        'O' => new byte[] { 7, 5, 5, 5, 7 },
        'P' => new byte[] { 7, 5, 7, 4, 4 },
        'R' => new byte[] { 6, 5, 6, 5, 5 },
        'S' => new byte[] { 7, 4, 7, 1, 7 },
        'T' => new byte[] { 7, 2, 2, 2, 2 },
        'X' => new byte[] { 5, 5, 2, 5, 5 },
        'Y' => new byte[] { 5, 5, 2, 2, 2 },
        'Z' => new byte[] { 7, 1, 2, 4, 7 },
        '+' => new byte[] { 0, 2, 7, 2, 0 },
        '-' => new byte[] { 0, 0, 7, 0, 0 },
        _   => null
    };

    private static byte[] EncodeBottomUpPng(Color32[] pixels, int width, int height)
    {
        var raw = new byte[pixels.Length * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            int o = i * 4;
            raw[o + 0] = pixels[i].r;
            raw[o + 1] = pixels[i].g;
            raw[o + 2] = pixels[i].b;
            raw[o + 3] = pixels[i].a;
        }

        return ImageConversion.EncodeArrayToPNG(raw, GraphicsFormat.R8G8B8A8_SRGB, (uint)width, (uint)height);
    }
}
