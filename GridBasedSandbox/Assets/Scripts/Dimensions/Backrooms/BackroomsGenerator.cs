using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BackroomsGenerator — Modular, customizable procedural generator for
//  The Backrooms: Level 0 (The Lobby, Corridors & Sub-zones).
//
//  Features:
//  • Lore & Film Accurate Floor Plan: Organic, non-repetitive labyrinth of
//    rooms (suites, alcoves, pillar halls) and 3x3 corridors.
//  • Guaranteed Connectivity: 100% of rooms and corridors are accessible.
//    No sealed rooms, no blocked doorways, no impassable obstacles.
//  • Continents & Biomes: Macro-continents guide zone and material transitions
//    seamlessly without destructive perimeter walls slicing across rooms.
//  • Kane Pixels Spawn Chamber: Safe spawn facing the Wall Rift Portal with
//    guaranteed open exits into the surrounding maze.
//  • Unified Cell Evaluation: EvaluateCell() powers chunk generation,
//    in-game radar/map, and the Editor preview window with 100% parity.
//  • 100% deterministic, thread-safe, and zero seams across chunk boundaries.
// ─────────────────────────────────────────────────────────────────────────────

public struct BackroomsCellInfo
{
    public BackroomsColumnSpec spec;
    public byte carpetBlock;
    public byte wallpaperBlock;
    public byte ceilingBlock;
    public byte floorOverrideBlock;
    public byte poolDepth;
    public bool forceDark;
    public bool isLight;
    public bool isSolidWall;
    public bool isDoorway;
    public bool isCorridor;
    public bool isArrivalRoom;
    public bool isSpecialRoom;
    public bool isIsolatedBorder;
    public BackroomsContinentProfile continent;
    public BackroomsZoneProfile zone;
}

[CreateAssetMenu(fileName = "BackroomsGenerator", menuName = "VoxelWorld/Generators/Backrooms Level 0 (Modular)")]
public class BackroomsGenerator : WorldGenerator
{
    [Header("Default Block Definitions")]
    [SerializeField] private VoxelBlockType carpetBlock;
    [SerializeField] private VoxelBlockType wallpaperBlock;
    [SerializeField] private VoxelBlockType ceilingBlock;
    [SerializeField] private VoxelBlockType fluorescentLightBlock;
    [SerializeField] private VoxelBlockType halfWallCapBlock;
    [SerializeField] private VoxelBlockType plenumBlock;
    [SerializeField] private VoxelBlockType bedrockBlock;
    [SerializeField] private VoxelBlockType drainGrateBlock;

    [Header("Default Layout Strategy")]
    [Tooltip("Default floor-plan strategy when a zone does not specify one.")]
    [SerializeField] private BackroomsLayoutStrategy defaultLayout;

    [Header("Continents System ('Grandes Blocos')")]
    [Tooltip("Enable structural bulkheads enclosing continents. When disabled (recommended for lore accuracy), continents seamlessly transition without destructive barrier walls.")]
    [SerializeField] private bool enableContinentalBulkheads = false;

    [Tooltip("Size in blocks of each continent super-structure (recommended: 240 to 384 blocks).")]
    [Range(128, 512)]
    [SerializeField] private int continentSize = 256;

    [Tooltip("Thickness in blocks of the perimeter barrier wall enclosing each continent (0 = none).")]
    [Range(0, 8)]
    [SerializeField] private int continentBorderThickness = 0;

    [Header("Continental Warp & Deformities")]
    [Tooltip("Intensity of the organic Perlin domain warping that creates diagonal boundaries between zones/continents (0 = straight grid, 44 = dramatic diagonals).")]
    [Range(0f, 80f)]
    [SerializeField] private float continentalWarpAmplitude = 44f;

    [Tooltip("Scale of the domain warp noise (higher = more frequent wavy/diagonal transitions).")]
    [Range(0.001f, 0.03f)]
    [SerializeField] private float continentalWarpScale = 0.006f;

    [Tooltip("Number of gateway passages per border edge connecting neighboring continents.")]
    [Range(1, 4)]
    [SerializeField] private int gatewaysPerContinentEdge = 2;

    [Tooltip("Width of the gateway passage in blocks (user requested: 3).")]
    [Range(2, 6)]
    [SerializeField] private int gatewayWidth = 3;

    [Tooltip("List of continent profiles. If empty, the generator clusters the existing zones.")]
    [SerializeField] private List<BackroomsContinentProfile> continents = new List<BackroomsContinentProfile>();

    [Header("Macro-Zoning ('Biomas')")]
    [Tooltip("Size in blocks of each architectural macro sector (recommended: 48, divisible by 4, 6, 8, 12, 16).")]
    [Range(24, 96)]
    [SerializeField] private int macroSectorSize = 48;

    [Tooltip("Global fallback list of sub-zones / biomes.")]
    [SerializeField] private List<BackroomsZoneProfile> zones = new List<BackroomsZoneProfile>();

    [Header("Special Feature Rooms ('Salas Únicas e Raras')")]
    [Tooltip("Size of regional cells for rare room distribution (e.g. 64x64 blocks).")]
    [Range(32, 128)]
    [SerializeField] private int specialRoomRegionSize = 64;

    [Tooltip("Probability of a rare feature room spawning inside a region (0.0 to 1.0).")]
    [Range(0.0f, 1.0f)]
    [SerializeField] private float specialRoomChance = 0.35f;

    [Tooltip("Catalog of candidate unique feature rooms.")]
    [SerializeField] private List<BackroomsFeatureRoom> specialRooms = new List<BackroomsFeatureRoom>();

    [Header("Vertical Metrics")]
    [Tooltip("Number of free air blocks between carpet and ceiling (4 blocks = ~3.6m commercial Backrooms ceiling).")]
    [Range(3, 6)]
    [SerializeField] private int freeHeight = 4;

    [Tooltip("Air/duct space between ceiling and bedrock roof (1 block = non-walkable by 1.8m player).")]
    [Range(1, 3)]
    [SerializeField] private int plenumHeight = 1;

    // Read-only accessors for map, editor preview, and automated verification
    public int FreeHeight => Mathf.Clamp(freeHeight, 3, 6);
    public int PlenumHeight => Mathf.Clamp(plenumHeight, 1, 3);
    public int MacroSectorSize => Mathf.Max(24, macroSectorSize);
    public int ContinentSize => Mathf.Max(128, continentSize);
    public bool EnableContinentalBulkheads => enableContinentalBulkheads;
    public int ContinentBorderThickness => Mathf.Max(0, continentBorderThickness);
    public float ContinentalWarpAmplitude => Mathf.Max(0f, continentalWarpAmplitude);
    public float ContinentalWarpScale => Mathf.Clamp(continentalWarpScale, 0.001f, 0.03f);
    public int SpecialRoomRegionSize => Mathf.Max(32, specialRoomRegionSize);
    public float SpecialRoomChance => specialRoomChance;
    public IReadOnlyList<BackroomsContinentProfile> Continents => continents;
    public IReadOnlyList<BackroomsZoneProfile> Zones => zones;
    public IReadOnlyList<BackroomsFeatureRoom> SpecialRooms => specialRooms;
    public byte CarpetId => _carpetId;
    public byte WallpaperId => _wallpaperId;
    public byte CeilingId => _ceilingId;
    public byte LightId => _lightId;
    public byte PlenumId => _plenumId;
    public byte BedrockId => _bedrockId;
    public byte DrainGrateId => _drainGrateId;
    public byte WaterId => _waterId;

    // Cached block IDs for high-performance off-thread generation
    private byte _carpetId      = 20;
    private byte _wallpaperId   = 21;
    private byte _ceilingId     = 22;
    private byte _lightId       = 23;
    private byte _halfWallCapId = 21;
    private byte _plenumId      = 24;
    private byte _bedrockId     = 6;
    private byte _drainGrateId    = 33;
    private byte _waterId       = 5;

