Shader "RitualSummoning/URP/GlowingRitualInk"
{
    Properties
    {
        [MainColor] _BaseColor("Core Tint", Color) = (0.85, 0.98, 1.0, 1.0)
        [HDR] _GlowColor("HDR Glow Color", Color) = (0.32, 0.88, 1.0, 1.0)
        _GlowIntensity("Glow Intensity", Range(0.25, 10.0)) = 2.8
        _CoreWidth("Emissive Core Width", Range(0.05, 0.95)) = 0.35
        _FresnelPower("Fresnel Edge Power", Range(0.5, 8.0)) = 2.2
        _FlowSpeed("Energy Flow Speed", Float) = 2.4
        _FlowFrequency("Energy Flow Frequency", Float) = 4.5
        _FlowStrength("Energy Pulse Strength", Range(0.0, 1.5)) = 0.55
        _MainTex("Optional Stroke Mask", 2D) = "white" {}
        _Alpha("Overall Alpha", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        LOD 100
        Blend SrcAlpha One, One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "GlowingRitualInkForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                half4  color       : COLOR;
                float2 uv          : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                float3 normalWS    : TEXCOORD2;
                float  fogCoord    : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _BaseColor;
                half4 _GlowColor;
                half _GlowIntensity;
                half _CoreWidth;
                half _FresnelPower;
                half _FlowSpeed;
                half _FlowFrequency;
                half _FlowStrength;
                half _Alpha;
            CBUFFER_END

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;

                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color;
                output.fogCoord = ComputeFogFactor(posInputs.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half maskSample = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;

                // Distance from center of stroke ribbon in V [0..1].
                half crossDist = abs(input.uv.y - (half)0.5) * (half)2.0;
                half edgeFade = saturate((half)1.0 - smoothstep(_CoreWidth, (half)1.0, crossDist));
                half coreMask = saturate((half)1.0 - smoothstep((half)0.0, _CoreWidth * (half)0.85, crossDist));

                // Soft grazing-angle Fresnel boost safe for single-pass stereo VR cameras.
                half3 viewDirWS = normalize(GetWorldSpaceNormalizeViewDir(input.positionWS));
                half3 nWS = normalize(input.normalWS);
                half ndotv = saturate(abs(dot(nWS, viewDirWS)));
                half fresnelGlow = pow(saturate((half)1.0 - ndotv) + (half)0.25, _FresnelPower);

                // Animated arcane energy pulse traveling along U.
                half wave = sin((input.uv.x * _FlowFrequency * (half)6.283185) - (_Time.y * _FlowSpeed));
                half flowPulse = (half)1.0 + (wave * (half)0.5 + (half)0.5) * _FlowStrength;

                half3 coreColor = _BaseColor.rgb * coreMask * (half)1.4;
                half3 haloColor = _GlowColor.rgb * (_GlowIntensity * edgeFade * flowPulse * ((half)0.65 + fresnelGlow * (half)0.5));
                half3 finalRgb = (coreColor + haloColor) * input.color.rgb;
                half finalAlpha = saturate(edgeFade * maskSample * input.color.a * _Alpha);

                finalRgb = MixFog(finalRgb, input.fogCoord);
                return half4(finalRgb, finalAlpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
