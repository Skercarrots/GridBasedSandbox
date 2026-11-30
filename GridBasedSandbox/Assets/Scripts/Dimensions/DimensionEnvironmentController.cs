using System.Collections;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  DimensionEnvironmentController — Manages scene lighting, fog, skybox,
//  and atmospheric audio for the active dimension.
// ─────────────────────────────────────────────────────────────────────────────

public class DimensionEnvironmentController : MonoBehaviour
{
    public static DimensionEnvironmentController Instance { get; private set; }

    [Header("Scene References")]
    [Tooltip("Scene directional light (sun). If unassigned, auto-resolved from RenderSettings.sun or scene.")]
    [SerializeField] private Light sceneDirectionalLight;

    [Tooltip("Audio source for ambient loops. Auto-created if unassigned.")]
    [SerializeField] private AudioSource ambientAudioSource;

    private BackroomsAudioHum _proceduralHum;
    private BackroomsLightingFlicker _flicker;
    private Coroutine _blendCoroutine;
    private DimensionEnvironmentProfile _activeProfile;
    private float _zoneTempOffset;
    private float _zoneHumMult = 1f;
    private Light[] _cachedDirectionalLights;
    private Camera _lastSyncedCamera;
    private UnityEngine.Rendering.AmbientMode _lastAmbientMode = (UnityEngine.Rendering.AmbientMode)(-1);
    private Material _lastSkyboxMaterial;
    private bool _hasAppliedEnvironment;

    private static readonly int DisableMainLightProp    = Shader.PropertyToID("_VoxelDisableMainLight");
    private static readonly int BlockLightIntensityProp = Shader.PropertyToID("_VoxelBlockLightIntensity");
    private static readonly int BlockLightPowerProp     = Shader.PropertyToID("_VoxelBlockLightPower");
    private static readonly int EmissiveBoostProp       = Shader.PropertyToID("_VoxelEmissiveBoost");
    private static readonly int LightTintProp           = Shader.PropertyToID("_VoxelLightTint");
    private static readonly int FogHorizonColorProp     = Shader.PropertyToID("_VoxelFogHorizonColor");
    private static readonly int FogHeightParamsProp     = Shader.PropertyToID("_VoxelFogHeightParams");

    public DimensionEnvironmentProfile ActiveProfile => _activeProfile;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        RefreshDirectionalLightCache();

        if (ambientAudioSource == null)
        {
            ambientAudioSource = gameObject.AddComponent<AudioSource>();
            ambientAudioSource.loop = true;
            ambientAudioSource.playOnAwake = false;
            ambientAudioSource.spatialBlend = 0f; // 2D ambient sound
        }

        _proceduralHum = GetComponent<BackroomsAudioHum>();
        if (_proceduralHum == null)
        {
            _proceduralHum = gameObject.AddComponent<BackroomsAudioHum>();
        }

