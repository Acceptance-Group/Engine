using System;
using System.Runtime.InteropServices;

namespace Engine.RHI;

public sealed class SlangInProcessShaderCompiler : IShaderCompiler
{
    private readonly IntPtr _globalSession;
    private readonly uint _spirvProfile;
    private readonly bool _useGlslang;

    public SlangInProcessShaderCompiler()
    {
        _ = typeof(SlangNative);

        _useGlslang = SlangNative.TryPreloadRuntimeNativeLibrary("slang-glslang.dll");

        var desc = new SlangNative.SlangGlobalSessionDesc
        {
            structureSize = (uint)Marshal.SizeOf<SlangNative.SlangGlobalSessionDesc>(),
            apiVersion = 0,
            minLanguageVersion = 2025,
            enableGLSL = _useGlslang,
        };

        int res = SlangNative.slang_createGlobalSession2(in desc, out _globalSession);
        if (res < 0 || _globalSession == IntPtr.Zero)
            throw new InvalidOperationException($"slang_createGlobalSession2 failed: {res}");

        if (_useGlslang)
        {
            _spirvProfile = SlangNative.spFindProfile(_globalSession, "spirv_1_0");
            if (_spirvProfile == 0)
                _spirvProfile = SlangNative.spFindProfile(_globalSession, "spirv_1_3");
        }
        else
        {
            _spirvProfile = SlangNative.spFindProfile(_globalSession, "spirv_1_3");
        }
    }

    public ShaderCompileResult Compile(in ShaderCompileRequest request)
    {
        if (request.TargetFormat != ShaderBinaryFormat.SpirV)
            return new ShaderCompileResult(Array.Empty<byte>(), "SlangInProcessShaderCompiler currently supports only SpirV output.");

        IntPtr compileRequest = IntPtr.Zero;

        try
        {
            compileRequest = SlangNative.spCreateCompileRequest(_globalSession);
            if (compileRequest == IntPtr.Zero)
                return new ShaderCompileResult(Array.Empty<byte>(), "spCreateCompileRequest returned null.");

            SlangNative.spSetOutputContainerFormat(compileRequest, SlangNative.SlangContainerFormat.None);
            SlangNative.spSetCompileFlags(compileRequest, SlangNative.SlangCompileFlags.NoMangling);
            SlangNative.spSetDebugInfoLevel(compileRequest, SlangNative.SlangDebugInfoLevel.None);

            SlangNative.spSetPassThrough(compileRequest, _useGlslang ? SlangNative.SlangPassThrough.Glslang : SlangNative.SlangPassThrough.None);
            SlangNative.spSetOptimizationLevel(compileRequest, SlangNative.SlangOptimizationLevel.None);

            SlangNative.spSetMatrixLayoutMode(compileRequest, SlangNative.SlangMatrixLayoutMode.RowMajor);

            int targetIndex = SlangNative.spAddCodeGenTarget(compileRequest, SlangNative.SlangCompileTarget.SpirV);
            if (targetIndex < 0)
                return new ShaderCompileResult(Array.Empty<byte>(), $"spAddCodeGenTarget failed: {targetIndex}\n{GetDiagnostics(compileRequest)}");

            if (_spirvProfile != 0)
                SlangNative.spSetTargetProfile(compileRequest, targetIndex, _spirvProfile);

            SlangNative.spSetTargetFlags(
                compileRequest,
                targetIndex,
                _useGlslang ? SlangNative.SlangTargetFlags.None : SlangNative.SlangTargetFlags.GenerateSpirvDirectly);

            int translationUnitIndex = SlangNative.spAddTranslationUnit(
                compileRequest,
                SlangNative.SlangSourceLanguage.Hlsl,
                request.DebugName ?? "shader");

            if (translationUnitIndex < 0)
                return new ShaderCompileResult(Array.Empty<byte>(), $"spAddTranslationUnit failed: {translationUnitIndex}\n{GetDiagnostics(compileRequest)}");

            string virtualPath = (request.DebugName ?? "shader") + ".hlsl";
            SlangNative.spAddTranslationUnitSourceString(
                compileRequest,
                translationUnitIndex,
                virtualPath,
                request.Source.Source);

            int entryPointIndex = SlangNative.spAddEntryPoint(
                compileRequest,
                translationUnitIndex,
                request.Source.EntryPoint,
                ToSlangStage(request.Source.Stage));

            if (entryPointIndex < 0)
                return new ShaderCompileResult(Array.Empty<byte>(), $"spAddEntryPoint failed: {entryPointIndex}\n{GetDiagnostics(compileRequest)}");

            int compileResult = SlangNative.spCompile(compileRequest);
            string diagnostics = GetDiagnostics(compileRequest);

            if (compileResult < 0)
                return new ShaderCompileResult(Array.Empty<byte>(), diagnostics);

            int codeRes = SlangNative.spGetEntryPointCodeBlob(
                compileRequest,
                entryPointIndex,
                targetIndex,
                out IntPtr codeBlob);

            if (codeRes < 0 || codeBlob == IntPtr.Zero)
                return new ShaderCompileResult(Array.Empty<byte>(), $"spGetEntryPointCodeBlob failed: {codeRes}\n{diagnostics}");

            byte[] bytes = SlangNative.CopyBlobBytesAndRelease(codeBlob);

            if (bytes.Length < 4)
                return new ShaderCompileResult(Array.Empty<byte>(), $"Slang produced an empty/invalid SPIR-V blob (len={bytes.Length}).\n{diagnostics}");

            uint magic = BitConverter.ToUInt32(bytes, 0);
            if (magic != 0x07230203)
            {
                int previewLen = System.Math.Min(64, bytes.Length);
                string asciiPreview = System.Text.Encoding.ASCII.GetString(bytes, 0, previewLen);
                return new ShaderCompileResult(
                    Array.Empty<byte>(),
                    $"Slang output is not raw SPIR-V (magic=0x{magic:X8}, len={bytes.Length}).\n" +
                    $"ASCII preview (first {previewLen} bytes):\n{asciiPreview}\n\n{diagnostics}");
            }

            uint versionWord = BitConverter.ToUInt32(bytes, 4);
            uint bound = BitConverter.ToUInt32(bytes, 12);
            uint vMajor = (versionWord >> 16) & 0xFF;
            uint vMinor = (versionWord >> 8) & 0xFF;

            bool hasVsMain = ContainsAscii(bytes, "VSMain");
            bool hasPsMain = ContainsAscii(bytes, "PSMain");

            string entryPoints = string.Empty;
            try
            {
                uint[] words = new uint[bytes.Length / 4];
                System.Buffer.BlockCopy(bytes, 0, words, 0, bytes.Length);
                entryPoints = string.Join(",", GetEntryPointNames(words));
            }
            catch
            {
                entryPoints = "<parse_failed>";
            }

            string extraDiag = $"[Slang] SPIR-V header: version={vMajor}.{vMinor} (0x{versionWord:X8}), bound={bound}, entryPoints=[{entryPoints}], has\"VSMain\"={hasVsMain}, has\"PSMain\"={hasPsMain}";

            diagnostics = string.IsNullOrWhiteSpace(diagnostics) ? extraDiag : (extraDiag + "\n" + diagnostics);

            return new ShaderCompileResult(bytes, string.IsNullOrWhiteSpace(diagnostics) ? null : diagnostics);
        }
        catch (Exception ex)
        {
            return new ShaderCompileResult(Array.Empty<byte>(), ex.ToString());
        }
        finally
        {
            if (compileRequest != IntPtr.Zero)
                SlangNative.spDestroyCompileRequest(compileRequest);
        }
    }

