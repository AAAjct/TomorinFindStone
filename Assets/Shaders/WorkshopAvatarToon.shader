Shader "Tomorin/Avatar Toon"
{
    Properties
    {
        [MainTexture] _BaseMap ("Color texture", 2D) = "white" {}
        [MainColor] _BaseColor ("Color", Color) = (1, 1, 1, 1)
        _ShadeColor ("Shadow tint", Color) = (0.68, 0.72, 0.86, 1)
        _ShadeThreshold ("Shadow threshold", Range(-1, 1)) = 0.10
        _ShadeFeather ("Shadow edge", Range(0.001, 0.25)) = 0.045
        _FaceLight ("Flat light", Range(0, 1)) = 0
        [Toggle] _AlphaClip ("Alpha clipping", Float) = 0
        _Cutoff ("Alpha threshold", Range(0, 1)) = 0.33
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Culling", Float) = 2
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _ZWrite ("Write depth", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }

        Pass
        {
            Name "AvatarToon"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull [_Cull]
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex AvatarVertex
            #pragma fragment AvatarFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half4 _ShadeColor;
                half _ShadeThreshold;
                half _ShadeFeather;
                half _FaceLight;
                half _AlphaClip;
                half _Cutoff;
            CBUFFER_END

            struct AvatarAttributes
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct AvatarVaryings
            {
                float4 position : SV_POSITION;
                half3 normal : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            AvatarVaryings AvatarVertex(AvatarAttributes input)
            {
                AvatarVaryings output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.normal = TransformObjectToWorldNormal(input.normal);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 AvatarFragment(AvatarVaryings input) : SV_Target
            {
                half4 color = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                if (_AlphaClip > 0.5h)
                    clip(color.a - _Cutoff);

                half lightDirection = dot(normalize(input.normal), GetMainLight().direction);
                half lit = smoothstep(_ShadeThreshold - _ShadeFeather, _ShadeThreshold + _ShadeFeather, lightDirection);
                color.rgb *= lerp(_ShadeColor.rgb, 1.0h, lerp(lit, 1.0h, _FaceLight));
                return color;
            }
            ENDHLSL
        }
    }
}