        if (GetComponent<BackroomsZoneAtmosphere>() == null)
        {
            gameObject.AddComponent<BackroomsZoneAtmosphere>();
        }
    }

    private void LateUpdate()
    {
        if (_activeProfile == null || !_activeProfile.matchCameraBackgroundToFog || _activeProfile.skyboxMaterial != null)
            return;

        Camera mainCam = Camera.main;
        if (mainCam != null && (mainCam != _lastSyncedCamera || mainCam.clearFlags != CameraClearFlags.SolidColor || mainCam.backgroundColor != RenderSettings.fogColor))
        {
            SyncCameraBackground();
        }
    }

    private void RefreshDirectionalLightCache()
    {
        var allLights = FindObjectsByType<Light>(FindObjectsSortMode.None);
        var dirList = new System.Collections.Generic.List<Light>();
        for (int i = 0; i < allLights.Length; i++)
        {
            if (allLights[i] != null && allLights[i].type == LightType.Directional)
                dirList.Add(allLights[i]);
        }
        _cachedDirectionalLights = dirList.ToArray();

        if (sceneDirectionalLight == null)
        {
            if (RenderSettings.sun != null)
                sceneDirectionalLight = RenderSettings.sun;
            else if (_cachedDirectionalLights.Length > 0)
                sceneDirectionalLight = _cachedDirectionalLights[0];
        }
    }

    /// <summary>
    /// Applies the visual and acoustic settings of a dimension profile immediately or smoothly.
    /// </summary>
    public void ApplyEnvironment(DimensionEnvironmentProfile profile, bool immediate = true)
    {
        if (profile == null) return;

        _activeProfile = profile;
        _zoneTempOffset = 0f;
        _zoneHumMult = 1f;

        if (_blendCoroutine != null)
            StopCoroutine(_blendCoroutine);

        RefreshDirectionalLightCache();

        // Must run BEFORE applying the new ambient: disabling the previous dimension's flicker
        // restores its baseline colour, which the new ambient then correctly overwrites.
        ConfigureFlicker(profile);

        if (immediate)
        {
            ApplyInstant(profile);
        }
        else
        {
            _blendCoroutine = StartCoroutine(BlendEnvironmentCoroutine(profile, 1.2f));
        }

        UpdateAudio(profile);
    }

    /// <summary>Re-applies the active profile immediately (e.g. after live temperature, brightness, or view-distance edits).</summary>
    public void RefreshActiveEnvironment()
    {
        if (_activeProfile == null) return;
        ConfigureFlicker(_activeProfile);
        ApplyInstant(_activeProfile);
        UpdateAudio(_activeProfile);
    }

    /// <summary>Smoothly adjusts color temperature offset and audio hum multiplier per Backrooms sub-zone.</summary>
    public void SetZoneAtmosphereModulation(float tempOffset, float humMultiplier)
    {
        if (_activeProfile == null) return;
        if (Mathf.Approximately(_zoneTempOffset, tempOffset) && Mathf.Approximately(_zoneHumMult, humMultiplier))
            return;

        _zoneTempOffset = tempOffset;
        _zoneHumMult = Mathf.Clamp(humMultiplier, 0.1f, 2.0f);
        ApplyInstant(_activeProfile);
        ConfigureFlicker(_activeProfile);

        if (_activeProfile.useProcedural60HzHum && _proceduralHum != null)
            _proceduralHum.SetVolume(_activeProfile.ambientAudioVolume * _zoneHumMult);
    }

    /// <summary>Ensures camera clear flags match fog color in enclosed dimensions with no skybox.</summary>
    public void SyncCameraBackground()
    {
        if (_activeProfile == null) return;

        bool useSolidFogBg = _activeProfile.matchCameraBackgroundToFog && _activeProfile.skyboxMaterial == null;
        Color targetBg = RenderSettings.fogColor;

        var wm = VoxelWorldManager.Instance;
        float targetFarClip = (wm != null && wm.Settings != null)
            ? Mathf.Clamp(wm.Settings.viewDistanceInChunks * wm.Settings.chunkWidth + 64f, 128f, 1200f)
            : 600f;

        void ApplyToCam(Camera cam)
        {
            if (cam == null) return;
            cam.farClipPlane = targetFarClip;
            if (useSolidFogBg)
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = targetBg;
            }
            else if (_activeProfile.skyboxMaterial != null)
            {
                cam.clearFlags = CameraClearFlags.Skybox;
            }
        }

        ApplyToCam(Camera.main);
        if (WorldRaycaster.Instance != null) ApplyToCam(WorldRaycaster.Instance.PlayerCamera);
        var cams = Camera.allCameras;
        for (int i = 0; i < cams.Length; i++) ApplyToCam(cams[i]);
        _lastSyncedCamera = Camera.main;
    }

    private Color GetEffectiveTint(DimensionEnvironmentProfile profile)
    {
        float temp = Mathf.Clamp(profile.colorTemperature + _zoneTempOffset, -1f, 1f);
        return DimensionEnvironmentProfile.EvaluateTemperatureTint(temp);
    }

    private Color GetEffectiveAmbient(DimensionEnvironmentProfile profile)
    {
        Color tint = GetEffectiveTint(profile);
        return profile.ambientLightColor * profile.ambientMultiplier * tint;
    }

    private Color GetEffectiveFogColor(DimensionEnvironmentProfile profile)
    {
        return profile.fogColor * GetEffectiveTint(profile);
    }

    private void ConfigureFlicker(DimensionEnvironmentProfile profile)
    {
        if (_flicker == null)
        {
            if (!profile.enableLightFlicker) return;
            _flicker = GetComponent<BackroomsLightingFlicker>();
            if (_flicker == null) _flicker = gameObject.AddComponent<BackroomsLightingFlicker>();
        }

        if (profile.enableLightFlicker)
        {
            _flicker.Configure(GetEffectiveAmbient(profile), profile.flickerIntervalRange, profile.flickerBrightness);
            _flicker.enabled = true;
        }
        else
        {
            _flicker.enabled = false;
        }
    }

    private void ApplyInstant(DimensionEnvironmentProfile profile)
    {
        Color tint = GetEffectiveTint(profile);
        Color effFog = GetEffectiveFogColor(profile);
        Color effAmbient = GetEffectiveAmbient(profile);

        RenderSettings.fog = profile.enableFog;
        RenderSettings.fogColor = effFog;

        if (profile.enableFog && profile.autoFitFogToViewDistance)
        {
            var wm = VoxelWorldManager.Instance;
            float maxViewDist = (wm != null && wm.Settings != null)
                ? wm.Settings.viewDistanceInChunks * wm.Settings.chunkWidth
                : 80f;
            bool isEnclosed = wm != null && wm.CurrentDimensionProfile != null && wm.CurrentDimensionProfile.isEnclosed;
            float openStartFrac = Mathf.Clamp(profile.openWorldFogStartFraction, 0.05f, 0.80f);
            float fogStart = isEnclosed
                ? Mathf.Clamp(profile.linearFogStart, 0f, maxViewDist * 0.25f)
                : Mathf.Max(profile.linearFogStart, maxViewDist * openStartFrac);
            float fogEnd = Mathf.Max(fogStart + (isEnclosed ? 12f : 32f), maxViewDist * profile.fogEndViewDistanceFraction);
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = fogStart;
            RenderSettings.fogEndDistance = fogEnd;
        }
        else
        {
            RenderSettings.fogMode = profile.fogMode;
            RenderSettings.fogDensity = profile.fogDensity;
            RenderSettings.fogStartDistance = profile.linearFogStart;
            RenderSettings.fogEndDistance = profile.linearFogEnd;
        }

        var targetAmbientMode = profile.useTrilightAmbient
            ? UnityEngine.Rendering.AmbientMode.Trilight
            : UnityEngine.Rendering.AmbientMode.Flat;
        bool needGiRefresh = !_hasAppliedEnvironment
            || _lastAmbientMode != targetAmbientMode
            || _lastSkyboxMaterial != profile.skyboxMaterial;

        RenderSettings.ambientMode = targetAmbientMode;
        if (profile.useTrilightAmbient)
        {
            float mult = profile.ambientMultiplier;
            RenderSettings.ambientSkyColor     = profile.ambientLightColor   * mult * tint;
            RenderSettings.ambientEquatorColor = profile.ambientEquatorColor * mult * tint;
            RenderSettings.ambientGroundColor  = profile.ambientGroundColor  * mult * tint;
        }
        else
        {
            RenderSettings.ambientLight = effAmbient;
        }
        RenderSettings.skybox = profile.skyboxMaterial;

        if (needGiRefresh)
        {
            _lastAmbientMode = targetAmbientMode;
            _lastSkyboxMaterial = profile.skyboxMaterial;
            _hasAppliedEnvironment = true;
            DynamicGI.UpdateEnvironment();
        }

        Shader.SetGlobalFloat(DisableMainLightProp, profile.enableDirectionalLight ? 0f : 1f);
        Shader.SetGlobalFloat(BlockLightIntensityProp, profile.voxelLightIntensity);
        Shader.SetGlobalFloat(BlockLightPowerProp, Mathf.Max(0.5f, profile.blockLightFalloffPower));
        Shader.SetGlobalFloat(EmissiveBoostProp, Mathf.Max(0.5f, profile.emissiveIntensity));
        Shader.SetGlobalColor(LightTintProp, tint);

        if (profile.enableFog && profile.enableAtmosphericHeightFog)
        {
            Color effHorizon = profile.fogHorizonColor * tint;
            effHorizon.a = Mathf.Clamp01(profile.fogHorizonBlend);
            Shader.SetGlobalColor(FogHorizonColorProp, effHorizon);
            Shader.SetGlobalVector(FogHeightParamsProp, new Vector4(
                profile.fogHeightBaseY,
                1f / Mathf.Max(1f, profile.fogHeightFalloffRange),
                Mathf.Clamp(profile.fogMinHighAltitudeFactor, 0.1f, 1.0f),
                Mathf.Clamp01(profile.fogSunScatterStrength)));
        }
        else
        {
            Shader.SetGlobalColor(FogHorizonColorProp, new Color(0f, 0f, 0f, 0f));
            Shader.SetGlobalVector(FogHeightParamsProp, Vector4.zero);
        }

        Quaternion sunRot = Quaternion.Euler(profile.directionalLightEuler);
        if (_cachedDirectionalLights != null)
        {
            for (int i = 0; i < _cachedDirectionalLights.Length; i++)
            {
                var dl = _cachedDirectionalLights[i];
                if (dl == null) continue;
                dl.enabled = profile.enableDirectionalLight;
                dl.color = profile.directionalLightColor;
                dl.intensity = profile.directionalLightIntensity;
                if (profile.enableDirectionalLight && profile.overrideDirectionalLightRotation)
                    dl.transform.rotation = sunRot;
            }
        }
        if (sceneDirectionalLight != null)
        {
            sceneDirectionalLight.enabled = profile.enableDirectionalLight;
            sceneDirectionalLight.color = profile.directionalLightColor;
            sceneDirectionalLight.intensity = profile.directionalLightIntensity;
            if (profile.enableDirectionalLight && profile.overrideDirectionalLightRotation)
                sceneDirectionalLight.transform.rotation = sunRot;
        }
        RenderSettings.sun = profile.enableDirectionalLight ? sceneDirectionalLight : null;

        SyncCameraBackground();
    }

    private IEnumerator BlendEnvironmentCoroutine(DimensionEnvironmentProfile target, float duration)
    {
        Color startFogColor = RenderSettings.fogColor;
        float startFogDensity = RenderSettings.fogDensity;
        Color startAmbient = RenderSettings.ambientLight;
        float startSunIntensity = sceneDirectionalLight != null ? sceneDirectionalLight.intensity : 1f;

        RenderSettings.fog = target.enableFog;
        RenderSettings.fogMode = target.fogMode;
        RenderSettings.skybox = target.skyboxMaterial;

        if (sceneDirectionalLight != null && target.enableDirectionalLight)
        {
            sceneDirectionalLight.enabled = true;
            sceneDirectionalLight.color = target.directionalLightColor;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            RenderSettings.fogColor = Color.Lerp(startFogColor, target.fogColor, t);
            RenderSettings.fogDensity = Mathf.Lerp(startFogDensity, target.fogDensity, t);
            RenderSettings.ambientLight = Color.Lerp(startAmbient, target.ambientLightColor, t);

            if (sceneDirectionalLight != null)
            {
                sceneDirectionalLight.intensity = Mathf.Lerp(startSunIntensity, target.directionalLightIntensity, t);
            }

            yield return null;
        }

        ApplyInstant(target);
    }

    private void UpdateAudio(DimensionEnvironmentProfile profile)
    {
        if (profile.useProcedural60HzHum)
        {
            if (ambientAudioSource != null && ambientAudioSource.isPlaying)
                ambientAudioSource.Stop();

            if (_proceduralHum != null)
                _proceduralHum.SetHumActive(true, profile.ambientAudioVolume * _zoneHumMult);
        }
        else
        {
            if (_proceduralHum != null)
                _proceduralHum.SetHumActive(false);

            if (profile.ambientAudioClip != null && ambientAudioSource != null)
            {
                ambientAudioSource.clip = profile.ambientAudioClip;
                ambientAudioSource.volume = profile.ambientAudioVolume;
                if (!ambientAudioSource.isPlaying)
                    ambientAudioSource.Play();
            }
            else if (ambientAudioSource != null)
            {
                ambientAudioSource.Stop();
            }
        }
    }
}

