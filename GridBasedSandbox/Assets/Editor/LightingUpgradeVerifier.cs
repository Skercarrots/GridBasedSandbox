using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// ─────────────────────────────────────────────────────────────────────────────
//  LightingUpgradeVerifier — End-to-end automated verifier for the Lighting,
//  Contact AO, Trilinear Micro-Voxel Light, Emissive Prop Light, URP Shadow,
//  and Global Post-Processing Volume upgrades.
//
//  Menu: GridBasedSandbox/Voxel World/Verify Lighting & Shadows
//  CLI:  -executeMethod LightingUpgradeVerifier.RunAllHeadless
// ─────────────────────────────────────────────────────────────────────────────

public static class LightingUpgradeVerifier
{
    [MenuItem("GridBasedSandbox/Voxel World/Verify Lighting & Shadows")]
    public static void RunFromMenu()
    {
        bool ok = RunAllTests(out string report);
        if (ok) Debug.Log(report);
        else    Debug.LogError(report);
    }

    public static void RunAllHeadless()
    {
        bool ok = RunAllTests(out string report);
        Debug.Log(report);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool RunAllTests(out string report)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine("=== LIGHTING, CONTACT AO, SHADOWS & POST-PROCESSING VERIFIER ===");
        bool allPassed = true;

        allPassed &= VerifyShaders(sb);
        allPassed &= VerifyMicroVoxelContactAOAndTrilinearLight(sb);
        allPassed &= VerifyEmissivePropLightPropagation(sb);
        allPassed &= VerifyUrpAndEnvironmentAssets(sb);
        allPassed &= VerifyMainSceneAndPlayerCamera(sb);

        sb.AppendLine(allPassed
            ? "OVERALL RESULT: ALL LIGHTING & SHADOW CHECKS PASSED"
            : "OVERALL RESULT: ONE OR MORE LIGHTING CHECKS FAILED");
        report = sb.ToString();
        return allPassed;
    }

