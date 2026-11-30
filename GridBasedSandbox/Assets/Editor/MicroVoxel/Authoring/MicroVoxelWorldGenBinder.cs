using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelWorldGenBinder — Declarative, slug-based, idempotent world-gen
//  wiring engine for .mvpack.json manifests.
//
//  Resolves VoxelBlockType references by logical asset slug (zero manual Unity
//  GUID hunting!) and updates:
//   • BackroomsZoneProfile.propRules (tagged per packId for clean re-runs)
//   • BackroomsFeatureRoom assets + BackroomsGenerator.specialRooms registration
//   • Overworld VoxelStructureTemplate + WorldFeature + BiomeDefinition / globalFeatures
// ─────────────────────────────────────────────────────────────────────────────

namespace MicroVoxelAuthoring
{
    public sealed class WorldGenBindReport
    {
        public int          ZonesUpdated;
        public int          RoomsUpdated;
        public int          StructuresUpdated;
        public int          EntityZonesUpdated;
        public int          EntityBiomesUpdated;
        public List<string> ModifiedAssets = new List<string>();
        public List<string> Warnings       = new List<string>();
        public List<string> Errors         = new List<string>();

        public JsonValue ToJson()
        {
            return new JsonValue(new Dictionary<string, JsonValue>
            {
                ["zonesUpdated"]        = new JsonValue(ZonesUpdated),
                ["roomsUpdated"]        = new JsonValue(RoomsUpdated),
                ["structuresUpdated"]   = new JsonValue(StructuresUpdated),
                ["entityZonesUpdated"]  = new JsonValue(EntityZonesUpdated),
                ["entityBiomesUpdated"] = new JsonValue(EntityBiomesUpdated),
                ["modifiedAssets"]      = ToJsonArr(ModifiedAssets),
                ["warnings"]            = ToJsonArr(Warnings),
                ["errors"]              = ToJsonArr(Errors)
            });
        }

        private static JsonValue ToJsonArr(List<string> list)
        {
            var arr = new List<JsonValue>(list.Count);
            for (int i = 0; i < list.Count; i++) arr.Add(new JsonValue(list[i]));
            return new JsonValue(arr);
        }
    }

    public static class MicroVoxelWorldGenBinder
    {
        public static WorldGenBindReport ApplyWorldGenSection(
            Dictionary<string, JsonValue> worldGenObj,
            string packId,
            IReadOnlyDictionary<string, VoxelBlockType> justCompiledBlocks,
            IReadOnlyDictionary<string, MicroVoxelMultiBlockTemplate> justCompiledMultiBlocks = null,
            IReadOnlyDictionary<string, GameObject> justCompiledPrefabs = null,
            IReadOnlyDictionary<string, ItemData> justCompiledItems = null)
        {
            var report = new WorldGenBindReport();
            if (worldGenObj == null) return report;

            string managedTag      = $"pack:{packId}";
            var blockCatalog       = BuildBlockLookup(justCompiledBlocks);
            var multiBlockCatalog  = BuildMultiBlockLookup(justCompiledMultiBlocks);
            var prefabCatalog      = BuildPrefabLookup(justCompiledPrefabs);
            var itemCatalog        = BuildItemLookup(justCompiledItems);

            var wr = new JsonObjectReader(worldGenObj, "$.worldGen", report.Errors);
            var zonePropsArr       = wr.GetArray("backroomsZoneProps", required: false);
            var roomsArr           = wr.GetArray("backroomsFeatureRooms", required: false);
            var structsArr         = wr.GetArray("overworldStructures", required: false);
            var zoneEntitiesArr    = wr.GetArray("backroomsZoneEntities", required: false);
            var biomeEntitiesArr   = wr.GetArray("overworldBiomeEntities", required: false);
            wr.ValidateNoUnknownKeys();

            if (zonePropsArr != null)
            {
                for (int i = 0; i < zonePropsArr.Count; i++)
                    ApplyBackroomsZoneProps(zonePropsArr[i], $"$.worldGen.backroomsZoneProps[{i}]", managedTag, blockCatalog, multiBlockCatalog, report);
            }

            if (roomsArr != null)
            {
                for (int i = 0; i < roomsArr.Count; i++)
                    ApplyBackroomsFeatureRoom(roomsArr[i], $"$.worldGen.backroomsFeatureRooms[{i}]", managedTag, blockCatalog, multiBlockCatalog, report);
            }

            if (structsArr != null)
            {
                for (int i = 0; i < structsArr.Count; i++)
                    ApplyOverworldStructure(structsArr[i], $"$.worldGen.overworldStructures[{i}]", blockCatalog, multiBlockCatalog, report);
            }

            if (zoneEntitiesArr != null)
            {
                for (int i = 0; i < zoneEntitiesArr.Count; i++)
                    ApplyBackroomsZoneEntities(zoneEntitiesArr[i], $"$.worldGen.backroomsZoneEntities[{i}]", managedTag, prefabCatalog, itemCatalog, report);
            }

            if (biomeEntitiesArr != null)
            {
                for (int i = 0; i < biomeEntitiesArr.Count; i++)
                    ApplyOverworldBiomeEntities(biomeEntitiesArr[i], $"$.worldGen.overworldBiomeEntities[{i}]", managedTag, prefabCatalog, itemCatalog, report);
            }

            return report;
        }

        // ── 1. Backrooms Zone Prop Scatter Rules ─────────────────────────────

