using ImGuiNET;
using System.Numerics;
using Engine.Graphics;

namespace Engine.Editor;

public sealed class SettingsWindow
{
    private readonly EditorApplication _editor;
    public bool Visible { get; set; } = true;

    // ---- colour palette ----
    private static readonly Vector4 ColHeader  = new(0.85f, 0.75f, 0.35f, 1f);
    private static readonly Vector4 ColLabel   = new(0.65f, 0.65f, 0.65f, 1f);
    private static readonly Vector4 ColGood    = new(0.45f, 0.90f, 0.45f, 1f);
    private static readonly Vector4 ColWarn    = new(0.95f, 0.65f, 0.20f, 1f);

    public SettingsWindow(EditorApplication editor) => _editor = editor;

    public void Render()
    {
        if (!Visible) return;

        bool visible = Visible;
        ImGui.SetNextWindowSize(new Vector2(420, 700), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Settings", ref visible)) { ImGui.End(); return; }
        Visible = visible;

        SectionShadows();
        SectionRendering();
        SectionPostProcess();
        SectionDisplay();

        ImGui.End();
    }

    // ---- helpers ----
    private static void Header(string label)
    {
        ImGui.TextColored(ColHeader, label);
        ImGui.Separator();
    }

    private static void Note(string text)
        => ImGui.TextColored(ColLabel, "  " + text);

    private static bool Toggle(string label, bool value, out bool newValue)
    {
        bool v = value;
        bool changed = ImGui.Checkbox(label, ref v);
        newValue = v;
        return changed;
    }

    private static bool Slider(string label, float value, float min, float max, out float newValue, string fmt = "%.3f")
    {
        float v = value;
        bool changed = ImGui.SliderFloat(label, ref v, min, max, fmt);
        newValue = v;
        return changed;
    }

    private static bool SliderInt(string label, int value, int min, int max, out int newValue)
    {
        int v = value;
        bool changed = ImGui.SliderInt(label, ref v, min, max);
        newValue = v;
        return changed;
    }

    // ====================================================================
    // SHADOWS
    // ====================================================================
    private void SectionShadows()
    {
        if (!ImGui.CollapsingHeader("Shadows", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var s = _editor.ShadowSettings;
        if (s == null) { Note("No shadow settings."); return; }

        // Preset quick-select
        int preset = (int)s.Preset;
        string[] presets = { "Off", "Low", "Medium", "High", "Epic" };
        if (ImGui.Combo("Preset", ref preset, presets, presets.Length))
        {
            s.ApplyPreset((ShadowPreset)preset);
            System.Console.WriteLine($"[Settings] Shadow preset changed to: {presets[preset]}, Resolution: {s.ShadowMapResolution}, Enabled: {s.Enabled}");
            // Notify viewport renderer to recreate shadow resources
            _editor.ViewportRenderer?.InvalidateShadowResources();
            System.Console.WriteLine($"[Settings] InvalidateShadowResources() called");
        }

        ImGui.Spacing();

        if (Toggle("Enable Shadows", s.Enabled, out var en))
        {
            s.Enabled = en;
            _editor.ViewportRenderer?.InvalidateShadowResources();
        }

        if (s.Enabled)
        {
            ImGui.Spacing();

            // Resolution dropdown with power-of-two values
            int[] resolutionValues = { 256, 512, 1024, 2048, 4096, 8192 };
            string[] resolutionLabels = { "256", "512", "1024", "2048", "4096", "8192" };
            int currentResIndex = Array.IndexOf(resolutionValues, s.ShadowMapResolution);
            if (currentResIndex < 0) currentResIndex = 4; // Default to 4096
            
            if (ImGui.Combo("Map Resolution", ref currentResIndex, resolutionLabels, resolutionLabels.Length))
            {
                s.ShadowMapResolution = resolutionValues[currentResIndex];
                _editor.ViewportRenderer?.InvalidateShadowResources();
            }

            if (Slider("Distance",  s.ShadowDistance,  10f,  500f,  out var sd)) s.ShadowDistance  = sd;
            if (Slider("Strength",  s.ShadowStrength,   0f,    1f,  out var ss)) s.ShadowStrength  = ss;

            ImGui.Spacing();
            Header("Soft Shadows (PCF + VSM)");
            if (Toggle("Soft Shadows", s.SoftShadows, out var soft)) s.SoftShadows = soft;
            if (s.SoftShadows)
            {
                if (Slider("Softness",             s.ShadowSoftness,      0f, 20f,   out var sft)) s.ShadowSoftness          = sft;
                if (Slider("Depth Bias",           s.DepthBias,           0f, 0.05f, out var db,  "%.4f")) s.DepthBias       = db;
                if (Slider("VSM Min Variance",     s.VsmMinVariance,      0f, 0.001f,out var vmv, "%.6f")) s.VsmMinVariance  = vmv;
                if (Slider("Light Bleed Reduction",s.VsmLightBleedReduction,0f,1f,  out var lb))  s.VsmLightBleedReduction    = lb;
            }

            ImGui.Spacing();
            Header("Cascades");
            if (Toggle("Cascaded Shadow Maps", s.UseCascadedShadowMaps, out var csm)) s.UseCascadedShadowMaps = csm;
            if (s.UseCascadedShadowMaps)
            {
                int cc = s.CascadeCount;
                if (ImGui.SliderInt("Cascade Count", ref cc, 1, 4)) s.CascadeCount = cc;
            }
        }

        ImGui.Spacing();
    }

    // ====================================================================
    // RENDERING PIPELINE
    // ====================================================================
    private void SectionRendering()
    {
        if (!ImGui.CollapsingHeader("Rendering", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var vr = _editor.ViewportRenderer;
        if (vr == null) { Note("Viewport renderer not ready."); return; }

        // ---- Pipeline mode ----
        Header("Pipeline");
        bool deferred = vr.EnableDeferredLighting;
        if (Toggle("Deferred Lighting", deferred, out var def))
        {
            vr.EnableDeferredLighting = def;
            deferred = def;
        }
        Note(deferred ? "G-Buffer  Deferred CS  Post-FX" : "Forward+ Clustered PBR");

        ImGui.Spacing();

        // ---- Lights per cluster (forward relevant) ----
        int maxLights = _editor.ClusterMaxLightsPerCluster;
        if (ImGui.SliderInt("Max Lights/Cluster", ref maxLights, 8, 256))
            _editor.ClusterMaxLightsPerCluster = maxLights;

        ImGui.Spacing();

        // ---- GI / Reflections ----
        Header("Global Illumination");
        if (deferred)
        {
            bool ssgi = vr.EnableSsgi;
            if (Toggle("SSGI  (Screen-Space GI)", ssgi, out var sg))
                vr.EnableSsgi = sg;
            Note("Screen-space global illumination.");
        }
        else
        {
            ImGui.TextDisabled("  SSGI requires Deferred mode");
        }

        ImGui.Spacing();
        Header("Reflections");
        if (deferred)
        {
            bool ssr = vr.EnableSsr;
            if (Toggle("SSR  (Screen-Space Reflections)", ssr, out var sr))
                vr.EnableSsr = sr;
            Note("Screen-space reflections.");
        }
        else
        {
            ImGui.TextDisabled("  SSR requires Deferred mode");
        }

        ImGui.Spacing();

        // ---- Ray Tracing ----
        Header("Ray Tracing");
        var rt = _editor.RayTracingSettings;
        if (rt != null)
        {
            bool rtAvail = rt.HardwareAvailable;
            if (!rtAvail)
            {
                ImGui.TextColored(ColWarn, "  Hardware RT not supported on this GPU.");
            }
            else
            {
                int rtMode = (int)rt.Mode;
                string[] rtModes = { "Off", "Hardware" };
                if (ImGui.Combo("RT Mode", ref rtMode, rtModes, rtModes.Length))
                    rt.Mode = (RayTracingMode)rtMode;

                if (rt.Mode == RayTracingMode.Hardware)
                {
                    if (Toggle("RT Shadows",     rt.EnableRayTracedShadows,     out var rts)) rt.EnableRayTracedShadows     = rts;
                    if (Toggle("RT Reflections", rt.EnableRayTracedReflections, out var rtr)) rt.EnableRayTracedReflections = rtr;
                }
            }
        }
        else
        {
            ImGui.TextColored(ColWarn, "  RT settings unavailable.");
        }

        ImGui.Spacing();
    }

    // ====================================================================
    // POST-PROCESS
    // ====================================================================
    private void SectionPostProcess()
    {
        if (!ImGui.CollapsingHeader("Post-Processing")) return;

        var vr = _editor.ViewportRenderer;
        bool deferred = vr?.EnableDeferredLighting ?? false;

        // ---- Bloom (renderer) ----
        if (vr != null)
        {
            Header("Bloom");
            if (deferred)
            {
                bool bloom = vr.EnableBloom;
                if (Toggle("Bloom", bloom, out var bl)) vr.EnableBloom = bl;
                if (vr.EnableBloom)
                {
                    if (Slider("Threshold", vr.BloomThreshold, 0f, 3f, out var bt)) vr.BloomThreshold = bt;
                    if (Slider("Intensity", vr.BloomIntensity, 0f, 0.5f, out var bi)) vr.BloomIntensity = bi;
                }
            }
            else
            {
                ImGui.TextDisabled("  Bloom requires Deferred mode");
            }
            ImGui.Spacing();
        }

        // ---- Post-process (Viewport Renderer) ----
        if (vr != null)
        {
            Header("Vignette");
            if (deferred)
            {
                if (Toggle("Vignette", vr.EnableVignette, out var vig)) vr.EnableVignette = vig;
                if (vr.EnableVignette)
                {
                    if (Slider("Intensity##vig",  vr.VignetteIntensity,  0f, 1f, out var vi)) vr.VignetteIntensity  = vi;
                    if (Slider("Radius##vig",     vr.VignetteRadius,     0f, 2f, out var vr2)) vr.VignetteRadius    = vr2;
                    if (Slider("Smoothness##vig", vr.VignetteSmoothness, 0f, 1f, out var vs)) vr.VignetteSmoothness = vs;
                }
            }
            else
            {
                ImGui.TextDisabled("  Vignette requires Deferred mode");
            }

        }

    }

    // ====================================================================
    // DISPLAY
    // ====================================================================
    private void SectionDisplay()
    {
        if (!ImGui.CollapsingHeader("Display")) return;

        bool vsync = _editor.VSyncEnabled;
        if (Toggle("V-Sync", vsync, out var vs)) _editor.VSyncEnabled = vs;

        ImGui.Spacing();
    }
}
