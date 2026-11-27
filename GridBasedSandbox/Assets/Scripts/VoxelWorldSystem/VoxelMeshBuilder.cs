using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  VoxelMeshBuilder  — Pure static class that converts a VoxelChunkData into
//  Unity mesh data using greedy face-culling.
//
//  HOW FACE CULLING WORKS
//  For every solid block, we check each of its 6 neighbours:
//    • If the neighbour is Air (or transparent), we emit that face.
//    • If the neighbour is solid and opaque, we skip the face.
//  This is exactly what Minecraft does — the result is that interior block
//  faces are never drawn, which massively reduces vertex and triangle counts.
//
//  CHANGED FROM THE ORIGINAL
//  The block loop now walks section-by-section (see VoxelChunkData) and skips
//  any section flagged as fully air. On a tall world this is most of the sky
//  above the terrain and most of unlit deep stone with no nearby caves — this
//  is a straight iteration-count win with no change to the resulting mesh.
//
//  CROSS-CHUNK NEIGHBOUR LOOKUP
//  The builder accepts a IChunkNeighbourSampler so it can ask "what block is
//  at local x=-1?" and get the answer from the adjacent loaded chunk.
//  If the neighbour chunk isn't loaded yet, the sampler returns 0 (Air),
//  which means border faces are emitted — conservative but always correct.
//
//  ATLAS UV MAPPING
//  Each face maps to a tile in the atlas texture using the block's GetTileForFace().
//  UV coordinates are computed from tile (col, row) + pixel-perfect inset to
//  avoid bleeding between tiles.
//
//  OUTPUT
//  Returns a MeshData struct (plain arrays) — no Unity API calls needed.
//  Call ApplyToMesh() on the main thread to push it onto a Mesh object.
// ─────────────────────────────────────────────────────────────────────────────

public static class VoxelMeshBuilder
{
    // ── Face directions (matches VoxelBlockType face index 0..5) ─────────────
    // 0=Top  1=Bottom  2=Front(+Z)  3=Back(−Z)  4=Left(−X)  5=Right(+X)
    private static readonly Vector3Int[] FaceNormals =
    {
        Vector3Int.up,    Vector3Int.down,
        Vector3Int.forward, new Vector3Int(0, 0, -1),
        new Vector3Int(-1, 0, 0), Vector3Int.right
    };

    // Four vertices per face in local block space, counter-clockwise when
    // viewed from outside (Unity's left-hand coordinate system).
    // Each row is one face; each pair is a vertex offset from block origin.
    private static readonly Vector3[,] FaceVertices =
    {
        // Top (+Y)
        { new(0,1,0), new(0,1,1), new(1,1,1), new(1,1,0) },
        // Bottom (−Y)
        { new(0,0,0), new(1,0,0), new(1,0,1), new(0,0,1) },
        // Front (+Z)
        { new(0,0,1), new(1,0,1), new(1,1,1), new(0,1,1) },
        // Back (−Z)
        { new(1,0,0), new(0,0,0), new(0,1,0), new(1,1,0) },
        // Left (−X)
        { new(0,0,0), new(0,0,1), new(0,1,1), new(0,1,0) },
        // Right (+X)
        { new(1,0,1), new(1,0,0), new(1,1,0), new(1,1,1) },
    };

    // UV corner assignment per face, matching each face's actual vertex winding
    // in FaceVertices (0,0)=bottom-left … (1,1)=top-right of the tile.
    private static readonly Vector2[,] FaceUVCorners =
    {
        // Top
        { new(0,0), new(0,1), new(1,1), new(1,0) },
        // Bottom
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Front (+Z)
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Back (−Z)
        { new(1,0), new(0,0), new(0,1), new(1,1) },
        // Left (−X)
        { new(0,0), new(1,0), new(1,1), new(0,1) },
        // Right (+X)
        { new(1,0), new(0,0), new(0,1), new(1,1) },
    };

    // Triangle indices for two triangles forming one quad (relative to quad base)
    private static readonly int[] QuadTriangles = { 0, 1, 2, 0, 2, 3 };

    // ── Inset to avoid atlas bleeding (in normalised UV units per tile) ───────
    private const float UV_INSET = 0.001f;

