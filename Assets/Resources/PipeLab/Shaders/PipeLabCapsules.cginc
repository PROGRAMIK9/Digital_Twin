#ifndef PIPELAB_CAPSULES_INCLUDED
#define PIPELAB_CAPSULES_INCLUDED

// Calculated shadows for headsets. Everything here is in content space (website units).
#define PIPELAB_MAX_CAPSULES 32

float4 _PipeLabCapsuleA[PIPELAB_MAX_CAPSULES]; // xyz: one end, w: radius
float4 _PipeLabCapsuleB[PIPELAB_MAX_CAPSULES]; // xyz: other end
float _PipeLabCapsuleCount;
float4 _PipeLabContentSun;                     // xyz: towards the light, normalised

// Light that passes one capsule on its way to p: 1 is all of it. The edge softens with distance.
float CapsuleLight(float3 p, float4 a, float3 b)
{
    float3 sun = _PipeLabContentSun.xyz;
    float3 axis = b - a.xyz;
    float3 toP = p - a.xyz;
    float along = dot(sun, axis);
    float toSun = dot(toP, sun);
    float toAxis = dot(toP, axis);
    float lengthSquared = dot(axis, axis);
    // Closest points of the ray towards the sun and the capsule's axis.
    float s = saturate((toAxis - toSun * along) / max(lengthSquared - along * along, 1e-4));
    float3 towards = axis * s - toP;
    float t = max(dot(towards, sun), 0.0);
    float gap = length(towards - sun * t) - a.w;
    float blocked = saturate(0.5 - gap / (0.06 + 0.35 * t));
    blocked = blocked * blocked * (3.0 - 2.0 * blocked);
    // A neighbour that touches this point must not shade it.
    return 1.0 - blocked * saturate(t * 6.0 - 0.3);
}

#endif
