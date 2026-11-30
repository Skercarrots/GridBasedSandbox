// DeviceRegistry.cs
// Static registry that tracks every active device in the scene.
// Devices self-register in OnEnable and unregister in OnDisable.
// Handles clean "(Clone)" stripping, unique duplicate suffixing (Robot_A -> Robot_A_2),
// reference-safe unregistration (surviving runtime renames), destroyed-object pruning,
// and thread-safe cached name/type queries so IronPython background threads can call
// find_devices() without touching Unity main-thread-only APIs (gameObject.name).

using System.Collections.Generic;
using System.Threading;
using UnityEngine;

public static class DeviceRegistry
{
    private readonly struct DeviceEntry
    {
        public readonly string            Name;
        public readonly string            Type;
        public readonly IScriptableDevice Device;

        public DeviceEntry(string name, string type, IScriptableDevice device)
        {
            Name   = name;
            Type   = type ?? string.Empty;
            Device = device;
        }
    }

    private static readonly object _lock = new();
    private static readonly Dictionary<string, DeviceEntry> _entriesByName = new();
    private static readonly Dictionary<IScriptableDevice, string> _registeredNames = new();
    private static int _mainThreadId = -1;

    private static void CaptureMainThread()
    {
        if (_mainThreadId == -1)
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
    }

    private static bool IsOnMainThread()
        => _mainThreadId == -1 || Thread.CurrentThread.ManagedThreadId == _mainThreadId;

    public static int Count
    {
        get
        {
            lock (_lock)
            {
                if (IsOnMainThread()) PruneDestroyedLocked();
                return _entriesByName.Count;
            }
        }
    }

    public static void Register(IScriptableDevice device)
    {
        if (device == null) return;
        CaptureMainThread();

        string rawName    = device.DeviceName ?? "Device";
        string deviceType = device.DeviceType ?? string.Empty;
        string cleanName  = StripCloneSuffix(rawName);
        string assignedName;

        lock (_lock)
        {
            PruneDestroyedLocked();

            // Already registered? Keep existing entry in sync.
            if (_registeredNames.TryGetValue(device, out string prevName))
            {
                if (_entriesByName.TryGetValue(prevName, out var existing) && ReferenceEquals(existing.Device, device))
                {
                    if (prevName == rawName)
                    {
                        _entriesByName[prevName] = new DeviceEntry(prevName, deviceType, device);
                        return;
                    }
                    _entriesByName.Remove(prevName);
                }
                _registeredNames.Remove(device);
            }

            assignedName = cleanName;
            if (_entriesByName.ContainsKey(assignedName))
            {
                int suffix = 2;
                while (_entriesByName.ContainsKey($"{cleanName}_{suffix}")) suffix++;
                assignedName = $"{cleanName}_{suffix}";
            }

            _entriesByName[assignedName] = new DeviceEntry(assignedName, deviceType, device);
            _registeredNames[device]     = assignedName;
        }

        if (device is Component c && c != null && c.gameObject.name != assignedName)
        {
            c.gameObject.name = assignedName;
        }
    }

    public static void Unregister(string name)
    {
        if (string.IsNullOrEmpty(name)) return;
        lock (_lock)
        {
            if (_entriesByName.TryGetValue(name, out var entry))
            {
                _entriesByName.Remove(name);
                if (entry.Device != null) _registeredNames.Remove(entry.Device);
            }
        }
    }

    /// <summary>Reference-safe unregistration that succeeds even if the GameObject was renamed after registration.</summary>
    public static void Unregister(IScriptableDevice device)
    {
        if (device == null) return;

        string fallbackName = null;
        lock (_lock)
        {
            if (_registeredNames.TryGetValue(device, out string registeredName))
            {
                _registeredNames.Remove(device);
                if (_entriesByName.TryGetValue(registeredName, out var current) && ReferenceEquals(current.Device, device))
                    _entriesByName.Remove(registeredName);
                return;
            }
        }

        if (IsOnMainThread())
            fallbackName = device.DeviceName;

        if (!string.IsNullOrEmpty(fallbackName))
            Unregister(fallbackName);
    }

    public static IScriptableDevice Get(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        bool onMain = IsOnMainThread();
        lock (_lock)
        {
            if (_entriesByName.TryGetValue(name, out var entry))
            {
                if (!onMain || IsAliveMainThread(entry.Device))
                    return entry.Device;

                _entriesByName.Remove(name);
                if (entry.Device != null) _registeredNames.Remove(entry.Device);
            }
            return null;
        }
    }

    /// <summary>Thread-safe snapshot of all registered device names (safe from IronPython background threads).</summary>
    public static string[] GetNames()
    {
        bool onMain = IsOnMainThread();
        lock (_lock)
        {
            if (onMain) PruneDestroyedLocked();
            var result = new string[_entriesByName.Count];
            int i = 0;
            foreach (var key in _entriesByName.Keys)
                result[i++] = key;
            return result;
        }
    }

    /// <summary>Thread-safe snapshot of registered device names matching <paramref name="type"/> (safe from IronPython background threads).</summary>
    public static string[] GetNamesOfType(string type)
    {
        bool onMain = IsOnMainThread();
        lock (_lock)
        {
            if (onMain) PruneDestroyedLocked();
            var matches = new List<string>(_entriesByName.Count);
            foreach (var entry in _entriesByName.Values)
            {
                if (entry.Type == type)
                    matches.Add(entry.Name);
            }
            return matches.ToArray();
        }
    }

    public static IScriptableDevice[] GetAll()
    {
        bool onMain = IsOnMainThread();
        lock (_lock)
        {
            if (onMain) PruneDestroyedLocked();
            var result = new IScriptableDevice[_entriesByName.Count];
            int i = 0;
            foreach (var entry in _entriesByName.Values)
                result[i++] = entry.Device;
            return result;
        }
    }

    public static void Clear()
    {
        lock (_lock)
        {
            _entriesByName.Clear();
            _registeredNames.Clear();
        }
    }

    private static string StripCloneSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Device";
        const string cloneSuffix = "(Clone)";
        string trimmed = name.Trim();
        while (trimmed.EndsWith(cloneSuffix))
            trimmed = trimmed.Substring(0, trimmed.Length - cloneSuffix.Length).TrimEnd();
        return string.IsNullOrEmpty(trimmed) ? "Device" : trimmed;
    }

    private static bool IsAliveMainThread(IScriptableDevice d)
    {
        if (d == null) return false;
        if (d is Object unityObj) return unityObj != null;
        return true;
    }

    private static void PruneDestroyedLocked()
    {
        List<string> deadKeys = null;
        foreach (var kvp in _entriesByName)
        {
            if (!IsAliveMainThread(kvp.Value.Device))
            {
                deadKeys ??= new List<string>(4);
                deadKeys.Add(kvp.Key);
            }
        }

        if (deadKeys != null)
        {
            for (int i = 0; i < deadKeys.Count; i++)
            {
                if (_entriesByName.TryGetValue(deadKeys[i], out var deadEntry) && deadEntry.Device != null)
                    _registeredNames.Remove(deadEntry.Device);
                _entriesByName.Remove(deadKeys[i]);
            }
        }
    }
}
