using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MicroVoxelAuthoring;
using UnityEditor;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelAuthoringVerifier — End-to-end automated verification suite for
//  Phase 1 + Phase 2 headless Micro-Voxel authoring, CPU thumbnail/QA sheets,
//  human-edit round-trip guard, 4-way world-gen rotations, BackroomsPropRule
//  scatter determinism, and WorldSettings microVoxelShader serialization.
//
//  Menu: GridBasedSandbox > Micro-Voxel > Run Authoring Verification Suite
//  CLI:  -executeMethod MicroVoxelAuthoringVerifier.RunHeadless
// ─────────────────────────────────────────────────────────────────────────────

public static class MicroVoxelAuthoringVerifier
{
    private const string TempRecipeDir  = "Temp/mv_verify_recipes";
    private const string QaPreviewDir   = "Logs/MicroVoxel/previews";
    private const string VerifyRepPath  = "Logs/MicroVoxel/mv_verify_report.json";
    private const string VerifyPackRep  = "Logs/MicroVoxel/mv_verify_pack_report.json";

    [MenuItem("GridBasedSandbox/Micro-Voxel/Run Authoring Verification Suite", false, 60)]
    public static void RunFromMenu()
    {
        bool passed = RunAllTests(out string report);
        if (passed) Debug.Log(report);
        else Debug.LogError(report);
    }

    public static void RunHeadless()
    {
        bool passed = RunAllTests(out string report);
        Debug.Log(report);
        EditorApplication.Exit(passed ? 0 : 1);
    }

    public static bool RunAllTests(out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== MICRO-VOXEL HEADLESS AUTHORING (PHASE 1 + 2 + 3) VERIFICATION SUITE ===");

        bool ok = true;
        var createdAssetPaths = new List<string>();
        var createdBlockTypes = new List<VoxelBlockType>();
        var createdItemDatas  = new List<ItemData>();

        try
        {
            ok &= TestWorldSettingsShaders(sb);
            ok &= TestStrictJsonAndValidation(sb);
            ok &= TestGeometricPrimitives(sb);
            ok &= TestEndToEndRecipesAndRoundTrip(sb, createdAssetPaths, createdBlockTypes, createdItemDatas);
            ok &= TestWorldGenRotationAndPropScatter(sb, createdAssetPaths, createdBlockTypes, createdItemDatas);
            ok &= TestBackroomsPhase3Parity(sb);
            ok &= TestPhase3MultiCellAutoSlicerAndWorldGen(sb, createdAssetPaths, createdBlockTypes, createdItemDatas);
            ok &= TestPhase3SelectiveEmissionAndEntityLight(sb, createdAssetPaths, createdBlockTypes, createdItemDatas);
            ok &= TestPhase3ChunkEntitySpawner(sb, createdAssetPaths, createdBlockTypes, createdItemDatas);
        }
        catch (Exception ex)
        {
            ok = false;
            sb.AppendLine($"FAIL: Unhandled exception: {ex}");
        }
        finally
        {
            CleanupTestArtifacts(createdAssetPaths, createdBlockTypes, createdItemDatas);
        }

        sb.AppendLine();
        sb.AppendLine(ok ? "OVERALL RESULT: ALL MICRO-VOXEL AUTHORING CHECKS PASSED" : "OVERALL RESULT: FAILED");
        report = sb.ToString();
        return ok;
    }

    // ── 1. WorldSettings microVoxelShader Serialization ──────────────────────

    private static bool TestWorldSettingsShaders(StringBuilder sb)
    {
        var ow = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset");
        var br = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");

        bool pass = ow != null && br != null &&
                    ow.microVoxelShader != null && br.microVoxelShader != null &&
                    ow.microVoxelShader.name == "Universal Render Pipeline/Voxel/MicroVoxel" &&
                    br.microVoxelShader.name == "Universal Render Pipeline/Voxel/MicroVoxel";

        sb.AppendLine(pass
            ? "[PASS] 1. WorldSettings & BackroomsWorldSettings serialize microVoxelShader."
            : $"[FAIL] 1. microVoxelShader missing: ow={ow?.microVoxelShader?.name}, br={br?.microVoxelShader?.name}");
        return pass;
    }

    // ── 2. Strict MiniJson + Unknown-Key / Bounds Validation ─────────────────

