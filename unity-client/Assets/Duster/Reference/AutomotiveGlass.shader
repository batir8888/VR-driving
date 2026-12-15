Shader "Driving Simulator/Automotive Glass"
{
    Properties
    {
        _Color ("Exterior tint", Color) = (.28,.34,.32,.42)
        _InteriorOpacity ("Interior tint", Range(0,1)) = .065
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 position : POSITION; float3 normal : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 clip : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };
            CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            half _InteriorOpacity;
            CBUFFER_END
            Varyings vert(Attributes i)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(i); ZERO_INITIALIZE(Varyings,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.clip = TransformObjectToHClip(i.position.xyz);
                o.world = TransformObjectToWorld(i.position.xyz);
                o.normal = TransformObjectToWorldNormal(i.normal);
                return o;
            }
            half4 frag(Varyings i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 view = GetWorldSpaceNormalizeViewDir(i.world);
                half3 n = normalize(i.normal);
                half edge = pow(1.0 - saturate(abs(dot(view,n))), 4.0);
                half horizon = saturate(reflect(-view,n).y * .5 + .5);
                half reflection = IS_FRONT_VFACE(facing, .13 + .31 * edge, .03);
                half alpha = IS_FRONT_VFACE(facing, _Color.a + .22 * edge, _InteriorOpacity);
                return half4(lerp(_Color.rgb,lerp(half3(.43,.47,.45),half3(.76,.84,.89),horizon),reflection),alpha);
            }
            ENDHLSL
        }
    }
}