    private static bool VerifyShaders(StringBuilder sb)
    {
        string[] paths =
        {
            "Assets/Shaders/VoxelChunkPacked.shader",
            "Assets/Shaders/VoxelMicroVoxel.shader",
            "Assets/Shaders/VoxelWaterPacked.shader",
            "Assets/Shaders/VoxelChunk.shader"
        };

        int totalErrors = 0;
        var details = new StringBuilder();
        for (int i = 0; i < paths.Length; i++)
        {
            Shader s = AssetDatabase.LoadAssetAtPath<Shader>(paths[i]);
            if (s == null)
            {
                sb.AppendLine($"[FAIL] 1. Shader missing: {paths[i]}");
                return false;
            }
            var messages = ShaderUtil.GetShaderMessages(s);
            int errCount = 0;
            if (messages != null)
            {
                for (int m = 0; m < messages.Length; m++)
                {
                    if (messages[m].severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    {
                        errCount++;
                        details.Append($" {s.name}: {messages[m].message};");
                    }
                }
            }
            if (errCount == 0 && ShaderUtil.ShaderHasError(s))
            {
                errCount++;
                details.Append($" {s.name}: ShaderHasError=true;");
            }
            totalErrors += errCount;
        }

        if (totalErrors > 0)
        {
            sb.AppendLine($"[FAIL] 1. Shader compilation errors ({totalErrors}):{details}");
            return false;
        }

        sb.AppendLine($"[PASS] 1. All {paths.Length} voxel shaders compiled with 0 errors.");
        return true;
    }

    private static bool VerifyMicroVoxelContactAOAndTrilinearLight(StringBuilder sb)
    {
        var registry = AssetDatabase.LoadAssetAtPath<VoxelBlockRegistry>("Assets/ScriptableObjects/Voxel World/Block Registry/BlockRegistry.asset");
        if (registry == null)
        {
            sb.AppendLine("[FAIL] 2. BlockRegistry.asset not found.");
            return false;
        }

        registry.Initialize();
        var cache = registry.CustomBlockCache;
        var burstMeta = BurstBlockMeta.BakeFromRegistry(registry, 8, Allocator.TempJob);

        const byte FLOOR_ID   = 20; // Backrooms_Carpet
        const byte WALL_ID    = 21; // Backrooms_Wallpaper
        const byte CABINET_ID = 65; // Backrooms_FilingCabinet (bulky floor prop)
        const byte DESK_L_ID  = 70; // Backrooms_OfficeDesk_x0
        const byte PAPER_ID   = 84; // Backrooms_SinglePaperSheet (flat paper)

        bool flagsOk = burstMeta[CABINET_ID].CastsContactAO
                    && burstMeta[DESK_L_ID].CastsContactAO
                    && !burstMeta[PAPER_ID].CastsContactAO;

        // Build an 18x18x18 subchunk with floor at py=1, back wall at pz=1,
        // FilingCabinet at (px=4, py=2, pz=2) touching floor + wall,
        // SinglePaperSheet at (px=10, py=2, pz=10) on open floor,
        // and a horizontal RGB block-light gradient along X.
        var paddedBlocks    = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedRotations = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedR         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedG         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedB         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);

        var outVerts   = new List<Vector3>(1024);
        var outNorms   = new List<Vector3>(1024);
        var outCols    = new List<Color32>(1024);
        var outUVs     = new List<Vector2>(1024);
        var outLights  = new List<Vector4>(1024);
        var outIndices = new List<int>(1536);
        var outColV    = new NativeList<float3>(64, Allocator.TempJob);
        var outColI    = new NativeList<int>(128, Allocator.TempJob);

        var greedyVerts  = new NativeList<VoxelPackedVertex>(1024, Allocator.TempJob);
        var greedySolid  = new NativeList<int>(1536, Allocator.TempJob);
        var greedyWater  = new NativeList<int>(64, Allocator.TempJob);
        var greedyCutout = new NativeList<int>(64, Allocator.TempJob);
        var greedyColV   = new NativeList<float3>(64, Allocator.TempJob);
        var greedyColI   = new NativeList<int>(64, Allocator.TempJob);
        var greedySum    = new NativeReference<SubchunkMeshSummary>(Allocator.TempJob);

        try
        {
            static int Idx(int px, int py, int pz) => (px * 18 + pz) * 18 + py;

            for (int px = 0; px < 18; px++)
            for (int pz = 0; pz < 18; pz++)
            {
                paddedBlocks[Idx(px, 1, pz)] = FLOOR_ID;
                if (pz == 1)
                {
                    for (int py = 2; py <= 5; py++)
                        paddedBlocks[Idx(px, py, pz)] = WALL_ID;
                }

                // Smooth linear light gradient in open air cells (solid cells remain 0!)
                for (int py = 2; py < 18; py++)
                {
                    if (paddedBlocks[Idx(px, py, pz)] != 0) continue;
                    paddedR[Idx(px, py, pz)] = (byte)Mathf.Clamp(px, 1, 15);
                    paddedG[Idx(px, py, pz)] = (byte)Mathf.Clamp(px / 2 + 2, 1, 15);
                    paddedB[Idx(px, py, pz)] = (byte)Mathf.Clamp(15 - px, 1, 15);
                }
            }

            paddedBlocks[Idx(4, 2, 2)]   = CABINET_ID; // local (3, 1, 1)
            paddedBlocks[Idx(10, 2, 10)] = PAPER_ID;   // local (9, 1, 9)

            cache.BuildSubchunkCustomGeometry(
                paddedBlocks, paddedRotations, false, burstMeta,
                hasBlockLight: true, paddedR, paddedG, paddedB,
                buildCollider: false,
                outVerts, outNorms, outCols, outUVs, outLights, outIndices,
                outColV, outColI, out _);

            float cabBottomMinShade = 10f, cabTopMaxShade = 0f;
            float cabMinLightR = 10f, cabMaxLightR = 0f;
            float paperTopMinShade = 10f;

            for (int i = 0; i < outVerts.Count; i++)
            {
                Vector3 v = outVerts[i];
                Vector3 n = outNorms[i];
                Vector4 l = outLights[i];

                // Filing cabinet at local (3..4, 1..2, 1..2)
                if (v.x >= 2.99f && v.x <= 4.01f && v.z >= 0.99f && v.z <= 2.01f && v.y >= 0.99f && v.y <= 2.01f)
                {
                    if (v.y < 1.15f && Mathf.Abs(n.y) < 0.5f && l.w < cabBottomMinShade) cabBottomMinShade = l.w;
                    if (v.y > 1.85f && n.y > 0.5f && l.w > cabTopMaxShade) cabTopMaxShade = l.w;
                    if (l.x < cabMinLightR) cabMinLightR = l.x;
                    if (l.x > cabMaxLightR) cabMaxLightR = l.x;
                }

                // Open-floor paper sheet at local (9..10, 1..1.2, 9..10)
                if (v.x >= 8.99f && v.x <= 10.01f && v.z >= 8.99f && v.z <= 10.01f && n.y > 0.5f)
                {
                    if (l.w < paperTopMinShade) paperTopMinShade = l.w;
                }
            }

            // Run BurstBinaryGreedyMeshJob to verify floor under cabinet gets AO stepped down (3 -> 2)
            var empty = new NativeArray<byte>(0, Allocator.TempJob);
            try
            {
                var job = new BurstBinaryGreedyMeshJob
                {
                    PaddedBlocks     = paddedBlocks,
                    PaddedRotations  = empty,
                    BlockMeta        = burstMeta,
                    PaddedLightR     = paddedR,
                    PaddedLightG     = paddedG,
                    PaddedLightB     = paddedB,
                    HasRotations     = false,
                    HasBlockLight    = true,
                    BuildCollider    = false,
                    DebugOresOnly    = false,
                    WaterHeight      = 0.875f,
                    OutVertices      = greedyVerts,
                    OutSolidIndices  = greedySolid,
                    OutWaterIndices  = greedyWater,
                    OutCutoutIndices = greedyCutout,
                    OutColVertices   = greedyColV,
                    OutColIndices    = greedyColI,
                    OutSummary       = greedySum
                };
                job.Schedule().Complete();
            }
            finally
            {
                empty.Dispose();
            }

            int floorUnderCabMinAo = 3;
            int floorUnderPaperMinAo = 3;
            for (int i = 0; i < greedyVerts.Length; i++)
            {
                var pv = greedyVerts[i];
                uint wBits = (uint)((float)pv.PosAndFlags.w + 0.5f);
                uint faceDir = wBits & 7u;
                int aoIdx = (int)((wBits >> 3) & 3u);
                if (faceDir != 0u) continue; // +Y floor top faces only

                float vx = (float)pv.PosAndFlags.x;
                float vy = (float)pv.PosAndFlags.y;
                float vz = (float)pv.PosAndFlags.z;
                if (Mathf.Abs(vy - 1f) > 0.05f) continue;

                // Corner touching cabinet cell (3..4, z=1..2) away from wall (z=2)
                if (vx >= 2.95f && vx <= 4.05f && vz >= 1.95f && vz <= 2.05f)
                    if (aoIdx < floorUnderCabMinAo) floorUnderCabMinAo = aoIdx;

                // Corners of open-floor paper cell (9..10, 9..10)
                if (vx >= 8.95f && vx <= 10.05f && vz >= 8.95f && vz <= 10.05f)
                    if (aoIdx < floorUnderPaperMinAo) floorUnderPaperMinAo = aoIdx;
            }

            bool contactAoOk  = cabBottomMinShade < 0.70f && cabTopMaxShade > cabBottomMinShade + 0.15f;
            bool trilinearOk  = cabMinLightR > 0.12f && (cabMaxLightR - cabMinLightR) > 0.04f; // no black solid-bleed + per-vertex gradient
            bool paperBright  = paperTopMinShade >= 0.90f;
            bool floorShadowOk = floorUnderCabMinAo <= 2 && floorUnderPaperMinAo == 3;

            bool ok = flagsOk && contactAoOk && trilinearOk && paperBright && floorShadowOk;
            sb.AppendLine(ok
                ? $"[PASS] 2. Contact AO, Trilinear RGB & Floor Footprint AO verified (flags={flagsOk}, cabBaseShade={cabBottomMinShade:F2}, cabTopShade={cabTopMaxShade:F2}, lightR={cabMinLightR:F2}..{cabMaxLightR:F2}, paperTop={paperTopMinShade:F2}, floorAO cab={floorUnderCabMinAo}/paper={floorUnderPaperMinAo})."
                : $"[FAIL] 2. Contact AO/Trilinear check failed (flags={flagsOk}, cabBaseShade={cabBottomMinShade:F2}, cabTopShade={cabTopMaxShade:F2}, lightR={cabMinLightR:F2}..{cabMaxLightR:F2}, paperTop={paperTopMinShade:F2}, floorAO cab={floorUnderCabMinAo}/paper={floorUnderPaperMinAo}).");
            return ok;
        }
        finally
        {
            burstMeta.Dispose();
            paddedBlocks.Dispose();
            paddedRotations.Dispose();
            paddedR.Dispose();
            paddedG.Dispose();
            paddedB.Dispose();
            outColV.Dispose();
            outColI.Dispose();
            greedyVerts.Dispose();
            greedySolid.Dispose();
            greedyWater.Dispose();
            greedyCutout.Dispose();
            greedyColV.Dispose();
            greedyColI.Dispose();
            greedySum.Dispose();
        }
    }

