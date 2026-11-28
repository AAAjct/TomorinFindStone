Shader "Tomorin/Workshop Throw Trajectory"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "AlphaTest" "RenderType" = "TransparentCutout" }
        Pass
        {
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 position : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float distanceAlongLine : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.position = TransformObjectToHClip(input.position);
                output.distanceAlongLine = input.uv.x;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                clip(0.6 - frac(input.distanceAlongLine * 4.5));
                return half4(1, 1, 1, 1);
            }
            ENDHLSL
        }
    }
}
