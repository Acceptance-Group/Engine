using System;
using ImGuiNET;
using Engine.Graphics;

namespace Engine.Editor;

public sealed class SettingsWindow
{
    private readonly EditorApplication _editor;

    public bool Visible { get; set; } = true;

    public SettingsWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    public void Render()
    {
        if (!Visible)
            return;

        bool visible = Visible;
        if (ImGui.Begin("Settings", ref visible))
        {
            Visible = visible;

            if (ImGui.CollapsingHeader("Shadows"))
            {
                var shadowSettings = _editor.ShadowSettings;
                if (shadowSettings != null)
                {
                    int preset = (int)shadowSettings.Preset;
                    string[] presets = { "Off", "Low", "Medium", "High", "Epic" };
                    if (ImGui.Combo("Shadow Preset", ref preset, presets, presets.Length))
                    {
                        shadowSettings.ApplyPreset((ShadowPreset)preset);
                    }

                    bool enabled = shadowSettings.Enabled;
                    if (ImGui.Checkbox("Enable Shadows", ref enabled))
                    {
                        shadowSettings.Enabled = enabled;
                    }

                    int resolution = shadowSettings.ShadowMapResolution;
                    if (ImGui.SliderInt("Shadow Map Resolution", ref resolution, 512, 8192))
                    {
                        shadowSettings.ShadowMapResolution = resolution;
                    }

                    float shadowDistance = shadowSettings.ShadowDistance;
                    if (ImGui.SliderFloat("Shadow Distance", ref shadowDistance, 1.0f, 1000.0f))
                    {
                        shadowSettings.ShadowDistance = shadowDistance;
                    }

                    float shadowStrength = shadowSettings.ShadowStrength;
                    if (ImGui.SliderFloat("Shadow Strength", ref shadowStrength, 0.0f, 1.0f))
                    {
                        shadowSettings.ShadowStrength = shadowStrength;
                    }

                    bool softShadows = shadowSettings.SoftShadows;
                    if (ImGui.Checkbox("Soft Shadows (VSM + PCF)", ref softShadows))
                    {
                        shadowSettings.SoftShadows = softShadows;
                    }

                    float shadowSoftness = shadowSettings.ShadowSoftness;
                    if (ImGui.SliderFloat("Shadow Softness", ref shadowSoftness, 0.0f, 20.0f))
                    {
                        shadowSettings.ShadowSoftness = shadowSoftness;
                    }

                    float depthBias = shadowSettings.DepthBias;
                    if (ImGui.SliderFloat("Depth Bias", ref depthBias, 0.0f, 0.05f))
                    {
                        shadowSettings.DepthBias = depthBias;
                    }

                    float minVariance = shadowSettings.VsmMinVariance;
                    if (ImGui.SliderFloat("VSM Min Variance", ref minVariance, 0.0f, 0.001f, "%.6f"))
                    {
                        shadowSettings.VsmMinVariance = minVariance;
                    }

                    float lightBleed = shadowSettings.VsmLightBleedReduction;
                    if (ImGui.SliderFloat("Light Bleed Reduction", ref lightBleed, 0.0f, 1.0f))
                    {
                        shadowSettings.VsmLightBleedReduction = lightBleed;
                    }

                    bool useCSM = shadowSettings.UseCascadedShadowMaps;
                    if (ImGui.Checkbox("Cascaded Shadow Maps", ref useCSM))
                    {
                        shadowSettings.UseCascadedShadowMaps = useCSM;
                    }

                    int cascadeCount = shadowSettings.CascadeCount;
                    if (useCSM && ImGui.SliderInt("Cascade Count", ref cascadeCount, 1, 4))
                    {
                        shadowSettings.CascadeCount = cascadeCount;
                    }

                    int maxLights = _editor.ClusterMaxLightsPerCluster;
                    if (ImGui.SliderInt("Max Lights Per Cluster", ref maxLights, 8, 1024))
                    {
                        _editor.ClusterMaxLightsPerCluster = maxLights;
                    }
                }
            }

            if (ImGui.CollapsingHeader("Anti-Aliasing"))
            {
                var aaSettings = _editor.AntiAliasingSettings;
                if (aaSettings != null)
                {
                    int mode = (int)aaSettings.Mode;
                    string[] modes = { "None", "MSAA 2x", "MSAA 4x", "MSAA 8x", "FXAA", "SMAA" };
                    if (ImGui.Combo("Mode", ref mode, modes, modes.Length))
                    {
                        aaSettings.Mode = (AntiAliasingMode)mode;
                    }

                    if (aaSettings.Mode == AntiAliasingMode.FXAA || aaSettings.Mode == AntiAliasingMode.SMAA)
                    {
                        int quality = (int)aaSettings.Quality;
                        string[] qualities = { "Low", "Medium", "High", "Ultra" };
                        if (ImGui.Combo("Quality", ref quality, qualities, qualities.Length))
                        {
                            aaSettings.Quality = (AntiAliasingQuality)quality;
                        }
                    }
                }
            }

            if (ImGui.CollapsingHeader("Display"))
            {
                bool vSync = _editor.VSyncEnabled;
                if (ImGui.Checkbox("V-Sync", ref vSync))
                {
                    _editor.VSyncEnabled = vSync;
                }
            }

            if (ImGui.CollapsingHeader("Ray Tracing"))
            {
                var rt = _editor.RayTracingSettings;
                if (rt != null)
                {
                    int mode = (int)rt.Mode;
                    string[] modes = { "Off", "Hardware" };
                    if (ImGui.Combo("Mode", ref mode, modes, modes.Length))
                    {
                        rt.Mode = (RayTracingMode)mode;
                    }

                    bool rtShadows = rt.EnableRayTracedShadows;
                    if (ImGui.Checkbox("Ray Traced Shadows", ref rtShadows))
                    {
                        rt.EnableRayTracedShadows = rtShadows;
                    }

                    bool rtReflections = rt.EnableRayTracedReflections;
                    if (ImGui.Checkbox("Ray Traced Reflections", ref rtReflections))
                    {
                        rt.EnableRayTracedReflections = rtReflections;
                    }
                }
            }

            if (ImGui.CollapsingHeader("Global Illumination"))
            {
                var gi = _editor.GlobalIlluminationSettings;
                if (gi != null)
                {
                    int mode = (int)gi.Mode;
                    string[] modes = { "Off", "SSGI", "Ray Traced" };
                    if (ImGui.Combo("Mode", ref mode, modes, modes.Length))
                    {
                        gi.Mode = (GlobalIlluminationMode)mode;
                    }

                    int quality = (int)gi.Quality;
                    string[] qualities = { "Low", "Medium", "High", "Ultra" };
                    if (ImGui.Combo("Quality", ref quality, qualities, qualities.Length))
                    {
                        gi.Quality = (GlobalIlluminationQuality)quality;
                    }

                    float intensity = gi.Intensity;
                    if (ImGui.SliderFloat("Intensity", ref intensity, 0.0f, 4.0f))
                    {
                        gi.Intensity = intensity;
                    }
                }
            }

            if (ImGui.CollapsingHeader("Post Processing"))
            {
                var ppSettings = _editor.PostProcessingSettings;
                if (ppSettings != null)
                {
                    bool motionBlur = ppSettings.MotionBlurEnabled;
                    if (ImGui.Checkbox("Motion Blur", ref motionBlur))
                    {
                        ppSettings.MotionBlurEnabled = motionBlur;
                    }

                    if (motionBlur)
                    {
                        float intensity = ppSettings.MotionBlurIntensity;
                        if (ImGui.SliderFloat("Motion Blur Strength", ref intensity, 0.0f, 2.0f))
                        {
                            ppSettings.MotionBlurIntensity = intensity;
                        }

                        float shutter = ppSettings.MotionBlurShutterAngle;
                        if (ImGui.SliderFloat("Shutter Angle", ref shutter, 0.0f, 360.0f))
                        {
                            ppSettings.MotionBlurShutterAngle = shutter;
                        }

                        int samples = ppSettings.MotionBlurSampleCount;
                        if (ImGui.SliderInt("Sample Count", ref samples, 4, 32))
                        {
                            ppSettings.MotionBlurSampleCount = global::System.Math.Clamp(samples, 4, 32);
                        }

                        float maxDistance = ppSettings.MotionBlurMaxSampleDistance;
                        if (ImGui.SliderFloat("Max Sample Distance", ref maxDistance, 0.05f, 2.0f))
                        {
                            ppSettings.MotionBlurMaxSampleDistance = maxDistance;
                        }
                    }

                    ImGui.Separator();

                    bool bloom = ppSettings.BloomEnabled;
                    if (ImGui.Checkbox("Bloom", ref bloom))
                    {
                        ppSettings.BloomEnabled = bloom;
                    }

                    if (bloom)
                    {
                        float intensity = ppSettings.BloomIntensity;
                        if (ImGui.SliderFloat("Bloom Intensity", ref intensity, 0.0f, 3.0f))
                        {
                            ppSettings.BloomIntensity = intensity;
                        }

                        float threshold = ppSettings.BloomThreshold;
                        if (ImGui.SliderFloat("Bloom Threshold", ref threshold, 0.0f, 2.0f))
                        {
                            ppSettings.BloomThreshold = threshold;
                        }

                        float knee = ppSettings.BloomSoftKnee;
                        if (ImGui.SliderFloat("Soft Knee", ref knee, 0.0f, 1.0f))
                        {
                            ppSettings.BloomSoftKnee = knee;
                        }

                        float diffusion = ppSettings.BloomDiffusion;
                        if (ImGui.SliderFloat("Diffusion", ref diffusion, 1.0f, 10.0f))
                        {
                            ppSettings.BloomDiffusion = diffusion;
                        }

                        float scatter = ppSettings.BloomScatter;
                        if (ImGui.SliderFloat("Scatter", ref scatter, 0.0f, 1.5f))
                        {
                            ppSettings.BloomScatter = scatter;
                        }

                        bool highQuality = ppSettings.BloomHighQuality;
                        if (ImGui.Checkbox("High Quality Filtering", ref highQuality))
                        {
                            ppSettings.BloomHighQuality = highQuality;
                        }
                    }

                    ImGui.Separator();

                    bool vignette = ppSettings.VignetteEnabled;
                    if (ImGui.Checkbox("Vignette", ref vignette))
                    {
                        ppSettings.VignetteEnabled = vignette;
                    }

                    if (vignette)
                    {
                        float intensity = ppSettings.VignetteIntensity;
                        if (ImGui.SliderFloat("Vignette Intensity", ref intensity, 0.0f, 1.0f))
                        {
                            ppSettings.VignetteIntensity = intensity;
                        }

                        float radius = ppSettings.VignetteRadius;
                        if (ImGui.SliderFloat("Vignette Radius", ref radius, 0.0f, 1.0f))
                        {
                            ppSettings.VignetteRadius = radius;
                        }

                        float smoothness = ppSettings.VignetteSmoothness;
                        if (ImGui.SliderFloat("Vignette Smoothness", ref smoothness, 0.0f, 1.0f))
                        {
                            ppSettings.VignetteSmoothness = smoothness;
                        }
                    }

                    ImGui.Separator();

                    bool ssao = ppSettings.SSAOEnabled;
                    if (ImGui.Checkbox("SSAO", ref ssao))
                    {
                        ppSettings.SSAOEnabled = ssao;
                    }

                    if (ssao)
                    {
                        float ssaoRadius = ppSettings.SSAORadius;
                        if (ImGui.SliderFloat("SSAO Radius", ref ssaoRadius, 0.5f, 16.0f))
                        {
                            ppSettings.SSAORadius = ssaoRadius;
                        }

                        float ssaoBias = ppSettings.SSAOBias;
                        if (ImGui.SliderFloat("SSAO Bias", ref ssaoBias, 0.001f, 0.05f))
                        {
                            ppSettings.SSAOBias = ssaoBias;
                        }

                        float ssaoPower = ppSettings.SSAOPower;
                        if (ImGui.SliderFloat("SSAO Power", ref ssaoPower, 0.5f, 3.0f))
                        {
                            ppSettings.SSAOPower = ssaoPower;
                        }
                    }
                }
            }
        }
        ImGui.End();
    }
}
