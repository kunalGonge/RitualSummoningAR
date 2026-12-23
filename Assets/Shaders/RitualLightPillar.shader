Shader "RitualSummoning/URP/RitualLightPillar"
{
    Properties
    {
        [MainColor] _BaseColor("Pillar Color", Color) = (0.35, 0.85, 1.0, 1.0)
        _Color("Tint Color", Color) = (0.35, 0.85, 1.0, 1.0)
        [HDR] _GlowColor("HDR Beam Color", Color) = (0.45, 0.90, 1.0, 1.0)
        _GlowIntensity("Glow Intensity", Range(0.2, 5.0)) = 1.65
        _EdgeSoftness("Silhouette Softness", Range(0.5, 6.0)) = 2.4
        _VerticalFade("Vertical Fade Power", Range(0.5, 4.0)) = 1.55
        _FlowSpeed("Shimmer Speed", Float) = 2.2
        _Alpha("Overall Alpha", Range(0.0, 1.0)) = 0.28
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
        Cull Back

        Pass
        {
            Name "RitualLightPillarForward"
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
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                float  fogCoord   : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _Color;
                half4 _GlowColor;
                half _GlowIntensity;
                half _EdgeSoftness;
                half _VerticalFade;
                half _FlowSpeed;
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
                output.uv = input.uv;
                output.fogCoord = ComputeFogFactor(posInputs.positionCS.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // Fade hard cylinder silhouette edges smoothly to zero using NdotV.
                half3 viewDirWS = normalize(GetWorldSpaceNormalizeViewDir(input.positionWS));
                half3 nWS = normalize(input.normalWS);
                half ndotv = saturate(dot(nWS, viewDirWS));
                half centerSoftMask = pow(ndotv, _EdgeSoftness);

                // Smooth fade at floor cap and taper gracefully upward.
                half bottomRamp = smoothstep((half)0.0, (half)0.08, input.uv.y);
                half topFade = pow(saturate((half)1.0 - input.uv.y), _VerticalFade);
                half verticalMask = bottomRamp * topFade;

                // Subtle rising energy shimmer ribbons.
                half streak = sin(input.uv.x * (half)18.84955 + input.uv.y * (half)4.0 - _Time.y * _FlowSpeed) * (half)0.15 + (half)0.85;

                half finalAlpha = saturate(centerSoftMask * verticalMask * streak * _Alpha);
                half3 beamRgb = (_GlowColor.rgb * _GlowIntensity + _BaseColor.rgb * (half)0.25) * streak;
                beamRgb = MixFog(beamRgb, input.fogCoord);
                return half4(beamRgb, finalAlpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
