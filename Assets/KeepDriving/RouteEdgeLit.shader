Shader "Keep Driving/Route Edge Lit"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Tint", Color) = (1, 1, 1, 1)
        [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Strength", Float) = 1
        _MetallicGlossMap("Metallic and Smoothness", 2D) = "white" {}
        _Metallic("Metallic", Range(0, 1)) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 1
        _ParallaxMap("Height Map", 2D) = "black" {}
        _Parallax("Parallax", Range(0, 0.08)) = 0.01
        _EdgeFeather("Edge Fade Width (m)", Range(0.05, 2)) = 1.0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-20" }

        Pass
        {
            Tags { "LightMode" = "UniversalForwardOnly" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex RouteVertex
            #pragma fragment RouteFragment
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local _PARALLAXMAP
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

            float _EdgeFeather;
            float _LostSignalRoadWetness;

            Varyings RouteVertex(Attributes input, out float4 route : TEXCOORD11)
            {
                route = float4(input.staticLightmapUV, input.texcoord);
                return LitPassVertex(input);
            }

            float HashCell(float2 cell)
            {
                // Mix the integer map cell so noise stays stable at large eastings and northings.
                uint2 index = asuint(int2(cell));
                uint hash = (index.x * 1664525u) ^ (index.y * 1013904223u);
                hash ^= hash >> 16;
                hash *= 0x7feb352du;
                hash ^= hash >> 15;
                return float(hash & 0xffffu) / 65535.0;
            }

            float RouteNoise(float2 samplePosition)
            {
                float2 cell = floor(samplePosition);
                float2 t = frac(samplePosition);
                t = t * t * (3.0 - 2.0 * t);
                return lerp(lerp(HashCell(cell), HashCell(cell + float2(1, 0)), t.x),
                            lerp(HashCell(cell + float2(0, 1)), HashCell(cell + 1.0), t.x), t.y);
            }

            half4 RouteFragment(Varyings input, float4 route : TEXCOORD11) : SV_Target
            {
                // The mesh supplies signed lateral distance and half-width in meters.
                float distanceToEdge = max(0.0, route.y - abs(route.x));
                float widthNoise = RouteNoise(route.zw * 1.25);
                float fadeWidth = min(_EdgeFeather * lerp(0.8, 1.2, widthNoise), route.y);
                // Fully reveal the terrain along the outer lip, even at grazing angles.
                float clearEdge = min(0.05, fadeWidth * 0.1);
                float progress = smoothstep(clearEdge, fadeWidth, distanceToEdge);
                float grain = RouteNoise(route.zw * 5.0);
                float profile = lerp(1.2, 2.2, grain);
                float opacity = pow(progress, profile);
                clip(opacity - 0.001);
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                #if defined(_PARALLAXMAP)
                    #if defined(REQUIRES_TANGENT_SPACE_VIEW_DIR_INTERPOLATOR)
                        half3 viewDirTS = input.viewDirTS;
                    #else
                        half3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                        half3 viewDirTS = GetViewDirectionTangentSpace(input.tangentWS, input.normalWS, viewDirWS);
                    #endif
                    ApplyPerPixelDisplacement(viewDirTS, input.uv);
                #endif

                SurfaceData surfaceData;
                InitializeStandardLitSurfaceData(input.uv, surfaceData);
                half damp = saturate(_LostSignalRoadWetness) * lerp(.55, 1.0, grain);
                surfaceData.albedo *= lerp(1.0, .63, damp);
                surfaceData.smoothness = lerp(surfaceData.smoothness, max(surfaceData.smoothness, .62), damp);

                InputData inputData;
                InitializeInputData(input, surfaceData.normalTS, inputData);
                InitializeBakedGIData(input, inputData);
                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = opacity * _BaseColor.a;
                return color;
            }
            ENDHLSL
        }
    }
}
