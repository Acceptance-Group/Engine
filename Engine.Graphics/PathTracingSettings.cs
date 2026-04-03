namespace Engine.Graphics;

public class PathTracingSettings
{
    public bool Enabled { get; set; } = false;
    public int RayDepth { get; set; } = 2;
    public int SamplesPerPixel { get; set; } = 4;
    public int MaxSamples { get; set; } = 1024;
    public bool EnableDirectLight { get; set; } = true;
    public bool EnableShadows { get; set; } = true;
    public bool EnableReflections { get; set; } = true;

    public int DirectLightSamples { get; set; } = 2;
    public float SpecularProbability { get; set; } = 0.5f;
    public float FireflyClampMaxLuminance { get; set; } = 60.0f;
}

