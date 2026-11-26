using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  OfficeCubicleLayout — Structured 16x16 office suites with guaranteed 3-wide
//  cardinal doorways and interior half-wall cubicle workstations.
//
//  Divides each 48x48 macro sector cleanly into a 3x3 grid of 16x16 suites.
//  Every boundary between suites has a centered 3-wide doorway, and interior
//  cubicle partitions keep >= 3 blocks clearance from walls, guaranteeing 100%
//  internal and cross-sector connectivity.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Layout_OfficeCubicles", menuName = "VoxelWorld/Backrooms/Layouts/Office Cubicle Suites")]
public class OfficeCubicleLayout : BackroomsLayoutStrategy
{
    [Header("Suite & Cubicle Tuning")]
    [Tooltip("Edge length of each office suite in blocks (16 divides 48-block sectors into 3x3).")]
    [Range(12, 24)]
    public int suiteSize = 16;

    [Tooltip("Height of doorway openings (3 on 4-block walls leaves a 1-block header).")]
    [Range(2, 3)]
    public int doorHeight = 3;

    [Tooltip("Probability that a suite contains interior cubicle half-wall partitions.")]
    [Range(0f, 1f)]
    public float cubicleProbability = 0.85f;

    public override BackroomsColumnSpec Evaluate(in BackroomsLayoutContext ctx)
    {
        int S = Mathf.Max(12, suiteSize);
        int lx = Mod(ctx.wx, S);
        int lz = Mod(ctx.wz, S);
        int sx = FloorDiv(ctx.wx, S);
        int sz = FloorDiv(ctx.wz, S);

        int doorMid = S / 2;
        int dH = Mathf.Clamp(doorHeight, 2, 3);

        // Low-X perimeter wall (shared cleanly across suite borders)
        if (lx == 0)
        {
            if (Mathf.Abs(lz - doorMid) <= 1)
                return BackroomsColumnSpec.Doorway(dH);
            return BackroomsColumnSpec.FullWall;
        }

        // Low-Z perimeter wall
        if (lz == 0)
        {
            if (Mathf.Abs(lx - doorMid) <= 1)
                return BackroomsColumnSpec.Doorway(dH);
            return BackroomsColumnSpec.FullWall;
        }

        // Subtle soffit lintel strip just inside doorways
        if ((lx == 1 || lx == S - 1) && Mathf.Abs(lz - doorMid) <= 1)
        {
            var s = BackroomsColumnSpec.Open;
            s.ceilingDrop = 1;
            return s;
        }
        if ((lz == 1 || lz == S - 1) && Mathf.Abs(lx - doorMid) <= 1)
        {
            var s = BackroomsColumnSpec.Open;
            s.ceilingDrop = 1;
            return s;
        }

        // Interior cubicle half-walls kept strictly in [4 .. S-4] so a 3-wide perimeter aisle always stays open
        int minIn = 4;
        int maxIn = S - 4;
        if (lx < minIn || lx > maxIn || lz < minIn || lz > maxIn)
            return BackroomsColumnSpec.Open;

        int h = PosHash(ctx.seed, sx, sz, 6101);
        if ((h & 0xFF) / 255f >= cubicleProbability)
            return BackroomsColumnSpec.Open;

        int pattern = (h >> 8) & 3;
        bool isHalfWall = false;

        switch (pattern)
        {
            case 0:
                // U-shaped reception / cubicle bay facing +Z
                isHalfWall = (lz == minIn + 1 && lx >= minIn && lx <= maxIn)
                          || ((lx == minIn || lx == maxIn) && lz >= minIn + 1 && lz <= maxIn - 1);
                break;
            case 1:
                // Cross-shaped 4-quadrant office cubicles with open center gap
                isHalfWall = (lx == doorMid && Mathf.Abs(lz - doorMid) >= 2)
                          || (lz == doorMid && Mathf.Abs(lx - doorMid) >= 2);
                break;
            case 2:
                // Parallel twin desk rows
                isHalfWall = (lz == minIn + 1 || lz == maxIn - 1) && lx >= minIn + 1 && lx <= maxIn - 1;
                break;
            default:
                // L-shaped corner workstation
                isHalfWall = (lx == minIn + 1 && lz >= minIn + 1 && lz <= maxIn - 1)
                          || (lz == maxIn - 1 && lx >= minIn + 1 && lx <= maxIn - 1);
                break;
        }

        if (isHalfWall)
        {
            return new BackroomsColumnSpec
            {
                wallHeight = ctx.zone != null ? Mathf.Max(1, ctx.zone.halfWallHeight) : 1,
                wallIsHalf = true
            };
        }

        return BackroomsColumnSpec.Open;
    }
}
