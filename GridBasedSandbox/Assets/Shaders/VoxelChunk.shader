Shader "Universal Render Pipeline/Voxel/Chunk"
{
    Properties
    {
        [MainTexture] _BaseMap("Atlas Texture", 2D) = "white" {}
        [MainColor]   _BaseColor("Base Color", Color) = (1, 1, 1, 1)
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
            #pragma target 3.0

            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS   : POSITION;
                float3 normalOS     : NORMAL;
                float2 uv           : TEXCOORD0;
                float4 lightInfo    : TEXCOORD1;
                float4 color        : COLOR;
            };

            struct Varyings
            {
                float4 positionCS   : SV_POSITION;
                float3 positionWS   : TEXCOORD1;
                float3 normalWS     : NORMAL;
                float2 uv           : TEXCOORD0;
                float4 lightInfo    : TEXCOORD2;
                float4 color        : COLOR;
                float fogFactor     : TEXCOORD3;
            };

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float _VoxelBlockLightDim;
            float _VoxelDisableMainLight;
            float _VoxelBlockLightIntensity;
            float _VoxelBlockLightPower;
            float _VoxelEmissiveBoost;
            float4 _VoxelLightTint;
            float4 _VoxelFogHorizonColor;
            float4 _VoxelFogHeightParams;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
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

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;

                VertexPositionInputs vertexInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = vertexInputs.positionCS;
                output.positionWS = vertexInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.lightInfo = input.lightInfo;
                output.color = input.color;
                output.fogFactor = ComputeFogFactor(vertexInputs.positionCS.z);

                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half4 texColor = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);

                // CRITICAL: Always multiply by vertex color.
                half4 albedo = texColor * _BaseColor * input.color;
                if (_Cutoff > 0.001)
                    clip(albedo.a - (half)_Cutoff);
                half blockLightScale = saturate(1.0h - (half)_VoxelBlockLightDim);
                half lightIntensity = (_VoxelBlockLightIntensity <= 0.001) ? 1.0h : (half)_VoxelBlockLightIntensity;
                half emissiveBoost = (_VoxelEmissiveBoost <= 0.001) ? 1.15h : (half)_VoxelEmissiveBoost;
                half3 lightTint = (_VoxelLightTint.a <= 0.001) ? half3(1.0h, 1.0h, 1.0h) : (half3)_VoxelLightTint.rgb;
                half mainLightMask = saturate(1.0h - (half)_VoxelDisableMainLight);

                // Emissive self-lit block (a > 1.5, e.g. fluorescent troffers & red hazard lights)
                if (input.lightInfo.a > 1.5h)
                {
                    half3 emissiveCol = albedo.rgb * lightTint * max(0.35h, emissiveBoost * blockLightScale);
                    emissiveCol = MixFog(emissiveCol, input.fogFactor);
                    return half4(emissiveCol, albedo.a);
                }

                // UV1.a holds directional face shade * vertex AO (fallback 1.0 if unset)
                half shade = (input.lightInfo.a <= 0.001h) ? 1.0h : input.lightInfo.a;
                half3 normalWS = normalize(input.normalWS);

                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                #else
                Light mainLight = GetMainLight();
                #endif

                half NdotL = saturate(dot(normalWS, mainLight.direction));
                half3 ambient = SampleSH(normalWS) * shade;
                half3 mainContrib = mainLight.color * (NdotL * mainLight.shadowAttenuation * shade * mainLightMask);
                half3 shapedBlock = ShapeVoxelBlockLight((half3)input.lightInfo.rgb);
                half3 blockLight = shapedBlock * lightTint * (shade * blockLightScale * lightIntensity);

                half3 lighting = ambient + mainContrib + blockLight;

                #if defined(_ADDITIONAL_LIGHTS)
                uint pixelLightCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < pixelLightCount; ++li)
                {
                    Light addLight = GetAdditionalLight(li, input.positionWS);
                    half addNdotL = saturate(dot(normalWS, addLight.direction));
                    lighting += addLight.color * (addNdotL * addLight.distanceAttenuation * addLight.shadowAttenuation * shade);
                }
                #endif

                half3 finalColor = albedo.rgb * lighting;
                finalColor = ApplyVoxelAtmosphericFog(finalColor, input.positionWS, (half)input.fogFactor, (half3)mainLight.direction, (half3)mainLight.color, mainLightMask);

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
            #pragma target 3.0
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float3 _LightDirection;
            float3 _LightPosition;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _Cutoff;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS   : POSITION;
                float3 normalOS     : NORMAL;
                float2 uv           : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS   : SV_POSITION;
                float2 uv           : TEXCOORD0;
            };

            Varyings ShadowPassVertex(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                output.positionCS = ApplyShadowClamping(positionCS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 ShadowPassFragment(Varyings input) : SV_Target
            {
                if (_Cutoff > 0.001)
                {
                    half alpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a * (half)_BaseColor.a;
                    clip(alpha - (half)_Cutoff);
                }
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
            #pragma target 3.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _Cutoff;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS   : POSITION;
                float2 uv           : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS   : SV_POSITION;
                float2 uv           : TEXCOORD0;
            };

            Varyings DepthOnlyVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 DepthOnlyFragment(Varyings input) : SV_Target
            {
                if (_Cutoff > 0.001)
                {
                    half alpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a * (half)_BaseColor.a;
                    clip(alpha - (half)_Cutoff);
                }
                return 0;
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
