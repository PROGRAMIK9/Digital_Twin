// Desktop only: studio floor with soft shadows, a planar reflection and caustics near water.
Shader "PipeLab/Floor"
{
    Properties
    {
        _Color("Floor", Color) = (0.20, 0.23, 0.27, 1)
        _LineColor("Grid lines", Color) = (0.682, 0.725, 0.788, 1)
        _Reflectivity("Reflection", Range(0, 1)) = 0.55
        _Blur("Reflection blur (mip)", Range(0, 5)) = 1.2
    }
    SubShader
    {
        // After the parts, so the floor behind them is rejected by depth; still opaque, so it receives shadows.
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+300" }

        Pass
        {
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "PipeLabCommon.cginc"

            #define WATER_SPOTS 8

            sampler2D _PipeLabReflection;
            sampler2D _PipeLabDetail;
            sampler2D _PipeLabCaustics;
            float4 _PipeLabWaterSpots[WATER_SPOTS]; // xy: content position, z: radius, w: strength
            float4 _FloorShape;                     // xy: centre, z: radius, all in content units
            float4 _Color;
            float4 _LineColor;
            float _Reflectivity;
            float _Blur;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 plan : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float4 screen : TEXCOORD2;
                SHADOW_COORDS(3)
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz;
                o.plan = v.vertex.xz * _FloorShape.z * 2.0 + _FloorShape.xy;
                o.screen = ComputeScreenPos(o.pos);
                TRANSFER_SHADOW(o)
                return o;
            }

            float GridLine(float2 plan, float width)
            {
                float2 footprint = max(fwidth(plan), 1e-5);
                float2 distanceToLine = abs(frac(plan - 0.5) - 0.5);
                float2 coverage = 1.0 - smoothstep(width, width + footprint * 1.5, distanceToLine);
                // Fade out before the lines are thinner than a pixel.
                coverage *= saturate(1.0 - footprint * 3.0);
                return max(coverage.x, coverage.y);
            }

            float4 frag(v2f i) : SV_Target
            {
                float radius = length(i.plan - _FloorShape.xy) / max(_FloorShape.z, 1e-3);
                clip(1.0 - radius);

                float4 detail = tex2D(_PipeLabDetail, i.plan * 0.7);
                float shadow = SHADOW_ATTENUATION(i);
                float3 view = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);

                float lines = GridLine(i.plan, 0.012) * 0.12 + GridLine(i.plan * 4.0, 0.02) * 0.025;
                float3 albedo = lerp(_Color.rgb, _LineColor.rgb, saturate(lines)) * (0.9 + 0.2 * detail.w);
                float3 sun = _PipeLabSunColor.rgb * saturate(_PipeLabSunDir.y) * shadow;
                float3 color = albedo * (sun * 0.95 + _PipeLabSky.rgb * 0.55);

                // Caustics: focused sunlight, so they only add to what already reaches the floor.
                float wet = 0.0;
                for (int k = 0; k < WATER_SPOTS; k++)
                {
                    float2 offset = i.plan - _PipeLabWaterSpots[k].xy;
                    float falloff = saturate(1.0 - dot(offset, offset) / max(_PipeLabWaterSpots[k].z * _PipeLabWaterSpots[k].z, 1e-3));
                    wet = max(wet, falloff * falloff * _PipeLabWaterSpots[k].w);
                }
                float caustic = PipeLabCaustic(_PipeLabCaustics, i.plan * 0.8, _Time.y * 2.5);
                color += float3(0.55, 0.9, 1.0) * (caustic * wet * 2.2 * (0.35 + 0.65 * shadow));

                // Planar reflection, slightly broken up by the surface and stronger at grazing angles.
                float2 uv = i.screen.xy / max(i.screen.w, 1e-4);
                uv += (detail.xy - 0.5) * (0.012 + 0.03 * wet);
                float4 mirror = tex2Dlod(_PipeLabReflection, float4(uv, 0.0, _Blur));
                float fresnel = 1.0 - saturate(view.y);
                fresnel = 0.18 + 0.82 * fresnel * fresnel * fresnel;
                float strength = saturate(fresnel * _Reflectivity * (1.0 + wet));
                // Blurring faded colour and coverage alike, so the colour is already weighted by coverage.
                color = color * (1.0 - saturate(mirror.a) * strength) + mirror.rgb * strength;

                // The floor dissolves into the backdrop; the fog in the image effect does the rest.
                color = lerp(color, _PipeLabBackdrop.rgb, smoothstep(0.6, 1.0, radius));
                return float4(PipeLabTone(color, 0.0), 1.0);
            }
            ENDCG
        }

        // Puts the floor in the camera depth texture, which screen-space shadows and occlusion need.
        Pass
        {
            Tags { "LightMode" = "ShadowCaster" }

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"

            struct v2f
            {
                V2F_SHADOW_CASTER;
                float2 disc : TEXCOORD1;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                o.disc = v.vertex.xz * 2.0;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                clip(1.0 - length(i.disc));
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
