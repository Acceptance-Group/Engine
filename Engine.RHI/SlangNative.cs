using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Engine.RHI;

internal static class SlangNative
{
    private const string LibName = "slang";

    static SlangNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SlangNative).Assembly, Resolve);
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        string baseDir = AppContext.BaseDirectory;
        string rid = GetCurrentRid();

        string fileName = OperatingSystem.IsWindows() ? "slang.dll" : OperatingSystem.IsMacOS() ? "libslang.dylib" : "libslang.so";

        string candidate = System.IO.Path.Combine(baseDir, "runtimes", rid, "native", fileName);
        if (System.IO.File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
            return handle;

        if (NativeLibrary.TryLoad(fileName, assembly, searchPath, out handle))
            return handle;

        if (NativeLibrary.TryLoad(LibName, assembly, searchPath, out handle))
            return handle;

        return IntPtr.Zero;
    }

    private static string GetCurrentRid()
    {
        if (OperatingSystem.IsWindows())
        {
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                return "win-arm64";
            return "win-x64";
        }

        if (OperatingSystem.IsLinux())
        {
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                return "linux-arm64";
            return "linux-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                return "osx-arm64";
            return "osx-x64";
        }

        return "win-x64";
    }

    internal static bool TryPreloadRuntimeNativeLibrary(string fileName)
    {
        string baseDir = AppContext.BaseDirectory;
        string rid = GetCurrentRid();

        string candidate = System.IO.Path.Combine(baseDir, "runtimes", rid, "native", fileName);
        if (!System.IO.File.Exists(candidate))
            return false;

        return NativeLibrary.TryLoad(candidate, out _);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SlangGlobalSessionDesc
    {
        public uint structureSize;
        public uint apiVersion;
        public uint minLanguageVersion;
        [MarshalAs(UnmanagedType.I1)] public bool enableGLSL;
        public fixed uint reserved[16];
    }

    internal enum SlangCompileTarget : int
    {
        SpirV = 6
    }

    internal enum SlangDebugInfoLevel : uint
    {
        None = 0,
        Minimal = 1,
        Standard = 2,
        Maximal = 3,
    }

    internal enum SlangOptimizationLevel : int
    {
        None = 0,
    }

    internal enum SlangPassThrough : int
    {
        None = 0,
        Glslang = 3,
    }

    internal enum SlangContainerFormat : int
    {
        None = 0,
        SlangModule = 1,
    }

    internal enum SlangSourceLanguage : int
    {
        Unknown = 0,
        Slang = 1,
        Hlsl = 2,
    }

    [Flags]
    internal enum SlangCompileFlags : uint
    {
        None = 0,
        NoMangling = 1u << 3,
    }

    internal enum SlangMatrixLayoutMode : uint
    {
        Unknown = 0,
        RowMajor = 1,
        ColumnMajor = 2,
    }

    internal enum SlangStage : uint
    {
        None = 0,
        Vertex = 1,
        Fragment = 5,
        Compute = 6
    }

    [Flags]
    internal enum SlangTargetFlags : uint
    {
        None = 0,
        GenerateSpirvDirectly = 1u << 10,
    }

    [DllImport(LibName, EntryPoint = "slang_createGlobalSession2", CallingConvention = CallingConvention.StdCall)]
    internal static extern int slang_createGlobalSession2(in SlangGlobalSessionDesc desc, out IntPtr outGlobalSession);

    [DllImport(LibName, EntryPoint = "spFindProfile", CallingConvention = CallingConvention.StdCall)]
    internal static extern uint spFindProfile(IntPtr globalSession, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibName, EntryPoint = "spCreateCompileRequest", CallingConvention = CallingConvention.StdCall)]
    internal static extern IntPtr spCreateCompileRequest(IntPtr globalSession);

    [DllImport(LibName, EntryPoint = "spDestroyCompileRequest", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spDestroyCompileRequest(IntPtr request);

    [DllImport(LibName, EntryPoint = "spAddCodeGenTarget", CallingConvention = CallingConvention.StdCall)]
    internal static extern int spAddCodeGenTarget(IntPtr request, SlangCompileTarget target);

    [DllImport(LibName, EntryPoint = "spSetCompileFlags", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetCompileFlags(IntPtr request, SlangCompileFlags flags);

    [DllImport(LibName, EntryPoint = "spSetDebugInfoLevel", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetDebugInfoLevel(IntPtr request, SlangDebugInfoLevel level);

    [DllImport(LibName, EntryPoint = "spSetOptimizationLevel", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetOptimizationLevel(IntPtr request, SlangOptimizationLevel level);

    [DllImport(LibName, EntryPoint = "spSetOutputContainerFormat", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetOutputContainerFormat(IntPtr request, SlangContainerFormat format);

    [DllImport(LibName, EntryPoint = "spSetPassThrough", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetPassThrough(IntPtr request, SlangPassThrough passThrough);

    [DllImport(LibName, EntryPoint = "spSetTargetProfile", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetTargetProfile(IntPtr request, int targetIndex, uint profile);

    [DllImport(LibName, EntryPoint = "spSetTargetFlags", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetTargetFlags(IntPtr request, int targetIndex, SlangTargetFlags flags);

    [DllImport(LibName, EntryPoint = "spSetMatrixLayoutMode", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spSetMatrixLayoutMode(IntPtr request, SlangMatrixLayoutMode mode);

    [DllImport(LibName, EntryPoint = "spAddTranslationUnit", CallingConvention = CallingConvention.StdCall)]
    internal static extern int spAddTranslationUnit(
        IntPtr request,
        SlangSourceLanguage language,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibName, EntryPoint = "spAddTranslationUnitSourceString", CallingConvention = CallingConvention.StdCall)]
    internal static extern void spAddTranslationUnitSourceString(
        IntPtr request,
        int translationUnitIndex,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source);

    [DllImport(LibName, EntryPoint = "spAddEntryPoint", CallingConvention = CallingConvention.StdCall)]
    internal static extern int spAddEntryPoint(
        IntPtr request,
        int translationUnitIndex,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        SlangStage stage);

    [DllImport(LibName, EntryPoint = "spCompile", CallingConvention = CallingConvention.StdCall)]
    internal static extern int spCompile(IntPtr request);

    [DllImport(LibName, EntryPoint = "spGetDiagnosticOutput", CallingConvention = CallingConvention.StdCall)]
    internal static extern IntPtr spGetDiagnosticOutput(IntPtr request);

    [DllImport(LibName, EntryPoint = "spGetEntryPointCodeBlob", CallingConvention = CallingConvention.StdCall)]
    internal static extern int spGetEntryPointCodeBlob(
        IntPtr request,
        int entryPointIndex,
        int targetIndex,
        out IntPtr outBlob);

    internal static string PtrToStringUtf8(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
            return string.Empty;

        return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
    }

    internal static unsafe byte[] CopyBlobBytesAndRelease(IntPtr blob)
    {
        if (blob == IntPtr.Zero)
            return Array.Empty<byte>();

        try
        {
            IntPtr vtbl = Marshal.ReadIntPtr(blob);
            IntPtr fnGetBufferPointer = Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size);
            IntPtr fnGetBufferSize = Marshal.ReadIntPtr(vtbl, 4 * IntPtr.Size);

            if (fnGetBufferPointer == IntPtr.Zero || fnGetBufferSize == IntPtr.Zero)
                return Array.Empty<byte>();

            IntPtr dataPtr;
            nuint size;

            if (OperatingSystem.IsWindows())
            {
                var getPtr = Marshal.GetDelegateForFunctionPointer<BlobGetBufferPointer_StdCall>(fnGetBufferPointer);
                var getSize = Marshal.GetDelegateForFunctionPointer<BlobGetBufferSize_StdCall>(fnGetBufferSize);
                dataPtr = getPtr(blob);
                size = (nuint)getSize(blob);
            }
            else
            {
                var getPtr = Marshal.GetDelegateForFunctionPointer<BlobGetBufferPointer_Cdecl>(fnGetBufferPointer);
                var getSize = Marshal.GetDelegateForFunctionPointer<BlobGetBufferSize_Cdecl>(fnGetBufferSize);
                dataPtr = getPtr(blob);
                size = (nuint)getSize(blob);
            }

            if (dataPtr == IntPtr.Zero || size == 0)
                return Array.Empty<byte>();

            byte[] bytes = new byte[(int)size];
            Marshal.Copy(dataPtr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            ComRelease(blob);
        }
    }

    private static void ComRelease(IntPtr obj)
    {
        if (obj == IntPtr.Zero)
            return;

        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        IntPtr fnRelease = Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size);
        if (fnRelease == IntPtr.Zero)
            return;

        if (OperatingSystem.IsWindows())
        {
            var d = Marshal.GetDelegateForFunctionPointer<Release_StdCall>(fnRelease);
            _ = d(obj);
        }
        else
        {
            var d = Marshal.GetDelegateForFunctionPointer<Release_Cdecl>(fnRelease);
            _ = d(obj);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint Release_StdCall(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Release_Cdecl(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr BlobGetBufferPointer_StdCall(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr BlobGetBufferPointer_Cdecl(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nuint BlobGetBufferSize_StdCall(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint BlobGetBufferSize_Cdecl(IntPtr self);

}
