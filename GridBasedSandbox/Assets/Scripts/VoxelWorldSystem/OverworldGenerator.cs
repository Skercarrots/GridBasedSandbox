using System.Collections.Generic;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  OverworldGenerator — Multi-biome terrain with climate-driven shaping,
//  chaos (3D density) terrain, biome blending, surface rules, multi-layer
//  cave carving, and deterministic ore vein placement.
//  Create via: Assets > Create > VoxelWorld > Generators > Overworld
//
//  PIPELINE (per chunk)
//  1. Per-column:
//       a. Sample all 5 climate axes (ClimateConfig) at (wx, wz).
//       b. Select biome via 5-parameter BiomeRegistry.GetBiome().
//       c. Blend height with 4 neighbouring climate samples.
//       d. Compute surface height (continentalness + erosion + ridged noise).
//       e. Evaluate chaos mask → 3D density OR heightmap fill.
//       f. Fill column blocks (surface rules, subsurface, stone, water, bedrock).
//  2. Cave carving pass (cheese + spaghetti + noodle).
//  3. Ore placement pass (deterministic per-chunk veins).
//
//  THREADING
//  Generate() runs on a background thread via ChunkGenerationScheduler.
//  All Unity API calls (AnimationCurve, ScriptableObject fields) are
//  read-only after Prepare() — safe for concurrent reads.
// ─────────────────────────────────────────────────────────────────────────────

[CreateAssetMenu(fileName = "OverworldGenerator", menuName = "VoxelWorld/Generators/Overworld")]
public class OverworldGenerator : WorldGenerator
{
    [Header("Biomes")]
    [SerializeField] private BiomeRegistry biomeRegistry;

    // ── Climate System (Phase 2) ──────────────────────────────────────────────
    [Header("Climate (Phase 2)")]
    [Tooltip("All 5 climate noise axes plus global world scale.")]
    [SerializeField] private ClimateConfig climate = new ClimateConfig();

    [Header("Biome Blending")]
    [Tooltip("Radius (in blocks) at which additional climate samples are taken around " +
             "each column to smooth biome boundary height transitions. " +
             "0 = disabled (sharp cliff-walls at biome borders).")]
    [Range(0, 64)] [SerializeField] private int blendRadius = 16;

    // ── Chaos Terrain (Phase 2) ───────────────────────────────────────────────
    [Header("Chaos Terrain (Phase 2)")]
    [SerializeField] private ChaosConfig chaos = new ChaosConfig();

    [Tooltip("When true, chaos terrain is active. When false, all columns use " +
             "the heightmap path (faster, smoother, no overhangs).")]
    [SerializeField] private bool enableChaos = true;

    // ── Ridged Mountain Noise ─────────────────────────────────────────────────
    [Header("Ridged Mountains")]
    [Tooltip("Scale for the ridged noise that creates sharp mountain ridge lines.")]
    [SerializeField] private float ridgeScale = 120f;

    [Tooltip("Octaves for the ridged noise.")]
    [Range(1, 5)] [SerializeField] private int ridgeOctaves = 3;

    [Tooltip("How much weirdness must exceed this threshold before ridges appear.")]
    [Range(0f, 1f)] [SerializeField] private float ridgeWeirdnessThreshold = 0.4f;

    // ── Caves (Phase 3) ───────────────────────────────────────────────────────
    [Header("Caves (Phase 3)")]
    [Tooltip("Cave configuration asset. If null, caves are disabled.")]
    [SerializeField] private CaveConfig caveConfig;

    // ── Ores (Phase 3) ────────────────────────────────────────────────────────
    [Header("Ores (Phase 3)")]
    [Tooltip("Ore definitions to generate in the world. Each ore gets its own " +
             "deterministic placement pass after cave carving.")]
    [SerializeField] private OreDefinition[] ores;

    // ── Structures & Features (Phase 4) ───────────────────────────────────────
    [Header("Global Features (Phase 4)")]
    [Tooltip("Features placed across the world regardless of biome (e.g. boulders, structures).")]
    [SerializeField] private List<WorldFeature> globalFeatures = new();

    private List<WorldFeature> _preparedFeatures;
    private OverworldBurstBlob _burstBlob;
    private readonly Dictionary<BiomeDefinition, (byte leafId, float density)> _biomeCanopyLeafCache = new();

    // Per-thread reusable scratch buffers (zero GC churn across worker threads!)
    private sealed class GenScratch
    {
        public int[]              SurfaceHeights;
        public int[]              BedrockTops;
        public BlendResult[]      Blends;
        public ClimatePoint[]     InteriorClimate;
        public BiomeDefinition[]  InteriorBiomes;
        public bool[]             IsChaos;
        public float[]            ChaosGrid;
        public float[]            CheeseGrid;
        public float[]            Spaghetti1Grid;
        public float[]            Spaghetti2Grid;
        public float[]            Noodle1Grid;
        public float[]            Noodle2Grid;
        public int[]              LodSurfY;
        public byte[]             LodSurfBlock;
        public byte[]             LodSubBlock;
        public byte[]             LodCanopyBlock;

        public void EnsureColumnCapacity(int totalColumns)
        {
            if (SurfaceHeights == null || SurfaceHeights.Length < totalColumns)
            {
                SurfaceHeights  = new int[totalColumns];
                BedrockTops     = new int[totalColumns];
                Blends          = new BlendResult[totalColumns];
                InteriorClimate = new ClimatePoint[totalColumns];
                InteriorBiomes  = new BiomeDefinition[totalColumns];
                IsChaos         = new bool[totalColumns];
            }
            else
            {
                System.Array.Clear(IsChaos, 0, totalColumns);
            }
        }

        public void EnsureCaveCapacity(int pts, bool noodles)
        {
            if (CheeseGrid == null || CheeseGrid.Length < pts)
            {
                CheeseGrid     = new float[pts];
                Spaghetti1Grid = new float[pts];
                Spaghetti2Grid = new float[pts];
            }
            if (noodles && (Noodle1Grid == null || Noodle1Grid.Length < pts))
            {
                Noodle1Grid = new float[pts];
                Noodle2Grid = new float[pts];
            }
        }

        public void EnsureChaosCapacity(int pts)
        {
            if (ChaosGrid == null || ChaosGrid.Length < pts)
                ChaosGrid = new float[pts];
        }

        public void EnsureLodCapacity(int pts)
        {
            if (LodSurfY == null || LodSurfY.Length < pts)
            {
                LodSurfY       = new int[pts];
                LodSurfBlock   = new byte[pts];
                LodSubBlock    = new byte[pts];
                LodCanopyBlock = new byte[pts];
            }
        }
    }

    [System.ThreadStatic]
    private static GenScratch _threadScratch;

    private static GenScratch GetScratch() => _threadScratch ??= new GenScratch();

    /// <summary>Baked Burst-ready snapshot of all Overworld ScriptableObjects (built in Prepare()).</summary>
    public OverworldBurstBlob BurstBlob => _burstBlob;

    private void OnDisable()
    {
        _burstBlob?.Dispose();
        _burstBlob = null;
    }

    private void OnDestroy()
    {
        _burstBlob?.Dispose();
        _burstBlob = null;
    }

    // ── Bedrock (Phase 1) ─────────────────────────────────────────────────────
    [Header("Bedrock")]
    [Tooltip("The block type used for the unbreakable bedrock layer at the bottom of the world.")]
    [SerializeField] private VoxelBlockType bedrockBlock;

    [Tooltip("Minimum number of bedrock layers at the bottom of the world.")]
    [Range(1, 5)] [SerializeField] private int bedrockLayerMin = 1;

    [Tooltip("Maximum number of bedrock layers (actual thickness varies per-column via noise).")]
    [Range(1, 8)] [SerializeField] private int bedrockLayerMax = 5;

    // ── Legacy fields (preserved for OverworldGenerator.asset deserialization) ─
#pragma warning disable 0414
    [HideInInspector] [SerializeField] private float caveScale = 24f;
    [HideInInspector] [SerializeField] private float caveThreshold = 0.62f;
    [HideInInspector] [SerializeField] private int caveMinDepthBelowSurface = 4;
    [HideInInspector] [SerializeField] private NoiseLayerConfig continentalness = new NoiseLayerConfig
        { scale = 300f, octaves = 4, persistence = 0.5f, lacunarity = 2f, seedOffsetMultiplier = 1f };
    [HideInInspector] [SerializeField] private NoiseLayerConfig erosion = new NoiseLayerConfig
        { scale = 180f, octaves = 3, persistence = 0.5f, lacunarity = 2f, seedOffsetMultiplier = 3.3f };
    [HideInInspector] [SerializeField] private NoiseLayerConfig temperature = new NoiseLayerConfig
        { scale = 500f, octaves = 2, persistence = 0.5f, lacunarity = 2f, seedOffsetMultiplier = 5.1f };
    [HideInInspector] [SerializeField] private NoiseLayerConfig humidity = new NoiseLayerConfig
        { scale = 500f, octaves = 2, persistence = 0.5f, lacunarity = 2f, seedOffsetMultiplier = 7.9f };
#pragma warning restore 0414

    // ── Prepare (main thread, bakes curves) ───────────────────────────────────

