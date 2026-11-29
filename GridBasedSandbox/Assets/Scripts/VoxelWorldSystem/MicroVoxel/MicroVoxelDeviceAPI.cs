// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelDeviceAPI — Python-facing PyBridge API for multi-part micro-voxel
//  entities carrying a MicroVoxelPartRig component.
//  Every Unity transform call marshals safely onto the main thread via
//  ScriptRunner.EnqueueAndWait, and smooth rotate_part() animations automatically
//  block Python until the hinge tween completes.
//
//  Python examples:
//    parts = device.get_part_names()
//    device.set_part_rotation("lid", -70, 0, 0)
//    device.rotate_part("turret", 0, 90, 0, 0.5)
//    device.reset_all_parts(0.3)
// ─────────────────────────────────────────────────────────────────────────────

public class MicroVoxelDeviceAPI : BaseDeviceAPI
{
    private readonly MicroVoxelPartRig _rig;
    private readonly ScriptRunner      _runner;

    public MicroVoxelDeviceAPI(MicroVoxelPartRig rig, ScriptRunner runner)
        : base(rig.DeviceName, rig.DeviceType)
    {
        _rig    = rig;
        _runner = runner;
    }

    /// <summary>Returns all named rigged part names available on this entity.</summary>
    public string[] get_part_names()
    {
        if (_runner == null) return _rig.GetPartNames();
        return _runner.EnqueueAndWait(() => _rig.GetPartNames());
    }

    /// <summary>Immediately sets the local Euler rotation (in degrees) of a named part around its authored pivot.</summary>
    public bool set_part_rotation(string partName, float x, float y, float z)
    {
        if (_runner == null) return _rig.SetPartRotation(partName, x, y, z);
        return _runner.EnqueueAndWait(() => _rig.SetPartRotation(partName, x, y, z));
    }

    /// <summary>Smoothly rotates a named part to (x, y, z) Euler degrees over <paramref name="duration"/> seconds.</summary>
    public bool rotate_part(string partName, float x, float y, float z, float duration = 0.35f)
    {
        if (_runner == null) return _rig.AnimatePartRotation(partName, x, y, z, duration);
        return _runner.EnqueueAndWait(() => _rig.AnimatePartRotation(partName, x, y, z, duration));
    }

    /// <summary>Returns the current local Euler angles [x, y, z] of a named part.</summary>
    public float[] get_part_rotation(string partName)
    {
        var euler = _runner == null
            ? _rig.GetPartRotation(partName)
            : _runner.EnqueueAndWait(() => _rig.GetPartRotation(partName));
        return new[] { euler.x, euler.y, euler.z };
    }

    /// <summary>Resets a single named part back to its rest pose (instantly or over <paramref name="duration"/> seconds).</summary>
    public bool reset_part(string partName, float duration = 0f)
    {
        if (_runner == null) return _rig.ResetPart(partName, duration);
        return _runner.EnqueueAndWait(() => _rig.ResetPart(partName, duration));
    }

    /// <summary>Resets all parts back to their rest poses (instantly or over <paramref name="duration"/> seconds).</summary>
    public void reset_all_parts(float duration = 0f)
    {
        if (_runner == null) { _rig.ResetAllParts(duration); return; }
        _runner.EnqueueAndWait(() => _rig.ResetAllParts(duration));
    }

    /// <summary>Shows or hides a named part's mesh renderer and colliders without affecting child pivots.</summary>
    public bool set_part_visible(string partName, bool visible)
    {
        if (_runner == null) return _rig.SetPartVisible(partName, visible);
        return _runner.EnqueueAndWait(() => _rig.SetPartVisible(partName, visible));
    }
}
