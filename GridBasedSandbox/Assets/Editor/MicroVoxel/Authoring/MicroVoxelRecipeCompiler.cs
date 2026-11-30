using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelRecipeCompiler — Strict parser, validator, CSG executor, geometry
//  linter, and exporter bridge for declarative .mvrecipe.json files.
//
//  Produces real MicroVoxelModelAsset ScriptableObjects (100% compatible with
//  MicroVoxelModelerWindow) and delegates compilation/registration to the
//  existing MicroVoxelBlockExporter and MicroVoxelEntityExporter pipelines.
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public sealed class RecipeCompileOptions
    {
        public string ModelOutputDir         = "Assets/ScriptableObjects/Voxel World/MicroVoxels";
        public string QaPreviewDir           = "Logs/MicroVoxel/previews";
        public bool   GenerateQaSheets       = true;
        public bool   UseSoftwareThumbnails  = true;
        public bool   ForceOverwrite         = false;
        public bool   OnlyIfRecipeChanged    = false;
        public bool   DeferAssetDatabaseSave = true;
    }

    public sealed class RecipeCompileResult
    {
        public bool           Success;
        public string         Status; // "compiled", "skipped_unchanged", "skipped_existing", "skipped_human_modified", "error"
        public string         RecipePath;
        public string         AssetName;
        public string         DisplayName;
        public string         OutputMode;
        public string         ModelAssetPath;
        public string         BlockTypePath;
        public string         BlockTypeGuid;
        public byte           BlockId;
        public byte           FaceOcclusionMask;
        public string         PrefabPath;
        public string         ItemDataPath;
        public string         QaContactSheetPath;
        public int            Resolution;
        public Vector3Int     GridSize = Vector3Int.one;
        public bool           IsMultiCell => GridSize.x > 1 || GridSize.y > 1 || GridSize.z > 1;
        public string         MultiBlockTemplatePath;
        public string         StructureTemplatePath;
        public List<byte>     SubBlockIds = new List<byte>();
        public int            PartCount;
        public int            SolidVoxelCount;
        public int            TotalTriangles;
        public int            ColliderBoxCount;
        public Vector3Int     OccupiedMin;
        public Vector3Int     OccupiedMax;
        public bool           HasOccupiedBounds;
        public VoxelBlockType               ExportedBlockType;
        public MicroVoxelMultiBlockTemplate ExportedMultiBlockTemplate;
        public GameObject                   ExportedPrefab;
        public ItemData                     ExportedItemData;
        public List<string>   Errors   = new List<string>();
        public List<string>   Warnings = new List<string>();

        public JsonValue ToJson()
        {
            var dict = new Dictionary<string, JsonValue>
            {
                ["success"]            = new JsonValue(Success),
                ["status"]             = new JsonValue(Status ?? ""),
                ["recipePath"]         = new JsonValue(RecipePath ?? ""),
                ["assetName"]          = new JsonValue(AssetName ?? ""),
                ["displayName"]        = new JsonValue(DisplayName ?? ""),
                ["outputMode"]         = new JsonValue(OutputMode ?? ""),
                ["resolution"]         = new JsonValue(Resolution),
                ["gridSize"]           = Vec3IntJson(GridSize),
                ["partCount"]          = new JsonValue(PartCount),
                ["solidVoxelCount"]    = new JsonValue(SolidVoxelCount),
                ["totalTriangles"]     = new JsonValue(TotalTriangles),
                ["colliderBoxCount"]   = new JsonValue(ColliderBoxCount),
                ["modelAssetPath"]     = new JsonValue(ModelAssetPath ?? ""),
                ["itemDataPath"]       = new JsonValue(ItemDataPath ?? ""),
                ["qaContactSheetPath"] = new JsonValue(QaContactSheetPath ?? "")
            };

            if (OutputMode == "StaticVoxelBlock")
            {
                dict["blockId"]           = new JsonValue(BlockId);
                dict["faceOcclusionMask"] = new JsonValue(FaceOcclusionMask);
                dict["blockTypePath"]     = new JsonValue(BlockTypePath ?? "");
                dict["blockTypeGuid"]     = new JsonValue(BlockTypeGuid ?? "");
                if (IsMultiCell)
                {
                    dict["multiBlockTemplatePath"] = new JsonValue(MultiBlockTemplatePath ?? "");
                    dict["structureTemplatePath"]  = new JsonValue(StructureTemplatePath ?? "");
                    var subIds = new List<JsonValue>(SubBlockIds.Count);
                    for (int i = 0; i < SubBlockIds.Count; i++) subIds.Add(new JsonValue(SubBlockIds[i]));
                    dict["subBlockIds"] = new JsonValue(subIds);
                }
            }
            else if (OutputMode == "MultiPartEntity")
            {
                dict["prefabPath"] = new JsonValue(PrefabPath ?? "");
            }

            if (HasOccupiedBounds)
            {
                dict["occupiedBounds"] = new JsonValue(new Dictionary<string, JsonValue>
                {
                    ["min"] = Vec3IntJson(OccupiedMin),
                    ["max"] = Vec3IntJson(OccupiedMax)
                });
            }

            dict["warnings"] = StringListJson(Warnings);
            dict["errors"]   = StringListJson(Errors);
            return new JsonValue(dict);
        }

        private static JsonValue Vec3IntJson(Vector3Int v) => new JsonValue(new List<JsonValue>
        {
            new JsonValue(v.x), new JsonValue(v.y), new JsonValue(v.z)
        });

        private static JsonValue StringListJson(List<string> list)
        {
            var arr = new List<JsonValue>(list.Count);
            for (int i = 0; i < list.Count; i++) arr.Add(new JsonValue(list[i]));
            return new JsonValue(arr);
        }
    }

    public static class MicroVoxelRecipeCompiler
    {
        public static RecipeCompileResult CompileRecipeFile(
            string recipePath,
            MicroVoxelRecipeIndex index,
            RecipeCompileOptions options = null)
        {
            options ??= new RecipeCompileOptions();
            string normPath = (recipePath ?? "").Replace('\\', '/');
            var result = new RecipeCompileResult
            {
                RecipePath = normPath,
                Status     = "error"
            };

            if (string.IsNullOrEmpty(normPath) || !File.Exists(normPath))
            {
                result.Errors.Add($"Recipe file not found: '{normPath}'");
                return result;
            }

            string rawJson;
            try
            {
                rawJson = File.ReadAllText(normPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"Failed reading recipe file '{normPath}': {ex.Message}");
                return result;
            }

            string recipeSha = MicroVoxelRecipeIndex.ComputeTextSha256(rawJson);

            if (!MiniJson.TryParse(rawJson, out JsonValue rootVal, out string parseError))
            {
                result.Errors.Add(parseError);
                return result;
            }

            if (!rootVal.IsObject)
            {
                result.Errors.Add("$: Recipe root must be a JSON object.");
                return result;
            }

            // ── 1. Strict Schema Validation ──────────────────────────────────
            var root = new JsonObjectReader(rootVal.ObjectValue, "$", result.Errors);

            int schemaVersion = root.GetInt("schemaVersion", 1);
            if (schemaVersion != 1)
                result.Errors.Add($"$.schemaVersion: Unsupported schemaVersion {schemaVersion} (expected 1).");

            string rawAssetName = root.GetString("assetName", required: true);
            string safeName = string.IsNullOrWhiteSpace(rawAssetName)
                ? ""
                : MicroVoxelEntityExporter.SanitizeAssetName(rawAssetName);
            string displayName = root.GetString("displayName", safeName);
            if (string.IsNullOrWhiteSpace(displayName)) displayName = safeName;

            int resolution = root.GetInt("resolution", MicroVoxelModelAsset.DefaultResolution);
            if (resolution != 8 && resolution != 16 && resolution != 32)
                result.Errors.Add($"$.resolution: Invalid resolution {resolution} (must be 8, 16, or 32).");

            string outputModeStr = root.GetString("outputMode", "StaticVoxelBlock");
            if (!TryParseOutputMode(outputModeStr, out MicroVoxelOutputMode outputMode))
                result.Errors.Add($"$.outputMode: Invalid value '{outputModeStr}' (expected 'StaticVoxelBlock' or 'MultiPartEntity').");

            string defaultTexStr = outputMode == MicroVoxelOutputMode.StaticVoxelBlock ? "VertexColors" : "BakedPointTexture";
            string texModeStr = root.GetString("textureMode", defaultTexStr);
            if (!TryParseTextureMode(texModeStr, out MicroVoxelTextureMode textureMode))
                result.Errors.Add($"$.textureMode: Invalid value '{texModeStr}' (expected 'VertexColors' or 'BakedPointTexture').");

            bool enableMicroAO    = root.GetBool("enableMicroAO", true);
            bool allowFloating    = root.GetBool("allowFloating", false);
            bool useDefaultPal    = root.GetBool("useDefaultPalette", false);
            string overwritePolicy = root.GetString("overwritePolicy", "ifUnmodified");
            if (overwritePolicy != "ifUnmodified" && overwritePolicy != "always" && overwritePolicy != "skipExisting")
                result.Errors.Add($"$.overwritePolicy: Invalid value '{overwritePolicy}' (expected 'ifUnmodified', 'always', or 'skipExisting').");

            // Optional multi-cell gridSize [sx, sy, sz] (default [1, 1, 1]) & anchorCell [ax, ay, az]
            Vector3Int gridSize = Vector3Int.one;
            if (root.HasKey("gridSize"))
            {
                var gsArr = root.GetArray("gridSize", required: false);
                if (gsArr == null || gsArr.Count != 3 ||
                    !gsArr[0].IsNumber || !gsArr[1].IsNumber || !gsArr[2].IsNumber ||
                    Math.Abs(gsArr[0].NumberValue - Math.Round(gsArr[0].NumberValue)) > 1e-6 ||
                    Math.Abs(gsArr[1].NumberValue - Math.Round(gsArr[1].NumberValue)) > 1e-6 ||
                    Math.Abs(gsArr[2].NumberValue - Math.Round(gsArr[2].NumberValue)) > 1e-6)
                {
                    result.Errors.Add("$.gridSize: Expected [sx, sy, sz] integer array of length 3.");
                }
                else
                {
                    gridSize = new Vector3Int(
                        (int)Math.Round(gsArr[0].NumberValue),
                        (int)Math.Round(gsArr[1].NumberValue),
                        (int)Math.Round(gsArr[2].NumberValue));

                    if (gridSize.x < 1 || gridSize.x > 4 || gridSize.y < 1 || gridSize.y > 4 || gridSize.z < 1 || gridSize.z > 4)
                        result.Errors.Add($"$.gridSize: Each dimension must be in [1..4], got [{gridSize.x}, {gridSize.y}, {gridSize.z}].");
                    else if (gridSize.x * gridSize.y * gridSize.z > 16)
                        result.Errors.Add($"$.gridSize: Total cell count {gridSize.x * gridSize.y * gridSize.z} exceeds maximum of 16.");
                }
            }

            bool isMultiCell = gridSize.x > 1 || gridSize.y > 1 || gridSize.z > 1;
            if (isMultiCell && outputMode != MicroVoxelOutputMode.StaticVoxelBlock)
                result.Errors.Add($"$.gridSize: Multi-cell gridSize [{gridSize.x}, {gridSize.y}, {gridSize.z}] is only supported for 'StaticVoxelBlock' recipes.");

            Vector3Int anchorCell = Vector3Int.zero;
            if (root.HasKey("anchorCell"))
            {
                var acArr = root.GetArray("anchorCell", required: false);
                if (acArr == null || acArr.Count != 3 || !acArr[0].IsNumber || !acArr[1].IsNumber || !acArr[2].IsNumber)
                {
                    result.Errors.Add("$.anchorCell: Expected [ax, ay, az] integer array of length 3.");
                }
                else
                {
                    anchorCell = new Vector3Int(
                        (int)Math.Round(acArr[0].NumberValue),
                        (int)Math.Round(acArr[1].NumberValue),
                        (int)Math.Round(acArr[2].NumberValue));
                    if (anchorCell.x < 0 || anchorCell.x >= gridSize.x ||
                        anchorCell.y < 0 || anchorCell.y >= gridSize.y ||
                        anchorCell.z < 0 || anchorCell.z >= gridSize.z)
                    {
                        result.Errors.Add($"$.anchorCell: [{anchorCell.x}, {anchorCell.y}, {anchorCell.z}] out of gridSize bounds [0..{gridSize.x - 1}, 0..{gridSize.y - 1}, 0..{gridSize.z - 1}].");
                    }
                }
            }

            // Optional block / entity export config objects
            var blockCfgObj  = root.GetObject("block");
            var entityCfgObj = root.GetObject("entity");
            var paletteObj   = root.GetObject("palette", required: !useDefaultPal);
            var partsArr     = root.GetArray("parts", required: true);
            root.AllowKey("notes"); // Optional free-form human/AI documentation string
            root.ValidateNoUnknownKeys();

            result.AssetName   = safeName;
            result.DisplayName = displayName;
            result.OutputMode  = outputMode.ToString();
            result.Resolution  = resolution;
            result.GridSize    = gridSize;

            // Parse block export options
            var blockOpts = new MicroVoxelBlockExportOptions
            {
                DisplayName              = displayName,
                PreferredBlockId         = 0,
                Supports4WayRotation     = true,
                IsUnbreakable            = false,
                IsEmissive               = false,
                LightEmission            = 0,
                LightColor               = new Color(1f, 0.96f, 0.84f, 1f),
                ApplyBlockMetadata       = true,
                RegisterInDevMenuPalette = true,
                DevMenuCategory          = "Custom Blocks",
                DevMenuDefaultAmount     = 64,
                RecordUndo               = false,
                DeferAssetDatabaseSave   = options.DeferAssetDatabaseSave,
                UseSoftwareThumbnail     = options.UseSoftwareThumbnails
            };

            if (blockCfgObj != null)
            {
                var br = new JsonObjectReader(blockCfgObj, "$.block", result.Errors);
                int prefId = br.GetInt("preferredBlockId", 0);
                if (prefId < 0 || prefId > 254)
                    result.Errors.Add($"$.block.preferredBlockId: Value {prefId} out of range [0..254].");
                else
                    blockOpts.PreferredBlockId = (byte)prefId;

                blockOpts.Supports4WayRotation = br.GetBool("supports4WayRotation", true);
                blockOpts.IsUnbreakable        = br.GetBool("isUnbreakable", false);
                blockOpts.IsEmissive           = br.GetBool("isEmissive", false);

                int lightEm = br.GetInt("lightEmission", 0);
                if (lightEm < 0 || lightEm > 15)
                    result.Errors.Add($"$.block.lightEmission: Value {lightEm} out of range [0..15].");
                else
                    blockOpts.LightEmission = (byte)lightEm;

                string lightHex = br.GetString("lightColor", null);
                if (!string.IsNullOrEmpty(lightHex))
                {
                    if (TryParseHexColor(lightHex, out Color32 lc))
                        blockOpts.LightColor = lc;
                    else
                        result.Errors.Add($"$.block.lightColor: Invalid hex color '{lightHex}'.");
                }

                var devObj = br.GetObject("devMenu");
                if (devObj != null)
                {
                    var dr = new JsonObjectReader(devObj, "$.block.devMenu", result.Errors);
                    blockOpts.RegisterInDevMenuPalette = dr.GetBool("register", true);
                    blockOpts.DevMenuCategory          = dr.GetString("category", "Custom Blocks");
                    blockOpts.DevMenuDefaultAmount     = Mathf.Clamp(dr.GetInt("defaultAmount", 64), 1, 64);
                    dr.ValidateNoUnknownKeys();
                }
                br.ValidateNoUnknownKeys();
            }

            // Parse entity export options
            bool attachRig = false;
            string rigDevType = "device";
            string rigVarName = "device";
            var entityOpts = new MicroVoxelEntityExportOptions
            {
                DisplayName              = displayName,
                RegisterInDevMenuPalette = true,
                DevMenuCategory          = "Entities",
                DevMenuDefaultAmount     = 1,
                RecordUndo               = false,
                DeferAssetDatabaseSave   = options.DeferAssetDatabaseSave,
                UseSoftwareThumbnail     = options.UseSoftwareThumbnails
            };

            if (entityCfgObj != null)
            {
                var er = new JsonObjectReader(entityCfgObj, "$.entity", result.Errors);
                attachRig  = er.GetBool("attachScriptableRig", false);
                rigDevType = er.GetString("deviceType", "device");
                rigVarName = er.GetString("variableName", "device");

                var devObj = er.GetObject("devMenu");
                if (devObj != null)
                {
                    var dr = new JsonObjectReader(devObj, "$.entity.devMenu", result.Errors);
                    entityOpts.RegisterInDevMenuPalette = dr.GetBool("register", true);
                    entityOpts.DevMenuCategory          = dr.GetString("category", "Entities");
                    entityOpts.DevMenuDefaultAmount     = Mathf.Clamp(dr.GetInt("defaultAmount", 1), 1, 64);
                    dr.ValidateNoUnknownKeys();
                }
                er.ValidateNoUnknownKeys();
            }

            // Parse named palette (supports both shorthand "#RRGGBB" and { "color": "#RRGGBB", "emissive": true })
            var paletteList = useDefaultPal
                ? MicroVoxelModelAsset.CreateDefaultPalette()
                : new List<Color32> { new Color32(0, 0, 0, 0) };
            var paletteEmissive = new List<bool>(paletteList.Count);
            for (int i = 0; i < paletteList.Count; i++) paletteEmissive.Add(false);
            var paletteMap = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

            if (paletteObj != null)
            {
                foreach (var kvp in paletteObj)
                {
                    string hexStr = null;
                    bool isEmissiveColor = false;

                    if (kvp.Value.IsString)
                    {
                        hexStr = kvp.Value.StringValue;
                    }
                    else if (kvp.Value.IsObject)
                    {
                        var cr = new JsonObjectReader(kvp.Value.ObjectValue, $"$.palette.{kvp.Key}", result.Errors);
                        hexStr = cr.GetString("color", required: true);
                        isEmissiveColor = cr.GetBool("emissive", false);
                        cr.ValidateNoUnknownKeys();
                    }
                    else
                    {
                        result.Errors.Add($"$.palette.{kvp.Key}: Expected hex color string or object {{ \"color\": \"#RRGGBB\", \"emissive\": bool }}, got {kvp.Value.Kind}.");
                        continue;
                    }

                    if (string.IsNullOrEmpty(hexStr)) continue;
                    if (!TryParseHexColor(hexStr, out Color32 c32))
                    {
                        result.Errors.Add($"$.palette.{kvp.Key}: Invalid hex color '{hexStr}' (expected #RRGGBB or #RGB).");
                        continue;
                    }
                    if (paletteList.Count >= 256)
                    {
                        result.Errors.Add($"$.palette.{kvp.Key}: Palette exceeds maximum of 255 colors.");
                        continue;
                    }
                    paletteList.Add(c32);
                    paletteEmissive.Add(isEmissiveColor);
                    paletteMap[kvp.Key] = (byte)(paletteList.Count - 1);
                }
            }

            if (partsArr == null || partsArr.Count == 0)
                result.Errors.Add("$.parts: Must contain at least one part.");

            if (result.Errors.Count > 0)
                return result;

            // ── 2. Incremental & Human-Edit Guard Check ──────────────────────
            string modelDir = string.IsNullOrEmpty(options.ModelOutputDir)
                ? "Assets/ScriptableObjects/Voxel World/MicroVoxels"
                : options.ModelOutputDir.TrimEnd('/');
            if (!Directory.Exists(modelDir)) Directory.CreateDirectory(modelDir);

            // Multi-cell StaticVoxelBlock branch (auto-slicer -> linked sub-blocks + MultiBlockTemplate + StructureTemplate)
            if (isMultiCell)
            {
                return CompileMultiCellStaticBlock(
                    normPath, recipeSha, safeName, displayName, resolution, gridSize, anchorCell,
                    enableMicroAO, allowFloating, overwritePolicy,
                    blockOpts, paletteList, paletteEmissive, paletteMap, partsArr,
                    modelDir, index, options, result);
            }

            string modelPath = $"{modelDir}/{safeName}.asset";
            result.ModelAssetPath = modelPath;

            MicroVoxelModelAsset existingModel = AssetDatabase.LoadAssetAtPath<MicroVoxelModelAsset>(modelPath);
            MicroVoxelRecipeIndexEntry prevEntry = null;
            index?.TryGet(safeName, out prevEntry);

            if (existingModel != null)
            {
                // Skip if unchanged and incremental mode enabled (and linked export still exists)
                if (options.OnlyIfRecipeChanged && !options.ForceOverwrite &&
                    prevEntry != null && prevEntry.RecipeSha256 == recipeSha &&
                    HasValidLinkedExport(existingModel, outputMode))
                {
                    PopulateSkippedResult(result, existingModel, outputMode, "skipped_unchanged");
                    return result;
                }

                if (!options.ForceOverwrite)
                {
                    if (overwritePolicy == "skipExisting")
                    {
                        PopulateSkippedResult(result, existingModel, outputMode, "skipped_existing");
                        return result;
                    }

                    if (overwritePolicy == "ifUnmodified" && prevEntry != null && !string.IsNullOrEmpty(prevEntry.ModelContentHash))
                    {
                        string currentHash = MicroVoxelRecipeIndex.ComputeModelContentHash(existingModel);
                        if (!string.Equals(currentHash, prevEntry.ModelContentHash, StringComparison.OrdinalIgnoreCase))
                        {
                            result.Warnings.Add(
                                $"Skipped overwriting '{safeName}' because its MicroVoxelModelAsset was manually modified in Unity. " +
                                "Set overwritePolicy to 'always' or run Force Rebuild to overwrite.");
                            PopulateSkippedResult(result, existingModel, outputMode, "skipped_human_modified");
                            return result;
                        }
                    }
                }
            }

            // ── 3. Build In-Memory Parts & Execute Declarative CSG Ops ───────
            var builtParts = new List<MicroVoxelPart>(partsArr.Count);
            var partByName = new Dictionary<string, MicroVoxelPart>(StringComparer.OrdinalIgnoreCase);
            var parentNameByPart = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pivotSpecByPart  = new Dictionary<string, JsonValue>(StringComparer.OrdinalIgnoreCase);

            int nextId = 1;
            for (int i = 0; i < partsArr.Count; i++)
            {
                string pPath = $"$.parts[{i}]";
                if (!partsArr[i].IsObject)
                {
                    result.Errors.Add($"{pPath}: Expected part object.");
                    continue;
                }

                var pr = new JsonObjectReader(partsArr[i].ObjectValue, pPath, result.Errors);
                string partName = pr.GetString("name", required: true);
                string parentName = pr.GetString("parent", null);
                bool visible = pr.GetBool("visible", true);
                pr.TryGetRaw("pivot", out JsonValue pivotRaw);
                var opsArr = pr.GetArray("ops", required: true);
                pr.ValidateNoUnknownKeys();

                if (string.IsNullOrWhiteSpace(partName)) continue;
                partName = partName.Trim();

                if (partByName.ContainsKey(partName))
                {
                    result.Errors.Add($"{pPath}.name: Duplicate part name '{partName}'.");
                    continue;
                }

                var part = new MicroVoxelPart
                {
                    partId       = nextId++,
                    partName     = partName,
                    parentPartId = -1,
                    pivot        = new Vector3(resolution * 0.5f, 0f, resolution * 0.5f),
                    visible      = visible
                };
                part.EnsureStorage(resolution);

                if (opsArr != null)
                {
                    for (int oi = 0; oi < opsArr.Count; oi++)
                    {
                        ExecuteOp(
                            opsArr[oi], $"{pPath}.ops[{oi}]",
                            part, resolution, paletteList, paletteEmissive, paletteMap,
                            Vector3Int.zero, result.Errors);
                    }
                }

                builtParts.Add(part);
                partByName[partName] = part;
                if (!string.IsNullOrWhiteSpace(parentName))
                    parentNameByPart[partName] = parentName.Trim();
                if (pivotRaw != null && !pivotRaw.IsNull)
                    pivotSpecByPart[partName] = pivotRaw;
            }

            // Resolve parent hierarchy & detect cycles
            for (int i = 0; i < builtParts.Count; i++)
            {
                var part = builtParts[i];
                if (!parentNameByPart.TryGetValue(part.partName, out string pName))
                    continue;

                if (!partByName.TryGetValue(pName, out MicroVoxelPart parentPart))
                {
                    result.Errors.Add($"$.parts[{i}].parent: Unknown parent part '{pName}'.");
                    continue;
                }
                if (parentPart == part)
                {
                    result.Errors.Add($"$.parts[{i}].parent: Part '{part.partName}' cannot parent to itself.");
                    continue;
                }
                part.parentPartId = parentPart.partId;
            }

            // Cycle check across parts
            for (int i = 0; i < builtParts.Count; i++)
            {
                var seen = new HashSet<int>();
                int cur = builtParts[i].partId;
                while (cur >= 0)
                {
                    if (!seen.Add(cur))
                    {
                        result.Errors.Add($"$.parts: Cyclic parent chain detected involving part '{builtParts[i].partName}'.");
                        break;
                    }
                    MicroVoxelPart p = builtParts.Find(x => x.partId == cur);
                    cur = p != null ? p.parentPartId : -1;
                }
            }

            // Resolve pivots AFTER ops executed so semantic pivots ("bottomCenter", "backHinge", etc.) use exact bounds!
            for (int i = 0; i < builtParts.Count; i++)
            {
                var part = builtParts[i];
                if (pivotSpecByPart.TryGetValue(part.partName, out JsonValue pv))
                {
                    part.pivot = ResolvePivot(pv, $"$.parts[{i}].pivot", part, resolution, result.Errors);
                }
                else
                {
                    part.pivot = ResolveSemanticPivot("bottomCenter", part, resolution);
                }
            }

            if (result.Errors.Count > 0)
                return result;

            // ── 4. Create or Update MicroVoxelModelAsset (Preserving GUIDs) ──
            MicroVoxelModelAsset model = existingModel;
            if (model == null)
            {
                model = ScriptableObject.CreateInstance<MicroVoxelModelAsset>();
                model.name = safeName;
                AssetDatabase.CreateAsset(model, modelPath);
            }

            model.resolution             = resolution;
            model.outputMode             = outputMode;
            model.textureMode            = textureMode;
            model.enableMicroAO          = enableMicroAO;
            model.palette                = paletteList;
            model.paletteEmissive        = paletteEmissive;
            model.parts                  = builtParts;
            model.nextPartId             = nextId;
            model.attachScriptableRig    = attachRig;
            model.scriptableDeviceType   = rigDevType;
            model.scriptableVariableName = rigVarName;
            model.InvalidateAllFaceCaches();
            model.EnsureValid();
            EditorUtility.SetDirty(model);

            // ── 5. Automated Geometry Lint ───────────────────────────────────
            int totalSolid = model.TotalSolidVoxelCount(visibleOnly: false);
            result.PartCount       = model.parts.Count;
            result.SolidVoxelCount = totalSolid;

            if (totalSolid == 0)
            {
                result.Errors.Add($"Recipe '{safeName}' produced 0 solid voxels.");
                return result;
            }

            for (int i = 0; i < model.parts.Count; i++)
            {
                if (model.parts[i].CountSolidVoxels() == 0)
                    result.Warnings.Add($"Part '{model.parts[i].partName}' has 0 solid voxels.");
            }

            byte[] combined = model.BuildCombinedGrid(visibleOnly: false, out _);
            if (TryComputeIntBounds(combined, resolution, out Vector3Int occMin, out Vector3Int occMax))
            {
                result.HasOccupiedBounds = true;
                result.OccupiedMin       = occMin;
                result.OccupiedMax       = occMax;

                if (outputMode == MicroVoxelOutputMode.StaticVoxelBlock && !allowFloating && occMin.y > 0)
                {
                    result.Warnings.Add(
                        $"Static block '{safeName}' starts at minY={occMin.y} (floating above floor). " +
                        "Set 'allowFloating': true for ceiling/wall-mounted props or extend base down to y=0.");
                }
            }

            // ── 6. Export via Existing Exporters (+ Optional 4-View QA Sheet) ─
            string qaSheetPath = options.GenerateQaSheets
                ? $"{options.QaPreviewDir.TrimEnd('/')}/{safeName}_sheet.png"
                : null;

            if (outputMode == MicroVoxelOutputMode.StaticVoxelBlock)
            {
                blockOpts.QaContactSheetPath = qaSheetPath;
                MicroVoxelBlockExportReport rep = MicroVoxelBlockExporter.ExportStaticBlock(model, in blockOpts);
                if (!rep.Success)
                {
                    result.Errors.Add($"Block export failed: {rep.ErrorMessage}");
                    return result;
                }

                result.BlockId            = rep.BlockId;
                result.FaceOcclusionMask  = rep.FaceOcclusionMask;
                result.TotalTriangles     = rep.TotalTriangles;
                result.ColliderBoxCount   = rep.ColliderBoxCount;
                result.BlockTypePath      = rep.BlockTypePath;
                result.BlockTypeGuid      = AssetDatabase.AssetPathToGUID(rep.BlockTypePath);
                result.ItemDataPath       = rep.ItemDataPath;
                result.QaContactSheetPath = rep.QaContactSheetPath;
                result.ExportedBlockType  = rep.BlockType;
                result.ExportedItemData   = rep.ItemData;
            }
            else
            {
                entityOpts.QaContactSheetPath = qaSheetPath;
                MicroVoxelEntityExportReport rep = MicroVoxelEntityExporter.ExportEntity(model, in entityOpts);
                if (!rep.Success)
                {
                    result.Errors.Add($"Entity export failed: {rep.ErrorMessage}");
                    return result;
                }

                result.TotalTriangles     = rep.TotalTriangles;
                result.ColliderBoxCount   = rep.TotalBoxColliders;
                result.PrefabPath         = rep.PrefabPath;
                result.ItemDataPath       = rep.ItemDataPath;
                result.QaContactSheetPath = rep.QaContactSheetPath;
                result.ExportedPrefab     = rep.Prefab;
                result.ExportedItemData   = rep.ItemData;
            }

            // ── 7. Record Content Hash in Local Index ────────────────────────
            if (index != null)
            {
                index.Set(new MicroVoxelRecipeIndexEntry
                {
                    AssetName        = safeName,
                    RecipePath       = normPath,
                    RecipeSha256     = recipeSha,
                    ModelAssetPath   = modelPath,
                    ModelContentHash = MicroVoxelRecipeIndex.ComputeModelContentHash(model)
                });
            }

            result.Success = true;
            result.Status  = "compiled";
            return result;
        }

        // ── Multi-Cell Static Block Auto-Slicer Pipeline ─────────────────────

        private const string StructuresOutputDir = "Assets/ScriptableObjects/Voxel World/Structures";
        private const string ItemsOutputDir      = "Assets/ScriptableObjects/Items";
        private const string GeneratedRootDir    = "Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated";

        private static RecipeCompileResult CompileMultiCellStaticBlock(
            string normPath,
            string recipeSha,
            string safeName,
            string displayName,
            int resolution,
            Vector3Int gridSize,
            Vector3Int anchorCell,
            bool enableMicroAO,
            bool allowFloating,
            string overwritePolicy,
            MicroVoxelBlockExportOptions blockOpts,
            List<Color32> paletteList,
            List<bool> paletteEmissive,
            Dictionary<string, byte> paletteMap,
            List<JsonValue> partsArr,
            string modelDir,
            MicroVoxelRecipeIndex index,
            RecipeCompileOptions options,
            RecipeCompileResult result)
        {
            string multiTplPath = $"{modelDir}/{safeName}_MultiBlock.asset";
            string structPath   = $"{StructuresOutputDir}/{safeName}_Structure.asset";
            result.ModelAssetPath         = multiTplPath;
            result.MultiBlockTemplatePath = multiTplPath;
            result.StructureTemplatePath  = structPath;

            var existingTpl = AssetDatabase.LoadAssetAtPath<MicroVoxelMultiBlockTemplate>(multiTplPath);
            MicroVoxelRecipeIndexEntry prevEntry = null;
            index?.TryGet(safeName, out prevEntry);

            if (existingTpl != null && HasValidMultiBlockExport(existingTpl))
            {
                if (options.OnlyIfRecipeChanged && !options.ForceOverwrite &&
                    prevEntry != null && prevEntry.RecipeSha256 == recipeSha)
                {
                    PopulateSkippedMultiCellResult(result, existingTpl, "skipped_unchanged");
                    return result;
                }

                if (!options.ForceOverwrite && overwritePolicy == "skipExisting")
                {
                    PopulateSkippedMultiCellResult(result, existingTpl, "skipped_existing");
                    return result;
                }

                if (!options.ForceOverwrite && overwritePolicy == "ifUnmodified" &&
                    prevEntry != null && !string.IsNullOrEmpty(prevEntry.ModelContentHash))
                {
                    string curHash = ComputeMultiBlockContentHash(existingTpl);
                    if (!string.Equals(curHash, prevEntry.ModelContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Warnings.Add(
                            $"Skipped overwriting multi-cell '{safeName}' because one of its sub-block MicroVoxelModelAssets was manually modified in Unity. " +
                            "Set overwritePolicy to 'always' or run Force Rebuild to overwrite.");
                        PopulateSkippedMultiCellResult(result, existingTpl, "skipped_human_modified");
                        return result;
                    }
                }
            }

            // 1. Build unified multi-cell voxel grid and execute all part ops
            var multiGrid = new MicroVoxelMultiGrid(gridSize, resolution);
            var seenParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < partsArr.Count; i++)
            {
                string pPath = $"$.parts[{i}]";
                if (!partsArr[i].IsObject)
                {
                    result.Errors.Add($"{pPath}: Expected part object.");
                    continue;
                }

                var pr = new JsonObjectReader(partsArr[i].ObjectValue, pPath, result.Errors);
                string partName = pr.GetString("name", required: true);
                pr.GetString("parent", null);
                pr.GetBool("visible", true);
                pr.TryGetRaw("pivot", out _);
                var opsArr = pr.GetArray("ops", required: true);
                pr.ValidateNoUnknownKeys();

                if (string.IsNullOrWhiteSpace(partName)) continue;
                partName = partName.Trim();
                if (!seenParts.Add(partName))
                {
                    result.Errors.Add($"{pPath}.name: Duplicate part name '{partName}'.");
                    continue;
                }

                if (opsArr != null)
                {
                    for (int oi = 0; oi < opsArr.Count; oi++)
                    {
                        ExecuteMultiGridOp(
                            opsArr[oi], $"{pPath}.ops[{oi}]",
                            multiGrid, paletteList, paletteEmissive, paletteMap,
                            Vector3Int.zero, result.Errors);
                    }
                }
            }

            if (result.Errors.Count > 0)
                return result;

            // 2. Automated geometry lint on full multi-cell assembly
            int totalSolid = multiGrid.CountSolidVoxels();
            result.PartCount       = partsArr.Count;
            result.SolidVoxelCount = totalSolid;

            if (totalSolid == 0)
            {
                result.Errors.Add($"Multi-cell recipe '{safeName}' produced 0 solid voxels.");
                return result;
            }

            if (multiGrid.TryComputeIntBounds(out Vector3Int occMin, out Vector3Int occMax))
            {
                result.HasOccupiedBounds = true;
                result.OccupiedMin       = occMin;
                result.OccupiedMax       = occMax;

                if (!allowFloating && occMin.y > 0)
                {
                    result.Warnings.Add(
                        $"Multi-cell static block '{safeName}' starts at minY={occMin.y} (floating above floor). " +
                        "Set 'allowFloating': true for ceiling/wall-mounted props or extend base down to y=0.");
                }
            }

            // 3. Slice occupied 1×1×1 cells into linked MicroVoxelModelAssets
            var slicedCells = new List<(Vector3Int cellCoord, MicroVoxelPart part)>();
            bool anchorOccupied = false;
            for (int cy = 0; cy < gridSize.y; cy++)
            for (int cx = 0; cx < gridSize.x; cx++)
            for (int cz = 0; cz < gridSize.z; cz++)
            {
                MicroVoxelPart part = multiGrid.SliceToPart(cx, cy, cz);
                if (part == null) continue;
                var coord = new Vector3Int(cx, cy, cz);
                if (coord == anchorCell) anchorOccupied = true;
                slicedCells.Add((coord, part));
            }

            if (slicedCells.Count == 0)
            {
                result.Errors.Add($"Multi-cell recipe '{safeName}' produced 0 occupied 1×1×1 cells.");
                return result;
            }

            Vector3Int effectiveAnchor = anchorOccupied ? anchorCell : slicedCells[0].cellCoord;

            // Track previous cell blocks so any shrunken/removed cells have stale multiBlock links cleared
            var previouslyLinkedBlocks = new HashSet<VoxelBlockType>();
            if (existingTpl != null && existingTpl.cells != null)
            {
                for (int i = 0; i < existingTpl.cells.Count; i++)
                {
                    if (existingTpl.cells[i].blockType != null)
                        previouslyLinkedBlocks.Add(existingTpl.cells[i].blockType);
                }
            }

            // 4. Export each occupied cell via MicroVoxelBlockExporter (preserving GUIDs & deterministic block IDs)
            var cellEntries  = new List<MultiBlockCellEntry>(slicedCells.Count);
            var subModels    = new List<MicroVoxelModelAsset>(slicedCells.Count);
            VoxelBlockType       primaryBlock = null;
            MicroVoxelModelAsset primaryModel = null;
            int totalTris = 0;
            int totalCols = 0;

            for (int i = 0; i < slicedCells.Count; i++)
            {
                var (coord, cellPart) = slicedCells[i];
                string subSafeName  = $"{safeName}_x{coord.x}_y{coord.y}_z{coord.z}";
                string subModelPath = $"{modelDir}/{subSafeName}.asset";

                MicroVoxelModelAsset subModel = AssetDatabase.LoadAssetAtPath<MicroVoxelModelAsset>(subModelPath);
                if (subModel == null)
                {
                    subModel = ScriptableObject.CreateInstance<MicroVoxelModelAsset>();
                    subModel.name = subSafeName;
                    AssetDatabase.CreateAsset(subModel, subModelPath);
                }

                subModel.resolution      = resolution;
                subModel.outputMode      = MicroVoxelOutputMode.StaticVoxelBlock;
                subModel.textureMode     = MicroVoxelTextureMode.VertexColors;
                subModel.enableMicroAO   = enableMicroAO;
                subModel.palette         = new List<Color32>(paletteList);
                subModel.paletteEmissive = new List<bool>(paletteEmissive);
                subModel.parts           = new List<MicroVoxelPart> { cellPart };
                subModel.nextPartId      = 2;
                subModel.InvalidateAllFaceCaches();
                subModel.EnsureValid();
                EditorUtility.SetDirty(subModel);
                subModels.Add(subModel);

                byte subPreferredId = 0;
                if (blockOpts.PreferredBlockId > 0)
                {
                    int cand = blockOpts.PreferredBlockId + i;
                    if (cand < 255) subPreferredId = (byte)cand;
                }

                var subOpts = new MicroVoxelBlockExportOptions
                {
                    DisplayName              = $"{displayName} ({coord.x},{coord.y},{coord.z})",
                    PreferredBlockId         = subPreferredId,
                    Supports4WayRotation     = blockOpts.Supports4WayRotation,
                    IsUnbreakable            = blockOpts.IsUnbreakable,
                    IsEmissive               = blockOpts.IsEmissive,
                    LightEmission            = blockOpts.LightEmission,
                    LightColor               = blockOpts.LightColor,
                    ApplyBlockMetadata       = true,
                    RegisterInDevMenuPalette = false,
                    RecordUndo               = false,
                    DeferAssetDatabaseSave   = true,
                    UseSoftwareThumbnail     = true,
                    SkipItemDataCreation     = true,
                    SkipThumbnailGeneration  = true,
                    QaContactSheetPath       = null
                };

                MicroVoxelBlockExportReport subRep = MicroVoxelBlockExporter.ExportStaticBlock(subModel, in subOpts);
                if (!subRep.Success || subRep.BlockType == null)
                {
                    result.Errors.Add($"Sub-block '{subSafeName}' export failed: {subRep.ErrorMessage}");
                    return result;
                }

                Vector3Int relOffset = coord - effectiveAnchor;
                cellEntries.Add(new MultiBlockCellEntry
                {
                    localOffset = relOffset,
                    blockType   = subRep.BlockType,
                    blockId     = subRep.BlockId
                });

                result.SubBlockIds.Add(subRep.BlockId);
                totalTris += subRep.TotalTriangles;
                totalCols += subRep.ColliderBoxCount;

                if (relOffset == Vector3Int.zero || primaryBlock == null)
                {
                    primaryBlock = subRep.BlockType;
                    primaryModel = subModel;
                }
            }

            // 5. Create or update MicroVoxelMultiBlockTemplate & link every sub-block VoxelBlockType
            MicroVoxelMultiBlockTemplate multiTpl = existingTpl;
            if (multiTpl == null)
            {
                multiTpl = ScriptableObject.CreateInstance<MicroVoxelMultiBlockTemplate>();
                multiTpl.name = $"{safeName}_MultiBlock";
                AssetDatabase.CreateAsset(multiTpl, multiTplPath);
            }

            multiTpl.assemblyName         = displayName;
            multiTpl.gridSize             = gridSize;
            multiTpl.anchorOffset         = Vector3Int.zero;
            multiTpl.supports4WayRotation = blockOpts.Supports4WayRotation;
            multiTpl.cells                = cellEntries;

            var activeBlocks = new HashSet<VoxelBlockType>();
            for (int i = 0; i < cellEntries.Count; i++)
            {
                var bt = cellEntries[i].blockType;
                if (bt == null) continue;
                bt.multiBlockTemplate   = multiTpl;
                bt.multiBlockCellOffset = cellEntries[i].localOffset;
                EditorUtility.SetDirty(bt);
                activeBlocks.Add(bt);
            }

            foreach (var staleBt in previouslyLinkedBlocks)
            {
                if (staleBt != null && !activeBlocks.Contains(staleBt) && staleBt.multiBlockTemplate == multiTpl)
                {
                    staleBt.multiBlockTemplate   = null;
                    staleBt.multiBlockCellOffset = Vector3Int.zero;
                    EditorUtility.SetDirty(staleBt);
                }
            }

            // 6. Create or update linked VoxelStructureTemplate for Overworld/world-gen stamping
            if (!Directory.Exists(StructuresOutputDir)) Directory.CreateDirectory(StructuresOutputDir);
            var structTpl = AssetDatabase.LoadAssetAtPath<VoxelStructureTemplate>(structPath);
            if (structTpl == null)
            {
                structTpl = ScriptableObject.CreateInstance<VoxelStructureTemplate>();
                structTpl.name = $"{safeName}_Structure";
                AssetDatabase.CreateAsset(structTpl, structPath);
            }

            var structBlocks = new StructureBlock[cellEntries.Count];
            for (int i = 0; i < cellEntries.Count; i++)
                structBlocks[i] = new StructureBlock(cellEntries[i].localOffset, cellEntries[i].blockId, 0);

            structTpl.blocks      = structBlocks;
            structTpl.bounds      = gridSize;
            structTpl.anchor      = Vector3Int.zero;
            structTpl.replaceMode = ReplaceMode.ReplaceAirOnly;
            EditorUtility.SetDirty(structTpl);
            multiTpl.linkedStructureTemplate = structTpl;

            // 7. Render unified multi-cell isometric Sprite icon & 4-view QA contact sheet
            string genDir = $"{GeneratedRootDir}/{safeName}";
            if (!Directory.Exists(genDir)) Directory.CreateDirectory(genDir);
            string iconPath = $"{genDir}/{safeName}_Icon.png";
            Sprite iconSprite = MicroVoxelSoftwareThumbnailer.RenderAndSaveMultiCellIconSprite(
                multiGrid, paletteList, paletteEmissive, enableMicroAO, iconPath, 128);

            if (options.GenerateQaSheets)
            {
                string qaSheetPath = $"{options.QaPreviewDir.TrimEnd('/')}/{safeName}_sheet.png";
                if (MicroVoxelSoftwareThumbnailer.RenderAndSaveMultiCellQaContactSheet(
                    multiGrid, paletteList, paletteEmissive, enableMicroAO, qaSheetPath))
                {
                    result.QaContactSheetPath = qaSheetPath;
                }
            }

            // 8. Create ONE unified ItemData pointing to primaryBlockId & register once in DevMenuItemPalette
            if (!Directory.Exists(ItemsOutputDir)) Directory.CreateDirectory(ItemsOutputDir);
            string itemPath = (multiTpl.linkedItemData != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(multiTpl.linkedItemData)))
                ? AssetDatabase.GetAssetPath(multiTpl.linkedItemData)
                : $"{ItemsOutputDir}/{safeName}.asset";

            ItemData unifiedItem = MicroVoxelBlockExporter.CreateOrUpdateBlockItemData(
                itemPath, safeName, displayName, primaryBlock.blockId, iconSprite, overwriteDisplayName: true);
            multiTpl.linkedItemData = unifiedItem;
            if (primaryModel != null)
            {
                primaryModel.linkedItemData = unifiedItem;
                EditorUtility.SetDirty(primaryModel);
            }
            EditorUtility.SetDirty(multiTpl);

            if (blockOpts.RegisterInDevMenuPalette && unifiedItem != null)
            {
                string cat = string.IsNullOrWhiteSpace(blockOpts.DevMenuCategory) ? "Custom Blocks" : blockOpts.DevMenuCategory.Trim();
                int amt = blockOpts.DevMenuDefaultAmount > 0 ? Mathf.Clamp(blockOpts.DevMenuDefaultAmount, 1, 64) : 64;
                MicroVoxelBlockExporter.RegisterInDevMenuPalette(unifiedItem, primaryBlock, iconSprite, cat, amt, recordUndo: false, displayNameOverride: displayName);
            }

            // 9. Populate compile result & save index hash
            result.BlockId                    = primaryBlock.blockId;
            result.FaceOcclusionMask          = primaryBlock.faceOcclusionMask;
            result.TotalTriangles             = totalTris;
            result.ColliderBoxCount           = totalCols;
            result.BlockTypePath              = AssetDatabase.GetAssetPath(primaryBlock);
            result.BlockTypeGuid              = AssetDatabase.AssetPathToGUID(result.BlockTypePath);
            result.ItemDataPath               = itemPath;
            result.ExportedBlockType          = primaryBlock;
            result.ExportedMultiBlockTemplate = multiTpl;
            result.ExportedItemData           = unifiedItem;

            if (index != null)
            {
                index.Set(new MicroVoxelRecipeIndexEntry
                {
                    AssetName        = safeName,
                    RecipePath       = normPath,
                    RecipeSha256     = recipeSha,
                    ModelAssetPath   = multiTplPath,
                    ModelContentHash = ComputeMultiBlockContentHash(multiTpl)
                });
            }

            result.Success = true;
            result.Status  = "compiled";
            return result;
        }

        private static bool HasValidMultiBlockExport(MicroVoxelMultiBlockTemplate tpl)
        {
            if (tpl == null || tpl.cells == null || tpl.cells.Count == 0 || tpl.linkedItemData == null)
                return false;
            for (int i = 0; i < tpl.cells.Count; i++)
            {
                if (tpl.cells[i].blockType == null || tpl.cells[i].blockType.microVoxelModel == null)
                    return false;
            }
            return true;
        }

        private static string ComputeMultiBlockContentHash(MicroVoxelMultiBlockTemplate tpl)
        {
            if (tpl == null || tpl.cells == null) return "";
            var sb = new StringBuilder(tpl.cells.Count * 80);
            sb.Append(tpl.gridSize.x).Append('x').Append(tpl.gridSize.y).Append('x').Append(tpl.gridSize.z).Append('|');
            for (int i = 0; i < tpl.cells.Count; i++)
            {
                var c = tpl.cells[i];
                sb.Append(c.localOffset.x).Append(',').Append(c.localOffset.y).Append(',').Append(c.localOffset.z).Append(':');
                sb.Append(c.blockType != null && c.blockType.microVoxelModel != null
                    ? MicroVoxelRecipeIndex.ComputeModelContentHash(c.blockType.microVoxelModel)
                    : "null");
                sb.Append(';');
            }
            return MicroVoxelRecipeIndex.ComputeTextSha256(sb.ToString());
        }

        private static void PopulateSkippedMultiCellResult(
            RecipeCompileResult result, MicroVoxelMultiBlockTemplate tpl, string status)
        {
            result.Success                    = true;
            result.Status                     = status;
            result.GridSize                   = tpl.gridSize;
            result.ExportedMultiBlockTemplate = tpl;
            result.MultiBlockTemplatePath     = AssetDatabase.GetAssetPath(tpl);
            if (tpl.linkedStructureTemplate != null)
                result.StructureTemplatePath = AssetDatabase.GetAssetPath(tpl.linkedStructureTemplate);

            VoxelBlockType primary = null;
            int solidTotal = 0;
            for (int i = 0; i < tpl.cells.Count; i++)
            {
                var c = tpl.cells[i];
                if (c.blockType == null) continue;
                result.SubBlockIds.Add(c.blockType.blockId);
                if (c.blockType.microVoxelModel != null)
                    solidTotal += c.blockType.microVoxelModel.TotalSolidVoxelCount(visibleOnly: false);
                if (c.localOffset == tpl.anchorOffset || primary == null)
                    primary = c.blockType;
            }

            result.SolidVoxelCount = solidTotal;
            if (primary != null)
            {
                result.BlockId           = primary.blockId;
                result.FaceOcclusionMask = primary.faceOcclusionMask;
                result.BlockTypePath     = AssetDatabase.GetAssetPath(primary);
                result.BlockTypeGuid     = AssetDatabase.AssetPathToGUID(result.BlockTypePath);
                result.ExportedBlockType = primary;
            }
            if (tpl.linkedItemData != null)
            {
                result.ItemDataPath     = AssetDatabase.GetAssetPath(tpl.linkedItemData);
                result.ExportedItemData = tpl.linkedItemData;
            }
        }

        private static void ExecuteMultiGridOp(
            JsonValue opVal,
            string path,
            MicroVoxelMultiGrid grid,
            List<Color32> paletteList,
            List<bool> paletteEmissive,
            Dictionary<string, byte> paletteMap,
            Vector3Int offset,
            List<string> errors)
        {
            if (!opVal.IsObject)
            {
                errors.Add($"{path}: Expected operation object.");
                return;
            }

            var bounds = new Vector3Int(grid.SizeX, grid.SizeY, grid.SizeZ);
            var r = new JsonObjectReader(opVal.ObjectValue, path, errors);
            string opName = r.GetString("op", required: true);
            if (string.IsNullOrEmpty(opName)) return;

            switch (opName)
            {
                case "box":
                case "carveBox":
                {
                    bool carve = opName == "carveBox";
                    bool hasMin = TryReadVec3IntBounds(r, "min", path, bounds, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3IntBounds(r, "max", path, bounds, offset, true, errors, out Vector3Int max);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && (carve || col != 0))
                        grid.FillBox(min, max, col, mx, my, mz);
                    break;
                }

                case "frame":
                case "carveFrame":
                {
                    bool carve = opName == "carveFrame";
                    bool hasMin = TryReadVec3IntBounds(r, "min", path, bounds, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3IntBounds(r, "max", path, bounds, offset, true, errors, out Vector3Int max);
                    int thickness = r.GetInt("thickness", 1);
                    if (thickness < 1) errors.Add($"{path}.thickness: Must be >= 1.");
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && thickness >= 1 && (carve || col != 0))
                        grid.FillFrame(min, max, thickness, col, mx, my, mz);
                    break;
                }

                case "cylinder":
                case "carveCylinder":
                {
                    bool carve = opName == "carveCylinder";
                    string axisStr = r.GetString("axis", "y");
                    int axis = ParseAxis(axisStr, $"{path}.axis", errors);
                    int axisMaxLim = axis == 0 ? bounds.x : (axis == 1 ? bounds.y : bounds.z);
                    bool hasCenter = TryReadVec2Float(r, "center", path, errors, out Vector2 center);
                    float radius = r.GetFloat("radius", 0f, required: true);
                    int aMin = r.GetInt("min", 0, required: true) + GetAxisComponent(offset, axis);
                    int aMax = r.GetInt("max", axisMaxLim - 1, required: true) + GetAxisComponent(offset, axis);
                    bool hollow = r.GetBool("hollow", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();

                    if (radius <= 0f) errors.Add($"{path}.radius: Must be > 0.");
                    if (axis >= 0 && (aMin < 0 || aMin >= axisMaxLim || aMax < 0 || aMax >= axisMaxLim))
                        errors.Add($"{path}: Cylinder axis range [{aMin}..{aMax}] out of bounds [0..{axisMaxLim - 1}].");

                    if (axis >= 0 && hasCenter && radius > 0f && aMin >= 0 && aMin < axisMaxLim && aMax >= 0 && aMax < axisMaxLim && (carve || col != 0))
                        grid.FillCylinder(axis, center + GetPerpOffset(offset, axis), radius, aMin, aMax, col, hollow, mx, my, mz);
                    break;
                }

                case "ellipsoid":
                case "carveEllipsoid":
                case "sphere":
                case "carveSphere":
                {
                    bool carve = opName == "carveEllipsoid" || opName == "carveSphere";
                    bool hasCenter = TryReadVec3Float(r, "center", path, errors, out Vector3 center);
                    Vector3 radii = Vector3.zero;
                    bool hasRadii;
                    if (r.HasKey("radii"))
                        hasRadii = TryReadVec3Float(r, "radii", path, errors, out radii);
                    else
                    {
                        float rad = r.GetFloat("radius", 0f, required: true);
                        radii = new Vector3(rad, rad, rad);
                        hasRadii = rad > 0f;
                    }
                    bool hollow = r.GetBool("hollow", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();

                    if (radii.x <= 0f || radii.y <= 0f || radii.z <= 0f)
                        errors.Add($"{path}: Radius/radii must be > 0.");
                    else if (hasCenter && hasRadii && (carve || col != 0))
                        grid.FillEllipsoid(center + (Vector3)offset, radii, col, hollow, mx, my, mz);
                    break;
                }

                case "wedge":
                case "carveWedge":
                {
                    bool carve = opName == "carveWedge";
                    bool hasMin = TryReadVec3IntBounds(r, "min", path, bounds, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3IntBounds(r, "max", path, bounds, offset, true, errors, out Vector3Int max);
                    string slopeStr = r.GetString("slope", "+Z");
                    bool validSlope = TryParseWedgeSlope(slopeStr, out MicroVoxelOperations.WedgeSlopeDir slopeDir);
                    if (!validSlope) errors.Add($"{path}.slope: Invalid slope '{slopeStr}'.");
                    bool invertY = r.GetBool("invertY", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && validSlope && (carve || col != 0))
                        grid.FillWedge(min, max, slopeDir, invertY, col, mx, my, mz);
                    break;
                }

                case "line":
                case "carveLine":
                {
                    bool carve = opName == "carveLine";
                    bool hasFrom = TryReadVec3IntBounds(r, "from", path, bounds, offset, true, errors, out Vector3Int from);
                    bool hasTo   = TryReadVec3IntBounds(r, "to",   path, bounds, offset, true, errors, out Vector3Int to);
                    float radius = r.GetFloat("radius", 0f);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasFrom && hasTo && (carve || col != 0))
                        grid.DrawLine(from, to, radius, col, mx, my, mz);
                    break;
                }

                case "voxel":
                case "voxels":
                {
                    var coords = new List<Vector3Int>();
                    if (r.HasKey("coord") && TryReadVec3IntBounds(r, "coord", path, bounds, offset, true, errors, out Vector3Int c))
                        coords.Add(c);
                    if (r.HasKey("coords"))
                    {
                        var arr = r.GetArray("coords", required: false);
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                                if (TryParseVec3IntValueBounds(arr[i], $"{path}.coords[{i}]", bounds, offset, true, errors, out Vector3Int cv))
                                    coords.Add(cv);
                        }
                    }
                    if (coords.Count == 0 && !r.HasKey("coord") && !r.HasKey("coords"))
                        errors.Add($"{path}: Expected 'coord' or 'coords'.");

                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: true, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    for (int i = 0; i < coords.Count; i++)
                        grid.SetVoxelWithMirror(coords[i], col, mx, my, mz);
                    break;
                }

                case "paintFace":
                {
                    bool hasMin = TryReadVec3IntBounds(r, "min", path, bounds, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3IntBounds(r, "max", path, bounds, offset, true, errors, out Vector3Int max);
                    string faceStr = r.GetString("face", required: true);
                    int faceDir = ParseFaceDir(faceStr, $"{path}.face", errors);
                    bool exposedOnly = r.GetBool("exposedOnly", true);
                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && faceDir >= 0 && col != 0)
                        grid.PaintBoxFace(min, max, faceDir, col, exposedOnly, mx, my, mz);
                    break;
                }

                case "dither":
                {
                    bool hasMin = TryReadVec3IntBounds(r, "min", path, bounds, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3IntBounds(r, "max", path, bounds, offset, true, errors, out Vector3Int max);
                    byte targetCol = r.HasKey("target")
                        ? ResolveOpColor(r, "target", path, paletteList, paletteEmissive, paletteMap, allowEmpty: true, errors)
                        : (byte)0;
                    byte altCol = ResolveOpColor(r, "alt", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    float chance = r.GetFloat("chance", 0.2f);
                    int seed = r.GetInt("seed", 1337);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && altCol != 0)
                        grid.DitherColorInBox(min, max, targetCol, altCol, chance, seed);
                    break;
                }

                case "repeat":
                {
                    int count = r.GetInt("count", 0, required: true);
                    bool hasStride = TryReadVec3IntBounds(r, "stride", path, bounds, Vector3Int.zero, checkBounds: false, errors, out Vector3Int stride);
                    var subOps = r.GetArray("ops", required: false);
                    bool hasSingle = r.TryGetRaw("subOp", out JsonValue singleOp);
                    r.ValidateNoUnknownKeys();

                    if (count < 1 || count > 64) errors.Add($"{path}.count: Must be in [1..64].");
                    if ((subOps == null || subOps.Count == 0) && (!hasSingle || singleOp == null || singleOp.IsNull))
                        errors.Add($"{path}: Expected 'ops' array or 'subOp' object.");

                    if (count >= 1 && count <= 64 && hasStride)
                    {
                        for (int k = 0; k < count; k++)
                        {
                            Vector3Int iterOffset = offset + stride * k;
                            if (hasSingle && singleOp != null && !singleOp.IsNull)
                                ExecuteMultiGridOp(singleOp, $"{path}.subOp[{k}]", grid, paletteList, paletteEmissive, paletteMap, iterOffset, errors);
                            if (subOps != null)
                            {
                                for (int si = 0; si < subOps.Count; si++)
                                    ExecuteMultiGridOp(subOps[si], $"{path}.ops[{si}]@iter{k}", grid, paletteList, paletteEmissive, paletteMap, iterOffset, errors);
                            }
                        }
                    }
                    break;
                }

                case "hollow":
                    r.ValidateNoUnknownKeys();
                    grid.Hollow();
                    break;

                case "fillCavities":
                {
                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    r.ValidateNoUnknownKeys();
                    if (col != 0) grid.FillInteriorCavities(col);
                    break;
                }

                case "nudge":
                {
                    bool hasDelta = TryReadVec3IntBounds(r, "delta", path, bounds, Vector3Int.zero, checkBounds: false, errors, out Vector3Int delta);
                    r.ValidateNoUnknownKeys();
                    if (hasDelta) grid.Nudge(delta);
                    break;
                }

                case "replaceColor":
                {
                    byte fromCol = ResolveOpColor(r, "from", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    byte toCol   = ResolveOpColor(r, "to",   path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    r.ValidateNoUnknownKeys();
                    if (fromCol != 0 && toCol != 0) grid.ReplaceColor(fromCol, toCol);
                    break;
                }

                case "rotate90":
                case "preset":
                    errors.Add($"{path}.op: Operation '{opName}' is only supported on single-cell [1,1,1] recipes.");
                    break;

                default:
                    errors.Add($"{path}.op: Unknown operation '{opName}'.");
                    break;
            }
        }

        // ── Declarative CSG Operation Executor ───────────────────────────────

        private static void ExecuteOp(
            JsonValue opVal,
            string path,
            MicroVoxelPart part,
            int res,
            List<Color32> paletteList,
            List<bool> paletteEmissive,
            Dictionary<string, byte> paletteMap,
            Vector3Int offset,
            List<string> errors)
        {
            if (!opVal.IsObject)
            {
                errors.Add($"{path}: Expected operation object.");
                return;
            }

            var r = new JsonObjectReader(opVal.ObjectValue, path, errors);
            string opName = r.GetString("op", required: true);
            if (string.IsNullOrEmpty(opName)) return;

            switch (opName)
            {
                case "box":
                case "carveBox":
                {
                    bool carve = opName == "carveBox";
                    bool hasMin = TryReadVec3Int(r, "min", path, res, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3Int(r, "max", path, res, offset, true, errors, out Vector3Int max);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && (carve || col != 0))
                        MicroVoxelOperations.FillBox(part, res, min, max, col, mx, my, mz);
                    break;
                }

                case "frame":
                case "carveFrame":
                {
                    bool carve = opName == "carveFrame";
                    bool hasMin = TryReadVec3Int(r, "min", path, res, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3Int(r, "max", path, res, offset, true, errors, out Vector3Int max);
                    int thickness = r.GetInt("thickness", 1);
                    if (thickness < 1) errors.Add($"{path}.thickness: Must be >= 1.");
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && thickness >= 1 && (carve || col != 0))
                        MicroVoxelOperations.FillFrame(part, res, min, max, thickness, col, mx, my, mz);
                    break;
                }

                case "cylinder":
                case "carveCylinder":
                {
                    bool carve = opName == "carveCylinder";
                    string axisStr = r.GetString("axis", "y");
                    int axis = ParseAxis(axisStr, $"{path}.axis", errors);
                    bool hasCenter = TryReadVec2Float(r, "center", path, errors, out Vector2 center);
                    float radius = r.GetFloat("radius", 0f, required: true);
                    int aMin = r.GetInt("min", 0, required: true) + GetAxisComponent(offset, axis);
                    int aMax = r.GetInt("max", res - 1, required: true) + GetAxisComponent(offset, axis);
                    bool hollow = r.GetBool("hollow", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();

                    if (radius <= 0f) errors.Add($"{path}.radius: Must be > 0.");
                    if (aMin < 0 || aMin >= res || aMax < 0 || aMax >= res)
                        errors.Add($"{path}: Cylinder axis range [{aMin}..{aMax}] out of bounds [0..{res - 1}].");

                    if (axis >= 0 && hasCenter && radius > 0f && aMin >= 0 && aMin < res && aMax >= 0 && aMax < res && (carve || col != 0))
                    {
                        Vector2 shiftedCenter = center + GetPerpOffset(offset, axis);
                        MicroVoxelOperations.FillCylinder(part, res, axis, shiftedCenter, radius, aMin, aMax, col, hollow, mx, my, mz);
                    }
                    break;
                }

                case "ellipsoid":
                case "carveEllipsoid":
                case "sphere":
                case "carveSphere":
                {
                    bool carve = opName == "carveEllipsoid" || opName == "carveSphere";
                    bool hasCenter = TryReadVec3Float(r, "center", path, errors, out Vector3 center);
                    Vector3 radii = Vector3.zero;
                    bool hasRadii = false;
                    if (r.HasKey("radii"))
                    {
                        hasRadii = TryReadVec3Float(r, "radii", path, errors, out radii);
                    }
                    else
                    {
                        float rad = r.GetFloat("radius", 0f, required: true);
                        radii = new Vector3(rad, rad, rad);
                        hasRadii = rad > 0f;
                    }
                    bool hollow = r.GetBool("hollow", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();

                    if (radii.x <= 0f || radii.y <= 0f || radii.z <= 0f)
                        errors.Add($"{path}: Radius/radii must be > 0.");
                    else if (hasCenter && hasRadii && (carve || col != 0))
                        MicroVoxelOperations.FillEllipsoid(part, res, center + (Vector3)offset, radii, col, hollow, mx, my, mz);
                    break;
                }

                case "wedge":
                case "carveWedge":
                {
                    bool carve = opName == "carveWedge";
                    bool hasMin = TryReadVec3Int(r, "min", path, res, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3Int(r, "max", path, res, offset, true, errors, out Vector3Int max);
                    string slopeStr = r.GetString("slope", "+Z");
                    bool validSlope = TryParseWedgeSlope(slopeStr, out MicroVoxelOperations.WedgeSlopeDir slopeDir);
                    if (!validSlope)
                        errors.Add($"{path}.slope: Invalid slope '{slopeStr}' (expected '+Z', '-Z', '+X', or '-X').");
                    bool invertY = r.GetBool("invertY", false);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && validSlope && (carve || col != 0))
                        MicroVoxelOperations.FillWedge(part, res, min, max, slopeDir, invertY, col, mx, my, mz);
                    break;
                }

                case "line":
                case "carveLine":
                {
                    bool carve = opName == "carveLine";
                    bool hasFrom = TryReadVec3Int(r, "from", path, res, offset, true, errors, out Vector3Int from);
                    bool hasTo   = TryReadVec3Int(r, "to",   path, res, offset, true, errors, out Vector3Int to);
                    float radius = r.GetFloat("radius", 0f);
                    byte col = carve ? (byte)0 : ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasFrom && hasTo && (carve || col != 0))
                        MicroVoxelOperations.DrawLine(part, res, from, to, radius, col, mx, my, mz);
                    break;
                }

                case "voxel":
                case "voxels":
                {
                    var coords = new List<Vector3Int>();
                    if (r.HasKey("coord"))
                    {
                        if (TryReadVec3Int(r, "coord", path, res, offset, true, errors, out Vector3Int c))
                            coords.Add(c);
                    }
                    if (r.HasKey("coords"))
                    {
                        var arr = r.GetArray("coords", required: false);
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Count; i++)
                            {
                                if (TryParseVec3IntValue(arr[i], $"{path}.coords[{i}]", res, offset, true, errors, out Vector3Int c))
                                    coords.Add(c);
                            }
                        }
                    }
                    if (coords.Count == 0 && !r.HasKey("coord") && !r.HasKey("coords"))
                        errors.Add($"{path}: Expected 'coord' or 'coords'.");

                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: true, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();

                    var sym = new List<(Vector3Int pos, bool fx, bool fy, bool fz)>(8);
                    for (int i = 0; i < coords.Count; i++)
                    {
                        MicroVoxelOperations.CollectSymmetryCoords(coords[i], res, mx, my, mz, sym);
                        for (int s = 0; s < sym.Count; s++)
                        {
                            var p = sym[s].pos;
                            part.SetVoxel(p.x, p.y, p.z, res, col);
                        }
                    }
                    break;
                }

                case "paintFace":
                {
                    bool hasMin = TryReadVec3Int(r, "min", path, res, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3Int(r, "max", path, res, offset, true, errors, out Vector3Int max);
                    string faceStr = r.GetString("face", required: true);
                    int faceDir = ParseFaceDir(faceStr, $"{path}.face", errors);
                    bool exposedOnly = r.GetBool("exposedOnly", true);
                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    ReadMirror(r, path, errors, out bool mx, out bool my, out bool mz);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && faceDir >= 0 && col != 0)
                        MicroVoxelOperations.PaintBoxFace(part, res, min, max, faceDir, col, exposedOnly, mx, my, mz);
                    break;
                }

                case "dither":
                {
                    bool hasMin = TryReadVec3Int(r, "min", path, res, offset, true, errors, out Vector3Int min);
                    bool hasMax = TryReadVec3Int(r, "max", path, res, offset, true, errors, out Vector3Int max);
                    byte targetCol = r.HasKey("target")
                        ? ResolveOpColor(r, "target", path, paletteList, paletteEmissive, paletteMap, allowEmpty: true, errors)
                        : (byte)0;
                    byte altCol = ResolveOpColor(r, "alt", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    float chance = r.GetFloat("chance", 0.2f);
                    int seed = r.GetInt("seed", 1337);
                    r.ValidateNoUnknownKeys();
                    if (hasMin && hasMax && altCol != 0)
                        MicroVoxelOperations.DitherColorInBox(part, res, min, max, targetCol, altCol, chance, seed);
                    break;
                }

                case "repeat":
                {
                    int count = r.GetInt("count", 0, required: true);
                    bool hasStride = TryReadVec3Int(r, "stride", path, res, Vector3Int.zero, checkBounds: false, errors, out Vector3Int stride);
                    var subOps = r.GetArray("ops", required: false);
                    bool hasSingle = r.TryGetRaw("subOp", out JsonValue singleOp);
                    r.ValidateNoUnknownKeys();

                    if (count < 1 || count > 64)
                        errors.Add($"{path}.count: Must be in [1..64].");
                    if ((subOps == null || subOps.Count == 0) && (!hasSingle || singleOp == null || singleOp.IsNull))
                        errors.Add($"{path}: Expected 'ops' array or 'subOp' object.");

                    if (count >= 1 && count <= 64 && hasStride)
                    {
                        for (int k = 0; k < count; k++)
                        {
                            Vector3Int iterOffset = offset + stride * k;
                            if (hasSingle && singleOp != null && !singleOp.IsNull)
                                ExecuteOp(singleOp, $"{path}.subOp[{k}]", part, res, paletteList, paletteEmissive, paletteMap, iterOffset, errors);
                            if (subOps != null)
                            {
                                for (int si = 0; si < subOps.Count; si++)
                                    ExecuteOp(subOps[si], $"{path}.ops[{si}]@iter{k}", part, res, paletteList, paletteEmissive, paletteMap, iterOffset, errors);
                            }
                        }
                    }
                    break;
                }

                case "hollow":
                    r.ValidateNoUnknownKeys();
                    MicroVoxelOperations.HollowPart(part, res);
                    break;

                case "fillCavities":
                {
                    byte col = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    r.ValidateNoUnknownKeys();
                    if (col != 0) MicroVoxelOperations.FillInteriorCavities(part, res, col);
                    break;
                }

                case "nudge":
                {
                    bool hasDelta = TryReadVec3Int(r, "delta", path, res, Vector3Int.zero, checkBounds: false, errors, out Vector3Int delta);
                    r.ValidateNoUnknownKeys();
                    if (hasDelta) MicroVoxelOperations.NudgePart(part, res, delta);
                    break;
                }

                case "rotate90":
                {
                    string axisStr = r.GetString("axis", "y");
                    int axis = ParseAxis(axisStr, $"{path}.axis", errors);
                    bool cw = r.GetBool("clockwise", true);
                    r.ValidateNoUnknownKeys();
                    if (axis >= 0) MicroVoxelOperations.RotatePart90(part, res, axis, cw);
                    break;
                }

                case "replaceColor":
                {
                    byte fromCol = ResolveOpColor(r, "from", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    byte toCol   = ResolveOpColor(r, "to",   path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    r.ValidateNoUnknownKeys();
                    if (fromCol != 0 && toCol != 0) MicroVoxelOperations.ReplaceColor(part, res, fromCol, toCol);
                    break;
                }

                case "preset":
                {
                    string presetName = r.GetString("name", required: true);
                    byte c1 = ResolveOpColor(r, "color", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors);
                    byte c2 = r.HasKey("accent")
                        ? ResolveOpColor(r, "accent", path, paletteList, paletteEmissive, paletteMap, allowEmpty: false, errors)
                        : c1;
                    r.ValidateNoUnknownKeys();
                    if (Enum.TryParse(presetName, ignoreCase: true, out MicroVoxelOperations.StarterPreset preset))
                        MicroVoxelOperations.ApplyStarterPreset(part, res, preset, c1, c2);
                    else
                        errors.Add($"{path}.name: Unknown starter preset '{presetName}'.");
                    break;
                }

                default:
                    errors.Add($"{path}.op: Unknown operation '{opName}'.");
                    break;
            }
        }

        // ── Parsing & Validation Utilities ───────────────────────────────────

        private static byte ResolveOpColor(
            JsonObjectReader reader, string key, string path,
            List<Color32> paletteList, List<bool> paletteEmissive, Dictionary<string, byte> paletteMap,
            bool allowEmpty, List<string> errors)
        {
            string val = reader.GetString(key, null, required: !allowEmpty);
            if (string.IsNullOrEmpty(val) || string.Equals(val, "empty", StringComparison.OrdinalIgnoreCase))
            {
                if (!allowEmpty) errors.Add($"{path}.{key}: Color cannot be empty.");
                return 0;
            }

            if (paletteMap.TryGetValue(val, out byte idx))
                return idx;

            if (val.StartsWith("#", StringComparison.Ordinal) && TryParseHexColor(val, out Color32 hexCol))
            {
                for (int i = 1; i < paletteList.Count; i++)
                {
                    Color32 p = paletteList[i];
                    bool isEm = paletteEmissive != null && i < paletteEmissive.Count && paletteEmissive[i];
                    if (!isEm && p.r == hexCol.r && p.g == hexCol.g && p.b == hexCol.b)
                        return (byte)i;
                }
                if (paletteList.Count < 256)
                {
                    paletteList.Add(hexCol);
                    paletteEmissive?.Add(false);
                    return (byte)(paletteList.Count - 1);
                }
                errors.Add($"{path}.{key}: Palette full (255 colors), cannot add inline color '{val}'.");
                return 0;
            }

            errors.Add($"{path}.{key}: Unknown palette color '{val}'.");
            return 0;
        }

        private static void ReadMirror(JsonObjectReader r, string path, List<string> errors, out bool mx, out bool my, out bool mz)
        {
            mx = my = mz = false;
            var arr = r.GetArray("mirror", required: false);
            if (arr == null) return;
            for (int i = 0; i < arr.Count; i++)
            {
                if (!arr[i].IsString)
                {
                    errors.Add($"{path}.mirror[{i}]: Expected axis string 'x', 'y', or 'z'.");
                    continue;
                }
                switch (arr[i].StringValue.Trim().ToLowerInvariant())
                {
                    case "x": mx = true; break;
                    case "y": my = true; break;
                    case "z": mz = true; break;
                    default: errors.Add($"{path}.mirror[{i}]: Invalid mirror axis '{arr[i].StringValue}' (expected 'x', 'y', or 'z')."); break;
                }
            }
        }

        private static bool TryReadVec3Int(
            JsonObjectReader r, string key, string path, int res, Vector3Int offset, bool checkBounds,
            List<string> errors, out Vector3Int vec)
            => TryReadVec3IntBounds(r, key, path, new Vector3Int(res, res, res), offset, checkBounds, errors, out vec);

        private static bool TryParseVec3IntValue(
            JsonValue val, string path, int res, Vector3Int offset, bool checkBounds,
            List<string> errors, out Vector3Int vec)
            => TryParseVec3IntValueBounds(val, path, new Vector3Int(res, res, res), offset, checkBounds, errors, out vec);

        private static bool TryReadVec3IntBounds(
            JsonObjectReader r, string key, string path, Vector3Int bounds, Vector3Int offset, bool checkBounds,
            List<string> errors, out Vector3Int vec)
        {
            vec = Vector3Int.zero;
            var arr = r.GetArray(key, required: true);
            if (arr == null) return false;
            return TryParseVec3IntValueBounds(new JsonValue(arr), $"{path}.{key}", bounds, offset, checkBounds, errors, out vec);
        }

        private static bool TryParseVec3IntValueBounds(
            JsonValue val, string path, Vector3Int bounds, Vector3Int offset, bool checkBounds,
            List<string> errors, out Vector3Int vec)
        {
            vec = Vector3Int.zero;
            if (!val.IsArray || val.ArrayValue.Count != 3)
            {
                errors.Add($"{path}: Expected [x, y, z] integer array of length 3.");
                return false;
            }
            var a = val.ArrayValue;
            for (int i = 0; i < 3; i++)
            {
                if (!a[i].IsNumber || Math.Abs(a[i].NumberValue - Math.Round(a[i].NumberValue)) > 1e-6)
                {
                    errors.Add($"{path}[{i}]: Expected integer coordinate.");
                    return false;
                }
            }

            vec = new Vector3Int(
                (int)Math.Round(a[0].NumberValue) + offset.x,
                (int)Math.Round(a[1].NumberValue) + offset.y,
                (int)Math.Round(a[2].NumberValue) + offset.z);

            if (checkBounds && ((uint)vec.x >= (uint)bounds.x || (uint)vec.y >= (uint)bounds.y || (uint)vec.z >= (uint)bounds.z))
            {
                errors.Add($"{path}: Coordinate ({vec.x}, {vec.y}, {vec.z}) out of bounds [0..{bounds.x - 1}, 0..{bounds.y - 1}, 0..{bounds.z - 1}].");
                return false;
            }
            return true;
        }

        private static bool TryReadVec2Float(JsonObjectReader r, string key, string path, List<string> errors, out Vector2 vec)
        {
            vec = Vector2.zero;
            var arr = r.GetArray(key, required: true);
            if (arr == null || arr.Count != 2 || !arr[0].IsNumber || !arr[1].IsNumber)
            {
                errors.Add($"{path}.{key}: Expected [u, v] number array of length 2.");
                return false;
            }
            vec = new Vector2((float)arr[0].NumberValue, (float)arr[1].NumberValue);
            return true;
        }

        private static bool TryReadVec3Float(JsonObjectReader r, string key, string path, List<string> errors, out Vector3 vec)
        {
            vec = Vector3.zero;
            var arr = r.GetArray(key, required: true);
            if (arr == null || arr.Count != 3 || !arr[0].IsNumber || !arr[1].IsNumber || !arr[2].IsNumber)
            {
                errors.Add($"{path}.{key}: Expected [x, y, z] number array of length 3.");
                return false;
            }
            vec = new Vector3((float)arr[0].NumberValue, (float)arr[1].NumberValue, (float)arr[2].NumberValue);
            return true;
        }

        private static Vector3 ResolvePivot(JsonValue val, string path, MicroVoxelPart part, int res, List<string> errors)
        {
            if (val.IsString)
                return ResolveSemanticPivot(val.StringValue, part, res, path, errors);

            if (val.IsArray && val.ArrayValue.Count == 3 &&
                val.ArrayValue[0].IsNumber && val.ArrayValue[1].IsNumber && val.ArrayValue[2].IsNumber)
            {
                return new Vector3(
                    (float)val.ArrayValue[0].NumberValue,
                    (float)val.ArrayValue[1].NumberValue,
                    (float)val.ArrayValue[2].NumberValue);
            }

            errors.Add($"{path}: Pivot must be [x, y, z] or a semantic name ('bottomCenter', 'center', 'topCenter', 'backHinge', 'frontHinge', 'leftHinge', 'rightHinge', 'origin').");
            return new Vector3(res * 0.5f, 0f, res * 0.5f);
        }

        private static Vector3 ResolveSemanticPivot(string anchor, MicroVoxelPart part, int res, string path = null, List<string> errors = null)
        {
            bool hasBounds = TryComputePartBounds(part, res, out Vector3 minSub, out Vector3 maxSub);
            if (!hasBounds) { minSub = Vector3.zero; maxSub = new Vector3(res, res, res); }

            Vector3 Lerp3(float tx, float ty, float tz) => new Vector3(
                Mathf.Lerp(minSub.x, maxSub.x, tx),
                Mathf.Lerp(minSub.y, maxSub.y, ty),
                Mathf.Lerp(minSub.z, maxSub.z, tz));

            switch ((anchor ?? "bottomCenter").Trim().ToLowerInvariant())
            {
                case "bottomcenter": return Lerp3(0.5f, 0.0f, 0.5f);
                case "center":       return Lerp3(0.5f, 0.5f, 0.5f);
                case "topcenter":    return Lerp3(0.5f, 1.0f, 0.5f);
                case "backhinge":    return Lerp3(0.5f, 0.0f, 0.0f);
                case "fronthinge":   return Lerp3(0.5f, 0.0f, 1.0f);
                case "lefthinge":    return Lerp3(0.0f, 0.0f, 0.5f);
                case "righthinge":   return Lerp3(1.0f, 0.0f, 0.5f);
                case "origin":       return Vector3.zero;
                default:
                    if (errors != null)
                        errors.Add($"{path}: Unknown semantic pivot '{anchor}'.");
                    return new Vector3(res * 0.5f, 0f, res * 0.5f);
            }
        }

        private static bool TryComputePartBounds(MicroVoxelPart part, int res, out Vector3 minSub, out Vector3 maxSub)
        {
            minSub = Vector3.zero; maxSub = Vector3.zero;
            if (part?.voxels == null) return false;
            if (!TryComputeIntBounds(part.voxels, res, out Vector3Int mn, out Vector3Int mx)) return false;
            minSub = new Vector3(mn.x, mn.y, mn.z);
            maxSub = new Vector3(mx.x + 1, mx.y + 1, mx.z + 1);
            return true;
        }

        private static bool TryComputeIntBounds(byte[] grid, int res, out Vector3Int min, out Vector3Int max)
        {
            min = new Vector3Int(res, res, res);
            max = new Vector3Int(-1, -1, -1);
            if (grid == null || grid.Length < res * res * res) return false;

            for (int x = 0; x < res; x++)
            for (int z = 0; z < res; z++)
            {
                int col = (x * res + z) * res;
                for (int y = 0; y < res; y++)
                {
                    if (grid[col + y] == 0) continue;
                    if (x < min.x) min.x = x; if (x > max.x) max.x = x;
                    if (y < min.y) min.y = y; if (y > max.y) max.y = y;
                    if (z < min.z) min.z = z; if (z > max.z) max.z = z;
                }
            }
            return max.x >= 0;
        }

        private static bool HasValidLinkedExport(MicroVoxelModelAsset model, MicroVoxelOutputMode mode)
        {
            if (mode == MicroVoxelOutputMode.StaticVoxelBlock)
                return model.linkedBlockType != null && model.linkedItemData != null;
            return model.linkedPrefab != null && model.linkedItemData != null;
        }

        private static void PopulateSkippedResult(
            RecipeCompileResult result, MicroVoxelModelAsset existing, MicroVoxelOutputMode mode, string status)
        {
            result.Success         = true;
            result.Status          = status;
            result.PartCount       = existing.parts != null ? existing.parts.Count : 0;
            result.SolidVoxelCount = existing.TotalSolidVoxelCount(visibleOnly: false);

            if (mode == MicroVoxelOutputMode.StaticVoxelBlock && existing.linkedBlockType != null)
            {
                result.BlockId           = existing.linkedBlockType.blockId;
                result.FaceOcclusionMask = existing.linkedBlockType.faceOcclusionMask;
                result.BlockTypePath     = AssetDatabase.GetAssetPath(existing.linkedBlockType);
                result.BlockTypeGuid     = AssetDatabase.AssetPathToGUID(result.BlockTypePath);
                result.ExportedBlockType = existing.linkedBlockType;
            }
            else if (mode == MicroVoxelOutputMode.MultiPartEntity && existing.linkedPrefab != null)
            {
                result.PrefabPath     = AssetDatabase.GetAssetPath(existing.linkedPrefab);
                result.ExportedPrefab = existing.linkedPrefab;
            }

            if (existing.linkedItemData != null)
            {
                result.ItemDataPath     = AssetDatabase.GetAssetPath(existing.linkedItemData);
                result.ExportedItemData = existing.linkedItemData;
            }
        }

        private static bool TryParseOutputMode(string s, out MicroVoxelOutputMode mode)
        {
            if (string.Equals(s, "StaticVoxelBlock", StringComparison.OrdinalIgnoreCase)) { mode = MicroVoxelOutputMode.StaticVoxelBlock; return true; }
            if (string.Equals(s, "MultiPartEntity",  StringComparison.OrdinalIgnoreCase)) { mode = MicroVoxelOutputMode.MultiPartEntity;  return true; }
            mode = MicroVoxelOutputMode.StaticVoxelBlock;
            return false;
        }

        private static bool TryParseTextureMode(string s, out MicroVoxelTextureMode mode)
        {
            if (string.Equals(s, "VertexColors",      StringComparison.OrdinalIgnoreCase)) { mode = MicroVoxelTextureMode.VertexColors;      return true; }
            if (string.Equals(s, "BakedPointTexture", StringComparison.OrdinalIgnoreCase)) { mode = MicroVoxelTextureMode.BakedPointTexture; return true; }
            mode = MicroVoxelTextureMode.VertexColors;
            return false;
        }

        private static int ParseAxis(string s, string path, List<string> errors)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "x": return 0;
                case "y": return 1;
                case "z": return 2;
                default:
                    errors.Add($"{path}: Invalid axis '{s}' (expected 'x', 'y', or 'z').");
                    return -1;
            }
        }

        private static int GetAxisComponent(Vector3Int v, int axis) => axis == 0 ? v.x : (axis == 1 ? v.y : v.z);
        private static Vector2 GetPerpOffset(Vector3Int v, int axis)
            => axis == 0 ? new Vector2(v.y, v.z) : (axis == 1 ? new Vector2(v.x, v.z) : new Vector2(v.x, v.y));

        private static bool TryParseWedgeSlope(string s, out MicroVoxelOperations.WedgeSlopeDir dir)
        {
            switch ((s ?? "").Trim().ToUpperInvariant())
            {
                case "+Z": case "PLUSZ":  case "NORTH": dir = MicroVoxelOperations.WedgeSlopeDir.PlusZ;  return true;
                case "-Z": case "MINUSZ": case "SOUTH": dir = MicroVoxelOperations.WedgeSlopeDir.MinusZ; return true;
                case "+X": case "PLUSX":  case "EAST":  dir = MicroVoxelOperations.WedgeSlopeDir.PlusX;  return true;
                case "-X": case "MINUSX": case "WEST":  dir = MicroVoxelOperations.WedgeSlopeDir.MinusX; return true;
                default: dir = MicroVoxelOperations.WedgeSlopeDir.PlusZ; return false;
            }
        }

        private static int ParseFaceDir(string s, string path, List<string> errors)
        {
            switch ((s ?? "").Trim().ToUpperInvariant())
            {
                case "+Y": case "TOP":    case "UP":     return 0;
                case "-Y": case "BOTTOM": case "DOWN":   return 1;
                case "+Z": case "FRONT":  case "NORTH":  return 2;
                case "-Z": case "BACK":   case "SOUTH":  return 3;
                case "-X": case "LEFT":   case "WEST":   return 4;
                case "+X": case "RIGHT":  case "EAST":   return 5;
                default:
                    errors.Add($"{path}: Invalid face '{s}' (expected '+Y', '-Y', '+Z', '-Z', '-X', or '+X').");
                    return -1;
            }
        }

        public static bool TryParseHexColor(string hex, out Color32 color)
        {
            color = new Color32(255, 255, 255, 255);
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);

            if (s.Length == 3)
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });

            if (s.Length != 6 && s.Length != 8) return false;

            if (!byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)) return false;
            if (!byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)) return false;
            if (!byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return false;
            byte a = 255;
            if (s.Length == 8 && !byte.TryParse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) return false;

            color = new Color32(r, g, b, a);
            return true;
        }
    }
}
