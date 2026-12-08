#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "SnowCover.hlsl"

// Terrain splat passes keep their normal layer weights and lighting. Apply snow to each
// pass's surface values before URP composites the layers.
half4 SnowTerrainPBR(InputData inputData, half3 albedo, half metallic, half3 specular,
    half smoothness, half occlusion, half3 emission, half alpha)
{
    half cover = SnowCoverAmount(inputData.positionWS, inputData.normalWS.y);
    albedo = lerp(albedo, half3(.86, .91, .95), cover);
    smoothness = lerp(smoothness, .24, cover);
    metallic = lerp(metallic, 0.0, cover);
    return UniversalFragmentPBR(inputData, albedo, metallic, specular, smoothness, occlusion, emission, alpha);
}

#define UniversalFragmentPBR SnowTerrainPBR
#include "Packages/com.unity.render-pipelines.universal/Shaders/Terrain/TerrainLitPasses.hlsl"
#undef UniversalFragmentPBR