    public override void Prepare()
    {
        if (biomeRegistry != null)
            biomeRegistry.Initialize();

        // Bake ore height distribution curves into thread-safe LUTs
        if (ores != null)
        {
            foreach (var ore in ores)
                ore?.BakeHeightDistribution();
        }

        // Collect and cache all features from registered biomes + globalFeatures
        var featureSet = new HashSet<WorldFeature>();
        if (biomeRegistry != null && biomeRegistry.Biomes != null)
        {
            foreach (var b in biomeRegistry.Biomes)
            {
                if (b == null || b.features == null) continue;
                foreach (var fe in b.features)
                {
                    if (fe != null && fe.feature != null)
                        featureSet.Add(fe.feature);
                }
            }
        }
        if (globalFeatures != null)
        {
            foreach (var gf in globalFeatures)
            {
                if (gf != null) featureSet.Add(gf);
            }
        }
        var list = new List<WorldFeature>(featureSet);
        list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        _preparedFeatures = list;

        // Pre-bake deterministic rotated tree/structure variants (zero worker-thread GC!)
        for (int i = 0; i < _preparedFeatures.Count; i++)
            _preparedFeatures[i]?.BakeVariantCache();

        // Cache per-biome canopy leaf block & density hints for distant LOD1 visual continuity
        _biomeCanopyLeafCache.Clear();
        if (biomeRegistry != null && biomeRegistry.Biomes != null)
        {
            for (int i = 0; i < biomeRegistry.Biomes.Count; i++)
            {
                var b = biomeRegistry.Biomes[i];
                if (b == null || b.features == null) continue;
                byte leafId = 0;
                float density = 0f;
                for (int fi = 0; fi < b.features.Count; fi++)
                {
                    var fe = b.features[fi];
                    if (fe == null || fe.feature == null) continue;
                    density += fe.feature.density;
                    if (leafId == 0 && fe.feature.recipe is TreeRecipe tr && tr.leafBlock != null)
                        leafId = tr.leafBlock.blockId;
                }
                if (leafId != 0 && density > 0.25f)
                    _biomeCanopyLeafCache[b] = (leafId, density);
            }
        }

        // Bake unmanaged Burst snapshot (retained for optional Burst tooling)
        _burstBlob?.Dispose();
        _burstBlob = OverworldBurstBlob.Bake(
            climate,
            biomeRegistry,
            blendRadius,
            chaos,
            enableChaos,
            ridgeScale,
            ridgeOctaves,
            ridgeWeirdnessThreshold,
            caveConfig,
            ores,
            _preparedFeatures,
            bedrockBlock,
            bedrockLayerMin,
            bedrockLayerMax);
    }

    /// <summary>Creates a Burst-compiled LOD0 generation job writing directly into <paramref name="outBlocks"/>.</summary>
    public BurstOverworldGenerateJob CreateBurstGenerateJob(
        Vector2Int chunkCoord, VoxelWorldSettings settings, int seed, Unity.Collections.NativeArray<byte> outBlocks)
    {
        return new BurstOverworldGenerateJob
        {
            ChunkCoord              = new Unity.Mathematics.int2(chunkCoord.x, chunkCoord.y),
            ChunkWidth              = settings.chunkWidth,
            WorldHeight             = settings.TotalWorldHeight,
            MinY                    = settings.minHeight,
            MaxY                    = settings.maxHeight,
            SeaLevel                = settings.seaLevel,
            Seed                    = seed,
            WaterBlockId            = settings.waterBlock != null ? settings.waterBlock.blockId : (byte)0,
            StoneBlockId            = settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1,
            Climate                 = _burstBlob.Climate,
            Chaos                   = _burstBlob.Chaos,
            Caves                   = _burstBlob.Caves,
            BlendRadius             = _burstBlob.BlendRadius,
            RidgeScale              = _burstBlob.RidgeScale,
            RidgeOctaves            = _burstBlob.RidgeOctaves,
            RidgeWeirdnessThreshold = _burstBlob.RidgeWeirdnessThreshold,
            BedrockBlockId          = _burstBlob.BedrockBlockId,
            BedrockLayerMin         = _burstBlob.BedrockLayerMin,
            BedrockLayerMax         = _burstBlob.BedrockLayerMax,
            FallbackBiomeIndex      = _burstBlob.FallbackBiomeIndex,
            Biomes                  = _burstBlob.Biomes,
            BiomeHeightLUTs         = _burstBlob.BiomeHeightLUTs,
            Ores                    = _burstBlob.Ores,
            OreHeightLUTs           = _burstBlob.OreHeightLUTs,
            Features                = _burstBlob.Features,
            Variants                = _burstBlob.Variants,
            StructureBlocks         = _burstBlob.StructureBlocks,
            OutBlocks               = outBlocks
        };
    }

