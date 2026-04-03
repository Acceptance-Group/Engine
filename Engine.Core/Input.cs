using System;
using System.Collections.Generic;
using Engine.Math;

namespace Engine.Core;

public enum KeyCode
{
    None = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    Alpha0, Alpha1, Alpha2, Alpha3, Alpha4, Alpha5, Alpha6, Alpha7, Alpha8, Alpha9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Escape,
    Space,
    Tab,
    Enter,
    Backspace,
    LeftShift,
    RightShift,
    LeftControl,
    RightControl,
    LeftAlt,
    RightAlt,
    LeftSuper,
    RightSuper,
    CapsLock,
    UpArrow,
    DownArrow,
    LeftArrow,
    RightArrow,
    PageUp,
    PageDown,
    Home,
    End,
    Insert,
    Delete
}

public static class Input
{
    private const int MouseButtonCount = 3;

    private static readonly HashSet<KeyCode> _heldKeys = new();
    private static readonly HashSet<KeyCode> _keysDown = new();
    private static readonly HashSet<KeyCode> _keysUp = new();
    private static readonly HashSet<KeyCode> _keysDownBuffer = new();
    private static readonly HashSet<KeyCode> _keysUpBuffer = new();

    private static readonly bool[] _mouseButtons = new bool[MouseButtonCount];
    private static readonly bool[] _mouseButtonsDown = new bool[MouseButtonCount];
    private static readonly bool[] _mouseButtonsUp = new bool[MouseButtonCount];
    private static readonly bool[] _mouseButtonsDownBuffer = new bool[MouseButtonCount];
    private static readonly bool[] _mouseButtonsUpBuffer = new bool[MouseButtonCount];

    private static bool _initialized;
    private static bool _suppressNextMouseDelta;

    private static Vector2 _mousePosition;
    private static Vector2 _mouseDelta;
    private static Vector2 _pendingMouseDelta;
    private static float _scrollDelta;
    private static float _pendingScrollDelta;

    private static readonly List<char> _textInput = new();
    private static readonly List<char> _textInputBuffer = new();

    public static bool IsInitialized => _initialized;

    public static Vector2 MousePosition
    {
        get
        {
            EnsureInitialized();
            return _mousePosition;
        }
    }

    public static IReadOnlyList<char> TextInput
    {
        get
        {
            EnsureInitialized();
            return _textInput;
        }
    }

    public static Vector2 MouseDelta
    {
        get
        {
            EnsureInitialized();
            return _mouseDelta;
        }
    }

    public static float ScrollDelta
    {
        get
        {
            EnsureInitialized();
            return _scrollDelta;
        }
    }

    public static void Initialize()
    {
        if (_initialized)
            return;

        ResetState();
        _initialized = true;
    }

    public static void Update()
    {
        EnsureInitialized();

        _keysDown.Clear();
        foreach (KeyCode key in _keysDownBuffer)
            _keysDown.Add(key);
        _keysDownBuffer.Clear();

        _keysUp.Clear();
        foreach (KeyCode key in _keysUpBuffer)
            _keysUp.Add(key);
        _keysUpBuffer.Clear();

        for (int i = 0; i < MouseButtonCount; i++)
        {
            _mouseButtonsDown[i] = _mouseButtonsDownBuffer[i];
            _mouseButtonsUp[i] = _mouseButtonsUpBuffer[i];
            _mouseButtonsDownBuffer[i] = false;
            _mouseButtonsUpBuffer[i] = false;
        }

        _mouseDelta = _pendingMouseDelta;
        _pendingMouseDelta = Vector2.Zero;

        _scrollDelta = _pendingScrollDelta;
        _pendingScrollDelta = 0f;

        _textInput.Clear();
        if (_textInputBuffer.Count != 0)
        {
            _textInput.AddRange(_textInputBuffer);
            _textInputBuffer.Clear();
        }
    }

    public static void SubmitTextInput(char c)
    {
        if (!_initialized)
            return;

        if (c == '\0')
            return;

        _textInputBuffer.Add(c);
    }

