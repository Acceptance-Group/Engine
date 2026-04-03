namespace Engine.RHI;

public interface IRhiFactory
{
    IRhiDevice CreateDevice(RhiBackend backend);
}
