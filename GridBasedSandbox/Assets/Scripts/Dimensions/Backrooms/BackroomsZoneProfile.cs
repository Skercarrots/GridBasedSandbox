using System;
using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsZoneProfile — One architectural "biome" inside the Backrooms.
//  Every number that shapes the floor plan lives here, so a dev can tune or clone
//  a zone entirely in the Inspector. Drop the asset into BackroomsGenerator.zones.
//
//  The defaults follow the reference dossier (open-plan halls, wide passages,
//  2x2 megapillars, half-wall counters, soffit beams) but nothing is enforced:
//  push the sliders to build cramped offices, endless galleries, pillar forests…
// ─────────────────────────────────────────────────────────────────────────────

public enum BackroomsZoneTheme
{
    Standard = 0,
    Poolrooms = 1
}

/// <summary>Spatial placement anchor rule for procedural Backrooms micro-voxel props.</summary>
public enum BackroomsPropAnchor
{
    /// <summary>Floor cell directly against a single flat wall (never blocks doorways or narrow corridors).</summary>
    AgainstWall = 0,
    /// <summary>Floor cell tucked into an inner 90° wall corner (two perpendicular walls + open diagonal).</summary>
    WallCorner  = 1,
    /// <summary>Open interior floor cell with all 4 cardinal neighbors walkable.</summary>
    OpenFloor   = 2,
    /// <summary>Top free-air cell immediately beneath a solid ceiling tile (e.g., exit sign, hanging fixture).</summary>
    CeilingHang = 3
}

/// <summary>
/// Inspector-authorable procedural prop placement rule attached to a <see cref="BackroomsZoneProfile"/>.
/// Baked to <see cref="BakedBackroomsPropRule"/> on the main thread during <see cref="BackroomsGenerator.Prepare"/>
/// so chunk generation remains 100% deterministic, thread-safe, and allocation-free.
/// </summary>
[Serializable]
public class BackroomsPropRule
{
    [Tooltip("Descriptive name shown in the Inspector.")]
    public string ruleName = "Prop";

    [Tooltip("Custom micro-voxel (or standard) block to place.")]
    public VoxelBlockType propBlock;

    [Tooltip("Optional multi-cell micro-voxel assembly (e.g. 2x1x1 desk). When assigned, overrides propBlock and stamps all rotated cells seamlessly across chunks.")]
    public MicroVoxelMultiBlockTemplate multiBlock;

    [Tooltip("Where in the room/hall this prop is allowed to anchor.")]
    public BackroomsPropAnchor anchor = BackroomsPropAnchor.AgainstWall;

    [Tooltip("Probability [0..1] that an eligible jittered-grid candidate cell spawns this prop.")]
    [Range(0f, 1f)]
    public float probability = 0.15f;

    [Tooltip("Jittered grid cell stride in blocks (smaller = denser placement, larger = sparser).")]
    [Range(2, 24)]
    public int cellStride = 6;

    [Tooltip("For AgainstWall / WallCorner: automatically rotates authored +Z away from the adjacent wall.")]
    public bool faceAwayFromWall = true;

    [Tooltip("When not wall-oriented, assigns a deterministic random 4-way cardinal rotation (0..3).")]
    public bool randomRotationY = false;

    [Tooltip("Fallback fixed 4-way cardinal Y-rotation (0=+Z, 1=+X, 2=-Z, 3=-X).")]
    [Range(0, 3)]
    public byte fixedRotationY = 0;

    [Tooltip("Enforces open neighbor walkways & doorway clearance so props never pinch corridors or break reachability.")]
    public bool requireOpenWalkway = true;

    [HideInInspector]
    public string managedTag;
}

