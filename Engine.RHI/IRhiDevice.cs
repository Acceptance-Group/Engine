using System;

namespace Engine.RHI;

public interface IRhiDevice : IDisposable
{
    RhiApi Api { get; }
}