    private static bool TestStrictJsonAndValidation(StringBuilder sb)
    {
        bool dupRejected = !MiniJson.TryParse("{\"a\":1,\"a\":2}", out _, out string dupErr) &&
                           dupErr.Contains("Duplicate");

        if (!Directory.Exists(TempRecipeDir)) Directory.CreateDirectory(TempRecipeDir);
        string badRecipePath = $"{TempRecipeDir}/MVTest_Bad.mvrecipe.json";
        File.WriteAllText(badRecipePath, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_Bad"",
            ""resolution"": 16,
            ""palette"": { ""red"": ""#FF0000"" },
            ""parts"": [{
                ""name"": ""base"",
                ""ops"": [
                    { ""op"": ""box"", ""minn"": [0,0,0], ""max"": [16,2,2], ""color"": ""missing_color"" }
                ]
            }]
        }", Encoding.UTF8);

        var badRes = MicroVoxelRecipeCompiler.CompileRecipeFile(badRecipePath, null, new RecipeCompileOptions());
        bool caughtUnknownKey = badRes.Errors.Exists(e => e.Contains("Unknown property 'minn'"));
        bool caughtOutOfBounds = badRes.Errors.Exists(e => e.Contains("out of bounds"));
        bool caughtBadColor = badRes.Errors.Exists(e => e.Contains("Unknown palette color 'missing_color'"));

        bool pass = dupRejected && !badRes.Success && caughtUnknownKey && caughtOutOfBounds && caughtBadColor;
        sb.AppendLine(pass
            ? $"[PASS] 2. Strict MiniJson & recipe validator caught duplicate key, typo 'minn', OOB coord, and unknown color ({badRes.Errors.Count} errors)."
            : $"[FAIL] 2. Strict validation failed: dup={dupRejected}, typo={caughtUnknownKey}, oob={caughtOutOfBounds}, col={caughtBadColor}");
        return pass;
    }

    // ── 3. Pure-C# Geometric Primitives ──────────────────────────────────────

    private static bool TestGeometricPrimitives(StringBuilder sb)
    {
        const int res = 16;
        var part = new MicroVoxelPart { partId = 1, partName = "prim" };
        part.EnsureStorage(res);

        MicroVoxelOperations.FillFrame(part, res, new Vector3Int(0, 0, 0), new Vector3Int(5, 5, 5), 1, 1, false, false, false);
        bool frameHollowCenter = part.GetVoxel(2, 2, 2, res) == 0 && part.GetVoxel(0, 0, 0, res) == 1 && part.GetVoxel(5, 5, 5, res) == 1;

        part.Clear(res);
        MicroVoxelOperations.FillCylinder(part, res, 1, new Vector2(8f, 8f), 4f, 0, 7, 2, hollow: true, false, false, false);
        bool cylOk = part.GetVoxel(8, 3, 8, res) == 0 && part.GetVoxel(11, 3, 8, res) == 2;

        part.Clear(res);
        MicroVoxelOperations.FillEllipsoid(part, res, new Vector3(8f, 8f, 8f), new Vector3(4f, 4f, 4f), 3, hollow: false, false, false, false);
        bool ellipOk = part.GetVoxel(8, 8, 8, res) == 3 && part.GetVoxel(0, 0, 0, res) == 0;

        part.Clear(res);
        MicroVoxelOperations.FillWedge(part, res, new Vector3Int(0, 0, 0), new Vector3Int(3, 3, 3), MicroVoxelOperations.WedgeSlopeDir.PlusZ, false, 4, false, false, false);
        bool wedgeOk = part.GetVoxel(0, 0, 0, res) == 4 && part.GetVoxel(0, 3, 0, res) == 0 && part.GetVoxel(0, 3, 3, res) == 4;

        part.Clear(res);
        MicroVoxelOperations.DrawLine(part, res, new Vector3Int(0, 0, 0), new Vector3Int(15, 15, 15), 0f, 5, false, false, false);
        bool lineOk = part.GetVoxel(0, 0, 0, res) == 5 && part.GetVoxel(8, 8, 8, res) == 5 && part.GetVoxel(15, 15, 15, res) == 5;

        part.Clear(res);
        MicroVoxelOperations.FillBox(part, res, new Vector3Int(2, 0, 2), new Vector3Int(4, 2, 4), 1, false, false, false);
        MicroVoxelOperations.PaintBoxFace(part, res, new Vector3Int(2, 2, 2), new Vector3Int(4, 2, 4), 0, 6, exposedOnly: true, false, false, false);
        bool facePaintOk = part.GetFaceColor(3, 2, 3, 0, res) == 6 && part.GetFaceColor(3, 2, 3, 2, res) == 1;

        var partA = new MicroVoxelPart { partId = 1 }; partA.EnsureStorage(res);
        var partB = new MicroVoxelPart { partId = 1 }; partB.EnsureStorage(res);
        MicroVoxelOperations.FillBox(partA, res, Vector3Int.zero, new Vector3Int(7, 7, 7), 1, false, false, false);
        MicroVoxelOperations.FillBox(partB, res, Vector3Int.zero, new Vector3Int(7, 7, 7), 1, false, false, false);
        MicroVoxelOperations.DitherColorInBox(partA, res, Vector3Int.zero, new Vector3Int(7, 7, 7), 1, 2, 0.35f, 999);
        MicroVoxelOperations.DitherColorInBox(partB, res, Vector3Int.zero, new Vector3Int(7, 7, 7), 1, 2, 0.35f, 999);
        bool ditherDet = true;
        int altCount = 0;
        for (int i = 0; i < partA.voxels.Length; i++)
        {
            if (partA.voxels[i] != partB.voxels[i]) { ditherDet = false; break; }
            if (partA.voxels[i] == 2) altCount++;
        }

        bool pass = frameHollowCenter && cylOk && ellipOk && wedgeOk && lineOk && facePaintOk && ditherDet && altCount > 20;
        sb.AppendLine(pass
            ? $"[PASS] 3. All 7 MicroVoxelOperations CSG primitives verified (dither deterministic, altVoxels={altCount})."
            : $"[FAIL] 3. Primitives failed: frame={frameHollowCenter}, cyl={cylOk}, ellip={ellipOk}, wedge={wedgeOk}, line={lineOk}, paint={facePaintOk}, dither={ditherDet}({altCount})");
        return pass;
    }

    // ── 4. End-to-End Static Block + Emissive + Multi-Part Entity + Round-Trip Guard ─

    private static bool TestEndToEndRecipesAndRoundTrip(
        StringBuilder sb,
        List<string> createdAssetPaths,
        List<VoxelBlockType> createdBlockTypes,
        List<ItemData> createdItemDatas)
    {
        if (!Directory.Exists(TempRecipeDir)) Directory.CreateDirectory(TempRecipeDir);

        string chairRecipe  = $"{TempRecipeDir}/MVTest_OfficeChair.mvrecipe.json";
        string signRecipe   = $"{TempRecipeDir}/MVTest_ExitSign.mvrecipe.json";
        string turretRecipe = $"{TempRecipeDir}/MVTest_Turret.mvrecipe.json";

        // 1. Static directional furniture block (Chair facing +Z)
        File.WriteAllText(chairRecipe, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_OfficeChair"",
            ""displayName"": ""Test Office Chair"",
            ""resolution"": 16,
            ""outputMode"": ""StaticVoxelBlock"",
            ""textureMode"": ""VertexColors"",
            ""enableMicroAO"": true,
            ""overwritePolicy"": ""ifUnmodified"",
            ""block"": {
                ""supports4WayRotation"": true,
                ""isUnbreakable"": false,
                ""isEmissive"": false,
                ""devMenu"": { ""register"": true, ""category"": ""Backrooms Props"", ""defaultAmount"": 16 }
            },
            ""palette"": {
                ""steel"":       ""#4C525C"",
                ""steel_dark"":  ""#2A2E35"",
                ""fabric"":      ""#A8976B"",
                ""fabric_dark"": ""#857650"",
                ""rubber"":      ""#1E2025""
            },
            ""parts"": [{
                ""name"": ""chair"",
                ""pivot"": ""bottomCenter"",
                ""ops"": [
                    { ""op"": ""cylinder"", ""axis"": ""y"", ""center"": [8, 8], ""radius"": 1.2, ""min"": 1, ""max"": 6, ""color"": ""steel"" },
                    { ""op"": ""box"", ""min"": [3, 0, 7], ""max"": [12, 1, 8], ""color"": ""steel_dark"" },
                    { ""op"": ""box"", ""min"": [7, 0, 3], ""max"": [8, 1, 12], ""color"": ""steel_dark"" },
                    { ""op"": ""voxels"", ""coords"": [[3,0,7],[12,0,7],[7,0,3],[7,0,12]], ""color"": ""rubber"" },
                    { ""op"": ""box"", ""min"": [3, 6, 3], ""max"": [12, 7, 12], ""color"": ""fabric"" },
                    { ""op"": ""box"", ""min"": [3, 8, 3], ""max"": [12, 15, 4], ""color"": ""fabric"" },
                    { ""op"": ""carveBox"", ""min"": [5, 8, 3], ""max"": [10, 9, 4] },
                    { ""op"": ""box"", ""min"": [2, 7, 4], ""max"": [3, 10, 11], ""color"": ""rubber"", ""mirror"": [""x""] },
                    { ""op"": ""paintFace"", ""min"": [4, 7, 5], ""max"": [11, 7, 11], ""face"": ""+Y"", ""color"": ""fabric_dark"" },
                    { ""op"": ""dither"", ""min"": [3, 6, 3], ""max"": [12, 15, 12], ""target"": ""fabric"", ""alt"": ""fabric_dark"", ""chance"": 0.16, ""seed"": 77 }
                ]
            }]
        }", Encoding.UTF8);

        // 2. Emissive ceiling-hanging exit sign (allowFloating: true, lightEmission: 11)
        File.WriteAllText(signRecipe, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_ExitSign"",
            ""displayName"": ""Test Exit Sign"",
            ""resolution"": 16,
            ""outputMode"": ""StaticVoxelBlock"",
            ""allowFloating"": true,
            ""block"": {
                ""supports4WayRotation"": true,
                ""isEmissive"": true,
                ""lightEmission"": 11,
                ""lightColor"": ""#FF3A2F"",
                ""devMenu"": { ""register"": true, ""category"": ""Backrooms Props"", ""defaultAmount"": 16 }
            },
            ""palette"": {
                ""casing"": ""#D6D4C8"",
                ""rod"":    ""#3B3E44"",
                ""glow"":   ""#FF3A2F"",
                ""face"":   ""#F6EFE2""
            },
            ""parts"": [{
                ""name"": ""sign"",
                ""pivot"": ""topCenter"",
                ""ops"": [
                    { ""op"": ""box"", ""min"": [4, 13, 7], ""max"": [4, 15, 8], ""color"": ""rod"", ""mirror"": [""x""] },
                    { ""op"": ""box"", ""min"": [2, 8, 6],  ""max"": [13, 12, 9], ""color"": ""casing"" },
                    { ""op"": ""paintFace"", ""min"": [3, 9, 9], ""max"": [12, 11, 9], ""face"": ""+Z"", ""color"": ""glow"" },
                    { ""op"": ""paintFace"", ""min"": [3, 9, 6], ""max"": [12, 11, 6], ""face"": ""-Z"", ""color"": ""glow"" }
                ]
            }]
        }", Encoding.UTF8);

        // 3. Multi-part rigged PyBridge turret entity (3 hierarchical parts + BakedPointTexture)
        File.WriteAllText(turretRecipe, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_Turret"",
            ""displayName"": ""Test Turret"",
            ""resolution"": 16,
            ""outputMode"": ""MultiPartEntity"",
            ""textureMode"": ""BakedPointTexture"",
            ""entity"": {
                ""attachScriptableRig"": true,
                ""deviceType"": ""turret"",
                ""variableName"": ""turret"",
                ""devMenu"": { ""register"": true, ""category"": ""Entities"", ""defaultAmount"": 1 }
            },
            ""palette"": {
                ""armor"":  ""#565E6B"",
                ""dark"":   ""#2A2F38"",
                ""brass"":  ""#D4AA3E"",
                ""sensor"": ""#38D4E6""
            },
            ""parts"": [
                {
                    ""name"": ""pedestal"",
                    ""pivot"": ""bottomCenter"",
                    ""ops"": [
                        { ""op"": ""box"", ""min"": [3, 0, 3], ""max"": [12, 2, 12], ""color"": ""dark"" },
                        { ""op"": ""cylinder"", ""axis"": ""y"", ""center"": [8, 8], ""radius"": 3.0, ""min"": 3, ""max"": 6, ""color"": ""armor"" }
                    ]
                },
                {
                    ""name"": ""yaw_head"",
                    ""parent"": ""pedestal"",
                    ""pivot"": [8, 7, 8],
                    ""ops"": [
                        { ""op"": ""box"", ""min"": [4, 7, 4], ""max"": [11, 12, 11], ""color"": ""armor"" },
                        { ""op"": ""wedge"", ""min"": [5, 13, 5], ""max"": [10, 14, 10], ""slope"": ""-Z"", ""color"": ""dark"" },
                        { ""op"": ""paintFace"", ""min"": [6, 9, 11], ""max"": [9, 10, 11], ""face"": ""+Z"", ""color"": ""sensor"" }
                    ]
                },
                {
                    ""name"": ""barrel"",
                    ""parent"": ""yaw_head"",
                    ""pivot"": [8, 9.5, 11],
                    ""ops"": [
                        { ""op"": ""cylinder"", ""axis"": ""z"", ""center"": [8, 9.5], ""radius"": 1.1, ""min"": 11, ""max"": 15, ""color"": ""dark"" },
                        { ""op"": ""box"", ""min"": [7, 9, 15], ""max"": [8, 10, 15], ""color"": ""brass"" }
                    ]
                }
            ]
        }", Encoding.UTF8);

        var opts = new RecipeCompileOptions
        {
            QaPreviewDir          = QaPreviewDir,
            GenerateQaSheets      = true,
            UseSoftwareThumbnails = true,
            ForceOverwrite        = true
        };

        var batchRep = MicroVoxelBatchPipeline.BuildTargets(
            packPaths: null,
            standaloneRecipePaths: new[] { chairRecipe, signRecipe, turretRecipe },
            targetLabel: "Verifier_Recipes",
            options: opts,
            reportPath: VerifyRepPath,
            runBackroomsVerify: false);

        foreach (var r in batchRep.Recipes)
        {
            TrackRecipeArtifacts(r, createdAssetPaths, createdBlockTypes, createdItemDatas);
        }

        if (!batchRep.Success || batchRep.RecipesCompiled != 3)
        {
            sb.AppendLine($"[FAIL] 4. Batch recipe compile failed (compiled={batchRep.RecipesCompiled}, failed={batchRep.RecipesFailed}).");
            foreach (var e in batchRep.Errors) sb.AppendLine("  Error: " + e);
            foreach (var r in batchRep.Recipes) foreach (var e in r.Errors) sb.AppendLine($"  [{r.AssetName}] {e}");
            return false;
        }

        var chairRes  = batchRep.Recipes[0];
        var signRes   = batchRep.Recipes[1];
        var turretRes = batchRep.Recipes[2];

        bool chairOk = chairRes.ExportedBlockType != null &&
                       chairRes.BlockId >= 64 &&
                       chairRes.ExportedBlockType.supports4WayRotation &&
                       !chairRes.ExportedBlockType.isEmissive &&
                       File.Exists(chairRes.QaContactSheetPath) &&
                       AssetDatabase.LoadAssetAtPath<ItemData>(chairRes.ItemDataPath)?.icon != null;

        bool signOk = signRes.ExportedBlockType != null &&
                      signRes.ExportedBlockType.isEmissive &&
                      signRes.ExportedBlockType.lightEmission == 11 &&
                      signRes.Warnings.Count == 0 && // allowFloating: true suppressed floating warning
                      File.Exists(signRes.QaContactSheetPath);

        var turretRig = turretRes.ExportedPrefab != null ? turretRes.ExportedPrefab.GetComponent<MicroVoxelPartRig>() : null;
        bool turretOk = turretRes.ExportedPrefab != null &&
                        turretRig != null &&
                        turretRig.GetPartNames().Length == 3 &&
                        turretRes.ExportedPrefab.GetComponent<ScriptRunner>() != null &&
                        turretRes.ExportedPrefab.GetComponent<RobotInteraction>() != null &&
                        turretRes.ColliderBoxCount >= 3 &&
                        File.Exists(turretRes.QaContactSheetPath) &&
                        AssetDatabase.LoadAssetAtPath<ItemData>(turretRes.ItemDataPath)?.icon != null;

        // Round-trip human edit protection test
        var chairModel = AssetDatabase.LoadAssetAtPath<MicroVoxelModelAsset>(chairRes.ModelAssetPath);
        chairModel.parts[0].SetVoxel(0, 15, 0, chairModel.resolution, 1); // simulate human tweak in Modeler window
        var idx = MicroVoxelRecipeIndex.Load();
        var guardRes = MicroVoxelRecipeCompiler.CompileRecipeFile(chairRecipe, idx, new RecipeCompileOptions
        {
            ForceOverwrite = false,
            GenerateQaSheets = false
        });
        bool humanEditProtected = guardRes.Success &&
                                  guardRes.Status == "skipped_human_modified" &&
                                  chairModel.parts[0].GetVoxel(0, 15, 0, chairModel.resolution) == 1;

        bool pass = chairOk && signOk && turretOk && humanEditProtected;
        sb.AppendLine(pass
            ? $"[PASS] 4. End-to-end recipes compiled in headless CPU mode (chair id={chairRes.BlockId}, sign emissive=11, turret 3-part rig + atlas, 4-view QA sheets saved, human-edit guard verified)."
            : $"[FAIL] 4. End-to-end check failed: chair={chairOk}, sign={signOk}, turret={turretOk}, humanGuard={humanEditProtected}({guardRes.Status})");
        return pass;
    }

    // ── 5. World-Gen Pack Binder + 4-Way Rotation + BackroomsPropRule Scatter ─

    private static bool TestWorldGenRotationAndPropScatter(
        StringBuilder sb,
        List<string> createdAssetPaths,
        List<VoxelBlockType> createdBlockTypes,
        List<ItemData> createdItemDatas)
    {
        string testRoomPath = "Assets/ScriptableObjects/Voxel World/Backrooms/SpecialRooms/MVTest_BreakRoom.asset";
        string testTplPath  = "Assets/ScriptableObjects/Voxel World/Structures/MVTest_PropStructure.asset";
        string testZonePath = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/MVTest_PropZone.asset";
        string packPath     = $"{TempRecipeDir}/MVTest_WorldGen.mvpack.json";

        // Create temporary clone of Zone_StandardLobby so we don't dirty real game zones during test
        var srcZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_StandardLobby.asset");
        var testZone = UnityEngine.Object.Instantiate(srcZone);
        testZone.zoneName = "MVTest Prop Zone";
        AssetDatabase.CreateAsset(testZone, testZonePath);
        createdAssetPaths.Add(testZonePath);
        createdAssetPaths.Add(testRoomPath);
        createdAssetPaths.Add(testTplPath);

        File.WriteAllText(packPath, $@"{{
            ""schemaVersion"": 1,
            ""packId"": ""mvtest_pack"",
            ""recipes"": [
                ""MVTest_OfficeChair.mvrecipe.json"",
                ""MVTest_ExitSign.mvrecipe.json""
            ],
            ""worldGen"": {{
                ""backroomsZoneProps"": [
                    {{
                        ""zoneAsset"": ""{testZonePath}"",
                        ""rules"": [
                            {{ ""ruleName"": ""Wall Chair"",   ""block"": ""MVTest_OfficeChair"", ""anchor"": ""AgainstWall"", ""probability"": 0.95, ""cellStride"": 3, ""faceAwayFromWall"": true }},
                            {{ ""ruleName"": ""Ceiling Sign"", ""block"": ""MVTest_ExitSign"",    ""anchor"": ""CeilingHang"", ""probability"": 0.60, ""cellStride"": 4, ""randomRotationY"": true }}
                        ]
                    }}
                ],
                ""backroomsFeatureRooms"": [
                    {{
                        ""roomAsset"": ""{testRoomPath}"",
                        ""createIfMissing"": true,
                        ""roomName"": ""Test Break Room"",
                        ""requiredTheme"": ""Standard"",
                        ""width"": 12,
                        ""length"": 12,
                        ""brushes"": [
                            {{ ""label"": ""Carve"", ""layer"": ""FullFreeHeight"", ""offset"": [1,0,1], ""size"": [10,1,10], ""block"": null }},
                            {{ ""label"": ""Chair"", ""layer"": ""FreeVolume"",     ""offset"": [3,0,4], ""size"": [1,1,1],   ""block"": ""MVTest_OfficeChair"", ""rotationY"": 2, ""isDecorativeProp"": true }}
                        ]
                    }}
                ],
                ""overworldStructures"": [
                    {{
                        ""templateAsset"": ""{testTplPath}"",
                        ""replaceMode"": ""ReplaceAirOnly"",
                        ""blocks"": [
                            {{ ""offset"": [0, 0, 0], ""block"": ""MVTest_OfficeChair"", ""rotationY"": 1 }}
                        ]
                    }}
                ]
            }}
        }}", Encoding.UTF8);

        var packRep = MicroVoxelBatchPipeline.BuildInputPath(
            packPath,
            new RecipeCompileOptions { OnlyIfRecipeChanged = true, GenerateQaSheets = false },
            VerifyPackRep,
            runBackroomsVerify: false);

        foreach (var r in packRep.Recipes)
            TrackRecipeArtifacts(r, createdAssetPaths, createdBlockTypes, createdItemDatas);

        if (!packRep.Success)
        {
            sb.AppendLine("[FAIL] 5. Pack binding failed.");
            foreach (var e in packRep.Errors) sb.AppendLine("  Error: " + e);
            foreach (var wg in packRep.WorldGenPacks)
                if (wg.BindReport != null) foreach (var e in wg.BindReport.Errors) sb.AppendLine("  WG Error: " + e);
            return false;
        }

        // Verify BackroomsFeatureRoom 4-way rotation stamping + minimap non-wall classification
        var room = AssetDatabase.LoadAssetAtPath<BackroomsFeatureRoom>(testRoomPath);
        var chairBlock = AssetDatabase.LoadAssetAtPath<VoxelBlockType>("Assets/ScriptableObjects/Voxel World/Blocks/MVTest_OfficeChair.asset");
        var signBlock  = AssetDatabase.LoadAssetAtPath<VoxelBlockType>("Assets/ScriptableObjects/Voxel World/Blocks/MVTest_ExitSign.asset");
        room.Bake();

        var chunk = new VoxelChunkData(Vector2Int.zero, 16, 20);
        room.Stamp(chunk, roomOriginX: 0, roomOriginZ: 0, carpetLocalY: 5, freeHeight: 4);
        byte stampedId  = chunk.GetBlock(3, 6, 4);
        byte stampedRot = chunk.GetBlockRotation(3, 6, 4);
        room.TryEvaluateMapCell(0, 0, 3, 4, out bool chairIsMapWall, out bool chairIsMapFloor, out _);
        bool roomOk = stampedId == chairBlock.blockId && stampedRot == 2 && !chairIsMapWall && chairIsMapFloor;

        // Verify StructureBlock rotation across Rotate90() and MirrorX()
        var tpl = AssetDatabase.LoadAssetAtPath<VoxelStructureTemplate>(testTplPath);
        var rotData = tpl.ToData().Rotate90();
        var mirData = tpl.ToData().MirrorX();
        bool structRotOk = tpl.blocks.Length == 1 && tpl.blocks[0].rotationY == 1 &&
                           rotData.blocks[0].rotationY == 2 && mirData.blocks[0].rotationY == 3;

        // Verify BackroomsZoneProfile prop scatter determinism & wall-aware rotation!
        var baseGen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var brSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");

        // Run against a temporary in-memory BackroomsGenerator clone using only testZone so real assets stay untouched
        var tempGen = UnityEngine.Object.Instantiate(baseGen);
        var genSo = new SerializedObject(tempGen);
        var zonesProp = genSo.FindProperty("zones");
        zonesProp.ClearArray();
        zonesProp.InsertArrayElementAtIndex(0);
        zonesProp.GetArrayElementAtIndex(0).objectReferenceValue = testZone;
        genSo.FindProperty("continents").ClearArray();
        genSo.FindProperty("specialRooms").ClearArray();
        genSo.ApplyModifiedPropertiesWithoutUndo();
        tempGen.Prepare();

        int chairsPlaced = 0;
        int signsPlaced = 0;
        bool allWallRotationsValid = true;
        bool deterministic = true;
        int yFirstAir = brSettings.WorldYToLocal(2);
        int yLastAir  = brSettings.WorldYToLocal(1 + tempGen.FreeHeight);

        for (int cx = 1; cx <= 4; cx++)
        for (int cz = 1; cz <= 4; cz++)
        {
            var c1 = new VoxelChunkData(new Vector2Int(cx, cz), brSettings.chunkWidth, brSettings.TotalWorldHeight);
            var c2 = new VoxelChunkData(new Vector2Int(cx, cz), brSettings.chunkWidth, brSettings.TotalWorldHeight);
            tempGen.Generate(c1, brSettings, 12345);
            tempGen.Generate(c2, brSettings, 12345);

            for (int lx = 0; lx < c1.Width; lx++)
            for (int lz = 0; lz < c1.Width; lz++)
            {
                byte b1 = c1.GetBlock(lx, yFirstAir, lz);
                byte b2 = c2.GetBlock(lx, yFirstAir, lz);
                byte r1 = c1.GetBlockRotation(lx, yFirstAir, lz);
                byte r2 = c2.GetBlockRotation(lx, yFirstAir, lz);
                if (b1 != b2 || r1 != r2) deterministic = false;

                if (b1 == chairBlock.blockId)
                {
                    chairsPlaced++;
                    // Verify wall is behind the chair's rotated -Z back direction!
                    int wx = c1.WorldOriginX + lx;
                    int wz = c1.WorldOriginZ + lz;
                    Vector2Int backDir = r1 switch
                    {
                        0 => new Vector2Int(0, -1), // facing +Z -> wall at -Z
                        1 => new Vector2Int(-1, 0), // facing +X -> wall at -X
                        2 => new Vector2Int(0, 1),  // facing -Z -> wall at +Z
                        _ => new Vector2Int(1, 0)   // facing -X -> wall at +X
                    };
                    var backCell = tempGen.EvaluateCell(wx + backDir.x, wz + backDir.y, 12345);
                    if (!(backCell.isSolidWall || backCell.spec.wallHeight >= 2))
                        allWallRotationsValid = false;
                }

                byte cb1 = c1.GetBlock(lx, yLastAir, lz);
                byte cb2 = c2.GetBlock(lx, yLastAir, lz);
                if (cb1 != cb2 || c1.GetBlockRotation(lx, yLastAir, lz) != c2.GetBlockRotation(lx, yLastAir, lz))
                    deterministic = false;
                if (cb1 == signBlock.blockId) signsPlaced++;
            }
        }
        UnityEngine.Object.DestroyImmediate(tempGen);

        bool scatterOk = chairsPlaced > 0 && signsPlaced > 0 && allWallRotationsValid && deterministic;
        bool pass = roomOk && structRotOk && scatterOk;
        sb.AppendLine(pass
            ? $"[PASS] 5. World-gen binder, 4-way rotations & BackroomsPropRule scatter verified (chairs={chairsPlaced}, signs={signsPlaced}, wallFacingOk={allWallRotationsValid}, deterministic={deterministic})."
            : $"[FAIL] 5. World-gen check failed: room={roomOk} (id={stampedId},rot={stampedRot},wall={chairIsMapWall}), structRot={structRotOk}, scatter={scatterOk} (chairs={chairsPlaced}, signs={signsPlaced}, wallRot={allWallRotationsValid}, det={deterministic})");
        return pass;
    }