        private static void ApplyBackroomsZoneProps(
            JsonValue val, string path, string managedTag,
            Dictionary<string, VoxelBlockType> catalog,
            Dictionary<string, MicroVoxelMultiBlockTemplate> multiBlockCatalog,
            WorldGenBindReport report)
        {
            if (!val.IsObject) { report.Errors.Add($"{path}: Expected object."); return; }

            var r = new JsonObjectReader(val.ObjectValue, path, report.Errors);
            string zonePath = r.GetString("zoneAsset", required: true);
            var rulesArr    = r.GetArray("rules", required: true);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(zonePath) || rulesArr == null) return;

            var zone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(zonePath);
            if (zone == null)
            {
                report.Errors.Add($"{path}.zoneAsset: BackroomsZoneProfile not found at '{zonePath}'.");
                return;
            }

            zone.propRules ??= new List<BackroomsPropRule>();
            // Idempotent update: remove previous rules owned by this pack, preserve hand-authored rules
            zone.propRules.RemoveAll(x => x != null && string.Equals(x.managedTag, managedTag, StringComparison.OrdinalIgnoreCase));

            for (int i = 0; i < rulesArr.Count; i++)
            {
                string rPath = $"{path}.rules[{i}]";
                if (!rulesArr[i].IsObject) { report.Errors.Add($"{rPath}: Expected rule object."); continue; }

                var rr = new JsonObjectReader(rulesArr[i].ObjectValue, rPath, report.Errors);
                string blockSlug      = rr.GetString("block", null);
                string multiBlockSlug = rr.GetString("multiBlock", null);
                string targetSlug     = !string.IsNullOrEmpty(multiBlockSlug) ? multiBlockSlug : blockSlug;
                string ruleName       = rr.GetString("ruleName", targetSlug);
                string anchorStr      = rr.GetString("anchor", "AgainstWall");
                float prob            = rr.GetFloat("probability", 0.15f);
                int stride            = rr.GetInt("cellStride", 6);
                bool faceAway         = rr.GetBool("faceAwayFromWall", true);
                bool randRot          = rr.GetBool("randomRotationY", false);
                int fixedRot          = rr.GetInt("fixedRotationY", 0);
                bool openWalk         = rr.GetBool("requireOpenWalkway", true);
                rr.ValidateNoUnknownKeys();

                if (string.IsNullOrEmpty(targetSlug))
                {
                    report.Errors.Add($"{rPath}: Expected 'block' or 'multiBlock' slug/path.");
                    continue;
                }

                VoxelBlockType blockType = null;
                MicroVoxelMultiBlockTemplate multiBlock = null;
                if (!TryResolveBlockOrMultiBlock(targetSlug, catalog, multiBlockCatalog, out blockType, out multiBlock))
                {
                    report.Errors.Add($"{rPath}.block: Unknown VoxelBlockType or MicroVoxelMultiBlockTemplate slug/path '{targetSlug}'.");
                    continue;
                }

                if (!Enum.TryParse(anchorStr, ignoreCase: true, out BackroomsPropAnchor anchor))
                {
                    report.Errors.Add($"{rPath}.anchor: Invalid anchor '{anchorStr}' (expected AgainstWall, WallCorner, OpenFloor, or CeilingHang).");
                    continue;
                }

                string fallbackName = multiBlock != null ? multiBlock.assemblyName : blockType.blockName;
                zone.propRules.Add(new BackroomsPropRule
                {
                    ruleName           = string.IsNullOrWhiteSpace(ruleName) ? fallbackName : ruleName,
                    propBlock          = multiBlock != null ? null : blockType,
                    multiBlock         = multiBlock,
                    anchor             = anchor,
                    probability        = Mathf.Clamp01(prob),
                    cellStride         = Mathf.Clamp(stride, 2, 24),
                    faceAwayFromWall   = faceAway,
                    randomRotationY    = randRot,
                    fixedRotationY     = (byte)(fixedRot & 3),
                    requireOpenWalkway = openWalk,
                    managedTag         = managedTag
                });
            }

            EditorUtility.SetDirty(zone);
            report.ZonesUpdated++;
            AddUnique(report.ModifiedAssets, zonePath);
        }

        // ── 2. Backrooms Feature Rooms (Landmarks) ───────────────────────────

        private static void ApplyBackroomsFeatureRoom(
            JsonValue val, string path, string managedTag,
            Dictionary<string, VoxelBlockType> catalog,
            Dictionary<string, MicroVoxelMultiBlockTemplate> multiBlockCatalog,
            WorldGenBindReport report)
        {
            if (!val.IsObject) { report.Errors.Add($"{path}: Expected object."); return; }

            var r = new JsonObjectReader(val.ObjectValue, path, report.Errors);
            string roomPath      = r.GetString("roomAsset", required: true);
            bool createIfMissing = r.GetBool("createIfMissing", false);
            bool replaceAll      = r.GetBool("replaceAllBrushes", false);
            string genPath       = r.GetString("registerInGenerator", null);

            string roomName      = r.GetString("roomName", null);
            string themeStr      = r.GetString("requiredTheme", null);
            bool hasWidth        = r.HasKey("width");        int width        = r.GetInt("width", 16);
            bool hasLength       = r.HasKey("length");       int length       = r.GetInt("length", 16);
            bool hasWeight       = r.HasKey("rarityWeight"); float weight     = r.GetFloat("rarityWeight", 1.0f);
            bool hasCarve        = r.HasKey("carveAccessCorridors"); bool carveCorr = r.GetBool("carveAccessCorridors", true);
            bool hasCorrLen      = r.HasKey("accessCorridorLength"); int corrLen    = r.GetInt("accessCorridorLength", 20);
            bool hasCorrW        = r.HasKey("accessCorridorWidth");  int corrW      = r.GetInt("accessCorridorWidth", 3);
            bool hasExtraH       = r.HasKey("extraCeilingHeight");   int extraH     = r.GetInt("extraCeilingHeight", 0);

            var brushesArr       = r.GetArray("brushes", required: true);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(roomPath) || brushesArr == null) return;

