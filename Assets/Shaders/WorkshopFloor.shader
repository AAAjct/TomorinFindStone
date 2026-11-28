Shader "Tomorin/Workshop Floor"
{
    Properties
    {
        [MainTexture] _BaseMap ("Surface Texture", 2D) = "gray" {}
        [MainColor] _BaseColor ("Surface Tint", Color) = (0.30, 0.35, 0.38, 1)
        _SeamColor ("Joints", Color) = (0.15, 0.19, 0.21, 1)
        _Wall ("Wall Surface", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }
        Pass
        {
            Name "WorkshopSurface"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex SurfaceVertex
            #pragma fragment SurfaceFragment
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half4 _SeamColor;
                half _Wall;
            CBUFFER_END

            struct Attributes
            {
                float3 position : POSITION;
                float3 normal : NORMAL;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float localX : TEXCOORD2;
                half fog : TEXCOORD3;
            };

            Varyings SurfaceVertex(Attributes input)
            {
                Varyings output;
                output.world = TransformObjectToWorld(input.position);
                output.position = TransformWorldToHClip(output.world);
                output.normal = TransformObjectToWorldNormal(input.normal);
                output.localX = input.position.x;
                output.fog = ComputeFogFactor(output.position.z);
                return output;
            }

            float Band(float distance, float halfWidth, float pixel)
            {
                pixel = max(pixel, 0.00001);
                return saturate((halfWidth + pixel * 0.5 - abs(distance)) / pixel)
                     - saturate((-halfWidth + pixel * 0.5 - abs(distance)) / pixel);
            }

            float Joint(float coordinate, float spacing, float halfWidth, float pixel)
            {
                return Band((frac(coordinate / spacing + 0.5) - 0.5) * spacing, halfWidth, pixel);
            }

            half4 SurfaceFragment(Varyings input) : SV_Target
            {
                half3 normal = normalize(input.normal);
                half3 color;
                if (_Wall > 0.5)
                {
                    // Use the long wall axis regardless of which boundary this mesh belongs to.
                    float axis = abs(normal.z) > abs(normal.x) ? input.world.x : input.world.z;
                    float2 rock = TRANSFORM_TEX(float2(axis, input.world.y), _BaseMap);
                    color = _BaseColor.rgb * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, rock).rgb;
                }
                else
                {
                    float2 ground = input.world.xz;
                    float row = floor(ground.y / 4.0);
                    float slabX = ground.x + 2.8 * fmod(row, 2);
                    float slab = frac(sin(dot(float2(floor(slabX / 5.6), row), float2(43.3, 61.7))) * 1723.4);
                    half3 grain = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, ground * 0.24).rgb;
                    color = _BaseColor.rgb * (0.80 + grain * 0.42) * lerp(0.89, 1.12, slab);
                    float seams = max(Joint(ground.y, 4, 0.018, fwidth(ground.y)), Joint(slabX, 5.6, 0.023, fwidth(ground.x)));
                    color = lerp(color, _SeamColor.rgb, seams * 0.62);

                    float edge = abs(input.localX);
                    float edgePixel = fwidth(input.localX);
                    float channel = Band(edge - 0.463, 0.0030, edgePixel);
                    float grate = Joint(ground.y, 0.22, 0.031, fwidth(ground.y));
                    half3 drain = lerp(half3(0.065, 0.09, 0.105), half3(0.21, 0.25, 0.26), grate);
                    color = lerp(color, drain, channel);
                    float paint = Band(edge - 0.452, 0.0012, edgePixel);
                    float dash = Joint(ground.y, 3.2, 0.85, fwidth(ground.y));
                    color = lerp(color, half3(0.51, 0.31, 0.10), paint * dash * (0.52 + grain.r * 0.41));
                }

                half light = 0.73h + 0.27h * saturate(dot(normal, half3(-0.39h, 0.79h, -0.47h)));
                if (_Wall > 0.5)
                    light = lerp(light, 1.0h, 0.76h);
                return half4(MixFog(color * light, input.fog), 1);
            }
            ENDHLSL
        }
    }
}
