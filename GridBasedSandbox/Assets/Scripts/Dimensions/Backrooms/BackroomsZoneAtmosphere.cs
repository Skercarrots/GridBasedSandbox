using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsZoneAtmosphere — Smoothly modulates DimensionEnvironmentController's
//  color temperature and 60 Hz hum volume based on the player's current
//  BackroomsZoneProfile (e.g., cooler/quieter in Poolrooms, deeper hum in
//  Service Tunnels, warmer in Decayed Wing).
// ─────────────────────────────────────────────────────────────────────────────

public class BackroomsZoneAtmosphere : MonoBehaviour
{
    [SerializeField] private float sampleInterval = 0.35f;
    [SerializeField] private float blendSpeed = 2.0f;

    private float _nextSampleTime;
    private float _targetTempOffset;
    private float _targetHumMult = 1f;
    private float _currentTempOffset;
    private float _currentHumMult = 1f;
    private bool _wasInBackrooms;

    private void Update()
    {
        var wm = VoxelWorldManager.Instance;
        var env = DimensionEnvironmentController.Instance;
        if (wm == null || env == null) return;

        var backGen = wm.WorldGenerator as BackroomsGenerator;
        if (backGen == null)
        {
            if (_wasInBackrooms)
            {
                _wasInBackrooms = false;
                _currentTempOffset = _targetTempOffset = 0f;
                _currentHumMult = _targetHumMult = 1f;
                env.SetZoneAtmosphereModulation(0f, 1f);
            }
            return;
        }

        _wasInBackrooms = true;

        if (Time.unscaledTime >= _nextSampleTime)
        {
            _nextSampleTime = Time.unscaledTime + sampleInterval;
            Transform player = wm.PlayerTransform;
            if (player != null)
            {
                int wx = Mathf.FloorToInt(player.position.x);
                int wz = Mathf.FloorToInt(player.position.z);
                var zone = backGen.GetZoneAt(wx, wz, wm.Seed);
                if (zone != null)
                {
                    _targetTempOffset = zone.temperatureOffset;
                    _targetHumMult = zone.humVolumeMultiplier;
                }
            }
        }

        if (!Mathf.Approximately(_currentTempOffset, _targetTempOffset) ||
            !Mathf.Approximately(_currentHumMult, _targetHumMult))
        {
            float step = Time.unscaledDeltaTime * blendSpeed;
            _currentTempOffset = Mathf.MoveTowards(_currentTempOffset, _targetTempOffset, step);
            _currentHumMult = Mathf.MoveTowards(_currentHumMult, _targetHumMult, step);
            env.SetZoneAtmosphereModulation(_currentTempOffset, _currentHumMult);
        }
    }
}