/// <summary>Thread-safe value-type snapshot of a <see cref="BackroomsPropRule"/> used on worker threads.</summary>
public readonly struct BakedBackroomsPropRule
{
    public readonly byte                  BlockId;
    public readonly BakedMultiBlockCell[] MultiBlockCells;
    public readonly int                   MaxReach;
    public readonly bool                  Supports4WayRotation;
    public readonly BackroomsPropAnchor   Anchor;
    public readonly float                 Probability;
    public readonly int                   CellStride;
    public readonly bool                  FaceAwayFromWall;
    public readonly bool                  RandomRotationY;
    public readonly byte                  FixedRotationY;
    public readonly bool                  RequireOpenWalkway;
    public readonly int                   Salt;

    public bool IsMultiBlock => MultiBlockCells != null && MultiBlockCells.Length > 1;

    public BakedBackroomsPropRule(
        byte blockId, BakedMultiBlockCell[] multiBlockCells, int maxReach, bool supports4WayRotation,
        BackroomsPropAnchor anchor, float probability, int cellStride,
        bool faceAwayFromWall, bool randomRotationY, byte fixedRotationY, bool requireOpenWalkway, int salt)
    {
        BlockId              = blockId;
        MultiBlockCells      = multiBlockCells;
        MaxReach             = maxReach;
        Supports4WayRotation = supports4WayRotation;
        Anchor               = anchor;
        Probability          = probability;
        CellStride           = cellStride;
        FaceAwayFromWall     = faceAwayFromWall;
        RandomRotationY      = randomRotationY;
        FixedRotationY       = fixedRotationY;
        RequireOpenWalkway   = requireOpenWalkway;
        Salt                 = salt;
    }
}

[CreateAssetMenu(fileName = "Zone_Backrooms", menuName = "VoxelWorld/Backrooms/Zone Profile")]
public class BackroomsZoneProfile : ScriptableObject
{
    [Header("Identification")]
    [Tooltip("Friendly display name for the debug HUD / logs.")]
    public string zoneName = "Lobby Halls";

    [Tooltip("Architectural theme used for border isolation and landmark filtering.")]
    public BackroomsZoneTheme theme = BackroomsZoneTheme.Standard;

    [Tooltip("Encloses this zone behind a 2-layer perimeter wall (outer biome wall + inner zone wall) with drain-grate threshold passages.")]
    public bool isolateWithDoubleWall = false;

    [Tooltip("Relative chance of this zone being picked for a macro sector, compared to the other zones.")]
    [Range(0.1f, 10f)]
    public float selectionWeight = 1.0f;

    [Tooltip("Floor-plan algorithm used by this zone. Empty = the generator's Default Layout.")]
    public BackroomsLayoutStrategy layout;

    [Header("Halls (Open-Plan Layout)")]
    [Tooltip("Target hall edge length in blocks. 8-12 = offices/compartments, 20 = lobby halls, 28+ = colossal halls.")]
    [Range(8, 40)]
    public int hallSize = 20;

    [Tooltip("How far hall boundaries wander from a perfect grid (fraction of the hall size). 0 = rigid grid.")]
    [Range(0f, 0.35f)]
    public float hallSizeJitter = 0.2f;

    [Header("Partitions Between Halls")]
    [Tooltip("Chance that a boundary between two halls is a full-height wall (with openings). " +
             "Higher = denser walls. The rest is split between low walls and fully open boundaries.")]
    [Range(0f, 1f)]
    public float fullWallProbability = 0.3f;

    [Tooltip("Chance that a boundary is a low half-wall (see Half-Wall Height). Full + Half is clamped to 1.")]
    [Range(0f, 1f)]
    public float halfWallProbability = 0.15f;

    [Tooltip("Narrowest opening cut in a wall, in blocks. The reference dossier forbids passages under 4.")]
    [Range(1, 16)]
    public int openingWidthMin = 6;

    [Tooltip("Widest opening cut in a wall, in blocks.")]
    [Range(1, 24)]
    public int openingWidthMax = 10;

    [Tooltip("Height in blocks of half-walls (counters). The top block uses the generator's Half-Wall Cap block.")]
    [Range(1, 3)]
    public int halfWallHeight = 1;

    [Header("Soffit Beams")]
    [Tooltip("How many blocks the ceiling drops over openings and open boundaries (0 = no beams).")]
    [Range(0, 3)]
    public int beamDrop = 1;

    [Tooltip("Width in blocks of the beam strip along a boundary.")]
    [Range(1, 3)]
    public int beamThickness = 2;

    [Header("Megapillars")]
    [Tooltip("Distance in blocks between pillar lattice points (reference: 6-8).")]
    [Range(4, 16)]
    public int pillarSpacing = 7;

    [Tooltip("Pillar edge length in blocks (reference: 2).")]
    [Range(1, 4)]
    public int pillarSize = 2;

