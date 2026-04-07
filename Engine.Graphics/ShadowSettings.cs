namespace Engine.Graphics;

public enum ShadowPreset
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Epic = 4
}

public enum ShadowQuality
{
    Low = 0,
    Medium = 1,
    High = 2,
    Ultra = 3,
    Cinematic = 4
}

/// <summary>
/// Shadow settings - Unity URP style with real parameters only
/// </summary>
public class ShadowSettings
{
    public ShadowPreset Preset { get; set; } = ShadowPreset.High;

    // Core shadow settings
    public bool Enabled { get; set; } = true;
    public int ShadowMapResolution { get; set; } = 4096; // 1024, 2048, 4096, 8192
    public float ShadowDistance { get; set; } = 500.0f; // How far shadows are rendered
    
    // VSM (Variance Shadow Maps) parameters
    public bool SoftShadows { get; set; } = true; // Use PCF filtering
    public float ShadowSoftness { get; set; } = 5.0f; // Softness of shadow edges (filter radius multiplier)
    public float ShadowStrength { get; set; } = 0.8f; // Opacity of shadows (0 = no shadows, 1 = full black)
    
    // Bias settings
    public float DepthBias { get; set; } = 0.005f; // Depth bias to prevent shadow acne
    public float NormalBias { get; set; } = 0.0f; // Normal offset bias
    
    // VSM quality parameters
    public float VsmMinVariance { get; set; } = 0.00001f; // Minimum variance to prevent artifacts
    public float VsmLightBleedReduction { get; set; } = 0.5f; // Reduce light bleeding (0-1)
    
    // Cascade settings (for directional lights)
    public bool UseCascadedShadowMaps { get; set; } = true;
    public int CascadeCount { get; set; } = 4; // 1-4 cascades
    public float[] CascadeSplits { get; set; } = new float[] { 0.067f, 0.133f, 0.267f, 1.0f }; // Normalized split distances
    public ShadowQuality Quality { get; set; } = ShadowQuality.High;

    /// <summary>
    /// Apply preset quality settings
    /// </summary>
    public void ApplyPreset(ShadowPreset preset)
    {
        Preset = preset;

        switch (preset)
        {
            case ShadowPreset.Off:
                Enabled = false;
                break;

            case ShadowPreset.Low:
                Enabled = true;
                SoftShadows = true;
                Quality = ShadowQuality.Low;
                ShadowMapResolution = 1024;
                ShadowDistance = 80.0f;
                ShadowStrength = 0.7f;
                ShadowSoftness = 3.0f;
                DepthBias = 0.01f;
                VsmMinVariance = 0.0001f;
                VsmLightBleedReduction = 0.7f;
                CascadeCount = 2;
                CascadeSplits = new float[] { 0.1f, 1.0f };
                break;

            case ShadowPreset.Medium:
                Enabled = true;
                SoftShadows = true;
                Quality = ShadowQuality.Medium;
                ShadowMapResolution = 2048;
                ShadowDistance = 150.0f;
                ShadowStrength = 0.75f;
                ShadowSoftness = 4.0f;
                DepthBias = 0.008f;
                VsmMinVariance = 0.00005f;
                VsmLightBleedReduction = 0.6f;
                CascadeCount = 3;
                CascadeSplits = new float[] { 0.08f, 0.2f, 1.0f };
                break;

            case ShadowPreset.High:
                Enabled = true;
                SoftShadows = true;
                Quality = ShadowQuality.High;
                ShadowMapResolution = 4096;
                ShadowDistance = 250.0f;
                ShadowStrength = 0.8f;
                ShadowSoftness = 5.0f;
                DepthBias = 0.005f;
                VsmMinVariance = 0.00001f;
                VsmLightBleedReduction = 0.5f;
                CascadeCount = 4;
                CascadeSplits = new float[] { 0.067f, 0.133f, 0.267f, 1.0f };
                break;

            case ShadowPreset.Epic:
                Enabled = true;
                SoftShadows = true;
                Quality = ShadowQuality.Cinematic;
                ShadowMapResolution = 8192;
                ShadowDistance = 400.0f;
                ShadowStrength = 0.85f;
                ShadowSoftness = 6.0f;
                DepthBias = 0.003f;
                VsmMinVariance = 0.000005f;
                VsmLightBleedReduction = 0.4f;
                CascadeCount = 4;
                CascadeSplits = new float[] { 0.05f, 0.1f, 0.2f, 1.0f };
                break;
        }
    }
}