            var room = AssetDatabase.LoadAssetAtPath<BackroomsFeatureRoom>(roomPath);
            bool newlyCreated = false;
            if (room == null)
            {
                if (!createIfMissing)
                {
                    report.Errors.Add($"{path}.roomAsset: BackroomsFeatureRoom not found at '{roomPath}' (set createIfMissing: true to create it).");
                    return;
                }

                string dir = Path.GetDirectoryName(roomPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                room = ScriptableObject.CreateInstance<BackroomsFeatureRoom>();
                AssetDatabase.CreateAsset(room, roomPath);
                newlyCreated = true;
            }

            if (!string.IsNullOrWhiteSpace(roomName)) room.roomName = roomName.Trim();
            if (!string.IsNullOrEmpty(themeStr))
            {
                if (Enum.TryParse(themeStr, ignoreCase: true, out BackroomsZoneTheme theme))
                    room.requiredTheme = theme;
                else
                    report.Errors.Add($"{path}.requiredTheme: Invalid theme '{themeStr}' (expected Standard or Poolrooms).");
            }
            if (hasWidth)   room.width                = Mathf.Clamp(width, 6, 48);
            if (hasLength)  room.length               = Mathf.Clamp(length, 6, 48);
            if (hasWeight)  room.rarityWeight         = Mathf.Clamp(weight, 0.1f, 5.0f);
            if (hasCarve)   room.carveAccessCorridors = carveCorr;
            if (hasCorrLen) room.accessCorridorLength = Mathf.Clamp(corrLen, 0, 24);
            if (hasCorrW)   room.accessCorridorWidth  = Mathf.Clamp(corrW, 2, 4);
            if (hasExtraH)  room.extraCeilingHeight   = Mathf.Clamp(extraH, 0, 6);

            var kept = new List<LandmarkBrush>();
            if (!newlyCreated && !replaceAll && room.brushes != null)
            {
                for (int i = 0; i < room.brushes.Length; i++)
                {
                    var existingBrush = room.brushes[i];
                    if (existingBrush != null && !string.Equals(existingBrush.managedTag, managedTag, StringComparison.OrdinalIgnoreCase))
                        kept.Add(existingBrush);
                }
            }

            for (int i = 0; i < brushesArr.Count; i++)
            {
                string bPath = $"{path}.brushes[{i}]";
                if (!brushesArr[i].IsObject) { report.Errors.Add($"{bPath}: Expected brush object."); continue; }

                var br = new JsonObjectReader(brushesArr[i].ObjectValue, bPath, report.Errors);
                string label    = br.GetString("label", $"Brush_{i}");
                string layerStr = br.GetString("layer", "FreeVolume");
                Vector3Int off  = ReadVec3IntOrDefault(br, "offset", bPath, Vector3Int.zero, report.Errors);
                Vector3Int sz   = ReadVec3IntOrDefault(br, "size",   bPath, Vector3Int.one,  report.Errors);
                Vector2Int rep  = ReadVec2IntOrDefault(br, "repeat", bPath, Vector2Int.one,  report.Errors);
                Vector2Int spc  = ReadVec2IntOrDefault(br, "spacing",bPath, new Vector2Int(4, 4), report.Errors);
                string blkSlug   = br.GetString("block", null);
                string mbSlug    = br.GetString("multiBlock", null);
                string slug      = !string.IsNullOrEmpty(mbSlug) ? mbSlug : blkSlug;
                int rotY         = br.GetInt("rotationY", 0);
                bool isProp      = br.GetBool("isDecorativeProp", false);
                br.ValidateNoUnknownKeys();

                if (!Enum.TryParse(layerStr, ignoreCase: true, out LandmarkLayer layer))
                {
                    report.Errors.Add($"{bPath}.layer: Invalid LandmarkLayer '{layerStr}'.");
                    continue;
                }

                VoxelBlockType blk = null;
                MicroVoxelMultiBlockTemplate mb = null;
                if (!string.IsNullOrEmpty(slug) && !string.Equals(slug, "air", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryResolveBlockOrMultiBlock(slug, catalog, multiBlockCatalog, out blk, out mb))
                    {
                        report.Errors.Add($"{bPath}.block: Unknown VoxelBlockType or MicroVoxelMultiBlockTemplate slug/path '{slug}'.");
                        continue;
                    }
                }

                kept.Add(new LandmarkBrush
                {
                    label            = label,
                    layer            = layer,
                    offset           = off,
                    size             = new Vector3Int(Mathf.Max(1, sz.x), Mathf.Max(1, sz.y), Mathf.Max(1, sz.z)),
                    repeat           = new Vector2Int(Mathf.Max(1, rep.x), Mathf.Max(1, rep.y)),
                    spacing          = spc,
                    block            = mb != null ? null : blk,
                    multiBlock       = mb,
                    rotationY        = (byte)(rotY & 3),
                    isDecorativeProp = isProp,
                    managedTag       = managedTag
                });
            }

            room.brushes = kept.ToArray();
            room.Bake();
            EditorUtility.SetDirty(room);
            report.RoomsUpdated++;
            AddUnique(report.ModifiedAssets, roomPath);

            // Optional registration in BackroomsGenerator.specialRooms
            if (!string.IsNullOrEmpty(genPath))
            {
                var gen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(genPath);
                if (gen == null)
                {
                    report.Errors.Add($"{path}.registerInGenerator: BackroomsGenerator not found at '{genPath}'.");
                }
                else
                {
                    var so = new SerializedObject(gen);
                    var prop = so.FindProperty("specialRooms");
                    if (prop != null && prop.isArray)
                    {
                        bool exists = false;
                        for (int k = 0; k < prop.arraySize; k++)
                        {
                            if (prop.GetArrayElementAtIndex(k).objectReferenceValue == room) { exists = true; break; }
                        }
                        if (!exists)
                        {
                            int idx = prop.arraySize;
                            prop.InsertArrayElementAtIndex(idx);
                            prop.GetArrayElementAtIndex(idx).objectReferenceValue = room;
                            so.ApplyModifiedPropertiesWithoutUndo();
                            EditorUtility.SetDirty(gen);
                            AddUnique(report.ModifiedAssets, genPath);
                        }
                    }
                }
            }
        }

