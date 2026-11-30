Shader "Universal Render Pipeline/Voxel/ChunkPacked"
{
    Properties
    {
        _TileArray("Tile Texture Array", 2DArray) = "" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }
        LOD 200

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #pragma multi_compile_local _ _ALPHATEST_ON
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            // Packed 16-byte vertex layout:
            //   positionOS : half4 (x, y, z, faceDir + ao*8 + isEmissive*32)
            //   color      : unorm8x4 (RGBA placeholder/biome tint)
            //   packedMeta : uint (bits 0..7 = tileSlice, 8..11 = lightR, 12..15 = lightG, 16..19 = lightB)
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
            float  _VoxelEmissiveBoost;
            float4 _VoxelLightTint;
            float4 _VoxelFogHorizonColor;
            float4 _VoxelFogHeightParams;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Cutoff;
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
                float3( 0,  1,  0), // 0: Top
                float3( 0, -1,  0), // 1: Bottom
                float3( 0,  0,  1), // 2: Front (+Z)
                float3( 0,  0, -1), // 3: Back (-Z)
                float3(-1,  0,  0), // 4: Left (-X)
                float3( 1,  0,  0)  // 5: Right (+X)
            };

            static const half kFaceShades[6] = { 1.00h, 0.84h, 0.88h, 0.86h, 0.78h, 0.80h };
            static const half kAoCurve[4]    = { 0.50h, 0.67h, 0.84h, 1.00h };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 posOS = input.positionOS.xyz;
                uint wBits      = (uint)(input.positionOS.w + 0.5);
                uint faceDir    = min(wBits & 7u, 5u);
                uint aoIdx      = (wBits >> 3) & 3u;
                uint isEmissive = (wBits >> 5) & 1u;

                uint meta      = input.packedMeta;
                uint tileSlice = meta & 255u;
                half lr        = (half)((meta >> 8)  & 15u) * (1.0h / 15.0h);
                half lg        = (half)((meta >> 12) & 15u) * (1.0h / 15.0h);
                half lb        = (half)((meta >> 16) & 15u) * (1.0h / 15.0h);

                float3 normalOS = kFaceNormals[faceDir];
                VertexPositionInputs vpos = GetVertexPositionInputs(posOS);
                float3 normalWS = TransformObjectToWorldNormal(normalOS);

                // Derive seamless greedy-tiling UVs directly from local coords (0 UV vertex bytes!)
                // Support non-uniform LOD scales: LOD0=(1,1,1), LOD1=(2,1,2), LOD2=(4,1,4)
                // so horizontal LOD blocks tile at exact 1m world scale while vertical Y stays 1:1.
                float4x4 matM = UNITY_MATRIX_M;
                float scaleXZ = max(1.0, length(float3(matM[0].x, matM[1].x, matM[2].x)));
                float scaleY  = max(1.0, length(float3(matM[0].y, matM[1].y, matM[2].y)));
                float2 tiledUV;
                if (faceDir < 2u)      tiledUV = float2(posOS.x * scaleXZ, posOS.z * scaleXZ);
                else if (faceDir < 4u) tiledUV = float2(posOS.x * scaleXZ, posOS.y * scaleY);
                else                   tiledUV = float2(posOS.z * scaleXZ, posOS.y * scaleY);

                half shade = isEmissive > 0u ? 2.0h : (kFaceShades[faceDir] * kAoCurve[aoIdx]);

                output.positionCS = vpos.positionCS;
                output.positionWS = vpos.positionWS;
                output.normalWS   = (half3)normalWS;
                output.uvAndSlice = float3(tiledUV, (float)tileSlice);
                output.lightInfo  = isEmissive > 0u ? half4(1.0h, 1.0h, 1.0h, 2.0h) : half4(lr, lg, lb, shade);
                output.color      = input.color;
                output.fogFactor  = (half)ComputeFogFactor(vpos.positionCS.z);

                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                half4 texColor = SAMPLE_TEXTURE2D_ARRAY(_TileArray, sampler_TileArray, input.uvAndSlice.xy, input.uvAndSlice.z);
                half4 albedo = texColor * (half4)_BaseColor * input.color;
                #if defined(_ALPHATEST_ON)
                clip(albedo.a - (half)_Cutoff);
                #endif

                half blockLightScale = saturate(1.0h - (half)_VoxelBlockLightDim);
                half lightIntensity  = (_VoxelBlockLightIntensity <= 0.001) ? 1.0h : (half)_VoxelBlockLightIntensity;
                half emissiveBoost   = (_VoxelEmissiveBoost <= 0.001) ? 1.15h : (half)_VoxelEmissiveBoost;
                half3 lightTint      = (_VoxelLightTint.a <= 0.001) ? half3(1.0h, 1.0h, 1.0h) : (half3)_VoxelLightTint.rgb;
                half mainLightMask   = saturate(1.0h - (half)_VoxelDisableMainLight);

                // Emissive self-lit blocks (Backrooms fluorescent troffers & red hazard lights)
                if (input.lightInfo.a > 1.5h)
                {
                    half3 emissiveCol = albedo.rgb * lightTint * max(0.35h, emissiveBoost * blockLightScale);
                    emissiveCol = MixFog(emissiveCol, input.fogFactor);
                    return half4(emissiveCol, albedo.a);
                }

                half shade = (input.lightInfo.a <= 0.001h) ? 1.0h : input.lightInfo.a;
                half3 normalWS = normalize(input.normalWS);

                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                #else
                Light mainLight = GetMainLight();
                #endif

                half NdotL = saturate(dot(normalWS, (half3)mainLight.direction));
                half3 ambient = SampleSH(normalWS) * shade;
                half3 mainContrib = (half3)mainLight.color * (NdotL * (half)mainLight.shadowAttenuation * shade * mainLightMask);
                half3 shapedBlock = ShapeVoxelBlockLight(input.lightInfo.rgb);
                half3 blockLight = shapedBlock * lightTint * (shade * blockLightScale * lightIntensity);

                half3 lighting = ambient + mainContrib + blockLight;

                #if defined(_ADDITIONAL_LIGHTS)
                uint pixelLightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < pixelLightCount; ++li)
                {
                    Light addLight = GetAdditionalLight(li, input.positionWS);
                    half addNdotL = saturate(dot(normalWS, (half3)addLight.direction));
                    lighting += (half3)addLight.color * (addNdotL * (half)addLight.distanceAttenuation * (half)addLight.shadowAttenuation * shade);
                }
                #endif

                half3 finalColor = albedo.rgb * lighting;
                finalColor = ApplyVoxelAtmosphericFog(finalColor, input.positionWS, input.fogFactor, (half3)mainLight.direction, (half3)mainLight.color, mainLightMask);

                return half4(finalColor, albedo.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_local _ _ALPHATEST_ON
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            #if defined(_ALPHATEST_ON)
            TEXTURE2D_ARRAY(_TileArray);
            SAMPLER(sampler_TileArray);
            #endif

            float3 _LightDirection;
            float3 _LightPosition;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Cutoff;
            CBUFFER_END

            static const float3 kFaceNormals[6] =
            {
                float3( 0,  1,  0),
                float3( 0, -1,  0),
                float3( 0,  0,  1),
                float3( 0,  0, -1),
                float3(-1,  0,  0),
                float3( 1,  0,  0)
            };

            struct Attributes
            {
                float4 positionOS : POSITION;
                #if defined(_ALPHATEST_ON)
                uint   packedMeta : TEXCOORD0;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                #if defined(_ALPHATEST_ON)
                float3 uvAndSlice : TEXCOORD0;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings ShadowPassVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                uint faceDir = min(((uint)(input.positionOS.w + 0.5)) & 7u, 5u);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS   = TransformObjectToWorldNormal(kFaceNormals[faceDir]);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                output.positionCS = ApplyShadowClamping(positionCS);

                #if defined(_ALPHATEST_ON)
                float3 posOS = input.positionOS.xyz;
                float4x4 matM = UNITY_MATRIX_M;
                float scaleXZ = max(1.0, length(float3(matM[0].x, matM[1].x, matM[2].x)));
                float scaleY  = max(1.0, length(float3(matM[0].y, matM[1].y, matM[2].y)));
                float2 tiledUV;
                if (faceDir < 2u)      tiledUV = float2(posOS.x * scaleXZ, posOS.z * scaleXZ);
                else if (faceDir < 4u) tiledUV = float2(posOS.x * scaleXZ, posOS.y * scaleY);
                else                   tiledUV = float2(posOS.z * scaleXZ, posOS.y * scaleY);
                output.uvAndSlice = float3(tiledUV, (float)(input.packedMeta & 255u));
                #endif
                return output;
            }

            half4 ShadowPassFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_ALPHATEST_ON)
                half alpha = SAMPLE_TEXTURE2D_ARRAY(_TileArray, sampler_TileArray, input.uvAndSlice.xy, input.uvAndSlice.z).a * (half)_BaseColor.a;
                clip(alpha - (half)_Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_local _ _ALPHATEST_ON
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #if defined(_ALPHATEST_ON)
            TEXTURE2D_ARRAY(_TileArray);
            SAMPLER(sampler_TileArray);
            #endif

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _Cutoff;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                #if defined(_ALPHATEST_ON)
                uint   packedMeta : TEXCOORD0;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                #if defined(_ALPHATEST_ON)
                float3 uvAndSlice : TEXCOORD0;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DepthOnlyVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);

                #if defined(_ALPHATEST_ON)
                float3 posOS = input.positionOS.xyz;
                uint faceDir = min(((uint)(input.positionOS.w + 0.5)) & 7u, 5u);
                float4x4 matM = UNITY_MATRIX_M;
                float scaleXZ = max(1.0, length(float3(matM[0].x, matM[1].x, matM[2].x)));
                float scaleY  = max(1.0, length(float3(matM[0].y, matM[1].y, matM[2].y)));
                float2 tiledUV;
                if (faceDir < 2u)      tiledUV = float2(posOS.x * scaleXZ, posOS.z * scaleXZ);
                else if (faceDir < 4u) tiledUV = float2(posOS.x * scaleXZ, posOS.y * scaleY);
                else                   tiledUV = float2(posOS.z * scaleXZ, posOS.y * scaleY);
                output.uvAndSlice = float3(tiledUV, (float)(input.packedMeta & 255u));
                #endif
                return output;
            }

            half4 DepthOnlyFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_ALPHATEST_ON)
                half alpha = SAMPLE_TEXTURE2D_ARRAY(_TileArray, sampler_TileArray, input.uvAndSlice.xy, input.uvAndSlice.z).a * (half)_BaseColor.a;
                clip(alpha - (half)_Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }
    }
}