    public static bool GetKey(KeyCode key)
    {
        EnsureInitialized();
        return _heldKeys.Contains(key);
    }

    public static bool GetKeyDown(KeyCode key)
    {
        EnsureInitialized();
        return _keysDown.Contains(key);
    }

    public static bool GetKeyUp(KeyCode key)
    {
        EnsureInitialized();
        return _keysUp.Contains(key);
    }

    public static bool GetMouseButton(int button)
    {
        EnsureInitialized();
        return IsValidMouseButton(button) && _mouseButtons[button];
    }

    public static bool GetMouseButtonDown(int button)
    {
        EnsureInitialized();
        return IsValidMouseButton(button) && _mouseButtonsDown[button];
    }

    public static bool GetMouseButtonUp(int button)
    {
        EnsureInitialized();
        return IsValidMouseButton(button) && _mouseButtonsUp[button];
    }

    public static void OverrideMousePosition(Vector2 absolutePosition, bool suppressDelta = true)
    {
        EnsureInitialized();
        _mousePosition = absolutePosition;
        _pendingMouseDelta = Vector2.Zero;
        if (suppressDelta)
            _suppressNextMouseDelta = true;
    }

    public static void SubmitKeyDown(KeyCode key)
    {
        if (!_initialized)
            return;

        if (_heldKeys.Add(key))
            _keysDownBuffer.Add(key);
    }

    public static void SubmitKeyUp(KeyCode key)
    {
        if (!_initialized)
            return;

        if (_heldKeys.Remove(key))
            _keysUpBuffer.Add(key);
    }

    public static void SubmitMouseDown(int button)
    {
        if (!_initialized)
            return;

        if (!IsValidMouseButton(button))
            return;

        if (!_mouseButtons[button])
            _mouseButtonsDownBuffer[button] = true;

        _mouseButtons[button] = true;
    }

    public static void SubmitMouseUp(int button)
    {
        if (!_initialized)
            return;

        if (!IsValidMouseButton(button))
            return;

        if (_mouseButtons[button])
            _mouseButtonsUpBuffer[button] = true;

        _mouseButtons[button] = false;
    }

    public static void SubmitMouseMove(Vector2 absolutePosition, Vector2 rawDelta)
    {
        if (!_initialized)
            return;

        if (_suppressNextMouseDelta)
        {
            _suppressNextMouseDelta = false;
        }
        else
        {
            if (rawDelta.X != 0f || rawDelta.Y != 0f)
            {
                _pendingMouseDelta += new Vector2(rawDelta.X, -rawDelta.Y);
            }
        }

        _mousePosition = absolutePosition;
    }

    public static void SubmitMouseWheel(float offsetY)
    {
        if (!_initialized)
            return;

        _pendingScrollDelta += offsetY;
    }

    public static void SubmitFocusChanged(bool isFocused)
    {
        if (!isFocused)
            ResetState();
    }

    private static void ResetState()
    {
        _heldKeys.Clear();
        _keysDown.Clear();
        _keysUp.Clear();
        _keysDownBuffer.Clear();
        _keysUpBuffer.Clear();

        Array.Clear(_mouseButtons, 0, _mouseButtons.Length);
        Array.Clear(_mouseButtonsDown, 0, _mouseButtonsDown.Length);
        Array.Clear(_mouseButtonsUp, 0, _mouseButtonsUp.Length);
        Array.Clear(_mouseButtonsDownBuffer, 0, _mouseButtonsDownBuffer.Length);
        Array.Clear(_mouseButtonsUpBuffer, 0, _mouseButtonsUpBuffer.Length);

        _mouseDelta = Vector2.Zero;
        _pendingMouseDelta = Vector2.Zero;
        _scrollDelta = 0f;
        _pendingScrollDelta = 0f;
        _suppressNextMouseDelta = true;

        _textInput.Clear();
        _textInputBuffer.Clear();
    }

    private static bool IsValidMouseButton(int button) =>
        button >= 0 && button < MouseButtonCount;

    private static void EnsureInitialized()
    {
        if (!_initialized)
            throw new InvalidOperationException("Input.Initialize must be called before accessing input state.");
    }


}
