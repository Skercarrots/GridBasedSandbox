using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  MicroVoxelModelAsset — Pure runtime-ready ScriptableObject data model for
//  sculpted micro-voxel blocks (slabs, stairs, anvils, props) and multi-part
//  animatable entities. Zero UnityEditor dependencies so the exact same model
//  and compilation pipeline can power a future in-game UIWindow modeler.
// ─────────────────────────────────────────────────────────────────────────────

public enum MicroVoxelOutputMode
{
    StaticVoxelBlock = 0,
    MultiPartEntity  = 1
}

public enum MicroVoxelTextureMode
{
    VertexColors      = 0,
    BakedPointTexture = 1
}

public enum MicroVoxelOriginMode
{
    /// <summary>[0, 1] × [0, 1] × [0, 1] matching VoxelChunk / BurstBinaryGreedyMesher block space.</summary>
    BlockCornerZeroToOne = 0,
    /// <summary>[-0.5, 0.5] X/Z, [0, 1] Y matching SimpleObjectPlacer bottom-center placement.</summary>
    EntityBottomCenter   = 1,
    /// <summary>Mesh vertices offset by -part.pivot / resolution so rotating the GameObject pivots cleanly.</summary>
    PartPivotLocal       = 2
}

/// <summary>
/// Compact sparse override for painting a single face of a solid micro-voxel
/// without duplicating a 6-face array across every cell.
/// </summary>
[Serializable]
public struct MicroVoxelFacePaint : IEquatable<MicroVoxelFacePaint>
{
    public int  voxelIndex;
    /// <summary>0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X (matches VoxelMeshBuilder / BurstBinaryGreedyMesher).</summary>
    public byte faceDir;
    public byte colorIndex;

    public MicroVoxelFacePaint(int voxelIndex, byte faceDir, byte colorIndex)
    {
        this.voxelIndex = voxelIndex;
        this.faceDir    = faceDir;
        this.colorIndex = colorIndex;
    }

    public bool Equals(MicroVoxelFacePaint other)
        => voxelIndex == other.voxelIndex && faceDir == other.faceDir && colorIndex == other.colorIndex;
}

/// <summary>
/// A single named, hierarchically riggable micro-voxel part/bone inside a
/// <see cref="MicroVoxelModelAsset"/>.
/// </summary>
[Serializable]
public class MicroVoxelPart
{
    public int     partId       = 1;
    public string  partName     = "base";
    public int     parentPartId = -1;
    /// <summary>Pivot point in [0..resolution] sub-voxel units.</summary>
    public Vector3 pivot;
    public bool    visible      = true;

    /// <summary>
    /// Flat Y-contiguous palette-index grid of length resolution^3:
    /// index = (x * res + z) * res + y. 0 = empty, 1..255 = palette color index.
    /// </summary>
    public byte[] voxels;

    /// <summary>Optional sparse per-face paint overrides for pixel-by-pixel face painting.</summary>
    public List<MicroVoxelFacePaint> faceOverrides = new();