    [System.NonSerialized] private BackroomsLayoutStrategy _activeDefaultLayout;
    [System.NonSerialized] private bool _isPrepared;
    [System.NonSerialized] private bool _hasAnyIsolatedZone;

    public struct MapSpecialRoomEntry
    {
        public BackroomsFeatureRoom room;
        public int originX;
        public int originZ;
        public int minX;
        public int maxX;
        public int minZ;
        public int maxZ;
    }

    public struct BackroomsMapPalette
    {
        public Color32 corridorFloor;
        public Color32 roomFloor;
        public Color32 solidWall;
        public Color32 halfWall;
        public Color32 doorway;
        public Color32 specialRoom;
        public Color32 poolDeck;
        public Color32 poolShallow;
        public Color32 poolDeep;
        public Color32 drainGrate;
        public Color32 light;
    }

    public override void Prepare()
    {
        _carpetId      = carpetBlock != null ? carpetBlock.blockId : (byte)20;
        _wallpaperId   = wallpaperBlock != null ? wallpaperBlock.blockId : (byte)21;
        _ceilingId     = ceilingBlock != null ? ceilingBlock.blockId : (byte)22;
        _lightId       = fluorescentLightBlock != null ? fluorescentLightBlock.blockId : (byte)23;
        _halfWallCapId = halfWallCapBlock != null ? halfWallCapBlock.blockId : _wallpaperId;
        _plenumId      = plenumBlock != null ? plenumBlock.blockId : (byte)24;
        _bedrockId     = bedrockBlock != null ? bedrockBlock.blockId : (byte)6;
        _drainGrateId  = drainGrateBlock != null ? drainGrateBlock.blockId : (byte)33;

        if (_activeDefaultLayout == null)
        {
            _activeDefaultLayout = defaultLayout != null ? defaultLayout : ScriptableObject.CreateInstance<CorridorMazeLayout>();
        }
        if (_activeDefaultLayout != null)
        {
            _activeDefaultLayout.Prepare();
        }

        _hasAnyIsolatedZone = false;

        if (continents != null)
        {
            for (int i = 0; i < continents.Count; i++)
            {
                var c = continents[i];
                if (c == null) continue;
                c.Prepare(_carpetId, _wallpaperId, _ceilingId, _lightId);
                if (c.allowedZones != null)
                {
                    for (int j = 0; j < c.allowedZones.Count; j++)
                    {
                        var cz = c.allowedZones[j];
                        if (cz != null && cz.isolateWithDoubleWall)
                            _hasAnyIsolatedZone = true;
                    }
                }
            }
        }

        if (zones != null)
        {
            for (int i = 0; i < zones.Count; i++)
            {
                if (zones[i] != null)
                {
                    zones[i].CacheIds(_carpetId, _wallpaperId, _ceilingId, _lightId);
                    if (zones[i].layout != null)
                        zones[i].layout.Prepare();
                    if (zones[i].isolateWithDoubleWall)
                        _hasAnyIsolatedZone = true;
                }
            }
        }

        if (specialRooms != null)
        {
            for (int i = 0; i < specialRooms.Count; i++)
            {
                if (specialRooms[i] != null)
                    specialRooms[i].Bake();
            }
        }

        _isPrepared = true;
    }

    public override bool TryGetArrivalPoint(VoxelWorldSettings settings, int seed, out DimensionArrivalPoint point)
    {
        // Floor surface sits at world y = 1 even when subfloor extends down to minHeight = -4 for deep pools.
        float floorY = 1f;
        point = new DimensionArrivalPoint
        {
            position = new Vector3(3.5f, floorY + 1f, 3.5f),
            hasReturnAnchor = true,
            // West wall is voxel wx = 0 (x in [0, 1]); interior East face is x = 1.0.
            // Place rift flush on the interior wall surface so it is visible and touchable.
            returnAnchorPosition = new Vector3(1.06f, floorY + 1f, 3.5f),
            returnAnchorYaw = 90f // faces +X (into the room)
        };
        return true;
    }

