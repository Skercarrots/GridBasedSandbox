using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  DimensionEnvironmentProfile — Defines the visual and acoustic atmosphere
//  for a dimension (skybox, fog, ambient lighting, sun, and ambient sound).
//  Create via: Assets > Create > VoxelWorld > Dimension Environment Profile
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Environment_New", menuName = "VoxelWorld/Dimension Environment Profile")]
public class DimensionEnvironmentProfile : ScriptableObject
{
    [Header("Fog Settings")]
    public bool enableFog = true;
    public Color fogColor = new Color(0.486f, 0.694f, 0.812f, 1f);
    public FogMode fogMode = FogMode.ExponentialSquared;
    [Range(0f, 0.2f)] public float fogDensity = 0.004f;
    public float linearFogStart = 0f;
    public float linearFogEnd = 300f;

    [Header("Lighting & Atmosphere")]
    [Tooltip("Skybox material. Null/None renders a dark enclosed environment.")]
    public Material skyboxMaterial;
    [Tooltip("Flat ambient color (or Sky color when useTrilightAmbient is enabled).")]
    public Color ambientLightColor = new Color(0.94f, 0.90f, 0.85f, 1f);
    [Tooltip("Use 3-band Trilight Hemisphere Ambient (Sky / Equator / Ground) instead of Flat ambient.")]
    public bool useTrilightAmbient = false;
    public Color ambientEquatorColor = new Color(0.46f, 0.50f, 0.54f, 1f);
    public Color ambientGroundColor = new Color(0.24f, 0.22f, 0.19f, 1f);
    public bool enableDirectionalLight = true;
    public Color directionalLightColor = Color.white;
    [Range(0f, 3f)] public float directionalLightIntensity = 1f;
    [Tooltip("Optionally override the scene Directional Light's Euler rotation when this dimension is active.")]
    public bool overrideDirectionalLightRotation = false;
    public Vector3 directionalLightEuler = new Vector3(36f, -38f, 0f);

    [Header("Audio Ambience")]
    [Tooltip("Ambient audio loop clip. Can be null if using procedural sound.")]
    public AudioClip ambientAudioClip;
    [Range(0f, 1f)] public float ambientAudioVolume = 0.5f;

    [Tooltip("If true, dynamically generates and loops the canonical Backrooms 60 Hz ballast hum.")]
    public bool useProcedural60HzHum = false;

    [Header("Light Flicker (optional)")]
    [Tooltip("Briefly dips the ambient light at random intervals, like failing fluorescent ballasts.")]
    public bool enableLightFlicker = false;

    [Tooltip("Min / max seconds between flicker bursts.")]
    public Vector2 flickerIntervalRange = new Vector2(3f, 12f);

    [Tooltip("Brightness multiplier during a flicker dip (0.45 = 55% drop).")]
    [Range(0.1f, 0.9f)] public float flickerBrightness = 0.45f;

    [Header("Voxel Lighting & Color Temperature")]
    [Tooltip("Multiplier applied to baked emissive voxel block lights (fluorescent troffers, red lights).")]
    [Range(0.2f, 2.0f)] public float voxelLightIntensity = 1.15f;

    [Tooltip("-1 = cold clinical blue-white, 0 = neutral, +1 = warm sickly yellow-amber.")]
    [Range(-1.0f, 1.0f)] public float colorTemperature = 0.15f;

    [Tooltip("Overall ambient brightness multiplier.")]
    [Range(0.1f, 2.5f)] public float ambientMultiplier = 1.0f;

    [Tooltip("When skyboxMaterial is null, forces camera ClearFlags=SolidColor matching fogColor so skybox never shows at chunk horizon.")]
    public bool matchCameraBackgroundToFog = true;

    [Tooltip("Auto-scales Linear fogEndDistance inside viewDistance so distant chunk edges are 100% hidden in haze.")]
    public bool autoFitFogToViewDistance = true;

    [Tooltip("Fraction of view distance where fog reaches 100% opacity when autoFitFogToViewDistance is enabled.")]
    [Range(0.35f, 0.98f)] public float fogEndViewDistanceFraction = 0.72f;

    [Tooltip("Fraction of view distance where open-world fog begins when autoFitFogToViewDistance is enabled.")]
    [Range(0.05f, 0.80f)] public float openWorldFogStartFraction = 0.22f;

    [Tooltip("Hue-preserving non-linear falloff exponent for baked voxel block light (1.0 = linear, 1.85 = moody light pools).")]
    [Range(0.5f, 3.0f)] public float blockLightFalloffPower = 1.0f;

    [Tooltip("HDR emissive brightness multiplier (values > Bloom threshold trigger selective glow on emissive surfaces).")]
    [Range(0.5f, 3.5f)] public float emissiveIntensity = 1.15f;

    [Header("Atmospheric Horizon & Height Fog (Open Worlds)")]
    [Tooltip("Enables sky-horizon color blending, sun scatter, and height attenuation (crisp mountain peaks, misty valleys) in voxel shaders.")]
    public bool enableAtmosphericHeightFog = false;
    public Color fogHorizonColor = new Color(0.78f, 0.88f, 0.96f, 1f);
    [Range(0f, 1f)] public float fogHorizonBlend = 0.82f;
    public float fogHeightBaseY = 4f;
    [Range(20f, 300f)] public float fogHeightFalloffRange = 135f;
    [Range(0.1f, 1.0f)] public float fogMinHighAltitudeFactor = 0.36f;
    [Range(0f, 1f)] public float fogSunScatterStrength = 0.28f;

    /// <summary>Converts [-1..+1] color temperature into an RGB multiplier tint.</summary>
    public static Color EvaluateTemperatureTint(float temperature)
    {
        if (temperature >= 0f)
            return Color.Lerp(Color.white, new Color(1.12f, 0.96f, 0.68f, 1f), Mathf.Clamp01(temperature));
        return Color.Lerp(Color.white, new Color(0.78f, 0.96f, 1.16f, 1f), Mathf.Clamp01(-temperature));
    }
}

