using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelEntityExporter — One-click Multi-Part Entity Prefab + Material +
//  Point-Filtered Texture + Compound BoxCollider + Thumbnail Sprite + ItemData
//  (+ optional MicroVoxelPartRig / ScriptRunner / RobotInteraction / DevMenu
//  Palette) exporter for MicroVoxelModelAsset.
// ─────────────────────────────────────────────────────────────────────────────

public struct MicroVoxelEntityExportOptions
{
    public string DisplayName;
    public bool   RegisterInDevMenuPalette;
    public string DevMenuCategory;
    public int    DevMenuDefaultAmount;
    public bool   RecordUndo;
    public bool   DeferAssetDatabaseSave;
    public bool   UseSoftwareThumbnail;
    public string QaContactSheetPath;

    public static MicroVoxelEntityExportOptions DefaultGui(bool registerInDevMenuPalette = true)
    {
        return new MicroVoxelEntityExportOptions
        {
            DisplayName              = null,
            RegisterInDevMenuPalette = registerInDevMenuPalette,
            DevMenuCategory          = "Entities",
            DevMenuDefaultAmount     = 1,
            RecordUndo               = true,
            DeferAssetDatabaseSave   = false,
            UseSoftwareThumbnail     = false,
            QaContactSheetPath       = null
        };
    }
}

public struct MicroVoxelEntityExportReport
{
    public bool       Success;
    public string     ErrorMessage;
    public GameObject Prefab;
    public ItemData   ItemData;
    public Material   Material;
    public Texture2D  BakedTexture;
    public Sprite     ThumbnailSprite;
    public int        PartCount;
    public int        TotalTriangles;
    public int        TotalBoxColliders;
    public string     PrefabPath;
    public string     ItemDataPath;
    public string     QaContactSheetPath;
}

public static class MicroVoxelEntityExporter
{
    private const string PrefabOutputDir    = "Assets/Prefabs/Items";
    private const string ItemDataOutputDir  = "Assets/ScriptableObjects/Items";
    private const string GeneratedRootDir   = "Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated";
    private const string DevMenuPalettePath = "Assets/Resources/DevMenuItemPalette.asset";

    public static MicroVoxelEntityExportReport ExportEntity(
        MicroVoxelModelAsset model,
        bool registerInDevMenuPalette = true)
    {
        return ExportEntity(model, MicroVoxelEntityExportOptions.DefaultGui(registerInDevMenuPalette));
    }

    public static MicroVoxelEntityExportReport ExportEntity(
        MicroVoxelModelAsset model,
        in MicroVoxelEntityExportOptions options)
    {
        var report = new MicroVoxelEntityExportReport();
        if (model == null)
        {
            report.ErrorMessage = "No MicroVoxelModelAsset selected.";
            return report;
        }

        model.EnsureValid();
        if (model.TotalSolidVoxelCount(visibleOnly: false) == 0)
        {
            report.ErrorMessage = "Cannot export an empty model — sculpt at least one micro-voxel first.";
            return report;
        }

        string safeName    = SanitizeAssetName(model.name);
        string displayName = string.IsNullOrWhiteSpace(options.DisplayName) ? safeName : options.DisplayName.Trim();
        string genDir      = $"{GeneratedRootDir}/{safeName}";
        EnsureFolder(PrefabOutputDir);
        EnsureFolder(ItemDataOutputDir);
        EnsureFolder(genDir);

        // 1. Compile all parts in pivot-local space (with optional shared crisp point-filtered atlas)
        MicroVoxelCompiledModel compiled = MicroVoxelMeshCompiler.CompileMultiPart(
            model,
            MicroVoxelOriginMode.PartPivotLocal,
            visibleOnly: false);

        // 2. Save or update baked crisp point-filtered PNG texture (if BakedPointTexture mode)
        Texture2D savedAtlas = null;
        if (model.textureMode == MicroVoxelTextureMode.BakedPointTexture && compiled.BakedAtlas != null)
        {
            string texPath = (model.linkedTexture != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedTexture)))
                ? AssetDatabase.GetAssetPath(model.linkedTexture)
                : $"{genDir}/{safeName}_Atlas.png";

