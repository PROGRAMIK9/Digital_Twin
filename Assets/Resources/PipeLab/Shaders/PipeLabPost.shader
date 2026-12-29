// Desktop only: ambient occlusion, bloom, height fog and ACES, applied once before the transparent queue
// so panels and text keep their exact colours. Driven by PipeLabPostEffect.cs.
Shader "Hidden/PipeLab/Post"
{
    Properties
    {
        _MainTex("Source", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    #include "PipeLabCommon.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D _PipeLabBloom;
    sampler2D _PipeLabOcclusion;
    sampler2D_float _CameraDepthTexture;
    float4 _PipeLabOcclusionTexel; // xy: size of an occlusion texel
    float4 _PipeLabEye;         // xyz: camera position
    float4 _PipeLabView;        // xy: tangent of half the field of view
    float4x4 _PipeLabCameraToWorld;
    float4 _PipeLabFog;         // x: density per metre, y: falloff per metre, z: longest distance, w: glow towards the sun
    float4x4 _PipeLabPreviousViewProjection;
    float4 _PipeLabMotion;      // x: blur length in frames, 0 when off, y: longest blur as a share of the screen height
    float4 _PipeLabPost;        // x: bloom threshold, y: bloom strength, z: occlusion radius in metres, w: occlusion strength

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;      // for _MainTex
        float2 uvOther : TEXCOORD1; // for every other texture; differs where the platform stores the camera image upside down
    };

    v2f vert(appdata_img v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord.xy;
        o.uvOther = v.texcoord.xy;
    #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0.0) o.uvOther.y = 1.0 - o.uvOther.y;
    #endif
        return o;
    }

    // X right, Y up, Z forward, in metres.
    float3 ViewPosition(float2 uv)
    {
        float eyeDepth = LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0.0, 0.0)).r);
        return float3((uv * 2.0 - 1.0) * _PipeLabView.xy, 1.0) * eyeDepth;
    }

    float Noise(float2 pixel)
    {
        return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
    }

    float4 Box(float2 uv, float2 texel)
    {
        float4 o = texel.xyxy * float4(-1.0, -1.0, 1.0, 1.0);
        return 0.25 * (tex2D(_MainTex, uv + o.xy) + tex2D(_MainTex, uv + o.zy) +
                       tex2D(_MainTex, uv + o.xw) + tex2D(_MainTex, uv + o.zw));
    }
    ENDCG

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        // 0: copy
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return tex2D(_MainTex, i.uv); }
            ENDCG
        }

        // 1: keep only what is brighter than the threshold
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float3 color = min(Box(i.uv, _MainTex_TexelSize.xy * 0.5).rgb, 12.0);
                float peak = max(color.r, max(color.g, color.b));
                return float4(color * (max(peak - _PipeLabPost.x, 0.0) / max(peak, 1e-4)), 1.0);
            }
            ENDCG
        }

        // 2: downsample
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return Box(i.uv, _MainTex_TexelSize.xy); }
            ENDCG
        }

        // 3: upsample, added to the larger level
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return Box(i.uv, _MainTex_TexelSize.xy * 0.5) * 0.7; }
            ENDCG
        }

        // 4: ambient occlusion at half resolution
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #define SAMPLES 8

            float4 frag(v2f i) : SV_Target
            {
                float3 p = ViewPosition(i.uvOther);
                if (p.z > 8.0) return 1.0;

                // The nearer neighbour on each axis gives a clean normal at silhouettes.
                float2 t = _PipeLabOcclusionTexel.xy;
                float3 left = p - ViewPosition(i.uvOther - float2(t.x, 0.0));
                float3 right = ViewPosition(i.uvOther + float2(t.x, 0.0)) - p;
                float3 down = p - ViewPosition(i.uvOther - float2(0.0, t.y));
                float3 up = ViewPosition(i.uvOther + float2(0.0, t.y)) - p;
                float3 dx = abs(left.z) < abs(right.z) ? left : right;
                float3 dy = abs(down.z) < abs(up.z) ? down : up;
                float3 normal = normalize(cross(dy, dx) + float3(0.0, 0.0, -1e-9));

                float radius = _PipeLabPost.z;
                float2 radiusUv = min(radius / (p.z * 2.0 * _PipeLabView.xy), 0.12);
                float angle = Noise(i.pos.xy) * 6.2831853;
                float sum = 0.0;
                for (int k = 0; k < SAMPLES; k++)
                {
                    float turn = angle + k * 2.3999632;
                    float reach = sqrt((k + 0.5) / SAMPLES);
                    float3 toSample = ViewPosition(i.uvOther + float2(cos(turn), sin(turn)) * reach * radiusUv) - p;
                    float squared = dot(toSample, toSample);
                    float nearby = saturate(1.0 - squared / (radius * radius * 2.0));
                    sum += max(0.0, dot(toSample, normal) - 0.002 * p.z) / (squared + 1e-6) * nearby;
                }
                float occlusion = sum * radius / SAMPLES * _PipeLabPost.w;
                return saturate(1.0 - occlusion).xxxx;
            }
            ENDCG
        }

        // 5: combine
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag

            // Exponential height fog, integrated exactly from the eye to the surface.
            float3 ApplyFog(float3 color, float2 uv)
            {
                float3 p = ViewPosition(uv);
                float3 ray = mul((float3x3)_PipeLabCameraToWorld, p);
                float distanceToSurface = length(ray);
                ray /= max(distanceToSurface, 1e-4);
                float eyeHeight = _PipeLabEye.y - _PipeLabFloorY;
                float path = min(distanceToSurface, _PipeLabFog.z);
                if (ray.y < -1e-3 && eyeHeight > 0.0) path = min(path, eyeHeight / -ray.y);

                float climb = _PipeLabFog.y * ray.y;
                float along = abs(climb * path) < 1e-3 ? path : (1.0 - exp(-climb * path)) / climb;
                float amount = 1.0 - exp(-_PipeLabFog.x * exp(-_PipeLabFog.y * max(eyeHeight, 0.0)) * max(along, 0.0));
                float towardsSun = saturate(dot(ray, _PipeLabSunDir.xyz));
                float3 fog = _PipeLabBackdrop.rgb * (1.35 + _PipeLabFog.w * towardsSun * towardsSun * towardsSun);
                return lerp(color, fog, saturate(amount));
            }

            #define BLUR_SAMPLES 6

            // Camera motion only. Things that are not part of the network carry alpha 0 and stay sharp.
            float3 MotionBlur(float4 source, v2f i)
            {
                float3 p = ViewPosition(i.uvOther);
                float4 world = float4(mul((float3x3)_PipeLabCameraToWorld, p) + _PipeLabEye.xyz, 1.0);
                float4 before = mul(_PipeLabPreviousViewProjection, world);
                if (before.w < 0.01) return source.rgb;
                float2 path = (i.uvOther - (before.xy / before.w * 0.5 + 0.5)) * _PipeLabMotion.x;
                float distanceMoved = length(path * float2(_PipeLabView.x / _PipeLabView.y, 1.0));
                path *= min(1.0, _PipeLabMotion.y / max(distanceMoved, 1e-5));
            #if UNITY_UV_STARTS_AT_TOP
                if (_MainTex_TexelSize.y < 0.0) path.y = -path.y;
            #endif
                float4 sum = float4(source.rgb, 1.0);
                float start = Noise(i.pos.xy) - 0.5;
                [unroll]
                for (int k = 0; k < BLUR_SAMPLES; k++)
                {
                    float4 tap = tex2Dlod(_MainTex, float4(i.uv + path * ((k + 0.5 + start) / BLUR_SAMPLES - 0.5), 0.0, 0.0));
                    float weight = step(0.5, tap.a);
                    sum += float4(tap.rgb, 1.0) * weight;
                }
                return sum.rgb / sum.a;
            }

            float4 frag(v2f i) : SV_Target
            {
                float4 source = tex2D(_MainTex, i.uv);
                UNITY_BRANCH
                if (_PipeLabMotion.x > 0.0 && source.a > 0.5) source.rgb = MotionBlur(source, i);
                // Four bilinear taps remove the sampling noise.
                float4 o = _PipeLabOcclusionTexel.xyxy * float4(-1.0, -1.0, 1.0, 1.0);
                float occlusion = 0.25 * (tex2D(_PipeLabOcclusion, i.uvOther + o.xy).r + tex2D(_PipeLabOcclusion, i.uvOther + o.zy).r +
                                          tex2D(_PipeLabOcclusion, i.uvOther + o.xw).r + tex2D(_PipeLabOcclusion, i.uvOther + o.zw).r);
                // Light sources are not darkened by their surroundings.
                float peak = max(source.r, max(source.g, source.b));
                float3 color = source.rgb * lerp(occlusion, 1.0, saturate(peak - 1.0));
                color = ApplyFog(color, i.uvOther);
                color += tex2D(_PipeLabBloom, i.uvOther).rgb * _PipeLabPost.y;
                color = PipeLabAces(color) + (Noise(i.pos.xy) - 0.5) / 400.0;
                return float4(max(color, 0.0), 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
