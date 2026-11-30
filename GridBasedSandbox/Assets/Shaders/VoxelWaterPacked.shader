Shader "Universal Render Pipeline/Voxel/WaterPacked"
{
    Properties
    {
        _TileArray("Tile Texture Array", 2DArray) = "" {}
        [MainColor] _BaseColor("Water Tint", Color) = (0.9, 0.95, 1.0, 0.65)
        _SpecStrength("Specular Strength", Range(0.0, 1.0)) = 0.25
        _SpecPower("Specular Shininess", Range(4.0, 128.0)) = 32.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }
        LOD 100

        Pass
        {
            Name "VoxelWaterPackedForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                uint   packedMeta : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD1;
                half3  normalWS   : TEXCOORD2;
                float3 uvAndSlice : TEXCOORD0;
                half4  lightInfo  : TEXCOORD3;
                half4  color      : COLOR;
                half   fogFactor  : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            TEXTURE2D_ARRAY(_TileArray);
            SAMPLER(sampler_TileArray);

            float  _VoxelBlockLightDim;
            float  _VoxelDisableMainLight;
            float  _VoxelBlockLightIntensity;
            float  _VoxelBlockLightPower;
            float4 _VoxelLightTint;
            float4 _VoxelFogHorizonColor;
            float4 _VoxelFogHeightParams;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _SpecStrength;
                float  _SpecPower;
            CBUFFER_END

            half3 ShapeVoxelBlockLight(half3 rawLight)
            {
                half falloffPow = (_VoxelBlockLightPower <= 0.001) ? 1.0h : (half)_VoxelBlockLightPower;
                half peak = max(rawLight.r, max(rawLight.g, rawLight.b));
                if (peak <= 0.0001h)
                    return half3(0.0h, 0.0h, 0.0h);
                half curvedPeak = pow(peak, falloffPow);
                return rawLight * (curvedPeak / peak);
            }

            half3 ApplyVoxelAtmosphericFog(half3 color, float3 positionWS, half fogFactor, half3 mainLightDir, half3 mainLightColor, half mainLightMask)
            {
                #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                half baseFogAmount = saturate(1.0h - (half)ComputeFogIntensity(fogFactor));
                if (_VoxelFogHorizonColor.a <= 0.001)
                {
                    return lerp(color, (half3)unity_FogColor.rgb, baseFogAmount);
                }

                half heightAboveBase = max(0.0h, (half)((positionWS.y - _VoxelFogHeightParams.x) * _VoxelFogHeightParams.y));
                half heightScale = lerp(1.0h, (half)_VoxelFogHeightParams.z, saturate(heightAboveBase));
                half horizonSeal = smoothstep(0.76h, 0.98h, baseFogAmount);
                half fogAmount = saturate(baseFogAmount * lerp(heightScale, 1.0h, horizonSeal));

                half3 viewDirWS = (half3)normalize(positionWS - _WorldSpaceCameraPos);
                half horizonElev = saturate(viewDirWS.y * 2.5h + 0.15h);
                half3 skyFogCol = lerp((half3)_VoxelFogHorizonColor.rgb, (half3)unity_FogColor.rgb, saturate(horizonElev * (half)_VoxelFogHorizonColor.a));
                half sunCos = saturate(dot(viewDirWS, mainLightDir));
                half sunGlow = pow(sunCos, 6.0h) * (half)_VoxelFogHeightParams.w * mainLightMask;
                skyFogCol += mainLightColor * (sunGlow * 0.28h);

                return lerp(color, skyFogCol, fogAmount);
                #else
                return color;
                #endif
            }

            static const float3 kFaceNormals[6] =
            {
                float3( 0,  1,  0),
                float3( 0, -1,  0),
                float3( 0,  0,  1),
                float3( 0,  0, -1),
                float3(-1,  0,  0),
                float3( 1,  0,  0)
            };

            static const half kFaceShades[6] = { 1.00h, 0.84h, 0.88h, 0.86h, 0.78h, 0.80h };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 posOS = input.positionOS.xyz;
                uint wBits   = (uint)(input.positionOS.w + 0.5);
                uint faceDir = min(wBits & 7u, 5u);

                uint meta      = input.packedMeta;
                uint tileSlice = meta & 255u;
                half lr        = (half)((meta >> 8)  & 15u) * (1.0h / 15.0h);
                half lg        = (half)((meta >> 12) & 15u) * (1.0h / 15.0h);
                half lb        = (half)((meta >> 16) & 15u) * (1.0h / 15.0h);

                VertexPositionInputs vpos = GetVertexPositionInputs(posOS);

                float4x4 matM = UNITY_MATRIX_M;
                float scaleXZ = max(1.0, length(float3(matM[0].x, matM[1].x, matM[2].x)));
                float scaleY  = max(1.0, length(float3(matM[0].y, matM[1].y, matM[2].y)));
                float2 tiledUV;
                if (faceDir < 2u)      tiledUV = float2(posOS.x * scaleXZ, posOS.z * scaleXZ);
                else if (faceDir < 4u) tiledUV = float2(posOS.x * scaleXZ, posOS.y * scaleY);
                else                   tiledUV = float2(posOS.z * scaleXZ, posOS.y * scaleY);

                output.positionCS = vpos.positionCS;
                output.positionWS = vpos.positionWS;
                output.normalWS   = (half3)TransformObjectToWorldNormal(kFaceNormals[faceDir]);
                output.uvAndSlice = float3(tiledUV, (float)tileSlice);
                output.lightInfo  = half4(lr, lg, lb, kFaceShades[faceDir]);
                output.color      = input.color;
                output.fogFactor  = (half)ComputeFogFactor(vpos.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                half4 tex = SAMPLE_TEXTURE2D_ARRAY(_TileArray, sampler_TileArray, input.uvAndSlice.xy, input.uvAndSlice.z);
                half4 albedo = tex * (half4)_BaseColor * input.color;

                half3 nWS = normalize(input.normalWS);
                half shade = (input.lightInfo.a <= 0.001h) ? 1.0h : input.lightInfo.a;
                half mainLightMask   = saturate(1.0h - (half)_VoxelDisableMainLight);
                half blockLightScale = saturate(1.0h - (half)_VoxelBlockLightDim);
                half lightIntensity  = (_VoxelBlockLightIntensity <= 0.001) ? 1.0h : (half)_VoxelBlockLightIntensity;
                half3 lightTint      = (_VoxelLightTint.a <= 0.001) ? half3(1.0h, 1.0h, 1.0h) : (half3)_VoxelLightTint.rgb;

                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                #else
                Light mainLight = GetMainLight();
                #endif
                half NdotL = saturate(dot(nWS, (half3)mainLight.direction));
                half shadowAtten = (half)mainLight.shadowAttenuation;

                half3 viewDir = (half3)GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 halfVec = normalize((half3)mainLight.direction + viewDir);
                half spec = pow(saturate(dot(nWS, halfVec)), (half)_SpecPower) * (half)_SpecStrength * shadowAtten * mainLightMask;

                half3 ambient = SampleSH(nWS) * shade;
                half3 diffuse = (half3)mainLight.color * (NdotL * shadowAtten * shade * mainLightMask);
                half3 shapedBlock = ShapeVoxelBlockLight(input.lightInfo.rgb);
                half3 blockLight = shapedBlock * lightTint * (shade * blockLightScale * lightIntensity);

                half3 finalColor = albedo.rgb * (ambient + diffuse + blockLight) + (half3)mainLight.color * spec;
                finalColor = ApplyVoxelAtmosphericFog(finalColor, input.positionWS, input.fogFactor, (half3)mainLight.direction, (half3)mainLight.color, mainLightMask);

                return half4(finalColor, albedo.a);
            }
            ENDHLSL
        }
    }
}
