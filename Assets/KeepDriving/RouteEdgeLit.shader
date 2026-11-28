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
        _EdgeFeather("Edge Fade Width (m)", Range(0.05, 2)) = 0.5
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

            Varyings RouteVertex(Attributes input, out float4 route : TEXCOORD11)
            {
                route = float4(input.staticLightmapUV, input.texcoord);
                return LitPassVertex(input);
            }

            float HashCell(float2 cell)
            {
                return frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453);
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
                float distanceToEdge = route.y - abs(route.x);
                float width = min(_EdgeFeather * lerp(0.7, 1.3, RouteNoise(route.zw * 1.6)), route.y * 0.85);
                float profile = lerp(0.75, 1.35, RouteNoise(route.zw * 3.7));
                float opacity = pow(smoothstep(0.0, width, distanceToEdge), profile);
                clip(opacity - 0.001);
                half4 color;
                LitPassFragment(input, color);
                color.a = opacity * _BaseColor.a;
                return color;
            }
            ENDHLSL
        }
    }
}