    [Tooltip("Chance that a lattice point actually receives a pillar.")]
    [Range(0f, 1f)]
    public float pillarProbability = 0.45f;

    [Tooltip("Minimum free blocks between a pillar and any wall, so pillars never block a route.")]
    [Range(1, 6)]
    public int pillarClearance = 3;

    [Header("Half-Wall Islands (counters / workstations)")]
    [Tooltip("Chance per hall of a free-standing half-wall counter (straight or L-shaped).")]
    [Range(0f, 1f)]
    public float islandProbability = 0.3f;

    [Tooltip("Shortest counter, in blocks.")]
    [Range(3, 20)]
    public int islandLengthMin = 5;

    [Tooltip("Longest counter, in blocks.")]
    [Range(3, 24)]
    public int islandLengthMax = 9;

    [Header("Ceiling Lights & Decay")]
    [Tooltip("Distance in blocks between ceiling light panels (square grid).")]
    [Range(2, 10)]
    public int lightSpacing = 4;

    [Tooltip("Chance that a dark pocket (a whole penumbra cell without lights) forms. 0 = evenly lit.")]
    [Range(0f, 1f)]
    public float penumbraProbability = 0.1f;

    [Tooltip("Edge length in blocks of one penumbra cell (reference: 8-15).")]
    [Range(6, 24)]
    public int penumbraSize = 12;

    [Tooltip("Chance per ceiling block of a missing tile exposing the dark void above.")]
    [Range(0f, 0.5f)]
    public float missingCeilingProbability = 0.03f;

    [Header("Block Overrides (optional)")]
    [Tooltip("Leave empty to use the generator's carpet block.")]
    public VoxelBlockType customCarpet;

    [Tooltip("Leave empty to use the generator's wallpaper block.")]
    public VoxelBlockType customWallpaper;

    [Tooltip("Leave empty to use the generator's ceiling block.")]
    public VoxelBlockType customCeiling;

    [Tooltip("Leave empty to use the generator's fluorescent light block.")]
    public VoxelBlockType customLight;

    [Tooltip("Floor block placed at threshold passages through isolated double-wall borders (e.g. Backrooms Drain Grate).")]
    public VoxelBlockType thresholdFloorBlock;

    [Header("Procedural Props & Furniture (Optional)")]
    [Tooltip("Deterministic ambient micro-voxel props (1x1x1 or multi-cell assemblies) scattered across rooms and halls in this zone.")]
    public List<BackroomsPropRule> propRules = new();

    [Tooltip("Deterministic chunk-lifecycle MultiPartEntity prefabs (cameras, hinged props, interactive devices) spawned when chunks activate in this zone.")]
    public List<ProceduralEntitySpawnRule> entityRules = new();

    [Header("Zone Atmosphere")]
    [Tooltip("Color temperature offset applied smoothly when the player enters this zone (-0.8 cold, +0.8 warm).")]
    [Range(-0.8f, 0.8f)]
    public float temperatureOffset = 0f;

    [Tooltip("60Hz hum volume multiplier inside this zone.")]
    [Range(0.2f, 1.5f)]
    public float humVolumeMultiplier = 1.0f;

    // Cached IDs (baked on the main thread by the generator; read off-thread)
    [System.NonSerialized] private byte _cachedCarpetId;
    [System.NonSerialized] private byte _cachedWallpaperId;
    [System.NonSerialized] private byte _cachedCeilingId;
    [System.NonSerialized] private byte _cachedLightId;
    [System.NonSerialized] private byte _cachedThresholdFloorId;
    [System.NonSerialized] private BakedBackroomsPropRule[] _bakedPropRules;
    [System.NonSerialized] private int _maxMultiBlockPropReach;
    [System.NonSerialized] private bool _idsCached;

    /// <summary>Thread-safe pre-baked prop scatter rules for worker-thread generation.</summary>
    public BakedBackroomsPropRule[] BakedPropRules => _bakedPropRules;

    /// <summary>Maximum horizontal cell reach of any multi-block prop rule in this zone (0 when all props are 1x1x1).</summary>
    public int MaxMultiBlockPropReach => _maxMultiBlockPropReach;

