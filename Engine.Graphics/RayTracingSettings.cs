namespace Engine.Graphics;

public enum RayTracingMode
{
    Off = 0,
    Hardware = 1
}

public class RayTracingSettings
{
    public RayTracingMode Mode { get; set; } = RayTracingMode.Off;

    /// <summary>Set by the RHI on startup when VK_KHR_ray_tracing_pipeline is available.</summary>
    public bool HardwareAvailable { get; set; } = false;

    public bool EnableRayTracedShadows { get; set; } = false;
    public bool EnableRayTracedReflections { get; set; } = false;
}