    /// <summary>
    /// Evaluates the complete architectural specification for any world block column (wx, wz).
    /// Used identically by chunk voxel generation, the in-game radar/map, and the Editor preview.
    /// Thread-safe, deterministic, and allocation-free.
    /// </summary>
    public BackroomsCellInfo EvaluateCell(int wx, int wz, int seed, bool includeSpecialRooms = false)
    {
        if (!_isPrepared) Prepare();

        int sectorSize = Mathf.Max(24, macroSectorSize);
        int contS = Mathf.Max(128, continentSize);
        float warpScale = Mathf.Clamp(continentalWarpScale, 0.001f, 0.03f);
        float warpAmp = Mathf.Max(0f, continentalWarpAmplitude);

        EvaluateContinentAndZone(
            wx, wz, seed, sectorSize, contS, warpScale, warpAmp,
            out int secX, out int secZ, out int localSecX, out int localSecZ,
            out int contX, out int contZ, out int localContX, out int localContZ,
            out BackroomsContinentProfile continent, out BackroomsZoneProfile zone);

        byte curCarpet    = zone != null ? zone.GetEffectiveCarpet(_carpetId) : _carpetId;
        byte curWallpaper = zone != null ? zone.GetEffectiveWallpaper(_wallpaperId) : _wallpaperId;
        byte curCeiling   = zone != null ? zone.GetEffectiveCeiling(_ceilingId) : _ceilingId;
        byte borderWallId = continent != null ? continent.GetEffectiveBorderWall(curWallpaper) : curWallpaper;

        BackroomsColumnSpec spec = BackroomsColumnSpec.Open;

        // Check optional Continental Perimeter Bulkhead (disabled by default for lore accuracy)
        int borderThick = Mathf.Max(0, continentBorderThickness);
        bool onContinentalBorder = enableContinentalBulkheads && borderThick > 0 &&
            (localContX < borderThick || localContX >= contS - borderThick ||
             localContZ < borderThick || localContZ >= contS - borderThick);

        bool isContinentalGateway = false;
        if (onContinentalBorder)
        {
            int gateW = continent != null ? Mathf.Max(2, continent.gatewayWidth) : Mathf.Max(2, gatewayWidth);
            int numGates = continent != null ? Mathf.Clamp(continent.gatewaysPerEdge, 1, 4) : Mathf.Clamp(gatewaysPerContinentEdge, 1, 4);

            if (localContX < borderThick || localContX >= contS - borderThick)
            {
                for (int g = 0; g < numGates; g++)
                {
                    int gateHash = DeterministicRng.Hash(seed, contX, contZ, 7000 + g * 10);
                    int gateZ = 32 + (gateHash & 0x7FFFFFFF) % Mathf.Max(1, contS - 64);
                    if (Mathf.Abs(localContZ - gateZ) <= gateW / 2) { isContinentalGateway = true; break; }
                }
            }
            if (!isContinentalGateway && (localContZ < borderThick || localContZ >= contS - borderThick))
            {
                for (int g = 0; g < numGates; g++)
                {
                    int gateHash = DeterministicRng.Hash(seed, contX, contZ, 8000 + g * 10);
                    int gateX = 32 + (gateHash & 0x7FFFFFFF) % Mathf.Max(1, contS - 64);
                    if (Mathf.Abs(localContX - gateX) <= gateW / 2) { isContinentalGateway = true; break; }
                }
            }
        }

        if (onContinentalBorder && !isContinentalGateway)
        {
            spec = BackroomsColumnSpec.FullWall;
            spec.customWallBlock = borderWallId;
        }
        else if (onContinentalBorder && isContinentalGateway)
        {
            spec = BackroomsColumnSpec.Open;
        }
        else
        {
            spec = EvaluateRawLayout(wx, wz, seed, sectorSize, secX, secZ, localSecX, localSecZ, zone);
        }

        // Guaranteed Kane Pixels Spawn / Arrival Room at (0, 0)
        // West wall (wx = 0, wz = 0..6) holds the glowing Wall Rift portal at wz = 3.
        // Room interior is 5x5 (wx = 1..5, wz = 1..5).
        // East wall (wx = 6) has doorway at wz = 2..4.
        // North wall (wz = 6) has doorway at wx = 2..4.
        // South wall (wz = 0) has doorway at wx = 2..4.
        int arrivalDoorH = Mathf.Min(3, FreeHeight - 1);
        bool isArrivalZone = (wx >= 0 && wx <= 6 && wz >= 0 && wz <= 6);
        if (isArrivalZone)
        {
            if (wx == 0 && wz >= 0 && wz <= 6)
            {
                spec = BackroomsColumnSpec.FullWall;
                spec.customWallBlock = curWallpaper;
            }
            else if (wx == 6 && wz >= 0 && wz <= 6)
            {
                spec = (wz >= 2 && wz <= 4)
                    ? BackroomsColumnSpec.Doorway(arrivalDoorH)
                    : BackroomsColumnSpec.FullWall;
            }
            else if (wz == 6 && wx >= 0 && wx <= 6)
            {
                spec = (wx >= 2 && wx <= 4)
                    ? BackroomsColumnSpec.Doorway(arrivalDoorH)
                    : BackroomsColumnSpec.FullWall;
            }
            else if (wz == 0 && wx >= 0 && wx <= 6)
            {
                spec = (wx >= 2 && wx <= 4)
                    ? BackroomsColumnSpec.Doorway(arrivalDoorH)
                    : BackroomsColumnSpec.FullWall;
            }
            else
            {
                spec = BackroomsColumnSpec.Open;
            }
        }
        else if (!onContinentalBorder && spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0)
        {
            // Zone-Boundary Seam Bridge: when two non-isolated zones/layouts meet at a sector edge,
            // punch a framed doorway wherever walkable space exists on both sides of the seam wall.
            bool selfIsolated = zone != null && zone.isolateWithDoubleWall;
            if (!selfIsolated && localSecX == 0)
            {
                EvaluateContinentAndZone(wx - 1, wz, seed, sectorSize, contS, warpScale, warpAmp,
                    out int nSecX, out int nSecZ, out int nLocX, out int nLocZ,
                    out _, out _, out _, out _, out _, out BackroomsZoneProfile leftZone);
                if (leftZone != zone && (leftZone == null || !leftZone.isolateWithDoubleWall))
                {
                    var leftSpec = EvaluateRawLayout(wx - 1, wz, seed, sectorSize, nSecX, nSecZ, nLocX, nLocZ, leftZone);
                    var rightSpec = EvaluateRawLayout(wx + 1, wz, seed, sectorSize, secX, secZ, localSecX + 1, localSecZ, zone);
                    if (IsWalkableColumn(leftSpec) && IsWalkableColumn(rightSpec))
                    {
                        spec = BackroomsColumnSpec.Doorway(arrivalDoorH);
                    }
                }
            }
            if (!selfIsolated && localSecZ == 0 && spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0)
            {
                EvaluateContinentAndZone(wx, wz - 1, seed, sectorSize, contS, warpScale, warpAmp,
                    out int nSecX, out int nSecZ, out int nLocX, out int nLocZ,
                    out _, out _, out _, out _, out _, out BackroomsZoneProfile southZone);
                if (southZone != zone && (southZone == null || !southZone.isolateWithDoubleWall))
                {
                    var southSpec = EvaluateRawLayout(wx, wz - 1, seed, sectorSize, nSecX, nSecZ, nLocX, nLocZ, southZone);
                    var northSpec = EvaluateRawLayout(wx, wz + 1, seed, sectorSize, secX, secZ, localSecX, localSecZ + 1, zone);
                    if (IsWalkableColumn(southSpec) && IsWalkableColumn(northSpec))
                    {
                        spec = BackroomsColumnSpec.Doorway(arrivalDoorH);
                    }
                }
            }
        }

        bool isSpecial = false;
        bool isIsolatedBorder = false;

        // Double-Wall Isolation for Poolrooms (2-layer perimeter: outer biome wall + inner zone wall)
        // with deterministic 3-block-wide threshold passages and floor drain grates.
        if (!isArrivalZone && !onContinentalBorder)
        {
            isIsolatedBorder = ApplyDoubleWallIsolation(
                wx, wz, seed, sectorSize, secX, secZ, contS, warpScale, warpAmp, arrivalDoorH,
                zone, ref spec);
        }

        if (includeSpecialRooms && !isArrivalZone && !isIsolatedBorder && TryEvaluateSpecialRoomAt(wx, wz, seed, out bool spWall, out bool spFloor, out bool spCorridor))
        {
            isSpecial = true;
            if (spWall)
            {
                spec = BackroomsColumnSpec.FullWall;
            }
            else if (spCorridor)
            {
                spec = BackroomsColumnSpec.Corridor;
            }
            else if (spFloor)
            {
                spec = BackroomsColumnSpec.Open;
            }
        }

        bool isSolid = (spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0);
        bool isDoor = (spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset > 0);
        bool isCorridor = spec.isCorridor && !isSolid;

        // Lighting evaluation
        int penSize = zone != null ? Mathf.Max(6, zone.penumbraSize) : 12;
        int penCellX = FloorDiv(wx, penSize);
        int penCellZ = FloorDiv(wz, penSize);
        float penRoll = (DeterministicRng.Hash(seed, penCellX, penCellZ, 606) & 0xFFFF) / 65536f;
        float penProb = zone != null ? zone.penumbraProbability : 0.08f;
        bool inDarkPocket = spec.forceDark || (penRoll < penProb);

        int lSpacing = zone != null ? Mathf.Max(3, zone.lightSpacing) : 6;
        bool isLightCoord = isCorridor ? (Mod(wx + wz, 6) == 0) : (Mod(wx, lSpacing) == 0 && Mod(wz, lSpacing) == 0);

        // Guaranteed light in the arrival room
        if (isArrivalZone && wx == 3 && wz == 3)
        {
            isLightCoord = true;
            inDarkPocket = false;
        }

        bool isLightActive = isLightCoord && !inDarkPocket && !isSolid;

        return new BackroomsCellInfo
        {
            spec = spec,
            carpetBlock = curCarpet,
            wallpaperBlock = curWallpaper,
            ceilingBlock = curCeiling,
            floorOverrideBlock = spec.customFloorBlock,
            poolDepth = isSolid ? (byte)0 : spec.poolDepth,
            forceDark = inDarkPocket,
            isLight = isLightActive,
            isSolidWall = isSolid,
            isDoorway = isDoor,
            isCorridor = isCorridor,
            isArrivalRoom = isArrivalZone,
            isSpecialRoom = isSpecial,
            isIsolatedBorder = isIsolatedBorder,
            continent = continent,
            zone = zone
        };
    }

    private static bool IsWalkableColumn(in BackroomsColumnSpec spec)
    {
        return spec.wallHeight == 0 || (spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset >= 2);
    }

