using System;
using System.Linq;
using Vortice.Dxc;

namespace Engine.RHI;

public sealed class DxcShaderCompiler : IShaderCompiler
{
    public DxcShaderCompiler(string? dxcPath = null)
    {
    }

    public ShaderCompileResult Compile(in ShaderCompileRequest request)
    {
        string profile;
        try
        {
            profile = request.Source.Stage switch
            {
                ShaderStage.Vertex => "vs_6_0",
                ShaderStage.Pixel => "ps_6_0",
                ShaderStage.Compute => "cs_6_0",
                _ => throw new ArgumentOutOfRangeException()
            };
        }
        catch (Exception ex)
        {
            return new ShaderCompileResult(Array.Empty<byte>(), ex.ToString());
        }

        try
        {
            Dxc.LoadDxil();

            using IDxcUtils utils = Dxc.CreateDxcUtils();
            using IDxcIncludeHandler include = utils.CreateDefaultIncludeHandler();
            using IDxcCompiler3 compiler = Dxc.CreateDxcCompiler<IDxcCompiler3>();

            string[] args = BuildArgs(request, profile);

            using IDxcResult result = compiler.Compile(request.Source.Source, args, include);
            var status = result.GetStatus();
            string errors = result.GetErrors();

            if (status.Failure)
                return new ShaderCompileResult(Array.Empty<byte>(), errors);

            byte[] bin = result.GetObjectBytecodeArray();
            return new ShaderCompileResult(bin, string.IsNullOrWhiteSpace(errors) ? null : errors);
        }
        catch (Exception ex)
        {
            return new ShaderCompileResult(Array.Empty<byte>(), ex.ToString());
        }
    }

    private static string[] BuildArgs(in ShaderCompileRequest request, string profile)
    {
        string entry = request.Source.EntryPoint;

        var list = new System.Collections.Generic.List<string>
        {
            "-HV", "2021",
            Dxc.DXC_ARG_PACK_MATRIX_ROW_MAJOR,
            "-Wno-ignored-attributes",
            "-T", profile,
            "-E", entry,
        };

        if (request.TargetFormat == ShaderBinaryFormat.SpirV)
        {
            list.Add("-spirv");
            list.Add("-fspv-target-env=vulkan1.2");
            list.Add("-fvk-use-dx-layout");
            list.Add("-fspv-reflect");
        }

        return list.ToArray();
    }
}
