using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelEntityLightSampler — Samples nearby voxel RGB block-light from
//  VoxelWorldManager and applies it via MaterialPropertyBlock (_EntityBlockLight)
//  to all child MeshRenderers on MultiPartEntity prefabs.
//
//  Makes placed & moving multi-part entities (e.g. robots, turrets, hinged
//  chests, security cameras) blend seamlessly inside enclosed dimensions such as
//  the Backrooms where directional sunlight is disabled (_VoxelDisableMainLight=1).
// ─────────────────────────────────────────────────────────────────────────────

public class MicroVoxelEntityLightSampler : MonoBehaviour
{
    private static readonly int EntityBlockLightProp = Shader.PropertyToID("_EntityBlockLight");

    [Tooltip("Vertical sample offset from entity bottom-center pivot (0.5m = cell center).")]
    [SerializeField] private Vector3 sampleOffset = new Vector3(0f, 0.5f, 0f);

    [Tooltip("Interval in seconds between periodic light refreshes while stationary (catches nearby block/light edits).")]
    [SerializeField] private float periodicRefreshSeconds = 0.35f;

    [Tooltip("World-space displacement threshold that triggers an immediate re-sample when the entity moves.")]
    [SerializeField] private float moveThreshold = 0.25f;

    [Tooltip("Smoothing speed (units/sec) when blending between light levels.")]
    [SerializeField] private float blendSpeed = 8f;

    private MeshRenderer[]        _renderers;
    private MaterialPropertyBlock _mpb;
    private Color                 _currentLight;
    private Color                 _targetLight;
    private Vector3               _lastSamplePos;
    private float                 _nextRefreshTime;
    private bool                  _initialized;

    public Color CurrentSampledLight => _currentLight;
    public Color TargetSampledLight  => _targetLight;

    private void Awake()
    {
        EnsureRenderersAndMpb();
    }

    private void OnEnable()
    {
        EnsureRenderersAndMpb();
        ForceSampleImmediate();
    }

    private void Start()
    {
        ForceSampleImmediate();
    }

    /// <summary>Refreshes the cached child MeshRenderer list (call if child parts are added/removed dynamically).</summary>
    public void RefreshRendererCache()
    {
        _renderers = GetComponentsInChildren<MeshRenderer>(includeInactive: true);
    }

    /// <summary>Immediately samples voxel block-light at the entity's current position without smoothing lag.</summary>
    public void ForceSampleImmediate()
    {
        EnsureRenderersAndMpb();
        Vector3 worldPos = transform.position + sampleOffset;
        _lastSamplePos   = worldPos;
        _nextRefreshTime = Time.unscaledTime + periodicRefreshSeconds;

        _targetLight  = SampleFromWorld(worldPos);
        _currentLight = _targetLight;
        _initialized  = true;
        ApplyPropertyBlock(_currentLight);
    }

    /// <summary>Overrides the sampled light directly (useful for testing or custom runtime lighting hooks).</summary>
    public void SetLightImmediate(Color lightRgb)
    {
        EnsureRenderersAndMpb();
        _targetLight  = lightRgb;
        _currentLight = lightRgb;
        _initialized  = true;
        ApplyPropertyBlock(_currentLight);
    }

    private void LateUpdate()
    {
        if (!_initialized)
        {
            ForceSampleImmediate();
            return;
        }

        Vector3 worldPos = transform.position + sampleOffset;
        float moveSq = (worldPos - _lastSamplePos).sqrMagnitude;
        if (moveSq >= moveThreshold * moveThreshold || Time.unscaledTime >= _nextRefreshTime)
        {
            _lastSamplePos   = worldPos;
            _nextRefreshTime = Time.unscaledTime + periodicRefreshSeconds;
            _targetLight     = SampleFromWorld(worldPos);
        }

        float diff = Mathf.Abs(_currentLight.r - _targetLight.r)
                   + Mathf.Abs(_currentLight.g - _targetLight.g)
                   + Mathf.Abs(_currentLight.b - _targetLight.b);
        if (diff > 0.002f)
        {
            float t = Mathf.Clamp01(Time.deltaTime * blendSpeed);
            _currentLight = Color.Lerp(_currentLight, _targetLight, t);
            ApplyPropertyBlock(_currentLight);
        }
    }

    private void EnsureRenderersAndMpb()
    {
        if (_mpb == null) _mpb = new MaterialPropertyBlock();
        if (_renderers == null || _renderers.Length == 0)
            _renderers = GetComponentsInChildren<MeshRenderer>(includeInactive: true);
    }

    private static Color SampleFromWorld(Vector3 worldPos)
    {
        var wm = VoxelWorldManager.Instance;
        if (wm == null) return Color.black;
        return wm.SampleBlockLightAt(worldPos);
    }

    private void ApplyPropertyBlock(Color lightRgb)
    {
        if (_renderers == null || _mpb == null) return;
        Vector4 val = new Vector4(lightRgb.r, lightRgb.g, lightRgb.b, 1f);
        for (int i = 0; i < _renderers.Length; i++)
        {
            var r = _renderers[i];
            if (r == null) continue;
            r.GetPropertyBlock(_mpb);
            _mpb.SetVector(EntityBlockLightProp, val);
            r.SetPropertyBlock(_mpb);
        }
    }
}