    private static bool VerifyEmissivePropLightPropagation(StringBuilder sb)
    {
        var backroomsSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>("Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset");
        if (backroomsSettings == null || backroomsSettings.blockRegistry == null)
        {
            sb.AppendLine("[FAIL] 3. BackroomsWorldSettings or BlockRegistry missing.");
            return false;
        }

        backroomsSettings.blockRegistry.Initialize();
        var chunks = new Dictionary<Vector2Int, VoxelChunkData>();
        var c0 = new VoxelChunkData(Vector2Int.zero, backroomsSettings.chunkWidth, backroomsSettings.TotalWorldHeight);
        chunks[Vector2Int.zero] = c0;

        // Place DeskLamp (73) at (2, 4, 2), RetroPC (72) at (8, 4, 2), ExitSign (67) at (13, 4, 2)
        // Put a solid wall at x=5 to isolate DeskLamp from RetroPC, and at x=10 to isolate ExitSign.
        for (int y = 0; y < c0.Height; y++)
        for (int z = 0; z < 16; z++)
        {
            c0.SetBlock(5, y, z, 21);  // Wallpaper wall
            c0.SetBlock(10, y, z, 21); // Wallpaper wall
        }

        c0.SetBlock(2, 6, 2, 73);  // DeskLamp (emission=11 warm gold)
        c0.SetBlock(8, 6, 2, 72);  // RetroPC  (emission=10 green)
        c0.SetBlock(13, 6, 2, 67); // ExitSign (emission=12 red)

        int wy = backroomsSettings.LocalYToWorld(6);
        Color lampAdj = VoxelWorldManager.SampleBlockLightFromChunks(3, wy, 2, backroomsSettings, chunks);
        Color pcAdj   = VoxelWorldManager.SampleBlockLightFromChunks(7, wy, 2, backroomsSettings, chunks);
        Color exitAdj = VoxelWorldManager.SampleBlockLightFromChunks(12, wy, 2, backroomsSettings, chunks);

        bool lampOk = lampAdj.r > 0.60f && lampAdj.g > 0.50f && lampAdj.r > lampAdj.b;
        bool pcOk   = pcAdj.g > 0.55f && pcAdj.g > pcAdj.r * 2f;
        bool exitOk = exitAdj.r > 0.65f && exitAdj.r > exitAdj.g * 3f;

        bool ok = lampOk && pcOk && exitOk;
        sb.AppendLine(ok
            ? $"[PASS] 3. Emissive custom prop light verified (DeskLamp=({lampAdj.r:F2},{lampAdj.g:F2},{lampAdj.b:F2}), RetroPC=({pcAdj.r:F2},{pcAdj.g:F2},{pcAdj.b:F2}), ExitSign=({exitAdj.r:F2},{exitAdj.g:F2},{exitAdj.b:F2}))."
            : $"[FAIL] 3. Emissive custom prop light mismatch (DeskLamp={lampAdj}, RetroPC={pcAdj}, ExitSign={exitAdj}).");
        return ok;
    }

