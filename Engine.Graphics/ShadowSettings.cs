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

public class ShadowSettings
{
    public ShadowPreset Preset { get; set; } = ShadowPreset.High;

    public bool Enabled { get; set; } = true;
    public int ShadowMapResolution { get; set; } = 4096;
    public float DepthBias { get; set; } = 0.002f;
    public float NormalBias { get; set; } = 1.0f;
    public float ShadowDistance { get; set; } = 500.0f;
    public float ShadowOpacity { get; set; } = 0.8f;

    public float LightSize { get; set; } = 18.0f;
    public float ShadowContrast { get; set; } = 1.15f;
    public float AmbientInShadow { get; set; } = 0.65f;

    public float SsaoStrength { get; set; } = 0.0f;
    
    public bool SoftShadows { get; set; } = true;
    public ShadowQuality Quality { get; set; } = ShadowQuality.Ultra;
    
    public bool UseCascadedShadowMaps { get; set; } = true;
    public int CascadeCount { get; set; } = 8;
    public float[] CascadeSplits { get; set; } = new float[] { 0.05f, 0.15f, 0.25f, 0.30f, 0.35f, 0.50f, 0.75f, 1.0f };
    public float CascadeBlendArea { get; set; } = 0.05f;

    public bool UseVirtualShadowMaps { get; set; } = true;
    public int VsmPageSize { get; set; } = 128;
    public int VsmAtlasSize { get; set; } = 4096;
    public int VsmMaxPhysicalPages { get; set; } = 4096;
    public int VsmClipmapLevels { get; set; } = 6;
    public int VsmFeedbackResolution { get; set; } = 512;

    public void ApplyPreset(ShadowPreset preset)
    {
        Preset = preset;
        UseCascadedShadowMaps = false;

        switch (preset)
        {
            case ShadowPreset.Off:
                Enabled = false;
                UseVirtualShadowMaps = false;
                SoftShadows = false;
                ShadowOpacity = 0.0f;
                break;

            case ShadowPreset.Low:
                Enabled = true;
                UseVirtualShadowMaps = true;
                SoftShadows = true;
                Quality = ShadowQuality.Low;
                ShadowDistance = 80.0f;
                ShadowOpacity = 0.7f;
                DepthBias = 0.003f;
                NormalBias = 1.0f;
                LightSize = 24.0f;
                ShadowContrast = 1.05f;
                AmbientInShadow = 0.70f;
                VsmPageSize = 128;
                VsmAtlasSize = 2048;
                VsmMaxPhysicalPages = 2048;
                VsmClipmapLevels = 4;
                VsmFeedbackResolution = 256;
                break;

            case ShadowPreset.Medium:
                Enabled = true;
                UseVirtualShadowMaps = true;
                SoftShadows = true;
                Quality = ShadowQuality.Medium;
                ShadowDistance = 150.0f;
                ShadowOpacity = 0.75f;
                DepthBias = 0.0025f;
                NormalBias = 1.0f;
                LightSize = 20.0f;
                ShadowContrast = 1.10f;
                AmbientInShadow = 0.68f;
                VsmPageSize = 128;
                VsmAtlasSize = 4096;
                VsmMaxPhysicalPages = 4096;
                VsmClipmapLevels = 5;
                VsmFeedbackResolution = 384;
                break;

            case ShadowPreset.High:
                Enabled = true;
                UseVirtualShadowMaps = true;
                SoftShadows = true;
                Quality = ShadowQuality.High;
                ShadowDistance = 250.0f;
                ShadowOpacity = 0.8f;
                DepthBias = 0.002f;
                NormalBias = 1.0f;
                LightSize = 18.0f;
                ShadowContrast = 1.15f;
                AmbientInShadow = 0.65f;
                VsmPageSize = 128;
                VsmAtlasSize = 4096;
                VsmMaxPhysicalPages = 6144;
                VsmClipmapLevels = 6;
                VsmFeedbackResolution = 512;
                break;

            case ShadowPreset.Epic:
                Enabled = true;
                UseVirtualShadowMaps = true;
                SoftShadows = true;
                Quality = ShadowQuality.Ultra;
                ShadowDistance = 400.0f;
                ShadowOpacity = 0.85f;
                DepthBias = 0.0015f;
                NormalBias = 1.0f;
                LightSize = 16.0f;
                ShadowContrast = 1.20f;
                AmbientInShadow = 0.62f;
                VsmPageSize = 128;
                VsmAtlasSize = 8192;
                VsmMaxPhysicalPages = 8192;
                VsmClipmapLevels = 7;
                VsmFeedbackResolution = 768;
                break;
        }
    }
}