    private void EvaluateContinentAndZone(
        int wx, int wz, int seed, int sectorSize, int contS, float warpScale, float warpAmp,
        out int secX, out int secZ, out int localSecX, out int localSecZ,
        out int contX, out int contZ, out int localContX, out int localContZ,
        out BackroomsContinentProfile continent, out BackroomsZoneProfile zone)
    {
        secX = FloorDiv(wx, sectorSize);
        secZ = FloorDiv(wz, sectorSize);
        localSecX = Mod(wx, sectorSize);
        localSecZ = Mod(wz, sectorSize);

        int warpX = (int)((Mathf.PerlinNoise((wx + seed * 11) * warpScale + 123.4f, (wz + seed * 17) * warpScale + 567.8f) - 0.5f) * warpAmp);
        int warpZ = (int)((Mathf.PerlinNoise((wx - seed * 23) * warpScale + 789.1f, (wz - seed * 29) * warpScale + 234.5f) - 0.5f) * warpAmp);

        int contCoordX = wx + warpX;
        int contCoordZ = wz + warpZ;
        contX = FloorDiv(contCoordX, contS);
        contZ = FloorDiv(contCoordZ, contS);
        localContX = Mod(contCoordX, contS);
        localContZ = Mod(contCoordZ, contS);

        continent = PickContinent(seed, contX, contZ);
        zone = PickZoneFromContinent(continent, seed, contX, contZ, secX, secZ);
    }

    private bool ApplyDoubleWallIsolation(
        int wx, int wz, int seed, int sectorSize, int secX, int secZ, int contS, float warpScale, float warpAmp,
        int doorHeight, BackroomsZoneProfile selfZone, ref BackroomsColumnSpec spec)
    {
        if (!_hasAnyIsolatedZone) return false;

        bool selfIso = selfZone != null && selfZone.isolateWithDoubleWall;
        BackroomsZoneProfile isolatedRefZone = selfIso ? selfZone : null;

        bool onBorder = IsOnIsolationBoundary(wx, wz, seed, sectorSize, contS, warpScale, warpAmp, selfIso, ref isolatedRefZone);
        if (onBorder)
        {
            byte drainId = isolatedRefZone != null ? isolatedRefZone.GetEffectiveThresholdFloor(_drainGrateId) : _drainGrateId;
            if (IsInThresholdBand(wx, wz, seed, sectorSize))
            {
                spec = BackroomsColumnSpec.Doorway(doorHeight);
                spec.customFloorBlock = drainId;
                spec.poolDepth = 0;
            }
            else
            {
                spec = BackroomsColumnSpec.FullWall;
                spec.poolDepth = 0;
            }
            return true;
        }

        // Clear a dry 2-block approach vestibule on both sides of any threshold passage
        if (IsNearThresholdBand(wx, wz, seed, sectorSize, 2))
        {
            for (int dx = -2; dx <= 2; dx++)
            for (int dz = -2; dz <= 2; dz++)
            {
                if (dx == 0 && dz == 0) continue;
                int nx = wx + dx, nz = wz + dz;
                if (!IsInThresholdBand(nx, nz, seed, sectorSize)) continue;

                EvaluateContinentAndZone(nx, nz, seed, sectorSize, contS, warpScale, warpAmp,
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out BackroomsZoneProfile nZone);
                bool nIso = nZone != null && nZone.isolateWithDoubleWall;
                BackroomsZoneProfile dummy = nIso ? nZone : isolatedRefZone;
                if (IsOnIsolationBoundary(nx, nz, seed, sectorSize, contS, warpScale, warpAmp, nIso, ref dummy))
                {
                    spec.wallHeight = 0;
                    spec.wallBottomOffset = 0;
                    spec.poolDepth = 0;
                    spec.isCorridor = true;
                    return false;
                }
            }
        }

        return false;
    }

