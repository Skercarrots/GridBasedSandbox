using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  CorridorMazeLayout — Canonical Liminal Network (Found Footage & Film Accurate).
//
//  Key Architectural Features (Matches Canonical Film & Lore Maps):
//  • Sparse, Distant Rooms: Rooms are separated by long stretches of winding
//    hallways and solid wall mass, appearing organically every 30-70 meters.
//  • Organic, Non-Square Geometries:
//      - L-shaped chambers with corner turns.
//      - T-shaped halls with deep recessed alcoves / nooks.
//      - Elongated rectangular galleries (aspect ratios 2:1 and 3:1).
//      - Hypostyle halls with support pillars (original 4chan photo).
//      - Compact utility / storage chambers.
//  • Winding Orthogonal Hallways: 2-3 block wide corridors with 90-degree doglegs,
//    T-junctions, and dead-end cul-de-sacs cutting through solid drywall mass.
//  • Guaranteed Doorways & Exits: Corridors naturally puncture room perimeters
//    to create guaranteed doorways (standard 3x2, wide archways, or cased openings).
//  • Negative Space: Unexplored areas between distant rooms are solid wall mass.
//  • 100% thread-safe, deterministic, allocation-free, and seam-free across chunks.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Layout_CorridorMaze", menuName = "VoxelWorld/Backrooms/Layouts/Corridor Maze (3x3)")]
public class CorridorMazeLayout : BackroomsLayoutStrategy
{
    [Header("Macro Grid & Distances")]
    [Tooltip("Distance in blocks between sector node centers (24 divides 48-block macro sectors evenly).")]
    [Range(16, 48)]
    public int corridorGridSize = 24;

    [Tooltip("Width of corridors in blocks (user requested: 3).")]
    [Range(2, 4)]
    public int corridorWidth = 3;

    [Header("Room Distribution & Spacing")]
    [Tooltip("Probability of a cell containing a feature room (0.2 to 0.5). Lower = rooms farther apart with more corridor stretches in between.")]
    [Range(0.15f, 0.60f)]
    public float roomProbability = 0.35f;

    [Tooltip("Minimum room dimension in blocks.")]
    [Range(6, 14)]
    public int roomMinSize = 8;

    [Tooltip("Maximum room dimension in blocks.")]
    [Range(10, 28)]
    public int roomMaxSize = 16;

    [Header("Corridor Network & Winding")]
    [Tooltip("Chance of connecting extra loop edges beyond the guaranteed spanning tree.")]
    [Range(0.4f, 0.95f)]
    public float corridorBranchChance = 0.75f;

    [Tooltip("Chance of an optional dead-end corridor branching off (cul-de-sac).")]
    [Range(0.0f, 0.40f)]
    public float deadEndBranchChance = 0.20f;

    [Header("Doorways & Clearances")]
    [Tooltip("Height in blocks of doorway openings (3 on 4-block walls leaves a 1-block header).")]
    [Range(2, 3)]
    public int doorHeight = 3;

    [Tooltip("Width of doorway openings in blocks (user requested: 3).")]
    [Range(2, 4)]
    public int doorWidth = 3;

    [Tooltip("Base chance that a room cell adds a secondary side-alcove / doorway spur.")]
    [Range(0.0f, 0.8f)]
    public float roomDoorProbability = 0.45f;

    [Header("Variety & Lore Features")]
    [Tooltip("Enable irregular room shapes: L-shaped, T-shaped, elongated galleries, alcoves.")]
    public bool enableIrregularShapes = true;

    [Tooltip("Enable support pillars inside large rooms (original 4chan photo style).")]
    public bool enablePillarsInLargeRooms = true;

    [Header("Deformities & Diagonal Architecture (Non-Euclidean Lore)")]
    [Tooltip("Chance that a generated room has diagonal, slanted, or trapezoidal walls (0 = only straight orthogonal rooms, 1 = all rooms deformed).")]
    [Range(0f, 1f)]
    public float diagonalRoomChance = 0.15f;

