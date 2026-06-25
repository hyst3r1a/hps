Shader "Prototype/Column Map"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.25, 0.85, 1.0, 1.0)
        _EmissionColor ("Emission Color", Color) = (0.25, 0.85, 1.0, 1.0)
        _EmissionStrength ("Emission Strength", Range(0, 5)) = 0.25

        _SideDarken ("Side Darken", Range(0, 1)) = 0.85

        _Metallic ("Metallic", Range(0, 1)) = 1.0
        _Smoothness ("Smoothness", Range(0, 1)) = 1.0
        _Occlusion ("Occlusion", Range(0, 1)) = 1.0

        _CarveMask ("Carve Mask", 2D) = "white" {}

        _PathHeight ("Path Height", Float) = 0.0
        _MinHeight ("Base Height", Float) = 0.35
        _Height ("Height Amplitude", Float) = 2.0

        _Speed ("Speed", Float) = 1.0
        _Steps ("Steps", Float) = 6.0

        _PhaseRandomScale ("Phase Random Scale", Float) = 300.0
        _HeightRandomScale ("Height Random Scale", Float) = 731.0

        _MinHeightMul ("Min Height Multiplier", Float) = 0.65
        _MaxHeightMul ("Max Height Multiplier", Float) = 1.45

        _TopThreshold ("Top Threshold", Float) = -0.001
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        HLSLINCLUDE

        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS   : NORMAL;
            float2 uv0        : TEXCOORD0;
            float2 uv1        : TEXCOORD1;
        };

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _EmissionColor;
            float _EmissionStrength;

            float _SideDarken;

            float _Metallic;
            float _Smoothness;
            float _Occlusion;

            float4 _CarveMask_ST;

            float _PathHeight;
            float _MinHeight;
            float _Height;

            float _Speed;
            float _Steps;

            float _PhaseRandomScale;
            float _HeightRandomScale;

            float _MinHeightMul;
            float _MaxHeightMul;

            float _TopThreshold;
        CBUFFER_END

        TEXTURE2D(_CarveMask);
        SAMPLER(sampler_CarveMask);

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float GetColumnHeight(float2 cellUv)
        {
            float phaseRandom = Hash21(cellUv * _PhaseRandomScale);
            float heightRandom = Hash21(cellUv * _HeightRandomScale + float2(17.13, 91.77));

            float phase = phaseRandom * 6.28318530718;
            float wave = sin(_Time.y * _Speed + phase) * 0.5 + 0.5;

            float steps = max(_Steps, 1.0);
            float stepped = round(wave * steps) / steps;

            float heightMul = lerp(_MinHeightMul, _MaxHeightMul, heightRandom);

            return _MinHeight + stepped * _Height * heightMul;
        }

        float SampleCarveMask(float2 cellUv)
        {
            float2 maskUv = TRANSFORM_TEX(cellUv, _CarveMask);
            return SAMPLE_TEXTURE2D_LOD(_CarveMask, sampler_CarveMask, maskUv, 0).r;
        }

        float3 ApplyColumnDisplacement(float3 positionOS, float2 cellUv)
        {
            float topMask = step(_TopThreshold, positionOS.y);

            // R = 1: animated cube field.
            // R = 0: carved path.
            float carve = SampleCarveMask(cellUv);
            carve = step(0.5, carve);

            float movingHeight = GetColumnHeight(cellUv);
            float finalHeight = lerp(_PathHeight, movingHeight, carve);

            positionOS.y += finalHeight * topMask;

            return positionOS;
        }

        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM

            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float3 colorMul    : TEXCOORD2;
                float4 shadowCoord : TEXCOORD3;
                float fogCoord     : TEXCOORD4;
            };

           Varyings Vert(Attributes input)
{
    Varyings output;

    float3 positionOS = ApplyColumnDisplacement(input.positionOS, input.uv1);

    VertexPositionInputs positionInputs = GetVertexPositionInputs(positionOS);
    VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS);

    output.positionHCS = positionInputs.positionCS;
    output.positionWS = positionInputs.positionWS;
    output.normalWS = normalize(normalInputs.normalWS);
    output.shadowCoord = GetShadowCoord(positionInputs);
    output.fogCoord = ComputeFogFactor(positionInputs.positionCS.z);

    float upAmount = saturate(dot(output.normalWS, float3(0, 1, 0)));
    float sideMul = lerp(_SideDarken, 1.0, upAmount);
    output.colorMul = sideMul.xxx;

    return output;
}

            half4 Frag(Varyings input) : SV_Target
            {
                half3 normalWS = normalize(input.normalWS);
                half3 viewDirectionWS = SafeNormalize(GetWorldSpaceViewDir(input.positionWS));

                SurfaceData surfaceData;
                ZERO_INITIALIZE(SurfaceData, surfaceData);

                surfaceData.albedo = _BaseColor.rgb * input.colorMul;
                surfaceData.alpha = 1.0h;
                surfaceData.metallic = _Metallic;
                surfaceData.specular = half3(0.5h, 0.5h, 0.5h);
                surfaceData.smoothness = _Smoothness;
                surfaceData.normalTS = half3(0.0h, 0.0h, 1.0h);
                surfaceData.emission = _EmissionColor.rgb * _EmissionStrength;
                surfaceData.occlusion = _Occlusion;
                surfaceData.clearCoatMask = 0.0h;
                surfaceData.clearCoatSmoothness = 0.0h;

                InputData inputData;
                ZERO_INITIALIZE(InputData, inputData);

                inputData.positionWS = input.positionWS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = viewDirectionWS;
                inputData.shadowCoord = input.shadowCoord;
                inputData.fogCoord = input.fogCoord;
                inputData.vertexLighting = half3(0, 0, 0);
                inputData.bakedGI = SampleSH(normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionHCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, input.fogCoord);
                color.a = 1.0h;

                return color;
            }

            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM

            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            float3 _LightDirection;
            float3 _LightPosition;

            struct ShadowVaryings
            {
                float4 positionHCS : SV_POSITION;
            };

            ShadowVaryings ShadowVert(Attributes input)
            {
                ShadowVaryings output;

                float3 positionOS = ApplyColumnDisplacement(input.positionOS, input.uv1);

                float3 positionWS = TransformObjectToWorld(positionOS);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif

                float4 positionCS = TransformWorldToHClip(
                    ApplyShadowBias(positionWS, normalWS, lightDirectionWS)
                );

                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif

                output.positionHCS = positionCS;
                return output;
            }

            half4 ShadowFrag(ShadowVaryings input) : SV_Target
            {
                return 0;
            }

            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Back
            ZWrite On
            ColorMask 0

            HLSLPROGRAM

            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct DepthVaryings
            {
                float4 positionHCS : SV_POSITION;
            };

            DepthVaryings DepthVert(Attributes input)
            {
                DepthVaryings output;

                float3 positionOS = ApplyColumnDisplacement(input.positionOS, input.uv1);
                output.positionHCS = TransformObjectToHClip(positionOS);

                return output;
            }

            half4 DepthFrag(DepthVaryings input) : SV_Target
            {
                return 0;
            }

            ENDHLSL
        }
    }

    FallBack Off
}