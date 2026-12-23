Shader "RitualSummoning/URP/RitualFloorDecal"
{
    Properties
    {
        _MainTex("Circle Mask Texture", 2D) = "white" {}
        [MainColor] _BaseColor("Base Tint", Color) = (0.32, 0.88, 1.0, 0.95)
        _Color("Color", Color) = (0.32, 0.88, 1.0, 0.95)
        [HDR] _GlowColor("Glow Color", Color) = (0.32, 0.88, 1.0, 1.0)
        _GlowIntensity("Glow Intensity", Range(0.2, 5.0)) = 1.6
        _PulseSpeed("Rotation Shimmer Speed", Float) = 1.2
        _Alpha("Alpha", Range(0.0, 1.0)) = 0.95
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
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "RitualFloorDecalForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _BaseColor;
                half4 _Color;
                half4 _GlowColor;
                half _GlowIntensity;
                half _PulseSpeed;
                half _Alpha;
            CBUFFER_END

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half texAlpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                half2 centered = input.uv - (half2)0.5;
                half angle = atan2(centered.y, centered.x);
                half shimmer = sin(angle * (half)6.0 - _Time.y * _PulseSpeed) * (half)0.12 + (half)0.88;

                half finalAlpha = saturate(texAlpha * _Color.a * _Alpha);
                half3 tintRgb = (_Color.rgb * (half)0.55 + _GlowColor.rgb * (_GlowIntensity * (half)0.45)) * shimmer;
                return half4(tintRgb, finalAlpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