    /// <summary>Bakes block IDs so Generate() never touches Unity objects off-thread. Main thread only.</summary>
    public void CacheIds(byte defaultCarpet, byte defaultWallpaper, byte defaultCeiling, byte defaultLight = 23)
    {
        _cachedCarpetId = customCarpet != null ? customCarpet.blockId : defaultCarpet;
        _cachedWallpaperId = customWallpaper != null ? customWallpaper.blockId : defaultWallpaper;
        _cachedCeilingId = customCeiling != null ? customCeiling.blockId : defaultCeiling;
        _cachedLightId = customLight != null ? customLight.blockId : defaultLight;
        _cachedThresholdFloorId = thresholdFloorBlock != null ? thresholdFloorBlock.blockId : (byte)0;
        _maxMultiBlockPropReach = 0;

        if (propRules != null && propRules.Count > 0)
        {
            var baked = new List<BakedBackroomsPropRule>(propRules.Count);
            for (int i = 0; i < propRules.Count; i++)
            {
                var r = propRules[i];
                if (r == null || r.probability <= 0.0001f) continue;

                BakedMultiBlockCell[] mbCells = null;
                byte primaryId = 0;
                bool rot4 = true;
                int reach = 0;

                if (r.multiBlock != null)
                {
                    mbCells = r.multiBlock.BakeCells();
                    if (mbCells.Length == 0) continue;
                    primaryId = r.multiBlock.GetPrimaryBlockId();
                    rot4 = r.multiBlock.supports4WayRotation;
                    reach = r.multiBlock.MaxHorizontalReach();
                    if (reach > _maxMultiBlockPropReach) _maxMultiBlockPropReach = reach;
                }
                else
                {
                    if (r.propBlock == null || r.propBlock.blockId == 0) continue;
                    primaryId = r.propBlock.blockId;
                    rot4 = r.propBlock.supports4WayRotation;
                }

                int salt = StableHash(r.ruleName, primaryId, i);
                baked.Add(new BakedBackroomsPropRule(
                    primaryId,
                    mbCells,
                    reach,
                    rot4,
                    r.anchor,
                    Mathf.Clamp01(r.probability),
                    Mathf.Clamp(r.cellStride, 2, 24),
                    r.faceAwayFromWall,
                    r.randomRotationY,
                    (byte)(r.fixedRotationY & 3),
                    r.requireOpenWalkway,
                    salt));
            }
            _bakedPropRules = baked.Count > 0 ? baked.ToArray() : Array.Empty<BakedBackroomsPropRule>();
        }
        else
        {
            _bakedPropRules = Array.Empty<BakedBackroomsPropRule>();
        }

        _idsCached = true;
    }

    private static int StableHash(string text, byte blockId, int index)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + blockId;
            h = h * 31 + index;
            if (!string.IsNullOrEmpty(text))
            {
                for (int i = 0; i < text.Length; i++)
                    h = h * 31 + text[i];
            }
            return h ^ 0x5F3759DF;
        }
    }

    public byte GetEffectiveCarpet(byte defaultCarpet) => _idsCached ? _cachedCarpetId : (customCarpet != null ? customCarpet.blockId : defaultCarpet);
    public byte GetEffectiveWallpaper(byte defaultWallpaper) => _idsCached ? _cachedWallpaperId : (customWallpaper != null ? customWallpaper.blockId : defaultWallpaper);
    public byte GetEffectiveCeiling(byte defaultCeiling) => _idsCached ? _cachedCeilingId : (customCeiling != null ? customCeiling.blockId : defaultCeiling);
    public byte GetEffectiveLight(byte defaultLight) => _idsCached ? _cachedLightId : (customLight != null ? customLight.blockId : defaultLight);
    public byte GetEffectiveThresholdFloor(byte fallback = 0)
    {
        byte id = _idsCached ? _cachedThresholdFloorId : (thresholdFloorBlock != null ? thresholdFloorBlock.blockId : (byte)0);
        return id != 0 ? id : fallback;
    }

    private void OnValidate()
    {
        if (openingWidthMax < openingWidthMin) openingWidthMax = openingWidthMin;
        if (islandLengthMax < islandLengthMin) islandLengthMax = islandLengthMin;

        // Keep the partition mix a valid probability split
        if (fullWallProbability + halfWallProbability > 1f)
            halfWallProbability = 1f - fullWallProbability;
    }
}