        // ── 3. Overworld VoxelStructureTemplate + WorldFeature + Biome Wiring ─

        private static void ApplyOverworldStructure(
            JsonValue val, string path,
            Dictionary<string, VoxelBlockType> catalog,
            Dictionary<string, MicroVoxelMultiBlockTemplate> multiBlockCatalog,
            WorldGenBindReport report)
        {
            if (!val.IsObject) { report.Errors.Add($"{path}: Expected object."); return; }

            var r = new JsonObjectReader(val.ObjectValue, path, report.Errors);
            string templatePath = r.GetString("templateAsset", required: true);
            string repModeStr   = r.GetString("replaceMode", "ReplaceAirOnly");
            Vector3Int anchor   = ReadVec3IntOrDefault(r, "anchor", path, Vector3Int.zero, report.Errors);
            var blocksArr       = r.GetArray("blocks", required: true);
            var featureObj      = r.GetObject("worldFeature", required: false);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(templatePath) || blocksArr == null) return;

            if (!Enum.TryParse(repModeStr, ignoreCase: true, out ReplaceMode replaceMode))
            {
                report.Errors.Add($"{path}.replaceMode: Invalid ReplaceMode '{repModeStr}'.");
                return;
            }

            var blockList = new List<StructureBlock>(blocksArr.Count);
            Vector3Int minB = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            Vector3Int maxB = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);

            for (int i = 0; i < blocksArr.Count; i++)
            {
                string bPath = $"{path}.blocks[{i}]";
                if (!blocksArr[i].IsObject) { report.Errors.Add($"{bPath}: Expected block object."); continue; }

                var br = new JsonObjectReader(blocksArr[i].ObjectValue, bPath, report.Errors);
                Vector3Int off = ReadVec3IntOrDefault(br, "offset", bPath, Vector3Int.zero, report.Errors);
                string blkSlug = br.GetString("block", null);
                string mbSlug  = br.GetString("multiBlock", null);
                string slug    = !string.IsNullOrEmpty(mbSlug) ? mbSlug : blkSlug;
                int rotY       = br.GetInt("rotationY", 0);
                br.ValidateNoUnknownKeys();

                if (string.IsNullOrEmpty(slug))
                {
                    report.Errors.Add($"{bPath}: Expected 'block' or 'multiBlock' slug/path.");
                    continue;
                }

                if (!TryResolveBlockOrMultiBlock(slug, catalog, multiBlockCatalog, out VoxelBlockType bt, out MicroVoxelMultiBlockTemplate mb))
                {
                    report.Errors.Add($"{bPath}.block: Unknown VoxelBlockType or MicroVoxelMultiBlockTemplate slug/path '{slug}'.");
                    continue;
                }

                byte r4 = (byte)(rotY & 3);
                if (mb != null && mb.cells != null && mb.cells.Count > 0)
                {
                    byte mbRot = mb.supports4WayRotation ? r4 : (byte)0;
                    for (int ci = 0; ci < mb.cells.Count; ci++)
                    {
                        var ce = mb.cells[ci];
                        byte cid = ce.blockType != null ? ce.blockType.blockId : ce.blockId;
                        if (cid == 0) continue;
                        Vector3Int cellPos = off + MicroVoxelMultiBlockTemplate.RotateCellOffsetY(ce.localOffset, mbRot);
                        blockList.Add(new StructureBlock(cellPos, cid, mbRot));
                        minB = Vector3Int.Min(minB, cellPos);
                        maxB = Vector3Int.Max(maxB, cellPos);
                    }
                }
                else if (bt != null)
                {
                    blockList.Add(new StructureBlock(off, bt.blockId, r4));
                    minB = Vector3Int.Min(minB, off);
                    maxB = Vector3Int.Max(maxB, off);
                }
            }

            string tplDir = Path.GetDirectoryName(templatePath);
            if (!string.IsNullOrEmpty(tplDir) && !Directory.Exists(tplDir)) Directory.CreateDirectory(tplDir);

            var template = AssetDatabase.LoadAssetAtPath<VoxelStructureTemplate>(templatePath);
            if (template == null)
            {
                template = ScriptableObject.CreateInstance<VoxelStructureTemplate>();
                AssetDatabase.CreateAsset(template, templatePath);
            }

            template.blocks      = blockList.ToArray();
            template.bounds      = blockList.Count > 0 ? (maxB - minB + Vector3Int.one) : Vector3Int.one;
            template.anchor      = anchor;
            template.replaceMode = replaceMode;
            EditorUtility.SetDirty(template);
            report.StructuresUpdated++;
            AddUnique(report.ModifiedAssets, templatePath);

            if (featureObj != null)
                ApplyOverworldFeature(featureObj, $"{path}.worldFeature", template, catalog, report);
        }

        private static void ApplyOverworldFeature(
            Dictionary<string, JsonValue> obj, string path,
            VoxelStructureTemplate template,
            Dictionary<string, VoxelBlockType> catalog,
            WorldGenBindReport report)
        {
            var r = new JsonObjectReader(obj, path, report.Errors);
            string featPath   = r.GetString("featureAsset", required: true);
            float density     = r.GetFloat("density", 0.15f);
            int minSpacing    = r.GetInt("minSpacing", 6);
            float maxSlope    = r.GetFloat("maxSlope", 0.5f);
            int minAlt        = r.GetInt("minAltitude", -32);
            int maxAlt        = r.GetInt("maxAltitude", 200);
            bool avoidWater   = r.GetBool("avoidWater", true);
            int airClear      = r.GetInt("requiredAirClearance", 2);
            var biomesArr     = r.GetArray("allowedBiomes", required: false);
            var groundArr     = r.GetArray("allowedGroundBlocks", required: false);
            var attachBiomes  = r.GetArray("attachToBiomes", required: false);
            string globalGen  = r.GetString("attachToOverworldGenerator", null);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(featPath)) return;

            string fDir = Path.GetDirectoryName(featPath);
            if (!string.IsNullOrEmpty(fDir) && !Directory.Exists(fDir)) Directory.CreateDirectory(fDir);

            var feat = AssetDatabase.LoadAssetAtPath<WorldFeature>(featPath);
            if (feat == null)
            {
                feat = ScriptableObject.CreateInstance<WorldFeature>();
                AssetDatabase.CreateAsset(feat, featPath);
            }

            feat.bakedTemplate        = template;
            feat.density              = Mathf.Clamp(density, 0f, 16f);
            feat.minSpacing           = Mathf.Clamp(minSpacing, 0, 32);
            feat.maxSlope             = Mathf.Clamp(maxSlope, 0f, 2f);
            feat.minAltitude          = Mathf.Clamp(minAlt, -64, 256);
            feat.maxAltitude          = Mathf.Clamp(maxAlt, -64, 256);
            feat.avoidWater           = avoidWater;
            feat.requiredAirClearance = Mathf.Clamp(airClear, 0, 16);

            if (biomesArr != null)
            {
                var list = new List<BiomeDefinition>();
                for (int i = 0; i < biomesArr.Count; i++)
                {
                    if (!biomesArr[i].IsString) continue;
                    var bd = AssetDatabase.LoadAssetAtPath<BiomeDefinition>(biomesArr[i].StringValue);
                    if (bd != null) list.Add(bd);
                    else report.Errors.Add($"{path}.allowedBiomes[{i}]: BiomeDefinition not found at '{biomesArr[i].StringValue}'.");
                }
                feat.allowedBiomes = list.ToArray();
            }

            if (groundArr != null)
            {
                var list = new List<VoxelBlockType>();
                for (int i = 0; i < groundArr.Count; i++)
                {
                    if (!groundArr[i].IsString) continue;
                    if (TryResolveBlock(groundArr[i].StringValue, catalog, out var bt) && bt != null)
                        list.Add(bt);
                    else
                        report.Errors.Add($"{path}.allowedGroundBlocks[{i}]: Unknown block '{groundArr[i].StringValue}'.");
                }
                feat.allowedGroundBlocks = list.ToArray();
            }

            EditorUtility.SetDirty(feat);
            AddUnique(report.ModifiedAssets, featPath);

            if (attachBiomes != null)
            {
                for (int i = 0; i < attachBiomes.Count; i++)
                {
                    if (!attachBiomes[i].IsString) continue;
                    string bPath = attachBiomes[i].StringValue;
                    var biome = AssetDatabase.LoadAssetAtPath<BiomeDefinition>(bPath);
                    if (biome == null)
                    {
                        report.Errors.Add($"{path}.attachToBiomes[{i}]: BiomeDefinition not found at '{bPath}'.");
                        continue;
                    }
                    biome.features ??= new List<WorldFeatureEntry>();
                    bool found = false;
                    for (int k = 0; k < biome.features.Count; k++)
                    {
                        if (biome.features[k] != null && biome.features[k].feature == feat) { found = true; break; }
                    }
                    if (!found)
                    {
                        biome.features.Add(new WorldFeatureEntry { feature = feat, weight = 1f });
                        EditorUtility.SetDirty(biome);
                        AddUnique(report.ModifiedAssets, bPath);
                    }
                }
            }

            if (!string.IsNullOrEmpty(globalGen))
            {
                var ow = AssetDatabase.LoadAssetAtPath<OverworldGenerator>(globalGen);
                if (ow == null)
                {
                    report.Errors.Add($"{path}.attachToOverworldGenerator: OverworldGenerator not found at '{globalGen}'.");
                }
                else
                {
                    var so = new SerializedObject(ow);
                    var prop = so.FindProperty("globalFeatures");
                    if (prop != null && prop.isArray)
                    {
                        bool exists = false;
                        for (int k = 0; k < prop.arraySize; k++)
                        {
                            if (prop.GetArrayElementAtIndex(k).objectReferenceValue == feat) { exists = true; break; }
                        }
                        if (!exists)
                        {
                            int idx = prop.arraySize;
                            prop.InsertArrayElementAtIndex(idx);
                            prop.GetArrayElementAtIndex(idx).objectReferenceValue = feat;
                            so.ApplyModifiedPropertiesWithoutUndo();
                            EditorUtility.SetDirty(ow);
                            AddUnique(report.ModifiedAssets, globalGen);
                        }
                    }
                }
            }
        }

        // ── 4. Procedural MultiPartEntity Spawning (Backrooms Zones & Overworld Biomes) ─

        private static void ApplyBackroomsZoneEntities(
            JsonValue val, string path, string managedTag,
            Dictionary<string, GameObject> prefabCatalog,
            Dictionary<string, ItemData> itemCatalog,
            WorldGenBindReport report)
        {
            if (!val.IsObject) { report.Errors.Add($"{path}: Expected object."); return; }

            var r = new JsonObjectReader(val.ObjectValue, path, report.Errors);
            string zonePath = r.GetString("zoneAsset", required: true);
            var rulesArr    = r.GetArray("rules", required: true);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(zonePath) || rulesArr == null) return;

            var zone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(zonePath);
            if (zone == null)
            {
                report.Errors.Add($"{path}.zoneAsset: BackroomsZoneProfile not found at '{zonePath}'.");
                return;
            }

            zone.entityRules ??= new List<ProceduralEntitySpawnRule>();
            zone.entityRules.RemoveAll(x => x != null && string.Equals(x.managedTag, managedTag, StringComparison.OrdinalIgnoreCase));

            for (int i = 0; i < rulesArr.Count; i++)
            {
                if (TryParseEntityRule(rulesArr[i], $"{path}.rules[{i}]", managedTag, "AgainstWall", prefabCatalog, itemCatalog, report, out var rule))
                    zone.entityRules.Add(rule);
            }

            EditorUtility.SetDirty(zone);
            report.EntityZonesUpdated++;
            AddUnique(report.ModifiedAssets, zonePath);
        }

        private static void ApplyOverworldBiomeEntities(
            JsonValue val, string path, string managedTag,
            Dictionary<string, GameObject> prefabCatalog,
            Dictionary<string, ItemData> itemCatalog,
            WorldGenBindReport report)
        {
            if (!val.IsObject) { report.Errors.Add($"{path}: Expected object."); return; }

            var r = new JsonObjectReader(val.ObjectValue, path, report.Errors);
            string biomePath = r.GetString("biomeAsset", required: true);
            var rulesArr     = r.GetArray("rules", required: true);
            r.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(biomePath) || rulesArr == null) return;

            var biome = AssetDatabase.LoadAssetAtPath<BiomeDefinition>(biomePath);
            if (biome == null)
            {
                report.Errors.Add($"{path}.biomeAsset: BiomeDefinition not found at '{biomePath}'.");
                return;
            }

            biome.entityRules ??= new List<ProceduralEntitySpawnRule>();
            biome.entityRules.RemoveAll(x => x != null && string.Equals(x.managedTag, managedTag, StringComparison.OrdinalIgnoreCase));

            for (int i = 0; i < rulesArr.Count; i++)
            {
                if (TryParseEntityRule(rulesArr[i], $"{path}.rules[{i}]", managedTag, "Surface", prefabCatalog, itemCatalog, report, out var rule))
                    biome.entityRules.Add(rule);
            }

            EditorUtility.SetDirty(biome);
            report.EntityBiomesUpdated++;
            AddUnique(report.ModifiedAssets, biomePath);
        }

        private static bool TryParseEntityRule(
            JsonValue val, string rPath, string managedTag, string defaultAnchor,
            Dictionary<string, GameObject> prefabCatalog,
            Dictionary<string, ItemData> itemCatalog,
            WorldGenBindReport report,
            out ProceduralEntitySpawnRule rule)
        {
            rule = null;
            if (!val.IsObject) { report.Errors.Add($"{rPath}: Expected entity rule object."); return false; }

            var rr = new JsonObjectReader(val.ObjectValue, rPath, report.Errors);
            string entitySlug = rr.GetString("entity", null);
            string prefabSlug = rr.GetString("prefab", null);
            string targetSlug = !string.IsNullOrEmpty(entitySlug) ? entitySlug : prefabSlug;
            string itemSlug   = rr.GetString("itemData", null);
            string ruleName   = rr.GetString("ruleName", targetSlug);
            string anchorStr  = rr.GetString("anchor", defaultAnchor);
            float prob        = rr.GetFloat("probability", 0.08f);
            int stride        = rr.GetInt("cellStride", 10);
            bool faceAway     = rr.GetBool("faceAwayFromWall", true);
            bool randRot      = rr.GetBool("randomRotationY", false);
            int fixedRot      = rr.GetInt("fixedRotationY", 0);
            bool openWalk     = rr.GetBool("requireOpenWalkway", true);
            rr.ValidateNoUnknownKeys();

            if (string.IsNullOrEmpty(targetSlug))
            {
                report.Errors.Add($"{rPath}: Expected 'entity' (or 'prefab') slug/path.");
                return false;
            }

            if (!TryResolvePrefab(targetSlug, prefabCatalog, out GameObject prefab) || prefab == null)
            {
                report.Errors.Add($"{rPath}.entity: Unknown entity prefab slug/path '{targetSlug}'.");
                return false;
            }

            if (!Enum.TryParse(anchorStr, ignoreCase: true, out ProceduralEntityAnchor anchor))
            {
                report.Errors.Add($"{rPath}.anchor: Invalid anchor '{anchorStr}' (expected AgainstWall, WallCorner, OpenFloor, CeilingHang, or Surface).");
                return false;
            }

            ItemData itemData = null;
            if (!string.IsNullOrEmpty(itemSlug))
                TryResolveItem(itemSlug, itemCatalog, out itemData);
            else
                TryResolveItem(targetSlug, itemCatalog, out itemData);

            rule = new ProceduralEntitySpawnRule
            {
                ruleName           = string.IsNullOrWhiteSpace(ruleName) ? prefab.name : ruleName,
                entityPrefab       = prefab,
                itemData           = itemData,
                anchor             = anchor,
                probability        = Mathf.Clamp01(prob),
                cellStride         = Mathf.Clamp(stride, 3, 32),
                faceAwayFromWall   = faceAway,
                randomRotationY    = randRot,
                fixedRotationY     = (byte)(fixedRot & 3),
                requireOpenWalkway = openWalk,
                managedTag         = managedTag
            };
            return true;
        }

        // ── Block, Multi-Block, Entity & Item Slug Lookups ───────────────────

        private static Dictionary<string, MicroVoxelMultiBlockTemplate> BuildMultiBlockLookup(
            IReadOnlyDictionary<string, MicroVoxelMultiBlockTemplate> justCompiled)
        {
            var map = new Dictionary<string, MicroVoxelMultiBlockTemplate>(StringComparer.OrdinalIgnoreCase);

            string[] guids = AssetDatabase.FindAssets("t:MicroVoxelMultiBlockTemplate");
            for (int i = 0; i < guids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                var mb = AssetDatabase.LoadAssetAtPath<MicroVoxelMultiBlockTemplate>(assetPath);
                if (mb == null) continue;

                string fileStem = Path.GetFileNameWithoutExtension(assetPath);
                if (!string.IsNullOrEmpty(fileStem))
                {
                    map[fileStem] = mb;
                    if (fileStem.EndsWith("_MultiBlock", StringComparison.OrdinalIgnoreCase))
                        map[fileStem.Substring(0, fileStem.Length - "_MultiBlock".Length)] = mb;
                }
                if (!string.IsNullOrWhiteSpace(mb.assemblyName))
                {
                    map[mb.assemblyName.Trim()] = mb;
                    map[MicroVoxelEntityExporter.SanitizeAssetName(mb.assemblyName)] = mb;
                }
                map[assetPath] = mb;
            }

            if (justCompiled != null)
            {
                foreach (var kvp in justCompiled)
                {
                    if (kvp.Value == null) continue;
                    map[kvp.Key] = kvp.Value;
                    if (!string.IsNullOrWhiteSpace(kvp.Value.assemblyName))
                        map[kvp.Value.assemblyName.Trim()] = kvp.Value;
                }
            }

            return map;
        }

        private static Dictionary<string, GameObject> BuildPrefabLookup(
            IReadOnlyDictionary<string, GameObject> justCompiled)
        {
            var map = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" });
            for (int i = 0; i < guids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                if (go == null) continue;

                string fileStem = Path.GetFileNameWithoutExtension(assetPath);
                if (!string.IsNullOrEmpty(fileStem)) map[fileStem] = go;
                map[MicroVoxelEntityExporter.SanitizeAssetName(go.name)] = go;
                map[assetPath] = go;
            }

            if (justCompiled != null)
            {
                foreach (var kvp in justCompiled)
                {
                    if (kvp.Value == null) continue;
                    map[kvp.Key] = kvp.Value;
                    map[kvp.Value.name] = kvp.Value;
                }
            }

            return map;
        }

        private static Dictionary<string, ItemData> BuildItemLookup(
            IReadOnlyDictionary<string, ItemData> justCompiled)
        {
            var map = new Dictionary<string, ItemData>(StringComparer.OrdinalIgnoreCase);

            string[] guids = AssetDatabase.FindAssets("t:ItemData");
            for (int i = 0; i < guids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                var item = AssetDatabase.LoadAssetAtPath<ItemData>(assetPath);
                if (item == null) continue;

                string fileStem = Path.GetFileNameWithoutExtension(assetPath);
                if (!string.IsNullOrEmpty(fileStem)) map[fileStem] = item;
                if (!string.IsNullOrWhiteSpace(item.itemName))
                {
                    map[item.itemName.Trim()] = item;
                    map[MicroVoxelEntityExporter.SanitizeAssetName(item.itemName)] = item;
                }
                map[assetPath] = item;
            }

            if (justCompiled != null)
            {
                foreach (var kvp in justCompiled)
                {
                    if (kvp.Value == null) continue;
                    map[kvp.Key] = kvp.Value;
                }
            }

            return map;
        }

        private static bool TryResolveBlockOrMultiBlock(
            string slugOrPath,
            Dictionary<string, VoxelBlockType> blockCatalog,
            Dictionary<string, MicroVoxelMultiBlockTemplate> multiBlockCatalog,
            out VoxelBlockType block,
            out MicroVoxelMultiBlockTemplate multiBlock)
        {
            block = null;
            multiBlock = null;
            if (string.IsNullOrWhiteSpace(slugOrPath)) return false;
            string key = slugOrPath.Trim();

            if (multiBlockCatalog != null && multiBlockCatalog.TryGetValue(key, out multiBlock) && multiBlock != null)
                return true;

            if (key.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                multiBlock = AssetDatabase.LoadAssetAtPath<MicroVoxelMultiBlockTemplate>(key);
                if (multiBlock != null) return true;
            }

            if (TryResolveBlock(key, blockCatalog, out block) && block != null)
            {
                if (block.multiBlockTemplate != null && block.multiBlockTemplate.cells != null && block.multiBlockTemplate.cells.Count > 1)
                {
                    multiBlock = block.multiBlockTemplate;
                    block = null;
                }
                return true;
            }

            return false;
        }

        private static bool TryResolvePrefab(string slugOrPath, Dictionary<string, GameObject> catalog, out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrWhiteSpace(slugOrPath)) return false;
            string key = slugOrPath.Trim();
            if (catalog.TryGetValue(key, out prefab) && prefab != null) return true;
            if (key.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(key);
                return prefab != null;
            }
            return false;
        }

        private static bool TryResolveItem(string slugOrPath, Dictionary<string, ItemData> catalog, out ItemData item)
        {
            item = null;
            if (string.IsNullOrWhiteSpace(slugOrPath)) return false;
            string key = slugOrPath.Trim();
            if (catalog.TryGetValue(key, out item) && item != null) return true;
            if (key.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                item = AssetDatabase.LoadAssetAtPath<ItemData>(key);
                return item != null;
            }
            return false;
        }

        // ── Block Slug Lookup & Vector Helpers ───────────────────────────────

        private static Dictionary<string, VoxelBlockType> BuildBlockLookup(IReadOnlyDictionary<string, VoxelBlockType> justCompiled)
        {
            var map = new Dictionary<string, VoxelBlockType>(StringComparer.OrdinalIgnoreCase);

            // Scan all existing VoxelBlockType assets in project
            string[] guids = AssetDatabase.FindAssets("t:VoxelBlockType");
            for (int i = 0; i < guids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                var bt = AssetDatabase.LoadAssetAtPath<VoxelBlockType>(assetPath);
                if (bt == null) continue;

                string fileStem = Path.GetFileNameWithoutExtension(assetPath);
                if (!string.IsNullOrEmpty(fileStem)) map[fileStem] = bt;
                if (!string.IsNullOrWhiteSpace(bt.blockName))
                {
                    map[bt.blockName.Trim()] = bt;
                    map[MicroVoxelEntityExporter.SanitizeAssetName(bt.blockName)] = bt;
                }
                map[assetPath] = bt;
            }

            // Override/overlay with freshly compiled blocks from current batch
            if (justCompiled != null)
            {
                foreach (var kvp in justCompiled)
                {
                    if (kvp.Value == null) continue;
                    map[kvp.Key] = kvp.Value;
                    if (!string.IsNullOrWhiteSpace(kvp.Value.blockName))
                        map[kvp.Value.blockName.Trim()] = kvp.Value;
                }
            }

            return map;
        }

        private static bool TryResolveBlock(string slugOrPath, Dictionary<string, VoxelBlockType> catalog, out VoxelBlockType block)
        {
            block = null;
            if (string.IsNullOrWhiteSpace(slugOrPath)) return false;
            string key = slugOrPath.Trim();

            if (catalog.TryGetValue(key, out block) && block != null)
                return true;

            if (key.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                block = AssetDatabase.LoadAssetAtPath<VoxelBlockType>(key);
                return block != null;
            }

            return false;
        }

        private static Vector3Int ReadVec3IntOrDefault(
            JsonObjectReader r, string key, string path, Vector3Int def, List<string> errors)
        {
            if (!r.HasKey(key)) return def;
            var arr = r.GetArray(key, required: false);
            if (arr == null || arr.Count != 3 || !arr[0].IsNumber || !arr[1].IsNumber || !arr[2].IsNumber)
            {
                errors.Add($"{path}.{key}: Expected [x, y, z] integer array.");
                return def;
            }
            return new Vector3Int(
                (int)Math.Round(arr[0].NumberValue),
                (int)Math.Round(arr[1].NumberValue),
                (int)Math.Round(arr[2].NumberValue));
        }

        private static Vector2Int ReadVec2IntOrDefault(
            JsonObjectReader r, string key, string path, Vector2Int def, List<string> errors)
        {
            if (!r.HasKey(key)) return def;
            var arr = r.GetArray(key, required: false);
            if (arr == null || arr.Count != 2 || !arr[0].IsNumber || !arr[1].IsNumber)
            {
                errors.Add($"{path}.{key}: Expected [x, y] integer array.");
                return def;
            }
            return new Vector2Int(
                (int)Math.Round(arr[0].NumberValue),
                (int)Math.Round(arr[1].NumberValue));
        }

        private static void AddUnique(List<string> list, string item)
        {
            if (!list.Contains(item)) list.Add(item);
        }
    }
}
