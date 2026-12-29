// Every PipeLab part, on every platform. Materials are built in PipeLabMaterials.cs.
Shader "PipeLab/Part"
{
    Properties
    {
        _Color("Color", Color) = (1, 1, 1, 1)
        [HDR] _EmissiveColor("Emission (A: highlight)", Color) = (0, 0, 0, 0)
        _Metallic("Metallic", Range(0, 1)) = 0
        _Roughness("Roughness", Range(0, 1)) = 0.5
        _DetailTiling("Detail tiles per unit", Float) = 2
        _DetailStretch("Detail stretch along X", Float) = 1
        _NormalStrength("Normal strength", Range(0, 1)) = 0.1
        _RoughVariation("Roughness variation", Range(0, 1)) = 0.2
        _Cavity("Cavity occlusion", Range(0, 1)) = 0.3
        _Translucency("Translucency", Range(0, 1)) = 0
        _Rim("Rim light", Range(0, 2)) = 0.3
        _PipeLabShadowers("Shadowing capsules (XYZ), part of the network (W)", Vector) = (-1, -1, -1, 0)
        _PipeLabFlow("Water direction (XYZ), speed (W)", Vector) = (1, 0, 0, 0)
        _PipeLabFlowStart("Water inlet (XYZ), start or minus stop time (W)", Vector) = (0, 0, 0, 0)
        _PipeLabFlowShape("Water reach, phase", Vector) = (0.2, 0, 0, 0)
        _ToneInShader("Tone map here", Float) = 0
        _SrcBlend("Source blend", Float) = 1
        _DstBlend("Destination blend", Float) = 0
        _ZWrite("Depth write", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }

        Pass
        {
            Tags { "LightMode" = "ForwardBase" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex PartVertex
            #pragma fragment PartFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #pragma multi_compile __ PIPELAB_DESKTOP
            #pragma multi_compile_local __ PIPELAB_WATER
            #include "PipeLabPartCore.cginc"
            ENDCG
        }

        // Only ever drawn by PipeLabStage; no camera renders this light mode by itself.
        Pass
        {
            Name "PIPELABREFLECTION"
            Tags { "LightMode" = "PipeLabReflection" }

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex PartVertex
            #pragma fragment PartFragment
            #pragma multi_compile_local __ PIPELAB_WATER
            #define PIPELAB_REFLECTION_PASS
            #include "PipeLabPartCore.cginc"
            ENDCG
        }

        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode" = "ShadowCaster" }

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct v2f
            {
                V2F_SHADOW_CASTER;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
