// The ground: a matte lit surface with a procedural world-space grid (thin lines every
// metre, stronger ones every 8 m, and a faint 8 m checker), and optional soft mottling
// (two octaves of value noise) for the grass, sand, water and paving presets. Lines are anti-aliased with
// screen-space derivatives and fade out with distance, so there is no shimmer or moire and
// no texture to tile. Fog is keyword-free (see TinyverseFog.hlsl).
//
// Two optional parts, both off by default, for a sea over terrain (SPEC 23): ground below y = 0 can be
// tinted as water tints it, red going first, the deeper it lies (_SeaDepth > 0: the sea bed), and the surface can be
// see-through (_Alpha < 1, with the blend, depth write and render queue a transparent material sets): more
// opaque at grazing angles, as water is, so the sea bed shows when looking down and the sea reads as a
// surface towards the horizon.
Shader "Tinyverse/World/Ground"
{
    Properties
    {
        _BaseColor("Colour", Color) = (0.463, 0.502, 0.439, 1)
        _Smoothness("Smoothness", Range(0, 1)) = 0.05
        _MetreLine("Metre line darkening", Range(0, 1)) = 0.12
        _CellLine("8 m line darkening", Range(0, 1)) = 0.22
        _Checker("Checker darkening", Range(0, 0.5)) = 0.05
        _CellSize("Cell size (m)", Float) = 8
        _LineWidth("Line width (pixels)", Float) = 1.1
        _Mottle("Mottle strength", Range(0, 0.5)) = 0
        _MottleScale("Mottle size (m)", Float) = 4
        _SeaColor("Light left at the tint depth", Color) = (0.15, 0.6, 0.7, 1)
        _SeaDepth("Sea bed tint depth (m, 0 = none)", Float) = 0
        _Alpha("Opacity looking straight down", Range(0, 1)) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend("Source blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend("Destination blend", Float) = 0
        [Enum(Off, 0, On, 1)] _ZWrite("Depth write", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "Queue" = "Geometry"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _Smoothness;
            half _MetreLine;
            half _CellLine;
            half _Checker;
            float _CellSize;
            float _LineWidth;
            half _Mottle;
            float _MottleScale;
            half4 _SeaColor;
            float _SeaDepth;
            half _Alpha;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex GroundVertex
            #pragma fragment GroundFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "TinyverseFog.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                half3 vertexSH : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings GroundVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs v = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = v.positionCS;
                output.positionWS = v.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.vertexSH = SampleSH(output.normalWS);
                return output;
            }

            // 1 on a grid line of the given spacing, 0 between; anti-aliased, and faded to its
            // average coverage once the lines get closer than a few pixels.
            float GridLine(float2 coord, float spacing, float widthPx)
            {
                float2 c = coord / spacing;
                float2 fw = max(fwidth(c), 1e-5);
                float2 dist = abs(frac(c - 0.5) - 0.5) / fw;
                float2 l = 1 - saturate(dist - widthPx * 0.5 + 0.5);
                float lineMask = max(l.x, l.y);
                float fade = saturate(1.6 - max(fw.x, fw.y) * 4.0);
                float average = saturate(widthPx * max(fw.x, fw.y));
                return lerp(average, lineMask, fade);
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash(i), b = Hash(i + float2(1, 0)), c = Hash(i + float2(0, 1)), d = Hash(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // -1..1 patches about _MottleScale across; the fine octave fades out with distance.
            float Mottle(float2 xz)
            {
                float2 p = xz / max(_MottleScale, 0.01);
                float coarse = ValueNoise(p) - 0.5;
                float fine = ValueNoise(p * 4.7 + 17.0) - 0.5;
                float fw = max(fwidth(p.x), fwidth(p.y)) * 4.7;
                return (coarse * 1.3 + fine * 0.7 * saturate(1.5 - fw * 2.0)) * 2.0;
            }

            half4 GroundFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 xz = input.positionWS.xz;
                float2 cell = floor(xz / _CellSize);
                half checker = fmod(abs(cell.x + cell.y), 2.0) < 0.5 ? 0 : _Checker;
                half metre = GridLine(xz, 1.0, _LineWidth) * _MetreLine;
                half cellLine = GridLine(xz, _CellSize, _LineWidth * 1.8) * _CellLine;
                half shade = (1 - checker) * (1 - max(metre, cellLine));
                shade *= 1 + _Mottle * Mottle(xz);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = NormalizeNormalPerPixel(input.normalWS);
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #endif
                inputData.bakedGI = input.vertexSH;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                half3 albedo = _BaseColor.rgb * shade;
                if (_SeaDepth > 0)
                {
                    // The sea bed: the water over it lets through _SeaColor of each colour of light per _SeaDepth
                    // of depth (red least), so sand turns green in the shallows and deep teal further out.
                    float depth = max(-input.positionWS.y, 0) / _SeaDepth;
                    albedo *= pow(max(_SeaColor.rgb, 1e-3), depth);
                }

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo;
                surfaceData.smoothness = _Smoothness;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.occlusion = 1;
                surfaceData.alpha = 1;

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = TinyverseApplyFog(color.rgb, input.positionWS);
                half alpha = 1;
                if (_Alpha < 1)
                {
                    // Schlick's approximation: see-through looking down, a surface at grazing angles.
                    half facing = saturate(abs(dot(inputData.normalWS, inputData.viewDirectionWS)));
                    half f = pow(1 - facing, 5);
                    alpha = lerp(_Alpha, 1, f);
                }
                return half4(color.rgb, alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