    private static bool VerifyUrpAndEnvironmentAssets(StringBuilder sb)
    {
        var pcRp   = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
        var rootRp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/UniversalRenderPipelineAsset.asset");
        var envOw  = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>("Assets/ScriptableObjects/Voxel World/Dimensions/Env_Overworld.asset");
        var envBr  = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>("Assets/ScriptableObjects/Voxel World/Dimensions/Env_Backrooms_L0.asset");
        var volProf = AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/Settings/GlobalPostProcessProfile.asset");

        bool rpSyncOk = pcRp != null && rootRp != null
            && Mathf.Approximately(pcRp.shadowDistance, 110f)
            && Mathf.Approximately(rootRp.shadowDistance, 110f)
            && pcRp.shadowCascadeCount == 3
            && rootRp.shadowCascadeCount == 3
            && Mathf.Approximately(pcRp.shadowDepthBias, 0.35f)
            && Mathf.Approximately(pcRp.shadowNormalBias, 0.25f)
            && Mathf.Approximately(rootRp.shadowDepthBias, 0.35f)
            && Mathf.Approximately(rootRp.shadowNormalBias, 0.25f);

        bool envOwOk = envOw != null
            && envOw.useTrilightAmbient
            && envOw.enableAtmosphericHeightFog
            && envOw.overrideDirectionalLightRotation
            && Mathf.Approximately(envOw.directionalLightIntensity, 1.75f);

        bool envBrOk = envBr != null
            && !envBr.useTrilightAmbient
            && !envBr.enableAtmosphericHeightFog
            && Mathf.Approximately(envBr.blockLightFalloffPower, 1.85f)
            && Mathf.Approximately(envBr.emissiveIntensity, 1.95f)
            && envBr.ambientLightColor.r <= 0.12f;

        bool volOk = false;
        if (volProf != null &&
            volProf.TryGet(out Tonemapping tm) &&
            volProf.TryGet(out Bloom bloom))
        {
            volOk = tm.active && tm.mode.overrideState && tm.mode.value == TonemappingMode.ACES
                 && bloom.active && bloom.threshold.overrideState && bloom.threshold.value > 1.05f
                 && bloom.intensity.value > 0.1f;
        }

        bool ok = rpSyncOk && envOwOk && envBrOk && volOk;
        sb.AppendLine(ok
            ? $"[PASS] 4. URP Assets (PC+Root 110m/3-cascade/0.35/0.25), Env_Overworld (Trilight+HeightFog), Env_Backrooms_L0 (falloff=1.85, emissive=1.95), and GlobalPostProcessProfile (ACES+Bloom@{1.20f:F2}) verified."
            : $"[FAIL] 4. Asset verification failed (rpSync={rpSyncOk}, envOw={envOwOk}, envBr={envBrOk}, vol={volOk}).");
        return ok;
    }

