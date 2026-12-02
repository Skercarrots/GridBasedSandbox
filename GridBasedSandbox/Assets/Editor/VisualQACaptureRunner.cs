using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Stopwatch = System.Diagnostics.Stopwatch;

// ─────────────────────────────────────────────────────────────────────────────
//  VisualQACaptureRunner — Headless GPU-rendered URP Visual QA Screenshot Suite.
//
//  Captures 5 real 1280x720 URP screenshots (with directional shadows, cutout
//  foliage shadows, ACES tonemapping, Bloom, Trilight ambient, fog, skybox,
//  micro-voxel contact AO, trilinear RGB Backrooms block light, and Robot_A)
//  into Logs/VisualQA/, plus a combined VisualQA_Sheet.png contact sheet.
//
//  Menu: GridBasedSandbox > Visual QA > Capture World & Robot Screenshots
//  CLI:  Unity.exe -batchmode -quit -projectPath <proj>
//        -executeMethod VisualQACaptureRunner.RunHeadless
//        (IMPORTANT: Do NOT pass -nographics — real GPU URP rendering required.)
// ─────────────────────────────────────────────────────────────────────────────

public static class VisualQACaptureRunner
{
    public const string OutputDir = "Logs/VisualQA";
    private const int ShotWidth  = 1280;
    private const int ShotHeight = 720;

    private const string OverworldSettingsPath = "Assets/ScriptableObjects/Voxel World/World Settings/WorldSettings.asset";
    private const string OverworldGenPath      = "Assets/ScriptableObjects/Voxel World/Generators/OverworldGenerator.asset";
    private const string OverworldEnvPath      = "Assets/ScriptableObjects/Voxel World/Dimensions/Env_Overworld.asset";

    private const string BackroomsSettingsPath = "Assets/ScriptableObjects/Voxel World/World Settings/BackroomsWorldSettings.asset";
    private const string BackroomsGenPath      = "Assets/ScriptableObjects/Voxel World/Generators/BackroomsGenerator.asset";
    private const string BackroomsEnvPath      = "Assets/ScriptableObjects/Voxel World/Dimensions/Env_Backrooms_L0.asset";

    private const string PostProcessPath       = "Assets/Settings/GlobalPostProcessProfile.asset";
    private const string RobotAPrefabPath      = "Assets/Prefabs/PythonEntities/Robot_A.prefab";
    private const string OfficeZonePath        = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_OfficeCubicles.asset";
    private const string EndlessCorrZonePath   = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_EndlessCorridors.asset";
    private const string ClaustroCorrZonePath  = "Assets/ScriptableObjects/Voxel World/Backrooms/Zones/Zone_ClaustrophobicMaze.asset";

    public readonly struct ShotSummary
    {
        public readonly string FileName;
        public readonly string Title;
        public readonly float  AvgLuma;
        public readonly float  MaxLuma;
        public readonly bool   Passed;
        public readonly string Note;

        public ShotSummary(string fileName, string title, float avgLuma, float maxLuma, bool passed, string note)
        {
            FileName = fileName;
            Title    = title;
            AvgLuma  = avgLuma;
            MaxLuma  = maxLuma;
            Passed   = passed;
            Note     = note;
        }
    }

    [MenuItem("GridBasedSandbox/Visual QA/Capture World & Robot Screenshots", false, 50)]
    public static void RunFromMenu()
    {
        bool ok = CaptureAll(out string report, out _);
        if (ok) Debug.Log(report);
        else Debug.LogError(report);

        if (!Application.isBatchMode)
        {
            EditorUtility.DisplayDialog(
                ok ? "Visual QA Capture — PASSED" : "Visual QA Capture — FAILED",
                $"Screenshots written to {OutputDir}/\n\nSee Console for full luminance & timing summary.",
                "OK");
        }
    }

    public static void RunHeadless()
    {
        bool ok = CaptureAll(out string report, out _);
        Debug.Log(report);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    public static bool CaptureAll(out string report, out List<ShotSummary> summaries)
    {
        var prevCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var sw = Stopwatch.StartNew();
        summaries = new List<ShotSummary>(5);
        var sb = new StringBuilder(2048);

        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            sb.AppendLine("[FAIL] VisualQACaptureRunner requires a real GPU (graphicsDeviceType=Null). Run Unity WITHOUT -nographics.");
            report = sb.ToString();
            CultureInfo.CurrentCulture = prevCulture;
            return false;
        }

        if (!Directory.Exists(OutputDir))
            Directory.CreateDirectory(OutputDir);

        string prevScenePath = SceneManager.GetActiveScene().path;
        bool createdTempScene = false;
        var capturedTextures = new List<(string title, Texture2D tex)>(5);
        var ownedResources   = new List<UnityEngine.Object>();
        bool allPassed = true;

        try
        {
            // CRITICAL: Create the empty temp scene BEFORE loading any ScriptableObject assets!
            // NewScene() unloads unreferenced sub-assets (BiomeDefinitions, BackroomsZoneProfiles,
            // Continents, Skybox materials) if called after AssetDatabase.LoadAssetAtPath.
            if (!Application.isPlaying)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                createdTempScene = true;
            }

            var owSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(OverworldSettingsPath);
            var owGen      = AssetDatabase.LoadAssetAtPath<OverworldGenerator>(OverworldGenPath);
            var owEnv      = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>(OverworldEnvPath);

            var brSettings = AssetDatabase.LoadAssetAtPath<VoxelWorldSettings>(BackroomsSettingsPath);
            var brGen      = AssetDatabase.LoadAssetAtPath<BackroomsGenerator>(BackroomsGenPath);
            var brEnv      = AssetDatabase.LoadAssetAtPath<DimensionEnvironmentProfile>(BackroomsEnvPath);

            var postProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(PostProcessPath);
            var robotPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RobotAPrefabPath);
            var officeZone  = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(OfficeZonePath);
            var endlessZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(EndlessCorrZonePath);
            var claustroZone = AssetDatabase.LoadAssetAtPath<BackroomsZoneProfile>(ClaustroCorrZonePath);

            if (owSettings == null || owGen == null || owEnv == null ||
                brSettings == null || brGen == null || brEnv == null ||
                robotPrefab == null)
            {
                sb.AppendLine("[FAIL] Missing required world settings, generator, environment profile, or Robot_A.prefab.");
                report = sb.ToString();
                return false;
            }

            owSettings.blockRegistry?.Initialize();
            brSettings.blockRegistry?.Initialize();
            owGen.Prepare();
            brGen.Prepare();

            var owIds = ResolveOverworldBlockIds(owSettings.blockRegistry);
            var brIds = ResolveBackroomsBlockIds(brSettings.blockRegistry);

            // Shared URP Lighting + Global Post-Process Volume + HDR Render Camera
            GameObject rigRoot = new GameObject("VisualQARig");
            Light sun = CreateSunLight(rigRoot.transform);
            CreateGlobalPostVolume(rigRoot.transform, postProfile);
            var envCtrl = rigRoot.AddComponent<DimensionEnvironmentController>();
            Camera owCam = CreateCaptureCamera(rigRoot.transform, "QA_OverworldCamera");

            // ── PART 1: OVERWORLD SHOTS (01 & 02) ─────────────────────────────
            int owSeed = owSettings.seed != 0 ? owSettings.seed : 1337;
            Vector2Int owCenterChunk = FindScenicOverworldChunk(owGen, owSettings, owIds, owSeed, sb);
            var owChunks = GenerateChunkGrid(owGen, owSettings, owSeed, owCenterChunk, radius: 5);

            GameObject owWorldRoot = new GameObject("OverworldVisualMeshes");
            BuildVisualChunkMeshes(owChunks, owSettings, owWorldRoot.transform, ownedResources, computeBlockLight: false);

            ApplyEnvironmentForCapture(envCtrl, owEnv, sun, owCam, viewDistanceChunks: 9);

            // Shot 1: Overworld Vista
            FindOverworldVistaPose(owChunks, owSettings, owIds, owCenterChunk, out Vector3 vistaPos, out Vector3 vistaTarget);
            owCam.fieldOfView = 56f;
            var tex1 = CaptureShot(owCam, vistaPos, vistaTarget, "01_Overworld_Vista.png", "01. Overworld Vista", summaries, sb);
            capturedTextures.Add(("01 OVERWORLD VISTA", tex1));
            allPassed &= summaries[summaries.Count - 1].Passed;

            // Shot 2: Overworld Foliage Shadow Closeup + Robot_A
            FindTreeShadowShotPose(owChunks, owSettings, owIds, owCenterChunk, out Vector3 treeRobotPos, out Vector3 treeCamPos, out Vector3 treeTarget);
            Vector3 owRobotToCam = new Vector3(treeCamPos.x - treeRobotPos.x, 0f, treeCamPos.z - treeRobotPos.z);
            Quaternion owRobotRot = owRobotToCam.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(Quaternion.Euler(0f, -22f, 0f) * owRobotToCam.normalized, Vector3.up)
                : Quaternion.identity;
            GameObject owRobot = SpawnVisualRobot(robotPrefab, treeRobotPos, owRobotRot, Color.black);
            owCam.fieldOfView = 52f;
            var tex2 = CaptureShot(owCam, treeCamPos, treeTarget, "02_Overworld_FoliageShadow_Closeup.png", "02. Overworld Foliage & Robot", summaries, sb);
            capturedTextures.Add(("02 FOLIAGE SHADOWS + ROBOT", tex2));
            allPassed &= summaries[summaries.Count - 1].Passed;

            UnityEngine.Object.DestroyImmediate(owRobot);
            UnityEngine.Object.DestroyImmediate(owWorldRoot);
            UnityEngine.Object.DestroyImmediate(owCam.gameObject);
            CleanupOwnedMeshes(ownedResources);

