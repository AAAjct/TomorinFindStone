Shader "Tomorin/Pyramid Stones"
{
    Properties
    {
        [MainColor] _BaseColor ("Basalt", Color) = (0.52, 0.45, 0.38, 1)
        _DarkColor ("Weathered basalt", Color) = (0.41, 0.34, 0.29, 1)
        _RockSpacing ("Rock spacing", Float) = 0.09
        [HideInInspector] _Settlement ("Settlement", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Name "PyramidStones"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex StoneVertex
            #pragma fragment StoneFragment
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupStone
            #pragma multi_compile_local _ _STONE_DETAIL
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            void SetupStone() {}

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _DarkColor;
                float _RockSpacing;
                float _Settlement;
            CBUFFER_END

            #if defined(_STONE_DETAIL)
            struct Stone
            {
                float3 center;
                uint variation;
            };
            StructuredBuffer<Stone> _VisibleStones;

            float3 RotateY(float3 value, float2 rotation)
            {
                value.xz = float2(value.x * rotation.y - value.z * rotation.x,
                    value.x * rotation.x + value.z * rotation.y);
                return value;
            }

            float3 RotateZ(float3 value, float2 rotation)
            {
                value.xy = float2(value.x * rotation.y - value.y * rotation.x,
                    value.x * rotation.x + value.y * rotation.y);
                return value;
            }
            #endif

            struct Attributes
            {
                float3 position : POSITION;
                #if defined(_STONE_DETAIL)
                uint instance : SV_InstanceID;
                #else
                float3 normal : NORMAL;
                #endif
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                #if defined(_STONE_DETAIL)
                float3 cameraPlane : TEXCOORD0;
                float3 localRay : TEXCOORD1;
                nointerpolation float3 origin : TEXCOORD2;
                nointerpolation float4 shape : TEXCOORD3;
                nointerpolation float2 tilt : TEXCOORD4;
                #else
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                #endif
            };

            Varyings StoneVertex(Attributes input)
            {
                Varyings output;
                #if defined(_STONE_DETAIL)
                Stone stone = _VisibleStones[input.instance];
                uint variant = stone.variation;
                if ((variant & 0x80000000u) != 0)
                    stone.center.y += _Settlement;
                float2 yaw;
                sincos((variant & 1023u) * (6.2831853 / 1024.0), yaw.x, yaw.y);
                float2 tilt;
                sincos((((variant >> 10) & 255u) / 255.0 - 0.5) * 1.5, tilt.x, tilt.y);
                float size = _RockSpacing * (0.86 + (variant & 63u) * 0.0068);
                float radius = size * 0.98;
                float3 center = TransformWorldToView(stone.center);
                float projectionZ = min(-_ProjectionParams.y - 0.001, center.z + radius);
                float2 slope = center.xy / min(center.z, -0.001);
                float2 extent = radius * (1 + abs(slope));
                output.cameraPlane = float3(slope * projectionZ + input.position.xy * extent, projectionZ);
                output.position = mul(UNITY_MATRIX_P, float4(output.cameraPlane, 1));
                output.localRay = RotateZ(RotateY(mul((float3x3)UNITY_MATRIX_I_V, output.cameraPlane), yaw), tilt);
                output.origin = RotateZ(RotateY(_WorldSpaceCameraPos - stone.center, yaw), tilt) / size;
                output.shape = float4(yaw, size, ((variant >> 18) & 255u) / 255.0);
                output.tilt = tilt;
                #else
                output.world = TransformObjectToWorld(input.position);
                output.normal = TransformObjectToWorldNormal(input.normal);
                output.position = TransformWorldToHClip(output.world);
                #endif
                return output;
            }

            #if defined(_STONE_DETAIL)
            struct Fragment
            {
                half4 color : SV_Target;
                #if defined(SHADER_API_D3D11) && defined(UNITY_REVERSED_Z)
                float depth : SV_DepthLessEqual;
                #else
                float depth : SV_Depth;
                #endif
            };

            Fragment StoneFragment(Varyings input)
            {
                // The quad bounds the stone. Intersect a clipped ellipsoid to shade its real depth and facets.
                float inverseLength = rsqrt(dot(input.cameraPlane, input.cameraPlane));
                float variation = input.shape.w - 0.5;
                float3 axes = float3(1.21 + 0.21 * variation, 1.63 - 0.32 * variation, 1.22 - 0.20 * variation);
                float3 origin = input.origin * axes;
                float3 direction = input.localRay * inverseLength * axes;
                float inverseSlope = rcp(dot(direction, direction));
                float closest = -dot(origin, direction) * inverseSlope;
                float3 offset = origin + direction * closest;
                float discriminant = 1 - dot(offset, offset);
                clip(discriminant);
                float root = sqrt(max(0, discriminant) * inverseSlope);

                float3 inverseDirection = 1 / (sign(direction + 1e-8) * max(abs(direction), 0.00001));
                float3 limits = float3(0.78 + variation * 0.16, 0.73 - variation * 0.22, 0.80);
                float3 shiftedOrigin = origin - variation * float3(0.22, -0.18, 0.19);
                float3 box0 = (-limits - shiftedOrigin) * inverseDirection;
                float3 box1 = (limits - shiftedOrigin) * inverseDirection;
                float3 entry = min(box0, box1);
                float3 exit = max(box0, box1);
                float boxEntry = max(entry.x, max(entry.y, entry.z));
                float boxExit = min(exit.x, min(exit.y, exit.z));
                float distance = max(closest - root, boxEntry);
                clip(min(closest + root, boxExit) - max(0.0, distance));

                float3 local = origin + direction * distance;
                float3 normal = normalize(local * axes);
                if (boxEntry > closest - root)
                {
                    float3 side = step(boxEntry - 0.0001, entry);
                    normal = -side * sign(direction);
                }
                else
                {
                    // Merge some of the smoothly varying normals into angular mineral faces.
                    float3 face = normalize(floor(normal * 2.5 + 0.5));
                    normal = normalize(lerp(normal, face, 0.69));
                }
                normal = RotateZ(normal, float2(-input.tilt.x, input.tilt.y));
                normal = RotateY(normal, float2(-input.shape.x, input.shape.y));
                half lit = saturate(dot(normal, GetMainLight().direction));
                half3 color = lerp(_DarkColor.rgb, _BaseColor.rgb, smoothstep(0.10, 0.48, input.shape.w));
                float3 hitView = input.cameraPlane * (distance * input.shape.z * inverseLength);
                float4 hitClip = mul(UNITY_MATRIX_P, float4(hitView, 1));
                Fragment output;
                output.color = half4(color * (0.55h + 0.63h * lit), 1);
                output.depth = hitClip.z / hitClip.w;
                #if !defined(UNITY_REVERSED_Z)
                output.depth = lerp(UNITY_NEAR_CLIP_VALUE < 0 ? 0.5 : 0.0, 1, output.depth);
                #endif
                return output;
            }
            #else
            float Grain(float2 value)
            {
                float3 p = frac(value.xyx * float3(0.1031, 0.11369, 0.13787));
                p += dot(p, p.yzx + 19.19);
                return frac((p.x + p.y) * p.z);
            }

            half4 StoneFragment(Varyings input) : SV_Target
            {
                float2 world = input.world.xz / _RockSpacing;
                float2 skew = float2(world.x + 0.37 * world.y, world.y - 0.51 * world.x);
                float2 tile = floor(skew);
                float2 t = smoothstep(0, 1, frac(skew));
                float grain = lerp(lerp(Grain(tile), Grain(tile + float2(1, 0)), t.x),
                    lerp(Grain(tile + float2(0, 1)), Grain(tile + 1), t.x), t.y);
                float2 footprint = fwidth(skew);
                grain = lerp(grain, 0.5, saturate(max(footprint.x, footprint.y)));
                half3 color = lerp(_DarkColor.rgb, _BaseColor.rgb, 0.22h) * lerp(0.67h, 0.91h, grain);
                return half4(color * (0.84h + 0.16h * saturate(input.normal.y)), 1);
            }
            #endif
            ENDHLSL
        }
    }
}