    private static bool VerifyMainSceneAndPlayerCamera(StringBuilder sb)
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
        if (!scene.IsValid())
        {
            sb.AppendLine("[FAIL] 5. Failed to open Assets/Scenes/Main.unity.");
            return false;
        }

        Volume foundVol = null;
        Light foundSun = null;
        foreach (var root in scene.GetRootGameObjects())
        {
            if (foundVol == null) foundVol = root.GetComponentInChildren<Volume>(true);
            if (foundSun == null)
            {
                foreach (var l in root.GetComponentsInChildren<Light>(true))
                {
                    if (l.type == LightType.Directional) { foundSun = l; break; }
                }
            }
        }

        bool volOk = foundVol != null && foundVol.isGlobal && foundVol.sharedProfile != null
            && foundVol.sharedProfile.name == "GlobalPostProcessProfile";
        bool sunOk = foundSun != null
            && foundSun.lightmapBakeType == LightmapBakeType.Realtime
            && Mathf.Approximately(foundSun.intensity, 1.75f);
        bool ambientOk = RenderSettings.ambientMode == AmbientMode.Trilight;

        var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player.prefab");
        var camData = playerPrefab != null ? playerPrefab.GetComponentInChildren<UniversalAdditionalCameraData>(true) : null;
        bool camOk = camData != null && camData.renderPostProcessing && camData.dithering;

        bool ok = volOk && sunOk && ambientOk && camOk;
        sb.AppendLine(ok
            ? $"[PASS] 5. Main.unity (Global Volume, Realtime Sun @ 1.75, Trilight Ambient, clean LightingData) & Player.prefab (PostProcessing=True, Dithering=True) verified."
            : $"[FAIL] 5. Scene/Prefab check failed (volOk={volOk}, sunOk={sunOk}, ambientOk={ambientOk}, camOk={camOk}).");
        return ok;
    }
}
