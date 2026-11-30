using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ProceduralTextureLabWindow — Editor previewer & PNG exporter for modular
//  procedural block textures (Overworld Trees & Backrooms). Lets you inspect
//  single tiles, cutout alpha transparency, and 3x3 seamless tiling before
//  baking into Block Atlast.png or BackroomsBlockAtlas.png.
//
//  Menu: GridBasedSandbox > Voxel World > Procedural Texture Lab
//        GridBasedSandbox > Backrooms > Procedural Texture Lab
// ─────────────────────────────────────────────────────────────────────────────

public class ProceduralTextureLabWindow : EditorWindow
{
    private enum TilePack
    {
        OverworldTrees,
        Backrooms,
        All
    }

    private TilePack _pack = TilePack.OverworldTrees;
    private int _tileSize = 16;
    private int _seed = 1337;
    private bool _showTilingMode = false;
    private Texture2D _previewTex;
    private Vector2 _scroll;

    [MenuItem("GridBasedSandbox/Voxel World/Procedural Texture Lab")]
    [MenuItem("GridBasedSandbox/Backrooms/Procedural Texture Lab")]
    public static void ShowWindow()
    {
        var win = GetWindow<ProceduralTextureLabWindow>("Procedural Texture Lab");
        win.minSize = new Vector2(720f, 560f);
        win.RegeneratePreview();
    }

    private void OnEnable()
    {
        if (_previewTex == null) RegeneratePreview();
    }

