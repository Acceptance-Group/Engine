namespace Engine.Graphics;

public enum RayTracingMode
{
    Off = 0,
    Hardware = 1
}

public class RayTracingSettings
{
    public RayTracingMode Mode { get; set; } = RayTracingMode.Off;

    public bool EnableRayTracedShadows { get; set; } = false;
    public bool EnableRayTracedReflections { get; set; } = false;
}
