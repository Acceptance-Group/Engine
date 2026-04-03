namespace Engine.Graphics;

public enum GlobalIlluminationMode
{
    Off = 0,
    Ssgi = 1,
    RayTraced = 2
}

public enum GlobalIlluminationQuality
{
    Low = 0,
    Medium = 1,
    High = 2,
    Ultra = 3
}

public class GlobalIlluminationSettings
{
    public GlobalIlluminationMode Mode { get; set; } = GlobalIlluminationMode.Off;
    public GlobalIlluminationQuality Quality { get; set; } = GlobalIlluminationQuality.Medium;

    public float Intensity { get; set; } = 1.0f;
}