    // ── 6. Existing Backrooms Phase 3 Verification Parity ────────────────────

    private static bool TestBackroomsPhase3Parity(StringBuilder sb)
    {
        bool ok = BackroomsPhase3Verifier.RunAllTests(out string phase3Log);
        sb.AppendLine(ok
            ? "[PASS] 6. BackroomsPhase3Verifier suite still 100% GREEN."
            : $"[FAIL] 6. BackroomsPhase3Verifier failed:\n{phase3Log}");
        return ok;
    }

    // ── 7. Phase 3: Multi-Cell [2,1,1] Auto-Slicer, 4-Way Placement & WorldGen ─

    private static bool TestPhase3MultiCellAutoSlicerAndWorldGen(
        StringBuilder sb,
        List<string> createdAssetPaths,
        List<VoxelBlockType> createdBlockTypes,
        List<ItemData> createdItemDatas)
    {
        if (!Directory.Exists(TempRecipeDir)) Directory.CreateDirectory(TempRecipeDir);
        string deskRecipe   = $"{TempRecipeDir}/MVTest_OfficeDesk.mvrecipe.json";
        string deskPack     = $"{TempRecipeDir}/MVTest_MultiCellPack.mvpack.json";
        string testZonePath = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/MVTest_MultiCellZone.asset";
        string testRoomPath = "Assets/ScriptableObjects/Voxel World/Backrooms/SpecialRooms/MVTest_MultiCellRoom.asset";
        string testStruct   = "Assets/ScriptableObjects/Voxel World/Structures/MVTest_MultiCellStruct.asset";

        File.WriteAllText(deskRecipe, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_OfficeDesk"",
            ""displayName"": ""Test Office Desk"",
            ""resolution"": 16,
            ""gridSize"": [2, 1, 1],
            ""outputMode"": ""StaticVoxelBlock"",
            ""textureMode"": ""VertexColors"",
            ""enableMicroAO"": true,
            ""overwritePolicy"": ""always"",
            ""block"": {
                ""supports4WayRotation"": true,
                ""isUnbreakable"": false,
                ""isEmissive"": false,
                ""devMenu"": { ""register"": true, ""category"": ""Backrooms Props"", ""defaultAmount"": 16 }
            },
            ""palette"": {
                ""wood"":       ""#B89566"",
                ""wood_dark"":  ""#8C6E48"",
                ""metal"":      ""#42474F"",
                ""drawer"":     ""#9E7D52"",
                ""handle"":     ""#C4C8CE"",
                ""blotter"":    ""#314038""
            },
            ""parts"": [{
                ""name"": ""desk"",
                ""ops"": [
                    { ""op"": ""box"", ""min"": [1, 0, 2],  ""max"": [2, 10, 13], ""color"": ""metal"", ""mirror"": [""x""] },
                    { ""op"": ""box"", ""min"": [3, 1, 2],  ""max"": [10, 10, 12], ""color"": ""drawer"" },
                    { ""op"": ""box"", ""min"": [5, 8, 13], ""max"": [8, 8, 13],   ""color"": ""handle"" },
                    { ""op"": ""box"", ""min"": [5, 4, 13], ""max"": [8, 4, 13],   ""color"": ""handle"" },
                    { ""op"": ""box"", ""min"": [3, 5, 2],  ""max"": [28, 10, 3],  ""color"": ""wood_dark"" },
                    { ""op"": ""box"", ""min"": [0, 11, 1], ""max"": [31, 12, 14], ""color"": ""wood"" },
                    { ""op"": ""box"", ""min"": [13, 13, 4],""max"": [24, 13, 12], ""color"": ""blotter"" }
                ]
            }]
        }", Encoding.UTF8);

        var srcZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_StandardLobby.asset");
        var testZone = UnityEngine.Object.Instantiate(srcZone);
        testZone.zoneName = "MVTest MultiCell Zone";
        testZone.propRules = new List<BackroomsPropRule>();
        AssetDatabase.CreateAsset(testZone, testZonePath);
        createdAssetPaths.Add(testZonePath);
        createdAssetPaths.Add(testRoomPath);
        createdAssetPaths.Add(testStruct);

        File.WriteAllText(deskPack, $@"{{
            ""schemaVersion"": 1,
            ""packId"": ""mvtest_multicell_pack"",
            ""recipes"": [ ""MVTest_OfficeDesk.mvrecipe.json"" ],
            ""worldGen"": {{
                ""backroomsZoneProps"": [
                    {{
                        ""zoneAsset"": ""{testZonePath}"",
                        ""rules"": [
                            {{ ""ruleName"": ""Desk Scatter"", ""block"": ""MVTest_OfficeDesk"", ""anchor"": ""OpenFloor"", ""probability"": 0.95, ""cellStride"": 2, ""randomRotationY"": true }}
                        ]
                    }}
                ],
                ""backroomsFeatureRooms"": [
                    {{
                        ""roomAsset"": ""{testRoomPath}"",
                        ""createIfMissing"": true,
                        ""roomName"": ""Test Desk Room"",
                        ""requiredTheme"": ""Standard"",
                        ""width"": 12,
                        ""length"": 12,
                        ""brushes"": [
                            {{ ""label"": ""Carve"", ""layer"": ""FullFreeHeight"", ""offset"": [1,0,1], ""size"": [10,1,10], ""block"": null }},
                            {{ ""label"": ""Desk"",  ""layer"": ""FreeVolume"",     ""offset"": [4,0,5], ""size"": [1,1,1],   ""block"": ""MVTest_OfficeDesk"", ""rotationY"": 1, ""isDecorativeProp"": true }}
                        ]
                    }}
                ],
                ""overworldStructures"": [
                    {{
                        ""templateAsset"": ""{testStruct}"",
                        ""replaceMode"": ""ReplaceAirOnly"",
                        ""blocks"": [
                            {{ ""offset"": [0, 0, 0], ""block"": ""MVTest_OfficeDesk"", ""rotationY"": 2 }}
                        ]
                    }}
                ]
            }}
        }}", Encoding.UTF8);

