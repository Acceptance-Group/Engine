using System;

namespace Engine.RHI;

public readonly record struct HlslShaderSource(string Source, string EntryPoint, ShaderStage Stage);

public readonly record struct ShaderCompileRequest(
    HlslShaderSource Source,
    ShaderBinaryFormat TargetFormat,
    string? DebugName = null);

public readonly record struct ShaderCompileResult(
    byte[] Binary,
    string? Diagnostics = null);

public interface IShaderCompiler
{
    ShaderCompileResult Compile(in ShaderCompileRequest request);
}
