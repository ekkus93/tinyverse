// The dark rounded plate behind floating text. One quad per label; its corners come from a
// signed distance in the fragment shader, so any size keeps round corners and a crisp edge.
// Per vertex: COLOR is the plate's colour and opacity (the label's fade), TEXCOORD0 the
// position relative to the plate's centre, TEXCOORD1 (half width, half height, corner radius),
// all in the label's local units. Drawn just before the transparent queue, so before the text.
Shader "Tinyverse/World/TextBacking"
{
    Properties
    {
        _Softness("Edge softness (pixels)", Float) = 1.2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-1"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Backing"
            Tags { "LightMode" = "UniversalForwardOnly" }

            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex BackingVertex
            #pragma fragment BackingFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Softness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 local : TEXCOORD0;
                float4 box : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 local : TEXCOORD0;
                float4 box : TEXCOORD1;
            };

            Varyings BackingVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = input.color;
                output.local = input.local;
                output.box = input.box;
                return output;
            }

            half4 BackingFragment(Varyings input) : SV_Target
            {
                float r = input.box.z;
                float2 q = abs(input.local) - (input.box.xy - r);
                float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
                float w = max(fwidth(d), 1e-6) * _Softness;
                float a = saturate(0.5 - d / w);
                return half4(input.color.rgb, input.color.a * a);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