        var packRep = MicroVoxelBatchPipeline.BuildInputPath(
            deskPack,
            new RecipeCompileOptions
            {
                QaPreviewDir          = QaPreviewDir,
                GenerateQaSheets      = true,
                UseSoftwareThumbnails = true,
                ForceOverwrite        = true
            },
            "Logs/MicroVoxel/mv_verify_multicell_report.json",
            runBackroomsVerify: false);

        foreach (var r in packRep.Recipes)
            TrackRecipeArtifacts(r, createdAssetPaths, createdBlockTypes, createdItemDatas);

        if (!packRep.Success || packRep.Recipes.Count != 1)
        {
            sb.AppendLine("[FAIL] 7. Multi-cell desk pack compile failed.");
            foreach (var e in packRep.Errors) sb.AppendLine("  Error: " + e);
            foreach (var r in packRep.Recipes) foreach (var e in r.Errors) sb.AppendLine($"  [{r.AssetName}] {e}");
            foreach (var wg in packRep.WorldGenPacks)
                if (wg.BindReport != null) foreach (var e in wg.BindReport.Errors) sb.AppendLine("  WG: " + e);
            return false;
        }

        var deskRes = packRep.Recipes[0];
        var multiTpl = deskRes.ExportedMultiBlockTemplate;
        bool sliceOk = deskRes.IsMultiCell &&
                       deskRes.GridSize == new Vector3Int(2, 1, 1) &&
                       multiTpl != null &&
                       multiTpl.cells != null &&
                       multiTpl.cells.Count == 2 &&
                       multiTpl.cells[0].blockType != null &&
                       multiTpl.cells[1].blockType != null &&
                       multiTpl.cells[0].blockId != multiTpl.cells[1].blockId &&
                       multiTpl.cells[0].blockType.multiBlockTemplate == multiTpl &&
                       multiTpl.cells[1].blockType.multiBlockTemplate == multiTpl &&
                       multiTpl.cells[0].blockType.multiBlockCellOffset == new Vector3Int(0, 0, 0) &&
                       multiTpl.cells[1].blockType.multiBlockCellOffset == new Vector3Int(1, 0, 0) &&
                       multiTpl.linkedStructureTemplate != null &&
                       multiTpl.linkedStructureTemplate.blocks.Length == 2 &&
                       multiTpl.linkedItemData != null &&
                       multiTpl.linkedItemData.icon != null &&
                       File.Exists(deskRes.QaContactSheetPath);

