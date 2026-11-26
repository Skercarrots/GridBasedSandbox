using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  ServiceTunnelLayout — Industrial Sub-Level Maintenance & Utility Tunnels.
//
//  Shares the 24x24 / 2x2 macro-block spanning-tree connectivity backbone with
//  CorridorMazeLayout so all sectors connect 100%, while replacing organic
//  drywall rooms with crisp utility corridors, ceiling structural rib soffits,
//  and rectangular equipment bays with corner machinery blocks.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "Layout_ServiceTunnels", menuName = "VoxelWorld/Backrooms/Layouts/Service Tunnels (Industrial)")]
public class ServiceTunnelLayout : BackroomsLayoutStrategy
{
    [Header("Tunnel Grid")]
    [Range(16, 48)]
    public int corridorGridSize = 24;

    [Range(2, 4)]
    public int corridorWidth = 3;

    [Range(0.4f, 0.95f)]
    public float branchChance = 0.72f;

    [Range(0f, 1f)]
    public float equipmentBayChance = 0.45f;

    public override BackroomsColumnSpec Evaluate(in BackroomsLayoutContext ctx)
    {
        int wx = ctx.wx;
        int wz = ctx.wz;
        int seed = ctx.seed;
        int C = Mathf.Max(16, corridorGridSize);
        int W = Mathf.Clamp(corridorWidth, 2, 4);
        int minOff = -((W - 1) / 2);
        int maxOff = W / 2;

        int kcx = FloorDiv(wx, C);
        int kcz = FloorDiv(wz, C);

        bool inCorridor = false;
        bool inBay = false;
        bool isMachinery = false;

        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            int cx = kcx + dx;
            int cz = kcz + dz;
            if (EvaluateTunnelCell(seed, cx, cz, C, minOff, maxOff, wx, wz))
                inCorridor = true;

            EvaluateEquipmentBay(seed, cx, cz, C, wx, wz, out bool bay, out bool mach);
            if (bay) inBay = true;
            if (mach) isMachinery = true;
        }

        if (inBay)
        {
            if (isMachinery && !inCorridor)
            {
                return new BackroomsColumnSpec
                {
                    wallHeight = 2,
                    wallIsHalf = true
                };
            }
            return BackroomsColumnSpec.Open;
        }

        if (inCorridor)
        {
            var spec = BackroomsColumnSpec.Corridor;
            // Structural ceiling rib soffits every 6 blocks down utility tunnels
            if (Mod(wx, 6) == 0 && Mod(wz, 2) != 0)
                spec.ceilingDrop = 1;
            return spec;
        }

        return BackroomsColumnSpec.FullWall;
    }

    private bool EvaluateTunnelCell(int seed, int kcx, int kcz, int C, int minOff, int maxOff, int wx, int wz)
    {
        GetNodePos(seed, kcx, kcz, C, out int nxA, out int nzA);

        int bx = FloorDiv(kcx, 2);
        int bz = FloorDiv(kcz, 2);
        int lx = Mod(kcx, 2);
        int lz = Mod(kcz, 2);

        int skippedInternal = PosHash(seed, bx, bz, 1501) & 3;
        int forcedEastZ = PosHash(seed, bx, bz, 1502) & 1;
        int forcedNorthX = PosHash(seed, bx, bz, 1503) & 1;

        int eastHash = PosHash(seed, kcx, kcz, 1001);
        bool eastMandatory = (kcx == 0 && kcz == 0)
            || (lx == 0 && lz == 0 && skippedInternal != 0)
            || (lx == 0 && lz == 1 && skippedInternal != 1)
            || (lx == 1 && lz == forcedEastZ);
        if (eastMandatory || ((eastHash & 0xFF) < (branchChance * 255f)))
        {
            GetNodePos(seed, kcx + 1, kcz, C, out int nxB, out int nzB);
            int turnX = nxA + (nxB - nxA) / 2;
            if (IsInSeg(wx, wz, nxA, nzA, turnX, nzA, minOff, maxOff)) return true;
            if (IsInSeg(wx, wz, turnX, nzA, turnX, nzB, minOff, maxOff)) return true;
            if (IsInSeg(wx, wz, turnX, nzB, nxB, nzB, minOff, maxOff)) return true;
        }

        int northHash = PosHash(seed, kcx, kcz, 2001);
        bool northMandatory = (kcx == 0 && kcz == 0) || (kcx == 0 && kcz == -1)
            || (lz == 0 && lx == 0 && skippedInternal != 2)
            || (lz == 0 && lx == 1 && skippedInternal != 3)
            || (lz == 1 && lx == forcedNorthX);
        if (northMandatory || ((northHash & 0xFF) < (branchChance * 255f)))
        {
            GetNodePos(seed, kcx, kcz + 1, C, out int nxC, out int nzC);
            int turnZ = nzA + (nzC - nzA) / 2;
            if (IsInSeg(wx, wz, nxA, nzA, nxA, turnZ, minOff, maxOff)) return true;
            if (IsInSeg(wx, wz, nxA, turnZ, nxC, turnZ, minOff, maxOff)) return true;
            if (IsInSeg(wx, wz, nxC, turnZ, nxC, nzC, minOff, maxOff)) return true;
        }

        return false;
    }

    private void EvaluateEquipmentBay(int seed, int kcx, int kcz, int C, int wx, int wz, out bool inBay, out bool isMachinery)
    {
        inBay = false;
        isMachinery = false;
        if (kcx == 0 && kcz == 0) return;

        int h = PosHash(seed, kcx, kcz, 7401);
        if ((h & 0xFF) / 255f >= equipmentBayChance) return;

        GetNodePos(seed, kcx, kcz, C, out int nx, out int nz);
        int halfBay = 5; // 11x11 interior bay centered on node
        if (wx < nx - halfBay || wx > nx + halfBay || wz < nz - halfBay || wz > nz + halfBay)
            return;

        inBay = true;

        // Place 2x2 equipment blocks in the 4 interior corners (offset ±3..4) so the central 3-wide cross aisles stay 100% open
        int dx = Mathf.Abs(wx - nx);
        int dz = Mathf.Abs(wz - nz);
        if (dx >= 3 && dx <= 4 && dz >= 3 && dz <= 4)
        {
            isMachinery = true;
        }
    }

    private static bool IsInSeg(int wx, int wz, int x1, int z1, int x2, int z2, int minOff, int maxOff)
    {
        if (z1 == z2)
            return wz >= z1 + minOff && wz <= z1 + maxOff && wx >= Mathf.Min(x1, x2) + minOff && wx <= Mathf.Max(x1, x2) + maxOff;
        if (x1 == x2)
            return wx >= x1 + minOff && wx <= x1 + maxOff && wz >= Mathf.Min(z1, z2) + minOff && wz <= Mathf.Max(z1, z2) + maxOff;
        return false;
    }

    private static void GetNodePos(int seed, int cx, int cz, int C, out int nx, out int nz)
    {
        if (cx == 0 && cz == 0) { nx = 3; nz = 3; return; }
        int h = PosHash(seed, cx, cz, 777);
        int jMax = 2; // Tighter alignment for industrial utility corridors
        int jx = ((h & 0xFF) % (2 * jMax + 1)) - jMax;
        int jz = (((h >> 8) & 0xFF) % (2 * jMax + 1)) - jMax;
        nx = cx * C + (C / 2) + jx;
        nz = cz * C + (C / 2) + jz;
    }
}
