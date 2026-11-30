using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelPartRig — Runtime hierarchical part rig attached to exported
//  multi-part micro-voxel entities. Implements IScriptableDevice so players
//  can animate named parts (lids, turrets, arms, doors) directly from the
//  in-game IronPython IDE via PyBridge.
// ─────────────────────────────────────────────────────────────────────────────

public class MicroVoxelPartRig : MonoBehaviour, IScriptableDevice
{
    [Serializable]
    public struct PartBinding
    {
        public string    partName;
        public Transform partTransform;
        public Vector3   restLocalEuler;
        public Vector3   restLocalPosition;
    }

    [Header("PyBridge Device Identity")]
    [SerializeField] private string deviceType   = "device";
    [SerializeField] private string variableName = "device";

    [Header("Rigged Parts")]
    [SerializeField] private List<PartBinding> parts = new();

    private readonly Dictionary<string, PartBinding> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Coroutine>   _activeTweens = new(StringComparer.OrdinalIgnoreCase);
    private int _activeAnimations;

    // ── IScriptableDevice ─────────────────────────────────────────────────────

    public string DeviceName   => gameObject.name;
    public string DeviceType   => string.IsNullOrWhiteSpace(deviceType)   ? "device" : deviceType;
    public string VariableName => string.IsNullOrWhiteSpace(variableName) ? "device" : variableName;
    public bool   IsAnimating  => _activeAnimations > 0;

    public BaseDeviceAPI CreateAPI(ScriptRunner runner)
        => new MicroVoxelDeviceAPI(this, runner);

    // ── Unity Lifecycle ───────────────────────────────────────────────────────

    private void Awake()
    {
        RebuildLookup();
        if (GetComponent<MicroVoxelEntityLightSampler>() == null)
            gameObject.AddComponent<MicroVoxelEntityLightSampler>();
    }

    private void OnEnable()
    {
        RebuildLookup();
        DeviceRegistry.Register(this);
    }

    private void OnDisable()
    {
        StopAllPartAnimations();
        DeviceRegistry.Unregister(DeviceName);
    }

    // ── Configuration & Lookup ────────────────────────────────────────────────

    public void Configure(string devType, string varName, List<PartBinding> bindings)
    {
        deviceType   = string.IsNullOrWhiteSpace(devType) ? "device" : devType.Trim();
        variableName = string.IsNullOrWhiteSpace(varName) ? "device" : varName.Trim();
        parts        = bindings != null ? new List<PartBinding>(bindings) : new List<PartBinding>();
        RebuildLookup();
    }

    public void RebuildLookup()
    {
        _byName.Clear();
        if (parts == null) return;
        for (int i = 0; i < parts.Count; i++)
        {
            var b = parts[i];
            if (!string.IsNullOrWhiteSpace(b.partName) && b.partTransform != null)
                _byName[b.partName] = b;
        }
    }

    public string[] GetPartNames()
    {
        if (parts == null || parts.Count == 0) return Array.Empty<string>();
        var list = new List<string>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(parts[i].partName) && parts[i].partTransform != null)
                list.Add(parts[i].partName);
        }
        return list.ToArray();
    }

    public Transform GetPartTransform(string partName)
    {
        if (string.IsNullOrWhiteSpace(partName)) return null;
        if (_byName.Count == 0 && parts != null && parts.Count > 0) RebuildLookup();
        return _byName.TryGetValue(partName, out var b) ? b.partTransform : null;
    }

    // ── Part Animation & Transform API ────────────────────────────────────────

    public bool SetPartRotation(string partName, float x, float y, float z)
    {
        if (!TryGetBinding(partName, out PartBinding b)) return false;
        CancelTween(b.partName);
        b.partTransform.localEulerAngles = new Vector3(x, y, z);
        return true;
    }

    public bool AnimatePartRotation(string partName, float x, float y, float z, float durationSeconds)
    {
        if (!TryGetBinding(partName, out PartBinding b)) return false;
        if (durationSeconds <= 0.001f || !isActiveAndEnabled)
            return SetPartRotation(partName, x, y, z);

        CancelTween(b.partName);
        Quaternion target = Quaternion.Euler(x, y, z);
        Coroutine co = StartCoroutine(RotateTweenRoutine(b.partName, b.partTransform, target, durationSeconds));
        _activeTweens[b.partName] = co;
        return true;
    }

    public Vector3 GetPartRotation(string partName)
    {
        if (!TryGetBinding(partName, out PartBinding b)) return Vector3.zero;
        return b.partTransform.localEulerAngles;
    }

    public bool ResetPart(string partName, float durationSeconds = 0f)
    {
        if (!TryGetBinding(partName, out PartBinding b)) return false;
        b.partTransform.localPosition = b.restLocalPosition;
        return durationSeconds > 0.001f
            ? AnimatePartRotation(b.partName, b.restLocalEuler.x, b.restLocalEuler.y, b.restLocalEuler.z, durationSeconds)
            : SetPartRotation(b.partName, b.restLocalEuler.x, b.restLocalEuler.y, b.restLocalEuler.z);
    }

    public void ResetAllParts(float durationSeconds = 0f)
    {
        if (parts == null) return;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(parts[i].partName) && parts[i].partTransform != null)
                ResetPart(parts[i].partName, durationSeconds);
        }
    }

    public bool SetPartVisible(string partName, bool visible)
    {
        if (!TryGetBinding(partName, out PartBinding b)) return false;
        var mr = b.partTransform.GetComponent<MeshRenderer>();
        if (mr != null) mr.enabled = visible;
        var cols = b.partTransform.GetComponents<Collider>();
        for (int i = 0; i < cols.Length; i++)
            cols[i].enabled = visible;
        return true;
    }

    private bool TryGetBinding(string partName, out PartBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(partName)) return false;
        if (_byName.Count == 0 && parts != null && parts.Count > 0) RebuildLookup();
        return _byName.TryGetValue(partName, out binding) && binding.partTransform != null;
    }

    private void CancelTween(string partName)
    {
        if (_activeTweens.TryGetValue(partName, out Coroutine co))
        {
            if (co != null)
            {
                StopCoroutine(co);
                _activeAnimations = Mathf.Max(0, _activeAnimations - 1);
            }
            _activeTweens.Remove(partName);
        }
    }

    private void StopAllPartAnimations()
    {
        foreach (var kvp in _activeTweens)
        {
            if (kvp.Value != null) StopCoroutine(kvp.Value);
        }
        _activeTweens.Clear();
        _activeAnimations = 0;
    }

    private IEnumerator RotateTweenRoutine(string key, Transform targetTransform, Quaternion endRot, float duration)
    {
        _activeAnimations++;
        Quaternion startRot = targetTransform.localRotation;
        float elapsed = 0f;

        while (elapsed < duration && targetTransform != null)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            targetTransform.localRotation = Quaternion.Slerp(startRot, endRot, t);
            yield return null;
        }

        if (targetTransform != null)
            targetTransform.localRotation = endRot;

        _activeTweens.Remove(key);
        _activeAnimations = Mathf.Max(0, _activeAnimations - 1);
    }
}
