using System;

namespace Engine.RHI;

public interface IRhiResource : IDisposable
{
}

public interface IRhiBuffer : IRhiResource
{
    ulong SizeInBytes { get; }
}

public interface IRhiTexture : IRhiResource
{
    uint Width { get; }
    uint Height { get; }
}

public interface IRhiShader : IRhiResource
{
    ShaderStage Stage { get; }
    ShaderBinaryFormat Format { get; }
}

public interface IRhiPipeline : IRhiResource
{
}

public interface IRhiCommandList : IDisposable
{
    void Begin();
    void End();
}