    private void OnGUI()
    {
        EditorGUILayout.BeginVertical(EditorStyles.toolbar);
        EditorGUILayout.BeginHorizontal();

        TilePack newPack = (TilePack)EditorGUILayout.EnumPopup(_pack, EditorStyles.toolbarPopup, GUILayout.Width(130f));
        int newSeed = EditorGUILayout.IntField("Seed", _seed, GUILayout.Width(135f));
        int newSize = EditorGUILayout.IntPopup("Tile", _tileSize, new[] { "16x16", "32x32", "64x64" }, new[] { 16, 32, 64 }, GUILayout.Width(120f));
        bool newTiling = GUILayout.Toggle(_showTilingMode, "3x3 Tiling", EditorStyles.toolbarButton, GUILayout.Width(82f));

        if (newPack != _pack)
        {
            _pack = newPack;
            // Default to native atlas resolution for each pack when switching
            if (_pack == TilePack.OverworldTrees && _tileSize == 32) _tileSize = 16;
            else if (_pack == TilePack.Backrooms && _tileSize == 16) _tileSize = 32;
            RegeneratePreview();
        }
        else if (newSeed != _seed || newSize != _tileSize || newTiling != _showTilingMode)
        {
            _seed = newSeed;
            _tileSize = newSize;
            _showTilingMode = newTiling;
            RegeneratePreview();
        }

        if (GUILayout.Button("Regenerate", EditorStyles.toolbarButton, GUILayout.Width(80f)))
            RegeneratePreview();

        if (GUILayout.Button("Export Previews PNG", EditorStyles.toolbarButton, GUILayout.Width(130f)))
            ExportPreviewPngs();

        if (GUILayout.Button("Bake Overworld 8x8 Atlas", EditorStyles.toolbarButton, GUILayout.Width(155f)))
            BakeOverworldAtlas();

        if (GUILayout.Button("Bake Backrooms 8x8 Atlas", EditorStyles.toolbarButton, GUILayout.Width(155f)))
            BakeBackroomsAtlas();

        EditorGUILayout.EndHorizontal();
        EditorGUILayout.EndVertical();

        EditorGUILayout.HelpBox(
            "Preview-only mode: Block Atlast.png and BackroomsBlockAtlas.png are only modified when you click a Bake button. " +
            "Cutout foliage alpha pixels are shown over a soft sky-checkerboard backdrop in previews.",
            MessageType.Info);

        if (_previewTex != null)
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            float aspect = (float)_previewTex.height / _previewTex.width;
            float w = Mathf.Min(position.width - 24f, _previewTex.width);
            Rect r = GUILayoutUtility.GetRect(w, w * aspect, GUILayout.ExpandWidth(false));
            GUI.DrawTexture(r, _previewTex, ScaleMode.ScaleToFit);
            EditorGUILayout.EndScrollView();
        }
    }

    private IReadOnlyList<IProceduralTileGenerator> GetActiveGenerators(out string prefix, out string title)
    {
        switch (_pack)
        {
            case TilePack.OverworldTrees:
                prefix = "Overworld_Trees";
                title = "OVERWORLD TREE TILES";
                return ProceduralTileCatalog.GetOverworldTreeGenerators();
            case TilePack.Backrooms:
                prefix = "Backrooms_Tiles";
                title = "BACKROOMS PROCEDURAL TILES";
                return ProceduralTileCatalog.GetBackroomsGenerators();
            default:
                prefix = "All_Procedural_Tiles";
                title = "ALL PROCEDURAL TILES";
                return ProceduralTileCatalog.GetAllGenerators();
        }
    }

    private void RegeneratePreview()
    {
        var gens = GetActiveGenerators(out _, out string title);
        int contactZoom = _tileSize <= 16 ? 8 : (_tileSize <= 32 ? 6 : 3);
        int tilingZoom  = _tileSize <= 16 ? 4 : (_tileSize <= 32 ? 2 : 1);

        ProceduralPixelCanvas canvas = _showTilingMode
            ? ProceduralPreviewBuilder.BuildTilingVerificationSheet(gens, _tileSize, zoom: tilingZoom, cols: 3, seed: _seed, headerTitle: title)
            : ProceduralPreviewBuilder.BuildContactSheet(gens, _tileSize, zoom: contactZoom, cols: 3, seed: _seed, headerTitle: title);

        if (_previewTex != null) DestroyImmediate(_previewTex);
        _previewTex = canvas.ToTexture2D(pointFilter: true);
        Repaint();
    }

    private void ExportPreviewPngs()
    {
        var gens = GetActiveGenerators(out string prefix, out string title);
        int contactZoom = _tileSize <= 16 ? 8 : (_tileSize <= 32 ? 6 : 3);
        int tilingZoom  = _tileSize <= 16 ? 4 : (_tileSize <= 32 ? 2 : 1);

        string outDir = Path.GetFullPath("Assets/Textures/Block Atlas/Previews");
        Directory.CreateDirectory(outDir);

        var contact = ProceduralPreviewBuilder.BuildContactSheet(gens, _tileSize, zoom: contactZoom, cols: 3, seed: _seed, headerTitle: title);
        var tiling  = ProceduralPreviewBuilder.BuildTilingVerificationSheet(gens, _tileSize, zoom: tilingZoom, cols: 3, seed: _seed, headerTitle: title);

        string p1 = Path.Combine(outDir, $"{prefix}_ContactSheet.png");
        string p2 = Path.Combine(outDir, $"{prefix}_TilingTest.png");
        File.WriteAllBytes(p1, contact.EncodePng());
        File.WriteAllBytes(p2, tiling.EncodePng());
        AssetDatabase.Refresh();
        Debug.Log($"[ProceduralTextureLab] Exported previews to:\n  {p1}\n  {p2}");
    }

    private static ProceduralPixelCanvas LoadAtlasAsCanvas(string assetPath, out int detectedGrid)
    {
        detectedGrid = 4;
        var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer == null) return null;

        bool wasReadable = importer.isReadable;
        if (!wasReadable) { importer.isReadable = true; importer.SaveAndReimport(); }

        ProceduralPixelCanvas canvas = null;
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        if (tex != null)
        {
            detectedGrid = tex.width >= 128 ? 8 : 4;
            canvas = new ProceduralPixelCanvas(tex.width, tex.height);
            var pix = tex.GetPixels32();
            for (int y = 0; y < tex.height; y++)
            for (int x = 0; x < tex.width; x++)
            {
                Color32 c = pix[(tex.height - 1 - y) * tex.width + x];
                canvas.SetPixel(x, y, new Rgba32(c.r, c.g, c.b, c.a));
            }
        }

        if (!wasReadable) { importer.isReadable = false; importer.SaveAndReimport(); }
        return canvas;
    }

    private void BakeOverworldAtlas()
    {
        const string owPath = "Assets/Textures/Block Atlas/Block Atlast.png";
        var existing = LoadAtlasAsCanvas(owPath, out int existingGrid);
        var atlas = ProceduralPreviewBuilder.BuildOverworld8x8Atlas(existing, existingGrid, tileSize: 16, seed: _seed);

        File.WriteAllBytes(Path.GetFullPath(owPath), atlas.EncodePng());
        AssetDatabase.Refresh();

        var imp = AssetImporter.GetAtPath(owPath) as TextureImporter;
        if (imp != null)
        {
            imp.filterMode = FilterMode.Point;
            imp.mipmapEnabled = false;
            imp.alphaIsTransparency = true;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.SaveAndReimport();
        }

        var owSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");
        if (owSettings != null && owSettings.atlasSize != 8)
        {
            owSettings.atlasSize = 8;
            EditorUtility.SetDirty(owSettings);
            AssetDatabase.SaveAssets();
        }

        Debug.Log($"[ProceduralTextureLab] Baked 8x8 Overworld atlas ({atlas.Width}x{atlas.Height}) to {owPath}");
    }

    private void BakeBackroomsAtlas()
    {
        const string owPath = "Assets/Textures/Block Atlas/Block Atlast.png";
        var overworldCanvas = LoadAtlasAsCanvas(owPath, out int owGrid);

        var atlas = ProceduralPreviewBuilder.BuildBackrooms8x8Atlas(overworldCanvas, tileSize: 32, seed: _seed, overworldGridSize: owGrid);
        const string outPath = "Assets/Textures/Block Atlas/BackroomsBlockAtlas.png";
        File.WriteAllBytes(Path.GetFullPath(outPath), atlas.EncodePng());
        AssetDatabase.Refresh();

        var imp = AssetImporter.GetAtPath(outPath) as TextureImporter;
        if (imp != null)
        {
            imp.filterMode = FilterMode.Point;
            imp.mipmapEnabled = false;
            imp.alphaIsTransparency = true;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.SaveAndReimport();
        }
        Debug.Log($"[ProceduralTextureLab] Baked 8x8 Backrooms atlas to {outPath}");
    }
}