            // ── PART 2: BACKROOMS SHOTS (03, 04, 05) ──────────────────────────
            // Dedicated fresh camera for Backrooms so zero Overworld skybox state ever lingers
            Camera brCam = CreateCaptureCamera(rigRoot.transform, "QA_BackroomsCamera");

            const int brSeed = 12345;
            Vector2Int officeCenter = FindBackroomsOfficeChunk(brGen, brSettings, officeZone, brIds, brSeed, sb);
            var brOfficeChunks = GenerateChunkGrid(brGen, brSettings, brSeed, officeCenter, radius: 3);

            // Find best furnished office vantage & guarantee DeskLamp + RetroPC local bloom showcase
            Vector3 officeCamPos, officeLookTarget, heroRobotPos;
            PrepareOfficeSuiteShowcase(brOfficeChunks, brSettings, brIds, officeCenter, out officeCamPos, out officeLookTarget, out heroRobotPos, sb);

            GameObject brOfficeRoot = new GameObject("BackroomsOfficeVisualMeshes");
            BuildVisualChunkMeshes(brOfficeChunks, brSettings, brOfficeRoot.transform, ownedResources, computeBlockLight: true);

            ApplyEnvironmentForCapture(envCtrl, brEnv, sun, brCam, viewDistanceChunks: 3);

            // Shot 3: Backrooms Office Suite
            brCam.fieldOfView = 64f;
            var tex3 = CaptureShot(brCam, officeCamPos, officeLookTarget, "03_Backrooms_OfficeSuite.png", "03. Backrooms Office Suite", summaries, sb);
            capturedTextures.Add(("03 BACKROOMS OFFICE SUITE", tex3));
            allPassed &= summaries[summaries.Count - 1].Passed;

            // Shot 5 (captured here while office chunks + lighting are loaded!): Robot Hero Angle
            Color robotBlockLight = VoxelWorldManager.SampleBlockLightFromChunks(
                Mathf.FloorToInt(heroRobotPos.x), Mathf.RoundToInt(heroRobotPos.y), Mathf.FloorToInt(heroRobotPos.z),
                brSettings, brOfficeChunks);
            if (robotBlockLight.maxColorComponent < 0.55f)
                robotBlockLight = new Color(0.92f, 0.86f, 0.70f, 1f);

            Vector3 heroCamPos = PickClearHeroCameraOffset(brOfficeChunks, brSettings, heroRobotPos);
            Vector3 toCamFlat = new Vector3(heroCamPos.x - heroRobotPos.x, 0f, heroCamPos.z - heroRobotPos.z).normalized;
            Quaternion heroRot = Quaternion.LookRotation(Quaternion.Euler(0f, -26f, 0f) * toCamFlat, Vector3.up);
            GameObject heroRobot = SpawnVisualRobot(robotPrefab, heroRobotPos, heroRot, robotBlockLight);

            brCam.fieldOfView = 44f;
            var tex5 = CaptureShot(brCam, heroCamPos, heroRobotPos + new Vector3(0f, 0.48f, 0f), "05_Robot_HeroAngle.png", "05. Robot_A Hero Angle", summaries, sb);
            allPassed &= summaries[summaries.Count - 1].Passed;

            UnityEngine.Object.DestroyImmediate(heroRobot);
            UnityEngine.Object.DestroyImmediate(brOfficeRoot);
            CleanupOwnedMeshes(ownedResources);

            // Shot 4: Backrooms Corridor Depth (true walled corridor with fluorescent pools + fog + ExitSign)
            Vector2Int corrCenter = FindBackroomsCorridorChunk(brGen, brSettings, endlessZone, claustroZone, brSeed, sb);
            var brCorrChunks = GenerateChunkGrid(brGen, brSettings, brSeed, corrCenter, radius: 3);
            PrepareCorridorDepthShowcase(brCorrChunks, brSettings, brIds, corrCenter, out Vector3 corrCamPos, out Vector3 corrTarget, sb);

            GameObject brCorrRoot = new GameObject("BackroomsCorridorVisualMeshes");
            BuildVisualChunkMeshes(brCorrChunks, brSettings, brCorrRoot.transform, ownedResources, computeBlockLight: true);

            ApplyEnvironmentForCapture(envCtrl, brEnv, sun, brCam, viewDistanceChunks: 3);
            brCam.fieldOfView = 64f;
            var tex4 = CaptureShot(brCam, corrCamPos, corrTarget, "04_Backrooms_CorridorDepth.png", "04. Backrooms Corridor Depth", summaries, sb);
            allPassed &= summaries[summaries.Count - 1].Passed;

            // Keep contact sheet in exact 01..05 order
            capturedTextures.Add(("04 BACKROOMS CORRIDOR DEPTH", tex4));
            capturedTextures.Add(("05 ROBOT_A HERO ANGLE", tex5));

            UnityEngine.Object.DestroyImmediate(brCorrRoot);
            UnityEngine.Object.DestroyImmediate(rigRoot);
            CleanupOwnedMeshes(ownedResources);

