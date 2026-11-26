using System.IO;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ProceduralTextureLabWindow — Editor previewer & PNG exporter for modular
//  procedural block textures. Lets you inspect single tiles and 3x3 seamless
//  tiling before baking anything into the project's Block Atlas.
//
//  Menu: GridBasedSandbox > Backrooms > Procedural Texture Lab
// ─────────────────────────────────────────────────────────────────────────────

public class ProceduralTextureLabWindow : EditorWindow
{
    private int _tileSize = 32;
    private int _seed = 1337;
    private bool _showTilingMode = false;
    private Texture2D _previewTex;
    private Vector2 _scroll;

    [MenuItem("GridBasedSandbox/Backrooms/Procedural Texture Lab")]
    public static void ShowWindow()
    {
        var win = GetWindow<ProceduralTextureLabWindow>("Procedural Texture Lab");
        win.minSize = new Vector2(640f, 540f);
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
        int newSeed = EditorGUILayout.IntField("Seed", _seed, GUILayout.Width(160f));
        int newSize = EditorGUILayout.IntPopup("Tile Size", _tileSize, new[] { "16x16", "32x32", "64x64" }, new[] { 16, 32, 64 }, GUILayout.Width(170f));
        bool newTiling = GUILayout.Toggle(_showTilingMode, "3x3 Tiling View", EditorStyles.toolbarButton, GUILayout.Width(110f));

        if (newSeed != _seed || newSize != _tileSize || newTiling != _showTilingMode)
        {
            _seed = newSeed;
            _tileSize = newSize;
            _showTilingMode = newTiling;
            RegeneratePreview();
        }

        if (GUILayout.Button("Regenerate", EditorStyles.toolbarButton, GUILayout.Width(85f)))
            RegeneratePreview();

        if (GUILayout.Button("Export Previews PNG", EditorStyles.toolbarButton, GUILayout.Width(135f)))
            ExportPreviewPngs();

        if (GUILayout.Button("Bake 8x8 Backrooms Atlas", EditorStyles.toolbarButton, GUILayout.Width(155f)))
            BakeBackroomsAtlas();

        EditorGUILayout.EndHorizontal();
        EditorGUILayout.EndVertical();

        EditorGUILayout.HelpBox(
            "Preview-only mode: Block Atlast.png and Backrooms_*.asset are NOT modified until you approve the visuals.",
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

    private void RegeneratePreview()
    {
        var gens = ProceduralTileCatalog.GetBackroomsGenerators();
        ProceduralPixelCanvas canvas = _showTilingMode
            ? ProceduralPreviewBuilder.BuildTilingVerificationSheet(gens, _tileSize, zoom: 2, cols: 3, seed: _seed)
            : ProceduralPreviewBuilder.BuildContactSheet(gens, _tileSize, zoom: 6, cols: 3, seed: _seed);

        if (_previewTex != null) DestroyImmediate(_previewTex);
        _previewTex = canvas.ToTexture2D(pointFilter: true);
        Repaint();
    }

    private void ExportPreviewPngs()
    {
        var gens = ProceduralTileCatalog.GetBackroomsGenerators();
        string outDir = Path.GetFullPath("Assets/Textures/Block Atlas/Previews");
        Directory.CreateDirectory(outDir);

        var contact = ProceduralPreviewBuilder.BuildContactSheet(gens, _tileSize, zoom: 6, cols: 3, seed: _seed);
        var tiling = ProceduralPreviewBuilder.BuildTilingVerificationSheet(gens, _tileSize, zoom: 2, cols: 3, seed: _seed);

        string p1 = Path.Combine(outDir, "Backrooms_Tiles_ContactSheet.png");
        string p2 = Path.Combine(outDir, "Backrooms_Tiles_TilingTest.png");
        File.WriteAllBytes(p1, contact.EncodePng());
        File.WriteAllBytes(p2, tiling.EncodePng());
        AssetDatabase.Refresh();
        Debug.Log($"[ProceduralTextureLab] Exported previews to:\n  {p1}\n  {p2}");
    }

    private void BakeBackroomsAtlas()
    {
        ProceduralPixelCanvas overworldCanvas = null;
        const string owPath = "Assets/Textures/Block Atlas/Block Atlast.png";
        var owImporter = AssetImporter.GetAtPath(owPath) as TextureImporter;
        if (owImporter != null)
        {
            bool wasReadable = owImporter.isReadable;
            if (!wasReadable) { owImporter.isReadable = true; owImporter.SaveAndReimport(); }
            var owTex = AssetDatabase.LoadAssetAtPath<Texture2D>(owPath);
            if (owTex != null)
            {
                overworldCanvas = new ProceduralPixelCanvas(owTex.width, owTex.height);
                var pix = owTex.GetPixels32();
                for (int y = 0; y < owTex.height; y++)
                for (int x = 0; x < owTex.width; x++)
                {
                    Color32 c = pix[(owTex.height - 1 - y) * owTex.width + x];
                    overworldCanvas.SetPixel(x, y, new Rgba32(c.r, c.g, c.b, c.a));
                }
            }
            if (!wasReadable) { owImporter.isReadable = false; owImporter.SaveAndReimport(); }
        }

        var atlas = ProceduralPreviewBuilder.BuildBackrooms8x8Atlas(overworldCanvas, tileSize: _tileSize, seed: _seed);
        const string outPath = "Assets/Textures/Block Atlas/BackroomsBlockAtlas.png";
        File.WriteAllBytes(Path.GetFullPath(outPath), atlas.EncodePng());
        AssetDatabase.Refresh();

        var imp = AssetImporter.GetAtPath(outPath) as TextureImporter;
        if (imp != null)
        {
            imp.filterMode = FilterMode.Point;
            imp.mipmapEnabled = false;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.SaveAndReimport();
        }
        Debug.Log($"[ProceduralTextureLab] Baked 8x8 Backrooms atlas to {outPath}");
    }
}
