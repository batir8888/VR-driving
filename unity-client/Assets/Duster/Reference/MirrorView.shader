Shader "Driving Simulator/Rear View"
{
    Properties
    {
        _Color ("Glass", Color) = (.57,.63,.65,1)
        [PerRendererData] _RearView ("View", 2D) = "gray" {}
        [PerRendererData] _Live ("Capture enabled", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 clip : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            TEXTURE2D(_RearView);
            SAMPLER(sampler_RearView);
            CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            half _Live;
            CBUFFER_END
            Varyings vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                ZERO_INITIALIZE(Varyings,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.clip=TransformObjectToHClip(i.vertex.xyz);
                o.uv=float2(1.0-i.uv.x,i.uv.y);
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                half3 image=SAMPLE_TEXTURE2D(_RearView,sampler_RearView,i.uv).rgb*half3(.90,.96,.96);
                return half4(lerp(_Color.rgb*.77,image,_Live),1);
            }
            ENDHLSL
        }
    }
}