    /// <summary>Creates a Burst-compiled LOD1 (scale=2) or LOD2 (scale=4) column job.</summary>
    public BurstOverworldLodColumnJob CreateBurstLodJob(
        Vector2Int lodOriginBlockXZ, int lodScale, int lodHeightVoxels,
        VoxelWorldSettings settings, int seed,
        Unity.Collections.NativeArray<byte> outPaddedLodBlocks,
        Unity.Collections.NativeReference<Unity.Mathematics.int2> outActiveSecRange)
    {
        return new BurstOverworldLodColumnJob
        {
            LodOriginBlockXZ        = new Unity.Mathematics.int2(lodOriginBlockXZ.x, lodOriginBlockXZ.y),
            LodScale                = lodScale,
            MinY                    = settings.minHeight,
            MaxY                    = settings.maxHeight,
            SeaLevel                = settings.seaLevel,
            Seed                    = seed,
            WaterBlockId            = settings.waterBlock != null ? settings.waterBlock.blockId : (byte)0,
            StoneBlockId            = settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1,
            Climate                 = _burstBlob.Climate,
            RidgeScale              = _burstBlob.RidgeScale,
            RidgeOctaves            = _burstBlob.RidgeOctaves,
            RidgeWeirdnessThreshold = _burstBlob.RidgeWeirdnessThreshold,
            FallbackBiomeIndex      = _burstBlob.FallbackBiomeIndex,
            Biomes                  = _burstBlob.Biomes,
            BiomeHeightLUTs         = _burstBlob.BiomeHeightLUTs,
            LodHeightVoxels         = lodHeightVoxels,
            OutPaddedLodBlocks      = outPaddedLodBlocks,
            OutActiveSectionRange   = outActiveSecRange
        };
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Generate (background thread)
    // ═══════════════════════════════════════════════════════════════════════════

    public override void Generate(VoxelChunkData data, VoxelWorldSettings settings, int seed)
    {
        // Uses 100% exact Mathf.PerlinNoise so terrain, biomes, F3 Debug HUD, and Minimap
        // match bit-for-bit, accelerated via zero-GC thread-local scratch buffers, interior
        // climate reuse (~40-50% fewer climate samples with zero approximation), exact
        // ridge-slope skipping, direct flat-array column fills, and pre-baked tree variants.
        int worldOriginX = data.WorldOriginX;
        int worldOriginZ = data.WorldOriginZ;
        int minY         = settings.minHeight;
        int maxY         = settings.maxHeight;
        int h            = data.Height;

        byte bedrockId = bedrockBlock != null ? bedrockBlock.blockId : (byte)0;
        byte waterId   = settings.waterBlock != null ? settings.waterBlock.blockId : (byte)0;
        byte stoneId   = settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1;

        int cw = data.Width;
        int totalColumns = cw * cw;

        GenScratch scratch = GetScratch();
        scratch.EnsureColumnCapacity(totalColumns);

        int[]             surfaceHeights  = scratch.SurfaceHeights;
        int[]             bedrockTops     = scratch.BedrockTops;
        BlendResult[]     blends          = scratch.Blends;
        ClimatePoint[]    interiorClimate = scratch.InteriorClimate;
        BiomeDefinition[] interiorBiomes  = scratch.InteriorBiomes;
        bool[]            isChaosColumn   = scratch.IsChaos;

        // ── Pass 1a-i: Sample exact climate & biome for all 16×16 interior columns once ──
        for (int lx = 0; lx < cw; lx++)
        {
            int wx = worldOriginX + lx;
            int rowBase = lx * cw;
            for (int lz = 0; lz < cw; lz++)
            {
                int colIdx = rowBase + lz;
                ClimatePoint cp = climate.Sample(wx, worldOriginZ + lz, seed);
                interiorClimate[colIdx] = cp;
                interiorBiomes[colIdx]  = biomeRegistry.GetBiome(in cp);
            }
        }

        bool hasAnyChaos = false;
        int minChaosWy = int.MaxValue;
        int maxChaosWy = int.MinValue;
        int br = blendRadius;

        // ── Pass 1a-ii: Exact 1-block biome blending (reusing cached interior neighbors!) ──
        for (int lx = 0; lx < cw; lx++)
        {
            int wx = worldOriginX + lx;
            int rowBase = lx * cw;
            for (int lz = 0; lz < cw; lz++)
            {
                int colIdx = rowBase + lz;
                int wz = worldOriginZ + lz;
                ClimatePoint cp = interiorClimate[colIdx];
                BiomeDefinition centerBiome = interiorBiomes[colIdx];

                BlendResult blend = ComputeBlendedHeightCached(
                    lx, lz, cw, wx, wz, in cp, centerBiome, interiorBiomes, br, seed, settings);
                blends[colIdx] = blend;

                int surfaceY = blend.SurfaceY;
                surfaceHeights[colIdx] = surfaceY;

                int bedrockTop = minY;
                if (bedrockId != 0)
                {
                    float bedrockNoise = VoxelNoise.Sample3D(wx * 4.17f, 0f, wz * 4.17f, 8f);
                    int thickness = bedrockLayerMin
                        + Mathf.FloorToInt(bedrockNoise * (bedrockLayerMax - bedrockLayerMin + 1));
                    thickness  = Mathf.Clamp(thickness, bedrockLayerMin, bedrockLayerMax);
                    bedrockTop = minY + thickness - 1;
                }
                bedrockTops[colIdx] = bedrockTop;

                bool biomeAllowsChaos = IsChaosEligibleBiome(blend.Biome, cp.Weirdness);
                if (enableChaos && chaos != null && chaos.maskThreshold < 1f && biomeAllowsChaos)
                {
                    float maskOx = 10000f + (seed * 127.1f + chaos.maskSeedOffset) % 9999f;
                    float maskOz = 10000f + (seed * 311.7f + chaos.maskSeedOffset) % 9999f;
                    float mask   = Mathf.PerlinNoise((wx + maskOx) / chaos.maskScale,
                                                      (wz + maskOz) / chaos.maskScale);
                    if (mask > chaos.maskThreshold)
                    {
                        isChaosColumn[colIdx] = true;
                        hasAnyChaos = true;

                        int deepCutoff = surfaceY - 40;
                        int ceilingY = surfaceY + 30;
                        if (deepCutoff < minChaosWy) minChaosWy = deepCutoff;
                        if (ceilingY > maxChaosWy) maxChaosWy = ceilingY;
                    }
                }
            }
        }

        // ── Pass 1b: Chaos 3D coarse grid (if active) ─────────────────────────
        float[] chaosNoiseGrid = null;
        int chaosStep = chaos != null ? chaos.coarseGridStep : 4;
        int minChaosLy = 0;
        int maxChaosLy = 0;
        int cnx = 0, cny = 0, cnz = 0;

        if (hasAnyChaos && chaosStep > 1)
        {
            minChaosLy = Mathf.Clamp(settings.WorldYToLocal(minChaosWy), 0, h - 1);
            maxChaosLy = Mathf.Clamp(settings.WorldYToLocal(maxChaosWy), 0, h - 1);

            cnx = (cw - 1) / chaosStep + 2;
            cnz = (cw - 1) / chaosStep + 2;
            cny = (maxChaosLy - minChaosLy) / chaosStep + 2;

            scratch.EnsureChaosCapacity(cnx * cny * cnz);
            chaosNoiseGrid = scratch.ChaosGrid;

            for (int gx = 0; gx < cnx; gx++)
            {
                int wx = worldOriginX + gx * chaosStep;
                for (int gy = 0; gy < cny; gy++)
                {
                    int wy = settings.LocalYToWorld(minChaosLy + gy * chaosStep);
                    for (int gz = 0; gz < cnz; gz++)
                    {
                        int wz = worldOriginZ + gz * chaosStep;
                        int idx = (gx * cny + gy) * cnz + gz;
                        chaosNoiseGrid[idx] = VoxelNoise.Sample3DFbm(
                            wx, wy, wz, chaos.densityScale,
                            chaos.densityOctaves, chaos.densityPersistence,
                            2f, seed + 777777);
                    }
                }
            }
        }

        float invChaosStep = chaosStep > 0 ? 1f / chaosStep : 1f;
        byte[] rawBlocks = data.RawBlocks;
        int seaLevel = settings.seaLevel;

        // ── Pass 1c: Fast direct flat-array column voxel fill ─────────────────
        for (int lx = 0; lx < cw; lx++)
        {
            int cgx = chaosStep > 0 ? lx / chaosStep : 0;
            float cfx = chaosStep > 0 ? (lx % chaosStep) * invChaosStep : 0f;
            int wx = worldOriginX + lx;

            for (int lz = 0; lz < cw; lz++)
            {
                int colIdx = lx * cw + lz;
                int cgz = chaosStep > 0 ? lz / chaosStep : 0;
                float cfz = chaosStep > 0 ? (lz % chaosStep) * invChaosStep : 0f;
                int wz = worldOriginZ + lz;

                BlendResult blend = blends[colIdx];
                int surfaceY = blend.SurfaceY;
                BiomeDefinition biome = blend.Biome;
                int bedrockTop = bedrockTops[colIdx];

                if (!isChaosColumn[colIdx])
                {
                    int topFillWy = waterId != 0 && seaLevel > surfaceY ? seaLevel : surfaceY;
                    int maxFillLy = topFillWy - minY;
                    if (maxFillLy >= h) maxFillLy = h - 1;
                    if (maxFillLy < 0) continue;

                    bool isBeach = IsBeachColumn(wx, wz, surfaceY, biome, settings)
                                   && (biome.steepSlopeBlock == null || blend.SlopeGradient <= biome.slopeSteepnessThreshold);
                    byte surfaceBlk = ResolveSurfaceBlock(wx, surfaceY, wz, surfaceY, biome, settings, blend.SlopeGradient);
                    byte subBlk = (isBeach && biome.beachBlock != null)
                        ? biome.beachBlock.blockId
                        : (biome.subsurfaceBlock != null ? biome.subsurfaceBlock.blockId : (byte)1);
                    int subMinWy = surfaceY - biome.subsurfaceDepth;

                    int colBase = (lx * cw + lz) * h;
                    for (int ly = 0; ly <= maxFillLy; ly++)
                    {
                        int wy = minY + ly;
                        byte block;
                        if (wy > surfaceY)
                            block = wy <= seaLevel ? waterId : (byte)0;
                        else if (bedrockId != 0 && wy <= bedrockTop)
                            block = bedrockId;
                        else if (wy == surfaceY)
                            block = surfaceBlk;
                        else if (wy >= subMinWy)
                            block = subBlk;
                        else
                            block = stoneId;

                        rawBlocks[colBase + ly] = block;
                    }
                }
                else
                {
                    surfaceHeights[colIdx] = FillChaosColumn(
                        data, lx, lz, wx, wz, surfaceY, bedrockTop, bedrockId, biome, settings,
                        chaosNoiseGrid, cnx, cny, cnz, cgx, cgz, cfx, cfz,
                        minChaosLy, maxChaosLy, chaosStep, invChaosStep, seed);
                }
            }
        }

        // ── Pass 2: Cave carving ──────────────────────────────────────────────
        if (caveConfig != null)
        {
            CarveCaves(data, settings, seed, bedrockId, surfaceHeights);
        }

        // ── Pass 3: Ore placement ─────────────────────────────────────────────
        if (ores != null && ores.Length > 0)
        {
            PlaceOres(data, settings, seed, bedrockId, surfaceHeights);
        }

        // ── Pass 4: Exact structure placement (with chunk-local surface cache) ─
        if (_preparedFeatures != null && _preparedFeatures.Count > 0)
        {
            var sampler = new SurfaceSampler(this, settings, seed, worldOriginX, worldOriginZ, cw, blends, surfaceHeights, isChaosColumn);
            StructurePlacer.PlaceFeatures(data, settings, seed, _preparedFeatures, sampler, bedrockId);
        }

        data.RecomputeSectionOccupancy();
        data.IsDirty = true;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Exact-Terrain, Exact-Y Distant LOD Column Generator (LOD1=2×1×2, LOD2=4×1×4)
    //  Runs off-thread using the EXACT same Mathf.PerlinNoise + biome blending
    //  as LOD0 so mountains, coasts, snowlines, and sea level (Y=0.875) match
    //  LOD0 seamlessly with ZERO vertical step errors and full cliff skirts!
    // ═══════════════════════════════════════════════════════════════════════════

    public void GenerateExactLodColumn(
        Vector2Int lodOriginBlockXZ,
        int lodScaleXZ,
        VoxelWorldSettings settings,
        int seed,
        byte[] outPaddedBlocks,
        out int outMinSection,
        out int outMaxSection)
    {
        const int PADDED = 18;
        int h = settings.TotalWorldHeight;
        int minY = settings.minHeight;
        int seaLevel = settings.seaLevel;
        int seaLy = Mathf.Clamp(seaLevel - minY, 0, h - 1);
        byte waterId = settings.waterBlock != null ? settings.waterBlock.blockId : (byte)0;
        byte stoneId = settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1;

        System.Array.Clear(outPaddedBlocks, 0, PADDED * PADDED * h);

        GenScratch scratch = GetScratch();
        scratch.EnsureLodCapacity(PADDED * PADDED);
        int[]  surfLyArr  = scratch.LodSurfY;
        byte[] surfBlkArr = scratch.LodSurfBlock;
        byte[] subBlkArr  = scratch.LodSubBlock;
        byte[] canopyArr  = scratch.LodCanopyBlock;

        int globalMinSurfLy = h - 1;
        int globalMaxTopLy  = 0;
        int halfStep = lodScaleXZ >> 1;

        for (int px = 0; px < PADDED; px++)
        {
            int wx = lodOriginBlockXZ.x + (px - 1) * lodScaleXZ + halfStep;
            for (int pz = 0; pz < PADDED; pz++)
            {
                int wz = lodOriginBlockXZ.y + (pz - 1) * lodScaleXZ + halfStep;
                int ci = px * PADDED + pz;

                ClimatePoint cp = climate.Sample(wx, wz, seed);
                BlendResult blend = ComputeBlendedHeight(wx, wz, in cp, seed, settings);
                int surfaceY = blend.SurfaceY;
                BiomeDefinition biome = blend.Biome;

                int surfLy = Mathf.Clamp(surfaceY - minY, 0, h - 1);
                byte surfId = ResolveSurfaceBlock(wx, surfaceY, wz, surfaceY, biome, settings, blend.SlopeGradient);
                if (surfId == 0) surfId = stoneId;

                bool isBeach = IsBeachColumn(wx, wz, surfaceY, biome, settings)
                               && (biome.steepSlopeBlock == null || blend.SlopeGradient <= biome.slopeSteepnessThreshold);
                byte subId = (isBeach && biome.beachBlock != null)
                    ? biome.beachBlock.blockId
                    : (biome.subsurfaceBlock != null ? biome.subsurfaceBlock.blockId : stoneId);

                surfLyArr[ci]  = surfLy;
                surfBlkArr[ci] = surfId;
                subBlkArr[ci]  = subId;
                canopyArr[ci]  = 0;

                // Subtle distant forest foliage hint on LOD1 (scale 2) so forests stay lush on horizon
                if (lodScaleXZ == 2 && surfaceY > seaLevel + 1 && biome != null &&
                    _biomeCanopyLeafCache.TryGetValue(biome, out var canopyInfo))
                {
                    uint hash = BurstVoxelNoise.Hash(seed, wx >> 2, wz >> 2, 42424);
                    float roll = (hash & 0xFFFFu) * (1f / 65535f);
                    if (roll < Mathf.Min(0.32f, canopyInfo.density * 0.11f))
                        canopyArr[ci] = canopyInfo.leafId;
                }

                if (surfLy < globalMinSurfLy) globalMinSurfLy = surfLy;
                int topLy = (waterId != 0 && seaLy > surfLy) ? seaLy : surfLy;
                if (canopyArr[ci] != 0 && topLy + 2 < h) topLy += 2;
                if (topLy > globalMaxTopLy) globalMaxTopLy = topLy;
            }
        }

        // Fill solid interior down to (globalMinSurfLy - 4) so cliffs & LOD0↔LOD1 seams
        // have full solid vertical skirts and NEVER reveal dark void holes!
        int fillFloorLy = Mathf.Max(0, globalMinSurfLy - 4);
        int fillTopMax  = fillFloorLy;

        for (int px = 0; px < PADDED; px++)
        {
            bool isBorderX = (px == 0 || px == PADDED - 1);
            for (int pz = 0; pz < PADDED; pz++)
            {
                bool isBorder = isBorderX || (pz == 0 || pz == PADDED - 1);
                int ci = px * PADDED + pz;
                int surfLy = surfLyArr[ci];
                byte surfId = surfBlkArr[ci];
                byte subId  = subBlkArr[ci];
                byte leafId = canopyArr[ci];
                int colBase = ci * h;

                // Automatic 3-block solid terrain skirt on outer border cells so steep slopes
                // at LOD0↔LOD1 / LOD1↔LOD2 seams never expose sub-voxel hairline gaps
                // (never applied to underwater columns so water stays 100% seamless!).
                int fillSurfLy = (isBorder && surfLy > seaLy) ? Mathf.Max(fillFloorLy, surfLy - 3) : surfLy;

                int subStart = Mathf.Max(fillFloorLy, fillSurfLy - 3);
                for (int ly = fillFloorLy; ly < subStart; ly++)
                    outPaddedBlocks[colBase + ly] = stoneId;
                for (int ly = subStart; ly < fillSurfLy; ly++)
                    outPaddedBlocks[colBase + ly] = subId;
                outPaddedBlocks[colBase + fillSurfLy] = surfId;

                // Water up to EXACT sea level (same Y=0.875 as LOD0!)
                if (waterId != 0 && surfLy < seaLy)
                {
                    for (int ly = surfLy + 1; ly <= seaLy; ly++)
                        outPaddedBlocks[colBase + ly] = waterId;
                    if (seaLy > fillTopMax) fillTopMax = seaLy;
                }
                else if (!isBorder && leafId != 0 && surfLy + 2 < h)
                {
                    outPaddedBlocks[colBase + surfLy + 1] = leafId;
                    outPaddedBlocks[colBase + surfLy + 2] = leafId;
                    if (surfLy + 2 > fillTopMax) fillTopMax = surfLy + 2;
                }
                else if (surfLy > fillTopMax)
                {
                    fillTopMax = surfLy;
                }
            }
        }

        outMinSection = fillFloorLy >> 4;
        outMaxSection = fillTopMax >> 4;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Pass 2: Cave carving — cheese + spaghetti + noodle (Coarse-grid sampled)
    // ═══════════════════════════════════════════════════════════════════════════

    private void CarveCaves(VoxelChunkData data, VoxelWorldSettings settings,
                             int seed, byte bedrockId, int[] surfaceHeights)
    {
        int step = caveConfig.coarseGridStep;
        if (step <= 1)
        {
            CarveCavesDirect(data, settings, seed, bedrockId, surfaceHeights);
            return;
        }

        int originX  = data.WorldOriginX;
        int originZ  = data.WorldOriginZ;
        int minY     = settings.minHeight;
        int seaLevel = settings.seaLevel;
        int cw       = data.Width;

        int bedrockFadeAbove = minY + bedrockLayerMax + caveConfig.bedrockFadeHeight;

        // Find the maximum cave ceiling across the entire chunk
        int maxCaveCeiling = int.MinValue;
        for (int lx = 0; lx < cw; lx++)
        for (int lz = 0; lz < cw; lz++)
        {
            int sY = surfaceHeights[lx * cw + lz];
            int ceiling = sY - caveConfig.minDepthBelowSurface;
            if (sY <= seaLevel)
                ceiling = Mathf.Min(ceiling, sY - caveConfig.waterProtectionDepth);

            if (ceiling > maxCaveCeiling)
                maxCaveCeiling = ceiling;
        }

        // If the highest ceiling is at or below the bedrock fade line, no caves can exist in this chunk
        if (maxCaveCeiling <= bedrockFadeAbove)
            return;

        int minWy = bedrockFadeAbove + 1;
        int maxWy = maxCaveCeiling;

        int minLy = Mathf.Clamp(settings.WorldYToLocal(minWy), 0, data.Height - 1);
        int maxLy = Mathf.Clamp(settings.WorldYToLocal(maxWy), 0, data.Height - 1);

        if (minLy > maxLy)
            return;

        // Coarse grid dimensions
        int numCellsX = (cw - 1) / step + 1;
        int nx = numCellsX + 1;
        int numCellsZ = (cw - 1) / step + 1;
        int nz = numCellsZ + 1;
        int numCellsY = (maxLy - minLy) / step + 1;
        int ny = numCellsY + 1;

        int totalGridPoints = nx * ny * nz;

        GenScratch scratch = GetScratch();
        scratch.EnsureCaveCapacity(totalGridPoints, caveConfig.enableNoodles);
        float[] cheeseGrid     = scratch.CheeseGrid;
        float[] spaghetti1Grid = scratch.Spaghetti1Grid;
        float[] spaghetti2Grid = scratch.Spaghetti2Grid;
        float[] noodle1Grid    = caveConfig.enableNoodles ? scratch.Noodle1Grid : null;
        float[] noodle2Grid    = caveConfig.enableNoodles ? scratch.Noodle2Grid : null;

        // Sample coarse 3D noise grid
        for (int gx = 0; gx < nx; gx++)
        {
            int wx = originX + gx * step;
            for (int gy = 0; gy < ny; gy++)
            {
                int wy = settings.LocalYToWorld(minLy + gy * step);
                for (int gz = 0; gz < nz; gz++)
                {
                    int wz = originZ + gz * step;
                    int idx = (gx * ny + gy) * nz + gz;

                    cheeseGrid[idx] = VoxelNoise.Sample3DFbm(
                        wx, wy, wz, caveConfig.cheeseScale,
                        caveConfig.cheeseOctaves, caveConfig.cheesePersistence, 2f,
                        seed + caveConfig.cheeseSeedOffset);

                    spaghetti1Grid[idx] = VoxelNoise.Sample3DFbm(
                        wx, wy, wz, caveConfig.spaghettiScale,
                        caveConfig.spaghettiOctaves, caveConfig.spaghettiPersistence, 2f,
                        seed + caveConfig.spaghettiSeedOffset1);

                    spaghetti2Grid[idx] = VoxelNoise.Sample3DFbm(
                        wx, wy, wz, caveConfig.spaghettiScale,
                        caveConfig.spaghettiOctaves, caveConfig.spaghettiPersistence, 2f,
                        seed + caveConfig.spaghettiSeedOffset2);

                    if (caveConfig.enableNoodles)
                    {
                        noodle1Grid[idx] = VoxelNoise.Sample3DFbm(
                            wx, wy, wz, caveConfig.noodleScale,
                            2, 0.5f, 2f,
                            seed + caveConfig.noodleSeedOffset1);

                        noodle2Grid[idx] = VoxelNoise.Sample3DFbm(
                            wx, wy, wz, caveConfig.noodleScale,
                            2, 0.5f, 2f,
                            seed + caveConfig.noodleSeedOffset2);
                    }
                }
            }
        }

        float invStep = 1f / step;

        // Trilinear interpolation & carving
        for (int lx = 0; lx < cw; lx++)
        {
            int gx = lx / step;
            float fx = (lx % step) * invStep;

            for (int lz = 0; lz < cw; lz++)
            {
                int gz = lz / step;
                float fz = (lz % step) * invStep;

                int surfaceY = surfaceHeights[lx * cw + lz];
                bool isUnderWater = surfaceY <= seaLevel;

                int caveCeiling = surfaceY - caveConfig.minDepthBelowSurface;
                if (isUnderWater)
                    caveCeiling = Mathf.Min(caveCeiling, surfaceY - caveConfig.waterProtectionDepth);

                int colMaxLy = Mathf.Min(maxLy, settings.WorldYToLocal(caveCeiling));
                if (colMaxLy < minLy) continue;

                for (int ly = minLy; ly <= colMaxLy; ly++)
                {
                    int wy = settings.LocalYToWorld(ly);
                    if (wy <= bedrockFadeAbove) continue;

                    byte currentBlock = data.GetBlock(lx, ly, lz);
                    if (currentBlock == 0 || currentBlock == bedrockId) continue;

                    int deltaY = ly - minLy;
                    int gy = deltaY / step;
                    float fy = (deltaY % step) * invStep;

                    float depthBelow = surfaceY - wy;
                    float depthFactor = DepthCaveProbability(depthBelow, caveConfig.peakCaveDepth);

                    bool carve = false;

                    // 1. Cheese caverns
                    float cheese = TrilinearInterpolate(cheeseGrid, nx, ny, nz, gx, gy, gz, fx, fy, fz);
                    float adjustedThreshold = caveConfig.cheeseThreshold + (1f - depthFactor) * 0.15f;
                    if (cheese > adjustedThreshold)
                    {
                        carve = true;
                    }

                    // 2. Spaghetti tunnels
                    if (!carve)
                    {
                        float sp1 = TrilinearInterpolate(spaghetti1Grid, nx, ny, nz, gx, gy, gz, fx, fy, fz);
                        float sp2 = TrilinearInterpolate(spaghetti2Grid, nx, ny, nz, gx, gy, gz, fx, fy, fz);

                        float d1 = Mathf.Abs(sp1 - 0.5f);
                        float d2 = Mathf.Abs(sp2 - 0.5f);
                        float spThreshold = caveConfig.spaghettiThreshold * depthFactor;
                        if (d1 < spThreshold && d2 < spThreshold)
                        {
                            carve = true;
                        }
                    }

                    // 3. Noodle tunnels
                    if (!carve && caveConfig.enableNoodles)
                    {
                        float no1 = TrilinearInterpolate(noodle1Grid, nx, ny, nz, gx, gy, gz, fx, fy, fz);
                        float no2 = TrilinearInterpolate(noodle2Grid, nx, ny, nz, gx, gy, gz, fx, fy, fz);

                        float d1 = Mathf.Abs(no1 - 0.5f);
                        float d2 = Mathf.Abs(no2 - 0.5f);
                        float noThreshold = caveConfig.noodleThreshold * depthFactor;
                        if (d1 < noThreshold && d2 < noThreshold)
                        {
                            carve = true;
                        }
                    }

                    if (carve)
                    {
                        data.SetBlock(lx, ly, lz, 0); // carve to air
                    }
                }
            }
        }
    }

    /// <summary>Fallback direct per-voxel cave carving when coarseGridStep &lt;= 1.</summary>
    private void CarveCavesDirect(VoxelChunkData data, VoxelWorldSettings settings,
                                  int seed, byte bedrockId, int[] surfaceHeights)
    {
        int originX = data.WorldOriginX;
        int originZ = data.WorldOriginZ;
        int minY    = settings.minHeight;
        int seaLevel = settings.seaLevel;

        int bedrockFadeAbove = minY + bedrockLayerMax + caveConfig.bedrockFadeHeight;

        for (int lx = 0; lx < data.Width; lx++)
        for (int lz = 0; lz < data.Width; lz++)
        {
            int wx = originX + lx;
            int wz = originZ + lz;
            int surfaceY = surfaceHeights[lx * data.Width + lz];
            bool isUnderWater = surfaceY <= seaLevel;

            // Cave ceiling: never carve within minDepthBelowSurface of surface
            int caveCeiling = surfaceY - caveConfig.minDepthBelowSurface;

            // Additional protection under water bodies
            if (isUnderWater)
                caveCeiling = Mathf.Min(caveCeiling, surfaceY - caveConfig.waterProtectionDepth);

            for (int ly = 0; ly < data.Height; ly++)
            {
                int wy = settings.LocalYToWorld(ly);

                // Skip: above cave ceiling, below bedrock fade, or already air
                if (wy > caveCeiling) continue;
                if (wy <= bedrockFadeAbove) continue;

                byte currentBlock = data.GetBlock(lx, ly, lz);
                if (currentBlock == 0 || currentBlock == bedrockId) continue;

                // Depth factor: caves are most common at peakCaveDepth below surface,
                // fade near surface and near bedrock
                float depthBelow = surfaceY - wy;
                float depthFactor = DepthCaveProbability(depthBelow, caveConfig.peakCaveDepth);

                // Check all three cave types
                bool carve = false;

                // 1. Cheese caverns
                if (!carve)
                {
                    float cheese = VoxelNoise.Sample3DFbm(wx, wy, wz, caveConfig.cheeseScale,
                        caveConfig.cheeseOctaves, caveConfig.cheesePersistence, 2f,
                        seed + caveConfig.cheeseSeedOffset);

                    // Apply depth modulation — caves more likely at peak depth
                    float adjustedThreshold = caveConfig.cheeseThreshold + (1f - depthFactor) * 0.15f;
                    if (cheese > adjustedThreshold) carve = true;
                }

                // 2. Spaghetti tunnels
                if (!carve)
                {
                    float spaghetti1 = VoxelNoise.Sample3DFbm(wx, wy, wz, caveConfig.spaghettiScale,
                        caveConfig.spaghettiOctaves, caveConfig.spaghettiPersistence, 2f,
                        seed + caveConfig.spaghettiSeedOffset1);
                    float spaghetti2 = VoxelNoise.Sample3DFbm(wx, wy, wz, caveConfig.spaghettiScale,
                        caveConfig.spaghettiOctaves, caveConfig.spaghettiPersistence, 2f,
                        seed + caveConfig.spaghettiSeedOffset2);

                    // Tunnel exists where both noises are near 0.5
                    float d1 = Mathf.Abs(spaghetti1 - 0.5f);
                    float d2 = Mathf.Abs(spaghetti2 - 0.5f);
                    float adjustedThreshold = caveConfig.spaghettiThreshold * depthFactor;
                    if (d1 < adjustedThreshold && d2 < adjustedThreshold) carve = true;
                }

                // 3. Noodle tunnels
                if (!carve && caveConfig.enableNoodles)
                {
                    float noodle1 = VoxelNoise.Sample3DFbm(wx, wy, wz, caveConfig.noodleScale,
                        2, 0.5f, 2f, seed + caveConfig.noodleSeedOffset1);
                    float noodle2 = VoxelNoise.Sample3DFbm(wx, wy, wz, caveConfig.noodleScale,
                        2, 0.5f, 2f, seed + caveConfig.noodleSeedOffset2);

                    float d1 = Mathf.Abs(noodle1 - 0.5f);
                    float d2 = Mathf.Abs(noodle2 - 0.5f);
                    float adjustedThreshold = caveConfig.noodleThreshold * depthFactor;
                    if (d1 < adjustedThreshold && d2 < adjustedThreshold) carve = true;
                }

                if (carve)
                {
                    data.SetBlock(lx, ly, lz, 0); // carve to air
                }
            }
        }
    }

    /// <summary>Trilinear interpolation helper for 3D coarse grid sampling. Thread-safe.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static float TrilinearInterpolate(float[] grid, int nx, int ny, int nz,
                                              int gx, int gy, int gz,
                                              float fx, float fy, float fz)
    {
        int base00 = (gx * ny + gy) * nz + gz;
        int base01 = (gx * ny + (gy + 1)) * nz + gz;
        int base10 = ((gx + 1) * ny + gy) * nz + gz;
        int base11 = ((gx + 1) * ny + (gy + 1)) * nz + gz;

        float c000 = grid[base00];
        float c001 = grid[base00 + 1];
        float c010 = grid[base01];
        float c011 = grid[base01 + 1];
        float c100 = grid[base10];
        float c101 = grid[base10 + 1];
        float c110 = grid[base11];
        float c111 = grid[base11 + 1];

        float c00 = c000 + fz * (c001 - c000);
        float c01 = c010 + fz * (c011 - c010);
        float c10 = c100 + fz * (c101 - c100);
        float c11 = c110 + fz * (c111 - c110);

        float c0 = c00 + fy * (c01 - c00);
        float c1 = c10 + fy * (c11 - c10);

        return c0 + fx * (c1 - c0);
    }

    /// <summary>Returns a [0..1] probability multiplier based on how many blocks below
    /// the surface a position is. Peaks at peakDepth, fades toward 0 near surface
    /// and near bedrock. Thread-safe.</summary>
    private static float DepthCaveProbability(float depthBelowSurface, int peakDepth)
    {
        if (depthBelowSurface <= 0f) return 0f;

        // Triangle-ish distribution peaking at peakDepth
        if (depthBelowSurface < peakDepth)
            return Mathf.Clamp01(depthBelowSurface / peakDepth);

        // Slow falloff below the peak (deep caves are still common)
        float beyond = depthBelowSurface - peakDepth;
        return Mathf.Clamp01(1f - beyond / (peakDepth * 3f));
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Pass 3: Ore placement — deterministic veins
    // ═══════════════════════════════════════════════════════════════════════════

    private void PlaceOres(VoxelChunkData data, VoxelWorldSettings settings,
                            int seed, byte bedrockId, int[] surfaceHeights)
    {
        int chunkX = data.ChunkCoord.x;
        int chunkZ = data.ChunkCoord.y;
        int cw     = data.Width;    // 16
        int minY   = settings.minHeight;
        int height = data.Height;

        for (int oreIdx = 0; oreIdx < ores.Length; oreIdx++)
        {
            OreDefinition ore = ores[oreIdx];
            if (ore == null || ore.oreBlock == null) continue;

            byte oreId = ore.oreBlock.blockId;

            // Evaluate veins originating from this chunk AND 26 neighbours
            for (int ncx = chunkX - 1; ncx <= chunkX + 1; ncx++)
            for (int ncz = chunkZ - 1; ncz <= chunkZ + 1; ncz++)
            {
                // Deterministic RNG per (chunk, ore) — identical regardless of generation order
                var rng = new DeterministicRng(
                    DeterministicRng.Hash(seed, ncx, ncz, oreIdx + 77777));

                int neighborOriginX = ncx * cw;
                int neighborOriginZ = ncz * cw;

                for (int attempt = 0; attempt < ore.attemptsPerChunk; attempt++)
                {
                    // Random vein origin in the neighboring chunk's world space
                    int veinWX = neighborOriginX + rng.NextInt(0, cw);
                    int veinWZ = neighborOriginZ + rng.NextInt(0, cw);
                    int veinWY = rng.NextInt(ore.minY, ore.maxY + 1);

                    // Biome filter check at vein origin
                    if (ore.biomeFilter != null && ore.biomeFilter.Length > 0)
                    {
                        ClimatePoint veinCp = climate.Sample(veinWX, veinWZ, seed);
                        BiomeDefinition veinBiome = biomeRegistry.GetBiome(in veinCp);
                        if (!ore.IsBiomeAllowed(veinBiome)) continue;
                    }

                    // Height distribution probability check
                    float normalizedY = (ore.maxY > ore.minY)
                        ? (float)(veinWY - ore.minY) / (ore.maxY - ore.minY)
                        : 0.5f;
                    float heightProb = ore.EvaluateHeightProbability(normalizedY);
                    if (!rng.NextBool(heightProb)) continue;

                    // Generate vein
                    int veinSize = rng.NextInt(ore.minVeinSize, ore.maxVeinSize + 1);
                    float elongAngle = rng.NextFloat(0f, Mathf.PI * 2f);
                    float elongTilt  = rng.NextFloat(-0.5f, 0.5f);

                    PlaceVein(data, settings, ore, oreId,
                              veinWX, veinWY, veinWZ, veinSize,
                              elongAngle, elongTilt,
                              chunkX, chunkZ, bedrockId, ref rng);
                }
            }
        }
    }

    /// <summary>Places an ellipsoidal vein of ore blocks centered at (cx,cy,cz) in world space.
    /// Only writes blocks that fall within the given chunk's local bounds.</summary>
    private static void PlaceVein(VoxelChunkData data, VoxelWorldSettings settings,
                                   OreDefinition ore, byte oreId,
                                   int cx, int cy, int cz, int veinSize,
                                   float elongAngle, float elongTilt,
                                   int chunkX, int chunkZ, byte bedrockId,
                                   ref DeterministicRng rng)
    {
        int cw     = data.Width;
        int minY   = settings.minHeight;
        int originX = chunkX * cw;
        int originZ = chunkZ * cw;

        // Compute vein radius from desired block count (sphere volume ≈ 4/3 π r³)
        float baseRadius = Mathf.Pow(veinSize * 0.75f / Mathf.PI, 1f / 3f);
        float elongFactor = 1f + ore.elongation * 2f;

        // Elongation direction (unit vector in XZ plane, tilted slightly in Y)
        float dirX = Mathf.Cos(elongAngle);
        float dirZ = Mathf.Sin(elongAngle);
        float dirY = elongTilt;

        // Bounding box for the vein in world space
        int radiusCeil = Mathf.CeilToInt(baseRadius * elongFactor) + 1;
        int wxMin = cx - radiusCeil;
        int wxMax = cx + radiusCeil;
        int wyMin = cy - radiusCeil;
        int wyMax = cy + radiusCeil;
        int wzMin = cz - radiusCeil;
        int wzMax = cz + radiusCeil;

        // Clamp to this chunk's world-space XZ bounds
        int chunkWxMin = originX;
        int chunkWxMax = originX + cw - 1;
        int chunkWzMin = originZ;
        int chunkWzMax = originZ + cw - 1;

        wxMin = Mathf.Max(wxMin, chunkWxMin);
        wxMax = Mathf.Min(wxMax, chunkWxMax);
        wzMin = Mathf.Max(wzMin, chunkWzMin);
        wzMax = Mathf.Min(wzMax, chunkWzMax);

        // Clamp Y to chunk height
        int lyMin = Mathf.Max(wyMin - minY, 0);
        int lyMax = Mathf.Min(wyMax - minY, data.Height - 1);

        float r2 = baseRadius * baseRadius;

        for (int wx = wxMin; wx <= wxMax; wx++)
        for (int ly = lyMin; ly <= lyMax; ly++)
        for (int wz = wzMin; wz <= wzMax; wz++)
        {
            int wy = ly + minY;
            float dx = wx - cx;
            float dy = wy - cy;
            float dz = wz - cz;

            // Project onto elongation direction and compress
            float dot = dx * dirX + dy * dirY + dz * dirZ;
            float px = dx - dot * dirX * (1f - 1f / elongFactor);
            float py = dy - dot * dirY * (1f - 1f / elongFactor);
            float pz = dz - dot * dirZ * (1f - 1f / elongFactor);

            float dist2 = px * px + py * py + pz * pz;
            if (dist2 > r2) continue;

            int lx = wx - originX;
            int lz = wz - originZ;

            byte existing = data.GetBlock(lx, ly, lz);
            if (existing == 0 || existing == bedrockId) continue; // don't place in air or bedrock

            if (ore.CanReplace(existing))
            {
                data.SetBlock(lx, ly, lz, oreId);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Biome blending (unchanged from Phase 2)
    // ═══════════════════════════════════════════════════════════════════════════

    private struct BlendResult
    {
        public int             SurfaceY;
        public BiomeDefinition Biome;
        public float           SlopeGradient;
    }

    private BlendResult ComputeBlendedHeightCached(
        int lx, int lz, int cw, int wx, int wz, in ClimatePoint cp,
        BiomeDefinition centerBiome, BiomeDefinition[] interiorBiomes,
        int br, int seed, VoxelWorldSettings settings)
    {
        float centerHeight = ComputeShapedHeight(wx, wz, in cp, centerBiome, seed, settings);
        float localSlope   = ComputeLocalSlope(wx, wz, in cp, centerBiome, seed, settings);

        if (br <= 0)
        {
            return new BlendResult
            {
                SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(centerHeight), settings.minHeight, settings.maxHeight),
                Biome         = centerBiome,
                SlopeGradient = localSlope
            };
        }

        // Exact 1-block biome lookup: reuse cached interior biomes whenever offset lands inside [0..cw-1]!
        BiomeDefinition bPX = (lx + br < cw)
            ? interiorBiomes[(lx + br) * cw + lz]
            : biomeRegistry.GetBiome(climate.Sample(wx + br, wz, seed));
        BiomeDefinition bMX = (lx - br >= 0)
            ? interiorBiomes[(lx - br) * cw + lz]
            : biomeRegistry.GetBiome(climate.Sample(wx - br, wz, seed));
        BiomeDefinition bPZ = (lz + br < cw)
            ? interiorBiomes[lx * cw + (lz + br)]
            : biomeRegistry.GetBiome(climate.Sample(wx, wz + br, seed));
        BiomeDefinition bMZ = (lz - br >= 0)
            ? interiorBiomes[lx * cw + (lz - br)]
            : biomeRegistry.GetBiome(climate.Sample(wx, wz - br, seed));

        if (bPX == centerBiome && bMX == centerBiome && bPZ == centerBiome && bMZ == centerBiome)
        {
            return new BlendResult
            {
                SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(centerHeight), settings.minHeight, settings.maxHeight),
                Biome         = centerBiome,
                SlopeGradient = localSlope
            };
        }

        float hPX = bPX == centerBiome ? centerHeight : ComputeShapedHeight(wx, wz, in cp, bPX, seed, settings);
        float hMX = bMX == centerBiome ? centerHeight : ComputeShapedHeight(wx, wz, in cp, bMX, seed, settings);
        float hPZ = bPZ == centerBiome ? centerHeight : ComputeShapedHeight(wx, wz, in cp, bPZ, seed, settings);
        float hMZ = bMZ == centerBiome ? centerHeight : ComputeShapedHeight(wx, wz, in cp, bMZ, seed, settings);

        float blended = (centerHeight * 2f + hPX + hMX + hPZ + hMZ) / 6f;

        return new BlendResult
        {
            SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(blended), settings.minHeight, settings.maxHeight),
            Biome         = centerBiome,
            SlopeGradient = localSlope
        };
    }

    private BlendResult ComputeBlendedHeight(int wx, int wz, in ClimatePoint cp,
                                              int seed, VoxelWorldSettings settings)
    {
        BiomeDefinition centerBiome  = biomeRegistry.GetBiome(in cp);
        float           centerHeight = ComputeShapedHeight(wx, wz, in cp, centerBiome, seed, settings);
        float           localSlope   = ComputeLocalSlope(wx, wz, in cp, centerBiome, seed, settings);

        if (blendRadius <= 0)
        {
            return new BlendResult
            {
                SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(centerHeight), settings.minHeight, settings.maxHeight),
                Biome         = centerBiome,
                SlopeGradient = localSlope
            };
        }

        int br = blendRadius;
        ClimatePoint cpPX = climate.Sample(wx + br, wz,      seed);
        ClimatePoint cpMX = climate.Sample(wx - br, wz,      seed);
        ClimatePoint cpPZ = climate.Sample(wx,      wz + br, seed);
        ClimatePoint cpMZ = climate.Sample(wx,      wz - br, seed);

        BiomeDefinition bPX = biomeRegistry.GetBiome(in cpPX);
        BiomeDefinition bMX = biomeRegistry.GetBiome(in cpMX);
        BiomeDefinition bPZ = biomeRegistry.GetBiome(in cpPZ);
        BiomeDefinition bMZ = biomeRegistry.GetBiome(in cpMZ);

        if (bPX == centerBiome && bMX == centerBiome && bPZ == centerBiome && bMZ == centerBiome)
        {
            return new BlendResult
            {
                SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(centerHeight), settings.minHeight, settings.maxHeight),
                Biome         = centerBiome,
                SlopeGradient = localSlope
            };
        }

        float hPX = ComputeShapedHeight(wx, wz, in cp, bPX, seed, settings);
        float hMX = ComputeShapedHeight(wx, wz, in cp, bMX, seed, settings);
        float hPZ = ComputeShapedHeight(wx, wz, in cp, bPZ, seed, settings);
        float hMZ = ComputeShapedHeight(wx, wz, in cp, bMZ, seed, settings);

        float blended = (centerHeight * 2f + hPX + hMX + hPZ + hMZ) / 6f;

        return new BlendResult
        {
            SurfaceY      = Mathf.Clamp(Mathf.RoundToInt(blended), settings.minHeight, settings.maxHeight),
            Biome         = centerBiome,
            SlopeGradient = localSlope
        };
    }

    /// <summary>Calculates the local terrain slope gradient (|∇h|) around (wx, wz) over a 2-block baseline. Thread-safe.</summary>
    private float ComputeLocalSlope(int wx, int wz, in ClimatePoint cp, BiomeDefinition biome, int seed, VoxelWorldSettings settings)
    {
        // ComputeShapedHeight only varies with (wx, wz) for fixed (cp, biome) when ridged noise is active!
        if (cp.Weirdness <= ridgeWeirdnessThreshold || biome.ridgeStrength <= 0.001f)
            return 0f;

        const int d = 2;
        float hPX = ComputeShapedHeight(wx + d, wz, in cp, biome, seed, settings);
        float hMX = ComputeShapedHeight(wx - d, wz, in cp, biome, seed, settings);
        float hPZ = ComputeShapedHeight(wx, wz + d, in cp, biome, seed, settings);
        float hMZ = ComputeShapedHeight(wx, wz - d, in cp, biome, seed, settings);

        float gradX = (hPX - hMX) / (2f * d);
        float gradZ = (hPZ - hMZ) / (2f * d);
        return Mathf.Sqrt(gradX * gradX + gradZ * gradZ);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Height computation (unchanged from Phase 2)
    // ═══════════════════════════════════════════════════════════════════════════

    private float ComputeShapedHeight(int wx, int wz, in ClimatePoint cp,
                                       BiomeDefinition biome, int seed, VoxelWorldSettings settings)
    {
        int minY = settings.minHeight;
        int maxY = settings.maxHeight;

        float shaped = biome.EvaluateHeightCurve(cp.Continentalness) * biome.heightMultiplier;

        float seaLevelNorm = (float)(settings.seaLevel - minY) / (maxY - minY);

        // Erosion flattening target:
        // On land, erosion erodes peaks down towards lowlands (seaLevel + ~10 blocks).
        // Lowlands and coastal terrain below this threshold are untouched.
        // Underwater, flatTarget stays underwater (never pulls seabed above sea level).
        // At sea level, flatTarget is strictly C0 continuous (no step discontinuities).
        float flatTarget;
        if (shaped >= seaLevelNorm)
        {
            flatTarget = Mathf.Min(shaped, seaLevelNorm + 0.04f);
        }
        else
        {
            flatTarget = shaped;
        }

        float flattened = Mathf.Lerp(shaped, flatTarget, cp.Erosion * 0.6f);

        float ridgeContrib = 0f;
        if (cp.Weirdness > ridgeWeirdnessThreshold && biome.ridgeStrength > 0.001f)
        {
            float weirdFactor = Mathf.InverseLerp(ridgeWeirdnessThreshold, 1f, cp.Weirdness);
            float ridgeNoise  = VoxelNoise.RidgedNoise2D(wx, wz, ridgeScale, ridgeOctaves, 2f, seed + 99999);
            ridgeContrib = ridgeNoise * weirdFactor * biome.ridgeStrength * 0.25f;
        }

        float heightNorm = Mathf.Clamp01(flattened + ridgeContrib);
        return Mathf.Lerp(minY, maxY, heightNorm);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Block assignment — heightmap mode
    // ═══════════════════════════════════════════════════════════════════════════

    private static byte AssignBlock(int wx, int wy, int wz,
                                     int surfaceY, int bedrockTop, byte bedrockId,
                                     BiomeDefinition biome, VoxelWorldSettings settings,
                                     in BlendResult blend)
    {
        if (wy > surfaceY)
        {
            bool underwater = wy <= settings.seaLevel && settings.waterBlock != null;
            return underwater ? settings.waterBlock.blockId : (byte)0;
        }

        if (bedrockId != 0 && wy <= bedrockTop)
            return bedrockId;

        bool isBeach = IsBeachColumn(wx, wz, surfaceY, biome, settings)
                       && (biome.steepSlopeBlock == null || blend.SlopeGradient <= biome.slopeSteepnessThreshold);

        if (wy == surfaceY)
            return ResolveSurfaceBlock(wx, wy, wz, surfaceY, biome, settings, blend.SlopeGradient);

        if (wy >= surfaceY - biome.subsurfaceDepth)
        {
            if (isBeach && biome.beachBlock != null)
                return biome.beachBlock.blockId;

            return biome.subsurfaceBlock != null ? biome.subsurfaceBlock.blockId : (byte)1;
        }

        return settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1;
    }

    private static bool IsBeachColumn(int wx, int wz, int surfaceY, BiomeDefinition biome, VoxelWorldSettings settings)
    {
        if (biome.beachBlock == null) return false;

        // Sand extends from shallow coastal water (seaLevel - beachDepthBelowSeaLevel)
        // up through seaLevel + beachHeightAboveSeaLevel
        int minBeachY = settings.seaLevel - biome.beachDepthBelowSeaLevel;
        int pureBeachY = settings.seaLevel + Mathf.Max(1, biome.beachHeightAboveSeaLevel - 1);
        int maxBeachY = settings.seaLevel + biome.beachHeightAboveSeaLevel;

        if (surfaceY < minBeachY) return false;

        // Guaranteed sand beach from shallow water up to pureBeachY (e.g. seaLevel + 2)
        if (surfaceY <= pureBeachY) return true;

        // In the upper beach transition zone (e.g. Y = 3), use smooth noise to transition organically into grass
        if (surfaceY <= maxBeachY)
        {
            float noise = Mathf.PerlinNoise((wx + 18513.7f) / 16f, (wz + 47291.3f) / 16f);
            return noise > 0.35f;
        }

        return false;
    }

    private static byte ResolveSurfaceBlock(int wx, int wy, int wz, int surfaceY, BiomeDefinition biome,
                                             VoxelWorldSettings settings, float slopeGradient)
    {
        if (biome.snowlineBlock != null && wy >= biome.snowlineY)
            return biome.snowlineBlock.blockId;

        if (biome.steepSlopeBlock != null && slopeGradient > biome.slopeSteepnessThreshold)
            return biome.steepSlopeBlock.blockId;

        if (IsBeachColumn(wx, wz, surfaceY, biome, settings))
            return biome.beachBlock.blockId;

        // Underwater surface (CRITICAL: NEVER PLACE GRASS UNDERWATER!)
        // Any column at or below sea level that is not a sand beach must be dirt, never grass.
        if (surfaceY <= settings.seaLevel)
            return biome.subsurfaceBlock != null ? biome.subsurfaceBlock.blockId : (byte)1;

        return biome.surfaceBlock != null ? biome.surfaceBlock.blockId : (byte)0;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Block assignment — chaos (3D density) mode
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>Checks whether a biome allows 3D chaos overhangs/islands. Thread-safe.</summary>
    private static bool IsChaosEligibleBiome(BiomeDefinition biome, float weirdness)
    {
        if (biome == null) return false;
        return biome.biomeName == "Fantasy Highlands" || (biome.biomeName == "Mountains" && weirdness > 0.65f);
    }

    /// <summary>
    /// Fills a 3D chaos column top-down, dynamically resolving the true surface block
    /// on the first solid voxel beneath air/water, followed by subsurface depth and stone.
    /// Returns the topmost solid world Y found in the column. Thread-safe.
    /// </summary>
    private int FillChaosColumn(
        VoxelChunkData data, int lx, int lz, int wx, int wz,
        int surfaceY, int bedrockTop, byte bedrockId, BiomeDefinition biome,
        VoxelWorldSettings settings, float[] chaosNoiseGrid,
        int cnx, int cny, int cnz, int cgx, int cgz, float cfx, float cfz,
        int minChaosLy, int maxChaosLy, int chaosStep, float invChaosStep, int seed)
    {
        int topSolidWy = int.MinValue;
        int depthFromSurface = 0;
        bool wasAirAbove = true;
        int deepCutoff = surfaceY - 40;
        int ceilingY = surfaceY + 30;

        for (int ly = data.Height - 1; ly >= 0; ly--)
        {
            int wy = settings.LocalYToWorld(ly);
            byte block;

            if (bedrockId != 0 && wy <= bedrockTop)
            {
                block = bedrockId;
                data.SetBlock(lx, ly, lz, block);
                continue;
            }

            bool isSolid;
            if (wy < deepCutoff)
            {
                isSolid = true;
            }
            else if (wy > ceilingY)
            {
                isSolid = false;
            }
            else
            {
                float noise3D;
                if (chaosNoiseGrid != null && ly >= minChaosLy && ly <= maxChaosLy)
                {
                    int deltaY = ly - minChaosLy;
                    int cgy = deltaY / chaosStep;
                    float cfy = (deltaY % chaosStep) * invChaosStep;
                    noise3D = TrilinearInterpolate(chaosNoiseGrid, cnx, cny, cnz, cgx, cgy, cgz, cfx, cfy, cfz);
                }
                else
                {
                    noise3D = VoxelNoise.Sample3DFbm(wx, wy, wz, chaos.densityScale,
                                                     chaos.densityOctaves, chaos.densityPersistence,
                                                     2f, seed + 777777);
                }

                float heightAboveSurface = wy - surfaceY;
                float gradient = -heightAboveSurface * chaos.densityGradient;
                float density = gradient + (noise3D - 0.5f) * chaos.densityAmplitude;
                isSolid = density > 0f;
            }

            if (!isSolid)
            {
                wasAirAbove = true;
                depthFromSurface = 0;
                bool underwater = wy <= settings.seaLevel && settings.waterBlock != null;
                block = underwater ? settings.waterBlock.blockId : (byte)0;
            }
            else
            {
                if (topSolidWy == int.MinValue)
                    topSolidWy = wy;

                if (wasAirAbove)
                {
                    block = ResolveSurfaceBlock(wx, wy, wz, wy, biome, settings, 0f);
                    wasAirAbove = false;
                    depthFromSurface = 1;
                }
                else if (depthFromSurface <= biome.subsurfaceDepth)
                {
                    bool isBeach = IsBeachColumn(wx, wz, wy, biome, settings);
                    if (isBeach && biome.beachBlock != null)
                        block = biome.beachBlock.blockId;
                    else
                        block = biome.subsurfaceBlock != null ? biome.subsurfaceBlock.blockId : (byte)1;
                    depthFromSurface++;
                }
                else
                {
                    block = settings.stoneBlock != null ? settings.stoneBlock.blockId : (byte)1;
                }
            }

            data.SetBlock(lx, ly, lz, block);
        }

        return topSolidWy != int.MinValue ? topSolidWy : surfaceY;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    //  Surface sampler implementation (for StructurePlacer)
    // ═══════════════════════════════════════════════════════════════════════════

    public ClimateConfig Climate => climate;
    public BiomeRegistry BiomeRegistry => biomeRegistry;

    /// <summary>Samples all 5 climate axes at world coordinates (wx, wz).</summary>
    public ClimatePoint SampleClimate(int wx, int wz, int seed)
    {
        return climate != null ? climate.Sample(wx, wz, seed) : default;
    }

    /// <summary>Returns the BiomeDefinition matching climate at world coordinates (wx, wz).</summary>
    public BiomeDefinition GetBiome(int wx, int wz, int seed)
    {
        if (climate == null || biomeRegistry == null) return null;
        ClimatePoint cp = climate.Sample(wx, wz, seed);
        return biomeRegistry.GetBiome(in cp);
    }

    /// <summary>Returns the computed surface Y at world (wx, wz) for structure placement.</summary>
    public int GetSurfaceY(int wx, int wz, int seed, VoxelWorldSettings settings)
    {
        ClimatePoint    cp    = climate.Sample(wx, wz, seed);
        BiomeDefinition biome = biomeRegistry.GetBiome(in cp);
        float           h     = ComputeShapedHeight(wx, wz, in cp, biome, seed, settings);
        return Mathf.Clamp(Mathf.RoundToInt(h), settings.minHeight, settings.maxHeight);
    }

    /// <summary>Internal surface query method used by SurfaceSampler. Thread-safe.</summary>
    public bool TryGetSurfaceInternal(VoxelWorldSettings settings, int seed, int wx, int wz,
                                      out int surfaceY, out byte surfaceBlockId, out float slope)
    {
        ClimatePoint cp = climate.Sample(wx, wz, seed);
        BlendResult blend = ComputeBlendedHeight(wx, wz, cp, seed, settings);
        surfaceY = blend.SurfaceY;
        slope = blend.SlopeGradient;
        BiomeDefinition biome = blend.Biome;

        // In chaos terrain, scan downward from top ceiling to find the first solid block
        bool biomeAllowsChaos = IsChaosEligibleBiome(biome, cp.Weirdness);
        if (enableChaos && chaos != null && chaos.maskThreshold < 1f && biomeAllowsChaos)
        {
            float maskOx = 10000f + (seed * 127.1f + chaos.maskSeedOffset) % 9999f;
            float maskOz = 10000f + (seed * 311.7f + chaos.maskSeedOffset) % 9999f;
            float mask = Mathf.PerlinNoise((wx + maskOx) / chaos.maskScale, (wz + maskOz) / chaos.maskScale);
            if (mask > chaos.maskThreshold)
            {
                int ceilingY = surfaceY + 30;
                int deepCutoff = surfaceY - 40;
                for (int wy = ceilingY; wy >= deepCutoff; wy--)
                {
                    float heightAboveSurface = wy - surfaceY;
                    float gradient = -heightAboveSurface * chaos.densityGradient;
                    float noise3D = VoxelNoise.Sample3DFbm(wx, wy, wz, chaos.densityScale,
                                                          chaos.densityOctaves, chaos.densityPersistence,
                                                          2f, seed + 777777);
                    float density = gradient + (noise3D - 0.5f) * chaos.densityAmplitude;
                    if (density > 0f)
                    {
                        surfaceY = wy;
                        surfaceBlockId = ResolveSurfaceBlock(wx, wy, wz, surfaceY, biome, settings, 0f);
                        slope = 0f;
                        return true;
                    }
                }
            }
        }

        surfaceBlockId = ResolveSurfaceBlock(wx, surfaceY, wz, surfaceY, biome, settings, slope);
        return true;
    }

    /// <summary>Checks whether a vertical column has clear air. Thread-safe.</summary>
    public bool IsAirColumnInternal(VoxelWorldSettings settings, int seed, int wx, int startY, int wz, int height)
    {
        int endY = startY + height - 1;
        ClimatePoint cp = climate.Sample(wx, wz, seed);
        BiomeDefinition biome = biomeRegistry.GetBiome(in cp);
        int baseSurface = GetSurfaceY(wx, wz, seed, settings);
        if (startY <= baseSurface) return false;
        if (startY <= settings.seaLevel) return false;

        bool biomeAllowsChaos = IsChaosEligibleBiome(biome, cp.Weirdness);
        if (enableChaos && chaos != null && chaos.maskThreshold < 1f && biomeAllowsChaos)
        {
            float maskOx = 10000f + (seed * 127.1f + chaos.maskSeedOffset) % 9999f;
            float maskOz = 10000f + (seed * 311.7f + chaos.maskSeedOffset) % 9999f;
            float mask = Mathf.PerlinNoise((wx + maskOx) / chaos.maskScale, (wz + maskOz) / chaos.maskScale);
            if (mask > chaos.maskThreshold)
            {
                for (int wy = startY; wy <= endY; wy++)
                {
                    float heightAbove = wy - baseSurface;
                    float gradient = -heightAbove * chaos.densityGradient;
                    float noise3D = VoxelNoise.Sample3DFbm(wx, wy, wz, chaos.densityScale,
                                                          chaos.densityOctaves, chaos.densityPersistence,
                                                          2f, seed + 777777);
                    float density = gradient + (noise3D - 0.5f) * chaos.densityAmplitude;
                    if (density > 0f) return false;
                }
            }
        }

        return true;
    }

    /// <summary>Nested ISurfaceSampler implementation passed to StructurePlacer.
    /// Uses chunk-local precomputed height/biome buffers for interior candidates and exact
    /// TryGetSurfaceInternal (with full biome blending + chaos scan) for cross-chunk candidates.</summary>
    private class SurfaceSampler : ISurfaceSampler
    {
        private readonly OverworldGenerator _gen;
        private readonly VoxelWorldSettings _settings;
        private readonly int _seed;
        private readonly int _originX;
        private readonly int _originZ;
        private readonly int _cw;
        private readonly BlendResult[] _blends;
        private readonly int[] _surfaceHeights;
        private readonly bool[] _isChaos;

        public SurfaceSampler(
            OverworldGenerator gen, VoxelWorldSettings settings, int seed,
            int originX, int originZ, int cw,
            BlendResult[] blends, int[] surfaceHeights, bool[] isChaos)
        {
            _gen            = gen;
            _settings       = settings;
            _seed           = seed;
            _originX        = originX;
            _originZ        = originZ;
            _cw             = cw;
            _blends         = blends;
            _surfaceHeights = surfaceHeights;
            _isChaos        = isChaos;
        }

        public bool TryGetSurface(int wx, int wz, out int surfaceY, out byte surfaceBlockId)
        {
            return TryGetSurface(wx, wz, out surfaceY, out surfaceBlockId, out _);
        }

        public bool TryGetSurface(int wx, int wz, out int surfaceY, out byte surfaceBlockId, out float slope)
        {
            int lx = wx - _originX;
            int lz = wz - _originZ;
            if ((uint)lx < (uint)_cw && (uint)lz < (uint)_cw)
            {
                int ci = lx * _cw + lz;
                if (_isChaos == null || !_isChaos[ci])
                {
                    BlendResult b = _blends[ci];
                    surfaceY       = _surfaceHeights[ci];
                    slope          = b.SlopeGradient;
                    surfaceBlockId = ResolveSurfaceBlock(wx, surfaceY, wz, surfaceY, b.Biome, _settings, slope);
                    return true;
                }
            }
            return _gen.TryGetSurfaceInternal(_settings, _seed, wx, wz, out surfaceY, out surfaceBlockId, out slope);
        }

        public bool IsAirColumn(int wx, int startY, int wz, int height)
        {
            int lx = wx - _originX;
            int lz = wz - _originZ;
            if ((uint)lx < (uint)_cw && (uint)lz < (uint)_cw)
            {
                int ci = lx * _cw + lz;
                if (_isChaos == null || !_isChaos[ci])
                {
                    if (startY <= _surfaceHeights[ci]) return false;
                    if (startY <= _settings.seaLevel) return false;
                    return true;
                }
            }
            return _gen.IsAirColumnInternal(_settings, _seed, wx, startY, wz, height);
        }

        public BiomeDefinition GetBiome(int wx, int wz)
        {
            int lx = wx - _originX;
            int lz = wz - _originZ;
            if ((uint)lx < (uint)_cw && (uint)lz < (uint)_cw)
                return _blends[lx * _cw + lz].Biome;

            ClimatePoint cp = _gen.climate.Sample(wx, wz, _seed);
            return _gen.biomeRegistry.GetBiome(in cp);
        }
    }
}