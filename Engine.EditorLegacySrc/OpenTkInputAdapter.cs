using System;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Engine.Core;
using Engine.Math;

namespace Engine.Editor;

public sealed class OpenTkInputAdapter : IDisposable
{
    private readonly NativeWindow _window;

    public OpenTkInputAdapter(NativeWindow window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));

        _window.KeyDown += OnKeyDown;
        _window.KeyUp += OnKeyUp;
        _window.MouseDown += OnMouseDown;
        _window.MouseUp += OnMouseUp;
        _window.MouseMove += OnMouseMove;
        _window.MouseWheel += OnMouseWheel;
        _window.FocusedChanged += OnFocusChanged;

        var startPos = _window.MousePosition;
        Input.OverrideMousePosition(new Vector2((float)startPos.X, (float)startPos.Y));
    }

    public void Dispose()
    {
        _window.KeyDown -= OnKeyDown;
        _window.KeyUp -= OnKeyUp;
        _window.MouseDown -= OnMouseDown;
        _window.MouseUp -= OnMouseUp;
        _window.MouseMove -= OnMouseMove;
        _window.MouseWheel -= OnMouseWheel;
        _window.FocusedChanged -= OnFocusChanged;
    }

    private static void OnKeyDown(KeyboardKeyEventArgs e)
    {
        if (TryMapKey(e.Key, out var key))
            Input.SubmitKeyDown(key);
    }

    private static void OnKeyUp(KeyboardKeyEventArgs e)
    {
        if (TryMapKey(e.Key, out var key))
            Input.SubmitKeyUp(key);
    }

    private static void OnMouseDown(MouseButtonEventArgs e)
    {
        Input.SubmitMouseDown((int)e.Button);
    }

    private static void OnMouseUp(MouseButtonEventArgs e)
    {
        Input.SubmitMouseUp((int)e.Button);
    }

    private static void OnMouseMove(MouseMoveEventArgs e)
    {
        var abs = new Vector2((float)e.X, (float)e.Y);
        var delta = new Vector2((float)e.DeltaX, (float)e.DeltaY);
        Input.SubmitMouseMove(abs, delta);
    }

    private static void OnMouseWheel(MouseWheelEventArgs e)
    {
        Input.SubmitMouseWheel((float)e.OffsetY);
    }

    private static void OnFocusChanged(FocusedChangedEventArgs e)
    {
        Input.SubmitFocusChanged(e.IsFocused);
    }

    private static bool TryMapKey(Keys key, out KeyCode code)
    {
        switch (key)
        {
            case Keys.A: code = KeyCode.A; return true;
            case Keys.B: code = KeyCode.B; return true;
            case Keys.C: code = KeyCode.C; return true;
            case Keys.D: code = KeyCode.D; return true;
            case Keys.E: code = KeyCode.E; return true;
            case Keys.F: code = KeyCode.F; return true;
            case Keys.G: code = KeyCode.G; return true;
            case Keys.H: code = KeyCode.H; return true;
            case Keys.I: code = KeyCode.I; return true;
            case Keys.J: code = KeyCode.J; return true;
            case Keys.K: code = KeyCode.K; return true;
            case Keys.L: code = KeyCode.L; return true;
            case Keys.M: code = KeyCode.M; return true;
            case Keys.N: code = KeyCode.N; return true;
            case Keys.O: code = KeyCode.O; return true;
            case Keys.P: code = KeyCode.P; return true;
            case Keys.Q: code = KeyCode.Q; return true;
            case Keys.R: code = KeyCode.R; return true;
            case Keys.S: code = KeyCode.S; return true;
            case Keys.T: code = KeyCode.T; return true;
            case Keys.U: code = KeyCode.U; return true;
            case Keys.V: code = KeyCode.V; return true;
            case Keys.W: code = KeyCode.W; return true;
            case Keys.X: code = KeyCode.X; return true;
            case Keys.Y: code = KeyCode.Y; return true;
            case Keys.Z: code = KeyCode.Z; return true;

            case Keys.D0: code = KeyCode.Alpha0; return true;
            case Keys.D1: code = KeyCode.Alpha1; return true;
            case Keys.D2: code = KeyCode.Alpha2; return true;
            case Keys.D3: code = KeyCode.Alpha3; return true;
            case Keys.D4: code = KeyCode.Alpha4; return true;
            case Keys.D5: code = KeyCode.Alpha5; return true;
            case Keys.D6: code = KeyCode.Alpha6; return true;
            case Keys.D7: code = KeyCode.Alpha7; return true;
            case Keys.D8: code = KeyCode.Alpha8; return true;
            case Keys.D9: code = KeyCode.Alpha9; return true;

            case Keys.F1: code = KeyCode.F1; return true;
            case Keys.F2: code = KeyCode.F2; return true;
            case Keys.F3: code = KeyCode.F3; return true;
            case Keys.F4: code = KeyCode.F4; return true;
            case Keys.F5: code = KeyCode.F5; return true;
            case Keys.F6: code = KeyCode.F6; return true;
            case Keys.F7: code = KeyCode.F7; return true;
            case Keys.F8: code = KeyCode.F8; return true;
            case Keys.F9: code = KeyCode.F9; return true;
            case Keys.F10: code = KeyCode.F10; return true;
            case Keys.F11: code = KeyCode.F11; return true;
            case Keys.F12: code = KeyCode.F12; return true;

            case Keys.Escape: code = KeyCode.Escape; return true;
            case Keys.Space: code = KeyCode.Space; return true;
            case Keys.Tab: code = KeyCode.Tab; return true;
            case Keys.Enter: code = KeyCode.Enter; return true;
            case Keys.Backspace: code = KeyCode.Backspace; return true;

            case Keys.LeftShift: code = KeyCode.LeftShift; return true;
            case Keys.RightShift: code = KeyCode.RightShift; return true;
            case Keys.LeftControl: code = KeyCode.LeftControl; return true;
            case Keys.RightControl: code = KeyCode.RightControl; return true;
            case Keys.LeftAlt: code = KeyCode.LeftAlt; return true;
            case Keys.RightAlt: code = KeyCode.RightAlt; return true;
            case Keys.LeftSuper: code = KeyCode.LeftSuper; return true;
            case Keys.RightSuper: code = KeyCode.RightSuper; return true;

            case Keys.CapsLock: code = KeyCode.CapsLock; return true;

            case Keys.Up: code = KeyCode.UpArrow; return true;
            case Keys.Down: code = KeyCode.DownArrow; return true;
            case Keys.Left: code = KeyCode.LeftArrow; return true;
            case Keys.Right: code = KeyCode.RightArrow; return true;

            case Keys.PageUp: code = KeyCode.PageUp; return true;
            case Keys.PageDown: code = KeyCode.PageDown; return true;
            case Keys.Home: code = KeyCode.Home; return true;
            case Keys.End: code = KeyCode.End; return true;
            case Keys.Insert: code = KeyCode.Insert; return true;
            case Keys.Delete: code = KeyCode.Delete; return true;

            default:
                code = KeyCode.None;
                return false;
        }
    }
}
