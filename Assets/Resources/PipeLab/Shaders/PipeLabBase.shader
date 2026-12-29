// Headset only: a dim glowing disc below the network. A see-through display can only add light, so shadows are
// made by leaving light out of this disc. It fades to black, which is transparent there, at its edge.
Shader "PipeLab/Base"
{
    Properties
    {
        _Glow("Glow (linear)", Vector) = (0.03, 0.075, 0.12, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-100" "IgnoreProjector" = "True" }

        Pass
        {
            Blend One One
            ZWrite Off

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "PipeLabCommon.cginc"
            #include "PipeLabCapsules.cginc"

            float4 _FloorShape; // xy: centre, z: radius, w: height, in content units
            float4 _Glow;

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 discLight : TEXCOORD0; // xy: position on the unit disc, z: sunlight
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // Shadows are calculated per vertex: the grid is finer than the pipes are thick, and pixels stay cheap.
            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                float2 disc = v.vertex.xz * 2.0;
                float3 p = float3(disc.x * _FloorShape.z + _FloorShape.x, _FloorShape.w, disc.y * _FloorShape.z + _FloorShape.y);
                float light = 1.0;
                int count = (int)_PipeLabCapsuleCount;
                [loop]
                for (int k = 0; k < count; k++)
                    light = min(light, CapsuleLight(p, _PipeLabCapsuleA[k], _PipeLabCapsuleB[k].xyz));
                o.discLight = float3(disc, light);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float fade = saturate(1.0 - dot(i.discLight.xy, i.discLight.xy));
                float3 color = _Glow.rgb * (fade * fade * (0.12 + 0.88 * i.discLight.z));
                // Hides the steps a display would show in such a dark gradient. Never lifts true black.
                float noise = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
                color *= 0.94 + 0.12 * noise;
                return float4(color, 0.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
