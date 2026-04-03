using System;
using Engine.Core;
using Engine.Math;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Engine.Editor;

public sealed class InputAdapter : IDisposable
{
    private readonly IInputContext _input;
    private IKeyboard? _keyboard;
    private IMouse? _mouse;
    private Vector2 _lastMousePos;
    private bool _hasLastMousePos;

    public IMouse? Mouse => _mouse;

    public InputAdapter(IWindow window)
    {
        _input = window.CreateInput();

        if (_input.Keyboards.Count > 0)
        {
            _keyboard = _input.Keyboards[0];
            _keyboard.KeyDown += OnKeyDown;
            _keyboard.KeyUp += OnKeyUp;
            _keyboard.KeyChar += OnKeyChar;
        }

        if (_input.Mice.Count > 0)
        {
            _mouse = _input.Mice[0];
            _mouse.MouseDown += OnMouseDown;
            _mouse.MouseUp += OnMouseUp;
            _mouse.MouseMove += OnMouseMove;
            _mouse.Scroll += OnMouseScroll;

            var pos = _mouse.Position;
            _lastMousePos = new Vector2(pos.X, pos.Y);
            _hasLastMousePos = true;
            Input.OverrideMousePosition(_lastMousePos);
        }
    }

    public void Dispose()
    {
        if (_keyboard != null)
        {
            _keyboard.KeyDown -= OnKeyDown;
            _keyboard.KeyUp -= OnKeyUp;
            _keyboard.KeyChar -= OnKeyChar;
        }

        if (_mouse != null)
        {
            _mouse.MouseDown -= OnMouseDown;
            _mouse.MouseUp -= OnMouseUp;
            _mouse.MouseMove -= OnMouseMove;
            _mouse.Scroll -= OnMouseScroll;
        }

        _input.Dispose();
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        if (TryMapKey(key, out var code))
            Input.SubmitKeyDown(code);
    }

    private void OnKeyUp(IKeyboard keyboard, Key key, int scancode)
    {
        if (TryMapKey(key, out var code))
            Input.SubmitKeyUp(code);
    }

    private void OnKeyChar(IKeyboard keyboard, char c)
    {
        Input.SubmitTextInput(c);
    }

    private void OnMouseDown(IMouse mouse, MouseButton button)
    {
        if (TryMapMouseButton(button, out int b))
            Input.SubmitMouseDown(b);
    }

    private void OnMouseUp(IMouse mouse, MouseButton button)
    {
        if (TryMapMouseButton(button, out int b))
            Input.SubmitMouseUp(b);
    }

    private void OnMouseMove(IMouse mouse, System.Numerics.Vector2 position)
    {
        var abs = new Vector2(position.X, position.Y);
        Vector2 delta = Vector2.Zero;
        if (_hasLastMousePos)
        {
            delta = new Vector2(abs.X - _lastMousePos.X, abs.Y - _lastMousePos.Y);
        }

        _lastMousePos = abs;
        _hasLastMousePos = true;
        Input.SubmitMouseMove(abs, delta);
    }

    private void OnMouseScroll(IMouse mouse, ScrollWheel scrollWheel)
    {
        Input.SubmitMouseWheel(scrollWheel.Y);
    }

    private static bool TryMapMouseButton(MouseButton button, out int index)
    {
        switch (button)
        {
            case MouseButton.Left:
                index = 0;
                return true;
            case MouseButton.Right:
                index = 1;
                return true;
            case MouseButton.Middle:
                index = 2;
                return true;
            default:
                index = -1;
                return false;
        }
    }

