using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  PoolroomsLayout — Dedicated aquatic architecture layout for the Poolrooms:
//    • ~50% Deep Pool Chambers (poolDepth = 2, most common) with dry tiled deck
//      perimeters, submerged Depth-1 ceramic steps on all 4 cardinal sides, and
//      occasional 2x2 tiled columns rising from the basin.
//    • ~32% Extensive Flooded Wading Halls (poolDepth = 1) with Outlast-style
//      murky wading water spanning wide halls, raised dry ceramic refuge
//      platforms scattered inside the water, and frequent dark pockets.
//    • ~18% Dry Colonnades & Drainage Canal Halls for rhythmic contrast.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Layout_Poolrooms", menuName = "VoxelWorld/Backrooms/Layouts/Poolrooms")]
public class PoolroomsLayout : BackroomsLayoutStrategy
{
    private const int HallSize = 24;

    private enum HallArchetype
    {
        DeepPool = 0,     // depth 2 (more common)
        FloodedWading = 1,// depth 1 extensive + dry islands + dark pockets
        CanalColonnade = 2
    }

    public override BackroomsColumnSpec Evaluate(in BackroomsLayoutContext c)
    {
        int hx = FloorDiv(c.wx, HallSize);
        int hz = FloorDiv(c.wz, HallSize);
        int ux = Mod(c.wx, HallSize);
        int uz = Mod(c.wz, HallSize);

        var spec = default(BackroomsColumnSpec);
        HallArchetype arch = PickArchetype(c.seed, hx, hz);

        // Dark pockets happen frequently in FloodedWading halls (Outlast atmosphere) and sometimes in DeepPool
        float darkChance = arch == HallArchetype.FloodedWading ? 0.45f : (arch == HallArchetype.DeepPool ? 0.18f : 0.08f);
        if (Hash01(c.seed, hx, hz, 709) < darkChance)
            spec.forceDark = true;

        // ── 1. Hall Boundary Partitions (ux == 0 or uz == 0) ──────────────────
        bool onEdgeX = (ux == 0);
        bool onEdgeZ = (uz == 0);

        if (onEdgeX)
        {
            bool hasWall = Hash01(c.seed, hx, hz, 311) < 0.45f;
            if (hasWall)
            {
                int openW = 5 + (PosHash(c.seed, hx, hz, 312) % 3); // 5..7 wide doorway
                int openStart = 6 + (PosHash(c.seed, hx, hz, 313) % (HallSize - 10 - openW));
                bool inDoor = uz >= openStart && uz < openStart + openW;
                if (inDoor)
                {
                    spec.wallHeight = BackroomsColumnSpec.FullHeight;
                    spec.wallBottomOffset = 3;
                    spec.ceilingDrop = 1;
                    spec.isCorridor = true;
                }
                else
                {
                    spec.wallHeight = BackroomsColumnSpec.FullHeight;
                }
                return spec;
            }
            else
            {
                spec.ceilingDrop = 1;
            }
        }

        if (onEdgeZ && spec.wallHeight == 0)
        {
            bool hasWall = Hash01(c.seed, hx, hz, 411) < 0.45f;
            if (hasWall)
            {
                int openW = 5 + (PosHash(c.seed, hx, hz, 412) % 3);
                int openStart = 6 + (PosHash(c.seed, hx, hz, 413) % (HallSize - 10 - openW));
                bool inDoor = ux >= openStart && ux < openStart + openW;
                if (inDoor)
                {
                    spec.wallHeight = BackroomsColumnSpec.FullHeight;
                    spec.wallBottomOffset = 3;
                    spec.ceilingDrop = 1;
                    spec.isCorridor = true;
                }
                else
                {
                    spec.wallHeight = BackroomsColumnSpec.FullHeight;
                }
                return spec;
            }
            else
            {
                spec.ceilingDrop = 1;
            }
        }

        // ── 2. Hall Interior Floor Depth, Submerged Steps, Islands & Pillars ───
        switch (arch)
        {
            case HallArchetype.DeepPool:
                EvaluateDeepPoolHall(c.seed, hx, hz, ux, uz, ref spec);
                break;

            case HallArchetype.FloodedWading:
                EvaluateFloodedWadingHall(c.seed, hx, hz, ux, uz, onEdgeX, onEdgeZ, ref spec);
                break;

            default:
                EvaluateCanalColonnadeHall(c.seed, hx, hz, ux, uz, ref spec);
                break;
        }

        return spec;
    }

    private static HallArchetype PickArchetype(int seed, int hx, int hz)
    {
        float roll = Hash01(seed, hx, hz, 701);
        if (roll < 0.50f) return HallArchetype.DeepPool;       // Most common
        if (roll < 0.82f) return HallArchetype.FloodedWading;  // Extensive shallow wading + islands
        return HallArchetype.CanalColonnade;
    }

