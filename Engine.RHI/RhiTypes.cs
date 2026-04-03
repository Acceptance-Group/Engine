namespace Engine.RHI;

public enum RhiApi
{
    Vulkan,
    D3D12
}

public enum ShaderStage
{
    Vertex,
    Pixel,
    Compute
}

public enum ShaderBinaryFormat
{
    SpirV,
    Dxil
}

public readonly record struct RhiVersion(int Major, int Minor);
