using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using ImGuiNET;
using Silk.NET.Core.Native;

namespace Engine.Editor;

public sealed class ImGuiController : IDisposable
{
    private static readonly object NativeLoadLock = new();
    private static IntPtr _cimguiHandle;
    private static bool _nativeBound;
    private static string? _loadedCimguiPath;

    private IntPtr _context;
    private bool _frameBegun;
    private int _width;
    private int _height;
    private ImDrawDataPtr _drawData;
    private bool _mouseInputEnabled = true;
    private bool _keyboardInputEnabled = true;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetClipboardTextCallback(IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetClipboardTextCallback(IntPtr userData, IntPtr text);

    private static readonly GetClipboardTextCallback _getClipboardTextCallback = GetClipboardText;
    private static readonly SetClipboardTextCallback _setClipboardTextCallback = SetClipboardText;
    private static IntPtr _clipboardTextPtr = IntPtr.Zero;

    private static void Trace(string message)
    {
    }

    [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl, EntryPoint = "igGetVersion")]
    private static extern IntPtr igGetVersion();

    [DllImport("cimgui", CallingConvention = CallingConvention.Cdecl, EntryPoint = "igDebugCheckVersionAndDataLayout")]
    private static extern unsafe void igDebugCheckVersionAndDataLayout(
        byte* versionStr,
        nuint sz_io,
        nuint sz_style,
        nuint sz_vec2,
        nuint sz_vec4,
        nuint sz_drawvert,
        nuint sz_drawidx);

    public IntPtr Context => _context;
    public static string? LoadedCimguiPath => _loadedCimguiPath;
    public ImDrawDataPtr DrawData => _drawData;

    internal static void BootstrapNative()
    {
        EnsureNativeImGuiBound();
    }

    private static readonly (KeyCode key, ImGuiKey imguiKey)[] KeyMap =
    {
        (KeyCode.Tab, ImGuiKey.Tab),
        (KeyCode.LeftArrow, ImGuiKey.LeftArrow),
        (KeyCode.RightArrow, ImGuiKey.RightArrow),
        (KeyCode.UpArrow, ImGuiKey.UpArrow),
        (KeyCode.DownArrow, ImGuiKey.DownArrow),
        (KeyCode.PageUp, ImGuiKey.PageUp),
        (KeyCode.PageDown, ImGuiKey.PageDown),
        (KeyCode.Home, ImGuiKey.Home),
        (KeyCode.End, ImGuiKey.End),
        (KeyCode.Insert, ImGuiKey.Insert),
        (KeyCode.Delete, ImGuiKey.Delete),
        (KeyCode.Backspace, ImGuiKey.Backspace),
        (KeyCode.Space, ImGuiKey.Space),
        (KeyCode.Enter, ImGuiKey.Enter),
        (KeyCode.Escape, ImGuiKey.Escape),

        (KeyCode.A, ImGuiKey.A),
        (KeyCode.C, ImGuiKey.C),
        (KeyCode.V, ImGuiKey.V),
        (KeyCode.X, ImGuiKey.X),
        (KeyCode.Y, ImGuiKey.Y),
        (KeyCode.Z, ImGuiKey.Z),

        (KeyCode.LeftControl, ImGuiKey.LeftCtrl),
        (KeyCode.RightControl, ImGuiKey.RightCtrl),
        (KeyCode.LeftShift, ImGuiKey.LeftShift),
        (KeyCode.RightShift, ImGuiKey.RightShift),
        (KeyCode.LeftAlt, ImGuiKey.LeftAlt),
        (KeyCode.RightAlt, ImGuiKey.RightAlt),
        (KeyCode.LeftSuper, ImGuiKey.LeftSuper),
        (KeyCode.RightSuper, ImGuiKey.RightSuper)
    };

