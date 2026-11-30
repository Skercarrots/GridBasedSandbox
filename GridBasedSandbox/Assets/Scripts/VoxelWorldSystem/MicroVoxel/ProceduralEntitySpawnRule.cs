using System;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ProceduralEntitySpawnRule — Deterministic chunk-lifecycle spawn rule for
//  exported MultiPartEntity prefabs (security cameras, hinged doors, terminals,
//  turrets, interactive props) attached to BackroomsZoneProfile or BiomeDefinition.
// ─────────────────────────────────────────────────────────────────────────────

public enum ProceduralEntityAnchor
{
    /// <summary>Backrooms floor cell directly against a flat wall (auto-rotates away from wall).</summary>
    AgainstWall = 0,
    /// <summary>Backrooms floor cell tucked into an inner 90° wall corner.</summary>
    WallCorner  = 1,
    /// <summary>Open interior floor cell (Backrooms) or flat open ground (Overworld).</summary>
    OpenFloor   = 2,
    /// <summary>Backrooms top air cell immediately beneath a solid ceiling tile (e.g., security camera).</summary>
    CeilingHang = 3,
    /// <summary>Overworld terrain surface cell above sea level.</summary>
    Surface     = 4
}

[Serializable]
public class ProceduralEntitySpawnRule
{
    [Tooltip("Descriptive name shown in the Inspector.")]
    public string ruleName = "Procedural Entity";

    [Tooltip("Exported MultiPartEntity prefab to instantiate on chunk activation.")]
    public GameObject entityPrefab;

    [Tooltip("Optional ItemData attached to the spawned PlacedItem component.")]
    public ItemData itemData;

    [Tooltip("Spatial anchor mode controlling where this entity can spawn.")]
    public ProceduralEntityAnchor anchor = ProceduralEntityAnchor.OpenFloor;

    [Tooltip("Probability [0..1] that an eligible jittered-grid candidate cell spawns this entity.")]
    [Range(0f, 1f)]
    public float probability = 0.08f;

    [Tooltip("Jittered grid cell stride in blocks (larger = sparser spawning).")]
    [Range(3, 32)]
    public int cellStride = 10;

    [Tooltip("For AgainstWall / WallCorner: rotates authored +Z away from the adjacent wall.")]
    public bool faceAwayFromWall = true;

    [Tooltip("When not wall-oriented, assigns a deterministic random 4-way cardinal Y-rotation.")]
    public bool randomRotationY = false;

    [Tooltip("Fallback fixed 4-way cardinal Y-rotation (0=+Z, 1=+X, 2=-Z, 3=-X).")]
    [Range(0, 3)]
    public byte fixedRotationY = 0;

    [Tooltip("Enforces open walkways and doorway clearance in Backrooms so entities never block paths.")]
    public bool requireOpenWalkway = true;

    [HideInInspector]
    public string managedTag;

    public int ComputeStableSalt(int ruleIndex)
    {
        unchecked
        {
            int h = 23;
            h = h * 31 + ruleIndex;
            string key = !string.IsNullOrEmpty(ruleName) ? ruleName : (entityPrefab != null ? entityPrefab.name : "entity");
            for (int i = 0; i < key.Length; i++)
                h = h * 31 + key[i];
            return h ^ 0x3C6EF372;
        }
    }
}