    // ── Directional face shading multipliers (Top, Bottom, Front, Back, Left, Right)
    private static readonly float[] FaceShades = { 1.00f, 0.84f, 0.88f, 0.86f, 0.78f, 0.80f };

    // ── Minecraft-style vertex AO multipliers (0=deep corner, 3=open face)
    private static readonly float[] AoCurve = { 0.50f, 0.67f, 0.84f, 1.00f };

    private static readonly Vector3Int[] CardinalDirs =
    {
        new(1, 0, 0), new(-1, 0, 0),
        new(0, 1, 0), new(0, -1, 0),
        new(0, 0, 1), new(0, 0, -1)
    };

    // ─────────────────────────────────────────────────────────────────────────
    //  Public entry point
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds mesh data for <paramref name="chunk"/>.
    /// Safe to call on a background thread — no Unity API calls are made.
    /// </summary>
    public static MeshData Build(
        VoxelChunkData         chunk,
        VoxelWorldSettings     settings,
        IChunkNeighbourSampler sampler)
    {
        var registry = settings.blockRegistry;
        float tileSize = settings.TileUVSize;
        int atlasSize = Mathf.Max(1, settings.atlasSize);

        var vertices       = new List<Vector3>();
        var solidTriangles = new List<int>();
        var waterTriangles = new List<int>();
        var uvs            = new List<Vector2>();
        var lightUVs       = new List<Vector4>();
        var colors         = new List<Color>();

        var colVertices  = new List<Vector3>();
        var colTriangles = new List<int>();

        bool hasBlockLight = ComputeBlockLightVolume(
            chunk, settings, sampler, registry,
            out byte[] lightR, out byte[] lightG, out byte[] lightB, out int lightPad);

        int lightVolX = chunk.Width + lightPad * 2;
        int lightVolZ = chunk.Width + lightPad * 2;
        int lightVolH = chunk.Height;

        int[] vAO = new int[4];

        for (int lx = 0; lx < chunk.Width; lx++)
        for (int lz = 0; lz < chunk.Width; lz++)
        {
            for (int section = 0; section < chunk.SectionCount; section++)
            {
                if (!chunk.SectionHasBlocks(section)) continue;

                int lyStart = section * VoxelChunkData.SECTION_HEIGHT;
                int lyEnd   = Mathf.Min(lyStart + VoxelChunkData.SECTION_HEIGHT, chunk.Height);

                for (int ly = lyStart; ly < lyEnd; ly++)
                {
                    byte id = chunk.GetBlock(lx, ly, lz);
                    if (id == 0) continue;   // air — skip

                    // Debug: ore-only mode — skip non-ore blocks for visualization
                    if (settings.debugOresOnly)
                    {
                        bool isOre = false;
                        if (settings.debugOreBlockIds != null && settings.debugOreBlockIds.Length > 0)
                        {
                            for (int oi = 0; oi < settings.debugOreBlockIds.Length; oi++)
                                if (id == settings.debugOreBlockIds[oi]) { isOre = true; break; }
                        }
                        else { isOre = id >= 11; }
                        if (!isOre) continue;
                    }

                    VoxelBlockType blockDef = registry.GetBlock(id);
                    if (blockDef == null) continue;

                    bool isWater = blockDef.isTransparent;
                    bool isEmissive = blockDef.isEmissive;

                    var blockOrigin = new Vector3(lx, ly, lz);
                    Color vertColor = blockDef.IsPlaceholder
                        ? blockDef.ResolvedPlaceholderColor
                        : Color.white;

                    // Water surface height (Minecraft-style, default 0.875 = 14/16 blocks tall)
                    float waterHeight = settings != null ? settings.waterHeight : 0.875f;
                    bool isWaterSurface = false;
                    if (isWater)
                    {
                        byte aboveId = SampleNeighbour(chunk, sampler, lx, ly + 1, lz, settings);
                        isWaterSurface = (aboveId != id);
                    }

                    for (int face = 0; face < 6; face++)
                    {
                        Vector3Int dir = FaceNormals[face];
                        int nx = lx + dir.x;
                        int ny = ly + dir.y;
                        int nz = lz + dir.z;

                        byte neighbourId = SampleNeighbour(chunk, sampler, nx, ny, nz, settings);

                        // Solid opaque neighbour culls the face
                        if (registry.IsSolid(neighbourId)) continue;

                        // Transparent / fluid block culls faces against the same block (e.g. water against water)
                        if (isWater && neighbourId == id) continue;

                        int baseVertex = vertices.Count;
                        float faceShade = FaceShades[face];

                        for (int v = 0; v < 4; v++)
                        {
                            Vector3 vertOffset = FaceVertices[face, v];
                            Vector3 posOffset = vertOffset;
                            // Lower the water surface if this is the topmost block of the water body
                            if (isWater && isWaterSurface && posOffset.y > 0.5f)
                            {
                                posOffset.y = waterHeight;
                            }

                            vertices.Add(blockOrigin + posOffset);
                            colors.Add(vertColor);

                            if (isEmissive)
                            {
                                vAO[v] = 3;
                                lightUVs.Add(new Vector4(1f, 1f, 1f, 2.0f));
                                continue;
                            }

                            // Tangent signs on the two axes perpendicular to FaceNormals[face]
                            int tx = dir.x == 0 ? (vertOffset.x > 0.5f ? 1 : -1) : 0;
                            int ty = dir.y == 0 ? (vertOffset.y > 0.5f ? 1 : -1) : 0;
                            int tz = dir.z == 0 ? (vertOffset.z > 0.5f ? 1 : -1) : 0;

                            Vector3Int s1Off, s2Off;
                            if (dir.x != 0)
                            {
                                s1Off = new Vector3Int(0, ty, 0);
                                s2Off = new Vector3Int(0, 0, tz);
                            }
                            else if (dir.y != 0)
                            {
                                s1Off = new Vector3Int(tx, 0, 0);
                                s2Off = new Vector3Int(0, 0, tz);
                            }
                            else
                            {
                                s1Off = new Vector3Int(tx, 0, 0);
                                s2Off = new Vector3Int(0, ty, 0);
                            }
                            Vector3Int cOff = s1Off + s2Off;

                            byte s1Id = SampleNeighbour(chunk, sampler, nx + s1Off.x, ny + s1Off.y, nz + s1Off.z, settings);
                            byte s2Id = SampleNeighbour(chunk, sampler, nx + s2Off.x, ny + s2Off.y, nz + s2Off.z, settings);
                            byte cId  = SampleNeighbour(chunk, sampler, nx + cOff.x,  ny + cOff.y,  nz + cOff.z,  settings);

                            bool s1Solid = registry.IsSolid(s1Id);
                            bool s2Solid = registry.IsSolid(s2Id);
                            bool cSolid  = registry.IsSolid(cId);

                            float shade = faceShade;
                            if (!isWater)
                            {
                                int ao = (s1Solid && s2Solid) ? 0 : (3 - ((s1Solid ? 1 : 0) + (s2Solid ? 1 : 0) + (cSolid ? 1 : 0)));
                                vAO[v] = ao;
                                shade *= AoCurve[ao];
                            }
                            else
                            {
                                vAO[v] = 3;
                            }

                            if (hasBlockLight)
                            {
                                SampleSmoothedLight(
                                    nx, ny, nz,
                                    s1Off, s2Off, cOff,
                                    s1Solid, s2Solid, cSolid,
                                    lightPad, lightVolX, lightVolH, lightVolZ,
                                    lightR, lightG, lightB,
                                    out float lr, out float lg, out float lb);
                                lightUVs.Add(new Vector4(lr, lg, lb, shade));
                            }
                            else
                            {
                                lightUVs.Add(new Vector4(0f, 0f, 0f, shade));
                            }
                        }

                        if (isWater)
                        {
                            foreach (int t in QuadTriangles)
                                waterTriangles.Add(baseVertex + t);
                        }
                        else if (!isEmissive && (vAO[0] + vAO[2] < vAO[1] + vAO[3]))
                        {
                            // Flip quad diagonal to eliminate AO interpolation artifacts across corners
                            solidTriangles.Add(baseVertex + 1);
                            solidTriangles.Add(baseVertex + 2);
                            solidTriangles.Add(baseVertex + 3);
                            solidTriangles.Add(baseVertex + 1);
                            solidTriangles.Add(baseVertex + 3);
                            solidTriangles.Add(baseVertex + 0);
                        }
                        else
                        {
                            foreach (int t in QuadTriangles)
                                solidTriangles.Add(baseVertex + t);
                        }

                        Vector2Int tile = blockDef.GetTileForFace(face, atlasSize);
                        float uMin = tile.x       * tileSize + UV_INSET;
                        float uMax = (tile.x + 1) * tileSize - UV_INSET;
                        float vMax = 1f - tile.y       * tileSize - UV_INSET;
                        float vMin = 1f - (tile.y + 1) * tileSize + UV_INSET;

                        for (int v = 0; v < 4; v++)
                        {
                            Vector2 corner = FaceUVCorners[face, v];
                            float u = Mathf.Lerp(uMin, uMax, corner.x);

                            // For side water faces, crop the top UV proportionally to avoid stretching
                            float cornerY = corner.y;
                            if (isWater && isWaterSurface && face >= 2 && cornerY > 0.5f)
                            {
                                cornerY = waterHeight;
                            }

                            float vCoord = Mathf.Lerp(vMin, vMax, cornerY);
                            uvs.Add(new Vector2(u, vCoord));
                        }

                        // Only physically solid blocks receive mesh collision geometry
                        if (blockDef.isSolid)
                        {
                            int baseColVertex = colVertices.Count;
                            for (int v = 0; v < 4; v++)
                                colVertices.Add(blockOrigin + FaceVertices[face, v]);

                            foreach (int t in QuadTriangles)
                                colTriangles.Add(baseColVertex + t);
                        }
                    }
                }
            }
        }

        bool hasNonSolid = colVertices.Count != vertices.Count;
        return new MeshData(vertices, solidTriangles, waterTriangles, uvs, colors,
                            hasNonSolid ? colVertices : null,
                            hasNonSolid ? colTriangles : null,
                            lightUVs);
    }