    private static string GetDiagnostics(IntPtr compileRequest)
    {
        IntPtr diagPtr = SlangNative.spGetDiagnosticOutput(compileRequest);
        return SlangNative.PtrToStringUtf8(diagPtr);
    }

    private static SlangNative.SlangStage ToSlangStage(ShaderStage stage)
    {
        return stage switch
        {
            ShaderStage.Vertex => SlangNative.SlangStage.Vertex,
            ShaderStage.Pixel => SlangNative.SlangStage.Fragment,
            ShaderStage.Compute => SlangNative.SlangStage.Compute,
            _ => SlangNative.SlangStage.None,
        };
    }

    private static bool ContainsAscii(byte[] bytes, string text)
    {
        if (bytes.Length == 0 || string.IsNullOrEmpty(text))
            return false;

        byte[] needle = System.Text.Encoding.ASCII.GetBytes(text);
        if (needle.Length == 0 || needle.Length > bytes.Length)
            return false;

        for (int i = 0; i <= bytes.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (bytes[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return true;
        }

        return false;
    }

    private static System.Collections.Generic.List<string> GetEntryPointNames(uint[] words)
    {
        var result = new System.Collections.Generic.List<string>();

        int i = 5;
        while (i < words.Length)
        {
            uint inst = words[i];
            int op = (int)(inst & 0xFFFF);
            int wc = (int)(inst >> 16);
            if (wc <= 0)
                break;

            if (op == 15 && wc >= 4)
            {
                int nameStartWord = i + 3;
                string name = ReadNullTerminatedString(words, nameStartWord, i + wc);
                if (!string.IsNullOrWhiteSpace(name))
                    result.Add(name);
            }

            i += wc;
        }

        return result;
    }

    private static string ReadNullTerminatedString(uint[] words, int startWord, int endWordExclusive)
    {
        var bytes = new System.Collections.Generic.List<byte>();
        for (int w = startWord; w < endWordExclusive; w++)
        {
            uint v = words[w];
            for (int b = 0; b < 4; b++)
            {
                byte c = (byte)(v & 0xFF);
                v >>= 8;
                if (c == 0)
                    return System.Text.Encoding.ASCII.GetString(bytes.ToArray());
                bytes.Add(c);
            }
        }

        return System.Text.Encoding.ASCII.GetString(bytes.ToArray());
    }
}
