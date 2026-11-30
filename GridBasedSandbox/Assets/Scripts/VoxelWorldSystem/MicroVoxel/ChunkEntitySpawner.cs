using System;
using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ChunkEntitySpawner — Deterministic, seed-driven chunk-lifecycle spawner
//  for exported MultiPartEntity prefabs (security cameras, hinged doors,
//  terminals, interactive props).
//
//  • Runs on the main thread when a chunk column activates in VoxelWorldManager.
//  • Checks both VoxelWorldManager/chunk solid voxels AND GridSystem occupancy
//    so entities never overlap walls, static micro-voxel props, or placed items.
//  • Cleans up unmodified procedural entities on chunk unload so reloading
//    chunks produces identical deterministic placements with zero duplicates.
//  • Preserves player-moved entities and suppresses re-spawning of destroyed or
//    moved entities at their original spawn cells.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class ChunkEntitySpawner
{
    public struct SpawnedEntityRecord
    {
        public Vector3Int GridPos;
        public Vector3    SpawnWorldPos;
        public GameObject Instance;
    }

    private readonly Dictionary<Vector2Int, List<SpawnedEntityRecord>> _byChunk = new();
    private readonly HashSet<Vector3Int> _suppressedCells = new();
    private readonly List<Vector2Int>    _scratchKeys     = new();

    public int ActiveChunkCount    => _byChunk.Count;
    public int SuppressedCellCount => _suppressedCells.Count;

    public int ActiveEntityCount
    {
        get
        {
            int count = 0;
            foreach (var list in _byChunk.Values)
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Instance != null) count++;
            }
            return count;
        }
    }

    public IReadOnlyList<SpawnedEntityRecord> GetChunkRecords(Vector2Int coord)
        => _byChunk.TryGetValue(coord, out var list) ? list : null;

    public bool IsCellSuppressed(Vector3Int gridPos) => _suppressedCells.Contains(gridPos);

    /// <summary>
    /// Deterministically spawns procedural MultiPartEntity prefabs for an activated chunk column.
    /// Safe against duplicate activation calls for the same chunk coordinate.
    /// </summary>
    public int OnChunkActivated(
        Vector2Int coord,
        VoxelChunkData chunkData,
        WorldGenerator generator,
        VoxelWorldSettings settings,
        int seed,
        GridSystem gridSystem,
        Transform parentContainer = null,
        Func<int, int, int, bool> isSolidBlockCheck = null,
        Func<int, int, int, Color> sampleBlockLight = null)
    {
        if (chunkData == null || generator == null || settings == null)
            return 0;

        // Guard against double-spawning on an already active chunk
        if (_byChunk.ContainsKey(coord))
            return 0;

        if (generator is BackroomsGenerator brGen)
        {
            if (!HasAnyBackroomsEntityRules(brGen)) return 0;
            return SpawnForBackroomsChunk(coord, chunkData, brGen, settings, seed, gridSystem, parentContainer, isSolidBlockCheck, sampleBlockLight);
        }

        if (generator is OverworldGenerator owGen)
        {
            if (!HasAnyOverworldEntityRules(owGen)) return 0;
            return SpawnForOverworldChunk(coord, chunkData, owGen, settings, seed, gridSystem, parentContainer, isSolidBlockCheck, sampleBlockLight);
        }

        return 0;
    }

    /// <summary>
    /// Cleans up unmodified procedural entities belonging to <paramref name="coord"/> on chunk unload.
    /// Any entity that was moved or destroyed since spawning is recorded in <see cref="_suppressedCells"/>
    /// so reloading the chunk will neither duplicate nor resurrect it.
    /// </summary>
    public void OnChunkUnloaded(Vector2Int coord, GridSystem gridSystem)
    {
        if (!_byChunk.TryGetValue(coord, out var records))
            return;

        _byChunk.Remove(coord);

        for (int i = 0; i < records.Count; i++)
        {
            var rec = records[i];
            if (rec.Instance == null)
            {
                // Destroyed or picked up by player — suppress future respawn at this cell
                _suppressedCells.Add(rec.GridPos);
                continue;
            }

            float movedSq = (rec.Instance.transform.position - rec.SpawnWorldPos).sqrMagnitude;
            if (movedSq > 0.04f) // Moved > 0.2m (e.g. by PyBridge / VoxelGridMotor / player)
            {
                _suppressedCells.Add(rec.GridPos);
                gridSystem?.ReleaseCellWithoutDestroy(rec.GridPos, rec.Instance);
                continue;
            }

            // Unmodified procedural entity — release cell and destroy cleanly
            gridSystem?.ReleaseCellWithoutDestroy(rec.GridPos, rec.Instance);
            DestroySafe(rec.Instance);
        }
    }

    /// <summary>
    /// Destroys all tracked procedural entities across all active chunks (used on dimension switch or teardown).
    /// </summary>
    public void ClearAll(GridSystem gridSystem, bool clearSuppressions = true)
    {
        _scratchKeys.Clear();
        foreach (var k in _byChunk.Keys) _scratchKeys.Add(k);

        for (int k = 0; k < _scratchKeys.Count; k++)
        {
            if (!_byChunk.TryGetValue(_scratchKeys[k], out var records)) continue;
            for (int i = 0; i < records.Count; i++)
            {
                var rec = records[i];
                if (rec.Instance != null)
                {
                    gridSystem?.ReleaseCellWithoutDestroy(rec.GridPos, rec.Instance);
                    DestroySafe(rec.Instance);
                }
            }
        }

        _byChunk.Clear();
        if (clearSuppressions)
            _suppressedCells.Clear();
    }

    // ── Backrooms Deterministic Entity Pass ──────────────────────────────────

    private int SpawnForBackroomsChunk(
        Vector2Int coord,
        VoxelChunkData data,
        BackroomsGenerator brGen,
        VoxelWorldSettings settings,
        int seed,
        GridSystem gridSystem,
        Transform parentContainer,
        Func<int, int, int, bool> isSolidBlockCheck,
        Func<int, int, int, Color> sampleBlockLight)
    {
        int width   = data.Width;
        int originX = data.WorldOriginX;
        int originZ = data.WorldOriginZ;
        int hFree   = brGen.FreeHeight;

        int floorWorldY    = 1;
        int firstAirWorldY = 2;
        int lastAirWorldY  = 1 + hFree;
        int ceilingWorldY  = 2 + hFree;

        int yCarpet   = settings.WorldYToLocal(floorWorldY);
        int yFirstAir = settings.WorldYToLocal(firstAirWorldY);
        int yLastAir  = settings.WorldYToLocal(lastAirWorldY);
        int yCeiling  = settings.WorldYToLocal(ceilingWorldY);

        byte waterId = (settings.waterBlock != null && settings.waterBlock.blockId != 0)
            ? settings.waterBlock.blockId
            : brGen.WaterId;

        List<SpawnedEntityRecord> spawned = null;

        for (int lx = 0; lx < width; lx++)
        {
            int wx = originX + lx;
            for (int lz = 0; lz < width; lz++)
            {
                int wz = originZ + lz;
                if (wx >= -1 && wx <= 7 && wz >= -1 && wz <= 7) continue; // Arrival room safety buffer

                BackroomsCellInfo cell = brGen.EvaluateCell(wx, wz, seed);
                var rules = cell.zone != null ? cell.zone.entityRules : null;
                if (rules == null || rules.Count == 0) continue;

                if (cell.isSolidWall || cell.isDoorway || cell.isArrivalRoom || cell.isIsolatedBorder ||
                    cell.poolDepth > 0 || cell.spec.wallHeight > 0)
                    continue;

                bool neighborsSampled = false;
                bool wallN = false, wallS = false, wallE = false, wallW = false;
                bool openN = false, openS = false, openE = false, openW = false;
                bool anyDoorwayNeighbor = false;
                int wallCount = 0, openCount = 0;

                for (int r = 0; r < rules.Count; r++)
                {
                    ProceduralEntitySpawnRule rule = rules[r];
                    if (rule == null || rule.entityPrefab == null || rule.probability <= 0f)
                        continue;

                    int stride = Mathf.Clamp(rule.cellStride, 3, 32);
                    int salt   = rule.ComputeStableSalt(r);
                    int gx     = FloorDiv(wx, stride);
                    int gz     = FloorDiv(wz, stride);

                    int gridHash = DeterministicRng.Hash(seed, gx, gz, salt);
                    int candX = gx * stride + ((gridHash & 0x7FFF) % stride);
                    int candZ = gz * stride + (((gridHash >> 15) & 0x7FFF) % stride);
                    if (wx != candX || wz != candZ) continue;

                    int probHash = DeterministicRng.Hash(seed, wx, wz, salt ^ 0x517CC1B7);
                    float roll = (probHash & 0xFFFF) / 65536f;
                    if (roll >= rule.probability) continue;

                    int targetWorldY;
                    byte chosenRot = rule.randomRotationY
                        ? (byte)((probHash >> 16) & 3)
                        : (byte)(rule.fixedRotationY & 3);

                    if (rule.anchor == ProceduralEntityAnchor.CeilingHang)
                    {
                        if (yLastAir <= yFirstAir + 1 || yLastAir < 0 || yLastAir >= data.Height) continue;
                        if (yCeiling < 0 || yCeiling >= data.Height) continue;
                        if (cell.isLight || data.GetBlock(lx, yCeiling, lz) == 0) continue;
                        if (data.GetBlock(lx, yLastAir, lz) != 0) continue;

                        targetWorldY = lastAirWorldY;
                    }
                    else
                    {
                        if (yFirstAir < 0 || yFirstAir >= data.Height || yCarpet < 0 || yCarpet >= data.Height) continue;
                        byte floorId = data.GetBlock(lx, yCarpet, lz);
                        if (floorId == 0 || floorId == waterId) continue;
                        if (data.GetBlock(lx, yFirstAir, lz) != 0) continue;

                        if (!neighborsSampled)
                        {
                            neighborsSampled = true;
                            var cN = brGen.EvaluateCell(wx, wz + 1, seed);
                            var cS = brGen.EvaluateCell(wx, wz - 1, seed);
                            var cE = brGen.EvaluateCell(wx + 1, wz, seed);
                            var cW = brGen.EvaluateCell(wx - 1, wz, seed);

                            wallN = cN.isSolidWall || cN.spec.wallHeight >= 2;
                            wallS = cS.isSolidWall || cS.spec.wallHeight >= 2;
                            wallE = cE.isSolidWall || cE.spec.wallHeight >= 2;
                            wallW = cW.isSolidWall || cW.spec.wallHeight >= 2;

                            openN = !cN.isSolidWall && cN.spec.wallHeight == 0 && cN.poolDepth == 0;
                            openS = !cS.isSolidWall && cS.spec.wallHeight == 0 && cS.poolDepth == 0;
                            openE = !cE.isSolidWall && cE.spec.wallHeight == 0 && cE.poolDepth == 0;
                            openW = !cW.isSolidWall && cW.spec.wallHeight == 0 && cW.poolDepth == 0;

                            anyDoorwayNeighbor = cN.isDoorway || cS.isDoorway || cE.isDoorway || cW.isDoorway;
                            wallCount = (wallN ? 1 : 0) + (wallS ? 1 : 0) + (wallE ? 1 : 0) + (wallW ? 1 : 0);
                            openCount = (openN ? 1 : 0) + (openS ? 1 : 0) + (openE ? 1 : 0) + (openW ? 1 : 0);
                        }

                        if (rule.requireOpenWalkway)
                        {
                            if (anyDoorwayNeighbor) continue;
                            if ((wallN && wallS) || (wallE && wallW)) continue;
                        }

                        bool anchorMatch = false;
                        switch (rule.anchor)
                        {
                            case ProceduralEntityAnchor.AgainstWall:
                                if (wallCount == 1 && (!rule.requireOpenWalkway || openCount >= 3))
                                {
                                    anchorMatch = true;
                                    if (rule.faceAwayFromWall)
                                    {
                                        if (wallS)      chosenRot = 0;
                                        else if (wallW) chosenRot = 1;
                                        else if (wallN) chosenRot = 2;
                                        else            chosenRot = 3;
                                    }
                                }
                                break;

                            case ProceduralEntityAnchor.WallCorner:
                                if (wallCount == 2 && !(wallN && wallS) && !(wallE && wallW) && (!rule.requireOpenWalkway || openCount == 2))
                                {
                                    if (rule.requireOpenWalkway)
                                    {
                                        var cDiag = brGen.EvaluateCell(wx + (wallE ? -1 : 1), wz + (wallN ? -1 : 1), seed);
                                        if (cDiag.isSolidWall || cDiag.spec.wallHeight > 0 || cDiag.poolDepth > 0)
                                            break;
                                    }
                                    anchorMatch = true;
                                    if (rule.faceAwayFromWall)
                                    {
                                        bool pickZ = ((probHash >> 18) & 1) == 0;
                                        chosenRot = pickZ ? (wallS ? (byte)0 : (byte)2) : (wallW ? (byte)1 : (byte)3);
                                    }
                                }
                                break;

                            case ProceduralEntityAnchor.OpenFloor:
                            case ProceduralEntityAnchor.Surface:
                                if (wallCount == 0 && openCount == 4)
                                    anchorMatch = true;
                                break;
                        }

                        if (!anchorMatch) continue;
                        targetWorldY = firstAirWorldY;
                    }

                    var gridPos = new Vector3Int(wx, targetWorldY, wz);
                    if (!CanSpawnAtCell(gridPos, data, settings, gridSystem, isSolidBlockCheck))
                        continue;

                    spawned ??= new List<SpawnedEntityRecord>(4);
                    spawned.Add(InstantiateEntity(rule, gridPos, chosenRot, gridSystem, parentContainer, sampleBlockLight));
                    break; // At most one entity per column
                }
            }
        }

        if (spawned != null && spawned.Count > 0)
        {
            _byChunk[coord] = spawned;
            return spawned.Count;
        }
        return 0;
    }

    // ── Overworld Deterministic Entity Pass ──────────────────────────────────

    private int SpawnForOverworldChunk(
        Vector2Int coord,
        VoxelChunkData data,
        OverworldGenerator owGen,
        VoxelWorldSettings settings,
        int seed,
        GridSystem gridSystem,
        Transform parentContainer,
        Func<int, int, int, bool> isSolidBlockCheck,
        Func<int, int, int, Color> sampleBlockLight)
    {
        int width   = data.Width;
        int originX = data.WorldOriginX;
        int originZ = data.WorldOriginZ;
        bool[] solidTbl = settings.blockRegistry != null ? settings.blockRegistry.SolidTable : null;
        if (solidTbl == null) return 0;

        byte waterId = settings.waterBlock != null ? settings.waterBlock.blockId : (byte)0;
        List<SpawnedEntityRecord> spawned = null;

        for (int lx = 0; lx < width; lx++)
        {
            int wx = originX + lx;
            for (int lz = 0; lz < width; lz++)
            {
                int wz = originZ + lz;
                BiomeDefinition biome = owGen.GetBiome(wx, wz, seed);
                var rules = biome != null ? biome.entityRules : null;
                if (rules == null || rules.Count == 0) continue;

                for (int r = 0; r < rules.Count; r++)
                {
                    ProceduralEntitySpawnRule rule = rules[r];
                    if (rule == null || rule.entityPrefab == null || rule.probability <= 0f)
                        continue;

                    int stride = Mathf.Clamp(rule.cellStride, 3, 32);
                    int salt   = rule.ComputeStableSalt(r);
                    int gx     = FloorDiv(wx, stride);
                    int gz     = FloorDiv(wz, stride);

                    int gridHash = DeterministicRng.Hash(seed, gx, gz, salt);
                    int candX = gx * stride + ((gridHash & 0x7FFF) % stride);
                    int candZ = gz * stride + (((gridHash >> 15) & 0x7FFF) % stride);
                    if (wx != candX || wz != candZ) continue;

                    int probHash = DeterministicRng.Hash(seed, wx, wz, salt ^ 0x517CC1B7);
                    float roll = (probHash & 0xFFFF) / 65536f;
                    if (roll >= rule.probability) continue;

                    // Locate top solid terrain block in this column
                    int topLy = -1;
                    for (int ly = data.Height - 2; ly >= 0; ly--)
                    {
                        byte id = data.GetBlock(lx, ly, lz);
                        if (id == 0 || id == waterId) continue;
                        if (solidTbl[id]) { topLy = ly; break; }
                    }
                    if (topLy < 0) continue;

                    int surfaceWorldY = settings.LocalYToWorld(topLy);
                    if (surfaceWorldY <= settings.seaLevel) continue;
                    if (data.GetBlock(lx, topLy + 1, lz) != 0) continue;

                    int targetWorldY = surfaceWorldY + 1;
                    var gridPos = new Vector3Int(wx, targetWorldY, wz);
                    if (!CanSpawnAtCell(gridPos, data, settings, gridSystem, isSolidBlockCheck))
                        continue;

                    byte chosenRot = rule.randomRotationY
                        ? (byte)((probHash >> 16) & 3)
                        : (byte)(rule.fixedRotationY & 3);

                    spawned ??= new List<SpawnedEntityRecord>(4);
                    spawned.Add(InstantiateEntity(rule, gridPos, chosenRot, gridSystem, parentContainer, sampleBlockLight));
                    break;
                }
            }
        }

        if (spawned != null && spawned.Count > 0)
        {
            _byChunk[coord] = spawned;
            return spawned.Count;
        }
        return 0;
    }

    // ── Shared Placement, Guard & Cleanup Helpers ────────────────────────────

    private bool CanSpawnAtCell(
        Vector3Int gridPos,
        VoxelChunkData data,
        VoxelWorldSettings settings,
        GridSystem gridSystem,
        Func<int, int, int, bool> isSolidBlockCheck)
    {
        if (_suppressedCells.Contains(gridPos))
            return false;

        if (gridSystem != null && gridSystem.IsCellOccupied(gridPos))
            return false;

        if (isSolidBlockCheck != null && isSolidBlockCheck(gridPos.x, gridPos.y, gridPos.z))
            return false;

        int lx = gridPos.x - data.WorldOriginX;
        int ly = settings.WorldYToLocal(gridPos.y);
        int lz = gridPos.z - data.WorldOriginZ;
        if ((uint)lx < (uint)data.Width && (uint)ly < (uint)data.Height && (uint)lz < (uint)data.Width)
        {
            if (data.GetBlock(lx, ly, lz) != 0)
                return false;
        }

        return true;
    }

    private static SpawnedEntityRecord InstantiateEntity(
        ProceduralEntitySpawnRule rule,
        Vector3Int gridPos,
        byte rotY,
        GridSystem gridSystem,
        Transform parentContainer,
        Func<int, int, int, Color> sampleBlockLight)
    {
        Vector3 spawnPos = new Vector3(gridPos.x + 0.5f, gridPos.y, gridPos.z + 0.5f);
        Quaternion spawnRot = Quaternion.Euler(0f, (rotY & 3) * 90f, 0f);

        GameObject inst = UnityEngine.Object.Instantiate(rule.entityPrefab, spawnPos, spawnRot, parentContainer);
        inst.name = $"{rule.entityPrefab.name}_({gridPos.x},{gridPos.y},{gridPos.z})";

        var placed = inst.GetComponent<PlacedItem>() ?? inst.AddComponent<PlacedItem>();
        if (rule.itemData != null && placed.ItemData == null)
            placed.SetItemData(rule.itemData);

        var sampler = inst.GetComponent<MicroVoxelEntityLightSampler>() ?? inst.AddComponent<MicroVoxelEntityLightSampler>();
        if (sampleBlockLight != null)
            sampler.SetLightImmediate(sampleBlockLight(gridPos.x, gridPos.y, gridPos.z));
        else
            sampler.ForceSampleImmediate();

        gridSystem?.PlaceObjectInCell(gridPos, inst);

        return new SpawnedEntityRecord
        {
            GridPos       = gridPos,
            SpawnWorldPos = spawnPos,
            Instance      = inst
        };
    }

    private static bool HasAnyBackroomsEntityRules(BackroomsGenerator brGen)
    {
        if (brGen.Zones != null)
        {
            for (int i = 0; i < brGen.Zones.Count; i++)
            {
                var z = brGen.Zones[i];
                if (z != null && z.entityRules != null && z.entityRules.Count > 0)
                    return true;
            }
        }
        if (brGen.Continents != null)
        {
            for (int c = 0; c < brGen.Continents.Count; c++)
            {
                var cont = brGen.Continents[c];
                if (cont?.allowedZones == null) continue;
                for (int i = 0; i < cont.allowedZones.Count; i++)
                {
                    var z = cont.allowedZones[i];
                    if (z != null && z.entityRules != null && z.entityRules.Count > 0)
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasAnyOverworldEntityRules(OverworldGenerator owGen)
    {
        var biomes = owGen.BiomeRegistry != null ? owGen.BiomeRegistry.Biomes : null;
        if (biomes == null) return false;
        for (int i = 0; i < biomes.Count; i++)
        {
            var b = biomes[i];
            if (b != null && b.entityRules != null && b.entityRules.Count > 0)
                return true;
        }
        return false;
    }

    private static void DestroySafe(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying)
            UnityEngine.Object.Destroy(go);
        else
            UnityEngine.Object.DestroyImmediate(go);
    }

    private static int FloorDiv(int val, int m)
        => val >= 0 ? val / m : (val - m + 1) / m;
}
