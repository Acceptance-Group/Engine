namespace Engine.RHI.Vulkan;

public interface IVulkanRhiDevice
{
    void InitializeSurface(object vkSurface, uint width, uint height);
    void Resize(uint width, uint height);
    void SetVSync(bool enabled);
    VulkanDeviceContext GetContext();
    void SetPreRenderCallback(Action<VulkanFrameInfo> callback);
    void SetRenderCallback(Action<VulkanFrameInfo> callback);
    void EnqueueAfterFrame(Action action);
    void EnqueueAfterFrame(Action action, uint framesFromNow);
    void RenderFrame();
    bool RayTracingAvailable { get; }
}

public readonly record struct VulkanDeviceContext(
    Silk.NET.Vulkan.Vk Vk,
    Silk.NET.Vulkan.Instance Instance,
    Silk.NET.Vulkan.PhysicalDevice PhysicalDevice,
    Silk.NET.Vulkan.Device Device,
    Silk.NET.Vulkan.Queue GraphicsQueue,
    uint GraphicsQueueFamilyIndex,
    Silk.NET.Vulkan.RenderPass RenderPass,
    Silk.NET.Vulkan.Format SwapchainFormat,
    Silk.NET.Vulkan.Extent2D SwapchainExtent);

public readonly record struct VulkanFrameInfo(
    Silk.NET.Vulkan.CommandBuffer CommandBuffer,
    Silk.NET.Vulkan.Extent2D SwapchainExtent,
    uint FrameIndex);
