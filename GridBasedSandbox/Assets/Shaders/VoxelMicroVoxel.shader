Shader "Universal Render Pipeline/Voxel/MicroVoxel"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Texture", 2D) = "white" {}
        [MainColor]   _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [Toggle] _IgnoreVoxelGlobals("Ignore World Light Globals (Preview)", Float) = 0.0
        _EntityBlockLight("Entity Sampled Block Light (RGB)", Color) = (0, 0, 0, 0)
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
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float4 lightInfo  : TEXCOORD1;
                half4  color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD1;
                half3  normalWS   : TEXCOORD2;
                float2 uv         : TEXCOORD0;
                half4  lightInfo  : TEXCOORD3;
                half4  color      : COLOR;
                half   fogFactor  : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float  _VoxelBlockLightDim;
            float  _VoxelDisableMainLight;
            float  _VoxelBlockLightIntensity;
            float  _VoxelBlockLightPower;
            float  _VoxelEmissiveBoost;
            float4 _VoxelLightTint;
            float4 _VoxelFogHorizonColor;
            float4 _VoxelFogHeightParams;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _Cutoff;
                float  _IgnoreVoxelGlobals;
                float4 _EntityBlockLight;
            CBUFFER_END

            half3 ShapeVoxelBlockLight(half3 rawLight, half falloffPow)
            {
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

            half ComputeFallbackFaceShade(half3 n)
            {
                // Matches VoxelChunkPacked.shader face shades for meshes without baked UV1.a
                half3 an = abs(n);
                if (an.y >= an.x && an.y >= an.z)
                    return n.y >= 0.0h ? 1.00h : 0.84h;
                if (an.z >= an.x)
                    return n.z >= 0.0h ? 0.88h : 0.86h;
                return n.x >= 0.0h ? 0.80h : 0.78h;
            }

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                VertexPositionInputs vpos = GetVertexPositionInputs(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                output.positionCS = vpos.positionCS;
                output.positionWS = vpos.positionWS;
                output.normalWS   = (half3)normalWS;
                output.uv         = TRANSFORM_TEX(input.uv, _BaseMap);
                output.lightInfo  = (half4)input.lightInfo;
                output.color      = input.color;
                output.fogFactor  = (half)ComputeFogFactor(vpos.positionCS.z);

                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                half4 texColor = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                half4 albedo   = texColor * (half4)_BaseColor * input.color;

                half ignoreGlobals   = step(0.5h, (half)_IgnoreVoxelGlobals);
                half blockLightScale = lerp(saturate(1.0h - (half)_VoxelBlockLightDim), 1.0h, ignoreGlobals);
                half lightIntensity  = lerp((_VoxelBlockLightIntensity <= 0.001) ? 1.0h : (half)_VoxelBlockLightIntensity, 1.0h, ignoreGlobals);
                half falloffPow      = lerp((_VoxelBlockLightPower <= 0.001) ? 1.0h : (half)_VoxelBlockLightPower, 1.0h, ignoreGlobals);
                half emissiveBoost   = lerp((_VoxelEmissiveBoost <= 0.001) ? 1.15h : (half)_VoxelEmissiveBoost, 1.15h, ignoreGlobals);
                half3 lightTint      = lerp((_VoxelLightTint.a <= 0.001) ? half3(1.0h, 1.0h, 1.0h) : (half3)_VoxelLightTint.rgb, half3(1.0h, 1.0h, 1.0h), ignoreGlobals);
                half mainLightMask   = lerp(saturate(1.0h - (half)_VoxelDisableMainLight), 1.0h, ignoreGlobals);

                // Emissive self-lit mode (lightInfo.a > 1.5, matching VoxelChunk.shader)
                if (input.lightInfo.a > 1.5h)
                {
                    half3 emissiveCol = albedo.rgb * lightTint * max(0.35h, emissiveBoost * blockLightScale);
                    emissiveCol = lerp(MixFog(emissiveCol, input.fogFactor), emissiveCol, ignoreGlobals);
                    return half4(emissiveCol, albedo.a);
                }

                half3 normalWS = normalize(input.normalWS);
                half shade = (input.lightInfo.a <= 0.001h) ? ComputeFallbackFaceShade(normalWS) : input.lightInfo.a;

                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                #else
                Light mainLight = GetMainLight();
                #endif

                half NdotL       = saturate(dot(normalWS, (half3)mainLight.direction));
                half3 ambient    = lerp(SampleSH(normalWS), half3(0.42h, 0.44h, 0.48h), ignoreGlobals) * shade;
                half shadowAtten = lerp((half)mainLight.shadowAttenuation, 1.0h, ignoreGlobals);
                half3 mainColor  = lerp((half3)mainLight.color, half3(0.95h, 0.94h, 0.90h), ignoreGlobals * step(dot(mainLight.color, mainLight.color), 0.0001));
                half3 mainContrib = mainColor * (NdotL * shadowAtten * shade * mainLightMask);
                half3 sampledBlockLight = max(input.lightInfo.rgb, (half3)_EntityBlockLight.rgb);
                half3 shapedBlockLight  = ShapeVoxelBlockLight(sampledBlockLight, falloffPow);
                half3 blockLight  = shapedBlockLight * lightTint * (shade * blockLightScale * lightIntensity);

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
                half3 foggedColor = ApplyVoxelAtmosphericFog(finalColor, input.positionWS, input.fogFactor, (half3)mainLight.direction, mainColor, mainLightMask);
                finalColor = lerp(foggedColor, finalColor, ignoreGlobals);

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

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _Cutoff;
                float  _IgnoreVoxelGlobals;
                float4 _EntityBlockLight;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings ShadowPassVertex(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS   = TransformObjectToWorldNormal(input.normalOS);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                output.positionCS = ApplyShadowClamping(positionCS);
                return output;
            }

            half4 ShadowPassFragment(Varyings input) : SV_Target
            {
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

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _Cutoff;
                float  _IgnoreVoxelGlobals;
                float4 _EntityBlockLight;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings DepthOnlyVertex(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 DepthOnlyFragment(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Lit"
}
