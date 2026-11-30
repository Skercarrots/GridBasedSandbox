using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelBlockExporter — One-click Static Custom Voxel Block exporter for
//  MicroVoxelModelAsset:
//    1. Compiles vertex-colored zero-internal-face block mesh ([0..1]^3) +
//       6-bit outer-face occlusion mask + 128×128 isometric Sprite icon.
//    2. Creates or updates VoxelBlockType in Assets/ScriptableObjects/Voxel World/Blocks/
//       (automatically assigning next free blockId, setting isSolid = true,
//       isTransparent = false, microVoxelModel, faceOcclusionMask, supports4WayRotation).
//    3. Registers VoxelBlockType in BlockRegistry.asset (avoiding duplicates).
//    4. Creates or updates ItemData (isEntity = false, isPlaceable = true,
//       voxelBlockId = blockType.blockId) in Assets/ScriptableObjects/Items/.
//    5. Optionally registers in Resources/DevMenuItemPalette.asset so the custom
//       block can be grabbed via F1/F4 Dev Menu and placed right into BRG chunks!
// ─────────────────────────────────────────────────────────────────────────────

public struct MicroVoxelBlockExportOptions
{
    public string DisplayName;
    public byte   PreferredBlockId;
    public bool   Supports4WayRotation;
    public bool   IsUnbreakable;
    public bool   IsEmissive;
    public byte   LightEmission;
    public Color  LightColor;
    /// <summary>When true, applies DisplayName/IsUnbreakable/IsEmissive/LightEmission/LightColor onto VoxelBlockType.</summary>
    public bool   ApplyBlockMetadata;
    public bool   RegisterInDevMenuPalette;
    public string DevMenuCategory;
    public int    DevMenuDefaultAmount;
    public bool   RecordUndo;
    public bool   DeferAssetDatabaseSave;
    public bool   UseSoftwareThumbnail;
    public bool   SkipItemDataCreation;
    public bool   SkipThumbnailGeneration;
    public string QaContactSheetPath;

    public static MicroVoxelBlockExportOptions DefaultGui(bool supports4WayRotation = true, bool registerInDevMenuPalette = true)
    {
        return new MicroVoxelBlockExportOptions
        {
            DisplayName              = null,
            PreferredBlockId         = 0,
            Supports4WayRotation     = supports4WayRotation,
            IsUnbreakable            = false,
            IsEmissive               = false,
            LightEmission            = 0,
            LightColor               = new Color(1f, 0.96f, 0.84f, 1f),
            ApplyBlockMetadata       = false,
            RegisterInDevMenuPalette = registerInDevMenuPalette,
            DevMenuCategory          = "Custom Blocks",
            DevMenuDefaultAmount     = 64,
            RecordUndo               = true,
            DeferAssetDatabaseSave   = false,
            UseSoftwareThumbnail     = false,
            QaContactSheetPath       = null
        };
    }
}

public struct MicroVoxelBlockExportReport
{
    public bool           Success;
    public string         ErrorMessage;
    public VoxelBlockType BlockType;
    public ItemData       ItemData;
    public Mesh           CompiledMesh;
    public Sprite         ThumbnailSprite;
    public byte           BlockId;
    public byte           FaceOcclusionMask;
    public int            TotalTriangles;
    public int            ColliderBoxCount;
    public string         BlockTypePath;
    public string         ItemDataPath;
    public string         QaContactSheetPath;
    public bool           RegisteredInRegistry;
}

public static class MicroVoxelBlockExporter
{
    private const string BlocksOutputDir    = "Assets/ScriptableObjects/Voxel World/Blocks";
    private const string BlockRegistryPath  = "Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset";
    private const string ItemDataOutputDir  = "Assets/ScriptableObjects/Items";
    private const string GeneratedRootDir   = "Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated";
    private const string DevMenuPalettePath = "Assets/Resources/DevMenuItemPalette.asset";
    private const byte   CustomBlockIdStart = 64;

    public static MicroVoxelBlockExportReport ExportStaticBlock(
        MicroVoxelModelAsset model,
        bool supports4WayRotation = true,
        bool registerInDevMenuPalette = true)
    {
        return ExportStaticBlock(model, MicroVoxelBlockExportOptions.DefaultGui(supports4WayRotation, registerInDevMenuPalette));
    }