    // Runtime-only fast lookup for face overrides: key = (voxelIndex << 3) | (faceDir & 7)
    [NonSerialized] private Dictionary<int, byte> _faceCache;
    [NonSerialized] private bool                  _faceCacheValid;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetIndex(int x, int y, int z, int res)
        => (x * res + z) * res + y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3Int IndexToCoord(int idx, int res)
    {
        int y   = idx % res;
        int rem = idx / res;
        int z   = rem % res;
        int x   = rem / res;
        return new Vector3Int(x, y, z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FaceKey(int voxelIndex, int faceDir)
        => (voxelIndex << 3) | (faceDir & 7);

    public void EnsureStorage(int res)
    {
        int needed = res * res * res;
        if (voxels == null || voxels.Length != needed)
            voxels = new byte[needed];
        if (faceOverrides == null)
            faceOverrides = new List<MicroVoxelFacePaint>();
    }

    public void InvalidateFaceCache()
    {
        _faceCacheValid = false;
    }

    private void EnsureFaceCache()
    {
        if (_faceCacheValid) return;

        if (_faceCache == null)
            _faceCache = new Dictionary<int, byte>(faceOverrides != null ? faceOverrides.Count : 0);
        else
            _faceCache.Clear();

        if (faceOverrides != null)
        {
            for (int i = 0; i < faceOverrides.Count; i++)
            {
                var fp = faceOverrides[i];
                if (fp.colorIndex != 0 && fp.faceDir < 6)
                    _faceCache[FaceKey(fp.voxelIndex, fp.faceDir)] = fp.colorIndex;
            }
        }

        _faceCacheValid = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte GetVoxel(int x, int y, int z, int res)
    {
        if ((uint)x >= (uint)res || (uint)y >= (uint)res || (uint)z >= (uint)res)
            return 0;
        if (voxels == null) return 0;
        int idx = GetIndex(x, y, z, res);
        return (uint)idx < (uint)voxels.Length ? voxels[idx] : (byte)0;
    }

    /// <summary>
    /// Sets the whole-voxel palette index at (x, y, z). Clears any per-face overrides
    /// on that cell so whole-voxel sculpt/paint stays deterministic. Returns true if changed.
    /// </summary>
    public bool SetVoxel(int x, int y, int z, int res, byte colorIndex)
    {
        if ((uint)x >= (uint)res || (uint)y >= (uint)res || (uint)z >= (uint)res)
            return false;

        EnsureStorage(res);
        int idx = GetIndex(x, y, z, res);
        bool hadOverrides = RemoveFaceOverridesForVoxel(idx);
        if (voxels[idx] == colorIndex && !hadOverrides)
            return false;

        voxels[idx] = colorIndex;
        return true;
    }

    /// <summary>
    /// Returns the resolved palette color index for a given face (0..5) of voxel (x, y, z),
    /// or 0 if the voxel is empty.
    /// </summary>
    public byte GetFaceColor(int x, int y, int z, int faceDir, int res)
    {
        byte baseColor = GetVoxel(x, y, z, res);
        if (baseColor == 0) return 0;

        if (faceOverrides != null && faceOverrides.Count > 0)
        {
            EnsureFaceCache();
            int idx = GetIndex(x, y, z, res);
            if (_faceCache.TryGetValue(FaceKey(idx, faceDir), out byte ov) && ov != 0)
                return ov;
        }

        return baseColor;
    }

    /// <summary>
    /// Sets the color of a single face (0..5) of an existing solid voxel.
    /// Returns true if the face color actually changed.
    /// </summary>
    public bool SetFaceColor(int x, int y, int z, int faceDir, int res, byte colorIndex)
    {
        if (colorIndex == 0 || (uint)faceDir >= 6u) return false;
        if ((uint)x >= (uint)res || (uint)y >= (uint)res || (uint)z >= (uint)res)
            return false;

        EnsureStorage(res);
        int idx = GetIndex(x, y, z, res);
        byte baseColor = voxels[idx];
        if (baseColor == 0) return false;

        byte current = GetFaceColor(x, y, z, faceDir, res);
        if (current == colorIndex) return false;

        EnsureFaceCache();
        int key = FaceKey(idx, faceDir);

        // Remove any previous override entry for this (voxel, face)
        for (int i = faceOverrides.Count - 1; i >= 0; i--)
        {
            if (faceOverrides[i].voxelIndex == idx && faceOverrides[i].faceDir == faceDir)
            {
                faceOverrides.RemoveAt(i);
                break;
            }
        }

        if (colorIndex == baseColor)
        {
            _faceCache.Remove(key);
        }
        else
        {
            faceOverrides.Add(new MicroVoxelFacePaint(idx, (byte)faceDir, colorIndex));
            _faceCache[key] = colorIndex;
        }

        return true;
    }

    public bool RemoveFaceOverridesForVoxel(int voxelIndex)
    {
        if (faceOverrides == null || faceOverrides.Count == 0) return false;

        bool removed = false;
        for (int i = faceOverrides.Count - 1; i >= 0; i--)
        {
            if (faceOverrides[i].voxelIndex == voxelIndex)
            {
                faceOverrides.RemoveAt(i);
                removed = true;
            }
        }

        if (removed && _faceCacheValid && _faceCache != null)
        {
            for (int f = 0; f < 6; f++)
                _faceCache.Remove(FaceKey(voxelIndex, f));
        }

        return removed;
    }

    public void Clear(int res)
    {
        EnsureStorage(res);
        Array.Clear(voxels, 0, voxels.Length);
        faceOverrides.Clear();
        InvalidateFaceCache();
    }

    public int CountSolidVoxels()
    {
        if (voxels == null) return 0;
        int count = 0;
        for (int i = 0; i < voxels.Length; i++)
            if (voxels[i] != 0) count++;
        return count;
    }

    public MicroVoxelPart Clone(int newPartId, int res)
    {
        EnsureStorage(res);
        var copy = new MicroVoxelPart
        {
            partId        = newPartId,
            partName      = partName + "_Copy",
            parentPartId  = parentPartId,
            pivot         = pivot,
            visible       = visible,
            voxels        = (byte[])voxels.Clone(),
            faceOverrides = new List<MicroVoxelFacePaint>(faceOverrides)
        };
        return copy;
    }
}

[CreateAssetMenu(fileName = "MicroVoxel_New", menuName = "VoxelWorld/Micro-Voxel Model")]
public class MicroVoxelModelAsset : ScriptableObject
{
    public const int MinResolution     = 8;
    public const int DefaultResolution = 16;
    public const int MaxResolution     = 32;

    [Header("Model Configuration")]
    [Tooltip("Sub-voxel resolution per 1×1×1 Unity world unit (8, 16, or 32).")]
    public int resolution = DefaultResolution;

    [Tooltip("Target export pipeline: Static World Voxel Block (BRG) or Multi-Part Animatable Entity Prefab.")]
    public MicroVoxelOutputMode outputMode = MicroVoxelOutputMode.StaticVoxelBlock;

    [Tooltip("VertexColors (recommended for Static Blocks / zero texture switches) or BakedPointTexture (recommended for pixel-art Entities).")]
    public MicroVoxelTextureMode textureMode = MicroVoxelTextureMode.VertexColors;

    [Tooltip("Applies subtle Minecraft-style micro-voxel corner ambient occlusion during mesh compilation.")]
    public bool enableMicroAO = true;

    [Header("Palette (Index 0 = Empty, 1..255 = Colors)")]
    public List<Color32> palette = new();

    [Tooltip("Optional per-palette-index self-lit emissive flags (parallel to palette; index 0 reserved). When any entry is true, only those faces render emissive.")]
    public List<bool> paletteEmissive = new();

    [Header("Parts / Hierarchy")]
    public List<MicroVoxelPart> parts = new();
    public int nextPartId = 1;

    [Header("Linked Export Assets (One-Click Re-Export)")]
    public VoxelBlockType linkedBlockType;
    public ItemData       linkedItemData;
    public GameObject     linkedPrefab;
    public Mesh           linkedCompiledMesh;
    public Texture2D      linkedTexture;
    public Material       linkedMaterial;

    [Header("Multi-Part Entity PyBridge Options")]
    public bool   attachScriptableRig    = false;
    public string scriptableDeviceType   = "device";
    public string scriptableVariableName = "device";

    private void OnEnable()
    {
        EnsureValid();
    }

    public static int SanitizeResolution(int res)
    {
        if (res <= 8) return 8;
        if (res <= 16) return 16;
        return 32;
    }

    public void EnsureValid()
    {
        resolution = SanitizeResolution(resolution);

        if (palette == null || palette.Count < 2)
        {
            palette = CreateDefaultPalette();
        }
        else
        {
            palette[0] = new Color32(0, 0, 0, 0);
        }

        if (paletteEmissive == null)
            paletteEmissive = new List<bool>();
        if (paletteEmissive.Count > 0)
            paletteEmissive[0] = false;

        if (parts == null)
            parts = new List<MicroVoxelPart>();

        if (parts.Count == 0)
        {
            var root = new MicroVoxelPart
            {
                partId       = Mathf.Max(1, nextPartId++),
                partName     = "base",
                parentPartId = -1,
                pivot        = new Vector3(resolution * 0.5f, 0f, resolution * 0.5f),
                visible      = true
            };
            root.EnsureStorage(resolution);
            parts.Add(root);
        }
        else
        {
            int maxId = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (p == null)
                {
                    p = new MicroVoxelPart { partId = ++maxId, partName = $"part_{i}" };
                    parts[i] = p;
                }
                if (p.partId <= 0) p.partId = ++maxId;
                if (p.partId > maxId) maxId = p.partId;
                if (string.IsNullOrWhiteSpace(p.partName)) p.partName = $"part_{p.partId}";
                p.EnsureStorage(resolution);
            }
            if (nextPartId <= maxId) nextPartId = maxId + 1;
        }
    }

    public void InvalidateAllFaceCaches()
    {
        if (parts == null) return;
        for (int i = 0; i < parts.Count; i++)
            parts[i]?.InvalidateFaceCache();
    }

    public static List<Color32> CreateDefaultPalette()
    {
        return new List<Color32>
        {
            new Color32(0,   0,   0,   0),   // 0: Empty (reserved)
            // Stone & Metal neutrals
            new Color32(150, 154, 160, 255), // 1: Light Stone
            new Color32(116, 120, 128, 255), // 2: Cobble Gray
            new Color32(82,  86,  94,  255), // 3: Dark Slate
            new Color32(52,  55,  62,  255), // 4: Iron Dark / Anvil
            new Color32(32,  34,  38,  255), // 5: Charcoal
            new Color32(236, 238, 242, 255), // 6: Off-White
            // Wood & Earth
            new Color32(186, 146, 98,  255), // 7: Light Oak
            new Color32(148, 106, 64,  255), // 8: Planks Brown
            new Color32(104, 70,  42,  255), // 9: Dark Bark
            new Color32(134, 96,  67,  255), // 10: Dirt
            new Color32(218, 200, 146, 255), // 11: Sand / Sandstone
            new Color32(174, 114, 86,  255), // 12: Terracotta / Brick
            // Nature & Foliage
            new Color32(102, 168, 72,  255), // 13: Grass Green
            new Color32(64,  124, 52,  255), // 14: Leaf Green
            new Color32(42,  86,  44,  255), // 15: Deep Pine
            // Industrial & Robotics accents
            new Color32(214, 174, 62,  255), // 16: Gold / Brass
            new Color32(204, 122, 66,  255), // 17: Copper / Rust
            new Color32(202, 60,  58,  255), // 18: Crimson Red
            new Color32(232, 134, 42,  255), // 19: Hazard Orange
            new Color32(240, 212, 76,  255), // 20: Caution Yellow
            new Color32(72,  188, 198, 255), // 21: Cyan / Glass Tint
            new Color32(66,  122, 206, 255), // 22: Cobalt Blue
            new Color32(138, 86,  188, 255), // 23: Violet
            new Color32(214, 204, 152, 255), // 24: Backrooms Wallpaper
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Color32 GetColor(byte paletteIndex)
    {
        if (paletteIndex == 0 || palette == null || paletteIndex >= palette.Count)
            return new Color32(255, 0, 255, 255);
        Color32 c = palette[paletteIndex];
        c.a = 255;
        return c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsColorEmissive(byte paletteIndex)
    {
        return paletteIndex != 0 &&
               paletteEmissive != null &&
               paletteIndex < paletteEmissive.Count &&
               paletteEmissive[paletteIndex];
    }

    public bool HasAnyEmissivePaletteColors()
    {
        if (paletteEmissive == null || paletteEmissive.Count <= 1) return false;
        int limit = palette != null ? Mathf.Min(paletteEmissive.Count, palette.Count) : paletteEmissive.Count;
        for (int i = 1; i < limit; i++)
        {
            if (paletteEmissive[i]) return true;
        }
        return false;
    }

    public void SetColorEmissive(byte paletteIndex, bool emissive)
    {
        if (paletteIndex == 0) return;
        EnsureValid();
        if (paletteIndex >= palette.Count) return;

        while (paletteEmissive.Count < palette.Count)
            paletteEmissive.Add(false);
        paletteEmissive[paletteIndex] = emissive;
    }

    public byte FindOrAddColor(Color32 color)
    {
        EnsureValid();
        color.a = 255;

        for (int i = 1; i < palette.Count; i++)
        {
            Color32 p = palette[i];
            if (p.r == color.r && p.g == color.g && p.b == color.b)
                return (byte)i;
        }

        if (palette.Count < 256)
        {
            palette.Add(color);
            return (byte)(palette.Count - 1);
        }

        // Palette full (255 colors): pick closest Euclidean RGB color
        int bestIdx = 1;
        int bestDist = int.MaxValue;
        for (int i = 1; i < palette.Count; i++)
        {
            Color32 p = palette[i];
            int dr = p.r - color.r;
            int dg = p.g - color.g;
            int db = p.b - color.b;
            int d  = dr * dr + dg * dg + db * db;
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx  = i;
            }
        }
        return (byte)bestIdx;
    }

    public MicroVoxelPart FindPartById(int partId)
    {
        if (parts == null) return null;
        for (int i = 0; i < parts.Count; i++)
            if (parts[i] != null && parts[i].partId == partId)
                return parts[i];
        return null;
    }

    public int FindPartIndexById(int partId)
    {
        if (parts == null) return -1;
        for (int i = 0; i < parts.Count; i++)
            if (parts[i] != null && parts[i].partId == partId)
                return i;
        return -1;
    }

    public MicroVoxelPart AddPart(string name, int parentPartId = -1)
    {
        EnsureValid();
        var part = new MicroVoxelPart
        {
            partId       = nextPartId++,
            partName     = string.IsNullOrWhiteSpace(name) ? $"part_{nextPartId - 1}" : name.Trim(),
            parentPartId = parentPartId,
            pivot        = new Vector3(resolution * 0.5f, 0f, resolution * 0.5f),
            visible      = true
        };
        part.EnsureStorage(resolution);
        parts.Add(part);
        return part;
    }

    public bool RemovePart(int partId)
    {
        EnsureValid();
        if (parts.Count <= 1) return false;

        int idx = FindPartIndexById(partId);
        if (idx < 0) return false;

        int parentOfRemoved = parts[idx].parentPartId;
        parts.RemoveAt(idx);

        // Reparent any children to the deleted part's parent
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].parentPartId == partId)
                parts[i].parentPartId = parentOfRemoved;
        }
        return true;
    }

    /// <summary>Returns true if parenting <paramref name="partId"/> under <paramref name="newParentPartId"/> is valid and cycle-free.</summary>
    public bool CanSetParent(int partId, int newParentPartId)
    {
        if (newParentPartId < 0) return true; // root
        if (partId == newParentPartId) return false;

        int cursor = newParentPartId;
        int guard = 0;
        while (cursor >= 0 && guard++ < 128)
        {
            if (cursor == partId) return false; // cycle detected
            var parent = FindPartById(cursor);
            if (parent == null) break;
            cursor = parent.parentPartId;
        }
        return true;
    }

    public bool SetPartParent(int partId, int newParentPartId)
    {
        var part = FindPartById(partId);
        if (part == null || !CanSetParent(partId, newParentPartId)) return false;
        if (part.parentPartId == newParentPartId) return false;
        part.parentPartId = newParentPartId;
        return true;
    }

    public bool MovePartOrder(int partIndex, int delta)
    {
        EnsureValid();
        int target = partIndex + delta;
        if ((uint)partIndex >= (uint)parts.Count || (uint)target >= (uint)parts.Count || partIndex == target)
            return false;
        (parts[partIndex], parts[target]) = (parts[target], parts[partIndex]);
        return true;
    }

    public int GetPartDepth(int partId)
    {
        int depth = 0;
        var cur = FindPartById(partId);
        int guard = 0;
        while (cur != null && cur.parentPartId >= 0 && guard++ < 64)
        {
            var parent = FindPartById(cur.parentPartId);
            if (parent == null) break;
            depth++;
            cur = parent;
        }
        return depth;
    }

    /// <summary>
    /// Computes hierarchical model-space TRS matrices for all parts compiled with
    /// <see cref="MicroVoxelOriginMode.PartPivotLocal"/>, applying optional per-part preview Euler rotations.
    /// At zero rotation, every part transforms back into exact [0..1]^3 model space.
    /// </summary>
    public void ComputePartWorldMatrices(
        Dictionary<int, Vector3> previewEulerByPartId,
        Dictionary<int, Matrix4x4> outMatricesByPartId)
    {
        EnsureValid();
        outMatricesByPartId.Clear();

        float invRes = 1f / resolution;
        var resolving = new HashSet<int>();

        Matrix4x4 Resolve(MicroVoxelPart part)
        {
            if (outMatricesByPartId.TryGetValue(part.partId, out Matrix4x4 cached))
                return cached;

            if (!resolving.Add(part.partId))
                return Matrix4x4.identity; // cycle guard

            Vector3 pivotM = part.pivot * invRes;
            Vector3 euler = (previewEulerByPartId != null && previewEulerByPartId.TryGetValue(part.partId, out Vector3 e))
                ? e
                : Vector3.zero;
            Quaternion localRot = Quaternion.Euler(euler);

            Matrix4x4 world;
            MicroVoxelPart parent = part.parentPartId >= 0 ? FindPartById(part.parentPartId) : null;
            if (parent != null)
            {
                Matrix4x4 parentWorld = Resolve(parent);
                Vector3 localPos = (part.pivot - parent.pivot) * invRes;
                world = parentWorld * Matrix4x4.TRS(localPos, localRot, Vector3.one);
            }
            else
            {
                world = Matrix4x4.TRS(pivotM, localRot, Vector3.one);
            }

            resolving.Remove(part.partId);
            outMatricesByPartId[part.partId] = world;
            return world;
        }

        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] != null) Resolve(parts[i]);
        }
    }

    /// <summary>Computes the inclusive sub-voxel bounds [min..max] of solid voxels in a part.</summary>
    public bool TryComputePartSubVoxelBounds(MicroVoxelPart part, out Vector3 minSub, out Vector3 maxSub)
    {
        minSub = Vector3.zero;
        maxSub = Vector3.zero;
        if (part == null || part.voxels == null) return false;

        int res = resolution;
        int minX = res, minY = res, minZ = res;
        int maxX = -1,  maxY = -1,  maxZ = -1;

        for (int x = 0; x < res; x++)
        for (int z = 0; z < res; z++)
        for (int y = 0; y < res; y++)
        {
            if (part.GetVoxel(x, y, z, res) == 0) continue;
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }

        if (maxX < 0) return false;
        minSub = new Vector3(minX, minY, minZ);
        maxSub = new Vector3(maxX + 1, maxY + 1, maxZ + 1);
        return true;
    }

    /// <summary>
    /// Reassigns all solid voxels (and their per-face paint overrides) inside inclusive [a..b]
    /// from any other visible part into <paramref name="targetPart"/>.
    /// </summary>
    public bool ReassignBoxToPart(MicroVoxelPart targetPart, Vector3Int a, Vector3Int b, bool visibleSourcesOnly = true)
    {
        EnsureValid();
        if (targetPart == null) return false;

        int res = resolution;
        int minX = Mathf.Clamp(Mathf.Min(a.x, b.x), 0, res - 1);
        int maxX = Mathf.Clamp(Mathf.Max(a.x, b.x), 0, res - 1);
        int minY = Mathf.Clamp(Mathf.Min(a.y, b.y), 0, res - 1);
        int maxY = Mathf.Clamp(Mathf.Max(a.y, b.y), 0, res - 1);
        int minZ = Mathf.Clamp(Mathf.Min(a.z, b.z), 0, res - 1);
        int maxZ = Mathf.Clamp(Mathf.Max(a.z, b.z), 0, res - 1);

        bool movedAny = false;
        for (int p = 0; p < parts.Count; p++)
        {
            var src = parts[p];
            if (src == null || src == targetPart || (visibleSourcesOnly && !src.visible)) continue;

            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
            for (int y = minY; y <= maxY; y++)
            {
                byte col = src.GetVoxel(x, y, z, res);
                if (col == 0) continue;

                // Preserve per-face paint overrides while moving the voxel
                byte[] faceCols = new byte[6];
                for (int f = 0; f < 6; f++)
                    faceCols[f] = src.GetFaceColor(x, y, z, f, res);

                src.SetVoxel(x, y, z, res, 0);
                targetPart.SetVoxel(x, y, z, res, col);
                for (int f = 0; f < 6; f++)
                {
                    if (faceCols[f] != 0 && faceCols[f] != col)
                        targetPart.SetFaceColor(x, y, z, f, res, faceCols[f]);
                }

                movedAny = true;
            }
        }

        return movedAny;
    }

    /// <summary>
    /// Proportionally resamples all parts and pivots to a new valid resolution (8, 16, or 32).
    /// </summary>
    public void ResizeResolution(int newResolution)
    {
        EnsureValid();
        newResolution = SanitizeResolution(newResolution);
        if (newResolution == resolution) return;

        int oldRes = resolution;
        float ratio = (float)newResolution / oldRes;

        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            var newVoxels = new byte[newResolution * newResolution * newResolution];
            var newOverrides = new List<MicroVoxelFacePaint>();

            for (int x = 0; x < newResolution; x++)
            {
                int sx = Mathf.Clamp(Mathf.FloorToInt(x / ratio), 0, oldRes - 1);
                for (int z = 0; z < newResolution; z++)
                {
                    int sz = Mathf.Clamp(Mathf.FloorToInt(z / ratio), 0, oldRes - 1);
                    for (int y = 0; y < newResolution; y++)
                    {
                        int sy = Mathf.Clamp(Mathf.FloorToInt(y / ratio), 0, oldRes - 1);
                        byte baseCol = part.GetVoxel(sx, sy, sz, oldRes);
                        if (baseCol == 0) continue;

                        int dstIdx = MicroVoxelPart.GetIndex(x, y, z, newResolution);
                        newVoxels[dstIdx] = baseCol;

                        for (int f = 0; f < 6; f++)
                        {
                            byte fc = part.GetFaceColor(sx, sy, sz, f, oldRes);
                            if (fc != 0 && fc != baseCol)
                                newOverrides.Add(new MicroVoxelFacePaint(dstIdx, (byte)f, fc));
                        }
                    }
                }
            }

            part.voxels        = newVoxels;
            part.faceOverrides = newOverrides;
            part.pivot        *= ratio;
            part.InvalidateFaceCache();
        }

        resolution = newResolution;
    }

    /// <summary>
    /// Flattens all (or visible) parts into a single resolution^3 grid and combined face-override lookup.
    /// Later parts overwrite earlier parts on overlapping cells.
    /// </summary>
    public byte[] BuildCombinedGrid(bool visibleOnly, out Dictionary<int, byte> combinedFaceOverrides)
    {
        EnsureValid();
        int res = resolution;
        int len = res * res * res;
        var grid = new byte[len];
        combinedFaceOverrides = null;

        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            if (part == null || (visibleOnly && !part.visible)) continue;
            part.EnsureStorage(res);

            byte[] src = part.voxels;
            for (int i = 0; i < len; i++)
            {
                byte v = src[i];
                if (v == 0) continue;

                grid[i] = v;
                if (combinedFaceOverrides != null)
                {
                    for (int f = 0; f < 6; f++)
                        combinedFaceOverrides.Remove(MicroVoxelPart.FaceKey(i, f));
                }
            }

            if (part.faceOverrides != null && part.faceOverrides.Count > 0)
            {
                combinedFaceOverrides ??= new Dictionary<int, byte>(part.faceOverrides.Count);
                for (int i = 0; i < part.faceOverrides.Count; i++)
                {
                    var fp = part.faceOverrides[i];
                    if ((uint)fp.voxelIndex < (uint)len && src[fp.voxelIndex] != 0 && fp.colorIndex != 0 && fp.faceDir < 6)
                        combinedFaceOverrides[MicroVoxelPart.FaceKey(fp.voxelIndex, fp.faceDir)] = fp.colorIndex;
                }
            }
        }

        return grid;
    }

    /// <summary>
    /// Computes the exact 6-bit outer-face occlusion mask across all parts:
    /// bit 0=+Y, 1=-Y, 2=+Z, 3=-Z, 4=-X, 5=+X.
    /// A bit is 1 iff every single cell (res × res) on that outer boundary face is solid.
    /// </summary>
    public byte ComputeFaceOcclusionMask()
    {
        byte[] grid = BuildCombinedGrid(visibleOnly: false, out _);
        return ComputeFaceOcclusionMask(grid, resolution);
    }

    public static byte ComputeFaceOcclusionMask(byte[] grid, int res)
    {
        if (grid == null || grid.Length < res * res * res) return 0;

        byte mask = 0;

        // 0: +Y (y = res - 1)
        if (IsPlaneFullySolidY(grid, res, res - 1)) mask |= 1 << 0;
        // 1: -Y (y = 0)
        if (IsPlaneFullySolidY(grid, res, 0))       mask |= 1 << 1;
        // 2: +Z (z = res - 1)
        if (IsPlaneFullySolidZ(grid, res, res - 1)) mask |= 1 << 2;
        // 3: -Z (z = 0)
        if (IsPlaneFullySolidZ(grid, res, 0))       mask |= 1 << 3;
        // 4: -X (x = 0)
        if (IsPlaneFullySolidX(grid, res, 0))       mask |= 1 << 4;
        // 5: +X (x = res - 1)
        if (IsPlaneFullySolidX(grid, res, res - 1)) mask |= 1 << 5;

        return mask;
    }

    private static bool IsPlaneFullySolidY(byte[] grid, int res, int y)
    {
        for (int x = 0; x < res; x++)
        for (int z = 0; z < res; z++)
            if (grid[(x * res + z) * res + y] == 0) return false;
        return true;
    }

    private static bool IsPlaneFullySolidZ(byte[] grid, int res, int z)
    {
        for (int x = 0; x < res; x++)
        {
            int col = (x * res + z) * res;
            for (int y = 0; y < res; y++)
                if (grid[col + y] == 0) return false;
        }
        return true;
    }

    private static bool IsPlaneFullySolidX(byte[] grid, int res, int x)
    {
        for (int z = 0; z < res; z++)
        {
            int col = (x * res + z) * res;
            for (int y = 0; y < res; y++)
                if (grid[col + y] == 0) return false;
        }
        return true;
    }

    public int TotalSolidVoxelCount(bool visibleOnly = false)
    {
        if (parts == null) return 0;
        int total = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p == null || (visibleOnly && !p.visible)) continue;
            total += p.CountSolidVoxels();
        }
        return total;
    }
}