        // Verify 4-way rotated atomic TryPlaceMultiBlock + clearance check + TryRemoveMultiBlock via secondary cell
        var brSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        var reg = brSettings.blockRegistry;
        reg.Initialize();

        var testChunk = new VoxelChunkData(Vector2Int.zero, 16, 20);
        byte GetBlk(int x, int y, int z) => testChunk.IsInBounds(x, y, z) ? testChunk.GetBlock(x, y, z) : (byte)1;
        byte GetRot(int x, int y, int z) => testChunk.IsInBounds(x, y, z) ? testChunk.GetBlockRotation(x, y, z) : (byte)0;
        bool IsSol(int x, int y, int z)  => GetBlk(x, y, z) != 0;
        bool SetBlk(int x, int y, int z, byte id, byte rY)
        {
            if (!testChunk.IsInBounds(x, y, z)) return false;
            testChunk.SetBlock(x, y, z, id, rY);
            return true;
        }

        // Obstruction check: block secondary cell for rotY=0 -> TryPlaceMultiBlock must fail cleanly with 0 writes
        testChunk.SetBlock(9, 4, 8, 1, 0);
        bool blockedRejected = !VoxelBlockPlacer.TryPlaceMultiBlock(IsSol, SetBlk, null, multiTpl, new Vector3Int(8, 4, 8), 0) &&
                               testChunk.GetBlock(8, 4, 8) == 0;
        testChunk.SetBlock(9, 4, 8, 0, 0);

