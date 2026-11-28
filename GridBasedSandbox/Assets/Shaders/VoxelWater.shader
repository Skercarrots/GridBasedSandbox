Shader "Universal Render Pipeline/Voxel/Water"
{
    Properties
    {
        [MainTexture] _BaseMap("Atlas Texture", 2D) = "white" {}
        [MainColor]   _BaseColor("Water Tint", Color) = (0.9, 0.95, 1.0, 0.65)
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
            Name "VoxelWaterForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float4 lightInfo  : TEXCOORD1;
                float4 color      : COLOR;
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
            };

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float _VoxelBlockLightDim;
            float _VoxelDisableMainLight;
            float _VoxelBlockLightIntensity;
            float4 _VoxelLightTint;

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float  _SpecStrength;
                float  _SpecPower;
            CBUFFER_END

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                VertexPositionInputs vpos = GetVertexPositionInputs(input.positionOS.xyz);

                output.positionCS = vpos.positionCS;
                output.positionWS = vpos.positionWS;
                output.normalWS   = (half3)TransformObjectToWorldNormal(input.normalOS);
                output.uv         = TRANSFORM_TEX(input.uv, _BaseMap);
                output.lightInfo  = (half4)input.lightInfo;
                output.color      = (half4)input.color;
                output.fogFactor  = (half)ComputeFogFactor(vpos.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                half4 albedo = tex * (half4)_BaseColor * input.color;

                half3 nWS = normalize(input.normalWS);
                half shade = (input.lightInfo.a <= 0.001h) ? 1.0h : input.lightInfo.a;
                half mainLightMask = saturate(1.0h - (half)_VoxelDisableMainLight);
                half blockLightScale = saturate(1.0h - (half)_VoxelBlockLightDim);
                half lightIntensity = (_VoxelBlockLightIntensity <= 0.001) ? 1.0h : (half)_VoxelBlockLightIntensity;
                half3 lightTint = (_VoxelLightTint.a <= 0.001) ? half3(1.0h, 1.0h, 1.0h) : (half3)_VoxelLightTint.rgb;

                Light mainLight = GetMainLight();
                half NdotL = saturate(dot(nWS, (half3)mainLight.direction));

                half3 viewDir = (half3)GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 halfVec = normalize((half3)mainLight.direction + viewDir);
                half spec = pow(saturate(dot(nWS, halfVec)), (half)_SpecPower) * (half)_SpecStrength * mainLightMask;

                half3 ambient = SampleSH(nWS) * shade;
                half3 diffuse = (half3)mainLight.color * (NdotL * shade * mainLightMask);
                half3 blockLight = input.lightInfo.rgb * lightTint * (shade * blockLightScale * lightIntensity);

                half3 finalColor = albedo.rgb * (ambient + diffuse + blockLight) + (half3)mainLight.color * spec;
                finalColor = MixFog(finalColor, input.fogFactor);

                return half4(finalColor, albedo.a);
            }
            ENDHLSL
        }
    }
}
