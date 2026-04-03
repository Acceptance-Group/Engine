using System;
using Engine.Core;
using Engine.RHI;
using Engine.RHI.Silk;
using Silk.NET.Windowing;

namespace Engine.EngineLegacySrc;

public sealed class EditorApplication : IDisposable
{
    private readonly IWindow _window;
    private readonly InputAdapter _input;
    private readonly IRhiDevice _device;

    public EditorApplication()
    {
        var opts = WindowOptions.Default;
        opts.Title = "Engine";
        opts.Size = new Silk.NET.Maths.Vector2D<int>(1920, 1080);
        opts.IsVisible = true;

        _window = Window.Create(opts);

        _window.Load += OnLoad;
        _window.Update += OnUpdate;
        _window.Closing += OnClosing;
        _window.FocusChanged += OnFocusChanged;

        Input.Initialize();
        _input = new InputAdapter(_window);

        _device = new SilkRhiFactory().CreateDevice(RhiBackend.Vulkan);
    }

    public void Run()
    {
        _window.Run();
    }

    private void OnLoad()
    {
    }

    private void OnUpdate(double deltaTime)
    {
        Input.Update();
    }

    private void OnClosing()
    {
    }

    private void OnFocusChanged(bool focused)
    {
        Input.SubmitFocusChanged(focused);
    }

    public void Dispose()
    {
        _device.Dispose();
        _input.Dispose();
        _window.Dispose();
    }
}