    public ImGuiController(int width, int height)
    {
        EnsureNativeImGuiBound();

        _width = width;
        _height = height;

        _context = ImGui.CreateContext();
        if (_context == IntPtr.Zero)
            throw new InvalidOperationException("ImGui.CreateContext returned null.");

        Trace($"CreateContext: ctx=0x{_context.ToString("X")}, thread={Environment.CurrentManagedThreadId}");

        ImGui.SetCurrentContext(_context);

        Trace($"SetCurrentContext: ctx=0x{_context.ToString("X")}, thread={Environment.CurrentManagedThreadId}");

        try
        {
            string? nativeVer = Marshal.PtrToStringAnsi(igGetVersion());
            Trace($"NativeVersion: {nativeVer}");

            unsafe
            {
                byte* verPtr = (byte*)Marshal.StringToHGlobalAnsi(nativeVer ?? string.Empty);
                try
                {
                    Trace($"Sizes: ImGuiIO={Unsafe.SizeOf<ImGuiIO>()}, ImGuiStyle={Unsafe.SizeOf<ImGuiStyle>()}, Vec2={Unsafe.SizeOf<Vector2>()}, Vec4={Unsafe.SizeOf<Vector4>()}, ImDrawVert={Unsafe.SizeOf<ImDrawVert>()}, ImDrawIdx={Unsafe.SizeOf<ushort>()}");
                    igDebugCheckVersionAndDataLayout(
                        verPtr,
                        (nuint)Unsafe.SizeOf<ImGuiIO>(),
                        (nuint)Unsafe.SizeOf<ImGuiStyle>(),
                        (nuint)Unsafe.SizeOf<Vector2>(),
                        (nuint)Unsafe.SizeOf<Vector4>(),
                        (nuint)Unsafe.SizeOf<ImDrawVert>(),
                        (nuint)Unsafe.SizeOf<ushort>());
                    Trace("DebugCheckVersionAndDataLayout: OK");
                }
                finally
                {
                    Marshal.FreeHGlobal((IntPtr)verPtr);
                }
            }
        }
        catch (Exception e)
        {
            Trace($"DebugCheckVersionAndDataLayout: EX {e.GetType().Name}: {e.Message}");
        }

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        io.BackendFlags |= ImGuiBackendFlags.HasMouseCursors;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;

        SetupClipboard(io);

        // Set ini file path for saving/loading ImGui layout
        string iniPath = Path.Combine(AppContext.BaseDirectory, "imgui.ini");
        unsafe
        {
            byte* iniPathPtr = (byte*)SilkMarshal.StringToPtr(iniPath);
            io.NativePtr->IniFilename = iniPathPtr;
        }
        io.IniSavingRate = 1.0f; // Save every frame

        io.DisplaySize = new Vector2(width, height);
        io.DeltaTime = 1f / 60f;


        // On macOS, scale up UI for Retina displays
        if (OperatingSystem.IsMacOS())
        {
            io.FontGlobalScale = 2.0f;
        }
        if (OperatingSystem.IsMacOS())
        {
        }

        io.Fonts.GetTexDataAsRGBA32(out nint _, out _, out _, out _);

        ApplyLegacyStyle();
    }

    private static void EnsureNativeImGuiBound()
    {
        lock (NativeLoadLock)
        {
            if (_nativeBound)
                return;

            string baseDir = AppContext.BaseDirectory;
            string rid;
            string libName;

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                rid = Environment.Is64BitProcess ? "win-x64" : "win-x86";
                libName = "cimgui.dll";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                rid = "osx";
                libName = "libcimgui.dylib";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                rid = "linux-x64";
                libName = "libcimgui.so";
            }
            else
            {
                throw new PlatformNotSupportedException($"Unsupported OS: {RuntimeInformation.OSDescription}");
            }

            string? parent1 = Directory.GetParent(baseDir)?.FullName;
            string? parent2 = parent1 is not null ? Directory.GetParent(parent1)?.FullName : null;

            string[] roots =
            {
                baseDir,
                parent1 ?? string.Empty,
                parent2 ?? string.Empty
            };

            string[] candidates = new string[roots.Length];
            int c = 0;
            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (string.IsNullOrWhiteSpace(root))
                    continue;

                candidates[c++] = Path.Combine(root, "runtimes", rid, "native", libName);
            }

            if (_cimguiHandle == IntPtr.Zero)
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    string p = candidates[i];
                    if (!File.Exists(p))
                        continue;

