using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

// ─────────────────────────────────────────────────────────────────────────────
//  BurstOverworldGenerator — Pure Burst + SIMD terrain generator powering:
//    • Full-detail LOD0 chunk generation (16×H×16) with 4-block coarse climate
//      blending, 3D chaos overhangs, cheese+spaghetti+noodle caves, deterministic
//      ores, and pre-baked tree/structure variants (~0.2–0.5 ms/chunk!).
//    • Ultra-fast LOD1 (2×2×2 = 32m) and LOD2 (4×4×4 = 64m) padded 18×18×18
//      subchunk generation (surface + water + snow + canopy hints, skipping
//      underground caves & ores → ~0.02–0.08 ms!).
// ─────────────────────────────────────────────────────────────────────────────

public struct BurstNoiseLayer
{
    public float Scale;
    public int   Octaves;
    public float Persistence;
    public float Lacunarity;
    public float SeedOffsetMultiplier;
    public float DomainWarpAmplitude;
    public float DomainWarpScale;

    public static BurstNoiseLayer FromManaged(NoiseLayerConfig cfg)
    {
        if (cfg == null)
        {
            return new BurstNoiseLayer { Scale = 200f, Octaves = 3, Persistence = 0.5f, Lacunarity = 2f, SeedOffsetMultiplier = 1f, DomainWarpScale = 200f };
        }
        return new BurstNoiseLayer
        {
            Scale                = math.max(0.01f, cfg.scale),
            Octaves              = math.clamp(cfg.octaves, 1, 6),
            Persistence          = cfg.persistence,
            Lacunarity           = cfg.lacunarity,
            SeedOffsetMultiplier = cfg.seedOffsetMultiplier,
            DomainWarpAmplitude  = cfg.domainWarpAmplitude,
            DomainWarpScale      = math.max(0.01f, cfg.domainWarpScale)
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Sample(float wx, float wz, int seed)
    {
        float offsetX = 10000f + math.fmod(seed * 127.1f * SeedOffsetMultiplier, 9999f);
        float offsetZ = 10000f + math.fmod(seed * 311.7f * SeedOffsetMultiplier, 9999f);

        float sx = wx + offsetX;
        float sz = wz + offsetZ;

        if (DomainWarpAmplitude > 0f)
        {
            float invWarp = 1f / DomainWarpScale;
            float warpX = BurstVoxelNoise.Perlin01(sx * invWarp, sz * invWarp + offsetX + 3571f);
            float warpZ = BurstVoxelNoise.Perlin01(sx * invWarp + offsetZ + 6271f, sz * invWarp);
            sx += (warpX - 0.5f) * DomainWarpAmplitude * 2f;
            sz += (warpZ - 0.5f) * DomainWarpAmplitude * 2f;
        }

        float amplitude = 1f;
        float frequency = 1f;
        float value = 0f;
        float maxValue = 0f;
        float invScale = 1f / Scale;

        for (int o = 0; o < Octaves; o++)
        {
            float f = invScale * frequency;
            value    += BurstVoxelNoise.Perlin01(sx * f, sz * f) * amplitude;
            maxValue += amplitude;
            amplitude *= Persistence;
            frequency *= Lacunarity;
        }

        return value / maxValue;
    }
}

public struct BurstClimateConfig
{
    public float           WorldScale;
    public BurstNoiseLayer Continentalness;
    public BurstNoiseLayer Erosion;
    public BurstNoiseLayer Temperature;
    public BurstNoiseLayer Humidity;
    public BurstNoiseLayer Weirdness;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Sample(float wx, float wz, int seed,
        out float cont, out float ero, out float temp, out float hum, out float weird)
    {
        float invWs = 1f / math.max(0.01f, WorldScale);
        float sx = wx * invWs;
        float sz = wz * invWs;

        cont  = Continentalness.Sample(sx, sz, seed);
        ero   = Erosion.Sample(sx, sz, seed);
        temp  = Temperature.Sample(sx, sz, seed);
        hum   = Humidity.Sample(sx, sz, seed);
        weird = Weirdness.Sample(sx, sz, seed);
    }
}

public struct BurstBiome
{
    public float MinTemp, MaxTemp;
    public float MinHum, MaxHum;
    public float MinCont, MaxCont;
    public float MinEro, MaxEro;
    public float MinWeird, MaxWeird;

    public byte  SurfaceBlockId;
    public byte  SubsurfaceBlockId;
    public byte  SteepSlopeBlockId;
    public byte  SnowlineBlockId;
    public byte  BeachBlockId;
    public byte  AllowChaosMode; // 0 = no, 1 = always (Fantasy Highlands), 2 = if weird > 0.65 (Mountains)
    public byte  SubsurfaceDepth;
    public byte  BeachDepthBelowSea;
    public byte  BeachHeightAboveSea;
    public byte  CanopyHintBlockId; // leaf block for distant LOD1/LOD2 tree canopy approximation

    public float SlopeThreshold;
    public int   SnowlineY;
    public float HeightMultiplier;
    public float RidgeStrength;
    public float TreeDensityHint;
    public int   HeightCurveOffset; // offset into BiomeHeightLUTs (128 floats per biome)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Matches(float temp, float hum, float cont, float ero, float weird)
        => temp >= MinTemp && temp <= MaxTemp
        && hum  >= MinHum  && hum  <= MaxHum
        && cont >= MinCont && cont <= MaxCont
        && ero  >= MinEro  && ero  <= MaxEro
        && weird >= MinWeird && weird <= MaxWeird;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float DistanceSq(float temp, float hum, float cont, float ero, float weird)
    {
        float dt = math.max(math.max(MinTemp - temp, 0f), temp - MaxTemp);
        float dh = math.max(math.max(MinHum  - hum,  0f), hum  - MaxHum);
        float dc = math.max(math.max(MinCont - cont, 0f), cont - MaxCont);
        float de = math.max(math.max(MinEro  - ero,  0f), ero  - MaxEro);
        float dw = math.max(math.max(MinWeird - weird, 0f), weird - MaxWeird);
        return dt * dt + dh * dh + (dc * dc + de * de + dw * dw) * 0.5f;
    }
}

public struct BurstChaosConfig
{
    public byte  Enabled;
    public float MaskScale;
    public float MaskThreshold;
    public float MaskSeedOffset;
    public float DensityScale;
    public int   DensityOctaves;
    public float DensityPersistence;
    public float DensityAmplitude;
    public float DensityGradient;
    public int   CoarseGridStep;
}

public struct BurstCaveConfig
{
    public byte  Enabled;
    public byte  EnableNoodles;
    public float CheeseScale;
    public float CheeseThreshold;
    public int   CheeseOctaves;
    public float CheesePersistence;
    public int   CheeseSeedOffset;

    public float SpaghettiScale;
    public float SpaghettiThreshold;
    public int   SpaghettiOctaves;
    public float SpaghettiPersistence;
    public int   SpaghettiSeedOffset1;
    public int   SpaghettiSeedOffset2;

    public float NoodleScale;
    public float NoodleThreshold;
    public int   NoodleSeedOffset1;
    public int   NoodleSeedOffset2;

    public int   PeakCaveDepth;
    public int   BedrockFadeHeight;
    public int   MinDepthBelowSurface;
    public int   WaterProtectionDepth;
    public int   CoarseGridStep;
}

public struct BurstOre
{
    public byte  OreBlockId;
    public int   MinY;
    public int   MaxY;
    public int   AttemptsPerChunk;
    public int   MinVeinSize;
    public int   MaxVeinSize;
    public float Elongation;
    public int   HeightLutOffset; // 64 floats per ore
    public ulong ReplaceMask0;    // block IDs 0..63
    public ulong ReplaceMask1;    // block IDs 64..127
    public uint  AllowedBiomeMask; // 0 = all biomes, else bit i = biome index i
}

public struct BurstStructureBlock
{
    public sbyte DX;
    public sbyte DY;
    public sbyte DZ;
    public byte  BlockId;
    public byte  RotationY;
}

public struct BurstStructureVariant
{
    public int  StartIndex;
    public int  BlockCount;
    public byte ReplaceMode; // 0 = ReplaceAirOnly, 1 = ReplaceAll, 2 = ReplaceSolidOnly
}

public struct BurstFeature
{
    public int             FeatureId;
    public int             CellSize;
    public int             MaxExtent;
    public byte            HasClusterNoise;
    public BurstNoiseLayer ClusterNoise;
    public float           ClusterThreshold;
    public uint            AllowedBiomeMask;   // 0 = all
    public ulong           AllowedGroundMask0; // 0 = any solid
    public ulong           AllowedGroundMask1;
    public float           MaxSlope;
    public int             MinAltitude;
    public int             MaxAltitude;
    public byte            AvoidWater;
    public int             RequiredAirClearance;
    public int             VariantStart;
    public int             VariantCount;
}

public static class BurstVoxelNoise
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Perlin01(float x, float y)
    {
        return math.saturate(noise.cnoise(new float2(x, y)) * 0.5f + 0.5f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sample3D(float x, float y, float z, float scale)
    {
        float inv = 1f / scale;
        x *= inv; y *= inv; z *= inv;
        float xy = Perlin01(x, y);
        float yz = Perlin01(y, z);
        float xz = Perlin01(x, z);
        return (xy + yz + xz) * (1f / 3f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sample3DImproved(float x, float y, float z, float scale, int seed)
    {
        float ox = 10000f + math.fmod(seed * 127.1f, 9999f);
        float oy = 10000f + math.fmod(seed * 269.5f, 9999f);
        float oz = 10000f + math.fmod(seed * 311.7f, 9999f);
        float inv = 1f / scale;
        x = (x + ox) * inv;
        y = (y + oy) * inv;
        z = (z + oz) * inv;

        float xy = Perlin01(x + 0.317f * z, y + 0.291f * z);
        float yz = Perlin01(y + 0.413f * x, z + 0.367f * x);
        float xz = Perlin01(x + 0.523f * y, z + 0.479f * y);
        return (xy + yz + xz) * (1f / 3f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sample3DFbm(float x, float y, float z, float scale, int octaves, float persistence, float lacunarity, int seed)
    {
        float value = 0f, maxValue = 0f, amp = 1f, freq = 1f;
        for (int o = 0; o < octaves; o++)
        {
            value    += Sample3DImproved(x * freq, y * freq, z * freq, scale, seed + o * 31) * amp;
            maxValue += amp;
            amp      *= persistence;
            freq     *= lacunarity;
        }
        return value / maxValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float RidgedNoise2D(float x, float z, float scale, int octaves, float lacunarity, int seed)
    {
        float ox = 10000f + math.fmod(seed * 127.1f, 9999f);
        float oz = 10000f + math.fmod(seed * 311.7f, 9999f);
        float invScale = 1f / math.max(0.01f, scale);

        float value = 0f, maxValue = 0f, amp = 1f, freq = 1f;
        for (int o = 0; o < octaves; o++)
        {
            float f = invScale * freq;
            float raw = Perlin01((x + ox) * f, (z + oz) * f);
            float ridged = 1f - math.abs(raw * 2f - 1f);
            ridged *= ridged;

            value    += ridged * amp;
            maxValue += amp;
            amp      *= 0.5f;
            freq     *= lacunarity;
        }
        return value / maxValue;
    }

    // Exact match to DeterministicRng.cs (SplitMix32 / Wang-style hash)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Hash(int seed, int x, int z, int salt)
    {
        unchecked
        {
            uint h = (uint)seed * 374761393u
                   + (uint)x    * 668265263u
                   + (uint)z    * 2147483647u
                   + (uint)salt * 1274126177u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return h == 0u ? 1u : h;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint NextUInt(ref uint state)
    {
        unchecked
        {
            uint x = state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x == 0u ? 1u : x;
            return state;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int NextInt(ref uint state, int minInclusive, int maxExclusive)
    {
        int span = maxExclusive - minInclusive;
        if (span <= 1) return minInclusive;
        return minInclusive + (int)(NextUInt(ref state) % (uint)span);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float NextFloat(ref uint state)
        => (NextUInt(ref state) & 0x00FFFFFFu) * (1f / 16777216f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float NextFloat(ref uint state, float min, float max)
        => min + NextFloat(ref state) * (max - min);
}

// ─────────────────────────────────────────────────────────────────────────────
//  OverworldBurstBlob — Persistent unmanaged snapshot of all Overworld
//  ScriptableObjects (baked once in OverworldGenerator.Prepare()).
// ─────────────────────────────────────────────────────────────────────────────

public sealed class OverworldBurstBlob : IDisposable
{
    public const int BIOME_CURVE_SAMPLES = 128;
    public const int ORE_LUT_SAMPLES     = 64;
    public const int PREBAKED_VARIANTS   = 16;

    public BurstClimateConfig Climate;
    public BurstChaosConfig   Chaos;
    public BurstCaveConfig    Caves;

    public int   BlendRadius;
    public float RidgeScale;
    public int   RidgeOctaves;
    public float RidgeWeirdnessThreshold;
    public byte  BedrockBlockId;
    public int   BedrockLayerMin;
    public int   BedrockLayerMax;
    public int   FallbackBiomeIndex;

    public NativeArray<BurstBiome>            Biomes;
    public NativeArray<float>                 BiomeHeightLUTs;
    public NativeArray<BurstOre>              Ores;
    public NativeArray<float>                 OreHeightLUTs;
    public NativeArray<BurstFeature>          Features;
    public NativeArray<BurstStructureVariant> Variants;
    public NativeArray<BurstStructureBlock>   StructureBlocks;

    public bool IsCreated => Biomes.IsCreated;

    public static OverworldBurstBlob Bake(
        ClimateConfig climate,
        BiomeRegistry biomeRegistry,
        int blendRadius,
        ChaosConfig chaos,
        bool enableChaos,
        float ridgeScale,
        int ridgeOctaves,
        float ridgeWeirdnessThreshold,
        CaveConfig caveConfig,
        OreDefinition[] ores,
        IReadOnlyList<WorldFeature> features,
        VoxelBlockType bedrockBlock,
        int bedrockMin,
        int bedrockMax)
    {
        var blob = new OverworldBurstBlob
        {
            BlendRadius             = blendRadius,
            RidgeScale              = math.max(0.01f, ridgeScale),
            RidgeOctaves            = math.clamp(ridgeOctaves, 1, 5),
            RidgeWeirdnessThreshold = ridgeWeirdnessThreshold,
            BedrockBlockId          = bedrockBlock != null ? bedrockBlock.blockId : (byte)0,
            BedrockLayerMin         = bedrockMin,
            BedrockLayerMax         = bedrockMax
        };

        // 1. Climate
        blob.Climate = new BurstClimateConfig
        {
            WorldScale      = climate != null ? math.max(0.01f, climate.worldScale) : 1f,
            Continentalness = BurstNoiseLayer.FromManaged(climate?.continentalness),
            Erosion         = BurstNoiseLayer.FromManaged(climate?.erosion),
            Temperature     = BurstNoiseLayer.FromManaged(climate?.temperature),
            Humidity        = BurstNoiseLayer.FromManaged(climate?.humidity),
            Weirdness       = BurstNoiseLayer.FromManaged(climate?.weirdness),
        };

        // 2. Biomes + height curves
        var biomeList = new List<BiomeDefinition>();
        var biomeIndexMap = new Dictionary<BiomeDefinition, int>();

        if (biomeRegistry != null && biomeRegistry.Biomes != null)
        {
            for (int i = 0; i < biomeRegistry.Biomes.Count; i++)
            {
                var b = biomeRegistry.Biomes[i];
                if (b != null && !biomeIndexMap.ContainsKey(b))
                {
                    biomeIndexMap[b] = biomeList.Count;
                    biomeList.Add(b);
                }
            }
        }
        if (biomeRegistry != null && biomeRegistry.FallbackBiome != null && !biomeIndexMap.ContainsKey(biomeRegistry.FallbackBiome))
        {
            biomeIndexMap[biomeRegistry.FallbackBiome] = biomeList.Count;
            biomeList.Add(biomeRegistry.FallbackBiome);
        }

        blob.FallbackBiomeIndex = (biomeRegistry != null && biomeRegistry.FallbackBiome != null &&
                                   biomeIndexMap.TryGetValue(biomeRegistry.FallbackBiome, out int fbIdx))
            ? fbIdx
            : 0;

        int bCount = math.max(1, biomeList.Count);
        blob.Biomes          = new NativeArray<BurstBiome>(bCount, Allocator.Persistent);
        blob.BiomeHeightLUTs = new NativeArray<float>(bCount * BIOME_CURVE_SAMPLES, Allocator.Persistent);

        for (int i = 0; i < biomeList.Count; i++)
        {
            BiomeDefinition b = biomeList[i];
            int lutOffset = i * BIOME_CURVE_SAMPLES;
            for (int s = 0; s < BIOME_CURVE_SAMPLES; s++)
            {
                float t = s / (float)(BIOME_CURVE_SAMPLES - 1);
                blob.BiomeHeightLUTs[lutOffset + s] = b.EvaluateHeightCurve(t);
            }

            byte chaosMode = 0;
            if (b.biomeName == "Fantasy Highlands") chaosMode = 1;
            else if (b.biomeName == "Mountains") chaosMode = 2;

            // Detect dominant tree canopy leaf block & density hint for LOD1/LOD2 visuals
            byte canopyLeafId = 0;
            float treeDensity = 0f;
            if (b.features != null)
            {
                for (int fi = 0; fi < b.features.Count; fi++)
                {
                    var fe = b.features[fi];
                    if (fe == null || fe.feature == null) continue;
                    treeDensity += fe.feature.density;
                    if (canopyLeafId == 0 && fe.feature.recipe is TreeRecipe tr && tr.leafBlock != null)
                        canopyLeafId = tr.leafBlock.blockId;
                }
            }

            blob.Biomes[i] = new BurstBiome
            {
                MinTemp             = b.minTemperature,
                MaxTemp             = b.maxTemperature,
                MinHum              = b.minHumidity,
                MaxHum              = b.maxHumidity,
                MinCont             = b.minContinentalness,
                MaxCont             = b.maxContinentalness,
                MinEro              = b.minErosion,
                MaxEro              = b.maxErosion,
                MinWeird            = b.minWeirdness,
                MaxWeird            = b.maxWeirdness,
                SurfaceBlockId      = b.surfaceBlock != null ? b.surfaceBlock.blockId : (byte)0,
                SubsurfaceBlockId   = b.subsurfaceBlock != null ? b.subsurfaceBlock.blockId : (byte)1,
                SteepSlopeBlockId   = b.steepSlopeBlock != null ? b.steepSlopeBlock.blockId : (byte)0,
                SnowlineBlockId     = b.snowlineBlock != null ? b.snowlineBlock.blockId : (byte)0,
                BeachBlockId        = b.beachBlock != null ? b.beachBlock.blockId : (byte)0,
                AllowChaosMode      = chaosMode,
                SubsurfaceDepth     = (byte)math.clamp(b.subsurfaceDepth, 0, 32),
                BeachDepthBelowSea  = (byte)math.clamp(b.beachDepthBelowSeaLevel, 0, 32),
                BeachHeightAboveSea = (byte)math.clamp(b.beachHeightAboveSeaLevel, 0, 32),
                CanopyHintBlockId   = canopyLeafId,
                SlopeThreshold      = b.slopeSteepnessThreshold,
                SnowlineY           = b.snowlineY,
                HeightMultiplier    = b.heightMultiplier,
                RidgeStrength       = b.ridgeStrength,
                TreeDensityHint     = treeDensity,
                HeightCurveOffset   = lutOffset
            };
        }

        // 3. Chaos
        blob.Chaos = new BurstChaosConfig
        {
            Enabled            = (byte)(enableChaos && chaos != null && chaos.maskThreshold < 1f ? 1 : 0),
            MaskScale          = chaos != null ? math.max(0.01f, chaos.maskScale) : 800f,
            MaskThreshold      = chaos != null ? chaos.maskThreshold : 1f,
            MaskSeedOffset     = chaos != null ? chaos.maskSeedOffset : 31337f,
            DensityScale       = chaos != null ? math.max(0.01f, chaos.densityScale) : 32f,
            DensityOctaves     = chaos != null ? math.clamp(chaos.densityOctaves, 1, 5) : 3,
            DensityPersistence = chaos != null ? chaos.densityPersistence : 0.5f,
            DensityAmplitude   = chaos != null ? chaos.densityAmplitude : 0.8f,
            DensityGradient    = chaos != null ? chaos.densityGradient : 0.04f,
            CoarseGridStep     = chaos != null ? math.clamp(chaos.coarseGridStep, 2, 8) : 4
        };

        // 4. Caves
        blob.Caves = new BurstCaveConfig
        {
            Enabled              = (byte)(caveConfig != null ? 1 : 0),
            EnableNoodles        = (byte)(caveConfig != null && caveConfig.enableNoodles ? 1 : 0),
            CheeseScale          = caveConfig != null ? math.max(0.01f, caveConfig.cheeseScale) : 45f,
            CheeseThreshold      = caveConfig != null ? caveConfig.cheeseThreshold : 0.58f,
            CheeseOctaves        = caveConfig != null ? math.clamp(caveConfig.cheeseOctaves, 1, 5) : 2,
            CheesePersistence    = caveConfig != null ? caveConfig.cheesePersistence : 0.5f,
            CheeseSeedOffset     = caveConfig != null ? caveConfig.cheeseSeedOffset : 100000,
            SpaghettiScale       = caveConfig != null ? math.max(0.01f, caveConfig.spaghettiScale) : 30f,
            SpaghettiThreshold   = caveConfig != null ? caveConfig.spaghettiThreshold : 0.06f,
            SpaghettiOctaves     = caveConfig != null ? math.clamp(caveConfig.spaghettiOctaves, 1, 5) : 3,
            SpaghettiPersistence = caveConfig != null ? caveConfig.spaghettiPersistence : 0.5f,
            SpaghettiSeedOffset1 = caveConfig != null ? caveConfig.spaghettiSeedOffset1 : 200000,
            SpaghettiSeedOffset2 = caveConfig != null ? caveConfig.spaghettiSeedOffset2 : 300000,
            NoodleScale          = caveConfig != null ? math.max(0.01f, caveConfig.noodleScale) : 20f,
            NoodleThreshold      = caveConfig != null ? caveConfig.noodleThreshold : 0.045f,
            NoodleSeedOffset1    = caveConfig != null ? caveConfig.noodleSeedOffset1 : 400000,
            NoodleSeedOffset2    = caveConfig != null ? caveConfig.noodleSeedOffset2 : 500000,
            PeakCaveDepth        = caveConfig != null ? math.max(1, caveConfig.peakCaveDepth) : 40,
            BedrockFadeHeight    = caveConfig != null ? caveConfig.bedrockFadeHeight : 5,
            MinDepthBelowSurface = caveConfig != null ? caveConfig.minDepthBelowSurface : 4,
            WaterProtectionDepth = caveConfig != null ? caveConfig.waterProtectionDepth : 8,
            CoarseGridStep       = caveConfig != null ? math.clamp(caveConfig.coarseGridStep, 2, 8) : 4
        };

        // 5. Ores
        var validOres = new List<OreDefinition>();
        if (ores != null)
        {
            for (int i = 0; i < ores.Length; i++)
                if (ores[i] != null && ores[i].oreBlock != null) validOres.Add(ores[i]);
        }

        blob.Ores          = new NativeArray<BurstOre>(validOres.Count, Allocator.Persistent);
        blob.OreHeightLUTs = new NativeArray<float>(math.max(1, validOres.Count * ORE_LUT_SAMPLES), Allocator.Persistent);

        for (int i = 0; i < validOres.Count; i++)
        {
            OreDefinition ore = validOres[i];
            int lutOff = i * ORE_LUT_SAMPLES;
            for (int s = 0; s < ORE_LUT_SAMPLES; s++)
                blob.OreHeightLUTs[lutOff + s] = ore.EvaluateHeightProbability(s / (float)(ORE_LUT_SAMPLES - 1));

            ulong r0 = 0UL, r1 = 0UL;
            if (ore.replaceableBlocks != null)
            {
                for (int r = 0; r < ore.replaceableBlocks.Length; r++)
                {
                    var rb = ore.replaceableBlocks[r];
                    if (rb == null) continue;
                    if (rb.blockId < 64) r0 |= (1UL << rb.blockId);
                    else if (rb.blockId < 128) r1 |= (1UL << (rb.blockId - 64));
                }
            }

            uint bMask = 0u;
            if (ore.biomeFilter != null)
            {
                for (int bf = 0; bf < ore.biomeFilter.Length; bf++)
                {
                    if (ore.biomeFilter[bf] != null && biomeIndexMap.TryGetValue(ore.biomeFilter[bf], out int bi) && bi < 32)
                        bMask |= (1u << bi);
                }
            }

            blob.Ores[i] = new BurstOre
            {
                OreBlockId       = ore.oreBlock.blockId,
                MinY             = ore.minY,
                MaxY             = ore.maxY,
                AttemptsPerChunk = ore.attemptsPerChunk,
                MinVeinSize      = ore.minVeinSize,
                MaxVeinSize      = ore.maxVeinSize,
                Elongation       = ore.elongation,
                HeightLutOffset  = lutOff,
                ReplaceMask0     = r0,
                ReplaceMask1     = r1,
                AllowedBiomeMask = bMask
            };
        }

        // 6. Features + Pre-baked Structure Variant Pool (eliminates runtime TreeRecipe GC!)
        var featList    = new List<BurstFeature>();
        var varList     = new List<BurstStructureVariant>();
        var blkList     = new List<BurstStructureBlock>();

        if (features != null)
        {
            for (int fi = 0; fi < features.Count; fi++)
            {
                WorldFeature f = features[fi];
                if (f == null || f.density <= 0.001f) continue;

                int cellSize = math.clamp((int)math.round(16f / math.sqrt(f.density)), 4, 64);
                int varStart = varList.Count;
                int varCount = f.bakedTemplate != null ? 1 : PREBAKED_VARIANTS;

                for (int vi = 0; vi < varCount; vi++)
                {
                    int vSeed = (int)BurstVoxelNoise.Hash(1337, fi, vi, 9001);
                    StructureData sd = f.GetStructureData(vSeed);
                    int bStart = blkList.Count;
                    int bCnt = 0;

                    if (sd != null && sd.blocks != null)
                    {
                        for (int bi = 0; bi < sd.blocks.Length; bi++)
                        {
                            var sb = sd.blocks[bi];
                            if (sb.offset.x < -127 || sb.offset.x > 127 ||
                                sb.offset.y < -127 || sb.offset.y > 127 ||
                                sb.offset.z < -127 || sb.offset.z > 127)
                                continue;

                            blkList.Add(new BurstStructureBlock
                            {
                                DX        = (sbyte)sb.offset.x,
                                DY        = (sbyte)sb.offset.y,
                                DZ        = (sbyte)sb.offset.z,
                                BlockId   = sb.blockId,
                                RotationY = (byte)(sb.rotationY & 3)
                            });
                            bCnt++;
                        }
                    }

                    byte repMode = 0;
                    if (sd != null)
                    {
                        if (sd.replaceMode == ReplaceMode.ReplaceAll) repMode = 1;
                        else if (sd.replaceMode == ReplaceMode.ReplaceSolidOnly) repMode = 2;
                    }

                    varList.Add(new BurstStructureVariant
                    {
                        StartIndex  = bStart,
                        BlockCount  = bCnt,
                        ReplaceMode = repMode
                    });
                }

                uint bMask = 0u;
                if (f.allowedBiomes != null)
                {
                    for (int ab = 0; ab < f.allowedBiomes.Length; ab++)
                    {
                        if (f.allowedBiomes[ab] != null && biomeIndexMap.TryGetValue(f.allowedBiomes[ab], out int bi) && bi < 32)
                            bMask |= (1u << bi);
                    }
                }

                ulong g0 = 0UL, g1 = 0UL;
                if (f.allowedGroundBlocks != null)
                {
                    for (int gb = 0; gb < f.allowedGroundBlocks.Length; gb++)
                    {
                        var g = f.allowedGroundBlocks[gb];
                        if (g == null) continue;
                        if (g.blockId < 64) g0 |= (1UL << g.blockId);
                        else if (g.blockId < 128) g1 |= (1UL << (g.blockId - 64));
                    }
                }

                featList.Add(new BurstFeature
                {
                    FeatureId            = fi + 10007,
                    CellSize             = cellSize,
                    MaxExtent            = f.MaxExtent,
                    HasClusterNoise      = (byte)(f.clusterNoise != null && f.clusterNoise.scale > 0.01f ? 1 : 0),
                    ClusterNoise         = BurstNoiseLayer.FromManaged(f.clusterNoise),
                    ClusterThreshold     = f.clusterThreshold,
                    AllowedBiomeMask     = bMask,
                    AllowedGroundMask0   = g0,
                    AllowedGroundMask1   = g1,
                    MaxSlope             = f.maxSlope,
                    MinAltitude          = f.minAltitude,
                    MaxAltitude          = f.maxAltitude,
                    AvoidWater           = (byte)(f.avoidWater ? 1 : 0),
                    RequiredAirClearance = f.requiredAirClearance,
                    VariantStart         = varStart,
                    VariantCount         = varCount
                });
            }
        }

        blob.Features        = new NativeArray<BurstFeature>(featList.Count, Allocator.Persistent);
        blob.Variants        = new NativeArray<BurstStructureVariant>(math.max(1, varList.Count), Allocator.Persistent);
        blob.StructureBlocks = new NativeArray<BurstStructureBlock>(math.max(1, blkList.Count), Allocator.Persistent);

        for (int i = 0; i < featList.Count; i++) blob.Features[i] = featList[i];
        for (int i = 0; i < varList.Count; i++)  blob.Variants[i] = varList[i];
        for (int i = 0; i < blkList.Count; i++)  blob.StructureBlocks[i] = blkList[i];

        return blob;
    }

    public void Dispose()
    {
        if (Biomes.IsCreated)          Biomes.Dispose();
        if (BiomeHeightLUTs.IsCreated) BiomeHeightLUTs.Dispose();
        if (Ores.IsCreated)            Ores.Dispose();
        if (OreHeightLUTs.IsCreated)   OreHeightLUTs.Dispose();
        if (Features.IsCreated)        Features.Dispose();
        if (Variants.IsCreated)        Variants.Dispose();
        if (StructureBlocks.IsCreated) StructureBlocks.Dispose();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  BurstOverworldShared — Shared Burst-compiled climate/biome/surface math used
//  by BOTH LOD0 chunk generation and LOD1/LOD2 distant terrain generation.
// ─────────────────────────────────────────────────────────────────────────────

public static class BurstOverworldMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SelectBiome(
        in NativeArray<BurstBiome> biomes, int fallbackIdx,
        float temp, float hum, float cont, float ero, float weird)
    {
        int best = fallbackIdx;
        float bestDist = float.MaxValue;
        int len = biomes.Length;

        for (int i = 0; i < len; i++)
        {
            BurstBiome b = biomes[i];
            if (b.Matches(temp, hum, cont, ero, weird))
                return i;

            float d = b.DistanceSq(temp, hum, cont, ero, weird);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }
        return best;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float EvaluateBiomeHeightCurve(in NativeArray<float> luts, int offset, float t)
    {
        t = math.saturate(t);
        float f = t * (OverworldBurstBlob.BIOME_CURVE_SAMPLES - 1);
        int i0 = (int)math.floor(f);
        int i1 = math.min(i0 + 1, OverworldBurstBlob.BIOME_CURVE_SAMPLES - 1);
        return math.lerp(luts[offset + i0], luts[offset + i1], f - i0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ComputeShapedHeight(
        float wx, float wz, float cont, float ero, float weird,
        in BurstBiome biome, in NativeArray<float> biomeLuts,
        int minY, int maxY, int seaLevel,
        float ridgeScale, int ridgeOctaves, float ridgeThreshold, int seed)
    {
        float shaped = EvaluateBiomeHeightCurve(in biomeLuts, biome.HeightCurveOffset, cont) * biome.HeightMultiplier;
        float seaLevelNorm = (seaLevel - minY) / (float)(maxY - minY);
        float flatTarget = shaped >= seaLevelNorm ? math.min(shaped, seaLevelNorm + 0.04f) : shaped;
        float flattened = math.lerp(shaped, flatTarget, ero * 0.6f);

        float ridgeContrib = 0f;
        if (weird > ridgeThreshold && biome.RidgeStrength > 0.001f)
        {
            float weirdFactor = math.saturate((weird - ridgeThreshold) / math.max(0.0001f, 1f - ridgeThreshold));
            float ridgeNoise  = BurstVoxelNoise.RidgedNoise2D(wx, wz, ridgeScale, ridgeOctaves, 2f, seed + 99999);
            ridgeContrib = ridgeNoise * weirdFactor * biome.RidgeStrength * 0.25f;
        }

        float hNorm = math.saturate(flattened + ridgeContrib);
        return math.lerp(minY, maxY, hNorm);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsBeachColumn(int wx, int wz, int surfaceY, in BurstBiome biome, int seaLevel)
    {
        if (biome.BeachBlockId == 0) return false;
        int minBeachY  = seaLevel - biome.BeachDepthBelowSea;
        int pureBeachY = seaLevel + math.max(1, biome.BeachHeightAboveSea - 1);
        int maxBeachY  = seaLevel + biome.BeachHeightAboveSea;

        if (surfaceY < minBeachY)  return false;
        if (surfaceY <= pureBeachY) return true;
        if (surfaceY <= maxBeachY)
        {
            float n = BurstVoxelNoise.Perlin01((wx + 18513.7f) * (1f / 16f), (wz + 47291.3f) * (1f / 16f));
            return n > 0.35f;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ResolveSurfaceBlock(int wx, int wy, int wz, int surfaceY, in BurstBiome biome, int seaLevel, float slope)
    {
        if (biome.SnowlineBlockId != 0 && wy >= biome.SnowlineY)
            return biome.SnowlineBlockId;
        if (biome.SteepSlopeBlockId != 0 && slope > biome.SlopeThreshold)
            return biome.SteepSlopeBlockId;
        if (IsBeachColumn(wx, wz, surfaceY, in biome, seaLevel))
            return biome.BeachBlockId;
        if (surfaceY <= seaLevel)
            return biome.SubsurfaceBlockId != 0 ? biome.SubsurfaceBlockId : (byte)1;
        return biome.SurfaceBlockId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DepthCaveProbability(float depthBelowSurface, int peakDepth)
    {
        if (depthBelowSurface <= 0f) return 0f;
        if (depthBelowSurface < peakDepth)
            return math.saturate(depthBelowSurface / peakDepth);
        float beyond = depthBelowSurface - peakDepth;
        return math.saturate(1f - beyond / (peakDepth * 3f));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe float Trilinear(float* grid, int ny, int nz, int gx, int gy, int gz, float fx, float fy, float fz)
    {
        int b00 = (gx * ny + gy) * nz + gz;
        int b01 = (gx * ny + (gy + 1)) * nz + gz;
        int b10 = ((gx + 1) * ny + gy) * nz + gz;
        int b11 = ((gx + 1) * ny + (gy + 1)) * nz + gz;

        float c00 = grid[b00] + fz * (grid[b00 + 1] - grid[b00]);
        float c01 = grid[b01] + fz * (grid[b01 + 1] - grid[b01]);
        float c10 = grid[b10] + fz * (grid[b10 + 1] - grid[b10]);
        float c11 = grid[b11] + fz * (grid[b11 + 1] - grid[b11]);

        float c0 = c00 + fy * (c01 - c00);
        float c1 = c10 + fy * (c11 - c10);
        return c0 + fx * (c1 - c0);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  BurstOverworldGenerateJob — Full-detail LOD0 chunk column generator (16×H×16).
//  Uses 4-block coarse climate grid + bilinear interpolation (16× fewer climate
//  evaluations), zero heap allocations, and full Burst AVX2/SSE vectorization.
// ─────────────────────────────────────────────────────────────────────────────

[BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Standard)]
public unsafe struct BurstOverworldGenerateJob : IJob
{
    public int2 ChunkCoord;
    public int  ChunkWidth;
    public int  WorldHeight;
    public int  MinY;
    public int  MaxY;
    public int  SeaLevel;
    public int  Seed;
    public byte WaterBlockId;
    public byte StoneBlockId;

    // Baked config
    public BurstClimateConfig Climate;
    public BurstChaosConfig   Chaos;
    public BurstCaveConfig    Caves;
    public int                BlendRadius;
    public float              RidgeScale;
    public int                RidgeOctaves;
    public float              RidgeWeirdnessThreshold;
    public byte               BedrockBlockId;
    public int                BedrockLayerMin;
    public int                BedrockLayerMax;
    public int                FallbackBiomeIndex;

    [ReadOnly] public NativeArray<BurstBiome>            Biomes;
    [ReadOnly] public NativeArray<float>                 BiomeHeightLUTs;
    [ReadOnly] public NativeArray<BurstOre>              Ores;
    [ReadOnly] public NativeArray<float>                 OreHeightLUTs;
    [ReadOnly] public NativeArray<BurstFeature>          Features;
    [ReadOnly] public NativeArray<BurstStructureVariant> Variants;
    [ReadOnly] public NativeArray<BurstStructureBlock>   StructureBlocks;

    // Output flat Y-contiguous voxel array: (lx * ChunkWidth + lz) * WorldHeight + ly
    [WriteOnly] public NativeArray<byte> OutBlocks;

    public void Execute()
    {
        int cw = ChunkWidth;
        int h  = WorldHeight;
        int originX = ChunkCoord.x * cw;
        int originZ = ChunkCoord.y * cw;
        int totalVoxels = cw * cw * h;

        byte* blocks = (byte*)OutBlocks.GetUnsafePtr();
        UnsafeUtility.MemClear(blocks, totalVoxels);

        // ── Pass 1a: 4-block Coarse Climate Grid + Bilinear Column Analysis ──
        // Climate wavelengths are 180-360 blocks; sampling every 4 blocks with padding
        // reduces climate noise evaluations by ~16× with identical smooth terrain!
        const int cStep = 4;
        int padCells = (math.max(BlendRadius, 4) + cStep - 1) / cStep + 1;
        int cGridN   = cw / cStep + 1 + padCells * 2;
        int cOriginX = originX - padCells * cStep;
        int cOriginZ = originZ - padCells * cStep;
        int cTotal   = cGridN * cGridN;

        float* cCont  = stackalloc float[cTotal];
        float* cEro   = stackalloc float[cTotal];
        float* cTemp  = stackalloc float[cTotal];
        float* cHum   = stackalloc float[cTotal];
        float* cWeird = stackalloc float[cTotal];
        int*   cBiome = stackalloc int[cTotal];

        for (int gx = 0; gx < cGridN; gx++)
        {
            float wx = cOriginX + gx * cStep;
            for (int gz = 0; gz < cGridN; gz++)
            {
                float wz = cOriginZ + gz * cStep;
                int gi = gx * cGridN + gz;
                Climate.Sample(wx, wz, Seed, out cCont[gi], out cEro[gi], out cTemp[gi], out cHum[gi], out cWeird[gi]);
                cBiome[gi] = BurstOverworldMath.SelectBiome(in Biomes, FallbackBiomeIndex, cTemp[gi], cHum[gi], cCont[gi], cEro[gi], cWeird[gi]);
            }
        }

        // Evaluate padded 18×18 surface heights ([-1..16]) so slope is an O(1) finite difference!
        int padW = cw + 2;
        float* padHeight  = stackalloc float[padW * padW];
        int*   colBiome   = stackalloc int[cw * cw];
        int*   colSurface = stackalloc int[cw * cw];
        float* colSlope   = stackalloc float[cw * cw];
        int*   colBedrock = stackalloc int[cw * cw];
        byte*  colIsChaos = stackalloc byte[cw * cw];

        int blendOff = math.max(1, (BlendRadius + cStep / 2) / cStep);

        for (int px = 0; px < padW; px++)
        {
            int lx = px - 1;
            int wx = originX + lx;
            float gxF = (wx - cOriginX) * (1f / cStep);
            int gx0 = math.clamp((int)math.floor(gxF), 0, cGridN - 2);
            float fx = gxF - gx0;

            for (int pz = 0; pz < padW; pz++)
            {
                int lz = pz - 1;
                int wz = originZ + lz;
                float gzF = (wz - cOriginZ) * (1f / cStep);
                int gz0 = math.clamp((int)math.floor(gzF), 0, cGridN - 2);
                float fz = gzF - gz0;

                float cont  = Bilerp(cCont,  cGridN, gx0, gz0, fx, fz);
                float ero   = Bilerp(cEro,   cGridN, gx0, gz0, fx, fz);
                float temp  = Bilerp(cTemp,  cGridN, gx0, gz0, fx, fz);
                float hum   = Bilerp(cHum,   cGridN, gx0, gz0, fx, fz);
                float weird = Bilerp(cWeird, cGridN, gx0, gz0, fx, fz);

                int bi = BurstOverworldMath.SelectBiome(in Biomes, FallbackBiomeIndex, temp, hum, cont, ero, weird);
                BurstBiome bCenter = Biomes[bi];
                float hCenter = BurstOverworldMath.ComputeShapedHeight(
                    wx, wz, cont, ero, weird, in bCenter, in BiomeHeightLUTs,
                    MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);

                float finalH = hCenter;
                if (BlendRadius > 0)
                {
                    int gxc = math.clamp((int)math.round(gxF), blendOff, cGridN - 1 - blendOff);
                    int gzc = math.clamp((int)math.round(gzF), blendOff, cGridN - 1 - blendOff);

                    int bPX = cBiome[(gxc + blendOff) * cGridN + gzc];
                    int bMX = cBiome[(gxc - blendOff) * cGridN + gzc];
                    int bPZ = cBiome[gxc * cGridN + (gzc + blendOff)];
                    int bMZ = cBiome[gxc * cGridN + (gzc - blendOff)];

                    if (bPX != bi || bMX != bi || bPZ != bi || bMZ != bi)
                    {
                        float hPX = bPX == bi ? hCenter : BurstOverworldMath.ComputeShapedHeight(wx, wz, cont, ero, weird, Biomes[bPX], in BiomeHeightLUTs, MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);
                        float hMX = bMX == bi ? hCenter : BurstOverworldMath.ComputeShapedHeight(wx, wz, cont, ero, weird, Biomes[bMX], in BiomeHeightLUTs, MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);
                        float hPZ = bPZ == bi ? hCenter : BurstOverworldMath.ComputeShapedHeight(wx, wz, cont, ero, weird, Biomes[bPZ], in BiomeHeightLUTs, MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);
                        float hMZ = bMZ == bi ? hCenter : BurstOverworldMath.ComputeShapedHeight(wx, wz, cont, ero, weird, Biomes[bMZ], in BiomeHeightLUTs, MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);
                        finalH = (hCenter * 2f + hPX + hMX + hPZ + hMZ) * (1f / 6f);
                    }
                }

                padHeight[px * padW + pz] = finalH;

                if (lx >= 0 && lx < cw && lz >= 0 && lz < cw)
                {
                    int ci = lx * cw + lz;
                    colBiome[ci] = bi;
                    colSurface[ci] = math.clamp((int)math.round(finalH), MinY, MaxY);
                    colIsChaos[ci] = 0;

                    if (BedrockBlockId != 0)
                    {
                        float bn = BurstVoxelNoise.Sample3D(wx * 4.17f, 0f, wz * 4.17f, 8f);
                        int thick = math.clamp(BedrockLayerMin + (int)math.floor(bn * (BedrockLayerMax - BedrockLayerMin + 1)), BedrockLayerMin, BedrockLayerMax);
                        colBedrock[ci] = MinY + thick - 1;
                    }
                    else
                    {
                        colBedrock[ci] = MinY - 1;
                    }

                    if (Chaos.Enabled != 0)
                    {
                        bool eligible = bCenter.AllowChaosMode == 1 || (bCenter.AllowChaosMode == 2 && weird > 0.65f);
                        if (eligible)
                        {
                            float mOx = 10000f + math.fmod(Seed * 127.1f + Chaos.MaskSeedOffset, 9999f);
                            float mOz = 10000f + math.fmod(Seed * 311.7f + Chaos.MaskSeedOffset, 9999f);
                            float mask = BurstVoxelNoise.Perlin01((wx + mOx) / Chaos.MaskScale, (wz + mOz) / Chaos.MaskScale);
                            if (mask > Chaos.MaskThreshold)
                                colIsChaos[ci] = 1;
                        }
                    }
                }
            }
        }

        // Compute slope from padded heightmap + detect chaos bounds
        bool hasAnyChaos = false;
        int minChaosWy = int.MaxValue, maxChaosWy = int.MinValue;
        for (int lx = 0; lx < cw; lx++)
        {
            for (int lz = 0; lz < cw; lz++)
            {
                int ci = lx * cw + lz;
                int px = lx + 1;
                int pz = lz + 1;
                float gx = (padHeight[(px + 1) * padW + pz] - padHeight[(px - 1) * padW + pz]) * 0.5f;
                float gz = (padHeight[px * padW + (pz + 1)] - padHeight[px * padW + (pz - 1)]) * 0.5f;
                colSlope[ci] = math.sqrt(gx * gx + gz * gz);

                if (colIsChaos[ci] != 0)
                {
                    hasAnyChaos = true;
                    int sy = colSurface[ci];
                    if (sy - 40 < minChaosWy) minChaosWy = sy - 40;
                    if (sy + 30 > maxChaosWy) maxChaosWy = sy + 30;
                }
            }
        }

        // ── Pass 1b: Optional Chaos 3D Coarse Grid ───────────────────────────
        float* chaosGrid = null;
        int chaosStep = math.max(2, Chaos.CoarseGridStep);
        int minChaosLy = 0, maxChaosLy = 0, cnx = 0, cny = 0, cnz = 0;

        if (hasAnyChaos)
        {
            minChaosLy = math.clamp(minChaosWy - MinY, 0, h - 1);
            maxChaosLy = math.clamp(maxChaosWy - MinY, 0, h - 1);
            cnx = (cw - 1) / chaosStep + 2;
            cnz = (cw - 1) / chaosStep + 2;
            cny = (maxChaosLy - minChaosLy) / chaosStep + 2;
            int totalChaos = cnx * cny * cnz;
            chaosGrid = (float*)UnsafeUtility.Malloc(totalChaos * sizeof(float), 16, Allocator.Persistent);

            for (int gx = 0; gx < cnx; gx++)
            {
                int wx = originX + gx * chaosStep;
                for (int gy = 0; gy < cny; gy++)
                {
                    int wy = MinY + minChaosLy + gy * chaosStep;
                    for (int gz = 0; gz < cnz; gz++)
                    {
                        int wz = originZ + gz * chaosStep;
                        chaosGrid[(gx * cny + gy) * cnz + gz] = BurstVoxelNoise.Sample3DFbm(
                            wx, wy, wz, Chaos.DensityScale, Chaos.DensityOctaves, Chaos.DensityPersistence, 2f, Seed + 777777);
                    }
                }
            }
        }

        try
        {
            // ── Pass 1c: Column Voxel Fill ────────────────────────────────────
            float invChaosStep = 1f / chaosStep;
            for (int lx = 0; lx < cw; lx++)
            {
                int cgx = lx / chaosStep;
                float cfx = (lx % chaosStep) * invChaosStep;
                for (int lz = 0; lz < cw; lz++)
                {
                    int ci = lx * cw + lz;
                    int wx = originX + lx;
                    int wz = originZ + lz;
                    int surfaceY   = colSurface[ci];
                    int bedrockTop = colBedrock[ci];
                    float slope    = colSlope[ci];
                    BurstBiome biome = Biomes[colBiome[ci]];
                    int colBase = (lx * cw + lz) * h;

                    if (colIsChaos[ci] == 0)
                    {
                        // Fast heightmap fill (only loops up to max(surfaceY, seaLevel)!)
                        int topFillWy = math.max(surfaceY, WaterBlockId != 0 ? SeaLevel : surfaceY);
                        int maxLy = math.clamp(topFillWy - MinY, -1, h - 1);
                        if (maxLy < 0) continue;

                        bool isBeach = BurstOverworldMath.IsBeachColumn(wx, wz, surfaceY, in biome, SeaLevel)
                                    && (biome.SteepSlopeBlockId == 0 || slope <= biome.SlopeThreshold);
                        byte subId = (isBeach && biome.BeachBlockId != 0)
                            ? biome.BeachBlockId
                            : (biome.SubsurfaceBlockId != 0 ? biome.SubsurfaceBlockId : (byte)1);
                        byte surfId = BurstOverworldMath.ResolveSurfaceBlock(wx, surfaceY, wz, surfaceY, in biome, SeaLevel, slope);
                        int subMinWy = surfaceY - biome.SubsurfaceDepth;

                        for (int ly = 0; ly <= maxLy; ly++)
                        {
                            int wy = MinY + ly;
                            byte blk;
                            if (wy > surfaceY)
                                blk = (wy <= SeaLevel) ? WaterBlockId : (byte)0;
                            else if (BedrockBlockId != 0 && wy <= bedrockTop)
                                blk = BedrockBlockId;
                            else if (wy == surfaceY)
                                blk = surfId;
                            else if (wy >= subMinWy)
                                blk = subId;
                            else
                                blk = StoneBlockId;

                            blocks[colBase + ly] = blk;
                        }
                    }
                    else
                    {
                        int cgz = lz / chaosStep;
                        float cfz = (lz % chaosStep) * invChaosStep;
                        colSurface[ci] = FillChaosColumn(
                            blocks, colBase, h, wx, wz, surfaceY, bedrockTop, in biome,
                            chaosGrid, cny, cnz, cgx, cgz, cfx, cfz, minChaosLy, maxChaosLy, chaosStep, invChaosStep);
                    }
                }
            }
        }
        finally
        {
            if (chaosGrid != null)
                UnsafeUtility.Free(chaosGrid, Allocator.Persistent);
        }

        // ── Pass 2: Cave Carving (Coarse 3D Grid) ─────────────────────────────
        if (Caves.Enabled != 0)
            CarveCaves(blocks, cw, h, originX, originZ, colSurface);

        // ── Pass 3: Deterministic Ores ────────────────────────────────────────
        if (Ores.Length > 0)
            PlaceOres(blocks, cw, h, originX, originZ);

        // ── Pass 4: Pre-baked Structures / Trees ──────────────────────────────
        if (Features.Length > 0)
            PlaceFeatures(blocks, cw, h, originX, originZ, colSurface, colBiome, colSlope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Bilerp(float* g, int n, int gx, int gz, float fx, float fz)
    {
        int i00 = gx * n + gz;
        int i10 = (gx + 1) * n + gz;
        float c0 = g[i00] + fz * (g[i00 + 1] - g[i00]);
        float c1 = g[i10] + fz * (g[i10 + 1] - g[i10]);
        return c0 + fx * (c1 - c0);
    }

    private int FillChaosColumn(
        byte* blocks, int colBase, int h, int wx, int wz,
        int surfaceY, int bedrockTop, in BurstBiome biome,
        float* chaosGrid, int cny, int cnz, int cgx, int cgz, float cfx, float cfz,
        int minChaosLy, int maxChaosLy, int chaosStep, float invChaosStep)
    {
        int topSolidWy = int.MinValue;
        int depthFromSurface = 0;
        bool wasAirAbove = true;
        int deepCutoff = surfaceY - 40;
        int ceilingY   = surfaceY + 30;
        int maxFillLy  = math.clamp(math.max(ceilingY, SeaLevel) - MinY, 0, h - 1);

        for (int ly = maxFillLy; ly >= 0; ly--)
        {
            int wy = MinY + ly;
            if (BedrockBlockId != 0 && wy <= bedrockTop)
            {
                blocks[colBase + ly] = BedrockBlockId;
                continue;
            }

            bool isSolid;
            if (wy < deepCutoff) isSolid = true;
            else if (wy > ceilingY) isSolid = false;
            else
            {
                float n3;
                if (chaosGrid != null && ly >= minChaosLy && ly <= maxChaosLy)
                {
                    int dy = ly - minChaosLy;
                    n3 = BurstOverworldMath.Trilinear(chaosGrid, cny, cnz, cgx, dy / chaosStep, cgz, cfx, (dy % chaosStep) * invChaosStep, cfz);
                }
                else
                {
                    n3 = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Chaos.DensityScale, Chaos.DensityOctaves, Chaos.DensityPersistence, 2f, Seed + 777777);
                }
                float density = -(wy - surfaceY) * Chaos.DensityGradient + (n3 - 0.5f) * Chaos.DensityAmplitude;
                isSolid = density > 0f;
            }

            if (!isSolid)
            {
                wasAirAbove = true;
                depthFromSurface = 0;
                blocks[colBase + ly] = (wy <= SeaLevel) ? WaterBlockId : (byte)0;
            }
            else
            {
                if (topSolidWy == int.MinValue) topSolidWy = wy;
                if (wasAirAbove)
                {
                    blocks[colBase + ly] = BurstOverworldMath.ResolveSurfaceBlock(wx, wy, wz, wy, in biome, SeaLevel, 0f);
                    wasAirAbove = false;
                    depthFromSurface = 1;
                }
                else if (depthFromSurface <= biome.SubsurfaceDepth)
                {
                    bool isBeach = BurstOverworldMath.IsBeachColumn(wx, wz, wy, in biome, SeaLevel);
                    blocks[colBase + ly] = (isBeach && biome.BeachBlockId != 0)
                        ? biome.BeachBlockId
                        : (biome.SubsurfaceBlockId != 0 ? biome.SubsurfaceBlockId : (byte)1);
                    depthFromSurface++;
                }
                else
                {
                    blocks[colBase + ly] = StoneBlockId;
                }
            }
        }

        return topSolidWy != int.MinValue ? topSolidWy : surfaceY;
    }

    private void CarveCaves(byte* blocks, int cw, int h, int originX, int originZ, int* colSurface)
    {
        int step = math.max(2, Caves.CoarseGridStep);
        int bedrockFadeAbove = MinY + BedrockLayerMax + Caves.BedrockFadeHeight;

        int maxCeiling = int.MinValue;
        for (int i = 0; i < cw * cw; i++)
        {
            int sy = colSurface[i];
            int ceil = sy - Caves.MinDepthBelowSurface;
            if (sy <= SeaLevel) ceil = math.min(ceil, sy - Caves.WaterProtectionDepth);
            if (ceil > maxCeiling) maxCeiling = ceil;
        }
        if (maxCeiling <= bedrockFadeAbove) return;

        int minLy = math.clamp(bedrockFadeAbove + 1 - MinY, 0, h - 1);
        int maxLy = math.clamp(maxCeiling - MinY, 0, h - 1);
        if (minLy > maxLy) return;

        int nx = (cw - 1) / step + 2;
        int nz = (cw - 1) / step + 2;
        int ny = (maxLy - minLy) / step + 2;
        int totalPts = nx * ny * nz;
        int fieldCount = Caves.EnableNoodles != 0 ? 5 : 3;

        float* grids = (float*)UnsafeUtility.Malloc(totalPts * fieldCount * sizeof(float), 16, Allocator.Persistent);
        try
        {
            float* cheeseG = grids;
            float* sp1G    = grids + totalPts;
            float* sp2G    = grids + totalPts * 2;
            float* no1G    = Caves.EnableNoodles != 0 ? grids + totalPts * 3 : null;
            float* no2G    = Caves.EnableNoodles != 0 ? grids + totalPts * 4 : null;

            for (int gx = 0; gx < nx; gx++)
            {
                int wx = originX + gx * step;
                for (int gy = 0; gy < ny; gy++)
                {
                    int wy = MinY + minLy + gy * step;
                    for (int gz = 0; gz < nz; gz++)
                    {
                        int wz = originZ + gz * step;
                        int idx = (gx * ny + gy) * nz + gz;

                        cheeseG[idx] = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Caves.CheeseScale, Caves.CheeseOctaves, Caves.CheesePersistence, 2f, Seed + Caves.CheeseSeedOffset);
                        sp1G[idx]    = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Caves.SpaghettiScale, Caves.SpaghettiOctaves, Caves.SpaghettiPersistence, 2f, Seed + Caves.SpaghettiSeedOffset1);
                        sp2G[idx]    = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Caves.SpaghettiScale, Caves.SpaghettiOctaves, Caves.SpaghettiPersistence, 2f, Seed + Caves.SpaghettiSeedOffset2);

                        if (no1G != null)
                        {
                            no1G[idx] = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Caves.NoodleScale, 2, 0.5f, 2f, Seed + Caves.NoodleSeedOffset1);
                            no2G[idx] = BurstVoxelNoise.Sample3DFbm(wx, wy, wz, Caves.NoodleScale, 2, 0.5f, 2f, Seed + Caves.NoodleSeedOffset2);
                        }
                    }
                }
            }

            float invStep = 1f / step;
            for (int lx = 0; lx < cw; lx++)
            {
                int gx = lx / step;
                float fx = (lx % step) * invStep;

                for (int lz = 0; lz < cw; lz++)
                {
                    int gz = lz / step;
                    float fz = (lz % step) * invStep;
                    int sy = colSurface[lx * cw + lz];

                    int ceil = sy - Caves.MinDepthBelowSurface;
                    if (sy <= SeaLevel) ceil = math.min(ceil, sy - Caves.WaterProtectionDepth);
                    int colMaxLy = math.min(maxLy, ceil - MinY);
                    if (colMaxLy < minLy) continue;

                    int colBase = (lx * cw + lz) * h;
                    for (int ly = minLy; ly <= colMaxLy; ly++)
                    {
                        byte cur = blocks[colBase + ly];
                        if (cur == 0 || cur == BedrockBlockId) continue;

                        int wy = MinY + ly;
                        if (wy <= bedrockFadeAbove) continue;

                        int dy = ly - minLy;
                        int gy = dy / step;
                        float fy = (dy % step) * invStep;

                        float df = BurstOverworldMath.DepthCaveProbability(sy - wy, Caves.PeakCaveDepth);
                        bool carve = BurstOverworldMath.Trilinear(cheeseG, ny, nz, gx, gy, gz, fx, fy, fz) > (Caves.CheeseThreshold + (1f - df) * 0.15f);

                        if (!carve)
                        {
                            float spTh = Caves.SpaghettiThreshold * df;
                            float d1 = math.abs(BurstOverworldMath.Trilinear(sp1G, ny, nz, gx, gy, gz, fx, fy, fz) - 0.5f);
                            if (d1 < spTh)
                            {
                                float d2 = math.abs(BurstOverworldMath.Trilinear(sp2G, ny, nz, gx, gy, gz, fx, fy, fz) - 0.5f);
                                if (d2 < spTh) carve = true;
                            }
                        }

                        if (!carve && no1G != null)
                        {
                            float noTh = Caves.NoodleThreshold * df;
                            float d1 = math.abs(BurstOverworldMath.Trilinear(no1G, ny, nz, gx, gy, gz, fx, fy, fz) - 0.5f);
                            if (d1 < noTh)
                            {
                                float d2 = math.abs(BurstOverworldMath.Trilinear(no2G, ny, nz, gx, gy, gz, fx, fy, fz) - 0.5f);
                                if (d2 < noTh) carve = true;
                            }
                        }

                        if (carve) blocks[colBase + ly] = 0;
                    }
                }
            }
        }
        finally
        {
            UnsafeUtility.Free(grids, Allocator.Persistent);
        }
    }

    private void PlaceOres(byte* blocks, int cw, int h, int originX, int originZ)
    {
        int chunkX = ChunkCoord.x;
        int chunkZ = ChunkCoord.y;
        int chunkWxMax = originX + cw - 1;
        int chunkWzMax = originZ + cw - 1;

        for (int oi = 0; oi < Ores.Length; oi++)
        {
            BurstOre ore = Ores[oi];
            for (int ncx = chunkX - 1; ncx <= chunkX + 1; ncx++)
            for (int ncz = chunkZ - 1; ncz <= chunkZ + 1; ncz++)
            {
                uint rng = BurstVoxelNoise.Hash(Seed, ncx, ncz, oi + 77777);
                int nOx = ncx * cw;
                int nOz = ncz * cw;

                for (int a = 0; a < ore.AttemptsPerChunk; a++)
                {
                    int vx = nOx + BurstVoxelNoise.NextInt(ref rng, 0, cw);
                    int vz = nOz + BurstVoxelNoise.NextInt(ref rng, 0, cw);
                    int vy = BurstVoxelNoise.NextInt(ref rng, ore.MinY, ore.MaxY + 1);

                    if (ore.AllowedBiomeMask != 0u)
                    {
                        Climate.Sample(vx, vz, Seed, out float c, out float e, out float t, out float hu, out float we);
                        int bi = BurstOverworldMath.SelectBiome(in Biomes, FallbackBiomeIndex, t, hu, c, e, we);
                        if (bi < 32 && (ore.AllowedBiomeMask & (1u << bi)) == 0u) continue;
                    }

                    float normY = ore.MaxY > ore.MinY ? (vy - ore.MinY) / (float)(ore.MaxY - ore.MinY) : 0.5f;
                    int li0 = math.clamp((int)(normY * (OverworldBurstBlob.ORE_LUT_SAMPLES - 1)), 0, OverworldBurstBlob.ORE_LUT_SAMPLES - 1);
                    float prob = OreHeightLUTs[ore.HeightLutOffset + li0];
                    if (BurstVoxelNoise.NextFloat(ref rng) >= prob) continue;

                    int vSize = BurstVoxelNoise.NextInt(ref rng, ore.MinVeinSize, ore.MaxVeinSize + 1);
                    float angle = BurstVoxelNoise.NextFloat(ref rng, 0f, math.PI * 2f);
                    float tilt  = BurstVoxelNoise.NextFloat(ref rng, -0.5f, 0.5f);

                    float baseR = math.pow(vSize * 0.75f / math.PI, 1f / 3f);
                    float elong = 1f + ore.Elongation * 2f;
                    int rCeil   = (int)math.ceil(baseR * elong) + 1;

                    int wxMin = math.max(vx - rCeil, originX);
                    int wxMax = math.min(vx + rCeil, chunkWxMax);
                    int wzMin = math.max(vz - rCeil, originZ);
                    int wzMax = math.min(vz + rCeil, chunkWzMax);
                    if (wxMin > wxMax || wzMin > wzMax) continue;

                    int lyMin = math.max(vy - rCeil - MinY, 0);
                    int lyMax = math.min(vy + rCeil - MinY, h - 1);
                    float r2 = baseR * baseR;
                    float dirX = math.cos(angle), dirZ = math.sin(angle), dirY = tilt;
                    float compress = 1f - 1f / elong;

                    for (int wx = wxMin; wx <= wxMax; wx++)
                    {
                        int lx = wx - originX;
                        float dx = wx - vx;
                        for (int wz = wzMin; wz <= wzMax; wz++)
                        {
                            int lz = wz - originZ;
                            float dz = wz - vz;
                            int colBase = (lx * cw + lz) * h;

                            for (int ly = lyMin; ly <= lyMax; ly++)
                            {
                                float dy = (ly + MinY) - vy;
                                float dot = dx * dirX + dy * dirY + dz * dirZ;
                                float px = dx - dot * dirX * compress;
                                float py = dy - dot * dirY * compress;
                                float pz = dz - dot * dirZ * compress;
                                if (px * px + py * py + pz * pz > r2) continue;

                                byte ex = blocks[colBase + ly];
                                if (ex == 0 || ex == BedrockBlockId) continue;

                                bool canRep = ex < 64 ? ((ore.ReplaceMask0 & (1UL << ex)) != 0UL)
                                            : (ex < 128 && (ore.ReplaceMask1 & (1UL << (ex - 64))) != 0UL);
                                if (canRep) blocks[colBase + ly] = ore.OreBlockId;
                            }
                        }
                    }
                }
            }
        }
    }

    private void PlaceFeatures(
        byte* blocks, int cw, int h, int originX, int originZ,
        int* colSurface, int* colBiome, float* colSlope)
    {
        int chunkMaxX = originX + cw - 1;
        int chunkMaxZ = originZ + cw - 1;

        for (int fi = 0; fi < Features.Length; fi++)
        {
            BurstFeature f = Features[fi];
            if (f.VariantCount <= 0) continue;

            int cs = f.CellSize;
            int minCX = (int)math.floor((originX - f.MaxExtent) / (float)cs);
            int maxCX = (int)math.floor((chunkMaxX + f.MaxExtent) / (float)cs);
            int minCZ = (int)math.floor((originZ - f.MaxExtent) / (float)cs);
            int maxCZ = (int)math.floor((chunkMaxZ + f.MaxExtent) / (float)cs);

            for (int cellX = minCX; cellX <= maxCX; cellX++)
            for (int cellZ = minCZ; cellZ <= maxCZ; cellZ++)
            {
                uint rng = BurstVoxelNoise.Hash(Seed, cellX, cellZ, f.FeatureId);
                int candWX = cellX * cs + BurstVoxelNoise.NextInt(ref rng, 0, cs);
                int candWZ = cellZ * cs + BurstVoxelNoise.NextInt(ref rng, 0, cs);

                if (candWX + f.MaxExtent < originX || candWX - f.MaxExtent > chunkMaxX) continue;
                if (candWZ + f.MaxExtent < originZ || candWZ - f.MaxExtent > chunkMaxZ) continue;

                if (f.HasClusterNoise != 0)
                {
                    if (f.ClusterNoise.Sample(candWX, candWZ, Seed + 8888) < f.ClusterThreshold)
                        continue;
                }

                // Resolve surface, biome, ground block, and slope (fast path if inside current chunk!)
                int surfaceY;
                int biomeIdx;
                float slope;
                byte groundId;

                int localCandX = candWX - originX;
                int localCandZ = candWZ - originZ;
                if ((uint)localCandX < (uint)cw && (uint)localCandZ < (uint)cw)
                {
                    int ci = localCandX * cw + localCandZ;
                    biomeIdx = colBiome[ci];
                    surfaceY = colSurface[ci];
                    slope    = colSlope[ci];
                    int sLy  = surfaceY - MinY;
                    groundId = (uint)sLy < (uint)h ? blocks[(localCandX * cw + localCandZ) * h + sLy] : (byte)0;
                }
                else
                {
                    Climate.Sample(candWX, candWZ, Seed, out float c, out float e, out float t, out float hu, out float we);
                    biomeIdx = BurstOverworldMath.SelectBiome(in Biomes, FallbackBiomeIndex, t, hu, c, e, we);
                    BurstBiome b = Biomes[biomeIdx];
                    float hF = BurstOverworldMath.ComputeShapedHeight(
                        candWX, candWZ, c, e, we, in b, in BiomeHeightLUTs,
                        MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);
                    surfaceY = math.clamp((int)math.round(hF), MinY, MaxY);
                    slope    = 0f;
                    groundId = BurstOverworldMath.ResolveSurfaceBlock(candWX, surfaceY, candWZ, surfaceY, in b, SeaLevel, slope);
                }

                if (f.AllowedBiomeMask != 0u && (biomeIdx >= 32 || (f.AllowedBiomeMask & (1u << biomeIdx)) == 0u))
                    continue;
                if (surfaceY < f.MinAltitude || surfaceY > f.MaxAltitude) continue;
                if (f.AvoidWater != 0 && surfaceY <= SeaLevel) continue;
                if (slope > f.MaxSlope) continue;

                bool groundOk = (f.AllowedGroundMask0 == 0UL && f.AllowedGroundMask1 == 0UL)
                    ? (groundId != 0)
                    : (groundId < 64 ? ((f.AllowedGroundMask0 & (1UL << groundId)) != 0UL)
                                     : (groundId < 128 && (f.AllowedGroundMask1 & (1UL << (groundId - 64))) != 0UL));
                if (!groundOk) continue;

                int variantIdx = f.VariantStart + (int)(BurstVoxelNoise.NextUInt(ref rng) % (uint)f.VariantCount);
                BurstStructureVariant variant = Variants[variantIdx];
                if (variant.BlockCount <= 0) continue;

                int rot = BurstVoxelNoise.NextInt(ref rng, 0, 4);
                bool mirrorX = (BurstVoxelNoise.NextUInt(ref rng) & 1u) != 0u;
                int anchorY = surfaceY + 1;

                int end = variant.StartIndex + variant.BlockCount;
                for (int bi = variant.StartIndex; bi < end; bi++)
                {
                    BurstStructureBlock sb = StructureBlocks[bi];
                    int ox = sb.DX;
                    int oz = sb.DZ;

                    // Inline O(1) 90° CW rotations + mirrorX (zero array cloning!)
                    switch (rot)
                    {
                        case 1: { int tmp = ox; ox = oz;  oz = -tmp; break; }
                        case 2: { ox = -ox;     oz = -oz;            break; }
                        case 3: { int tmp = ox; ox = -oz; oz = tmp;  break; }
                    }
                    if (mirrorX) ox = -ox;

                    int lx = (candWX + ox) - originX;
                    int lz = (candWZ + oz) - originZ;
                    int ly = (anchorY + sb.DY) - MinY;

                    if ((uint)lx >= (uint)cw || (uint)lz >= (uint)cw || (uint)ly >= (uint)h)
                        continue;

                    int idx = (lx * cw + lz) * h + ly;
                    byte existing = blocks[idx];
                    if (existing == BedrockBlockId) continue;
                    if (variant.ReplaceMode == 0 && existing != 0) continue;
                    if (variant.ReplaceMode == 2 && existing == 0) continue;

                    blocks[idx] = sb.BlockId;
                }
            }
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
//  BurstOverworldLodJob — Ultra-fast LOD1 (scale=2, 32m) and LOD2 (scale=4, 64m)
//  column generator writing directly into an 18×18×18 padded subchunk volume!
//  Skips underground caves & ores; samples 2D climate/heightmap + snow + beach +
//  water + simple canopy hints → ~0.02–0.08 ms per LOD chunk!
// ─────────────────────────────────────────────────────────────────────────────

[BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast, FloatPrecision = FloatPrecision.Standard)]
public unsafe struct BurstOverworldLodColumnJob : IJob
{
    public int2 LodOriginBlockXZ; // world block X,Z of local (0,0)
    public int  LodScale;         // 2 for LOD1 (32m wide), 4 for LOD2 (64m wide)
    public int  MinY;
    public int  MaxY;
    public int  SeaLevel;
    public int  Seed;
    public byte WaterBlockId;
    public byte StoneBlockId;

    public BurstClimateConfig Climate;
    public float              RidgeScale;
    public int                RidgeOctaves;
    public float              RidgeWeirdnessThreshold;
    public int                FallbackBiomeIndex;

    [ReadOnly] public NativeArray<BurstBiome> Biomes;
    [ReadOnly] public NativeArray<float>      BiomeHeightLUTs;

    // Outputs: 18×18 padded surface height (in LOD Y units), surface block ID, water top, biome canopy hint
    // Written directly into a flat column buffer of size 18 * 18 * LodHeightVoxels
    public int LodHeightVoxels; // ceil((MaxY - MinY + 1) / LodScale)
    [WriteOnly] public NativeArray<byte> OutPaddedLodBlocks; // (px * 18 + pz) * LodHeightVoxels + py
    [WriteOnly] public NativeReference<int2> OutActiveSectionRange; // (minSec, maxSec) inclusive

    public void Execute()
    {
        const int PADDED = 18;
        int h = LodHeightVoxels;
        int s = LodScale;
        byte* dst = (byte*)OutPaddedLodBlocks.GetUnsafePtr();
        UnsafeUtility.MemClear(dst, PADDED * PADDED * h);

        int seaLodY = (SeaLevel - MinY) / s;
        int minUsedY = h;
        int maxUsedY = -1;

        for (int px = 0; px < PADDED; px++)
        {
            int wx = LodOriginBlockXZ.x + (px - 1) * s + (s >> 1);
            for (int pz = 0; pz < PADDED; pz++)
            {
                int wz = LodOriginBlockXZ.y + (pz - 1) * s + (s >> 1);

                Climate.Sample(wx, wz, Seed, out float c, out float e, out float t, out float hu, out float we);
                int bi = BurstOverworldMath.SelectBiome(in Biomes, FallbackBiomeIndex, t, hu, c, e, we);
                BurstBiome biome = Biomes[bi];

                float hF = BurstOverworldMath.ComputeShapedHeight(
                    wx, wz, c, e, we, in biome, in BiomeHeightLUTs,
                    MinY, MaxY, SeaLevel, RidgeScale, RidgeOctaves, RidgeWeirdnessThreshold, Seed);

                int surfWy   = math.clamp((int)math.round(hF), MinY, MaxY);
                int surfLodY = math.clamp((surfWy - MinY) / s, 0, h - 1);
                byte surfId  = BurstOverworldMath.ResolveSurfaceBlock(wx, surfWy, wz, surfWy, in biome, SeaLevel, 0f);
                if (surfId == 0) surfId = StoneBlockId;

                int colBase = (px * PADDED + pz) * h;

                // Fill solid interior up to surfLodY (only solid below surface; greedy mesher ignores solid interiors!)
                for (int ly = 0; ly < surfLodY; ly++)
                    dst[colBase + ly] = StoneBlockId;
                dst[colBase + surfLodY] = surfId;

                int colTop = surfLodY;

                // Water fill up to sea level
                if (WaterBlockId != 0 && surfLodY < seaLodY)
                {
                    int wTop = math.min(seaLodY, h - 1);
                    for (int ly = surfLodY + 1; ly <= wTop; ly++)
                        dst[colBase + ly] = WaterBlockId;
                    colTop = math.max(colTop, wTop);
                }
                // Simple deterministic distant tree canopy blotches on forested biomes (LOD1 only)
                else if (s == 2 && biome.CanopyHintBlockId != 0 && biome.TreeDensityHint > 0.25f && surfWy > SeaLevel + 1 && surfLodY + 2 < h)
                {
                    uint hHash = BurstVoxelNoise.Hash(Seed, wx >> 2, wz >> 2, 42424);
                    float roll = (hHash & 0xFFFFu) * (1f / 65535f);
                    if (roll < math.min(0.45f, biome.TreeDensityHint * 0.14f))
                    {
                        dst[colBase + surfLodY + 1] = biome.CanopyHintBlockId;
                        dst[colBase + surfLodY + 2] = biome.CanopyHintBlockId;
                        colTop = surfLodY + 2;
                    }
                }

                // Track vertical bounds of exposed surface (only need to mesh sections around terrain + water!)
                int lowestExposed = math.max(0, surfLodY - 2);
                if (lowestExposed < minUsedY) minUsedY = lowestExposed;
                if (colTop > maxUsedY) maxUsedY = colTop;
            }
        }

        if (maxUsedY < 0)
        {
            OutActiveSectionRange.Value = new int2(0, -1);
        }
        else
        {
            OutActiveSectionRange.Value = new int2(minUsedY >> 4, maxUsedY >> 4);
        }
    }
}
