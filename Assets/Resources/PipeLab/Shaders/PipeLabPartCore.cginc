#ifndef PIPELAB_PART_CORE_INCLUDED
#define PIPELAB_PART_CORE_INCLUDED

// Shared by the lit pass and the planar reflection pass (PIPELAB_REFLECTION_PASS).
#include "UnityCG.cginc"
#include "AutoLight.cginc"
#include "PipeLabCommon.cginc"

// Headsets have no shadow map; parts shade each other with capsules instead.
#if !defined(PIPELAB_DESKTOP) && !defined(PIPELAB_REFLECTION_PASS)
#define PIPELAB_CAPSULE_SHADOWS
#include "PipeLabCapsules.cginc"
#endif

sampler2D _PipeLabDetail;     // xy: normal, z: roughness, w: cavity
sampler2D _PipeLabCaustics;
samplerCUBE _PipeLabEnv;      // each mip is the studio at a higher roughness
float _PipeLabEnvMips;
float4 _PipeLabMirrorEye;

float _Metallic;
float _Roughness;
float _DetailTiling;
float _DetailStretch;
float _NormalStrength;
float _RoughVariation;
float _Cavity;
float _Translucency;
float _Rim;
float _ToneInShader;

UNITY_INSTANCING_BUFFER_START(Props)
    UNITY_DEFINE_INSTANCED_PROP(float4, _Color)
    UNITY_DEFINE_INSTANCED_PROP(float4, _EmissiveColor) // a: highlight strength, set while selected or faulty
    UNITY_DEFINE_INSTANCED_PROP(float4, _PipeLabShadowers) // xyz: capsule indices, -1 for none; w: part of the network
    UNITY_DEFINE_INSTANCED_PROP(float4, _PipeLabFlow)      // content space: xyz direction, w speed in units per second
    UNITY_DEFINE_INSTANCED_PROP(float4, _PipeLabFlowStart) // xyz: inlet, w: time it started, or minus the time it stopped
    UNITY_DEFINE_INSTANCED_PROP(float4, _PipeLabFlowShape) // x: distance from the axis that carries water, y: phase
UNITY_INSTANCING_BUFFER_END(Props)

