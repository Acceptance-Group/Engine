using System.Collections.Generic;
using ImGuiNET;

namespace Engine.Editor;

public sealed class ProfilerWindow
{
    private readonly EditorApplication _editor;
    private readonly Queue<float> _fpsHistory = new();
    private readonly Queue<float> _frameTimeHistory = new();
    private readonly int _maxHistorySize = 100;
    private float _currentFps;
    private float _currentFrameTimeMs;
    private float _deltaTime;

    public bool Visible { get; set; } = true;

    public ProfilerWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    public void EndFrame(float deltaTime)
    {
        _deltaTime = deltaTime;
        _currentFrameTimeMs = deltaTime * 1000.0f;
        _currentFps = deltaTime > 0.0f ? 1.0f / deltaTime : 0.0f;

        _fpsHistory.Enqueue(_currentFps);
        _frameTimeHistory.Enqueue(_currentFrameTimeMs);

        if (_fpsHistory.Count > _maxHistorySize)
            _fpsHistory.Dequeue();
        if (_frameTimeHistory.Count > _maxHistorySize)
            _frameTimeHistory.Dequeue();
    }

    public void Render()
    {
        if (!Visible)
            return;

        bool visible = Visible;
        if (ImGui.Begin("Profiler", ref visible))
        {
            Visible = visible;

            ImGui.Text($"FPS: {_currentFps:F1}");
            ImGui.Text($"Frame Time: {_currentFrameTimeMs:F2} ms");
            ImGui.Text($"Delta Time: {_deltaTime:F4} s");

            var vr = _editor.ViewportRenderer;
            if (vr != null)
            {
                ImGui.Separator();
                ImGui.Text($"Lights: {vr.LastFrameLightCount}");
                ImGui.Text($"Max Lights/Cluster: {vr.LastFrameClusterMaxLightsPerCluster}");
                ImGui.Text($"Dropped Light Refs: {vr.LastFrameClusterDroppedLightRefs}");
            }

            ImGui.Separator();

            if (_fpsHistory.Count > 0)
            {
                float[] fpsArray = _fpsHistory.ToArray();
                ImGui.PlotLines("FPS", ref fpsArray[0], fpsArray.Length, 0, string.Empty, 0, 200, new System.Numerics.Vector2(0, 100));
            }

            if (_frameTimeHistory.Count > 0)
            {
                float[] frameTimeArray = _frameTimeHistory.ToArray();
                ImGui.PlotLines("Frame Time (ms)", ref frameTimeArray[0], frameTimeArray.Length, 0, string.Empty, 0, 100, new System.Numerics.Vector2(0, 100));
            }
        }
        ImGui.End();
    }
}
