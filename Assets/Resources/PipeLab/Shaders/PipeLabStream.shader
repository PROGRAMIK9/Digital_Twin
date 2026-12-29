// Water leaving a tap, an open end or a burst: the stream, loose drops, the splash and its ripples, all in one mesh.
// The vertex shader works out the whole shape from a few values, so the CPU does nothing while water runs.
// Mesh: vertex.x = place along the stream (0..1), vertex.y = kind, uv = angle or quad corner, uv2.x = drop number.
Shader "PipeLab/Stream"
{
    Properties
    {
        _StreamOrigin("Origin (XYZ), radius (W)", Vector) = (0, 1, 0, 0.05)
        _StreamVelocity("Velocity (XYZ), time to land (W)", Vector) = (0, -1, 0, 0.5)
        _StreamState("Start, stop, spread, floor height", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            // Premultiplied, so the bright parts also add up on a see-through display.
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile __ PIPELAB_DESKTOP
            #include "UnityCG.cginc"
            #include "PipeLabCommon.cginc"

            #define GRAVITY 6.0         // content units per second squared; PipeLabWater.cs uses the same value
            #define BEAD_SECONDS 0.05   // time between the beads a stream breaks into
            #define RIPPLE_RADIUS 0.8

            sampler2D _PipeLabCaustics;
            samplerCUBE _PipeLabEnv;
            float _PipeLabEnvMips;

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _StreamOrigin)
                UNITY_DEFINE_INSTANCED_PROP(float4, _StreamVelocity)
                UNITY_DEFINE_INSTANCED_PROP(float4, _StreamState)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 normal : TEXCOORD1;   // tube only
                float4 look : TEXCOORD2;     // xy: quad corner or foam pattern, z: foam, w: opacity
                float kind : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float3 Hash3(float n)
            {
                return frac(sin(float3(n, n + 17.3, n + 41.7) * 12.9898) * 43758.547);
            }

            // Where water is, t seconds after it left the port.
            float3 StreamPoint(float3 origin, float3 velocity, float3 side, float t)
            {
                float emitted = _PipeLabClock - t;
                float3 p = origin + velocity * t;
                p.y -= 0.5 * GRAVITY * t * t;
                return p + side * (sin(emitted * 7.0) * 0.6 + sin(emitted * 11.3 + 1.7) * 0.4) * 0.035 * t;
            }

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float4 origin = UNITY_ACCESS_INSTANCED_PROP(Props, _StreamOrigin);
                float4 velocity = UNITY_ACCESS_INSTANCED_PROP(Props, _StreamVelocity);
                float4 state = UNITY_ACCESS_INSTANCED_PROP(Props, _StreamState);
                float landing = max(velocity.w, 0.01);
                float spread = state.z;
                float sinceStart = _PipeLabClock - state.x;
                float sinceStop = state.y > 0.0 ? _PipeLabClock - state.y : -1.0;
                float seed = dot(origin.xyz, float3(3.1, 7.7, 5.3));

                // Always across the plane the water falls in, so the tube never twists.
                float3 side = cross(velocity.xyz, float3(0.0, 1.0, 0.0));
                side = dot(side, side) > 1e-4 ? normalize(side) : float3(1.0, 0.0, 0.0);
                float3 land = origin.xyz + velocity.xyz * landing;
                land.y = state.w;

                float kind = v.vertex.y;
                float3 content;
                float3 normal = float3(0.0, 1.0, 0.0);
                float size = 0.0;
                bool billboard = false;
                o.kind = kind;
                o.look = float4(v.uv, 0.0, 1.0);

                if (kind < 0.5)
                {
                    float last = min(landing, sinceStart);
                    float first = max(0.0, sinceStop);
                    float t = clamp(v.vertex.x * landing, min(first, last), max(last, 0.0));
                    float3 speed = velocity.xyz - float3(0.0, GRAVITY * t, 0.0);
                    float fall = t / landing;
                    // The same amount of water passes everywhere, so faster water is thinner.
                    float radius = origin.w * sqrt(clamp(length(velocity.xyz) / max(length(speed), 1e-3), 0.22, 1.0));
                    float body = radius;
                    radius += spread * t * 0.45;
                    // Surface tension pinches the far end into beads that travel with the water.
                    float emitted = _PipeLabClock - t;
                    float across = frac(emitted / BEAD_SECONDS) * 2.0 - 1.0;
                    float bead = smoothstep(0.6, 1.0, fall) * (1.0 - saturate(spread * 4.0));
                    float round = sqrt(max(0.0, 1.0 - across * across));
                    radius *= lerp(1.0 + 0.07 * sin(emitted * 47.0) * saturate(fall * 4.0), 1.45 * round, bead);
                    // Rounded front while it starts, and rounded end while it stops.
                    radius *= sqrt(saturate((last - t) / 0.05 + step(landing, sinceStart)));
                    radius *= sinceStop > 0.0 ? sqrt(saturate((t - first) / 0.08)) : 1.0;
                    radius *= step(first, last) * step(0.0, sinceStart);

                    float3 along = normalize(speed + float3(1e-4, 0.0, 0.0));
                    side = normalize(side - along * dot(side, along));
                    float3 top = cross(side, along);
                    float turn = v.uv.x * 6.2831853;
                    float3 radial = side * cos(turn) + top * sin(turn);
                    content = StreamPoint(origin.xyz, velocity.xyz, side, t) + radial * radius;
                    normal = normalize(radial * lerp(1.0, round + 0.05, bead) - along * (across * bead));
                    o.look = float4(v.uv.x * 2.0, emitted * 1.6, saturate(fall * 0.55 + spread * 2.5),
                        lerp(1.0, 0.4, saturate(spread * 2.0)) * pow(saturate(body / max(radius, 1e-4)), 0.45));
                }
                else if (kind < 1.5)
                {
                    // Loose drops that left the stream.
                    float number = v.uv2.x;
                    float cycle = _PipeLabClock / landing + Hash3(number + seed).x;
                    float t = frac(cycle) * landing;
                    float3 random = Hash3(number * 3.7 + floor(cycle) * 1.3 + seed);
                    float emitted = _PipeLabClock - t;
                    float shown = step(state.x, emitted) * (state.y > 0.0 ? step(emitted, state.y) : 1.0);
                    shown *= step(spread > 0.0 ? 0.03 : landing * 0.55, t);
                    content = StreamPoint(origin.xyz, velocity.xyz, side, t) + (random - 0.5) * t * (0.12 + spread * 2.2);
                    content.y = max(content.y, state.w);
                    size = origin.w * (0.22 + 0.4 * random.x * random.y) * shown;
                    billboard = true;
                }
                else if (kind < 2.5)
                {
                    // Drops thrown up where the water lands.
                    float number = v.uv2.x;
                    float cycle = _PipeLabClock / 0.42 + Hash3(number * 1.9 + seed).y;
                    float t = frac(cycle) * 0.42;
                    float3 random = Hash3(number * 5.3 + floor(cycle) * 2.1 + seed);
                    float emitted = _PipeLabClock - t - landing;
                    float shown = step(state.x, emitted) * (state.y > 0.0 ? step(emitted, state.y) : 1.0);
                    float turn = random.x * 6.2831853;
                    content = land + float3(cos(turn), 0.0, sin(turn)) * (0.25 + 0.75 * random.y) * t;
                    content.y += max(0.0, (0.7 + 0.8 * random.z) * t - 0.5 * GRAVITY * t * t);
                    size = min(origin.w, 0.06) * (0.2 + 0.3 * random.z) * (1.0 - frac(cycle) * 0.6) * shown;
                    billboard = true;
                }
                else
                {
                    float shown = saturate((sinceStart - landing) / 0.5) * (sinceStop > 0.0 ? 1.0 - saturate((sinceStop - landing) / 0.7) : 1.0);
                    content = land + float3(v.uv.x, 0.0, v.uv.y) * RIPPLE_RADIUS * step(0.001, shown);
                    content.y += 0.012;
                    o.look.w = shown;
                }

                float3 world = mul(unity_ObjectToWorld, float4(content, 1.0)).xyz;
                if (billboard)
                {
                    // Turned to the eye that sees it.
                    size *= _PipeLabScale;
                    world += (UNITY_MATRIX_V[0].xyz * v.uv.x + UNITY_MATRIX_V[1].xyz * v.uv.y) * size;
                }
                o.worldPos = world;
                o.normal = UnityObjectToWorldNormal(normal);
                o.pos = mul(UNITY_MATRIX_VP, float4(world, 1.0));
                return o;
            }

            float4 Ripples(v2f i)
            {
                float reach = length(i.look.xy);
                clip(1.0 - reach);
                float broken = tex2D(_PipeLabCaustics, i.look.xy * 0.5 + _PipeLabClock * float2(0.05, 0.03)).r;
                float light = 0.0;
                for (int k = 0; k < 3; k++)
                {
                    float age = frac(_PipeLabClock * 0.8 + k / 3.0);
                    float offset = (reach - age) / (0.035 + 0.05 * age);
                    light += exp(-offset * offset) * (1.0 - age) * (1.0 - age);
                }
                light *= 0.5 + 0.5 * broken;
                light += exp(-reach * reach * 45.0) * (0.35 + 0.45 * broken);
                light = saturate(light * 0.55) * i.look.w * (1.0 - reach);
                return float4(float3(0.72, 0.9, 1.0) * light, light * 0.35);
            }

            float4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                if (i.kind > 2.5) return Ripples(i);

                float3 view = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 normal;
                float foam = 0.0;
                if (i.kind < 0.5)
                {
                    normal = normalize(i.normal);
                    clip(dot(normal, view) + 0.02);
                    float pattern = PipeLabCaustic(_PipeLabCaustics, i.look.xy, 0.0);
                    foam = saturate(pattern * 1.5 - 0.15) * i.look.z;
                    // Small waves, so reflections run along the stream.
                    normal = normalize(normal + (pattern - 0.4) * 0.35 * float3(0.3, 1.0, -0.2));
                }
                else
                {
                    float r2 = dot(i.look.xy, i.look.xy);
                    clip(1.0 - r2);
                    normal = UNITY_MATRIX_V[0].xyz * i.look.x + UNITY_MATRIX_V[1].xyz * i.look.y + UNITY_MATRIX_V[2].xyz * sqrt(1.0 - r2);
                }

                float ndv = saturate(dot(normal, view));
                float edge = 1.0 - ndv;
                float fresnel = 0.03 + 0.97 * edge * edge * edge;
                float3 mirrored = texCUBElod(_PipeLabEnv, float4(reflect(-view, normal), 0.12 * _PipeLabEnvMips)).rgb;
            #if defined(PIPELAB_DESKTOP)
                // Bends the studio behind the water. The scene itself is not refracted, which would need a screen copy.
                float3 behind = texCUBElod(_PipeLabEnv, float4(refract(-view, normal, 0.75), 0.35 * _PipeLabEnvMips)).rgb;
            #else
                float3 behind = _PipeLabSky.rgb * (0.7 + 0.6 * saturate(normal.y * 0.5 + 0.5));
            #endif
                float3 color = behind * float3(0.5, 0.82, 0.95) + mirrored * fresnel;
                float3 halfway = normalize(_PipeLabSunDir.xyz + view);
                float glint = saturate(dot(normal, halfway));
                glint *= glint; glint *= glint; glint *= glint; glint *= glint; glint *= glint;
                color += _PipeLabSunColor.rgb * glint * 1.2;
                color = lerp(color, float3(0.82, 0.93, 1.0), foam * 0.8);
                float alpha = saturate(0.38 + fresnel * 0.6 + foam * 0.5 + glint) * i.look.w;
                return float4(PipeLabTone(color, 1.0) * alpha, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}