        bool allRotPlaceRemoveOk = true;
        for (byte rY = 0; rY < 4; rY++)
        {
            var origin = new Vector3Int(8, 4, 8);
            var secPos = origin + MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), rY);
            bool placed = VoxelBlockPlacer.TryPlaceMultiBlock(IsSol, SetBlk, null, multiTpl, origin, rY);
            bool cellsMatch = placed &&
                              testChunk.GetBlock(origin.x, origin.y, origin.z) == multiTpl.cells[0].blockId &&
                              testChunk.GetBlockRotation(origin.x, origin.y, origin.z) == rY &&
                              testChunk.GetBlock(secPos.x, secPos.y, secPos.z) == multiTpl.cells[1].blockId &&
                              testChunk.GetBlockRotation(secPos.x, secPos.y, secPos.z) == rY;

            // Break via SECONDARY cell -> must clear BOTH primary and secondary cells
            bool removed = VoxelBlockPlacer.TryRemoveMultiBlock(GetBlk, GetRot, SetBlk, reg, secPos, multiTpl.cells[1].blockType);
            bool bothCleared = removed &&
                               testChunk.GetBlock(origin.x, origin.y, origin.z) == 0 &&
                               testChunk.GetBlock(secPos.x, secPos.y, secPos.z) == 0;

            if (!cellsMatch || !bothCleared) allRotPlaceRemoveOk = false;
        }

        // Verify BackroomsFeatureRoom multi-block stamping at rotY=1: origin (4,6,5) + rotated (1,0,0) -> (4,6,4)
        var room = AssetDatabase.LoadAssetAtPath<BackroomsFeatureRoom>(testRoomPath);
        room.Bake();
        var roomChunk = new VoxelChunkData(Vector2Int.zero, 16, 20);
        room.Stamp(roomChunk, 0, 0, carpetLocalY: 5, freeHeight: 4);
        bool roomMbOk = roomChunk.GetBlock(4, 6, 5) == multiTpl.cells[0].blockId &&
                        roomChunk.GetBlockRotation(4, 6, 5) == 1 &&
                        roomChunk.GetBlock(4, 6, 4) == multiTpl.cells[1].blockId &&
                        roomChunk.GetBlockRotation(4, 6, 4) == 1;

        // Verify Overworld structure multi-block expansion at rotY=2: (0,0,0) + (-1,0,0)
        var owStruct = AssetDatabase.LoadAssetAtPath<VoxelStructureTemplate>(testStruct);
        bool owStructOk = owStruct != null && owStruct.blocks.Length == 2 &&
                          owStruct.blocks[0].offset == new Vector3Int(0, 0, 0) &&
                          owStruct.blocks[1].offset == new Vector3Int(-1, 0, 0) &&
                          owStruct.blocks[0].rotationY == 2 && owStruct.blocks[1].rotationY == 2;

        // Verify cross-chunk BackroomsGenerator multi-block scatter produces complete 2-cell pairs deterministically
        var baseGen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var tempGen = UnityEngine.Object.Instantiate(baseGen);
        var genSo = new SerializedObject(tempGen);
        var zProp = genSo.FindProperty("zones");
        zProp.ClearArray();
        zProp.InsertArrayElementAtIndex(0);
        zProp.GetArrayElementAtIndex(0).objectReferenceValue = testZone;
        genSo.FindProperty("continents").ClearArray();
        genSo.FindProperty("specialRooms").ClearArray();
        genSo.ApplyModifiedPropertiesWithoutUndo();
        tempGen.Prepare();

        int yFirstAir = brSettings.WorldYToLocal(2);
        var gridChunks = new Dictionary<Vector2Int, VoxelChunkData>();
        bool scatterDeterministic = true;
        for (int cx = 1; cx <= 6; cx++)
        for (int cz = 1; cz <= 6; cz++)
        {
            var c1 = new VoxelChunkData(new Vector2Int(cx, cz), brSettings.chunkWidth, brSettings.TotalWorldHeight);
            var c2 = new VoxelChunkData(new Vector2Int(cx, cz), brSettings.chunkWidth, brSettings.TotalWorldHeight);
            tempGen.Generate(c1, brSettings, 54321);
            tempGen.Generate(c2, brSettings, 54321);
            for (int lx = 0; lx < c1.Width; lx++)
            for (int lz = 0; lz < c1.Width; lz++)
            {
                if (c1.GetBlock(lx, yFirstAir, lz) != c2.GetBlock(lx, yFirstAir, lz) ||
                    c1.GetBlockRotation(lx, yFirstAir, lz) != c2.GetBlockRotation(lx, yFirstAir, lz))
                    scatterDeterministic = false;
            }
            gridChunks[new Vector2Int(cx, cz)] = c1;
        }
        UnityEngine.Object.DestroyImmediate(tempGen);

        int completeDesks = 0;
        int brokenDesks   = 0;
        int crossBorder   = 0;
        for (int cx = 2; cx <= 5; cx++)
        for (int cz = 2; cz <= 5; cz++)
        {
            var c = gridChunks[new Vector2Int(cx, cz)];
            for (int lx = 0; lx < c.Width; lx++)
            for (int lz = 0; lz < c.Width; lz++)
            {
                if (c.GetBlock(lx, yFirstAir, lz) != multiTpl.cells[0].blockId) continue;
                byte rot = c.GetBlockRotation(lx, yFirstAir, lz);
                int wx = c.WorldOriginX + lx;
                int wz = c.WorldOriginZ + lz;
                Vector3Int secOff = MicroVoxelMultiBlockTemplate.RotateCellOffsetY(new Vector3Int(1, 0, 0), rot);
                int sx = wx + secOff.x;
                int sz = wz + secOff.z;
                var scCoord = new Vector2Int(Mathf.FloorToInt((float)sx / c.Width), Mathf.FloorToInt((float)sz / c.Width));
                if (gridChunks.TryGetValue(scCoord, out var sc))
                {
                    byte sbId  = sc.GetBlock(sx - sc.WorldOriginX, yFirstAir, sz - sc.WorldOriginZ);
                    byte sbRot = sc.GetBlockRotation(sx - sc.WorldOriginX, yFirstAir, sz - sc.WorldOriginZ);
                    if (sbId == multiTpl.cells[1].blockId && sbRot == rot)
                    {
                        completeDesks++;
                        if (scCoord != new Vector2Int(cx, cz)) crossBorder++;
                    }
                    else
                    {
                        brokenDesks++;
                    }
                }
            }
        }

        bool scatterOk = scatterDeterministic && completeDesks > 0 && crossBorder > 0 && brokenDesks == 0;
        bool pass = sliceOk && blockedRejected && allRotPlaceRemoveOk && roomMbOk && owStructOk && scatterOk;
        sb.AppendLine(pass
            ? $"[PASS] 7. Multi-cell [2,1,1] auto-slicer, 4-way atomic place/remove, FeatureRoom, OverworldStructure & cross-chunk scatter verified (subIds=[{multiTpl.cells[0].blockId},{multiTpl.cells[1].blockId}], completeDesks={completeDesks}, crossBorder={crossBorder}, broken={brokenDesks})."
            : $"[FAIL] 7. Multi-cell check failed: slice={sliceOk}, blocked={blockedRejected}, rotPlaceRem={allRotPlaceRemoveOk}, room={roomMbOk}, owStruct={owStructOk}, scatter={scatterOk} (complete={completeDesks}, broken={brokenDesks}, det={scatterDeterministic})");
        return pass;
    }

    // ── 8. Phase 3: Selective Per-Color Emission & Entity Block-Light Sampling ─

    private static bool TestPhase3SelectiveEmissionAndEntityLight(
        StringBuilder sb,
        List<string> createdAssetPaths,
        List<VoxelBlockType> createdBlockTypes,
        List<ItemData> createdItemDatas)
    {
        if (!Directory.Exists(TempRecipeDir)) Directory.CreateDirectory(TempRecipeDir);
        string selRecipe = $"{TempRecipeDir}/MVTest_SelectiveLamp.mvrecipe.json";
        File.WriteAllText(selRecipe, @"{
            ""schemaVersion"": 1,
            ""assetName"": ""MVTest_SelectiveLamp"",
            ""displayName"": ""Test Selective Lamp"",
            ""resolution"": 16,
            ""outputMode"": ""StaticVoxelBlock"",
            ""overwritePolicy"": ""always"",
            ""block"": {
                ""supports4WayRotation"": true,
                ""isEmissive"": true,
                ""lightEmission"": 12,
                ""lightColor"": ""#FF3B30"",
                ""devMenu"": { ""register"": false }
            },
            ""palette"": {
                ""housing"": ""#40444C"",
                ""led"":     { ""color"": ""#FF3B30"", ""emissive"": true }
            },
            ""parts"": [{
                ""name"": ""lamp"",
                ""ops"": [
                    { ""op"": ""box"", ""min"": [2, 0, 2], ""max"": [13, 10, 13], ""color"": ""housing"" },
                    { ""op"": ""paintFace"", ""min"": [4, 4, 13], ""max"": [11, 8, 13], ""face"": ""+Z"", ""color"": ""led"" }
                ]
            }]
        }", Encoding.UTF8);

        var res = MicroVoxelRecipeCompiler.CompileRecipeFile(selRecipe, null, new RecipeCompileOptions
        {
            GenerateQaSheets      = false,
            UseSoftwareThumbnails = true,
            ForceOverwrite        = true
        });
        TrackRecipeArtifacts(res, createdAssetPaths, createdBlockTypes, createdItemDatas);

        if (!res.Success || res.ExportedBlockType == null || res.ExportedBlockType.microVoxelModel == null)
        {
            sb.AppendLine("[FAIL] 8. Selective emission recipe failed to compile.");
            return false;
        }

        var model = res.ExportedBlockType.microVoxelModel;
        bool paletteFlagOk = !model.IsColorEmissive(1) && model.IsColorEmissive(2) && model.HasAnyEmissivePaletteColors();

        var compiled = MicroVoxelMeshCompiler.CompileCombined(model, MicroVoxelOriginMode.BlockCornerZeroToOne, visibleOnly: false);
        var meshData = compiled.Parts[0];
        int emissiveVerts = 0;
        int shadedVerts   = 0;
        for (int i = 0; i < meshData.VertexCount; i++)
        {
            if (meshData.LightUVs[i].w > 1.5f) emissiveVerts++;
            else shadedVerts++;
        }

        // Verify StampVisualTemplate keeps housing shaded by block-light (0.25, 0.50, 0.75) while LED stays self-lit (1,1,1,2)
        var brSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        brSettings.blockRegistry.Initialize();
        var cache = new MicroVoxelWorldBlockCache(brSettings.blockRegistry);
        var tpl = cache.GetTemplate(res.BlockId);

        var vPos = new List<Vector3>();
        var vNrm = new List<Vector3>();
        var vCol = new List<Color32>();
        var vUv  = new List<Vector2>();
        var vLgt = new List<Vector4>();
        var vIdx = new List<int>();
        Vector3 bMin = Vector3.zero, bMax = Vector3.zero;
        MicroVoxelWorldBlockCache.StampVisualTemplate(
            tpl, Vector3.zero, 0, 0, 0.25f, 0.50f, 0.75f,
            vPos, vNrm, vCol, vUv, vLgt, vIdx, ref bMin, ref bMax);

        int stampedEmissive = 0;
        int stampedShadedWithBlockLight = 0;
        for (int i = 0; i < vLgt.Count; i++)
        {
            Vector4 l = vLgt[i];
            if (l.w > 1.5f && Mathf.Approximately(l.x, 1f) && Mathf.Approximately(l.y, 1f) && Mathf.Approximately(l.z, 1f))
                stampedEmissive++;
            else if (l.w <= 1.01f && Mathf.Abs(l.x - 0.25f) < 0.01f && Mathf.Abs(l.y - 0.50f) < 0.01f && Mathf.Abs(l.z - 0.75f) < 0.01f)
                stampedShadedWithBlockLight++;
        }
        bool selectiveOk = paletteFlagOk && tpl != null && tpl.HasSelectiveEmissive &&
                           emissiveVerts == 4 && shadedVerts > 16 &&
                           stampedEmissive == 4 && stampedShadedWithBlockLight == shadedVerts;

        // Verify VoxelWorldManager.SampleBlockLightFromChunks + MicroVoxelEntityLightSampler on a MultiPartEntity prefab
        var lightChunk = new VoxelChunkData(Vector2Int.zero, brSettings.chunkWidth, brSettings.TotalWorldHeight);
        int ly = brSettings.WorldYToLocal(4);
        // Place emissive Backrooms light block (or our compiled emissive lamp) at (6, 4, 6)
        byte lightBlockId = res.BlockId;
        lightChunk.SetBlock(6, ly, 6, lightBlockId);
        // Build opaque stone/wallpaper wall separating x=4 from x=6 across the entire chunk height/width
        byte opaqueWallId = 21; // Backrooms wallpaper (fallback to 1 if missing)
        if (brSettings.blockRegistry.GetBlock(opaqueWallId) == null) opaqueWallId = 1;
        for (int wy = brSettings.minHeight; wy <= brSettings.maxHeight; wy++)
        for (int wz = 0; wz < brSettings.chunkWidth; wz++)
        {
            int wly = brSettings.WorldYToLocal(wy);
            if (wly >= 0 && wly < lightChunk.Height)
                lightChunk.SetBlock(5, wly, wz, opaqueWallId);
        }

        var chunkMap = new Dictionary<Vector2Int, VoxelChunkData> { [Vector2Int.zero] = lightChunk };
        Color openSample   = VoxelWorldManager.SampleBlockLightFromChunks(8, 4, 6, brSettings, chunkMap);
        Color behindWall   = VoxelWorldManager.SampleBlockLightFromChunks(4, 4, 6, brSettings, chunkMap);

        var turretPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Items/MVTest_Turret.prefab");
        bool samplerOk = false;
        if (turretPrefab != null)
        {
            var inst = UnityEngine.Object.Instantiate(turretPrefab, new Vector3(8.5f, 4f, 6.5f), Quaternion.identity);
            var sampler = inst.GetComponent<MicroVoxelEntityLightSampler>();
            if (sampler != null)
            {
                sampler.SetLightImmediate(openSample);
                var mr = inst.GetComponentInChildren<MeshRenderer>();
                var mpb = new MaterialPropertyBlock();
                mr.GetPropertyBlock(mpb);
                Color applied = mpb.GetColor("_EntityBlockLight");
                samplerOk = applied.r > 0.4f && applied.r > applied.b &&
                            Mathf.Abs(applied.r - openSample.r) < 0.01f;
            }
            UnityEngine.Object.DestroyImmediate(inst);
        }

        bool lightAttenOk = openSample.r > 0.5f && openSample.r > behindWall.r + 0.3f;
        bool pass = selectiveOk && lightAttenOk && samplerOk;
        sb.AppendLine(pass
            ? $"[PASS] 8. Selective per-color emission (emissiveVerts={stampedEmissive}, shadedHousingVerts={stampedShadedWithBlockLight}) & entity voxel block-light sampling (openR={openSample.r:F2}, behindWallR={behindWall.r:F2}) verified."
            : $"[FAIL] 8. Emission/EntityLight check failed: selective={selectiveOk} (em={emissiveVerts}, sh={shadedVerts}, stEm={stampedEmissive}, stSh={stampedShadedWithBlockLight}), lightAtten={lightAttenOk} (open={openSample}, wall={behindWall}), sampler={samplerOk}");
        return pass;
    }

    // ── 9. Phase 3: Deterministic Chunk-Lifecycle Procedural Entity Spawner ──

    private static bool TestPhase3ChunkEntitySpawner(
        StringBuilder sb,
        List<string> createdAssetPaths,
        List<VoxelBlockType> createdBlockTypes,
        List<ItemData> createdItemDatas)
    {
        if (!Directory.Exists(TempRecipeDir)) Directory.CreateDirectory(TempRecipeDir);
        string entityPack   = $"{TempRecipeDir}/MVTest_EntitySpawnPack.mvpack.json";
        string testZonePath = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/MVTest_EntityZone.asset";

        var srcZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(
            "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_StandardLobby.asset");
        var testZone = UnityEngine.Object.Instantiate(srcZone);
        testZone.zoneName    = "MVTest Entity Zone";
        testZone.propRules   = new List<BackroomsPropRule>();
        testZone.entityRules = new List<ProceduralEntitySpawnRule>();
        AssetDatabase.CreateAsset(testZone, testZonePath);
        createdAssetPaths.Add(testZonePath);

        File.WriteAllText(entityPack, $@"{{
            ""schemaVersion"": 1,
            ""packId"": ""mvtest_entity_pack"",
            ""recipes"": [ ""MVTest_Turret.mvrecipe.json"" ],
            ""worldGen"": {{
                ""backroomsZoneEntities"": [
                    {{
                        ""zoneAsset"": ""{testZonePath}"",
                        ""rules"": [
                            {{
                                ""ruleName"": ""Hallway Turret"",
                                ""entity"": ""MVTest_Turret"",
                                ""anchor"": ""AgainstWall"",
                                ""probability"": 0.95,
                                ""cellStride"": 4,
                                ""faceAwayFromWall"": true,
                                ""requireOpenWalkway"": true
                            }}
                        ]
                    }}
                ]
            }}
        }}", Encoding.UTF8);

        var packRep = MicroVoxelBatchPipeline.BuildInputPath(
            entityPack,
            new RecipeCompileOptions { OnlyIfRecipeChanged = true, GenerateQaSheets = false },
            "Logs/MicroVoxel/mv_verify_entity_pack_report.json",
            runBackroomsVerify: false);

        foreach (var r in packRep.Recipes)
            TrackRecipeArtifacts(r, createdAssetPaths, createdBlockTypes, createdItemDatas);

        if (!packRep.Success || testZone.entityRules.Count != 1 || testZone.entityRules[0].entityPrefab == null)
        {
            sb.AppendLine("[FAIL] 9. backroomsZoneEntities pack binding failed.");
            foreach (var e in packRep.Errors) sb.AppendLine("  Error: " + e);
            return false;
        }

        var baseGen = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(
            "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset");
        var brSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(
            "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        brSettings.blockRegistry.Initialize();

        var tempGen = UnityEngine.Object.Instantiate(baseGen);
        var genSo = new SerializedObject(tempGen);
        var zProp = genSo.FindProperty("zones");
        zProp.ClearArray();
        zProp.InsertArrayElementAtIndex(0);
        zProp.GetArrayElementAtIndex(0).objectReferenceValue = testZone;
        genSo.FindProperty("continents").ClearArray();
        genSo.FindProperty("specialRooms").ClearArray();
        genSo.ApplyModifiedPropertiesWithoutUndo();
        tempGen.Prepare();

        var gridGo = new GameObject("MVTest_GridSystem");
        var grid   = gridGo.AddComponent<GridSystem>();
        var rootGo = new GameObject("MVTest_EntityRoot");
        var spawner = new ChunkEntitySpawner();

        try
        {
            var chunkCoords = new List<Vector2Int>();
            var chunkDataMap = new Dictionary<Vector2Int, VoxelChunkData>();
            for (int cx = 1; cx <= 3; cx++)
            for (int cz = 1; cz <= 3; cz++)
            {
                var coord = new Vector2Int(cx, cz);
                var data  = new VoxelChunkData(coord, brSettings.chunkWidth, brSettings.TotalWorldHeight);
                tempGen.Generate(data, brSettings, 77777);
                chunkCoords.Add(coord);
                chunkDataMap[coord] = data;
            }

            bool IsChunkSolid(int wx, int wy, int wz)
            {
                var cc = new Vector2Int(Mathf.FloorToInt((float)wx / brSettings.chunkWidth), Mathf.FloorToInt((float)wz / brSettings.chunkWidth));
                if (!chunkDataMap.TryGetValue(cc, out var d)) return false;
                byte id = d.GetBlock(wx - d.WorldOriginX, brSettings.WorldYToLocal(wy), wz - d.WorldOriginZ);
                return brSettings.blockRegistry.IsSolid(id);
            }

            // Pass 1: Activate all 9 chunks
            var firstPassPositions = new List<Vector3Int>();
            bool allNonOverlappingAndRegistered = true;
            for (int i = 0; i < chunkCoords.Count; i++)
            {
                var cc = chunkCoords[i];
                spawner.OnChunkActivated(cc, chunkDataMap[cc], tempGen, brSettings, 77777, grid, rootGo.transform, IsChunkSolid, null);

                // Calling OnChunkActivated twice on same chunk must spawn 0 duplicates
                int dupCount = spawner.OnChunkActivated(cc, chunkDataMap[cc], tempGen, brSettings, 77777, grid, rootGo.transform, IsChunkSolid, null);
                if (dupCount != 0) allNonOverlappingAndRegistered = false;

                var recs = spawner.GetChunkRecords(cc);
                if (recs != null)
                {
                    for (int r = 0; r < recs.Count; r++)
                    {
                        firstPassPositions.Add(recs[r].GridPos);
                        if (IsChunkSolid(recs[r].GridPos.x, recs[r].GridPos.y, recs[r].GridPos.z))
                            allNonOverlappingAndRegistered = false;
                        if (!grid.IsCellOccupied(recs[r].GridPos))
                            allNonOverlappingAndRegistered = false;
                        if (recs[r].Instance.GetComponent<MicroVoxelPartRig>() == null ||
                            recs[r].Instance.GetComponent<MicroVoxelEntityLightSampler>() == null)
                            allNonOverlappingAndRegistered = false;
                    }
                }
            }

            int pass1Count = firstPassPositions.Count;

            // Unload all 9 chunks -> active entities must drop to 0 and all GridSystem cells must be released
            for (int i = 0; i < chunkCoords.Count; i++)
                spawner.OnChunkUnloaded(chunkCoords[i], grid);

            bool cleanUnload = spawner.ActiveEntityCount == 0 && rootGo.transform.childCount == 0;
            for (int i = 0; i < firstPassPositions.Count; i++)
            {
                if (grid.IsCellOccupied(firstPassPositions[i])) cleanUnload = false;
            }

            // Pass 2: Reload all 9 chunks -> must match exact deterministic positions with zero duplicates
            var secondPassPositions = new List<Vector3Int>();
            Vector2Int modChunkCoord = Vector2Int.zero;
            GameObject movedEntity = null;
            Vector3Int movedOrigCell = Vector3Int.zero;
            Vector3Int destroyedOrigCell = Vector3Int.zero;
            bool hasMoved = false, hasDestroyed = false;

            for (int i = 0; i < chunkCoords.Count; i++)
            {
                var cc = chunkCoords[i];
                spawner.OnChunkActivated(cc, chunkDataMap[cc], tempGen, brSettings, 77777, grid, rootGo.transform, IsChunkSolid, null);
                var recs = spawner.GetChunkRecords(cc);
                if (recs != null)
                {
                    for (int r = 0; r < recs.Count; r++)
                    {
                        secondPassPositions.Add(recs[r].GridPos);
                        if (!hasMoved)
                        {
                            hasMoved = true;
                            modChunkCoord = cc;
                            movedEntity = recs[r].Instance;
                            movedOrigCell = recs[r].GridPos;
                        }
                        else if (!hasDestroyed && cc == modChunkCoord)
                        {
                            hasDestroyed = true;
                            destroyedOrigCell = recs[r].GridPos;
                            UnityEngine.Object.DestroyImmediate(recs[r].Instance);
                        }
                    }
                }
            }

            bool reloadDeterministic = pass1Count > 0 && secondPassPositions.Count == pass1Count;
            for (int i = 0; reloadDeterministic && i < pass1Count; i++)
            {
                if (firstPassPositions[i] != secondPassPositions[i]) reloadDeterministic = false;
            }

            // Move the tracked entity +1.5m so unload preserves it and suppresses respawn at movedOrigCell
            bool suppressionOk = false;
            if (hasMoved && movedEntity != null)
            {
                movedEntity.transform.position += new Vector3(1.5f, 0f, 0f);
                spawner.OnChunkUnloaded(modChunkCoord, grid);

                bool movedSurvived = movedEntity != null;
                bool suppressedRecorded = spawner.IsCellSuppressed(movedOrigCell) &&
                                          (!hasDestroyed || spawner.IsCellSuppressed(destroyedOrigCell));

                // Reload modified chunk -> neither movedOrigCell nor destroyedOrigCell should respawn!
                spawner.OnChunkActivated(modChunkCoord, chunkDataMap[modChunkCoord], tempGen, brSettings, 77777, grid, rootGo.transform, IsChunkSolid, null);
                var afterReload = spawner.GetChunkRecords(modChunkCoord);
                bool noRespawnOnSuppressed = true;
                if (afterReload != null)
                {
                    for (int i = 0; i < afterReload.Count; i++)
                    {
                        if (afterReload[i].GridPos == movedOrigCell || (hasDestroyed && afterReload[i].GridPos == destroyedOrigCell))
                            noRespawnOnSuppressed = false;
                    }
                }

                suppressionOk = movedSurvived && suppressedRecorded && noRespawnOnSuppressed;
                if (movedEntity != null) UnityEngine.Object.DestroyImmediate(movedEntity);
            }

            spawner.ClearAll(grid, clearSuppressions: true);

            bool pass = pass1Count > 0 && allNonOverlappingAndRegistered && cleanUnload && reloadDeterministic && suppressionOk;
            sb.AppendLine(pass
                ? $"[PASS] 9. ChunkEntitySpawner lifecycle verified (spawned={pass1Count}, zero-dup reload={reloadDeterministic}, cleanUnload={cleanUnload}, moved/destroyed suppression={suppressionOk})."
                : $"[FAIL] 9. ChunkEntitySpawner check failed: count={pass1Count}, valid={allNonOverlappingAndRegistered}, cleanUnload={cleanUnload}, detReload={reloadDeterministic}, suppress={suppressionOk}");
            return pass;
        }
        finally
        {
            spawner.ClearAll(grid, clearSuppressions: true);
            UnityEngine.Object.DestroyImmediate(tempGen);
            UnityEngine.Object.DestroyImmediate(rootGo);
            UnityEngine.Object.DestroyImmediate(gridGo);
        }
    }

    // ── Cleanup Helpers ──────────────────────────────────────────────────────

    private static void TrackRecipeArtifacts(
        RecipeCompileResult r,
        List<string> paths,
        List<VoxelBlockType> blocks,
        List<ItemData> items)
    {
        if (r == null) return;
        AddUnique(paths, r.ModelAssetPath);
        AddUnique(paths, r.BlockTypePath);
        AddUnique(paths, r.MultiBlockTemplatePath);
        AddUnique(paths, r.StructureTemplatePath);
        AddUnique(paths, r.PrefabPath);
        AddUnique(paths, r.ItemDataPath);
        if (!string.IsNullOrEmpty(r.AssetName))
            AddUnique(paths, $"Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated/{r.AssetName}");

        if (r.ExportedBlockType != null && !blocks.Contains(r.ExportedBlockType))
            blocks.Add(r.ExportedBlockType);

        if (r.ExportedMultiBlockTemplate != null && r.ExportedMultiBlockTemplate.cells != null)
        {
            for (int i = 0; i < r.ExportedMultiBlockTemplate.cells.Count; i++)
            {
                var bt = r.ExportedMultiBlockTemplate.cells[i].blockType;
                if (bt == null) continue;
                if (!blocks.Contains(bt)) blocks.Add(bt);
                string btPath = AssetDatabase.GetAssetPath(bt);
                AddUnique(paths, btPath);
                if (bt.microVoxelModel != null)
                {
                    AddUnique(paths, AssetDatabase.GetAssetPath(bt.microVoxelModel));
                    AddUnique(paths, $"Assets/ScriptableObjects/Voxel World/MicroVoxels/Generated/{bt.microVoxelModel.name}");
                }
            }
        }

        if (!string.IsNullOrEmpty(r.ItemDataPath))
        {
            var item = AssetDatabase.LoadAssetAtPath<ItemData>(r.ItemDataPath);
            if (item != null && !items.Contains(item)) items.Add(item);
        }
    }

    private static void CleanupTestArtifacts(
        List<string> assetPaths,
        List<VoxelBlockType> blockTypes,
        List<ItemData> itemDatas)
    {
        // Remove test blocks from BlockRegistry
        var reg = AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>(
            "Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset");
        if (reg != null && blockTypes.Count > 0)
        {
            var so = new SerializedObject(reg);
            var prop = so.FindProperty("blocks");
            if (prop != null && prop.isArray)
            {
                for (int i = prop.arraySize - 1; i >= 0; i--)
                {
                    var obj = prop.GetArrayElementAtIndex(i).objectReferenceValue as VoxelBlockType;
                    if (obj != null && blockTypes.Contains(obj))
                        prop.DeleteArrayElementAtIndex(i);
                }
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(reg);
            }
        }

        // Remove test items from DevMenuItemPalette
        var palette = AssetDatabase.LoadAssetAtPath<DevMenuItemPalette>("Assets/Resources/DevMenuItemPalette.asset");
        if (palette != null && (itemDatas.Count > 0 || blockTypes.Count > 0))
        {
            palette.items.RemoveAll(e =>
                e == null ||
                (e.itemData != null && itemDatas.Contains(e.itemData)) ||
                (e.displayName != null && e.displayName.StartsWith("Test ", StringComparison.Ordinal)));
            EditorUtility.SetDirty(palette);
        }

        for (int i = 0; i < assetPaths.Count; i++)
        {
            if (!string.IsNullOrEmpty(assetPaths[i]))
                AssetDatabase.DeleteAsset(assetPaths[i]);
        }

        if (Directory.Exists(TempRecipeDir))
            Directory.Delete(TempRecipeDir, recursive: true);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
    }

    private static void AddUnique(List<string> list, string val)
    {
        if (!string.IsNullOrEmpty(val) && !list.Contains(val))
            list.Add(val);
    }
}