    // ── Block Light Propagation (6-neighbor BFS) ─────────────────────────────

    private static bool ComputeBlockLightVolume(
        VoxelChunkData chunk,
        VoxelWorldSettings settings,
        IChunkNeighbourSampler sampler,
        VoxelBlockRegistry registry,
        out byte[] lightR,
        out byte[] lightG,
        out byte[] lightB,
        out int pad)
    {
        lightR = null;
        lightG = null;
        lightB = null;
        pad = 0;

        if (registry == null || !registry.HasEmissiveBlocks)
            return false;

        int w = chunk.Width;
        int h = chunk.Height;

        // Tall worlds (Overworld): quick-exit if no section in this chunk contains any emissive blocks
        // and avoid heavy cross-chunk full-height scans when none exist.
        if (h > 32)
        {
            bool anyInChunk = false;
            for (int section = 0; section < chunk.SectionCount && !anyInChunk; section++)
            {
                if (!chunk.SectionHasBlocks(section)) continue;
                int y0 = section * VoxelChunkData.SECTION_HEIGHT;
                int y1 = Mathf.Min(y0 + VoxelChunkData.SECTION_HEIGHT, h);
                for (int lx = 0; lx < w && !anyInChunk; lx++)
                for (int lz = 0; lz < w && !anyInChunk; lz++)
                for (int ly = y0; ly < y1; ly++)
                {
                    byte bid = chunk.GetBlock(lx, ly, lz);
                    if (bid == 0) continue;
                    var def = registry.GetBlock(bid);
                    if (def != null && def.lightEmission > 0) { anyInChunk = true; break; }
                }
            }
            if (!anyInChunk) return false;
            pad = 8;
        }
        else
        {
            pad = 12;
        }

        int vx = w + pad * 2;
        int vz = w + pad * 2;
        int total = vx * h * vz;

        byte[] solid = new byte[total];
        lightR = new byte[total];
        lightG = new byte[total];
        lightB = new byte[total];
        bool[] inQueue = new bool[total];
        var queue = new Queue<int>(256);

        int strideZ = h;
        int strideX = h * vz;

        for (int ix = 0; ix < vx; ix++)
        {
            int lx = ix - pad;
            for (int iz = 0; iz < vz; iz++)
            {
                int lz = iz - pad;
                int colBase = ix * strideX + iz * strideZ;

                for (int ly = 0; ly < h; ly++)
                {
                    byte id = SampleNeighbour(chunk, sampler, lx, ly, lz, settings);
                    if (id == 0) continue;

                    var def = registry.GetBlock(id);
                    if (def == null) continue;

                    int idx = colBase + ly;
                    if (def.isSolid) solid[idx] = 1;

                    if (def.lightEmission > 0)
                    {
                        byte er = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.r), 0, 15);
                        byte eg = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.g), 0, 15);
                        byte eb = (byte)Mathf.Clamp(Mathf.RoundToInt(def.lightEmission * def.lightColor.b), 0, 15);
                        if ((er | eg | eb) != 0)
                        {
                            lightR[idx] = er;
                            lightG[idx] = eg;
                            lightB[idx] = eb;
                            queue.Enqueue(idx);
                            inQueue[idx] = true;
                        }
                    }
                }
            }
        }

        if (queue.Count == 0)
        {
            lightR = lightG = lightB = null;
            return false;
        }

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            inQueue[idx] = false;

            byte cr = lightR[idx];
            byte cg = lightG[idx];
            byte cb = lightB[idx];

            byte nr = cr > 1 ? (byte)(cr - 1) : (byte)0;
            byte ng = cg > 1 ? (byte)(cg - 1) : (byte)0;
            byte nb = cb > 1 ? (byte)(cb - 1) : (byte)0;
            if ((nr | ng | nb) == 0) continue;

            int ix = idx / strideX;
            int rem = idx - ix * strideX;
            int iz = rem / strideZ;
            int ly = rem - iz * strideZ;

            for (int d = 0; d < 6; d++)
            {
                Vector3Int dir = CardinalDirs[d];
                int nix = ix + dir.x;
                int nly = ly + dir.y;
                int niz = iz + dir.z;
                if ((uint)nix >= (uint)vx || (uint)nly >= (uint)h || (uint)niz >= (uint)vz) continue;

                int nidx = nix * strideX + niz * strideZ + nly;
                if (solid[nidx] != 0) continue;

                bool changed = false;
                if (nr > lightR[nidx]) { lightR[nidx] = nr; changed = true; }
                if (ng > lightG[nidx]) { lightG[nidx] = ng; changed = true; }
                if (nb > lightB[nidx]) { lightB[nidx] = nb; changed = true; }

                if (changed && !inQueue[nidx])
                {
                    queue.Enqueue(nidx);
                    inQueue[nidx] = true;
                }
            }
        }

        return true;
    }

    private static void SampleSmoothedLight(
        int nx, int ny, int nz,
        Vector3Int s1Off, Vector3Int s2Off, Vector3Int cOff,
        bool s1Solid, bool s2Solid, bool cSolid,
        int pad, int vx, int h, int vz,
        byte[] lightR, byte[] lightG, byte[] lightB,
        out float outR, out float outG, out float outB)
    {
        float sumR = 0f, sumG = 0f, sumB = 0f;
        int count = 0;

        AccumulateLightCell(nx, ny, nz, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!s1Solid)
            AccumulateLightCell(nx + s1Off.x, ny + s1Off.y, nz + s1Off.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!s2Solid)
            AccumulateLightCell(nx + s2Off.x, ny + s2Off.y, nz + s2Off.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);
        if (!cSolid && !(s1Solid && s2Solid))
            AccumulateLightCell(nx + cOff.x, ny + cOff.y, nz + cOff.z, pad, vx, h, vz, lightR, lightG, lightB, ref sumR, ref sumG, ref sumB, ref count);

        if (count == 0)
        {
            outR = outG = outB = 0f;
            return;
        }

        float inv = 1f / (15f * count);
        outR = sumR * inv;
        outG = sumG * inv;
        outB = sumB * inv;
    }

    private static void AccumulateLightCell(
        int lx, int ly, int lz,
        int pad, int vx, int h, int vz,
        byte[] lightR, byte[] lightG, byte[] lightB,
        ref float sumR, ref float sumG, ref float sumB, ref int count)
    {
        int ix = lx + pad;
        int iz = lz + pad;
        if ((uint)ix >= (uint)vx || (uint)ly >= (uint)h || (uint)iz >= (uint)vz) return;

        int idx = (ix * vz + iz) * h + ly;
        sumR += lightR[idx];
        sumG += lightG[idx];
        sumB += lightB[idx];
        count++;
    }

    // ── Neighbour sampling helper ─────────────────────────────────────────────

    private static byte SampleNeighbour(
        VoxelChunkData         chunk,
        IChunkNeighbourSampler sampler,
        int lx, int ly, int lz,
        VoxelWorldSettings     settings)
    {
        if (ly < 0 || ly >= chunk.Height) return 0;

        if (lx >= 0 && lx < chunk.Width && lz >= 0 && lz < chunk.Width)
            return chunk.GetBlock(lx, ly, lz);

        if (sampler == null) return 0;

        int wx = chunk.WorldOriginX + lx;
        int wy = settings.LocalYToWorld(ly);
        int wz = chunk.WorldOriginZ + lz;
        return sampler.GetBlockAt(wx, wy, wz);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  MeshData  — Plain data struct, no Unity API.
//  Build it on a thread; call ApplyToMesh() on the main thread.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct MeshData
{
    public readonly List<Vector3> Vertices;
    public readonly List<int>     SolidTriangles;
    public readonly List<int>     WaterTriangles;
    public readonly List<Vector2> UVs;
    public readonly List<Color>   Colors;
    public readonly List<Vector4> LightUVs;

    public readonly List<Vector3> ColliderVertices;
    public readonly List<int>     ColliderTriangles;

    public MeshData(List<Vector3> v, List<int> solidTri, List<int> waterTri, List<Vector2> u, List<Color> c = null,
                    List<Vector3> colV = null, List<int> colT = null, List<Vector4> lightUVs = null)
    {
        Vertices          = v;
        SolidTriangles    = solidTri;
        WaterTriangles    = waterTri;
        UVs               = u;
        Colors            = c;
        LightUVs          = lightUVs;
        ColliderVertices  = colV;
        ColliderTriangles = colT;
    }

    public bool IsEmpty => Vertices == null || Vertices.Count == 0;
    public bool HasWater => WaterTriangles != null && WaterTriangles.Count > 0;
    public bool HasSolid => SolidTriangles != null && SolidTriangles.Count > 0;
    public bool HasSeparateCollider => ColliderVertices != null;

    /// <summary>Pushes the data into a Unity Mesh with submeshes for solid and water.</summary>
    public void ApplyToMesh(Mesh mesh)
    {
        mesh.Clear();
        if (IsEmpty) return;

        mesh.SetVertices(Vertices);
        mesh.SetUVs(0, UVs);
        if (LightUVs != null && LightUVs.Count > 0)
            mesh.SetUVs(1, LightUVs);
        if (Colors != null && Colors.Count > 0)
            mesh.SetColors(Colors);

        if (HasWater && HasSolid)
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(SolidTriangles, 0);
            mesh.SetTriangles(WaterTriangles, 1);
        }
        else if (HasWater)
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(System.Array.Empty<int>(), 0);
            mesh.SetTriangles(WaterTriangles, 1);
        }
        else
        {
            mesh.subMeshCount = 1;
            mesh.SetTriangles(SolidTriangles, 0);
        }

        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
    }

    /// <summary>Pushes solid-only collider data into a Unity Mesh. Call on the main thread only.</summary>
    public void ApplyToColliderMesh(Mesh colMesh)
    {
        colMesh.Clear();
        if (ColliderVertices == null || ColliderVertices.Count == 0) return;

        colMesh.SetVertices(ColliderVertices);
        colMesh.SetTriangles(ColliderTriangles, 0);
        colMesh.RecalculateBounds();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  IChunkNeighbourSampler  — Abstraction that lets the mesh builder query
//  block data from neighbouring chunks without knowing about the chunk manager.
// ─────────────────────────────────────────────────────────────────────────────

public interface IChunkNeighbourSampler
{
    /// <summary>Returns the block id at world-space block coordinate (wx, wy, wz).</summary>
    byte GetBlockAt(int wx, int wy, int wz);
}