    private static void EvaluateDeepPoolHall(int seed, int hx, int hz, int ux, int uz, ref BackroomsColumnSpec spec)
    {
        // Perimeter 3-block dry ceramic deck [0..2] and [21..23]
        if (ux <= 2 || ux >= HallSize - 3 || uz <= 2 || uz >= HallSize - 3)
        {
            spec.poolDepth = 0;
            return;
        }

        // Submerged 2x2 ceramic pillars rising from the deep pool
        if (Hash01(seed, hx, hz, 705) < 0.65f)
        {
            bool inPillarX = (ux >= 7 && ux <= 8) || (ux >= 15 && ux <= 16);
            bool inPillarZ = (uz >= 7 && uz <= 8) || (uz >= 15 && uz <= 16);
            if (inPillarX && inPillarZ)
            {
                spec.wallHeight = BackroomsColumnSpec.FullHeight;
                spec.poolDepth = 0;
                return;
            }
        }

        // Optional dry center refuge island (3x3) with submerged Depth-1 ring for hopping across deep pools
        bool hasCenterIsland = Hash01(seed, hx, hz, 707) < 0.40f;
        if (hasCenterIsland)
        {
            if (ux >= 10 && ux <= 13 && uz >= 10 && uz <= 13)
            {
                spec.poolDepth = 0;
                return;
            }
            if (ux >= 9 && ux <= 14 && uz >= 9 && uz <= 14)
            {
                spec.poolDepth = 1; // Submerged step around center platform
                return;
            }
        }

        // Guaranteed submerged Depth-1 tile steps along all 4 cardinal sides so player can always step in/out (<=1 block step)
        bool onCardinalBand = (uz >= 9 && uz <= 14) || (ux >= 9 && ux <= 14);
        bool onInnerLip =
            ((ux == 3 || ux == 4 || ux == HallSize - 4 || ux == HallSize - 5) && uz >= 9 && uz <= 14) ||
            ((uz == 3 || uz == 4 || uz == HallSize - 4 || uz == HallSize - 5) && ux >= 9 && ux <= 14);

        spec.poolDepth = onInnerLip ? (byte)1 : (byte)2;
    }

    private static void EvaluateFloodedWadingHall(
        int seed, int hx, int hz, int ux, int uz,
        bool onEdgeX, bool onEdgeZ,
        ref BackroomsColumnSpec spec)
    {
        // Keep exact border edge dry if it had a partition wall check, otherwise extend shallow water seamlessly
        if (onEdgeX || onEdgeZ)
        {
            spec.poolDepth = 1;
            return;
        }

        // Scattered raised dry ceramic refuge islands (3x3 / 4x3) for climbing out and orienting
        int variant = PosHash(seed, hx, hz, 731) % 3;
        bool onIslandA = (ux >= 4 && ux <= 7 && uz >= 4 && uz <= 6);
        bool onIslandB = (ux >= 15 && ux <= 18 && uz >= 5 && uz <= 8);
        bool onIslandC = (ux >= 7 && ux <= 10 && uz >= 15 && uz <= 18);
        bool onIslandD = variant != 0 && (ux >= 15 && ux <= 19 && uz >= 15 && uz <= 17);

        if (onIslandA || onIslandB || onIslandC || onIslandD)
        {
            spec.poolDepth = 0;
            // Small column or half-wall lip on corner of island for visual texture
            if (variant == 2 && ux == 16 && uz == 6)
                spec.wallHeight = BackroomsColumnSpec.FullHeight;
            return;
        }

        // Partial submerged baffle wall creating dark Outlast sightline corners inside the wading pool
        if (ux == 12 && uz >= 9 && uz <= 14 && variant == 1)
        {
            spec.wallHeight = BackroomsColumnSpec.FullHeight;
            spec.poolDepth = 0;
            return;
        }

        spec.poolDepth = 1;
    }

    private static void EvaluateCanalColonnadeHall(int seed, int hx, int hz, int ux, int uz, ref BackroomsColumnSpec spec)
    {
        // Pillars at hall corners of inner colonnade
        bool inPillarX = (ux >= 5 && ux <= 6) || (ux >= 17 && ux <= 18);
        bool inPillarZ = (uz >= 5 && uz <= 6) || (uz >= 17 && uz <= 18);
        if (inPillarX && inPillarZ)
        {
            spec.wallHeight = BackroomsColumnSpec.FullHeight;
            spec.poolDepth = 0;
            return;
        }

        // Central drainage canal (along X or Z depending on hall seed) with dry walkway bridges
        bool alongZ = (PosHash(seed, hx, hz, 751) & 1) == 0;
        int coord = alongZ ? ux : uz;
        int cross = alongZ ? uz : ux;

        if (coord >= 10 && coord <= 13 && (cross < 9 || cross > 14))
        {
            bool deepCenter = (coord == 11 || coord == 12) && cross >= 4 && cross <= HallSize - 5 && cross != 8 && cross != 15;
            spec.poolDepth = deepCenter ? (byte)2 : (byte)1;
            return;
        }

        spec.poolDepth = 0;
    }
}
