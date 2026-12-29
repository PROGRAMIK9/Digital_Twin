#ifndef PIPELAB_COMMON_INCLUDED
#define PIPELAB_COMMON_INCLUDED

// Set by PipeLabStage. Distances called "content" are website units, before the table's own scale.
float4 _PipeLabSunDir;        // xyz: towards the light
float4 _PipeLabSunColor;      // rgb: linear
float4 _PipeLabSky;           // rgb: ambient from above
float4 _PipeLabGround;        // rgb: ambient from below
float4 _PipeLabBackdrop;      // rgb: backdrop before tone mapping
float _PipeLabScale;          // metres per content unit
float _PipeLabFloorY;         // world height of the floor
float _PipeLabClock;          // seconds; the times water starts and stops are on this clock
float4x4 _PipeLabWorldToContent;
float _PipeLabShaderTone;     // 1 when no image effect does the tone mapping

// ACES filmic curve (Narkowicz fit).
float3 PipeLabAces(float3 x)
{
    x = max(x, 0.0);
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

float3 PipeLabTone(float3 color, float always)
{
    return lerp(color, PipeLabAces(color), max(_PipeLabShaderTone, always));
}

// Two drifting copies of one tiling pattern; the smaller of the two gives the moving web of light.
float PipeLabCaustic(sampler2D pattern, float2 uv, float time)
{
    float a = tex2D(pattern, uv + float2(0.031, 0.022) * time).r;
    float b = tex2D(pattern, uv * 1.31 + float2(-0.027, 0.036) * time + 0.37).r;
    return min(a, b);
}

#endif