struct PartInput
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct PartVaryings
{
    float4 pos : SV_POSITION;
    float4 worldPos : TEXCOORD0;     // w: object to world normal scale
    float3 worldNormal : TEXCOORD1;
    float3 detailPos : TEXCOORD2;
    float3 detailNormal : TEXCOORD3;
#if !defined(PIPELAB_REFLECTION_PASS)
    SHADOW_COORDS(4)
#endif
    float3 contentPos : TEXCOORD5;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

PartVaryings PartVertex(PartInput v)
{
    PartVaryings o;
    UNITY_INITIALIZE_OUTPUT(PartVaryings, o);
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_TRANSFER_INSTANCE_ID(v, o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

    o.pos = UnityObjectToClipPos(v.vertex);
    o.worldPos.xyz = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz;
    o.worldNormal = UnityObjectToWorldNormal(v.normal);

    // The surface texture sticks to the part and keeps one size, whatever scale the mesh was stretched to.
    float3 axisScale = float3(
        length(float3(unity_ObjectToWorld[0].x, unity_ObjectToWorld[1].x, unity_ObjectToWorld[2].x)),
        length(float3(unity_ObjectToWorld[0].y, unity_ObjectToWorld[1].y, unity_ObjectToWorld[2].y)),
        length(float3(unity_ObjectToWorld[0].z, unity_ObjectToWorld[1].z, unity_ObjectToWorld[2].z)));
    axisScale = max(axisScale, 1e-5);
    o.worldPos.w = 1.0 / axisScale.x;
    o.detailPos = v.vertex.xyz * axisScale / max(_PipeLabScale, 1e-3);
    o.detailNormal = v.normal / axisScale;
#if !defined(PIPELAB_REFLECTION_PASS)
    TRANSFER_SHADOW(o)
#endif
    o.contentPos = mul(_PipeLabWorldToContent, float4(o.worldPos.xyz, 1.0)).xyz;
    return o;
}

// Returns roughness (x) and cavity (y) detail, and a small normal offset in the space of p.
float2 SampleDetail(float3 p, float3 normal, out float3 bump)
{
    p *= _DetailTiling;
    p.x *= _DetailStretch;
    float3 weight = abs(normal);
#if defined(PIPELAB_DESKTOP)
    // Full triplanar blend.
    weight = weight * weight;
    weight = weight * weight;
    weight /= max(weight.x + weight.y + weight.z, 1e-4);
    float4 sx = tex2D(_PipeLabDetail, p.zy);
    float4 sy = tex2D(_PipeLabDetail, p.xz);
    float4 sz = tex2D(_PipeLabDetail, p.xy);
    sx.xy = sx.xy * 2.0 - 1.0;
    sy.xy = sy.xy * 2.0 - 1.0;
    sz.xy = sz.xy * 2.0 - 1.0;
    bump = float3(0.0, sx.y, sx.x) * weight.x + float3(sy.x, 0.0, sy.y) * weight.y + float3(sz.x, sz.y, 0.0) * weight.z;
    return sx.zw * weight.x + sy.zw * weight.y + sz.zw * weight.z;
#else
    // One sample on the dominant axis. Explicit gradients avoid a mip seam where the axis changes.
    float3 dx = ddx(p);
    float3 dy = ddy(p);
    float useX = step(weight.y, weight.x) * step(weight.z, weight.x);
    float useY = (1.0 - useX) * step(weight.z, weight.y);
    float useZ = 1.0 - useX - useY;
    float4 s = tex2Dgrad(_PipeLabDetail,
        p.zy * useX + p.xz * useY + p.xy * useZ,
        dx.zy * useX + dx.xz * useY + dx.xy * useZ,
        dy.zy * useX + dy.xz * useY + dy.xy * useZ);
    s.xy = s.xy * 2.0 - 1.0;
    bump = float3(0.0, s.y, s.x) * useX + float3(s.x, 0.0, s.y) * useY + float3(s.x, s.y, 0.0) * useZ;
    return s.zw;
#endif
}

// Split-sum environment term without a lookup table (Karis).
float3 EnvironmentBrdf(float3 f0, float roughness, float ndv)
{
    float4 r = roughness * float4(-1.0, -0.0275, -0.572, 0.022) + float4(1.0, 0.0425, 1.04, -0.04);
    float a = min(r.x * r.x, exp2(-9.28 * ndv)) * r.x + r.y;
    float2 ab = float2(-1.04, 1.04) * a + r.zw;
    return f0 * ab.x + ab.y;
}

// Water moving behind the wall, as if the part were a little see-through: a cool body where the surface faces the eye,
// and light carried along with the flow. Two layers at different depths slide over each other when the head moves.
float3 WaterInside(float3 color, float3 p, float3 worldNormal, float3 worldView, float ndv, float wobble)
{
    float4 flow = UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabFlow);
    float4 start = UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabFlowStart);
    float4 shape = UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabFlowShape);
    float since = _PipeLabClock - abs(start.w);
    float amount = start.w > 0.0 ? saturate(since * 1.1) : 1.0 - saturate(since * 1.6);
    float3 fromInlet = p - start.xyz;
    float3 axis = normalize(flow.xyz);
    // Levers, stems and gauges are too far from the path to hold water.
    amount *= 1.0 - smoothstep(shape.x * 0.85, shape.x, length(fromInlet - axis * dot(fromInlet, axis)));
    amount *= smoothstep(0.1, 0.8, ndv);

    float3 normal = normalize(mul((float3x3)_PipeLabWorldToContent, worldNormal));
    float3 view = normalize(mul((float3x3)_PipeLabWorldToContent, worldView));
    float3 side = normalize(cross(axis, abs(axis.y) > 0.9 ? float3(1.0, 0.0, 0.0) : float3(0.0, 1.0, 0.0)));
    float around = atan2(dot(normal, side), dot(normal, cross(side, axis))) * 0.15915494 + wobble;
    float along = dot(fromInlet, flow.xyz) - (flow.w * _PipeLabClock + shape.y);
    float lean = dot(view, axis);
    // The seam behind the angle would spoil automatic mip selection.
    float lod = max(0.0, log2(length(fwidth(p)) * 300.0));
    float near = tex2Dlod(_PipeLabCaustics, float4(along * 0.36 - lean * 0.02, around * 2.0, 0.0, lod)).r;
    float deep = tex2Dlod(_PipeLabCaustics, float4(along * 0.27 - lean * 0.07 + 0.4, around + 0.31, 0.0, lod)).r;
    float light = near * 0.5 + deep * 0.6;
    light = light * light * 1.3;

    float3 body = lerp(float3(0.03, 0.15, 0.25), float3(0.14, 0.4, 0.55), normal.y * 0.5 + 0.5);
    return lerp(color, body, amount * 0.1) + float3(0.25, 0.62, 1.0) * (light * amount * 0.24);
}

float4 PartFragment(PartVaryings i) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(i);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

    float4 base = UNITY_ACCESS_INSTANCED_PROP(Props, _Color);
    float4 glow = UNITY_ACCESS_INSTANCED_PROP(Props, _EmissiveColor);
    float3 worldPos = i.worldPos.xyz;

#if defined(PIPELAB_REFLECTION_PASS)
    clip(worldPos.y - _PipeLabFloorY);
    float3 view = normalize(_PipeLabMirrorEye.xyz - worldPos);
    float shadow = 1.0;
#else
    float3 view = normalize(_WorldSpaceCameraPos.xyz - worldPos);
    float shadow = SHADOW_ATTENUATION(i);
#endif