            // Build combined 3x2 contact sheet (1920x720)
            BuildContactSheet(capturedTextures, summaries, Path.Combine(OutputDir, "VisualQA_Sheet.png"));
            sb.AppendLine($"[PASS] Combined contact sheet saved to {OutputDir}/VisualQA_Sheet.png");
        }
        catch (Exception ex)
        {
            allPassed = false;
            sb.AppendLine($"[FAIL] Unhandled exception in VisualQACaptureRunner: {ex}");
        }
        finally
        {
            for (int i = 0; i < capturedTextures.Count; i++)
                if (capturedTextures[i].tex != null) UnityEngine.Object.DestroyImmediate(capturedTextures[i].tex);

            CleanupOwnedMeshes(ownedResources);
            VoxelAtlasArrayBuilder.DisposeAll();

            if (createdTempScene && !Application.isBatchMode && !string.IsNullOrEmpty(prevScenePath) && File.Exists(prevScenePath))
            {
                try { EditorSceneManager.OpenScene(prevScenePath, OpenSceneMode.Single); } catch { }
            }

            sw.Stop();
            CultureInfo.CurrentCulture = prevCulture;
        }

        sb.Insert(0, $"=== VISUAL QA GPU SCREENSHOT SUITE ({(allPassed ? "PASS" : "FAIL")}, {sw.ElapsedMilliseconds} ms, GPU={SystemInfo.graphicsDeviceName}) ===\n");
        report = sb.ToString();
        return allPassed;
    }

    // ── Scene & Camera Helpers ───────────────────────────────────────────────

    private static Light CreateSunLight(Transform parent)
    {
        var go = new GameObject("QA_DirectionalLight");
        go.transform.SetParent(parent, false);
        go.transform.rotation = Quaternion.Euler(46f, -35f, 0f);
        var light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.lightmapBakeType = LightmapBakeType.Realtime;
        light.shadows = LightShadows.Soft;
        light.shadowStrength = 0.85f;
        light.intensity = 1.75f;
        light.color = new Color(1f, 0.96f, 0.88f, 1f);
        RenderSettings.sun = light;
        return light;
    }

    private static void CreateGlobalPostVolume(Transform parent, VolumeProfile profile)
    {
        if (profile == null) return;
        var go = new GameObject("QA_GlobalVolume");
        go.transform.SetParent(parent, false);
        var vol = go.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.priority = 10f;
        vol.sharedProfile = profile;
    }

    private static Camera CreateCaptureCamera(Transform parent, string name = "QA_Camera")
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.tag = "MainCamera";
        var cam = go.AddComponent<Camera>();
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 600f;
        cam.allowHDR = true;
        cam.allowMSAA = false;

        var urp = go.AddComponent<UniversalAdditionalCameraData>();
        urp.renderPostProcessing = true;
        urp.dithering = true;
        urp.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
        return cam;
    }

    private static void ApplyEnvironmentForCapture(
        DimensionEnvironmentController envCtrl,
        DimensionEnvironmentProfile profile,
        Light sun,
        Camera cam,
        int viewDistanceChunks)
    {
        if (profile == null) return;
        envCtrl.ApplyEnvironment(profile, immediate: true);

        // Ensure sun + skybox + camera background match exact Play Mode appearance in Edit Mode
        if (sun != null)
        {
            sun.enabled = profile.enableDirectionalLight;
            sun.intensity = profile.directionalLightIntensity;
            sun.color = profile.directionalLightColor;
            if (profile.overrideDirectionalLightRotation)
                sun.transform.rotation = Quaternion.Euler(profile.directionalLightEuler);
            RenderSettings.sun = profile.enableDirectionalLight ? sun : null;
        }

        if (profile.matchCameraBackgroundToFog || profile.skyboxMaterial == null)
        {
            RenderSettings.skybox = null;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = RenderSettings.fogColor;
        }
        else
        {
            RenderSettings.skybox = profile.skyboxMaterial;
            cam.clearFlags = CameraClearFlags.Skybox;
        }

        // Fit linear fog cleanly to the loaded chunk radius so distant chunk edges dissolve smoothly into fog
        float maxDist = viewDistanceChunks * 16f;
        if (profile.enableFog)
        {
            RenderSettings.fog = true;
            if (profile.fogMode == FogMode.Linear)
            {
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogStartDistance = Mathf.Min(profile.linearFogStart, maxDist * 0.15f);
                RenderSettings.fogEndDistance   = Mathf.Min(profile.linearFogEnd, maxDist * 0.68f);
            }
            else if (profile.autoFitFogToViewDistance)
            {
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogStartDistance = maxDist * 0.48f;
                RenderSettings.fogEndDistance   = maxDist * 1.10f;
            }
        }

        // Explicitly bind global fog keywords for synchronous Edit Mode batchmode Camera.Render()
        Shader.DisableKeyword("FOG_LINEAR");
        Shader.DisableKeyword("FOG_EXP");
        Shader.DisableKeyword("FOG_EXP2");
        if (RenderSettings.fog)
        {
            switch (RenderSettings.fogMode)
            {
                case FogMode.Linear:             Shader.EnableKeyword("FOG_LINEAR"); break;
                case FogMode.Exponential:        Shader.EnableKeyword("FOG_EXP");    break;
                case FogMode.ExponentialSquared: Shader.EnableKeyword("FOG_EXP2");   break;
            }
        }

        // Synchronously bake Spherical Harmonics into RenderSettings.ambientProbe so SampleSH(normalWS)
        // matches Play Mode Trilight Overworld fill & Backrooms flat ambient on the very first Camera.Render()!
        // (DynamicGI.UpdateEnvironment() is asynchronous in Edit Mode batchmode and leaves SH black.)
        var sh = new SphericalHarmonicsL2();
        if (profile.useTrilightAmbient)
        {
            Color skyLin = RenderSettings.ambientSkyColor.linear;
            Color eqLin  = RenderSettings.ambientEquatorColor.linear;
            Color gndLin = RenderSettings.ambientGroundColor.linear;
            sh.AddAmbientLight(eqLin * 0.45f);
            sh.AddDirectionalLight(Vector3.up, skyLin, 0.55f);
            sh.AddDirectionalLight(Vector3.down, gndLin, 0.45f);
        }
        else
        {
            sh.AddAmbientLight(RenderSettings.ambientLight.linear);
        }
        RenderSettings.ambientMode = AmbientMode.Custom;
        RenderSettings.ambientProbe = sh;
    }

    private static GameObject SpawnVisualRobot(GameObject prefab, Vector3 pos, Quaternion rot, Color blockLight)
    {
        GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
        var rb = go.GetComponent<Rigidbody>();
        if (rb != null) rb.isKinematic = true;

        var sampler = go.GetComponentInChildren<MicroVoxelEntityLightSampler>(true);
        if (sampler != null)
        {
            sampler.SetLightImmediate(blockLight);
        }
        return go;
    }

    private static Texture2D CaptureShot(
        Camera cam,
        Vector3 camPos,
        Vector3 lookTarget,
        string fileName,
        string title,
        List<ShotSummary> summaries,
        StringBuilder sb)
    {
        cam.transform.position = camPos;
        cam.transform.LookAt(lookTarget, Vector3.up);

        // Use ARGB32 sRGB targetTexture: URP still renders internally in HDR (allowHDR=true) for
        // full Bloom + ACES Tonemapping, then FinalBlit converts Linear -> monitor-accurate sRGB!
        var rt = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        {
            antiAliasing = 1,
            useMipMap = false
        };
        rt.Create();

        RenderTexture prevActive = RenderTexture.active;
        RenderTexture prevTarget = cam.targetTexture;
        Texture2D tex = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, mipChain: false);

        try
        {
            cam.targetTexture = rt;
            // Render twice so URP post-processing/shadow cascades warm cleanly
            cam.Render();
            cam.Render();

            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, ShotWidth, ShotHeight), 0, 0, recalculateMipMaps: false);
            tex.Apply(false, false);
        }
        finally
        {
            cam.targetTexture = prevTarget;
            RenderTexture.active = prevActive;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        // Analyze pixel luminance & magenta error pixels
        Color32[] pixels = tex.GetPixels32();
        double lumaSum = 0.0;
        float maxLuma = 0f;
        int magentaCount = 0;
        int sampleStep = 4;
        int sampled = 0;

        for (int i = 0; i < pixels.Length; i += sampleStep)
        {
            Color32 c = pixels[i];
            float r = c.r / 255f;
            float g = c.g / 255f;
            float b = c.b / 255f;
            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            lumaSum += luma;
            if (luma > maxLuma) maxLuma = luma;
            if (c.r > 235 && c.g < 25 && c.b > 235) magentaCount++;
            sampled++;
        }

        float avgLuma = sampled > 0 ? (float)(lumaSum / sampled) : 0f;
        float magentaRatio = sampled > 0 ? (float)magentaCount / sampled : 0f;
        bool ok = avgLuma > 0.015f && maxLuma > 0.08f && magentaRatio < 0.01f;

        string fullPath = Path.Combine(OutputDir, fileName);
        File.WriteAllBytes(fullPath, tex.EncodeToPNG());

        string note = $"cam=({camPos.x:F1},{camPos.y:F1},{camPos.z:F1})->({lookTarget.x:F1},{lookTarget.y:F1},{lookTarget.z:F1}), avgLuma={avgLuma:F3}, maxLuma={maxLuma:F3}, magenta={magentaRatio * 100f:F2}%";
        summaries.Add(new ShotSummary(fileName, title, avgLuma, maxLuma, ok, note));
        sb.AppendLine($"[{(ok ? "PASS" : "FAIL")}] {title} -> {fullPath} ({note})");
        return tex;
    }

    // ── Exact Burst + MicroVoxel Visual Mesh Builder ─────────────────────────

    private static Dictionary<Vector2Int, VoxelChunkData> GenerateChunkGrid(
        WorldGenerator gen,
        VoxelWorldSettings settings,
        int seed,
        Vector2Int center,
        int radius)
    {
        var dict = new Dictionary<Vector2Int, VoxelChunkData>((radius * 2 + 1) * (radius * 2 + 1));
        for (int dx = -radius; dx <= radius; dx++)
        for (int dz = -radius; dz <= radius; dz++)
        {
            var coord = new Vector2Int(center.x + dx, center.y + dz);
            var data = new VoxelChunkData(coord, settings.chunkWidth, settings.TotalWorldHeight);
            gen.Generate(data, settings, seed);
            dict[coord] = data;
        }
        return dict;
    }

    private static void BuildVisualChunkMeshes(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        Transform parent,
        List<UnityEngine.Object> ownedResources,
        bool computeBlockLight)
    {
        var reg = settings.blockRegistry;
        reg.Initialize();

        // Build exact packed URP materials matching VoxelSubchunkEngine
        Texture srcAtlas = settings.chunkMaterial != null
            ? (settings.chunkMaterial.HasProperty("_BaseMap") ? settings.chunkMaterial.GetTexture("_BaseMap") : settings.chunkMaterial.mainTexture)
            : null;
        Texture2DArray tileArray = VoxelAtlasArrayBuilder.GetOrBuild(srcAtlas, settings.atlasSize);

        Shader chunkShader  = settings.packedChunkShader != null ? settings.packedChunkShader : Shader.Find("Universal Render Pipeline/Voxel/ChunkPacked");
        Shader waterShader  = settings.packedWaterShader != null ? settings.packedWaterShader : Shader.Find("Universal Render Pipeline/Voxel/WaterPacked");
        Shader customShader = settings.microVoxelShader  != null ? settings.microVoxelShader  : Shader.Find("Universal Render Pipeline/Voxel/MicroVoxel");

        Material opaqueMat = new Material(chunkShader) { name = "QA_OpaqueMat" };
        opaqueMat.SetTexture("_TileArray", tileArray);
        opaqueMat.SetColor("_BaseColor", Color.white);
        ownedResources.Add(opaqueMat);

        Material cutoutMat = new Material(chunkShader) { name = "QA_CutoutMat" };
        cutoutMat.SetTexture("_TileArray", tileArray);
        cutoutMat.SetColor("_BaseColor", Color.white);
        cutoutMat.SetFloat("_Cutoff", 0.5f);
        cutoutMat.EnableKeyword("_ALPHATEST_ON");
        cutoutMat.renderQueue = (int)RenderQueue.AlphaTest;
        ownedResources.Add(cutoutMat);

        Material waterMat = new Material(waterShader) { name = "QA_WaterMat" };
        waterMat.SetTexture("_TileArray", tileArray);
        if (settings.waterMaterial != null && settings.waterMaterial.HasProperty("_BaseColor"))
            waterMat.SetColor("_BaseColor", settings.waterMaterial.GetColor("_BaseColor"));
        ownedResources.Add(waterMat);

        Material customMat = new Material(customShader) { name = "QA_CustomMicroVoxelMat" };
        customMat.SetColor("_BaseColor", Color.white);
        ownedResources.Add(customMat);

        var burstMeta = BurstBlockMeta.BakeFromRegistry(reg, settings.atlasSize, Allocator.TempJob);
        var paddedBlocks    = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedRotations = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedR         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedG         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var paddedB         = new NativeArray<byte>(18 * 18 * 18, Allocator.TempJob);
        var outVerts        = new NativeList<VoxelPackedVertex>(4096, Allocator.TempJob);
        var outSolid        = new NativeList<int>(6144, Allocator.TempJob);
        var outWater        = new NativeList<int>(1024, Allocator.TempJob);
        var outCutout       = new NativeList<int>(2048, Allocator.TempJob);
        var outColV         = new NativeList<float3>(64, Allocator.TempJob);
        var outColI         = new NativeList<int>(64, Allocator.TempJob);
        var outSummary      = new NativeReference<SubchunkMeshSummary>(Allocator.TempJob);

        var cVerts    = new List<Vector3>(2048);
        var cNorms    = new List<Vector3>(2048);
        var cCols     = new List<Color32>(2048);
        var cUvs      = new List<Vector2>(2048);
        var cLights   = new List<Vector4>(2048);
        var cIndices  = new List<int>(3072);

        int sections = settings.TotalWorldHeight / 16;
        var customCache = reg.CustomBlockCache;

        try
        {
            foreach (var kvp in chunks)
            {
                Vector2Int coord = kvp.Key;
                VoxelChunkData center = kvp.Value;

                for (int sy = 0; sy < sections; sy++)
                {
                    if (!center.SectionHasBlocks(sy)) continue;

                    FillPaddedSection(chunks, coord, sy, settings, paddedBlocks, paddedRotations, out bool hasRots);
                    bool hasLight = false;
                    if (computeBlockLight && reg.HasEmissiveBlocks)
                    {
                        ComputePaddedBlockLight(chunks, coord, sy, settings, reg, paddedR, paddedG, paddedB);
                        hasLight = true;
                    }

                    outVerts.Clear(); outSolid.Clear(); outWater.Clear(); outCutout.Clear();
                    outColV.Clear(); outColI.Clear();

                    var job = new BurstBinaryGreedyMeshJob
                    {
                        PaddedBlocks     = paddedBlocks,
                        PaddedRotations  = paddedRotations,
                        HasRotations     = hasRots,
                        HasBlockLight    = hasLight,
                        PaddedLightR     = paddedR,
                        PaddedLightG     = paddedG,
                        PaddedLightB     = paddedB,
                        BlockMeta        = burstMeta,
                        WaterHeight      = settings.waterHeight,
                        BuildCollider    = false,
                        DebugOresOnly    = false,
                        OutVertices      = outVerts,
                        OutSolidIndices  = outSolid,
                        OutWaterIndices  = outWater,
                        OutCutoutIndices = outCutout,
                        OutColVertices   = outColV,
                        OutColIndices    = outColI,
                        OutSummary       = outSummary
                    };
                    job.Schedule().Complete();

                    SubchunkMeshSummary sum = outSummary.Value;
                    Vector3 worldOrigin = new Vector3(
                        coord.x * settings.chunkWidth,
                        settings.LocalYToWorld(sy * 16),
                        coord.y * settings.chunkWidth);

                    if (sum.VertexCount > 0 && (sum.SolidIndexCount > 0 || sum.WaterIndexCount > 0 || sum.CutoutIndexCount > 0))
                    {
                        Bounds subBounds = new Bounds(new Vector3(8f, 8f, 8f), new Vector3(16f, 16f, 16f));
                        var mesh = new Mesh { name = $"QA_Sub_{coord.x}_{sy}_{coord.y}" };
                        var mdArr = Mesh.AllocateWritableMeshData(1);
                        VoxelMeshDataUploader.PopulatePackedMeshData(
                            mdArr[0], outVerts.AsArray(), outSolid.AsArray(), outWater.AsArray(), outCutout.AsArray(), subBounds);
                        Mesh.ApplyAndDisposeWritableMeshData(mdArr, mesh,
                            MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds);
                        mesh.bounds = subBounds;
                        ownedResources.Add(mesh);

                        var go = new GameObject(mesh.name);
                        go.transform.SetParent(parent, false);
                        go.transform.position = worldOrigin;
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = mesh.subMeshCount switch
                        {
                            3 => new[] { opaqueMat, waterMat, cutoutMat },
                            2 => new[] { opaqueMat, waterMat },
                            _ => new[] { opaqueMat }
                        };
                        mr.shadowCastingMode = ShadowCastingMode.On;
                        mr.receiveShadows = true;
                    }

                    if (sum.HasCustomBlocks != 0 && customCache != null && customCache.HasAnyCustomBlocks)
                    {
                        customCache.BuildSubchunkCustomGeometry(
                            paddedBlocks, paddedRotations, hasRots, burstMeta,
                            hasLight, paddedR, paddedG, paddedB,
                            buildCollider: false,
                            cVerts, cNorms, cCols, cUvs, cLights, cIndices,
                            outColV, outColI, out Bounds localBounds);

                        if (cVerts.Count > 0 && cIndices.Count > 0)
                        {
                            var cMesh = new Mesh
                            {
                                name = $"QA_Custom_{coord.x}_{sy}_{coord.y}",
                                indexFormat = cVerts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
                            };
                            cMesh.SetVertices(cVerts);
                            cMesh.SetNormals(cNorms);
                            cMesh.SetColors(cCols);
                            cMesh.SetUVs(0, cUvs);
                            cMesh.SetUVs(1, cLights);
                            cMesh.SetTriangles(cIndices, 0, calculateBounds: false);
                            cMesh.bounds = localBounds;
                            ownedResources.Add(cMesh);

                            var cGo = new GameObject(cMesh.name);
                            cGo.transform.SetParent(parent, false);
                            cGo.transform.position = worldOrigin;
                            cGo.AddComponent<MeshFilter>().sharedMesh = cMesh;
                            var mr = cGo.AddComponent<MeshRenderer>();
                            mr.sharedMaterial = customMat;
                            mr.shadowCastingMode = ShadowCastingMode.On;
                            mr.receiveShadows = true;
                        }
                    }
                }
            }
        }
        finally
        {
            burstMeta.Dispose();
            paddedBlocks.Dispose();
            paddedRotations.Dispose();
            paddedR.Dispose();
            paddedG.Dispose();
            paddedB.Dispose();
            outVerts.Dispose();
            outSolid.Dispose();
            outWater.Dispose();
            outCutout.Dispose();
            outColV.Dispose();
            outColI.Dispose();
            outSummary.Dispose();
        }
    }

    private static void FillPaddedSection(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        Vector2Int coord,
        int sy,
        VoxelWorldSettings settings,
        NativeArray<byte> paddedBlocks,
        NativeArray<byte> paddedRotations,
        out bool hasRotations)
    {
        hasRotations = false;
        int w = settings.chunkWidth;
        int h = settings.TotalWorldHeight;
        int ox = coord.x * w;
        int oz = coord.y * w;
        int yBase = sy * 16;

        for (int px = 0; px < 18; px++)
        for (int pz = 0; pz < 18; pz++)
        {
            int wx = ox + px - 1;
            int wz = oz + pz - 1;
            int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
            int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
            chunks.TryGetValue(new Vector2Int(cx, cz), out VoxelChunkData c);
            int lx = wx - cx * w;
            int lz = wz - cz * w;

            for (int py = 0; py < 18; py++)
            {
                int ly = yBase + py - 1;
                int dst = (px * 18 + pz) * 18 + py;
                if (c != null && ly >= 0 && ly < h)
                {
                    byte b = c.GetBlock(lx, ly, lz);
                    paddedBlocks[dst] = b;
                    byte rot = b != 0 ? c.GetBlockRotation(lx, ly, lz) : (byte)0;
                    paddedRotations[dst] = rot;
                    if (rot != 0) hasRotations = true;
                }
                else
                {
                    paddedBlocks[dst] = 0;
                    paddedRotations[dst] = 0;
                }
            }
        }
    }

    private static void ComputePaddedBlockLight(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        Vector2Int coord,
        int sy,
        VoxelWorldSettings settings,
        VoxelBlockRegistry reg,
        NativeArray<byte> outR,
        NativeArray<byte> outG,
        NativeArray<byte> outB)
    {
        int w = settings.chunkWidth;
        int h = settings.TotalWorldHeight;
        int pad = 12;
        int dimXZ = w + pad * 2;
        int total = dimXZ * dimXZ * h;

        byte[] solid = new byte[total];
        byte[] lr = new byte[total];
        byte[] lg = new byte[total];
        byte[] lb = new byte[total];
        bool[] inQ = new bool[total];
        var queue = new Queue<int>(256);

        int ox = coord.x * w - pad;
        int oz = coord.y * w - pad;
        BlockRenderMeta[] meta = reg.FastMetaTable;

        for (int vx = 0; vx < dimXZ; vx++)
        for (int vz = 0; vz < dimXZ; vz++)
        {
            int wx = ox + vx;
            int wz = oz + vz;
            int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
            int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
            if (!chunks.TryGetValue(new Vector2Int(cx, cz), out VoxelChunkData c)) continue;
            int lx = wx - cx * w;
            int lz = wz - cz * w;
            int col = (vx * dimXZ + vz) * h;

            for (int ly = 0; ly < h; ly++)
            {
                byte id = c.GetBlock(lx, ly, lz);
                if (id == 0) continue;
                ref readonly BlockRenderMeta m = ref meta[id];
                int idx = col + ly;
                if (m.IsFullOpaqueCube) solid[idx] = 1;
                if (m.LightEmission > 0 && (m.LightR | m.LightG | m.LightB) != 0)
                {
                    lr[idx] = m.LightR;
                    lg[idx] = m.LightG;
                    lb[idx] = m.LightB;
                    inQ[idx] = true;
                    queue.Enqueue(idx);
                }
            }
        }

        int strideX = dimXZ * h;
        int strideZ = h;
        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            inQ[idx] = false;
            byte cr = lr[idx], cg = lg[idx], cb = lb[idx];
            byte nr = cr > 1 ? (byte)(cr - 1) : (byte)0;
            byte ng = cg > 1 ? (byte)(cg - 1) : (byte)0;
            byte nb = cb > 1 ? (byte)(cb - 1) : (byte)0;
            if ((nr | ng | nb) == 0) continue;

            int vx = idx / strideX;
            int rem = idx - vx * strideX;
            int vz = rem / strideZ;
            int ly = rem - vz * strideZ;

            void Spread(int nIdx)
            {
                if (solid[nIdx] != 0) return;
                bool changed = false;
                if (nr > lr[nIdx]) { lr[nIdx] = nr; changed = true; }
                if (ng > lg[nIdx]) { lg[nIdx] = ng; changed = true; }
                if (nb > lb[nIdx]) { lb[nIdx] = nb; changed = true; }
                if (changed && !inQ[nIdx]) { inQ[nIdx] = true; queue.Enqueue(nIdx); }
            }

            if (vx > 0)         Spread(idx - strideX);
            if (vx < dimXZ - 1) Spread(idx + strideX);
            if (vz > 0)         Spread(idx - strideZ);
            if (vz < dimXZ - 1) Spread(idx + strideZ);
            if (ly > 0)         Spread(idx - 1);
            if (ly < h - 1)     Spread(idx + 1);
        }

        int yBase = sy * 16;
        for (int px = 0; px < 18; px++)
        for (int pz = 0; pz < 18; pz++)
        {
            int vx = pad + px - 1;
            int vz = pad + pz - 1;
            int col = (vx * dimXZ + vz) * h;
            for (int py = 0; py < 18; py++)
            {
                int ly = yBase + py - 1;
                int dst = (px * 18 + pz) * 18 + py;
                if (ly >= 0 && ly < h)
                {
                    outR[dst] = lr[col + ly];
                    outG[dst] = lg[col + ly];
                    outB[dst] = lb[col + ly];
                }
                else
                {
                    outR[dst] = 0; outG[dst] = 0; outB[dst] = 0;
                }
            }
        }
    }

    // ── Dynamic Block ID Resolution ──────────────────────────────────────────

    private struct OverworldBlockIds
    {
        public byte Dirt, Grass, Water;
        public byte LogOak, LogPine, LogBirch;
        public byte LeavesOak, LeavesPine, LeavesBirch;

        public bool IsLog(byte id)  => id != 0 && (id == LogOak || id == LogPine || id == LogBirch);
        public bool IsLeaf(byte id) => id != 0 && (id == LeavesOak || id == LeavesPine || id == LeavesBirch);
    }

    private struct BackroomsBlockIds
    {
        public byte DeskL, DeskR, Chair, Cabinet, Cooler, Divider, ExitSign, RetroPC, DeskLamp;
        public byte PaperScattered, PaperSingle, PaperTwo, PaperCrumpled;

        public bool IsDesk(byte id)      => id != 0 && (id == DeskL || id == DeskR);
        public bool IsFurniture(byte id) => id != 0 && (id == DeskL || id == DeskR || id == Chair || id == Cabinet || id == Cooler || id == Divider);
        public bool IsClutter(byte id)   => id != 0 && (id == PaperScattered || id == PaperSingle || id == PaperTwo || id == PaperCrumpled);
        public bool IsDeskTop(byte id)   => id != 0 && (id == RetroPC || id == DeskLamp);
    }

    private static byte FindBlockIdByAssetName(VoxelBlockRegistry reg, string assetName, byte fallback)
    {
        if (reg == null) return fallback;
        for (int id = 1; id < 256; id++)
        {
            var b = reg.GetBlock((byte)id);
            if (b != null && string.Equals(b.name, assetName, StringComparison.OrdinalIgnoreCase))
                return b.blockId;
        }
        return fallback;
    }

    private static OverworldBlockIds ResolveOverworldBlockIds(VoxelBlockRegistry reg)
    {
        return new OverworldBlockIds
        {
            Dirt        = FindBlockIdByAssetName(reg, "Dirt", 2),
            Grass       = FindBlockIdByAssetName(reg, "Grass", 3),
            Water       = FindBlockIdByAssetName(reg, "Water", 5),
            LogOak      = FindBlockIdByAssetName(reg, "Log", 7),
            LogPine     = FindBlockIdByAssetName(reg, "Log_Pine", 16),
            LogBirch    = FindBlockIdByAssetName(reg, "Log_Birch", 18),
            LeavesOak   = FindBlockIdByAssetName(reg, "Leaves", 8),
            LeavesPine  = FindBlockIdByAssetName(reg, "Leaves_Pine", 17),
            LeavesBirch = FindBlockIdByAssetName(reg, "Leaves_Birch", 19),
        };
    }

    private static BackroomsBlockIds ResolveBackroomsBlockIds(VoxelBlockRegistry reg)
    {
        return new BackroomsBlockIds
        {
            Chair          = FindBlockIdByAssetName(reg, "Backrooms_OfficeChair", 64),
            Cabinet        = FindBlockIdByAssetName(reg, "Backrooms_FilingCabinet", 65),
            Cooler         = FindBlockIdByAssetName(reg, "Backrooms_WaterCooler", 66),
            ExitSign       = FindBlockIdByAssetName(reg, "Backrooms_ExitSign", 67),
            Divider        = FindBlockIdByAssetName(reg, "Backrooms_CubicleDivider", 69),
            DeskL          = FindBlockIdByAssetName(reg, "Backrooms_OfficeDesk_x0_y0_z0", 70),
            DeskR          = FindBlockIdByAssetName(reg, "Backrooms_OfficeDesk_x1_y0_z0", 71),
            RetroPC        = FindBlockIdByAssetName(reg, "Backrooms_RetroPC", 72),
            DeskLamp       = FindBlockIdByAssetName(reg, "Backrooms_DeskLamp", 73),
            PaperScattered = FindBlockIdByAssetName(reg, "Backrooms_ScatteredPapers", 83),
            PaperSingle    = FindBlockIdByAssetName(reg, "Backrooms_SinglePaperSheet", 84),
            PaperTwo       = FindBlockIdByAssetName(reg, "Backrooms_TwoLoosePapers", 85),
            PaperCrumpled  = FindBlockIdByAssetName(reg, "Backrooms_CrumpledPapers", 86),
        };
    }

    // ── Shot Framing & Scene Scouting ────────────────────────────────────────

    private static Vector2Int FindScenicOverworldChunk(
        OverworldGenerator gen,
        VoxelWorldSettings settings,
        OverworldBlockIds ids,
        int seed,
        StringBuilder sb)
    {
        // Phase 1: Fast O(1) climate & surface height scout across 120x120 chunks to find forested shoreline candidates
        var candidates = new List<(Vector2Int coord, int preScore)>(32);
        int cw = settings.chunkWidth;

        for (int cx = -60; cx <= 60; cx += 2)
        for (int cz = -60; cz <= 60; cz += 2)
        {
            int wx = cx * cw + 8;
            int wz = cz * cw + 8;
            var biome = gen.GetBiome(wx, wz, seed);
            if (biome == null) continue;
            string bName = biome.name ?? "";
            bool isForest = bName.IndexOf("Forest", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            bName.IndexOf("Taiga", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            bName.IndexOf("Woods", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            bName.IndexOf("Jungle", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isForest) continue;

            int surfY = gen.GetSurfaceY(wx, wz, seed, settings);
            if (surfY <= settings.seaLevel + 1 || surfY > settings.seaLevel + 35) continue;

            // Check nearby chunks (2..4 chunks away) for ocean/river water shoreline
            int waterNeighbors = 0;
            int[] dirs = { -48, -32, 32, 48 };
            for (int i = 0; i < dirs.Length; i++)
            {
                if (gen.GetSurfaceY(wx + dirs[i], wz, seed, settings) <= settings.seaLevel) waterNeighbors++;
                if (gen.GetSurfaceY(wx, wz + dirs[i], seed, settings) <= settings.seaLevel) waterNeighbors++;
            }

            int preScore = 100 + waterNeighbors * 45 + (bName.IndexOf("Forest", StringComparison.OrdinalIgnoreCase) >= 0 ? 30 : 0);
            candidates.Add((new Vector2Int(cx, cz), preScore));
        }

        candidates.Sort((a, b) => b.preScore.CompareTo(a.preScore));

        // Phase 2: Generate up to 16 best candidates and scan ALL 16x16 columns for real trees & shoreline
        Vector2Int best = Vector2Int.zero;
        int bestScore = -1;
        int bestLogs = 0, bestLeaves = 0, bestWater = 0;
        int limit = Mathf.Min(candidates.Count, 18);

        for (int i = 0; i < limit; i++)
        {
            Vector2Int c = candidates[i].coord;
            var data = new VoxelChunkData(c, cw, settings.TotalWorldHeight);
            gen.Generate(data, settings, seed);

            int logs = 0, leaves = 0, water = 0, grass = 0;
            for (int lx = 0; lx < cw; lx++)
            for (int lz = 0; lz < cw; lz++)
            for (int ly = 0; ly < data.Height; ly++)
            {
                byte id = data.GetBlock(lx, ly, lz);
                if (id == 0) continue;
                if (ids.IsLog(id)) logs++;
                else if (ids.IsLeaf(id)) leaves++;
                else if (id == ids.Water) water++;
                else if (id == ids.Grass) grass++;
            }

            int score = candidates[i].preScore + (logs > 0 ? 400 : 0) + Mathf.Min(logs, 30) * 10 + Mathf.Min(leaves, 250) * 2 + (water > 0 ? 250 : 0) + Mathf.Min(grass, 100);
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
                bestLogs = logs;
                bestLeaves = leaves;
                bestWater = water;
                if (logs >= 8 && leaves >= 80 && candidates[i].preScore >= 190)
                    break;
            }
        }

        var chosenBiome = gen.GetBiome(best.x * cw + 8, best.y * cw + 8, seed);
        sb.AppendLine($"[QA-Scout] Overworld chunk={best} (seed={seed}, biome={(chosenBiome != null ? chosenBiome.name : "null")}, logs={bestLogs}, leaves={bestLeaves}, water={bestWater}, candidates={candidates.Count})");
        return best;
    }

    private static void FindOverworldVistaPose(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        OverworldBlockIds ids,
        Vector2Int center,
        out Vector3 camPos,
        out Vector3 lookTarget)
    {
        int cx = center.x * settings.chunkWidth + 8;
        int cz = center.y * settings.chunkWidth + 8;

        // Pick a scenic look direction toward the richest cluster of trees + shoreline water inside the 11x11 grid
        Vector2 bestDir = new Vector2(1f, 1f).normalized;
        int bestDirScore = -1;
        Vector2[] testDirs =
        {
            new( 1f,  0f), new(-1f,  0f), new( 0f,  1f), new( 0f, -1f),
            new( 0.707f,  0.707f), new(-0.707f,  0.707f), new( 0.707f, -0.707f), new(-0.707f, -0.707f)
        };

        for (int d = 0; d < testDirs.Length; d++)
        {
            int trees = 0, water = 0;
            for (int dist = 12; dist <= 64; dist += 4)
            for (int lat = -20; lat <= 20; lat += 4)
            {
                int wx = cx + Mathf.RoundToInt(testDirs[d].x * dist - testDirs[d].y * lat);
                int wz = cz + Mathf.RoundToInt(testDirs[d].y * dist + testDirs[d].x * lat);
                int sy = FindSurfaceY(chunks, settings, ids, wx, wz);
                byte top = GetBlock(chunks, settings, wx, sy, wz);
                if (top == ids.Water) water++;
                // Check tree canopy above ground
                for (int dy = 2; dy <= 10; dy += 2)
                {
                    byte b = GetBlock(chunks, settings, wx, sy + dy, wz);
                    if (ids.IsLeaf(b) || ids.IsLog(b)) { trees++; break; }
                }
            }
            int score = trees * 6 + Mathf.Min(water, 40) * 5 + (trees > 0 && water > 0 ? 120 : 0);
            if (score > bestDirScore)
            {
                bestDirScore = score;
                bestDir = testDirs[d];
            }
        }

        int camX = cx - Mathf.RoundToInt(bestDir.x * 26f);
        int camZ = cz - Mathf.RoundToInt(bestDir.y * 26f);
        int camY = FindSurfaceY(chunks, settings, ids, camX, camZ);
        int centerY = FindSurfaceY(chunks, settings, ids, cx, cz);
        int targetX = cx + Mathf.RoundToInt(bestDir.x * 28f);
        int targetZ = cz + Mathf.RoundToInt(bestDir.y * 28f);
        int targetY = FindSurfaceY(chunks, settings, ids, targetX, targetZ);

        int highestNearCam = Mathf.Max(camY, centerY);
        camPos = new Vector3(camX + 0.5f, highestNearCam + 18.5f, camZ + 0.5f);
        lookTarget = new Vector3(targetX + 0.5f, Mathf.Max(targetY, settings.seaLevel) + 2.0f, targetZ + 0.5f);
    }

    private static void FindTreeShadowShotPose(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        OverworldBlockIds ids,
        Vector2Int center,
        out Vector3 robotPos,
        out Vector3 camPos,
        out Vector3 lookTarget)
    {
        int ox = center.x * settings.chunkWidth;
        int oz = center.y * settings.chunkWidth;

        // Locate a real tree trunk standing on grass/dirt with overhead leaves and clear unobstructed robot + camera framing
        for (int dx = -44; dx <= 60; dx++)
        for (int dz = -44; dz <= 60; dz++)
        {
            int wx = ox + dx;
            int wz = oz + dz;
            for (int wy = settings.seaLevel + 1; wy < settings.seaLevel + 70; wy++)
            {
                byte id = GetBlock(chunks, settings, wx, wy, wz);
                if (!ids.IsLog(id)) continue;
                byte below = GetBlock(chunks, settings, wx, wy - 1, wz);
                if (below != ids.Dirt && below != ids.Grass) continue;

                // Verify canopy leaves overhead
                int canopyCount = 0;
                for (int dy = 2; dy <= 10; dy++)
                for (int lx = -2; lx <= 2; lx++)
                for (int lz = -2; lz <= 2; lz++)
                {
                    if (ids.IsLeaf(GetBlock(chunks, settings, wx + lx, wy + dy, wz + lz))) canopyCount++;
                }
                if (canopyCount < 6) continue;

                // Try adjacent ground cells around the trunk so Robot_A sits on flat grass right under the dappled shadow
                Vector2Int[] robotOffsets = { new(2, 1), new(-2, 1), new(1, 2), new(-1, -2), new(2, -1) };
                for (int r = 0; r < robotOffsets.Length; r++)
                {
                    int rx = wx + robotOffsets[r].x;
                    int rz = wz + robotOffsets[r].y;
                    int ry = FindSurfaceY(chunks, settings, ids, rx, rz);
                    if (Mathf.Abs(ry - (wy - 1)) > 1) continue;
                    byte ground = GetBlock(chunks, settings, rx, ry, rz);
                    if (ground != ids.Grass && ground != ids.Dirt) continue;
                    if (GetBlock(chunks, settings, rx, ry + 1, rz) != 0 || GetBlock(chunks, settings, rx, ry + 2, rz) != 0) continue;

                    // Try close 3/4 ground-level camera angles on the SAME flat terrace ensuring zero hills/blocks hide Robot_A OR the trunk
                    Vector2Int[] camOffsets = { new(4, -3), new(-4, -3), new(4, 3), new(-4, 3), new(3, -4), new(-3, -4), new(3, 4), new(-3, 4) };
                    for (int c = 0; c < camOffsets.Length; c++)
                    {
                        int camWx = rx + camOffsets[c].x;
                        int camWz = rz + camOffsets[c].y;
                        int camGround = FindSurfaceY(chunks, settings, ids, camWx, camWz);
                        if (camGround > ry || camGround < ry - 1) continue;
                        int camEyeY = ry + 2;
                        if (GetBlock(chunks, settings, camWx, ry + 1, camWz) != 0) continue;
                        if (GetBlock(chunks, settings, camWx, camEyeY, camWz) != 0) continue;
                        if (!HasClearFatRay(chunks, settings, new Vector3(camWx + 0.5f, ry + 1.55f, camWz + 0.5f), new Vector3(rx + 0.5f, ry + 1.45f, rz + 0.5f), 0.38f)) continue;
                        if (!HasClearFatRay(chunks, settings, new Vector3(camWx + 0.5f, ry + 1.85f, camWz + 0.5f), new Vector3(wx + 0.5f, wy + 1.5f, wz + 0.5f), 0.25f)) continue;

                        robotPos   = new Vector3(rx + 0.5f, ry + 1f, rz + 0.5f);
                        camPos     = new Vector3(camWx + 0.5f, ry + 2.05f, camWz + 0.5f);
                        lookTarget = new Vector3(Mathf.Lerp(rx + 0.5f, wx + 0.5f, 0.35f), ry + 1.65f, Mathf.Lerp(rz + 0.5f, wz + 0.5f, 0.35f));
                        return;
                    }
                }
            }
        }

        int fy = FindSurfaceY(chunks, settings, ids, ox + 8, oz + 8);
        robotPos   = new Vector3(ox + 8.5f, fy + 1f, oz + 8.5f);
        camPos     = robotPos + new Vector3(4.0f, 1.6f, -4.0f);
        lookTarget = robotPos + new Vector3(0f, 0.7f, 0f);
    }

    private static Vector2Int FindBackroomsOfficeChunk(
        BackroomsGenerator gen,
        VoxelWorldSettings settings,
        BackroomsZoneProfile officeZone,
        BackroomsBlockIds ids,
        int seed,
        StringBuilder sb)
    {
        int cw = settings.chunkWidth;
        Vector2Int best = Vector2Int.zero;
        int bestFurnishedScore = -1;
        int bestDesks = 0, bestChairs = 0, bestCabinets = 0, bestLamps = 0, officeMatches = 0;

        for (int cx = -24; cx <= 24; cx++)
        for (int cz = -24; cz <= 24; cz++)
        {
            int wx0 = cx * cw;
            int wz0 = cz * cw;
            var zCenter = gen.GetZoneAt(wx0 + 8, wz0 + 8, seed);
            bool isOffice = (officeZone != null && zCenter == officeZone) ||
                            (zCenter != null && zCenter.layout is OfficeCubicleLayout);
            if (!isOffice) continue;

            // Require full chunk interior to be inside the office zone (matching BackroomsOfficeAudit)
            if (gen.GetZoneAt(wx0, wz0, seed) != zCenter ||
                gen.GetZoneAt(wx0 + 15, wz0 + 15, seed) != zCenter ||
                gen.GetZoneAt(wx0, wz0 + 15, seed) != zCenter ||
                gen.GetZoneAt(wx0 + 15, wz0, seed) != zCenter)
                continue;

            officeMatches++;
            var coord = new Vector2Int(cx, cz);
            var data = new VoxelChunkData(coord, cw, settings.TotalWorldHeight);
            gen.Generate(data, settings, seed);

            int lyFloor = settings.WorldYToLocal(2);
            int lyTop   = settings.WorldYToLocal(3);
            int desks = 0, chairs = 0, cabinets = 0, dividers = 0, lamps = 0;
            for (int lx = 0; lx < cw; lx++)
            for (int lz = 0; lz < cw; lz++)
            {
                byte b = data.GetBlock(lx, lyFloor, lz);
                if (ids.IsDesk(b)) desks++;
                else if (b == ids.Chair) chairs++;
                else if (b == ids.Cabinet || b == ids.Cooler) cabinets++;
                else if (b == ids.Divider) dividers++;

                byte t = data.GetBlock(lx, lyTop, lz);
                if (ids.IsDeskTop(t)) lamps++;
            }

            int score = desks * 12 + chairs * 5 + cabinets * 5 + dividers * 2 + lamps * 18;
            if (score > bestFurnishedScore)
            {
                bestFurnishedScore = score;
                best = coord;
                bestDesks = desks;
                bestChairs = chairs;
                bestCabinets = cabinets;
                bestLamps = lamps;
                if (desks >= 8 && chairs >= 2 && lamps >= 2)
                    break;
            }
            if (officeMatches >= 32 && bestDesks >= 4)
                break;
        }

        sb.AppendLine($"[QA-Scout] Backrooms Office chunk={best} (matches={officeMatches}, desks={bestDesks}, chairs={bestChairs}, cabinets={bestCabinets}, pcs/lamps={bestLamps})");
        return best;
    }

    private static Vector2Int FindBackroomsCorridorChunk(
        BackroomsGenerator gen,
        VoxelWorldSettings settings,
        BackroomsZoneProfile endlessZone,
        BackroomsZoneProfile claustroZone,
        int seed,
        StringBuilder sb)
    {
        int cw = settings.chunkWidth;
        Vector2Int best = Vector2Int.zero;
        int bestWallDensity = -1;
        int checkedChunks = 0;

        for (int cx = -24; cx <= 24; cx++)
        for (int cz = -24; cz <= 24; cz++)
        {
            int wx0 = cx * cw;
            int wz0 = cz * cw;
            var z = gen.GetZoneAt(wx0 + 8, wz0 + 8, seed);
            bool isCorr = (endlessZone != null && z == endlessZone) ||
                          (claustroZone != null && z == claustroZone) ||
                          (z != null && z.layout is CorridorMazeLayout);
            if (!isCorr) continue;

            if (gen.GetZoneAt(wx0, wz0, seed) != z ||
                gen.GetZoneAt(wx0 + 15, wz0 + 15, seed) != z)
                continue;

            checkedChunks++;
            var coord = new Vector2Int(cx, cz);
            var data = new VoxelChunkData(coord, cw, settings.TotalWorldHeight);
            gen.Generate(data, settings, seed);

            int lyFloor = settings.WorldYToLocal(2);
            int walls = 0, air = 0;
            for (int lx = 0; lx < cw; lx++)
            for (int lz = 0; lz < cw; lz++)
            {
                byte b = data.GetBlock(lx, lyFloor, lz);
                if (b == 0) air++;
                else if (settings.blockRegistry.IsSolid(b)) walls++;
            }

            // Ideal corridor chunk has 30%..65% solid wallpaper walls framing narrow walkways
            int densityScore = (walls >= 65 && air >= 70) ? (walls * 2 + air) : walls;
            if (densityScore > bestWallDensity)
            {
                bestWallDensity = densityScore;
                best = coord;
                if (walls >= 95 && air >= 95)
                    break;
            }
            if (checkedChunks >= 24 && bestWallDensity >= 180)
                break;
        }

        var chosenZ = gen.GetZoneAt(best.x * cw + 8, best.y * cw + 8, seed);
        sb.AppendLine($"[QA-Scout] Backrooms Corridor chunk={best} (zone={(chosenZ != null ? chosenZ.name : "null")}, checked={checkedChunks}, score={bestWallDensity})");
        return best;
    }

    private static void PrepareOfficeSuiteShowcase(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        BackroomsBlockIds ids,
        Vector2Int center,
        out Vector3 camPos,
        out Vector3 lookTarget,
        out Vector3 heroRobotPos,
        StringBuilder sb)
    {
        int minWx = (center.x - 1) * 16;
        int minWz = (center.y - 1) * 16;
        int maxWx = (center.x + 2) * 16 - 1;
        int maxWz = (center.y + 2) * 16 - 1;

        Vector3Int bestDesk = new Vector3Int(center.x * 16 + 8, 2, center.y * 16 + 8);
        bool foundDesk = false;
        int bestScore = -1;

        for (int wx = minWx + 4; wx <= maxWx - 4; wx++)
        for (int wz = minWz + 4; wz <= maxWz - 4; wz++)
        {
            byte b = GetBlock(chunks, settings, wx, 2, wz);
            if (!ids.IsDesk(b)) continue;

            int score = 0;
            for (int dx = -4; dx <= 4; dx++)
            for (int dz = -4; dz <= 4; dz++)
            {
                byte nb = GetBlock(chunks, settings, wx + dx, 2, wz + dz);
                if (ids.IsFurniture(nb)) score += 4;
                if (ids.IsClutter(nb)) score += 2;
                byte top = GetBlock(chunks, settings, wx + dx, 3, wz + dz);
                if (ids.IsDeskTop(top)) score += 14;
                if (nb == 0) score += 1;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestDesk = new Vector3Int(wx, 2, wz);
                foundDesk = true;
            }
        }

        // Guarantee a glowing DeskLamp + RetroPC on real desk halves (never floating in midair!)
        if (foundDesk)
        {
            if (GetBlock(chunks, settings, bestDesk.x, 3, bestDesk.z) == 0)
                SetBlock(chunks, settings, bestDesk.x, 3, bestDesk.z, ids.DeskLamp, 0);

            Vector2Int[] adj = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };
            for (int i = 0; i < adj.Length; i++)
            {
                int ax = bestDesk.x + adj[i].x;
                int az = bestDesk.z + adj[i].y;
                if (ids.IsDesk(GetBlock(chunks, settings, ax, 2, az)) &&
                    GetBlock(chunks, settings, ax, 3, az) == 0)
                {
                    SetBlock(chunks, settings, ax, 3, az, ids.RetroPC, 0);
                    break;
                }
            }
        }

        // Pick clearest eye-level camera cell 3.5-5.5 blocks away from bestDesk with maximum visible furniture
        Vector3 bestCam = new Vector3(bestDesk.x + 3.5f, 3.6f, bestDesk.z + 3.5f);
        int bestCamScore = -1;
        Vector3 bestHero = new Vector3(bestDesk.x + 1.5f, 2f, bestDesk.z + 1.5f);

        for (int dx = -6; dx <= 6; dx++)
        for (int dz = -6; dz <= 6; dz++)
        {
            int distSq = dx * dx + dz * dz;
            if (distSq < 10 || distSq > 32) continue;
            int wx = bestDesk.x + dx;
            int wz = bestDesk.z + dz;
            if (GetBlock(chunks, settings, wx, 2, wz) != 0 || GetBlock(chunks, settings, wx, 3, wz) != 0) continue;
            if (!HasClearLineOfSight(chunks, settings, wx, wz, bestDesk.x, bestDesk.z, y: 3)) continue;

            // Bonus if wall encloses the far side behind bestDesk so camera looks INTO the room, never out into empty void
            int farX = bestDesk.x - dx;
            int farZ = bestDesk.z - dz;
            int enclosureBonus = HasWallBehind(chunks, settings, bestDesk.x, bestDesk.z, farX, farZ) ? 40 : 0;

            int camScore = distSq + enclosureBonus;
            if (camScore > bestCamScore)
            {
                bestCamScore = camScore;
                bestCam = new Vector3(wx + 0.5f, 3.55f, wz + 0.5f);
            }
        }

        // Find a clean open cell near bestDesk for Robot_A hero shot (requiring open 3x3 clearance on at least one quadrant)
        int bestHeroClearance = -1;
        for (int dx = -4; dx <= 4; dx++)
        for (int dz = -4; dz <= 4; dz++)
        {
            if (dx * dx + dz * dz < 4) continue;
            int wx = bestDesk.x + dx;
            int wz = bestDesk.z + dz;
            if (GetBlock(chunks, settings, wx, 1, wz) == 0) continue;
            if (GetBlock(chunks, settings, wx, 2, wz) != 0 || GetBlock(chunks, settings, wx, 3, wz) != 0) continue;

            int openNeighbors = 0;
            for (int nx = -1; nx <= 1; nx++)
            for (int nz = -1; nz <= 1; nz++)
            {
                if (nx == 0 && nz == 0) continue;
                if (GetBlock(chunks, settings, wx + nx, 2, wz + nz) == 0 &&
                    GetBlock(chunks, settings, wx + nx, 3, wz + nz) == 0)
                    openNeighbors++;
            }

            if (openNeighbors > bestHeroClearance)
            {
                bestHeroClearance = openNeighbors;
                bestHero = new Vector3(wx + 0.5f, 2f, wz + 0.5f);
                if (openNeighbors >= 8) break;
            }
        }

        sb.AppendLine($"[QA-Scout] Office Showcase foundDesk={foundDesk} bestDesk={bestDesk} cam={bestCam} hero={bestHero}");
        camPos = bestCam;
        lookTarget = new Vector3(bestDesk.x + 0.5f, 2.75f, bestDesk.z + 0.5f);
        heroRobotPos = bestHero;
    }

    private static bool HasWallBehind(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        int startX, int startZ, int endX, int endZ)
    {
        float dx = endX - startX;
        float dz = endZ - startZ;
        float len = Mathf.Sqrt(dx * dx + dz * dz);
        if (len < 0.01f) return false;
        dx /= len;
        dz /= len;

        for (int step = 2; step <= 18; step++)
        {
            int wx = Mathf.RoundToInt(startX + dx * step);
            int wz = Mathf.RoundToInt(startZ + dz * step);
            byte b = GetBlock(chunks, settings, wx, 3, wz);
            if (b != 0 && settings.blockRegistry.IsSolid(b))
                return true;
        }
        return false;
    }

    private static bool HasClearFatRay(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        Vector3 from,
        Vector3 to,
        float sideRadius)
    {
        Vector3 delta = to - from;
        float dist = delta.magnitude;
        if (dist < 0.05f) return true;
        Vector3 dir = delta / dist;
        Vector3 side = new Vector3(-dir.z, 0f, dir.x).normalized * sideRadius;

        int samples = Mathf.Max(6, Mathf.CeilToInt(dist * 3f));
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)samples;
            Vector3 p = Vector3.Lerp(from, to, t);
            Vector3[] probes = { p, p + side, p - side };
            for (int k = 0; k < probes.Length; k++)
            {
                int wx = Mathf.FloorToInt(probes[k].x);
                int wy = Mathf.FloorToInt(probes[k].y);
                int wz = Mathf.FloorToInt(probes[k].z);
                byte b = GetBlock(chunks, settings, wx, wy, wz);
                if (b != 0) return false;
            }
        }
        return true;
    }

    private static Vector3 PickClearHeroCameraOffset(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        Vector3 robotPos)
    {
        Vector3[] offsets =
        {
            new(-1.35f, 1.05f, -1.45f),
            new( 1.35f, 1.05f, -1.45f),
            new( 1.35f, 1.05f,  1.45f),
            new(-1.35f, 1.05f,  1.45f),
            new( 0.00f, 1.02f, -1.75f),
            new( 1.75f, 1.02f,  0.00f),
            new(-1.75f, 1.02f,  0.00f),
            new( 0.00f, 1.02f,  1.75f)
        };

        Vector3 best = robotPos + new Vector3(-1.2f, 1.02f, -1.2f);
        int bestScore = -1;
        Vector3 robotChest = robotPos + new Vector3(0f, 0.55f, 0f);

        for (int i = 0; i < offsets.Length; i++)
        {
            Vector3 c = robotPos + offsets[i];
            int cx = Mathf.FloorToInt(c.x);
            int cy = Mathf.FloorToInt(c.y);
            int cz = Mathf.FloorToInt(c.z);
            if (GetBlock(chunks, settings, cx, cy, cz) != 0 ||
                GetBlock(chunks, settings, cx, 2, cz) != 0)
                continue;

            // Ensure a wide 0.45m clear cone from camera to Robot_A so no desk leg or chair clips the foreground!
            if (!HasClearFatRay(chunks, settings, c, robotChest, 0.45f))
                continue;

            int score = 10;
            int rx = Mathf.FloorToInt(robotPos.x);
            int rz = Mathf.FloorToInt(robotPos.z);
            if (HasWallBehind(chunks, settings, rx, rz, rx * 2 - cx, rz * 2 - cz))
                score += 50;

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        return best;
    }

    private static void PrepareCorridorDepthShowcase(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        BackroomsBlockIds ids,
        Vector2Int center,
        out Vector3 camPos,
        out Vector3 lookTarget,
        StringBuilder sb)
    {
        int minWx = (center.x - 1) * 16;
        int minWz = (center.y - 1) * 16;
        int maxWx = (center.x + 2) * 16 - 1;
        int maxWz = (center.y + 2) * 16 - 1;

        Vector3Int bestStart = new Vector3Int(center.x * 16 + 4, 2, center.y * 16 + 4);
        Vector3Int bestDir   = new Vector3Int(1, 0, 0);
        int bestRun = 0;
        int bestWalled = 0;
        int bestWallScore = -1;

        Vector3Int[] dirs = { new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1) };
        for (int wx = minWx + 2; wx <= maxWx - 2; wx++)
        for (int wz = minWz + 2; wz <= maxWz - 2; wz++)
        {
            if (GetBlock(chunks, settings, wx, 2, wz) != 0 || GetBlock(chunks, settings, wx, 3, wz) != 0) continue;
            for (int d = 0; d < dirs.Length; d++)
            {
                int sideX = dirs[d].z;
                int sideZ = dirs[d].x;
                int run = 0;
                int walledSteps = 0;
                int tightWalledSteps = 0;
                while (run < 28)
                {
                    int nx = wx + dirs[d].x * run;
                    int nz = wz + dirs[d].z * run;
                    if (GetBlock(chunks, settings, nx, 2, nz) != 0 || GetBlock(chunks, settings, nx, 3, nz) != 0) break;

                    bool wallL1 = GetBlock(chunks, settings, nx + sideX, 3, nz + sideZ) != 0;
                    bool wallL2 = wallL1 || GetBlock(chunks, settings, nx + sideX * 2, 3, nz + sideZ * 2) != 0;
                    bool wallR1 = GetBlock(chunks, settings, nx - sideX, 3, nz - sideZ) != 0;
                    bool wallR2 = wallR1 || GetBlock(chunks, settings, nx - sideX * 2, 3, nz - sideZ * 2) != 0;

                    if (wallL2 && wallR2) walledSteps++;
                    if (wallL1 && wallR1) tightWalledSteps++;
                    run++;
                }

                // Prefer a genuinely walled corridor (wallpaper framing BOTH sides) with a visible far wall or deep fog recession
                int score = (run >= 10 && walledSteps >= 6) ? (walledSteps * 5 + tightWalledSteps * 3 + run * 2) : (walledSteps * 2 + run);
                if (score > bestWallScore)
                {
                    bestWallScore = score;
                    bestRun = run;
                    bestWalled = walledSteps;
                    bestStart = new Vector3Int(wx, 2, wz);
                    bestDir = dirs[d];
                }
            }
        }

        // Place an ExitSign at ceiling height partway down the corridor
        int signDist = Mathf.Clamp(bestRun / 2, 4, 8);
        int sx = bestStart.x + bestDir.x * signDist;
        int sz = bestStart.z + bestDir.z * signDist;
        byte rotY = bestDir.x != 0 ? (byte)1 : (byte)0;
        if (GetBlock(chunks, settings, sx, 4, sz) == 0)
            SetBlock(chunks, settings, sx, 4, sz, ids.ExitSign, rotY);

        sb.AppendLine($"[QA-Scout] Corridor Showcase start={bestStart} dir={bestDir} run={bestRun} walledSteps={bestWalled} score={bestWallScore}");
        camPos = new Vector3(bestStart.x + 0.5f, 3.55f, bestStart.z + 0.5f);
        lookTarget = new Vector3(
            bestStart.x + bestDir.x * Mathf.Max(8, bestRun - 1) + 0.5f,
            3.35f,
            bestStart.z + bestDir.z * Mathf.Max(8, bestRun - 1) + 0.5f);
    }

    private static bool HasClearLineOfSight(
        Dictionary<Vector2Int, VoxelChunkData> chunks,
        VoxelWorldSettings settings,
        int x0, int z0, int x1, int z1, int y)
    {
        int steps = Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(z1 - z0));
        for (int i = 1; i < steps; i++)
        {
            float t = i / (float)steps;
            int wx = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
            int wz = Mathf.RoundToInt(Mathf.Lerp(z0, z1, t));
            byte b = GetBlock(chunks, settings, wx, y, wz);
            if (b != 0 && b != 72 && b != 73) return false;
        }
        return true;
    }

    private static int FindSurfaceY(Dictionary<Vector2Int, VoxelChunkData> chunks, VoxelWorldSettings settings, OverworldBlockIds ids, int wx, int wz)
    {
        for (int wy = settings.maxHeight - 1; wy >= settings.minHeight; wy--)
        {
            byte id = GetBlock(chunks, settings, wx, wy, wz);
            if (id != 0 && (settings.blockRegistry.IsSolid(id) || id == ids.Water) && !ids.IsLeaf(id) && !ids.IsLog(id))
                return wy;
        }
        return settings.seaLevel;
    }

    private static byte GetBlock(Dictionary<Vector2Int, VoxelChunkData> chunks, VoxelWorldSettings settings, int wx, int wy, int wz)
    {
        int w = settings.chunkWidth;
        int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
        int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
        if (!chunks.TryGetValue(new Vector2Int(cx, cz), out VoxelChunkData c)) return 0;
        int lx = wx - c.WorldOriginX;
        int ly = settings.WorldYToLocal(wy);
        int lz = wz - c.WorldOriginZ;
        return c.IsInBounds(lx, ly, lz) ? c.GetBlock(lx, ly, lz) : (byte)0;
    }

    private static void SetBlock(Dictionary<Vector2Int, VoxelChunkData> chunks, VoxelWorldSettings settings, int wx, int wy, int wz, byte id, byte rotY)
    {
        int w = settings.chunkWidth;
        int cx = wx >= 0 ? wx / w : (wx - w + 1) / w;
        int cz = wz >= 0 ? wz / w : (wz - w + 1) / w;
        if (!chunks.TryGetValue(new Vector2Int(cx, cz), out VoxelChunkData c)) return;
        int lx = wx - c.WorldOriginX;
        int ly = settings.WorldYToLocal(wy);
        int lz = wz - c.WorldOriginZ;
        if (c.IsInBounds(lx, ly, lz))
            c.SetBlock(lx, ly, lz, id, rotY);
    }

    private static void CleanupOwnedMeshes(List<UnityEngine.Object> owned)
    {
        for (int i = 0; i < owned.Count; i++)
        {
            if (owned[i] != null) UnityEngine.Object.DestroyImmediate(owned[i]);
        }
        owned.Clear();
    }

    // ── Contact Sheet Compositor (3x2 Grid, 1920x720) ────────────────────────

    private static void BuildContactSheet(
        List<(string title, Texture2D tex)> shots,
        List<ShotSummary> summaries,
        string outputPath)
    {
        const int cellW = 640;
        const int cellH = 360;
        const int sheetW = cellW * 3;
        const int sheetH = cellH * 2;

        var sheet = new Texture2D(sheetW, sheetH, TextureFormat.RGB24, mipChain: false);
        Color32 bg = new Color32(18, 20, 26, 255);
        Color32[] fill = new Color32[sheetW * sheetH];
        for (int i = 0; i < fill.Length; i++) fill[i] = bg;
        sheet.SetPixels32(fill);

        for (int idx = 0; idx < shots.Count && idx < 5; idx++)
        {
            Texture2D src = shots[idx].tex;
            if (src == null) continue;
            int col = idx % 3;
            int row = idx / 3; // 0 = top row, 1 = bottom row
            int dstX0 = col * cellW;
            int dstY0 = (1 - row) * cellH; // Texture2D y=0 is bottom

            Color32[] srcPx = src.GetPixels32();
            int sw = src.width;
            int sh = src.height;

            for (int y = 0; y < cellH; y++)
            {
                int sy = Mathf.Clamp((y * sh) / cellH, 0, sh - 1);
                for (int x = 0; x < cellW; x++)
                {
                    int sx = Mathf.Clamp((x * sw) / cellW, 0, sw - 1);
                    Color32 c = srcPx[sy * sw + sx];
                    // Draw a subtle dark top label strip on each tile
                    if (y >= cellH - 22)
                        c = new Color32((byte)(c.r / 4), (byte)(c.g / 4), (byte)(c.b / 4), 255);
                    else if (x == 0 || y == 0 || x == cellW - 1 || y == cellH - 1)
                        c = new Color32(48, 54, 68, 255);

                    fill[(dstY0 + y) * sheetW + (dstX0 + x)] = c;
                }
            }
        }

        sheet.SetPixels32(fill);
        sheet.Apply(false, false);
        File.WriteAllBytes(outputPath, sheet.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(sheet);
    }
}
