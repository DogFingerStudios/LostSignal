using UnityEngine;

public class SolarPanel : NodeComponent
{
    public float SurfaceVisible = 1.0f;
    public float RatedOutputWatts = 400.0f;
    public float CurrentOutputWatts = 0.0f;
    public bool IsConnected = true;

    public float Tick(float sunlightFactor)
    {
        CurrentOutputWatts = IsConnected
            ? Mathf.Max(0.0f, RatedOutputWatts) * Mathf.Clamp01(SurfaceVisible) * Mathf.Clamp01(sunlightFactor)
            : 0.0f;
        return CurrentOutputWatts;
    }
}