#if defined(PIPELAB_CAPSULE_SHADOWS)
    float3 shadowers = UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabShadowers).xyz;
    [loop]
    for (int k = 0; k < 3; k++)
    {
        if (shadowers.x < 0.0) break;
        int index = (int)(shadowers.x + 0.5);
        shadow = min(shadow, CapsuleLight(i.contentPos, _PipeLabCapsuleA[index], _PipeLabCapsuleB[index].xyz));
        shadowers = float3(shadowers.yz, -1.0);
    }
#endif

    // Normal, roughness and cavity detail.
    float3 bump;
    float2 detail = SampleDetail(i.detailPos, i.detailNormal, bump);
    float3 normal = normalize(i.worldNormal) + mul((float3x3)unity_ObjectToWorld, bump) * (i.worldPos.w * _NormalStrength);
    normal = normalize(normal);
    float roughness = clamp(_Roughness + (detail.x - 0.5) * _RoughVariation, 0.06, 1.0);

    // Ambient occlusion: fine cavities, plus undersides that sit close to the floor.
    float height = abs(worldPos.y - _PipeLabFloorY) / max(_PipeLabScale, 1e-3);
    float contact = saturate(0.35 + height * 1.2);
    float occlusion = lerp(1.0, detail.y, _Cavity) * lerp(1.0, contact, saturate(0.5 - normal.y * 0.5));
#if defined(PIPELAB_CAPSULE_SHADOWS)
    // Metal shows mostly reflections, so a shadow has to dim those a little as well.
    occlusion *= 0.55 + 0.45 * shadow;
#endif

    float3 light = _PipeLabSunDir.xyz;
    float3 halfway = normalize(light + view);
    float ndv = saturate(dot(normal, view));
    float ndl = dot(normal, light);
    float ndh = saturate(dot(normal, halfway));
    float ldh = saturate(dot(light, halfway));

    float3 diffuse = base.rgb * (1.0 - _Metallic);
    float3 f0 = lerp(float3(0.04, 0.04, 0.04), base.rgb, _Metallic);

    // Light bleeds past the shadow line and through thin walls in plastic and glass.
    float wrap = _Translucency * 0.5;
    float lit = saturate((ndl + wrap) / (1.0 + wrap));
    float through = saturate(dot(view, -normalize(light + normal * 0.4)));
    through = through * through * through * _Translucency;

    // GGX highlight with an approximate visibility term.
    float a2 = roughness * roughness;
    a2 = a2 * a2;
    float denominator = ndh * ndh * (a2 - 1.0) + 1.0;
    float highlight = a2 / max(denominator * denominator * max(0.1, ldh * ldh) * (roughness + 0.5) * 4.0, 1e-4);
    highlight = min(highlight, 16.0) * saturate(ndl);

    float3 color = (diffuse * (lit + through) + f0 * highlight) * _PipeLabSunColor.rgb * shadow;
    color += diffuse * lerp(_PipeLabGround.rgb, _PipeLabSky.rgb, normal.y * 0.5 + 0.5) * occlusion;
    float3 studio = texCUBElod(_PipeLabEnv, float4(reflect(-view, normal), roughness * _PipeLabEnvMips)).rgb;
    color += studio * EnvironmentBrdf(f0, roughness, ndv) * occlusion;

    // Edges bend sharply. A thin satin highlight there is what makes small bevels read.
    float bend = length(fwidth(i.worldNormal)) / max(length(fwidth(i.contentPos)), 1e-5);
    color += studio * (smoothstep(18.0, 60.0, bend) * 0.22 * shadow);

#if !defined(PIPELAB_WATER)
    UNITY_BRANCH
    if (UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabFlow).w > 0.0)
        color = WaterInside(color, i.contentPos, i.worldNormal, view, ndv, bump.y * 0.02);
#endif

    // Fresnel rim, which also outlines whatever is highlighted.
    float edge = 1.0 - ndv;
    float edge2 = edge * edge;
    color += _PipeLabSky.rgb * (edge2 * edge * _Rim);
    float pulse = 0.85 + 0.15 * sin(_Time.y * 2.5);
    // Highlighted parts are outlined rather than painted over.
    float3 emission = glow.rgb * lerp(1.0, (0.25 + edge2 * 3.2) * pulse, saturate(glow.a));
#if defined(PIPELAB_WATER)
    emission *= 0.55 + 1.9 * PipeLabCaustic(_PipeLabCaustics, i.detailPos.xy + i.detailPos.zz * 0.7, _Time.y * 6.0);
#endif
    color += emission;

    float alpha = saturate(base.a + edge2 * 0.5 * (1.0 - base.a));
#if defined(PIPELAB_REFLECTION_PASS)
    return float4(min(color, 24.0), 1.0);
#else
#if defined(PIPELAB_DESKTOP) && !defined(PIPELAB_WATER)
    // Opaque parts do not blend, so alpha is free to tell the image effect what may be motion blurred.
    alpha = lerp(alpha, UNITY_ACCESS_INSTANCED_PROP(Props, _PipeLabShadowers).w, step(0.999, base.a));
#endif
    return float4(PipeLabTone(color, _ToneInShader), alpha);
#endif
}

#endif