    [Tooltip("How strongly the diagonal walls slope (wedge angle intensity, 0.2 = gentle slope, 0.7 = sharp diagonal wedge).")]
    [Range(0.2f, 0.8f)]
    public float diagonalSlopeIntensity = 0.5f;

    public override BackroomsColumnSpec Evaluate(in BackroomsLayoutContext ctx)
    {
        int wx = ctx.wx;
        int wz = ctx.wz;
        int seed = ctx.seed;

        int C = Mathf.Max(16, corridorGridSize);

        // Read zone profile overrides so different CorridorMaze zones feel genuinely distinct
        int effW = Mathf.Clamp(corridorWidth, 2, 4);
        float effRoomProb = roomProbability;
        int effMinSize = Mathf.Max(6, roomMinSize);
        int effMaxSize = Mathf.Max(effMinSize + 2, roomMaxSize);
        float effDeadEnd = deadEndBranchChance;
        int effDoorH = Mathf.Clamp(doorHeight, 2, 3);
        bool effPillars = enablePillarsInLargeRooms;

        if (ctx.zone != null)
        {
            if (ctx.zone.openingWidthMax <= 2 || ctx.zone.hallSize <= 18)
            {
                // Tight claustrophobic office maze
                effW = 2;
                effDoorH = 2;
                effRoomProb = Mathf.Max(roomProbability, 0.48f);
                effMinSize = 6;
                effMaxSize = 12;
                effDeadEnd = Mathf.Max(deadEndBranchChance, 0.30f);
            }
            else if (ctx.zone.pillarProbability <= 0.08f)
            {
                // Endless winding 3x3 corridors with sparse rooms
                effW = Mathf.Clamp(corridorWidth, 2, 4);
                effRoomProb = roomProbability * 0.55f;
                effDeadEnd = Mathf.Max(deadEndBranchChance, 0.25f);
                effPillars = false;
            }
        }

        int minOff = -((effW - 1) / 2);
        int maxOff = effW / 2;
        int dW = Mathf.Clamp(doorWidth, 2, effW);

        // ── Special Spawn / Arrival Chamber at (0, 0) ────────────────────────
        if (wx >= 0 && wx <= 6 && wz >= 0 && wz <= 6)
        {
            if (wx == 0 && wz >= 0 && wz <= 6)
                return BackroomsColumnSpec.FullWall;
            if (wx == 6 && wz >= 2 && wz <= 4)
                return BackroomsColumnSpec.Doorway(effDoorH);
            if (wz == 6 && wx >= 2 && wx <= 4)
                return BackroomsColumnSpec.Doorway(effDoorH);
            if (wz == 0 && wx >= 2 && wx <= 4)
                return BackroomsColumnSpec.Doorway(effDoorH);
            if (wx == 6 || wz == 0 || wz == 6)
                return BackroomsColumnSpec.FullWall;

            return BackroomsColumnSpec.Open;
        }

        int curCellX = FloorDiv(wx, C);
        int curCellZ = FloorDiv(wz, C);

        // ── Step 1: Check if inside any Feature Room (in 3x3 neighborhood) ───
        bool inRoomInterior = false;
        bool onRoomPerimeter = false;
        bool isRoomPillar = false;

        for (int dx = -1; dx <= 1; dx++)
        {
            int kcx = curCellX + dx;
            for (int dz = -1; dz <= 1; dz++)
            {
                int kcz = curCellZ + dz;

                EvaluateCellRoom(seed, kcx, kcz, C, wx, wz, effRoomProb, effMinSize, effMaxSize, effPillars,
                    out bool inside, out bool perim, out bool pillar);

                if (pillar) isRoomPillar = true;
                if (inside) inRoomInterior = true;
                if (perim) onRoomPerimeter = true;
            }
        }

        // ── Step 2: Check if inside any Corridor (in 3x3 neighborhood) ───────
        bool inCorridor = false;
        bool isCorridorTransverseBeam = false;

        for (int dx = -1; dx <= 1; dx++)
        {
            int kcx = curCellX + dx;
            for (int dz = -1; dz <= 1; dz++)
            {
                int kcz = curCellZ + dz;

                if (EvaluateCellCorridors(seed, kcx, kcz, C, minOff, maxOff, effRoomProb, effDeadEnd, wx, wz, out bool beam))
                {
                    inCorridor = true;
                    if (beam) isCorridorTransverseBeam = true;
                }
            }
        }

        // ── Step 3: Resolve Block Placement ──────────────────────────────────
        // A. Room interior (evaluated before perimeter so adjacent overlapping rooms merge cleanly)
        if (inRoomInterior)
        {
            if (isRoomPillar && !inCorridor)
                return BackroomsColumnSpec.FullWall;
            return BackroomsColumnSpec.Open;
        }

        // B. Room perimeter walls (corridors carve guaranteed framed doorways)
        if (onRoomPerimeter)
        {
            if (inCorridor)
                return BackroomsColumnSpec.Doorway(effDoorH);

            return BackroomsColumnSpec.FullWall;
        }

        // D. Inside corridor
        if (inCorridor)
        {
            if (isCorridorTransverseBeam)
            {
                var spec = BackroomsColumnSpec.Corridor;
                spec.ceilingDrop = 1; // Subtle dropped ceiling beam lintel
                return spec;
            }
            return BackroomsColumnSpec.Corridor;
        }

        // E. Negative Space (Solid wall mass / drywall void between rooms)
        return BackroomsColumnSpec.FullWall;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Room Shape & Geometry Evaluation
    // ─────────────────────────────────────────────────────────────────────────

    private void EvaluateCellRoom(
        int seed, int kcx, int kcz, int C, int wx, int wz,
        float effRoomProb, int minS, int maxS, bool effPillars,
        out bool inside, out bool onPerimeter, out bool isPillar)
    {
        inside = false;
        onPerimeter = false;
        isPillar = false;

        // Skip spawn cell (it has its own custom spawn chamber)
        if (kcx == 0 && kcz == 0) return;

        // Check if this cell spawned a room (sparse distribution)
        int rSeed = PosHash(seed, kcx, kcz, 4001);
        float rRoll = (rSeed & 0xFFFF) / 65536f;
        if (rRoll >= effRoomProb) return;

        // Node center
        GetNodePos(seed, kcx, kcz, C, out int nx, out int nz);

        // Dimensions (keep comfortably within cell so neighboring rooms never collide)
        int maxAllowed = Mathf.Max(6, C - 10);
        int rw = minS + ((rSeed >> 4) % (maxS - minS + 1));
        int rl = minS + ((rSeed >> 8) % (maxS - minS + 1));
        rw = Mathf.Clamp(rw, 6, maxAllowed);
        rl = Mathf.Clamp(rl, 6, maxAllowed);

        int shapeType = enableIrregularShapes ? ((rSeed >> 16) % 5) : 0;

        int x0 = nx - rw / 2;
        int x1 = x0 + rw - 1;
        int z0 = nz - rl / 2;
        int z1 = z0 + rl - 1;

        // Quick AABB reject
        if (wx < x0 - 2 || wx > x1 + 2 || wz < z0 - 2 || wz > z1 + 2) return;

        // Check if this room has a diagonal/wedge wall deformity
        bool isDiagonal = ((rSeed >> 12) & 0xFF) < (diagonalRoomChance * 255f);

        if (isDiagonal && rw >= 10 && rl >= 10)
        {
            EvaluateDiagonalRoom(wx, wz, x0, x1, z0, z1, rw, rl, rSeed, effPillars,
                out inside, out onPerimeter, out isPillar);
            return;
        }

        switch (shapeType)
        {
            case 1:
                // ── L-Shaped Room ─────────────────────────────────────────────
                EvaluateLShapedRoom(wx, wz, x0, x1, z0, z1, rw, rl, rSeed,
                    out inside, out onPerimeter);
                break;

            case 2:
                // ── T-Shaped Room / Room with Alcove ──────────────────────────
                EvaluateTShapedRoom(wx, wz, x0, x1, z0, z1, rw, rl, rSeed,
                    out inside, out onPerimeter);
                break;

            case 3:
                // ── Hypostyle Chamber with Pillars ────────────────────────────
                EvaluatePillaredRoom(wx, wz, x0, x1, z0, z1, rw, rl, effPillars,
                    out inside, out onPerimeter, out isPillar);
                break;

            default:
                // ── Staggered Rectangle / Gallery ─────────────────────────────
                EvaluateRectRoom(wx, wz, x0, x1, z0, z1,
                    out inside, out onPerimeter);
                break;
        }
    }

    private void EvaluateDiagonalRoom(
        int wx, int wz, int x0, int x1, int z0, int z1, int rw, int rl, int rSeed, bool effPillars,
        out bool inside, out bool onPerimeter, out bool isPillar)
    {
        inside = false;
        onPerimeter = false;
        isPillar = false;

        int variant = (rSeed >> 20) & 3;
        float intensity = Mathf.Clamp(diagonalSlopeIntensity, 0.2f, 0.8f);

        if (!IsInDiagonalBounds(wx, wz, x0, x1, z0, z1, rw, rl, variant, intensity))
            return;

        // 4-way neighbor check ensures 4-connected walls with no diagonal gaps
        bool pE = !IsInDiagonalBounds(wx + 1, wz, x0, x1, z0, z1, rw, rl, variant, intensity);
        bool pW = !IsInDiagonalBounds(wx - 1, wz, x0, x1, z0, z1, rw, rl, variant, intensity);
        bool pN = !IsInDiagonalBounds(wx, wz + 1, x0, x1, z0, z1, rw, rl, variant, intensity);
        bool pS = !IsInDiagonalBounds(wx, wz - 1, x0, x1, z0, z1, rw, rl, variant, intensity);

        if (pE || pW || pN || pS)
        {
            onPerimeter = true;
            return;
        }

        inside = true;

        if (effPillars && rw >= 14 && rl >= 12)
        {
            int pX1 = x0 + rw / 3;
            int pX2 = x0 + 2 * rw / 3;
            int pZ1 = z0 + rl / 3;
            int pZ2 = z0 + 2 * rl / 3;

            if ((wx == pX1 || wx == pX2) && (wz == pZ1 || wz == pZ2))
            {
                isPillar = true;
            }
        }
    }

    private static bool IsInDiagonalBounds(int wx, int wz, int x0, int x1, int z0, int z1, int rw, int rl, int variant, float intensity)
    {
        if (wx < x0 || wx > x1 || wz < z0 || wz > z1) return false;

        switch (variant)
        {
            case 0:
            {
                int dZ = Mathf.Clamp(Mathf.RoundToInt(rl * intensity), 3, rl - 4);
                int zMin = z0 + ((wx - x0) * dZ) / Mathf.Max(1, rw);
                return wz >= zMin;
            }
            case 1:
            {
                int dZ = Mathf.Clamp(Mathf.RoundToInt(rl * intensity), 3, rl - 4);
                int zMax = z1 - ((wx - x0) * dZ) / Mathf.Max(1, rw);
                return wz <= zMax;
            }
            case 2:
            {
                int dX = Mathf.Clamp(Mathf.RoundToInt(rw * intensity), 3, rw - 4);
                int xMin = x0 + ((wz - z0) * dX) / Mathf.Max(1, rl);
                return wx >= xMin;
            }
            default:
            {
                int dX = Mathf.Clamp(Mathf.RoundToInt(rw * intensity), 3, rw - 4);
                int xMax = x1 - ((wz - z0) * dX) / Mathf.Max(1, rl);
                return wx <= xMax;
            }
        }
    }

    private static void EvaluateRectRoom(
        int wx, int wz, int x0, int x1, int z0, int z1,
        out bool inside, out bool onPerimeter)
    {
        inside = false;
        onPerimeter = false;

        if (wx < x0 || wx > x1 || wz < z0 || wz > z1) return;

        if (wx == x0 || wx == x1 || wz == z0 || wz == z1)
        {
            onPerimeter = true;
        }
        else
        {
            inside = true;
        }
    }

    private static void EvaluateLShapedRoom(
        int wx, int wz, int x0, int x1, int z0, int z1, int rw, int rl, int rSeed,
        out bool inside, out bool onPerimeter)
    {
        inside = false;
        onPerimeter = false;

        // Corner notch cut out of the rectangle
        int notchCorner = (rSeed >> 20) & 3; // 0: NE, 1: NW, 2: SE, 3: SW
        int cutW = Mathf.Max(3, rw / 2);
        int cutL = Mathf.Max(3, rl / 2);

        bool inL = IsInLBounds(wx, wz, x0, x1, z0, z1, cutW, cutL, notchCorner);
        if (!inL) return;

        // On perimeter if any 4-way neighbor is outside the L-shape
        bool pE = !IsInLBounds(wx + 1, wz, x0, x1, z0, z1, cutW, cutL, notchCorner);
        bool pW = !IsInLBounds(wx - 1, wz, x0, x1, z0, z1, cutW, cutL, notchCorner);
        bool pN = !IsInLBounds(wx, wz + 1, x0, x1, z0, z1, cutW, cutL, notchCorner);
        bool pS = !IsInLBounds(wx, wz - 1, x0, x1, z0, z1, cutW, cutL, notchCorner);

        if (pE || pW || pN || pS)
        {
            onPerimeter = true;
        }
        else
        {
            inside = true;
        }
    }

    private static bool IsInLBounds(int wx, int wz, int x0, int x1, int z0, int z1, int cutW, int cutL, int corner)
    {
        if (wx < x0 || wx > x1 || wz < z0 || wz > z1) return false;

        switch (corner)
        {
            case 0: // NE notch removed
                if (wx > x1 - cutW && wz > z1 - cutL) return false;
                break;
            case 1: // NW notch removed
                if (wx < x0 + cutW && wz > z1 - cutL) return false;
                break;
            case 2: // SE notch removed
                if (wx > x1 - cutW && wz < z0 + cutL) return false;
                break;
            case 3: // SW notch removed
                if (wx < x0 + cutW && wz < z0 + cutL) return false;
                break;
        }

        return true;
    }

    private static void EvaluateTShapedRoom(
        int wx, int wz, int x0, int x1, int z0, int z1, int rw, int rl, int rSeed,
        out bool inside, out bool onPerimeter)
    {
        inside = false;
        onPerimeter = false;

        // Carve two corner notches out of [x0..x1, z0..z1] so the T-shape stays strictly inside its cell
        int wingW = Mathf.Max(3, rw / 3);
        int stemL = Mathf.Max(4, rl / 2);
        bool stemNorth = ((rSeed >> 20) & 1) == 0;

        bool inT = IsInTBounds(wx, wz, x0, x1, z0, z1, wingW, stemL, stemNorth);
        if (!inT) return;

        bool pE = !IsInTBounds(wx + 1, wz, x0, x1, z0, z1, wingW, stemL, stemNorth);
        bool pW = !IsInTBounds(wx - 1, wz, x0, x1, z0, z1, wingW, stemL, stemNorth);
        bool pN = !IsInTBounds(wx, wz + 1, x0, x1, z0, z1, wingW, stemL, stemNorth);
        bool pS = !IsInTBounds(wx, wz - 1, x0, x1, z0, z1, wingW, stemL, stemNorth);

        if (pE || pW || pN || pS)
        {
            onPerimeter = true;
        }
        else
        {
            inside = true;
        }
    }

    private static bool IsInTBounds(int wx, int wz, int x0, int x1, int z0, int z1, int wingW, int stemL, bool stemNorth)
    {
        if (wx < x0 || wx > x1 || wz < z0 || wz > z1) return false;
        if (stemNorth)
        {
            // Wide crossbar on South half, narrower stem on North half
            if (wz > z0 + stemL && (wx < x0 + wingW || wx > x1 - wingW)) return false;
        }
        else
        {
            // Wide crossbar on North half, narrower stem on South half
            if (wz < z1 - stemL && (wx < x0 + wingW || wx > x1 - wingW)) return false;
        }
        return true;
    }

    private void EvaluatePillaredRoom(
        int wx, int wz, int x0, int x1, int z0, int z1, int rw, int rl, bool effPillars,
        out bool inside, out bool onPerimeter, out bool isPillar)
    {
        inside = false;
        onPerimeter = false;
        isPillar = false;

        if (wx < x0 || wx > x1 || wz < z0 || wz > z1) return;

        if (wx == x0 || wx == x1 || wz == z0 || wz == z1)
        {
            onPerimeter = true;
            return;
        }

        inside = true;

        if (effPillars && rw >= 12 && rl >= 12)
        {
            int pX1 = x0 + rw / 3;
            int pX2 = x0 + 2 * rw / 3;
            int pZ1 = z0 + rl / 3;
            int pZ2 = z0 + 2 * rl / 3;

            // 1x1 support pillars (iconic Backrooms original photo)
            if ((wx == pX1 || wx == pX2) && (wz == pZ1 || wz == pZ2))
            {
                isPillar = true;
            }
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Corridor Network (2x2 Macro-Block Spanning Tree + Winding Doglegs)
    // ─────────────────────────────────────────────────────────────────────────

    private bool EvaluateCellCorridors(
        int seed, int kcx, int kcz, int C, int minOff, int maxOff,
        float effRoomProb, float effDeadEnd, int wx, int wz,
        out bool isBeam)
    {
        isBeam = false;

        GetNodePos(seed, kcx, kcz, C, out int nxA, out int nzA);

        // 2x2 macro-block coordinates (aligns with 48x48 sectors when C = 24)
        int bx = FloorDiv(kcx, 2);
        int bz = FloorDiv(kcz, 2);
        int lx = Mod(kcx, 2);
        int lz = Mod(kcz, 2);

        // Deterministic spanning-tree guarantees:
        // Within every 2x2 block, at most 1 of the 4 internal cycle edges can be omitted.
        // Between adjacent 2x2 blocks, at least 1 of the 2 bridging edges is forced.
        int skippedInternal = PosHash(seed, bx, bz, 1501) & 3;
        int forcedEastZ = PosHash(seed, bx, bz, 1502) & 1;
        int forcedNorthX = PosHash(seed, bx, bz, 1503) & 1;

        // 1. East Corridor: connects (kcx, kcz) to (kcx + 1, kcz)
        int eastHash = PosHash(seed, kcx, kcz, 1001);
        bool eastMandatory = (kcx == 0 && kcz == 0)
            || (lx == 0 && lz == 0 && skippedInternal != 0)
            || (lx == 0 && lz == 1 && skippedInternal != 1)
            || (lx == 1 && lz == forcedEastZ);
        bool hasEast = eastMandatory || ((eastHash & 0xFF) < (corridorBranchChance * 255f));

        if (hasEast)
        {
            GetNodePos(seed, kcx + 1, kcz, C, out int nxB, out int nzB);

            int turnX = nxA + (nxB - nxA) / 2 + ((eastHash >> 8) % 5 - 2);

            if (IsInSegment(wx, wz, nxA, nzA, turnX, nzA, minOff, maxOff))
            {
                if (wx == turnX && (eastHash & 0x10) != 0) isBeam = true;
                return true;
            }
            if (IsInSegment(wx, wz, turnX, nzA, turnX, nzB, minOff, maxOff))
            {
                return true;
            }
            if (IsInSegment(wx, wz, turnX, nzB, nxB, nzB, minOff, maxOff))
            {
                return true;
            }
        }

        // 2. North Corridor: connects (kcx, kcz) to (kcx, kcz + 1)
        int northHash = PosHash(seed, kcx, kcz, 2001);
        bool northMandatory = (kcx == 0 && kcz == 0)
            || (kcx == 0 && kcz == -1) // Guarantees Arrival Room South doorway connects!
            || (lz == 0 && lx == 0 && skippedInternal != 2)
            || (lz == 0 && lx == 1 && skippedInternal != 3)
            || (lz == 1 && lx == forcedNorthX);
        bool hasNorth = northMandatory || ((northHash & 0xFF) < (corridorBranchChance * 255f));

        if (hasNorth)
        {
            GetNodePos(seed, kcx, kcz + 1, C, out int nxC, out int nzC);

            int turnZ = nzA + (nzC - nzA) / 2 + ((northHash >> 8) % 5 - 2);

            if (IsInSegment(wx, wz, nxA, nzA, nxA, turnZ, minOff, maxOff))
            {
                if (wz == turnZ && (northHash & 0x10) != 0) isBeam = true;
                return true;
            }
            if (IsInSegment(wx, wz, nxA, turnZ, nxC, turnZ, minOff, maxOff))
            {
                return true;
            }
            if (IsInSegment(wx, wz, nxC, turnZ, nxC, nzC, minOff, maxOff))
            {
                return true;
            }
        }

        // 3. Optional Dead-End Cul-de-Sac / Secondary Room Alcove Spur
        int deadHash = PosHash(seed, kcx, kcz, 3001);
        float deadRoll = (deadHash & 0xFF) / 255f;
        bool hasRoom = ((PosHash(seed, kcx, kcz, 4001) & 0xFFFF) / 65536f) < effRoomProb;

        if (deadRoll < effDeadEnd || (hasRoom && roomDoorProbability > 0f && ((deadHash >> 16) & 0xFF) < roomDoorProbability * 255f))
        {
            int dir = (deadHash >> 8) & 3; // 0: East, 1: West, 2: North, 3: South
            int deadLen = 6 + (deadHash >> 12) % 8; // 6 to 13 blocks

            int dX0 = nxA, dZ0 = nzA;
            int dX1 = nxA, dZ1 = nzA;

            switch (dir)
            {
                case 0: dX1 += deadLen; break;
                case 1: dX1 -= deadLen; break;
                case 2: dZ1 += deadLen; break;
                case 3: dZ1 -= deadLen; break;
            }

            if (IsInSegment(wx, wz, dX0, dZ0, dX1, dZ1, minOff, maxOff))
                return true;
        }

        return false;
    }

    private static bool IsInSegment(int wx, int wz, int x1, int z1, int x2, int z2, int minOff, int maxOff)
    {
        // Horizontal segment: z1 == z2
        if (z1 == z2)
        {
            if (wz >= z1 + minOff && wz <= z1 + maxOff)
            {
                int minX = Mathf.Min(x1, x2) + minOff;
                int maxX = Mathf.Max(x1, x2) + maxOff;
                if (wx >= minX && wx <= maxX) return true;
            }
        }
        // Vertical segment: x1 == x2
        else if (x1 == x2)
        {
            if (wx >= x1 + minOff && wx <= x1 + maxOff)
            {
                int minZ = Mathf.Min(z1, z2) + minOff;
                int maxZ = Mathf.Max(z1, z2) + maxOff;
                if (wz >= minZ && wz <= maxZ) return true;
            }
        }
        return false;
    }

    private static void GetNodePos(int seed, int cx, int cz, int C, out int nx, out int nz)
    {
        if (cx == 0 && cz == 0)
        {
            nx = 3;
            nz = 3;
            return;
        }

        int h = PosHash(seed, cx, cz, 777);
        int jMax = Mathf.Max(2, C / 6);
        int jx = ((h & 0xFF) % (2 * jMax + 1)) - jMax;
        int jz = (((h >> 8) & 0xFF) % (2 * jMax + 1)) - jMax;

        nx = cx * C + (C / 2) + jx;
        nz = cz * C + (C / 2) + jz;
    }
}