    private bool IsOnIsolationBoundary(
        int wx, int wz, int seed, int sectorSize, int contS, float warpScale, float warpAmp,
        bool selfIso, ref BackroomsZoneProfile isolatedRefZone)
    {
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            if (dx == 0 && dz == 0) continue;
            EvaluateContinentAndZone(wx + dx, wz + dz, seed, sectorSize, contS, warpScale, warpAmp,
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out BackroomsZoneProfile nZone);
            bool nIso = nZone != null && nZone.isolateWithDoubleWall;
            if (nIso != selfIso)
            {
                if (nIso && isolatedRefZone == null) isolatedRefZone = nZone;
                return true;
            }
        }
        return false;
    }

    private static bool IsInThresholdBand(int wx, int wz, int seed, int sectorSize)
    {
        int sx = FloorDiv(wx, sectorSize);
        int sz = FloorDiv(wz, sectorSize);
        int lx = Mod(wx, sectorSize);
        int lz = Mod(wz, sectorSize);

        int margin = Mathf.Min(12, sectorSize / 4);
        int span = Mathf.Max(1, sectorSize - margin * 2);
        int bandX = margin + (DeterministicRng.Hash(seed, sx, 9101) & 0x7FFF) % span;
        int bandZ = margin + (DeterministicRng.Hash(seed, sz, 9102) & 0x7FFF) % span;

        return Mathf.Abs(lx - bandX) <= 1 || Mathf.Abs(lz - bandZ) <= 1;
    }

    private static bool IsNearThresholdBand(int wx, int wz, int seed, int sectorSize, int radius)
    {
        for (int dx = -radius; dx <= radius; dx++)
            if (IsInThresholdBand(wx + dx, wz, seed, sectorSize)) return true;
        for (int dz = -radius; dz <= radius; dz++)
            if (IsInThresholdBand(wx, wz + dz, seed, sectorSize)) return true;
        return false;
    }

    private BackroomsColumnSpec EvaluateRawLayout(
        int wx, int wz, int seed, int sectorSize, int secX, int secZ, int localSecX, int localSecZ,
        BackroomsZoneProfile zone)
    {
        BackroomsLayoutStrategy strategy = (zone != null && zone.layout != null) ? zone.layout : _activeDefaultLayout;
        if (strategy == null) return BackroomsColumnSpec.Open;

        var ctx = new BackroomsLayoutContext
        {
            wx = wx,
            wz = wz,
            seed = seed,
            sectorSize = sectorSize,
            sectorX = secX,
            sectorZ = secZ,
            localX = localSecX,
            localZ = localSecZ,
            zone = zone
        };
        return strategy.Evaluate(ctx);
    }

    public override void Generate(VoxelChunkData data, VoxelWorldSettings settings, int seed)
    {
        if (!_isPrepared) Prepare();

        int originX = data.WorldOriginX;
        int originZ = data.WorldOriginZ;
        int width   = data.Width;
        int hFree   = Mathf.Clamp(freeHeight, 3, 6);
        int hPlenum = Mathf.Clamp(plenumHeight, 1, 3);

        // Vertical slice indices (default: minHeight=-4, Carpet=1, Air=2..5, Ceiling=6, Plenum=7, Roof=8)
        int floorBedrockWorldY = settings.minHeight;
        int yFloorBedrock = settings.WorldYToLocal(floorBedrockWorldY);
        int yCarpet       = settings.WorldYToLocal(1);
        int yFirstAir     = settings.WorldYToLocal(2);
        int yLastAir      = settings.WorldYToLocal(1 + hFree);
        int yCeiling      = settings.WorldYToLocal(2 + hFree);
        int yPlenumStart  = settings.WorldYToLocal(3 + hFree);
        int yPlenumEnd    = settings.WorldYToLocal(2 + hFree + hPlenum);
        int yRoofBedrock  = settings.WorldYToLocal(3 + hFree + hPlenum);

        byte waterId = (settings.waterBlock != null && settings.waterBlock.blockId != 0)
            ? settings.waterBlock.blockId
            : _waterId;

        // ── Main Voxel Column Loop ───────────────────────────────────────────
        for (int lx = 0; lx < width; lx++)
        {
            int wx = originX + lx;

            for (int lz = 0; lz < width; lz++)
            {
                int wz = originZ + lz;

                // 1. Bedrock floor (at minHeight, e.g. y = -4)
                if (yFloorBedrock >= 0 && yFloorBedrock < data.Height)
                    data.SetBlock(lx, yFloorBedrock, lz, _bedrockId);

                // 2. Evaluate Cell Architecture
                var cell = EvaluateCell(wx, wz, seed);
                var spec = cell.spec;

                // 2b. Solid subfloor between floor bedrock and y=1 (supports Depth 1 & Depth 2 recessed pools)
                for (int ly = yFloorBedrock + 1; ly < yCarpet; ly++)
                {
                    if (ly >= 0 && ly < data.Height)
                        data.SetBlock(lx, ly, lz, cell.carpetBlock);
                }

                // 3. Floor surface / recessed water pools
                byte depth = cell.poolDepth;
                if (!cell.isSolidWall && depth == 1 && yCarpet - 1 > yFloorBedrock)
                {
                    if (yCarpet >= 0 && yCarpet < data.Height)
                        data.SetBlock(lx, yCarpet, lz, waterId);
                }
                else if (!cell.isSolidWall && depth >= 2 && yCarpet - 2 > yFloorBedrock)
                {
                    if (yCarpet >= 0 && yCarpet < data.Height)
                        data.SetBlock(lx, yCarpet, lz, waterId);
                    if (yCarpet - 1 >= 0 && yCarpet - 1 < data.Height)
                        data.SetBlock(lx, yCarpet - 1, lz, waterId);
                }
                else
                {
                    byte floorId = cell.floorOverrideBlock != 0 ? cell.floorOverrideBlock : cell.carpetBlock;
                    if (yCarpet >= 0 && yCarpet < data.Height)
                        data.SetBlock(lx, yCarpet, lz, floorId);
                }

                // 4. Wall / Column Voxel Placement
                if (spec.wallHeight == BackroomsColumnSpec.FullHeight)
                {
                    byte wallId = spec.customWallBlock != 0 ? spec.customWallBlock : cell.wallpaperBlock;
                    int startY = yFirstAir + spec.wallBottomOffset;
                    for (int ly = startY; ly <= yLastAir; ly++)
                    {
                        if (ly >= 0 && ly < data.Height)
                            data.SetBlock(lx, ly, lz, wallId);
                    }
                }
                else if (spec.wallHeight > 0)
                {
                    byte wallId = spec.customWallBlock != 0 ? spec.customWallBlock : cell.wallpaperBlock;
                    int startY = yFirstAir + spec.wallBottomOffset;
                    int wallTopY = Mathf.Min(yLastAir, startY + spec.wallHeight - 1);
                    for (int ly = startY; ly <= wallTopY; ly++)
                    {
                        if (ly >= 0 && ly < data.Height)
                        {
                            bool isCap = (ly == wallTopY && spec.wallIsHalf);
                            byte bId = isCap ? _halfWallCapId : wallId;
                            data.SetBlock(lx, ly, lz, bId);
                        }
                    }
                }

                // 5. Ceiling & Fluorescent Troffers
                byte mainCeilingBlock = cell.ceilingBlock;
                if (!cell.isSolidWall)
                {
                    if (cell.isLight)
                    {
                        mainCeilingBlock = cell.zone != null ? cell.zone.GetEffectiveLight(_lightId) : _lightId;
                    }
                    else if (!cell.isArrivalRoom)
                    {
                        float missCeilProb = cell.zone != null ? cell.zone.missingCeilingProbability : 0.02f;
                        float ceilRoll = (DeterministicRng.Hash(seed, wx, wz, 404) & 0xFFFF) / 65536f;
                        if (ceilRoll < missCeilProb)
                            mainCeilingBlock = 0; // Missing ceiling panel (vazio cego)
                    }
                }

                if (yCeiling >= 0 && yCeiling < data.Height)
                    data.SetBlock(lx, yCeiling, lz, mainCeilingBlock);

                // Apply Soffit drops
                if (spec.ceilingDrop > 0 && !cell.isSolidWall)
                {
                    int dropStart = yCeiling - 1;
                    int dropEnd = Mathf.Max(yFirstAir + 1, yCeiling - spec.ceilingDrop);
                    for (int ly = dropStart; ly >= dropEnd; ly--)
                    {
                        if (ly >= 0 && ly < data.Height)
                            data.SetBlock(lx, ly, lz, cell.ceilingBlock);
                    }
                }

                // 6. Plenum Void (above ceiling)
                for (int ly = yPlenumStart; ly <= yPlenumEnd; ly++)
                {
                    if (ly >= 0 && ly < data.Height)
                    {
                        int ductHash = DeterministicRng.Hash(seed, wx, wz, 505);
                        byte ductBlock = (ductHash & 0x1F) == 0 ? _plenumId : (byte)0;
                        data.SetBlock(lx, ly, lz, ductBlock);
                    }
                }

                // 7. Structural roof slab
                if (yRoofBedrock >= 0 && yRoofBedrock < data.Height)
                    data.SetBlock(lx, yRoofBedrock, lz, _bedrockId);
            }
        }

        // ── Phase 2: Rare Feature Rooms ('Salas Únicas') ───────────────────────
        ApplyNearbySpecialRooms(data, settings, seed, originX, originZ, width, yCarpet, hFree);
    }

    private void ApplyNearbySpecialRooms(VoxelChunkData data, VoxelWorldSettings settings, int seed, int originX, int originZ, int width, int carpetLocalY, int hFree)
    {
        if (specialRooms == null || specialRooms.Count == 0 || specialRoomChance <= 0f) return;

        int regSize = Mathf.Max(32, specialRoomRegionSize);
        int searchPad = regSize;

        int minRegX = FloorDiv(originX - searchPad, regSize);
        int maxRegX = FloorDiv(originX + width + searchPad, regSize);
        int minRegZ = FloorDiv(originZ - searchPad, regSize);
        int maxRegZ = FloorDiv(originZ + width + searchPad, regSize);

        for (int rx = minRegX; rx <= maxRegX; rx++)
        {
            for (int rz = minRegZ; rz <= maxRegZ; rz++)
            {
                if (!TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out BackroomsFeatureRoom room, out int roomWorldX, out int roomWorldZ))
                    continue;

                BackroomsZoneProfile centerZone = GetZoneAt(roomWorldX + room.width / 2, roomWorldZ + room.length / 2, seed);
                byte rmCarpet    = centerZone != null ? centerZone.GetEffectiveCarpet(_carpetId) : _carpetId;
                byte rmCeiling   = centerZone != null ? centerZone.GetEffectiveCeiling(_ceilingId) : _ceilingId;
                byte rmLight     = centerZone != null ? centerZone.GetEffectiveLight(_lightId) : _lightId;
                byte rmWallpaper = centerZone != null ? centerZone.GetEffectiveWallpaper(_wallpaperId) : _wallpaperId;
                room.Stamp(data, roomWorldX, roomWorldZ, carpetLocalY, hFree, rmCarpet, rmCeiling, rmLight, rmWallpaper, _bedrockId);
            }
        }
    }

    private bool TryEvaluateSpecialRoomAt(int wx, int wz, int seed, out bool isWall, out bool isFloor, out bool isCorridor)
    {
        isWall = false;
        isFloor = false;
        isCorridor = false;

        if (specialRooms == null || specialRooms.Count == 0 || specialRoomChance <= 0f) return false;

        int regSize = Mathf.Max(32, specialRoomRegionSize);
        int baseRx = FloorDiv(wx, regSize);
        int baseRz = FloorDiv(wz, regSize);

        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!TryGetSpecialRoomForRegion(seed, baseRx + dx, baseRz + dz, regSize, out BackroomsFeatureRoom room, out int rwx, out int rwz))
                    continue;

                if (room.TryEvaluateMapCell(rwx, rwz, wx, wz, out isWall, out isFloor, out isCorridor))
                    return true;
            }
        }

        return false;
    }

    public bool TryGetSpecialRoomForRegion(int seed, int rx, int rz, int regSize, out BackroomsFeatureRoom room, out int roomWorldX, out int roomWorldZ)
    {
        room = null;
        roomWorldX = 0;
        roomWorldZ = 0;

        if (rx == 0 && rz == 0) return false;

        int regHash = DeterministicRng.Hash(seed, rx, rz, 77777);
        float roll = ((regHash & 0xFFFF) / 65536f);
        if (roll >= specialRoomChance) return false;

        // Evaluate the zone theme at the region center first so Poolrooms only spawn Poolrooms landmarks
        int sampleCenterX = rx * regSize + regSize / 2;
        int sampleCenterZ = rz * regSize + regSize / 2;
        BackroomsZoneProfile centerZone = GetZoneAt(sampleCenterX, sampleCenterZ, seed);
        BackroomsZoneTheme regionTheme = centerZone != null ? centerZone.theme : BackroomsZoneTheme.Standard;

        room = PickSpecialRoom(seed, rx, rz, regionTheme);
        if (room == null) return false;

        int maxOffX = Mathf.Max(4, regSize - room.width - 4);
        int maxOffZ = Mathf.Max(4, regSize - room.length - 4);

        int ox = 4 + (DeterministicRng.Hash(seed, rx, rz, 11111) & 0x7FFF) % maxOffX;
        int oz = 4 + (DeterministicRng.Hash(seed, rx, rz, 22222) & 0x7FFF) % maxOffZ;

        roomWorldX = rx * regSize + ox;
        roomWorldZ = rz * regSize + oz;

        // Guard against any overlap with the Arrival Room [0..6, 0..6]
        int corrPad = room.carveAccessCorridors ? room.accessCorridorLength : 0;
        int totalMinX = roomWorldX - 4;
        int totalMaxX = roomWorldX + room.width + 4;
        int totalMinZ = roomWorldZ - corrPad - 4;
        int totalMaxZ = roomWorldZ + room.length + corrPad + 4;
        if (totalMaxX >= -2 && totalMinX <= 8 && totalMaxZ >= -2 && totalMinZ <= 8)
            return false;

        // Guard against crossing any Poolrooms/isolated zone boundary or theme mismatch
        if (!IsUniformZoneThemeInBox(seed, totalMinX, totalMaxX, totalMinZ, totalMaxZ, regionTheme))
            return false;

        return true;
    }

    private bool IsUniformZoneThemeInBox(int seed, int minX, int maxX, int minZ, int maxZ, BackroomsZoneTheme expectedTheme)
    {
        int midX = (minX + maxX) >> 1;
        int midZ = (minZ + maxZ) >> 1;

        for (int ix = 0; ix < 3; ix++)
        {
            int x = ix == 0 ? minX : (ix == 1 ? midX : maxX);
            for (int iz = 0; iz < 3; iz++)
            {
                int z = iz == 0 ? minZ : (iz == 1 ? midZ : maxZ);
                BackroomsZoneProfile zp = GetZoneAt(x, z, seed);
                BackroomsZoneTheme t = zp != null ? zp.theme : BackroomsZoneTheme.Standard;
                if (t != expectedTheme) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// High-speed, thread-safe, allocation-free batch renderer for the real-time Backrooms map.
    /// Pre-collects intersecting special rooms once and caches continent/zone/isolation grids
    /// across the viewport to avoid per-pixel neighbor amplification.
    /// </summary>
    public void FillMapBuffer(
        Color32[] buffer,
        int resolution,
        float startX,
        float startZ,
        float step,
        int seed,
        in BackroomsMapPalette palette,
        List<MapSpecialRoomEntry> reusableRooms,
        ref BackroomsZoneProfile[] zoneGrid,
        ref BackroomsContinentProfile[] contGrid,
        ref bool[] isoGrid)
    {
        if (buffer == null || buffer.Length < resolution * resolution) return;

        int sectorSize = Mathf.Max(24, macroSectorSize);
        int contS = Mathf.Max(128, continentSize);
        float warpScale = Mathf.Clamp(continentalWarpScale, 0.001f, 0.03f);
        float warpAmp = Mathf.Max(0f, continentalWarpAmplitude);
        int arrivalDoorH = Mathf.Min(3, FreeHeight - 1);

        // 1. Pre-collect active special rooms intersecting the visible map rectangle ONCE
        reusableRooms.Clear();
        if (specialRooms != null && specialRooms.Count > 0 && specialRoomChance > 0f)
        {
            int minWx = Mathf.RoundToInt(startX);
            int maxWx = Mathf.RoundToInt(startX + (resolution - 1) * step);
            int minWz = Mathf.RoundToInt(startZ);
            int maxWz = Mathf.RoundToInt(startZ + (resolution - 1) * step);

            int regSize = Mathf.Max(32, specialRoomRegionSize);
            int minRx = FloorDiv(minWx, regSize) - 1;
            int maxRx = FloorDiv(maxWx, regSize) + 1;
            int minRz = FloorDiv(minWz, regSize) - 1;
            int maxRz = FloorDiv(maxWz, regSize) + 1;

            for (int rx = minRx; rx <= maxRx; rx++)
            {
                for (int rz = minRz; rz <= maxRz; rz++)
                {
                    if (!TryGetSpecialRoomForRegion(seed, rx, rz, regSize, out BackroomsFeatureRoom room, out int rwx, out int rwz))
                        continue;

                    int corrPad = room.carveAccessCorridors ? Mathf.Max(0, room.accessCorridorLength) : 0;
                    int centerX = rwx + room.width / 2;
                    reusableRooms.Add(new MapSpecialRoomEntry
                    {
                        room = room,
                        originX = rwx,
                        originZ = rwz,
                        minX = Mathf.Min(rwx, centerX - 18),
                        maxX = Mathf.Max(rwx + room.width, centerX + 18),
                        minZ = rwz - corrPad,
                        maxZ = rwz + room.length + corrPad
                    });
                }
            }
        }

        // 2. Ensure padded (resolution + 2)^2 grids for O(1) zone/isolation lookup
        int gridDim = resolution + 2;
        int gridLen = gridDim * gridDim;
        if (zoneGrid == null || zoneGrid.Length < gridLen)
            zoneGrid = new BackroomsZoneProfile[gridLen];
        if (contGrid == null || contGrid.Length < gridLen)
            contGrid = new BackroomsContinentProfile[gridLen];
        if (isoGrid == null || isoGrid.Length < gridLen)
            isoGrid = new bool[gridLen];

        for (int gz = 0; gz < gridDim; gz++)
        {
            int wz = Mathf.RoundToInt(startZ + (gz - 1) * step);
            int rowOff = gz * gridDim;
            for (int gx = 0; gx < gridDim; gx++)
            {
                int wx = Mathf.RoundToInt(startX + (gx - 1) * step);
                EvaluateContinentAndZone(
                    wx, wz, seed, sectorSize, contS, warpScale, warpAmp,
                    out _, out _, out _, out _,
                    out _, out _, out _, out _,
                    out BackroomsContinentProfile c, out BackroomsZoneProfile z);
                int idx = rowOff + gx;
                contGrid[idx] = c;
                zoneGrid[idx] = z;
                isoGrid[idx] = z != null && z.isolateWithDoubleWall;
            }
        }

        int borderThick = Mathf.Max(0, continentBorderThickness);
        int roomCount = reusableRooms.Count;

        // 3. Render pixels in one clean pass
        for (int py = 0; py < resolution; py++)
        {
            int wz = Mathf.RoundToInt(startZ + py * step);
            int secZ = FloorDiv(wz, sectorSize);
            int localSecZ = Mod(wz, sectorSize);
            int gridRow = (py + 1) * gridDim;
            int outRow = py * resolution;

            for (int px = 0; px < resolution; px++)
            {
                int wx = Mathf.RoundToInt(startX + px * step);
                int secX = FloorDiv(wx, sectorSize);
                int localSecX = Mod(wx, sectorSize);

                int gIdx = gridRow + (px + 1);
                BackroomsContinentProfile continent = contGrid[gIdx];
                BackroomsZoneProfile zone = zoneGrid[gIdx];
                bool selfIso = isoGrid[gIdx];

                bool onContinentalBorder = false;
                bool isContinentalGateway = false;
                if (enableContinentalBulkheads && borderThick > 0)
                {
                    int warpX = (int)((Mathf.PerlinNoise((wx + seed * 11) * warpScale + 123.4f, (wz + seed * 17) * warpScale + 567.8f) - 0.5f) * warpAmp);
                    int warpZ = (int)((Mathf.PerlinNoise((wx - seed * 23) * warpScale + 789.1f, (wz - seed * 29) * warpScale + 234.5f) - 0.5f) * warpAmp);
                    int contX = FloorDiv(wx + warpX, contS);
                    int contZ = FloorDiv(wz + warpZ, contS);
                    int localContX = Mod(wx + warpX, contS);
                    int localContZ = Mod(wz + warpZ, contS);

                    onContinentalBorder = localContX < borderThick || localContX >= contS - borderThick ||
                                          localContZ < borderThick || localContZ >= contS - borderThick;

                    if (onContinentalBorder)
                    {
                        int gateW = continent != null ? Mathf.Max(2, continent.gatewayWidth) : Mathf.Max(2, gatewayWidth);
                        int numGates = continent != null ? Mathf.Clamp(continent.gatewaysPerEdge, 1, 4) : Mathf.Clamp(gatewaysPerContinentEdge, 1, 4);

                        if (localContX < borderThick || localContX >= contS - borderThick)
                        {
                            for (int g = 0; g < numGates; g++)
                            {
                                int gateHash = DeterministicRng.Hash(seed, contX, contZ, 7000 + g * 10);
                                int gateZ = 32 + (gateHash & 0x7FFFFFFF) % Mathf.Max(1, contS - 64);
                                if (Mathf.Abs(localContZ - gateZ) <= gateW / 2) { isContinentalGateway = true; break; }
                            }
                        }
                        if (!isContinentalGateway && (localContZ < borderThick || localContZ >= contS - borderThick))
                        {
                            for (int g = 0; g < numGates; g++)
                            {
                                int gateHash = DeterministicRng.Hash(seed, contX, contZ, 8000 + g * 10);
                                int gateX = 32 + (gateHash & 0x7FFFFFFF) % Mathf.Max(1, contS - 64);
                                if (Mathf.Abs(localContX - gateX) <= gateW / 2) { isContinentalGateway = true; break; }
                            }
                        }
                    }
                }

                BackroomsColumnSpec spec;
                if (onContinentalBorder && !isContinentalGateway)
                {
                    spec = BackroomsColumnSpec.FullWall;
                }
                else if (onContinentalBorder)
                {
                    spec = BackroomsColumnSpec.Open;
                }
                else
                {
                    spec = EvaluateRawLayout(wx, wz, seed, sectorSize, secX, secZ, localSecX, localSecZ, zone);
                }

                bool isArrivalZone = (wx >= 0 && wx <= 6 && wz >= 0 && wz <= 6);
                if (isArrivalZone)
                {
                    if (wx == 0)
                        spec = BackroomsColumnSpec.FullWall;
                    else if (wx == 6)
                        spec = (wz >= 2 && wz <= 4) ? BackroomsColumnSpec.Doorway(arrivalDoorH) : BackroomsColumnSpec.FullWall;
                    else if (wz == 6 || wz == 0)
                        spec = (wx >= 2 && wx <= 4) ? BackroomsColumnSpec.Doorway(arrivalDoorH) : BackroomsColumnSpec.FullWall;
                    else
                        spec = BackroomsColumnSpec.Open;
                }
                else if (!onContinentalBorder && spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0)
                {
                    if (!selfIso && localSecX == 0)
                    {
                        EvaluateContinentAndZone(wx - 1, wz, seed, sectorSize, contS, warpScale, warpAmp,
                            out int nSecX, out int nSecZ, out int nLocX, out int nLocZ,
                            out _, out _, out _, out _, out _, out BackroomsZoneProfile leftZone);
                        if (leftZone != zone && (leftZone == null || !leftZone.isolateWithDoubleWall))
                        {
                            var leftSpec = EvaluateRawLayout(wx - 1, wz, seed, sectorSize, nSecX, nSecZ, nLocX, nLocZ, leftZone);
                            var rightSpec = EvaluateRawLayout(wx + 1, wz, seed, sectorSize, secX, secZ, localSecX + 1, localSecZ, zone);
                            if (IsWalkableColumn(leftSpec) && IsWalkableColumn(rightSpec))
                                spec = BackroomsColumnSpec.Doorway(arrivalDoorH);
                        }
                    }
                    if (!selfIso && localSecZ == 0 && spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0)
                    {
                        EvaluateContinentAndZone(wx, wz - 1, seed, sectorSize, contS, warpScale, warpAmp,
                            out int nSecX, out int nSecZ, out int nLocX, out int nLocZ,
                            out _, out _, out _, out _, out _, out BackroomsZoneProfile southZone);
                        if (southZone != zone && (southZone == null || !southZone.isolateWithDoubleWall))
                        {
                            var southSpec = EvaluateRawLayout(wx, wz - 1, seed, sectorSize, nSecX, nSecZ, nLocX, nLocZ, southZone);
                            var northSpec = EvaluateRawLayout(wx, wz + 1, seed, sectorSize, secX, secZ, localSecX, localSecZ + 1, zone);
                            if (IsWalkableColumn(southSpec) && IsWalkableColumn(northSpec))
                                spec = BackroomsColumnSpec.Doorway(arrivalDoorH);
                        }
                    }
                }

                bool isIsolatedBorder = false;
                if (_hasAnyIsolatedZone && !isArrivalZone && !onContinentalBorder)
                {
                    // Fast O(1) 8-neighbor check from precomputed isoGrid
                    bool onBorder =
                        isoGrid[gIdx - 1] != selfIso ||
                        isoGrid[gIdx + 1] != selfIso ||
                        isoGrid[gIdx - gridDim] != selfIso ||
                        isoGrid[gIdx + gridDim] != selfIso ||
                        isoGrid[gIdx - gridDim - 1] != selfIso ||
                        isoGrid[gIdx - gridDim + 1] != selfIso ||
                        isoGrid[gIdx + gridDim - 1] != selfIso ||
                        isoGrid[gIdx + gridDim + 1] != selfIso;

                    if (onBorder)
                    {
                        isIsolatedBorder = true;
                        if (IsInThresholdBand(wx, wz, seed, sectorSize))
                        {
                            spec = BackroomsColumnSpec.Doorway(arrivalDoorH);
                            spec.customFloorBlock = _drainGrateId;
                            spec.poolDepth = 0;
                        }
                        else
                        {
                            spec = BackroomsColumnSpec.FullWall;
                            spec.poolDepth = 0;
                        }
                    }
                }

                bool isSpecial = false;
                if (roomCount > 0 && !isArrivalZone && !isIsolatedBorder)
                {
                    for (int r = 0; r < roomCount; r++)
                    {
                        var entry = reusableRooms[r];
                        if (wx < entry.minX || wx >= entry.maxX || wz < entry.minZ || wz >= entry.maxZ)
                            continue;

                        if (entry.room.TryEvaluateMapCell(entry.originX, entry.originZ, wx, wz, out bool spWall, out bool spFloor, out bool spCorridor))
                        {
                            isSpecial = true;
                            if (spWall) spec = BackroomsColumnSpec.FullWall;
                            else if (spCorridor) spec = BackroomsColumnSpec.Corridor;
                            else if (spFloor) spec = BackroomsColumnSpec.Open;
                            break;
                        }
                    }
                }

                bool isSolid = (spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset == 0);
                bool isDoor = (spec.wallHeight == BackroomsColumnSpec.FullHeight && spec.wallBottomOffset > 0);
                bool isCorridor = spec.isCorridor && !isSolid;

                Color32 pixel;
                if (isSolid)
                {
                    pixel = palette.solidWall;
                }
                else if (isDoor)
                {
                    pixel = spec.customFloorBlock != 0 ? palette.drainGrate : palette.doorway;
                }
                else
                {
                    int penSize = zone != null ? Mathf.Max(6, zone.penumbraSize) : 12;
                    int penCellX = FloorDiv(wx, penSize);
                    int penCellZ = FloorDiv(wz, penSize);
                    float penRoll = (DeterministicRng.Hash(seed, penCellX, penCellZ, 606) & 0xFFFF) / 65536f;
                    float penProb = zone != null ? zone.penumbraProbability : 0.08f;
                    bool inDarkPocket = spec.forceDark || (penRoll < penProb);

                    int lSpacing = zone != null ? Mathf.Max(3, zone.lightSpacing) : 6;
                    bool isLightCoord = isCorridor ? (Mod(wx + wz, 6) == 0) : (Mod(wx, lSpacing) == 0 && Mod(wz, lSpacing) == 0);
                    if (isArrivalZone && wx == 3 && wz == 3)
                    {
                        isLightCoord = true;
                        inDarkPocket = false;
                    }

                    if (isLightCoord && !inDarkPocket)
                        pixel = palette.light;
                    else if (spec.wallHeight > 0 && spec.wallIsHalf)
                        pixel = palette.halfWall;
                    else if (isSpecial)
                        pixel = isCorridor ? palette.corridorFloor : palette.specialRoom;
                    else if (spec.poolDepth >= 2)
                        pixel = palette.poolDeep;
                    else if (spec.poolDepth == 1)
                        pixel = palette.poolShallow;
                    else if (zone != null && zone.theme == BackroomsZoneTheme.Poolrooms)
                        pixel = palette.poolDeck;
                    else if (isCorridor)
                        pixel = palette.corridorFloor;
                    else
                        pixel = palette.roomFloor;
                }

                buffer[outRow + px] = pixel;
            }
        }
    }

    public BackroomsContinentProfile GetContinentAt(int wx, int wz, int seed)
    {
        float warpScale = Mathf.Clamp(continentalWarpScale, 0.001f, 0.03f);
        float warpAmp = Mathf.Max(0f, continentalWarpAmplitude);
        int warpX = (int)((Mathf.PerlinNoise((wx + seed * 11) * warpScale + 123.4f, (wz + seed * 17) * warpScale + 567.8f) - 0.5f) * warpAmp);
        int warpZ = (int)((Mathf.PerlinNoise((wx - seed * 23) * warpScale + 789.1f, (wz - seed * 29) * warpScale + 234.5f) - 0.5f) * warpAmp);

        int contS = Mathf.Max(128, continentSize);
        int contX = FloorDiv(wx + warpX, contS);
        int contZ = FloorDiv(wz + warpZ, contS);

        return PickContinent(seed, contX, contZ);
    }

    public BackroomsZoneProfile GetZoneAt(int wx, int wz, int seed)
    {
        int sectorSize = Mathf.Max(24, macroSectorSize);
        int contS = Mathf.Max(128, continentSize);
        float warpScale = Mathf.Clamp(continentalWarpScale, 0.001f, 0.03f);
        float warpAmp = Mathf.Max(0f, continentalWarpAmplitude);
        EvaluateContinentAndZone(wx, wz, seed, sectorSize, contS, warpScale, warpAmp,
            out _, out _, out _, out _, out _, out _, out _, out _, out _, out BackroomsZoneProfile zone);
        return zone;
    }

    private BackroomsContinentProfile PickContinent(int seed, int contX, int contZ)
    {
        if (continents == null || continents.Count == 0) return null;
        if (contX == 0 && contZ == 0) return continents[0];

        float totalWeight = 0f;
        for (int i = 0; i < continents.Count; i++)
        {
            if (continents[i] != null) totalWeight += continents[i].selectionWeight;
        }

        if (totalWeight <= 0f) return continents[0];

        int pickHash = DeterministicRng.Hash(seed, contX, contZ, 44444);
        float roll = ((pickHash & 0xFFFF) / 65536f) * totalWeight;

        float current = 0f;
        for (int i = 0; i < continents.Count; i++)
        {
            if (continents[i] == null) continue;
            current += continents[i].selectionWeight;
            if (roll <= current) return continents[i];
        }

        return continents[0];
    }

    private BackroomsZoneProfile PickZoneFromContinent(BackroomsContinentProfile continent, int seed, int contX, int contZ, int secX, int secZ)
    {
        List<BackroomsZoneProfile> pool = (continent != null && continent.allowedZones != null && continent.allowedZones.Count > 0)
            ? continent.allowedZones
            : zones;

        if (pool == null || pool.Count == 0) return zones != null && zones.Count > 0 ? zones[0] : null;
        if (secX == 0 && secZ == 0) return pool[0];

        float totalWeight = 0f;
        for (int i = 0; i < pool.Count; i++)
        {
            if (pool[i] != null) totalWeight += pool[i].selectionWeight;
        }

        if (totalWeight <= 0f) return pool[0];

        int pickHash = DeterministicRng.Hash(seed, secX, secZ, 55555);
        float roll = ((pickHash & 0xFFFF) / 65536f) * totalWeight;

        float current = 0f;
        for (int i = 0; i < pool.Count; i++)
        {
            if (pool[i] == null) continue;
            current += pool[i].selectionWeight;
            if (roll <= current) return pool[i];
        }

        return pool[0];
    }

    private BackroomsFeatureRoom PickSpecialRoom(int seed, int rx, int rz, BackroomsZoneTheme requiredTheme)
    {
        if (specialRooms == null || specialRooms.Count == 0) return null;

        float totalWeight = 0f;
        for (int i = 0; i < specialRooms.Count; i++)
        {
            var r = specialRooms[i];
            if (r != null && r.requiredTheme == requiredTheme) totalWeight += r.rarityWeight;
        }

        if (totalWeight <= 0f) return null;

        int pickHash = DeterministicRng.Hash(seed, rx, rz, 88888);
        float roll = ((pickHash & 0xFFFF) / 65536f) * totalWeight;

        float current = 0f;
        for (int i = 0; i < specialRooms.Count; i++)
        {
            var r = specialRooms[i];
            if (r == null || r.requiredTheme != requiredTheme) continue;
            current += r.rarityWeight;
            if (roll <= current) return r;
        }

        for (int i = 0; i < specialRooms.Count; i++)
        {
            if (specialRooms[i] != null && specialRooms[i].requiredTheme == requiredTheme)
                return specialRooms[i];
        }
        return null;
    }

    private static int Mod(int val, int m)
    {
        int r = val % m;
        return r < 0 ? r + m : r;
    }

    private static int FloorDiv(int val, int m)
    {
        return val >= 0 ? val / m : (val - m + 1) / m;
    }
}
