using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Engine.RHI;

public sealed class SlangShaderCompiler : IShaderCompiler
{
    private readonly string _slangcPath;

    public SlangShaderCompiler(string? slangcPath = null)
    {
        _slangcPath = string.IsNullOrWhiteSpace(slangcPath) ? FindSlangcExecutable() : slangcPath;
    }

    public ShaderCompileResult Compile(in ShaderCompileRequest request)
    {
        string stage = request.Source.Stage switch
        {
            ShaderStage.Vertex => "vertex",
            ShaderStage.Pixel => "fragment",
            ShaderStage.Compute => "compute",
            _ => "vertex"
        };

        string target = request.TargetFormat switch
        {
            ShaderBinaryFormat.SpirV => "spirv",
            ShaderBinaryFormat.Dxil => "dxil",
            _ => "spirv"
        };

        string ext = request.TargetFormat switch
        {
            ShaderBinaryFormat.SpirV => ".spv",
            ShaderBinaryFormat.Dxil => ".dxil",
            _ => ".bin"
        };

        string tempRoot = Path.Combine(Path.GetTempPath(), "Engine", "Shaders");
        Directory.CreateDirectory(tempRoot);

        string safeName = string.IsNullOrWhiteSpace(request.DebugName)
            ? "shader"
            : string.Concat(request.DebugName.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'));

        string inputPath = Path.Combine(tempRoot, $"{safeName}_{Guid.NewGuid():N}.slang");
        string outputPath = Path.Combine(tempRoot, $"{safeName}_{Guid.NewGuid():N}{ext}");

        try
        {
            File.WriteAllText(inputPath, request.Source.Source);
        }
        catch (Exception ex)
        {
            SafeDelete(inputPath);
            SafeDelete(outputPath);
            return new ShaderCompileResult(Array.Empty<byte>(), ex.ToString());
        }

        string args = BuildArgs(inputPath, outputPath, request.Source.EntryPoint, stage, target);

        var psi = new ProcessStartInfo
        {
            FileName = _slangcPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        try
        {
            using var p = Process.Start(psi);
            if (p == null)
                return new ShaderCompileResult(Array.Empty<byte>(), $"Failed to start slangc process: '{_slangcPath}' args: {args}");

            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();

            string diagnostics = string.Join(Environment.NewLine, new[] { stdout, stderr }.Where(s => !string.IsNullOrWhiteSpace(s)));

            if (p.ExitCode != 0)
                return new ShaderCompileResult(Array.Empty<byte>(), $"slangc '{_slangcPath}' failed (exit {p.ExitCode}).\nArgs: {args}\n{diagnostics}");

            if (!File.Exists(outputPath))
                return new ShaderCompileResult(Array.Empty<byte>(), string.IsNullOrWhiteSpace(diagnostics) ? "slangc produced no output file" : diagnostics);

            byte[] bin = File.ReadAllBytes(outputPath);
            return new ShaderCompileResult(bin, string.IsNullOrWhiteSpace(diagnostics) ? null : diagnostics);
        }
        catch (Exception ex)
        {
            return new ShaderCompileResult(Array.Empty<byte>(), ex.ToString());
        }
        finally
        {
            SafeDelete(inputPath);
            SafeDelete(outputPath);
        }
    }

    private static string BuildArgs(string inputPath, string outputPath, string entryPoint, string stage, string target)
    {
        return $"\"{inputPath}\" -entry {entryPoint} -stage {stage} -target {target} -o \"{outputPath}\"";
    }

    private static string FindSlangcExecutable()
    {
        string? env = Environment.GetEnvironmentVariable("SLANGC_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;

        {
            string baseDir = AppContext.BaseDirectory;
            string exeName = OperatingSystem.IsWindows() ? "slangc.exe" : "slangc";

            string direct = Path.Combine(baseDir, exeName);
            if (File.Exists(direct))
                return direct;

            string rid = GetCurrentRid();
            string runtimeCandidate = Path.Combine(baseDir, "runtimes", rid, "native", exeName);
            if (File.Exists(runtimeCandidate))
                return runtimeCandidate;
        }

        return "slangc";
    }

    private static string GetCurrentRid()
    {
        if (OperatingSystem.IsWindows())
            return Environment.Is64BitProcess ? "win-x64" : "win-x86";
        if (OperatingSystem.IsLinux())
            return Environment.Is64BitProcess ? "linux-x64" : "linux-x86";
        if (OperatingSystem.IsMacOS())
        {
            // Detect ARM64 vs x64 on macOS
            return System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == 
                   System.Runtime.InteropServices.Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        return "win-x64";
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }
}