            savedAtlas = SavePointFilteredPng(compiled.BakedAtlas, texPath);
            UnityEngine.Object.DestroyImmediate(compiled.BakedAtlas);
            compiled.BakedAtlas = null;
        }
        else if (compiled.BakedAtlas != null)
        {
            UnityEngine.Object.DestroyImmediate(compiled.BakedAtlas);
            compiled.BakedAtlas = null;
        }

        // 3. Create or update shared URP MicroVoxel Material
        string matPath = (model.linkedMaterial != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedMaterial)))
            ? AssetDatabase.GetAssetPath(model.linkedMaterial)
            : $"{genDir}/{safeName}_Mat.mat";

        Material savedMat = CreateOrUpdateMaterial(matPath, savedAtlas);

        // 4. Save or update per-part Mesh assets (preserving GUIDs across re-exports via CopySerialized)
        var partMeshesById = new Dictionary<int, Mesh>(compiled.Parts.Count);
        var activePartMeshPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < compiled.Parts.Count; i++)
        {
            var partData = compiled.Parts[i];
            if (partData.VertexCount == 0) continue;

            string meshPath = $"{genDir}/{safeName}_Part_{partData.PartId}.asset";
            activePartMeshPaths.Add(meshPath);
            Mesh tempMesh = partData.BuildUnityMesh($"{safeName}_{partData.PartName}");
            Mesh savedMesh = SaveOrUpdateMeshAsset(tempMesh, meshPath);
            UnityEngine.Object.DestroyImmediate(tempMesh);
            partMeshesById[partData.PartId] = savedMesh;
        }

        // Remove stale orphaned per-part meshes from deleted/rebuilt parts
        CleanupOrphanPartMeshes(genDir, safeName, activePartMeshPaths);

        // 5. Build temporary prefab hierarchy aligned to SimpleObjectPlacer (bottom-center: X/Z [-0.5..0.5], Y [0..1])
        int res = model.resolution;
        float invRes = 1f / res;
        Vector3 entityAnchor = new Vector3(0.5f, 0f, 0.5f);

        var rootGo = new GameObject(safeName);
        int totalBoxColliders = 0;

        try
        {
            // Ensure PlacedItem & voxel block-light sampler are present so entities blend into Backrooms lighting
            rootGo.AddComponent<PlacedItem>();
            rootGo.AddComponent<MicroVoxelEntityLightSampler>();

            var goByPartId  = new Dictionary<int, GameObject>(model.parts.Count);
            var partById    = new Dictionary<int, MicroVoxelPart>(model.parts.Count);
            var rigBindings = new List<MicroVoxelPartRig.PartBinding>(model.parts.Count);

            // First pass: instantiate GameObject for every part
            for (int i = 0; i < model.parts.Count; i++)
            {
                var part = model.parts[i];
                if (part == null) continue;
                partById[part.partId] = part;

                var partGo = new GameObject(part.partName);
                goByPartId[part.partId] = partGo;

                if (partMeshesById.TryGetValue(part.partId, out Mesh partMesh))
                {
                    var mf = partGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = partMesh;

                    var mr = partGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = savedMat;
                }

                // Compound greedy 3D BoxColliders per part (pivot-local so they rotate with hinges!)
                List<Bounds> boxes = MicroVoxelColliderGenerator.GeneratePartBoxes(
                    part, res, MicroVoxelOriginMode.PartPivotLocal);
                for (int b = 0; b < boxes.Count; b++)
                {
                    var bc = partGo.AddComponent<BoxCollider>();
                    bc.center = boxes[b].center;
                    bc.size   = boxes[b].size;
                    totalBoxColliders++;
                }
            }

            // Second pass: wire parent→child Transform hierarchy and exact pivot localPositions
            for (int i = 0; i < model.parts.Count; i++)
            {
                var part = model.parts[i];
                if (part == null || !goByPartId.TryGetValue(part.partId, out GameObject partGo)) continue;

                if (part.parentPartId >= 0 &&
                    partById.TryGetValue(part.parentPartId, out MicroVoxelPart parentPart) &&
                    goByPartId.TryGetValue(part.parentPartId, out GameObject parentGo))
                {
                    partGo.transform.SetParent(parentGo.transform, false);
                    partGo.transform.localPosition = (part.pivot - parentPart.pivot) * invRes;
                }
                else
                {
                    partGo.transform.SetParent(rootGo.transform, false);
                    partGo.transform.localPosition = (part.pivot * invRes) - entityAnchor;
                }

                partGo.transform.localRotation = Quaternion.identity;
                partGo.transform.localScale    = Vector3.one;

                rigBindings.Add(new MicroVoxelPartRig.PartBinding
                {
                    partName          = part.partName,
                    partTransform     = partGo.transform,
                    restLocalEuler    = Vector3.zero,
                    restLocalPosition = partGo.transform.localPosition
                });
            }

            // Optional PyBridge IScriptableDevice rig + ScriptRunner + RobotInteraction (RMB opens IDE)
            if (model.attachScriptableRig)
            {
                var rig = rootGo.AddComponent<MicroVoxelPartRig>();
                rig.Configure(model.scriptableDeviceType, model.scriptableVariableName, rigBindings);

                var runner = rootGo.AddComponent<ScriptRunner>();
                var runnerSo = new SerializedObject(runner);
                SerializedProperty devProp = runnerSo.FindProperty("device");
                if (devProp != null)
                {
                    devProp.objectReferenceValue = rig;
                    runnerSo.ApplyModifiedPropertiesWithoutUndo();
                }

                rootGo.AddComponent<RobotInteraction>();
            }

            // 6. Save Prefab asset (updating linkedPrefab path in place if it exists)
            string prefabPath = (model.linkedPrefab != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedPrefab)))
                ? AssetDatabase.GetAssetPath(model.linkedPrefab)
                : $"{PrefabOutputDir}/{safeName}.prefab";

            GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(rootGo, prefabPath);

            // 7. Render crisp 128×128 thumbnail Sprite (CPU fallback when headless/batchmode/-nographics)
            string iconPath = $"{genDir}/{safeName}_Icon.png";
            bool useSoftware = options.UseSoftwareThumbnail || Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
            Sprite iconSprite = RenderAndSaveThumbnailSprite(model, savedAtlas, iconPath, useSoftware);

            if (!string.IsNullOrEmpty(options.QaContactSheetPath))
            {
                if (MicroVoxelSoftwareThumbnailer.RenderAndSaveQaContactSheet(model, options.QaContactSheetPath))
                    report.QaContactSheetPath = options.QaContactSheetPath;
            }

            // 8. Create or update ItemData asset (isEntity = true, isPlaceable = true)
            string itemPath = (model.linkedItemData != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedItemData)))
                ? AssetDatabase.GetAssetPath(model.linkedItemData)
                : $"{ItemDataOutputDir}/{safeName}.asset";

            ItemData itemData = CreateOrUpdateEntityItemData(itemPath, safeName, displayName, savedPrefab, iconSprite, !string.IsNullOrWhiteSpace(options.DisplayName));

            // 9. Update linked references on the source MicroVoxelModelAsset
            if (options.RecordUndo)
                Undo.RecordObject(model, "Update Micro-Voxel Entity Export Links");
            model.outputMode     = MicroVoxelOutputMode.MultiPartEntity;
            model.linkedPrefab   = savedPrefab;
            model.linkedItemData = itemData;
            model.linkedMaterial = savedMat;
            model.linkedTexture  = savedAtlas;
            EditorUtility.SetDirty(model);

            // 10. Optional: Register/Update in DevMenuItemPalette so it's spawnable via F1/F4 Dev Menu!
            if (options.RegisterInDevMenuPalette)
            {
                string cat = string.IsNullOrWhiteSpace(options.DevMenuCategory) ? "Entities" : options.DevMenuCategory.Trim();
                int amt = options.DevMenuDefaultAmount > 0 ? Mathf.Clamp(options.DevMenuDefaultAmount, 1, 64) : 1;
                RegisterInDevMenuPalette(itemData, displayName, iconSprite, cat, amt, options.RecordUndo);
            }

            if (!options.DeferAssetDatabaseSave)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            report.Success           = true;
            report.Prefab            = savedPrefab;
            report.ItemData          = itemData;
            report.Material          = savedMat;
            report.BakedTexture      = savedAtlas;
            report.ThumbnailSprite   = iconSprite;
            report.PartCount         = model.parts.Count;
            report.TotalTriangles    = compiled.TotalTriangles;
            report.TotalBoxColliders = totalBoxColliders;
            report.PrefabPath        = prefabPath;
            report.ItemDataPath      = itemPath;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(rootGo);
        }

        return report;
    }

    // ── Asset Writing & Importer Helpers ──────────────────────────────────────

    private static Texture2D SavePointFilteredPng(Texture2D runtimeTex, string assetPath)
    {
        byte[] png = runtimeTex.EncodeToPNG();
        File.WriteAllBytes(assetPath, png);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

        if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
        {
            importer.textureType         = TextureImporterType.Default;
            importer.filterMode          = FilterMode.Point;
            importer.wrapMode            = TextureWrapMode.Clamp;
            importer.mipmapEnabled       = false;
            importer.anisoLevel          = 0;
            importer.npotScale           = TextureImporterNPOTScale.None;
            importer.textureCompression  = TextureImporterCompression.Uncompressed;
            importer.sRGBTexture         = true;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    private static Material CreateOrUpdateMaterial(string matPath, Texture2D bakedAtlas)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Voxel/MicroVoxel")
                     ?? Shader.Find("Universal Render Pipeline/Voxel/Chunk")
                     ?? Shader.Find("Universal Render Pipeline/Lit");

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, matPath);
        }
        else if (shader != null && mat.shader != shader)
        {
            mat.shader = shader;
        }

        if (mat.HasProperty("_BaseMap"))            mat.SetTexture("_BaseMap", bakedAtlas);
        if (mat.HasProperty("_BaseColor"))          mat.SetColor("_BaseColor", Color.white);
        if (mat.HasProperty("_IgnoreVoxelGlobals")) mat.SetFloat("_IgnoreVoxelGlobals", 0f);
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static Mesh SaveOrUpdateMeshAsset(Mesh source, string assetPath)
    {
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
        if (existing != null)
        {
            EditorUtility.CopySerialized(source, existing);
            EditorUtility.SetDirty(existing);
            return existing;
        }

        var created = UnityEngine.Object.Instantiate(source);
        created.name = source.name;
        AssetDatabase.CreateAsset(created, assetPath);
        return created;
    }

    private static void CleanupOrphanPartMeshes(string genDir, string safeName, HashSet<string> activePaths)
    {
        if (!Directory.Exists(genDir)) return;
        string prefix = $"{safeName}_Part_";
        string[] files = Directory.GetFiles(genDir, $"{prefix}*.asset");
        for (int i = 0; i < files.Length; i++)
        {
            string assetPath = files[i].Replace('\\', '/');
            if (!activePaths.Contains(assetPath))
                AssetDatabase.DeleteAsset(assetPath);
        }
    }

    private static ItemData CreateOrUpdateEntityItemData(
        string itemPath, string safeName, string displayName, GameObject prefab, Sprite icon, bool overwriteDisplayName)
    {
        ItemData item = AssetDatabase.LoadAssetAtPath<ItemData>(itemPath);
        if (item == null)
        {
            item = ScriptableObject.CreateInstance<ItemData>();
            item.id             = $"mv_entity_{safeName.ToLowerInvariant()}";
            item.itemName       = displayName;
            item.maxStackAmount = 16;
            AssetDatabase.CreateAsset(item, itemPath);
        }

        item.itemPrefab   = prefab;
        item.isPlaceable  = true;
        item.isEntity     = true;
        item.voxelBlockId = 0;
        if (icon != null) item.icon = icon;
        if (overwriteDisplayName || string.IsNullOrWhiteSpace(item.itemName))
            item.itemName = displayName;

        EditorUtility.SetDirty(item);
        return item;
    }

    private static void RegisterInDevMenuPalette(
        ItemData itemData, string displayName, Sprite icon, string category, int defaultAmount, bool recordUndo)
    {
        var palette = AssetDatabase.LoadAssetAtPath<DevMenuItemPalette>(DevMenuPalettePath);
        if (palette == null || itemData == null) return;

        if (recordUndo)
            Undo.RecordObject(palette, "Register Micro-Voxel Entity in Dev Menu Palette");

        DevMenuItemEntry existing = null;
        for (int i = 0; i < palette.items.Count; i++)
        {
            if (palette.items[i] != null && palette.items[i].itemData == itemData)
            {
                existing = palette.items[i];
                break;
            }
        }

        if (existing == null)
        {
            existing = new DevMenuItemEntry
            {
                displayName   = displayName,
                voxelBlockId  = 0,
                isEntity      = true,
                itemData      = itemData,
                category      = category,
                defaultAmount = defaultAmount,
                customIcon    = icon,
                isEnabled     = true
            };
            palette.items.Add(existing);
        }
        else
        {
            existing.displayName   = displayName;
            existing.isEntity      = true;
            existing.category      = category;
            existing.defaultAmount = defaultAmount;
            existing.customIcon    = icon;
            existing.isEnabled     = true;
        }

        EditorUtility.SetDirty(palette);
    }

    /// <summary>Renders an isometric 128×128 thumbnail of the model and saves it as a Sprite asset.</summary>
    public static Sprite RenderAndSaveThumbnailSprite(
        MicroVoxelModelAsset model, Texture2D optionalAtlas, string pngAssetPath, bool forceSoftware = false)
    {
        if (forceSoftware || Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            return MicroVoxelSoftwareThumbnailer.RenderAndSaveIconSprite(model, pngAssetPath, size: 128);
        }
        const int size = 128;
        MicroVoxelCompiledModel compiled = MicroVoxelMeshCompiler.CompileCombined(
            model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);

        if (compiled.Parts.Count == 0 || compiled.Parts[0].VertexCount == 0)
        {
            if (compiled.BakedAtlas != null) UnityEngine.Object.DestroyImmediate(compiled.BakedAtlas);
            return null;
        }

        Mesh previewMesh = compiled.Parts[0].BuildUnityMesh("MV_ThumbMesh");
        previewMesh.hideFlags = HideFlags.HideAndDontSave;

        Texture2D texToUse = model.textureMode == MicroVoxelTextureMode.BakedPointTexture
            ? compiled.BakedAtlas
            : Texture2D.whiteTexture;
        var preview = new PreviewRenderUtility();
        Material mat = null;
        Texture2D captured = null;

        try
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Voxel/MicroVoxel")
                         ?? Shader.Find("Universal Render Pipeline/Lit");
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            if (mat.HasProperty("_BaseMap"))            mat.SetTexture("_BaseMap", texToUse != null ? texToUse : Texture2D.whiteTexture);
            if (mat.HasProperty("_BaseColor"))          mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_IgnoreVoxelGlobals")) mat.SetFloat("_IgnoreVoxelGlobals", 1f);

            preview.camera.clearFlags      = CameraClearFlags.SolidColor;
            preview.camera.backgroundColor = new Color(0.14f, 0.15f, 0.18f, 1f);
            preview.camera.orthographic    = true;
            preview.camera.orthographicSize = 0.78f;
            preview.camera.nearClipPlane   = 0.1f;
            preview.camera.farClipPlane    = 20f;

            Bounds b = previewMesh.bounds;
            Vector3 center = b.size.sqrMagnitude > 1e-5f ? b.center : new Vector3(0.5f, 0.5f, 0.5f);
            Quaternion rot = Quaternion.Euler(28f, -40f, 0f);
            preview.camera.transform.rotation = rot;
            preview.camera.transform.position = center - rot * Vector3.forward * 4f;

            if (preview.lights != null && preview.lights.Length >= 2)
            {
                preview.lights[0].intensity = 1.3f;
                preview.lights[0].transform.rotation = Quaternion.Euler(45f, 35f, 0f);
                preview.lights[1].intensity = 0.55f;
                preview.lights[1].transform.rotation = Quaternion.Euler(330f, 215f, 0f);
            }

            Rect rect = new Rect(0, 0, size, size);
            preview.BeginStaticPreview(rect);
            Graphics.DrawMesh(previewMesh, Matrix4x4.identity, mat, 0, preview.camera);
            preview.camera.Render();
            captured = preview.EndStaticPreview();

            if (captured != null)
            {
                File.WriteAllBytes(pngAssetPath, captured.EncodeToPNG());
                AssetDatabase.ImportAsset(pngAssetPath, ImportAssetOptions.ForceUpdate);

                if (AssetImporter.GetAtPath(pngAssetPath) is TextureImporter ti)
                {
                    ti.textureType        = TextureImporterType.Sprite;
                    ti.spriteImportMode   = SpriteImportMode.Single;
                    ti.filterMode         = FilterMode.Bilinear;
                    ti.mipmapEnabled      = false;
                    ti.textureCompression = TextureImporterCompression.Uncompressed;
                    ti.SaveAndReimport();
                }

                return AssetDatabase.LoadAssetAtPath<Sprite>(pngAssetPath);
            }
        }
        finally
        {
            preview.Cleanup();
            UnityEngine.Object.DestroyImmediate(previewMesh);
            if (mat != null) UnityEngine.Object.DestroyImmediate(mat);
            if (captured != null) UnityEngine.Object.DestroyImmediate(captured);
            if (compiled.BakedAtlas != null) UnityEngine.Object.DestroyImmediate(compiled.BakedAtlas);
        }

        return null;
    }

    private static void EnsureFolder(string assetFolder)
    {
        if (!Directory.Exists(assetFolder))
            Directory.CreateDirectory(assetFolder);
    }

    public static string SanitizeAssetName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "MicroVoxelEntity";
        char[] chars = raw.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                chars[i] = '_';
        }
        return new string(chars);
    }
}