                    _cimguiHandle = NativeLibrary.Load(p);
                    _loadedCimguiPath = p;
                    break;
                }

                if (_cimguiHandle == IntPtr.Zero)
                {
                    throw new DllNotFoundException(
                        "Failed to load cimgui.dll. Tried:\n" + string.Join("\n", candidates));
                }
            }

            NativeLibrary.SetDllImportResolver(typeof(ImGui).Assembly, (name, assembly, path) =>
            {
                if (string.Equals(name, "cimgui", StringComparison.OrdinalIgnoreCase))
                    return _cimguiHandle;
                return IntPtr.Zero;
            });

            _nativeBound = true;

            if (!string.IsNullOrWhiteSpace(_loadedCimguiPath))
            {
                Logger.Info($"[ImGui] Loaded native ImGui: {_loadedCimguiPath}");
                Console.Error.WriteLine($"[ImGui] Loaded native ImGui: {_loadedCimguiPath}");
            }
        }
    }

    public void Resize(int width, int height)
    {
        _width = width;
        _height = height;

        if (_context == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ImGuiController));

        ImGui.SetCurrentContext(_context);
        ImGui.GetIO().DisplaySize = new Vector2(width, height);
    }

    public void MakeCurrent()
    {
        if (_context == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ImGuiController));

        ImGui.SetCurrentContext(_context);
    }

    public void BeginFrame(float deltaSeconds)
    {
        if (_frameBegun)
            return;

        if (_context == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ImGuiController));

        ImGui.SetCurrentContext(_context);

        var io = ImGui.GetIO();
        io.DisplaySize = new Vector2(_width, _height);
        io.DeltaTime = deltaSeconds <= 0 ? 1f / 60f : deltaSeconds;

        UpdateInput(io);

        ImGui.NewFrame();
        _frameBegun = true;
    }

    public void EndFrame()
    {
        if (!_frameBegun)
            return;

        if (_context == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ImGuiController));

        ImGui.SetCurrentContext(_context);

        Trace($"EndFrame(before Render): ctx=0x{_context.ToString("X")}, thread={Environment.CurrentManagedThreadId}");

        ImGui.Render();
        Trace($"EndFrame(after Render): ctx=0x{_context.ToString("X")}, thread={Environment.CurrentManagedThreadId}");

        _drawData = ImGui.GetDrawData();
        Trace($"EndFrame(after GetDrawData): cmdLists={_drawData.CmdListsCount}, totalVtx={_drawData.TotalVtxCount}, totalIdx={_drawData.TotalIdxCount}");
        _frameBegun = false;
    }

    public void Dispose()
    {
        if (_context != IntPtr.Zero)
        {
            ImGui.SetCurrentContext(_context);
            ImGui.DestroyContext();
            _context = IntPtr.Zero;
        }
    }

    public void SetMouseInputEnabled(bool enabled)
    {
        _mouseInputEnabled = enabled;
    }

    public void SetKeyboardInputEnabled(bool enabled)
    {
        _keyboardInputEnabled = enabled;
    }

    private void UpdateInput(ImGuiIOPtr io)
    {
        if (_mouseInputEnabled)
        {
            var mp = Input.MousePosition;
            // On macOS, SDL returns logical coords but ImGui expects physical pixels
            if (OperatingSystem.IsMacOS())
            {
                io.AddMousePosEvent(mp.X * 2, mp.Y * 2);
            }
            else
            {
                io.AddMousePosEvent(mp.X, mp.Y);
            }

            io.AddMouseButtonEvent(0, Input.GetMouseButton(0));
            io.AddMouseButtonEvent(1, Input.GetMouseButton(1));
            io.AddMouseButtonEvent(2, Input.GetMouseButton(2));

            float wheel = Input.ScrollDelta;
            if (wheel != 0f)
                io.AddMouseWheelEvent(0f, wheel);
        }
        else
        {
            io.AddMousePosEvent(-100000.0f, -100000.0f);
            io.AddMouseButtonEvent(0, false);
            io.AddMouseButtonEvent(1, false);
            io.AddMouseButtonEvent(2, false);
        }

        if (_keyboardInputEnabled)
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            bool super = Input.GetKey(KeyCode.LeftSuper) || Input.GetKey(KeyCode.RightSuper);

            io.AddKeyEvent(ImGuiKey.ModCtrl, ctrl);
            io.AddKeyEvent(ImGuiKey.ModShift, shift);
            io.AddKeyEvent(ImGuiKey.ModAlt, alt);
            io.AddKeyEvent(ImGuiKey.ModSuper, super);

            for (int i = 0; i < KeyMap.Length; i++)
            {
                var (key, imguiKey) = KeyMap[i];
                io.AddKeyEvent(imguiKey, Input.GetKey(key));
            }

            var chars = Input.TextInput;
            for (int i = 0; i < chars.Count; i++)
                io.AddInputCharacter(chars[i]);
        }
        else
        {
            io.AddKeyEvent(ImGuiKey.ModCtrl, false);
            io.AddKeyEvent(ImGuiKey.ModShift, false);
            io.AddKeyEvent(ImGuiKey.ModAlt, false);
            io.AddKeyEvent(ImGuiKey.ModSuper, false);
            for (int i = 0; i < KeyMap.Length; i++)
                io.AddKeyEvent(KeyMap[i].imguiKey, false);
        }
    }

    private static void SetupClipboard(ImGuiIOPtr io)
    {
        IntPtr setFnPtr = Marshal.GetFunctionPointerForDelegate(_setClipboardTextCallback);
        IntPtr getFnPtr = Marshal.GetFunctionPointerForDelegate(_getClipboardTextCallback);

        try
        {
            Type ioPtrType = typeof(ImGuiIOPtr);

            PropertyInfo? setFnProp = ioPtrType.GetProperty("SetClipboardTextFn");
            PropertyInfo? getFnProp = ioPtrType.GetProperty("GetClipboardTextFn");
            PropertyInfo? userDataProp = ioPtrType.GetProperty("ClipboardUserData");

            if (setFnProp is not null && getFnProp is not null)
            {
                setFnProp.SetValue(io, setFnPtr);
                getFnProp.SetValue(io, getFnPtr);
                userDataProp?.SetValue(io, IntPtr.Zero);
                return;
            }
        }
        catch
        {
        }

        try
        {
            MethodInfo? getPlatformIOMethod = typeof(ImGui).GetMethod("GetPlatformIO", BindingFlags.Public | BindingFlags.Static);
            if (getPlatformIOMethod is null)
                return;

            object? platformIo = getPlatformIOMethod.Invoke(null, null);
            if (platformIo is null)
                return;

            Type platformIoType = platformIo.GetType();
            PropertyInfo? setFnProp = platformIoType.GetProperty("Platform_SetClipboardTextFn");
            PropertyInfo? getFnProp = platformIoType.GetProperty("Platform_GetClipboardTextFn");
            PropertyInfo? userDataProp = platformIoType.GetProperty("Platform_ClipboardUserData");

            if (setFnProp is null || getFnProp is null)
                return;

            setFnProp.SetValue(platformIo, setFnPtr);
            getFnProp.SetValue(platformIo, getFnPtr);
            userDataProp?.SetValue(platformIo, IntPtr.Zero);
        }
        catch
        {
        }
    }

    private static IntPtr GetClipboardText(IntPtr userData)
    {
        try
        {
            string text = Win32Clipboard.GetText() ?? string.Empty;

            if (_clipboardTextPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_clipboardTextPtr);
                _clipboardTextPtr = IntPtr.Zero;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
            _clipboardTextPtr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, _clipboardTextPtr, bytes.Length);
            return _clipboardTextPtr;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static void SetClipboardText(IntPtr userData, IntPtr text)
    {
        try
        {
            if (text == IntPtr.Zero)
                return;
            string s = Marshal.PtrToStringUTF8(text) ?? string.Empty;
            Win32Clipboard.SetText(s);
        }
        catch
        {
        }
    }

    private static class Win32Clipboard
    {
        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        public static string? GetText()
        {
            if (!OpenClipboard(IntPtr.Zero))
                return null;
            try
            {
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero)
                    return null;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero)
                    return null;
                try
                {
                    return Marshal.PtrToStringUni(ptr);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static void SetText(string text)
        {
            if (!OpenClipboard(IntPtr.Zero))
                return;

            try
            {
                EmptyClipboard();
                int bytes = (text.Length + 1) * 2;
                IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
                if (hGlobal == IntPtr.Zero)
                    return;

                IntPtr target = GlobalLock(hGlobal);
                if (target == IntPtr.Zero)
                    return;

                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                    Marshal.WriteInt16(target, text.Length * 2, 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                SetClipboardData(CF_UNICODETEXT, hGlobal);
            }
            finally
            {
                CloseClipboard();
            }
        }
    }

    private static void ApplyLegacyStyle()
    {
        ImGuiStylePtr style = ImGui.GetStyle();
        style.WindowRounding = 5.0f;
        style.FrameRounding = 5.0f;
        style.ScrollbarRounding = 5.0f;
        style.GrabRounding = 5.0f;
        style.TabRounding = 5.0f;
        style.WindowBorderSize = 1.0f;
        style.FrameBorderSize = 1.0f;
        style.PopupBorderSize = 1.0f;
        style.PopupRounding = 5.0f;

        RangeAccessor<Vector4> colors = style.Colors;

        static void Set(RangeAccessor<Vector4> c, ImGuiCol col, Vector4 value)
        {
            int i = (int)col;
            if ((uint)i >= (uint)c.Count)
            {
                Trace($"[ImGui] Style color index out of range: {i} >= {c.Count}");
                return;
            }
            c[i] = value;
        }

        Set(colors, ImGuiCol.Text, new Vector4(0.92f, 0.92f, 0.92f, 1.00f));
        Set(colors, ImGuiCol.TextDisabled, new Vector4(0.44f, 0.44f, 0.44f, 1.00f));
        Set(colors, ImGuiCol.WindowBg, new Vector4(0.06f, 0.06f, 0.06f, 1.00f));
        Set(colors, ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.06f, 1.00f));
        Set(colors, ImGuiCol.PopupBg, new Vector4(0.08f, 0.08f, 0.08f, 0.94f));
        Set(colors, ImGuiCol.Border, new Vector4(0.31f, 0.31f, 0.31f, 0.2f));
        Set(colors, ImGuiCol.BorderShadow, new Vector4(0.00f, 0.00f, 0.00f, 0.00f));
        Set(colors, ImGuiCol.FrameBg, new Vector4(0.11f, 0.11f, 0.11f, 1.00f));
        Set(colors, ImGuiCol.FrameBgHovered, new Vector4(0.21f, 0.21f, 0.21f, 1.00f));
        Set(colors, ImGuiCol.FrameBgActive, new Vector4(0.31f, 0.31f, 0.31f, 1.00f));
        Set(colors, ImGuiCol.TitleBg, new Vector4(0.11f, 0.11f, 0.11f, 1.00f));
        Set(colors, ImGuiCol.TitleBgActive, new Vector4(0.21f, 0.21f, 0.21f, 1.00f));
        Set(colors, ImGuiCol.TitleBgCollapsed, new Vector4(0.11f, 0.11f, 0.11f, 1.00f));
        Set(colors, ImGuiCol.MenuBarBg, new Vector4(0.11f, 0.11f, 0.11f, 1.00f));
        Set(colors, ImGuiCol.ScrollbarBg, new Vector4(0.06f, 0.06f, 0.06f, 0.53f));
        Set(colors, ImGuiCol.ScrollbarGrab, new Vector4(0.31f, 0.31f, 0.31f, 1.00f));
        Set(colors, ImGuiCol.ScrollbarGrabHovered, new Vector4(0.41f, 0.41f, 0.41f, 1.00f));
        Set(colors, ImGuiCol.ScrollbarGrabActive, new Vector4(0.51f, 0.51f, 0.51f, 1.00f));
        Set(colors, ImGuiCol.CheckMark, new Vector4(0.78f, 0.78f, 0.78f, 1.00f));
        Set(colors, ImGuiCol.SliderGrab, new Vector4(0.78f, 0.78f, 0.78f, 1.00f));
        Set(colors, ImGuiCol.SliderGrabActive, new Vector4(0.88f, 0.88f, 0.88f, 1.00f));
        Set(colors, ImGuiCol.Button, new Vector4(0.21f, 0.21f, 0.21f, 1.00f));
        Set(colors, ImGuiCol.ButtonHovered, new Vector4(0.31f, 0.31f, 0.31f, 1.00f));
        Set(colors, ImGuiCol.ButtonActive, new Vector4(0.41f, 0.41f, 0.41f, 1.00f));
        Set(colors, ImGuiCol.Header, new Vector4(0.21f, 0.21f, 0.21f, 0.31f));
        Set(colors, ImGuiCol.HeaderHovered, new Vector4(0.31f, 0.31f, 0.31f, 0.80f));
        Set(colors, ImGuiCol.HeaderActive, new Vector4(0.41f, 0.41f, 0.41f, 1.00f));
        Set(colors, ImGuiCol.Separator, new Vector4(0.31f, 0.31f, 0.31f, 0.50f));
        Set(colors, ImGuiCol.SeparatorHovered, new Vector4(0.10f, 0.40f, 0.75f, 0.78f));
        Set(colors, ImGuiCol.SeparatorActive, new Vector4(0.10f, 0.40f, 0.75f, 1.00f));
        Set(colors, ImGuiCol.ResizeGrip, new Vector4(0.78f, 0.78f, 0.78f, 0.20f));
        Set(colors, ImGuiCol.ResizeGripHovered, new Vector4(0.31f, 0.31f, 0.31f, 0.67f));
        Set(colors, ImGuiCol.ResizeGripActive, new Vector4(0.41f, 0.41f, 0.41f, 1.00f));
        Set(colors, ImGuiCol.Tab, new Vector4(0.21f, 0.21f, 0.21f, 0.54f));
        Set(colors, ImGuiCol.TabHovered, new Vector4(0.31f, 0.31f, 0.31f, 0.80f));
        Set(colors, ImGuiCol.DockingPreview, new Vector4(0.06f, 0.06f, 0.06f, 1.00f));
        Set(colors, ImGuiCol.DockingEmptyBg, new Vector4(0.20f, 0.20f, 0.20f, 1.00f));
        Set(colors, ImGuiCol.PlotLines, new Vector4(0.61f, 0.61f, 0.61f, 1.00f));
        Set(colors, ImGuiCol.PlotLinesHovered, new Vector4(1.00f, 0.43f, 0.35f, 1.00f));
        Set(colors, ImGuiCol.PlotHistogram, new Vector4(0.50f, 0.50f, 0.50f, 1.00f));
        Set(colors, ImGuiCol.PlotHistogramHovered, new Vector4(0.60f, 0.60f, 0.60f, 1.00f));
        Set(colors, ImGuiCol.TableHeaderBg, new Vector4(0.19f, 0.19f, 0.20f, 1.00f));
        Set(colors, ImGuiCol.TableBorderStrong, new Vector4(0.31f, 0.31f, 0.35f, 1.00f));
        Set(colors, ImGuiCol.TableBorderLight, new Vector4(0.23f, 0.23f, 0.25f, 1.00f));
        Set(colors, ImGuiCol.TableRowBg, new Vector4(0.00f, 0.00f, 0.00f, 0.00f));
        Set(colors, ImGuiCol.TableRowBgAlt, new Vector4(1.00f, 1.00f, 1.00f, 0.06f));
        Set(colors, ImGuiCol.TextSelectedBg, new Vector4(0.26f, 0.59f, 0.98f, 0.35f));
        Set(colors, ImGuiCol.DragDropTarget, new Vector4(1.00f, 1.00f, 0.00f, 0.90f));
        Set(colors, ImGuiCol.NavWindowingHighlight, new Vector4(1.00f, 1.00f, 1.00f, 0.70f));
        Set(colors, ImGuiCol.NavWindowingDimBg, new Vector4(0.80f, 0.80f, 0.80f, 0.20f));
        Set(colors, ImGuiCol.ModalWindowDimBg, new Vector4(0.80f, 0.80f, 0.80f, 0.35f));

        style.FramePadding = new Vector2(8.0f, 4.0f);
        style.ItemSpacing = new Vector2(8.0f, 4.0f);
        style.IndentSpacing = 20.0f;
        style.ScrollbarSize = 16.0f;
    }
}