    private static bool TryMapKey(Key key, out KeyCode code)
    {
        switch (key)
        {
            case Key.A: code = KeyCode.A; return true;
            case Key.B: code = KeyCode.B; return true;
            case Key.C: code = KeyCode.C; return true;
            case Key.D: code = KeyCode.D; return true;
            case Key.E: code = KeyCode.E; return true;
            case Key.F: code = KeyCode.F; return true;
            case Key.G: code = KeyCode.G; return true;
            case Key.H: code = KeyCode.H; return true;
            case Key.I: code = KeyCode.I; return true;
            case Key.J: code = KeyCode.J; return true;
            case Key.K: code = KeyCode.K; return true;
            case Key.L: code = KeyCode.L; return true;
            case Key.M: code = KeyCode.M; return true;
            case Key.N: code = KeyCode.N; return true;
            case Key.O: code = KeyCode.O; return true;
            case Key.P: code = KeyCode.P; return true;
            case Key.Q: code = KeyCode.Q; return true;
            case Key.R: code = KeyCode.R; return true;
            case Key.S: code = KeyCode.S; return true;
            case Key.T: code = KeyCode.T; return true;
            case Key.U: code = KeyCode.U; return true;
            case Key.V: code = KeyCode.V; return true;
            case Key.W: code = KeyCode.W; return true;
            case Key.X: code = KeyCode.X; return true;
            case Key.Y: code = KeyCode.Y; return true;
            case Key.Z: code = KeyCode.Z; return true;

            case Key.Number0: code = KeyCode.Alpha0; return true;
            case Key.Number1: code = KeyCode.Alpha1; return true;
            case Key.Number2: code = KeyCode.Alpha2; return true;
            case Key.Number3: code = KeyCode.Alpha3; return true;
            case Key.Number4: code = KeyCode.Alpha4; return true;
            case Key.Number5: code = KeyCode.Alpha5; return true;
            case Key.Number6: code = KeyCode.Alpha6; return true;
            case Key.Number7: code = KeyCode.Alpha7; return true;
            case Key.Number8: code = KeyCode.Alpha8; return true;
            case Key.Number9: code = KeyCode.Alpha9; return true;

            case Key.F1: code = KeyCode.F1; return true;
            case Key.F2: code = KeyCode.F2; return true;
            case Key.F3: code = KeyCode.F3; return true;
            case Key.F4: code = KeyCode.F4; return true;
            case Key.F5: code = KeyCode.F5; return true;
            case Key.F6: code = KeyCode.F6; return true;
            case Key.F7: code = KeyCode.F7; return true;
            case Key.F8: code = KeyCode.F8; return true;
            case Key.F9: code = KeyCode.F9; return true;
            case Key.F10: code = KeyCode.F10; return true;
            case Key.F11: code = KeyCode.F11; return true;
            case Key.F12: code = KeyCode.F12; return true;

            case Key.Escape: code = KeyCode.Escape; return true;
            case Key.Space: code = KeyCode.Space; return true;
            case Key.Tab: code = KeyCode.Tab; return true;
            case Key.Enter: code = KeyCode.Enter; return true;
            case Key.Backspace: code = KeyCode.Backspace; return true;

            case Key.ShiftLeft: code = KeyCode.LeftShift; return true;
            case Key.ShiftRight: code = KeyCode.RightShift; return true;
            case Key.ControlLeft: code = KeyCode.LeftControl; return true;
            case Key.ControlRight: code = KeyCode.RightControl; return true;
            case Key.AltLeft: code = KeyCode.LeftAlt; return true;
            case Key.AltRight: code = KeyCode.RightAlt; return true;
            case Key.SuperLeft: code = KeyCode.LeftSuper; return true;
            case Key.SuperRight: code = KeyCode.RightSuper; return true;

            case Key.CapsLock: code = KeyCode.CapsLock; return true;

            case Key.Up: code = KeyCode.UpArrow; return true;
            case Key.Down: code = KeyCode.DownArrow; return true;
            case Key.Left: code = KeyCode.LeftArrow; return true;
            case Key.Right: code = KeyCode.RightArrow; return true;

            case Key.PageUp: code = KeyCode.PageUp; return true;
            case Key.PageDown: code = KeyCode.PageDown; return true;
            case Key.Home: code = KeyCode.Home; return true;
            case Key.End: code = KeyCode.End; return true;
            case Key.Insert: code = KeyCode.Insert; return true;
            case Key.Delete: code = KeyCode.Delete; return true;

            default:
                code = KeyCode.None;
                return false;
        }
    }
}
