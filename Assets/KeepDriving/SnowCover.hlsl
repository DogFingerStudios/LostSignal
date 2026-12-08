#ifndef LOST_SIGNAL_SNOW_COVER_INCLUDED
#define LOST_SIGNAL_SNOW_COVER_INCLUDED

float _LostSignalSnowCoverage;
float4 _LostSignalSnowTrackArea;
TEXTURE2D(_LostSignalSnowTracks);
SAMPLER(sampler_LostSignalSnowTracks);

half SnowCoverAmount(float3 positionWS, half normalY)
{
    if (_LostSignalSnowCoverage <= 0.0)
    {
        return 0.0;
    }

    half cover = _LostSignalSnowCoverage * smoothstep(.60, .91, normalY);
    float2 uv = (positionWS.xz - _LostSignalSnowTrackArea.xy) * _LostSignalSnowTrackArea.z;
    if (_LostSignalSnowTrackArea.z > 0.0 && all(uv > 0.0) && all(uv < 1.0))
    {
        half impression = SAMPLE_TEXTURE2D(_LostSignalSnowTracks, sampler_LostSignalSnowTracks, uv).r;
        half fade = smoothstep(0.0, .09, min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y)));
        cover *= 1.0 - impression * fade * .90;
    }

    return cover;
}
#endif