    public static MicroVoxelBlockExportReport ExportStaticBlock(
        MicroVoxelModelAsset model,
        in MicroVoxelBlockExportOptions options)
    {
        var report = new MicroVoxelBlockExportReport();
        if (model == null)
        {
            report.ErrorMessage = "No MicroVoxelModelAsset selected.";
            return report;
        }

        model.EnsureValid();
        if (model.TotalSolidVoxelCount(visibleOnly: false) == 0)
        {
            report.ErrorMessage = "Cannot export an empty block — sculpt at least one micro-voxel first.";
            return report;
        }

        string safeName    = MicroVoxelEntityExporter.SanitizeAssetName(model.name);
        string displayName = string.IsNullOrWhiteSpace(options.DisplayName) ? safeName : options.DisplayName.Trim();
        string genDir      = $"{GeneratedRootDir}/{safeName}";
        EnsureFolder(BlocksOutputDir);
        EnsureFolder(ItemDataOutputDir);
        EnsureFolder(genDir);

        // 1. Compile in VertexColors mode for 1-material BRG subchunk sharing
        MicroVoxelTextureMode prevTexMode = model.textureMode;
        model.textureMode = MicroVoxelTextureMode.VertexColors;
        MicroVoxelCompiledModel compiled = MicroVoxelMeshCompiler.CompileCombined(
            model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);
        model.textureMode = prevTexMode;

        if (compiled.BakedAtlas != null)
        {
            UnityEngine.Object.DestroyImmediate(compiled.BakedAtlas);
            compiled.BakedAtlas = null;
        }

        if (compiled.Parts.Count == 0 || compiled.Parts[0].VertexCount == 0)
        {
            report.ErrorMessage = "Compiled block produced zero geometry.";
            return report;
        }

        var colliderBoxes = MicroVoxelColliderGenerator.GenerateCombinedBoxes(
            model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);

        // 2. Save/update compiled preview Mesh asset
        string meshPath = (model.linkedCompiledMesh != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedCompiledMesh)))
            ? AssetDatabase.GetAssetPath(model.linkedCompiledMesh)
            : $"{genDir}/{safeName}_BlockMesh.asset";

        Mesh tempMesh = compiled.Parts[0].BuildUnityMesh($"{safeName}_BlockMesh");
        Mesh savedMesh = SaveOrUpdateMeshAsset(tempMesh, meshPath);
        UnityEngine.Object.DestroyImmediate(tempMesh);

        // 3. Render 128×128 isometric Sprite icon (auto-switches to pure-CPU renderer in batchmode/-nographics)
        Sprite iconSprite = null;
        if (!options.SkipThumbnailGeneration)
        {
            string iconPath = $"{genDir}/{safeName}_Icon.png";
            bool useSoftware = options.UseSoftwareThumbnail || Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
            iconSprite = MicroVoxelEntityExporter.RenderAndSaveThumbnailSprite(model, null, iconPath, useSoftware);
        }

        if (!string.IsNullOrEmpty(options.QaContactSheetPath))
        {
            if (MicroVoxelSoftwareThumbnailer.RenderAndSaveQaContactSheet(model, options.QaContactSheetPath))
                report.QaContactSheetPath = options.QaContactSheetPath;
        }

        // 4. Load BlockRegistry (locate default path or search project)
        VoxelBlockRegistry registry = FindBlockRegistry();

        // 5. Create or update VoxelBlockType asset
        string blockPath = (model.linkedBlockType != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedBlockType)))
            ? AssetDatabase.GetAssetPath(model.linkedBlockType)
            : $"{BlocksOutputDir}/{safeName}.asset";

        VoxelBlockType blockType = AssetDatabase.LoadAssetAtPath<VoxelBlockType>(blockPath);
        if (blockType == null)
        {
            blockType = ScriptableObject.CreateInstance<VoxelBlockType>();
            blockType.blockId   = FindNextFreeBlockId(registry, options.PreferredBlockId);
            blockType.blockName = displayName;
            AssetDatabase.CreateAsset(blockType, blockPath);
        }
        else if (blockType.blockId == 0)
        {
            blockType.blockId = FindNextFreeBlockId(registry, options.PreferredBlockId);
        }
        else if (options.ApplyBlockMetadata && options.PreferredBlockId > 0 && options.PreferredBlockId != blockType.blockId)
        {
            if (!IsBlockIdUsedByOther(registry, options.PreferredBlockId, blockType))
                blockType.blockId = options.PreferredBlockId;
        }

        if (options.RecordUndo)
            Undo.RecordObject(blockType, "Update Custom Micro-Voxel BlockType");

        if (options.ApplyBlockMetadata)
        {
            blockType.blockName     = displayName;
            blockType.isUnbreakable = options.IsUnbreakable;
            blockType.isEmissive    = options.IsEmissive;
            blockType.lightEmission = (byte)Mathf.Clamp(options.LightEmission, 0, 15);
            if (options.LightColor.a > 0.001f || options.LightEmission > 0)
                blockType.lightColor = options.LightColor;
        }
        else if (string.IsNullOrWhiteSpace(blockType.blockName))
        {
            blockType.blockName = displayName;
        }

        blockType.isSolid              = true;
        blockType.isTransparent        = false; // Never mark custom solid blocks transparent (isTransparent == water pass!)
        blockType.microVoxelModel      = model;
        blockType.supports4WayRotation = options.Supports4WayRotation;
        blockType.faceOcclusionMask    = compiled.CombinedFaceOcclusionMask;
        blockType.defaultTile          = VoxelBlockType.PlaceholderTile;
        EditorUtility.SetDirty(blockType);

        // 6. Register in BlockRegistry.asset (if not already present)
        bool registered = RegisterInBlockRegistry(registry, blockType);

        // 7. Create or update ItemData (isEntity = false, isPlaceable = true, voxelBlockId = blockType.blockId)
        string itemPath = "";
        ItemData itemData = null;
        if (!options.SkipItemDataCreation)
        {
            itemPath = (model.linkedItemData != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(model.linkedItemData)))
                ? AssetDatabase.GetAssetPath(model.linkedItemData)
                : $"{ItemDataOutputDir}/{safeName}.asset";

            itemData = CreateOrUpdateBlockItemData(itemPath, safeName, displayName, blockType.blockId, iconSprite, options.ApplyBlockMetadata);
        }

        // 8. Update linked references on source MicroVoxelModelAsset
        if (options.RecordUndo)
            Undo.RecordObject(model, "Update Micro-Voxel Block Export Links");
        model.outputMode         = MicroVoxelOutputMode.StaticVoxelBlock;
        model.textureMode        = MicroVoxelTextureMode.VertexColors;
        model.linkedBlockType    = blockType;
        if (!options.SkipItemDataCreation)
            model.linkedItemData = itemData;
        model.linkedCompiledMesh = savedMesh;
        EditorUtility.SetDirty(model);

        // 9. Optional DevMenuItemPalette registration
        if (options.RegisterInDevMenuPalette && itemData != null)
        {
            string cat = string.IsNullOrWhiteSpace(options.DevMenuCategory) ? "Custom Blocks" : options.DevMenuCategory.Trim();
            int amt = options.DevMenuDefaultAmount > 0 ? Mathf.Clamp(options.DevMenuDefaultAmount, 1, 64) : 64;
            RegisterInDevMenuPalette(itemData, blockType, iconSprite, cat, amt, options.RecordUndo);
        }

        if (!options.DeferAssetDatabaseSave)
        {
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        // 10. If Play Mode is currently running, refresh live runtime templates immediately!
        if (Application.isPlaying && VoxelWorldManager.Instance != null)
            VoxelWorldManager.Instance.RefreshCustomBlockCache();

        report.Success              = true;
        report.BlockType            = blockType;
        report.ItemData             = itemData;
        report.CompiledMesh         = savedMesh;
        report.ThumbnailSprite      = iconSprite;
        report.BlockId              = blockType.blockId;
        report.FaceOcclusionMask    = compiled.CombinedFaceOcclusionMask;
        report.TotalTriangles       = compiled.TotalTriangles;
        report.ColliderBoxCount     = colliderBoxes.Count;
        report.BlockTypePath        = blockPath;
        report.ItemDataPath         = itemPath;
        report.RegisteredInRegistry = registered;
        return report;
    }

    // ── Registry, ItemData & Asset Helpers ────────────────────────────────────

    private static VoxelBlockRegistry FindBlockRegistry()
    {
        var reg = AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>(BlockRegistryPath);
        if (reg != null) return reg;

        string[] guids = AssetDatabase.FindAssets("t:VoxelBlockRegistry");
        if (guids != null && guids.Length > 0)
            return AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>(AssetDatabase.GUIDToAssetPath(guids[0]));

        return null;
    }

    private static bool IsBlockIdUsedByOther(VoxelBlockRegistry registry, byte candidateId, VoxelBlockType self)
    {
        if (candidateId == 0 || candidateId >= 255) return true;

        if (registry != null && registry.RegisteredBlocks != null)
        {
            for (int i = 0; i < registry.RegisteredBlocks.Count; i++)
            {
                var b = registry.RegisteredBlocks[i];
                if (b != null && b != self && b.blockId == candidateId) return true;
            }
        }

        string[] guids = AssetDatabase.FindAssets("t:VoxelBlockType");
        for (int i = 0; i < guids.Length; i++)
        {
            var b = AssetDatabase.LoadAssetAtPath<VoxelBlockType>(AssetDatabase.GUIDToAssetPath(guids[i]));
            if (b != null && b != self && b.blockId == candidateId) return true;
        }
        return false;
    }

    private static byte FindNextFreeBlockId(VoxelBlockRegistry registry, byte preferredBlockId = 0)
    {
        var used = new bool[256];
        used[0] = true; // 0 = Air

        if (registry != null && registry.RegisteredBlocks != null)
        {
            for (int i = 0; i < registry.RegisteredBlocks.Count; i++)
            {
                var b = registry.RegisteredBlocks[i];
                if (b != null) used[b.blockId] = true;
            }
        }

        // Also scan existing VoxelBlockType assets in project so unregistered IDs don't collide
        string[] guids = AssetDatabase.FindAssets("t:VoxelBlockType");
        for (int i = 0; i < guids.Length; i++)
        {
            var b = AssetDatabase.LoadAssetAtPath<VoxelBlockType>(AssetDatabase.GUIDToAssetPath(guids[i]));
            if (b != null) used[b.blockId] = true;
        }

        if (preferredBlockId > 0 && preferredBlockId < 255 && !used[preferredBlockId])
            return preferredBlockId;

        // Allocate custom micro-voxel blocks from dedicated range [64..254] first so core terrain/Backrooms IDs [1..63] stay clean
        for (int id = CustomBlockIdStart; id < 255; id++)
            if (!used[id]) return (byte)id;

        for (int id = 1; id < CustomBlockIdStart; id++)
            if (!used[id]) return (byte)id;

        Debug.LogWarning("[MicroVoxelBlockExporter] All block IDs 1..254 are in use! Falling back to 254.");
        return 254;
    }

    private static bool RegisterInBlockRegistry(VoxelBlockRegistry registry, VoxelBlockType blockType)
    {
        if (registry == null || blockType == null) return false;

        var list = registry.RegisteredBlocks;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == blockType)
                return true;
        }

        var so = new SerializedObject(registry);
        SerializedProperty blocksProp = so.FindProperty("blocks");
        if (blocksProp == null || !blocksProp.isArray) return false;

        int newIdx = blocksProp.arraySize;
        blocksProp.InsertArrayElementAtIndex(newIdx);
        blocksProp.GetArrayElementAtIndex(newIdx).objectReferenceValue = blockType;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(registry);
        return true;
    }

    internal static ItemData CreateOrUpdateBlockItemData(
        string itemPath, string safeName, string displayName, byte blockId, Sprite icon, bool overwriteDisplayName)
    {
        ItemData item = AssetDatabase.LoadAssetAtPath<ItemData>(itemPath);
        if (item == null)
        {
            item = ScriptableObject.CreateInstance<ItemData>();
            item.id             = $"mv_block_{safeName.ToLowerInvariant()}";
            item.itemName       = displayName;
            item.maxStackAmount = 64;
            AssetDatabase.CreateAsset(item, itemPath);
        }

        item.isPlaceable  = true;
        item.isEntity     = false;
        item.voxelBlockId = blockId;
        if (icon != null) item.icon = icon;
        if (overwriteDisplayName || string.IsNullOrWhiteSpace(item.itemName))
            item.itemName = displayName;

        EditorUtility.SetDirty(item);
        return item;
    }

    internal static void RegisterInDevMenuPalette(
        ItemData itemData, VoxelBlockType blockType, Sprite icon, string category, int defaultAmount, bool recordUndo,
        string displayNameOverride = null)
    {
        var palette = AssetDatabase.LoadAssetAtPath<DevMenuItemPalette>(DevMenuPalettePath);
        if (palette == null || itemData == null || blockType == null) return;

        string entryName = !string.IsNullOrWhiteSpace(displayNameOverride) ? displayNameOverride.Trim() : blockType.blockName;

        if (recordUndo)
            Undo.RecordObject(palette, "Register Custom Micro-Voxel Block in Dev Menu Palette");

        DevMenuItemEntry existing = null;
        for (int i = 0; i < palette.items.Count; i++)
        {
            var e = palette.items[i];
            if (e != null && (e.itemData == itemData || (!e.isEntity && e.voxelBlockId == blockType.blockId)))
            {
                existing = e;
                break;
            }
        }

        if (existing == null)
        {
            existing = new DevMenuItemEntry
            {
                displayName   = entryName,
                voxelBlockId  = blockType.blockId,
                isEntity      = false,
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
            existing.displayName   = entryName;
            existing.voxelBlockId  = blockType.blockId;
            existing.isEntity      = false;
            existing.itemData      = itemData;
            existing.category      = category;
            existing.defaultAmount = defaultAmount;
            existing.customIcon    = icon;
            existing.isEnabled     = true;
        }

        EditorUtility.SetDirty(palette);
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

    private static void EnsureFolder(string assetFolder)
    {
        if (!Directory.Exists(assetFolder))
            Directory.CreateDirectory(assetFolder);
    }
}
