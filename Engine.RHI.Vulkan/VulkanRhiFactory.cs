using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;

using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Engine.RHI.Vulkan;

public sealed class VulkanRhiFactory : IRhiFactory
{
    public IRhiDevice CreateDevice(RhiBackend backend)
    {
        return backend switch
        {
            RhiBackend.Vulkan => new VulkanDevice(),
            RhiBackend.D3D12 => new D3D12Device(),
            _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, null)
        };
    }

    public IRhiDevice CreateVulkanDevice(object vkSurface, uint width, uint height, bool enableValidationLayers)
    {
        if (vkSurface == null)
            throw new ArgumentNullException(nameof(vkSurface));

        string[] requiredExtensions = VkSurfaceInterop.GetRequiredExtensions(vkSurface);

        var device = new VulkanDevice(requiredExtensions, enableValidationLayers);
        device.InitializeSurface(vkSurface, width, height);
        return device;
    }
}

internal static class VkSurfaceInterop
{
    private static Type GetVkSurfaceInterfaceType(object vkSurface)
    {
        Type t = vkSurface.GetType();

        Type? iface = t.GetInterface("Silk.NET.Windowing.IVkSurface");
        iface ??= t.GetInterface("Silk.NET.Vulkan.IVkSurface");
        iface ??= t.GetInterfaces().FirstOrDefault(i => i.Name == "IVkSurface");

        if (iface == null)
        {
            string interfaces = string.Join(", ", t.GetInterfaces().Select(i => i.FullName));
            throw new InvalidOperationException($"Unsupported VkSurface type '{t.FullName}'. Implemented interfaces: {interfaces}");
        }

        return iface;
    }

    public static unsafe string[] GetRequiredExtensions(object vkSurface)
    {
        Type iface = GetVkSurfaceInterfaceType(vkSurface);
        MethodInfo? method = iface.GetMethod("GetRequiredExtensions", BindingFlags.Public | BindingFlags.Instance);
        if (method == null)
            throw new InvalidOperationException($"IVkSurface.GetRequiredExtensions not found on interface '{iface.FullName}'.");

        object?[] args = new object?[] { 0u };
        object? ret = method.Invoke(vkSurface, args);
        uint extCount = args[0] is uint u ? u : Convert.ToUInt32(args[0]);

        nint ptr;
        if (ret == null)
        {
            ptr = 0;
        }
        else if (ret is IntPtr ip)
        {
            ptr = ip;
        }
        else if (ret is Pointer)
        {
            ptr = (nint)Pointer.Unbox(ret);
        }
        else
        {
            ptr = (nint)Convert.ToInt64(ret);
        }

        if (ptr == 0 || extCount == 0)
            return Array.Empty<string>();

        return SilkMarshal.PtrToStringArray(ptr, (int)extCount);
    }

    public static unsafe SurfaceKHR CreateSurface(object vkSurface, Instance instance)
    {
        Type iface = GetVkSurfaceInterfaceType(vkSurface);

        MethodInfo? createDef = iface
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == "Create" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);

        if (createDef == null)
            throw new InvalidOperationException($"IVkSurface.Create<T> not found on interface '{iface.FullName}'.");

        MethodInfo create = createDef.MakeGenericMethod(typeof(AllocationCallbacks));
        object? created = create.Invoke(vkSurface, new object?[] { instance.ToHandle(), null });

        if (created is SurfaceKHR surfaceKhr)
            return surfaceKhr;

        if (created == null)
            return default;

        if (created is IntPtr ip)
        {
            SurfaceKHR s = default;
            s.Handle = (ulong)ip;
            return s;
        }

        if (created is Pointer)
        {
            SurfaceKHR s = default;
            s.Handle = (ulong)(nint)Pointer.Unbox(created);
            return s;
        }

        if (created is ulong ul)
        {
            SurfaceKHR s = default;
            s.Handle = ul;
            return s;
        }

        if (TryGetNonDispatchableHandle(created, out ulong handle))
        {
            SurfaceKHR s = default;
            s.Handle = handle;
            return s;
        }

        MethodInfo? toSurface = created.GetType().GetMethod("ToSurface", BindingFlags.Public | BindingFlags.Instance);
        if (toSurface != null)
        {
            object? s = toSurface.Invoke(created, null);
            if (s is SurfaceKHR sk)
                return sk;
        }

        throw new InvalidOperationException($"Unsupported return type from IVkSurface.Create<T>: '{created.GetType().FullName}'.");
    }

    private static bool TryGetNonDispatchableHandle(object created, out ulong handle)
    {
        Type t = created.GetType();

        if (!string.Equals(t.FullName, "Silk.NET.Core.Native.VkNonDispatchableHandle", StringComparison.Ordinal))
        {
            handle = 0;
            return false;
        }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;

        PropertyInfo? p = t.GetProperty("Handle", flags);
        if (p != null)
        {
            object? v = p.GetValue(created);
            if (v is ulong ul)
            {
                handle = ul;
                return true;
            }
        }

        FieldInfo? f = t.GetField("Handle", flags);
        if (f != null)
        {
            object? v = f.GetValue(created);
            if (v is ulong ul)
            {
                handle = ul;
                return true;
            }
        }

        handle = 0;
        return false;
    }
}

internal sealed class VulkanDevice : IRhiDevice, IVulkanRhiDevice
{
    public RhiApi Api => RhiApi.Vulkan;

    private const int MaxFramesInFlight = 2;

    private readonly Vk _vk;
    private Instance _instance;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _graphicsQueue;
    private uint _graphicsQueueFamilyIndex;

    private readonly bool _enableValidationLayers;
    private readonly string[] _instanceExtensions;
    public bool RayTracingAvailable { get; private set; } = false;
    private ExtDebugUtils? _debugUtils;
    private DebugUtilsMessengerEXT _debugMessenger;

    private KhrSurface? _khrSurface;
    private SurfaceKHR _surface;

    private Queue _presentQueue;
    private uint _presentQueueFamilyIndex;

    private KhrSwapchain? _khrSwapchain;
    private SwapchainKHR _swapchain;
    private Image[] _swapchainImages = Array.Empty<Image>();
    private ImageView[] _swapchainImageViews = Array.Empty<ImageView>();
    private Framebuffer[] _framebuffers = Array.Empty<Framebuffer>();
    private Format _swapchainFormat;
    private Extent2D _swapchainExtent;

    private RenderPass _renderPass;
    private CommandPool _commandPool;
    private CommandBuffer[] _commandBuffers = Array.Empty<CommandBuffer>();

    private readonly Semaphore[] _imageAvailable = new Semaphore[MaxFramesInFlight];
    private readonly Semaphore[] _renderFinished = new Semaphore[MaxFramesInFlight];
    private readonly Fence[] _inFlight = new Fence[MaxFramesInFlight];
    private Fence[] _imagesInFlight = Array.Empty<Fence>();
    private uint _currentFrame;

    private readonly object _afterFrameLock = new();
    private readonly List<Action>[] _afterFrame = new List<Action>[MaxFramesInFlight];

    private Action<VulkanFrameInfo>? _preRenderCallback;
    private Action<VulkanFrameInfo>? _renderCallback;

    private uint _pendingWidth;
    private uint _pendingHeight;
    private bool _swapchainDirty;

    private bool _vSyncEnabled = false;

    public VulkanDevice()
    {
        _vk = Vk.GetApi();
        _enableValidationLayers = false;
        _instanceExtensions = Array.Empty<string>();
        InitAfterFrameQueues();
        CreateInstance(_instanceExtensions);
        SetupDebugMessenger();
        LoadSurfaceExtension();
    }

    public VulkanDevice(string[] instanceExtensions, bool enableValidationLayers)
    {
        _vk = Vk.GetApi();
        _enableValidationLayers = enableValidationLayers;
        _instanceExtensions = instanceExtensions ?? Array.Empty<string>();
        InitAfterFrameQueues();
        CreateInstance(_instanceExtensions);
        SetupDebugMessenger();
        LoadSurfaceExtension();
    }

    private void InitAfterFrameQueues()
    {
        for (int i = 0; i < _afterFrame.Length; i++)
            _afterFrame[i] = new List<Action>();
    }

    public void InitializeSurface(object vkSurface, uint width, uint height)
    {
        CreateSurface(vkSurface);
        PickPhysicalDevice();
        CreateDeviceAndQueues();
        LoadSwapchainExtension();
        CreateSwapchain(width, height);
        CreateImageViews();
        CreateRenderPass();
        CreateFramebuffers();
        CreateCommandPoolAndBuffers();
        CreateSyncObjects();

        _pendingWidth = width;
        _pendingHeight = height;
        _swapchainDirty = false;
    }

    public void Resize(uint width, uint height)
    {
        if (width == 0 || height == 0)
            return;

        if (width == _pendingWidth && height == _pendingHeight)
            return;

        _pendingWidth = width;
        _pendingHeight = height;
        _swapchainDirty = true;
    }

    public void SetVSync(bool enabled)
    {
        if (_vSyncEnabled == enabled)
            return;

        _vSyncEnabled = enabled;
        _swapchainDirty = true;
    }

    public VulkanDeviceContext GetContext()
    {
        return new VulkanDeviceContext(
            _vk,
            _instance,
            _physicalDevice,
            _device,
            _graphicsQueue,
            _graphicsQueueFamilyIndex,
            _renderPass,
            _swapchainFormat,
            _swapchainExtent);
    }

    public void SetRenderCallback(Action<VulkanFrameInfo> callback)
    {
        _renderCallback = callback;
    }

    public void SetPreRenderCallback(Action<VulkanFrameInfo> callback)
    {
        _preRenderCallback = callback;
    }

    public void EnqueueAfterFrame(Action action)
    {
        EnqueueAfterFrame(action, 0);
    }

    public void EnqueueAfterFrame(Action action, uint framesFromNow)
    {
        if (action == null)
            throw new ArgumentNullException(nameof(action));

        uint index = (uint)((_currentFrame + framesFromNow) % MaxFramesInFlight);
        lock (_afterFrameLock)
        {
            _afterFrame[index].Add(action);
        }
    }

    public void RenderFrame()
    {
        if (_device.Handle == 0 || _swapchain.Handle == 0)
            return;

        unsafe
        {
            Fence frameFence = _inFlight[_currentFrame];
            _vk.WaitForFences(_device, 1, in frameFence, true, ulong.MaxValue);

            List<Action>? pending = null;
            lock (_afterFrameLock)
            {
                if (_afterFrame[_currentFrame].Count > 0)
                {
                    pending = new List<Action>(_afterFrame[_currentFrame]);
                    _afterFrame[_currentFrame].Clear();
                }
            }

            if (pending != null)
            {
                for (int i = 0; i < pending.Count; i++)
                    pending[i]();
            }

            if (_swapchainDirty)
            {
                RecreateSwapchain(_pendingWidth, _pendingHeight);
                _swapchainDirty = false;
                return;
            }

            _vk.ResetFences(_device, 1, in frameFence);

            uint imageIndex = 0;
            var acquire = _khrSwapchain!.AcquireNextImage(_device, _swapchain, ulong.MaxValue, _imageAvailable[_currentFrame], default, ref imageIndex);
            if (acquire == Result.ErrorOutOfDateKhr)
            {
                RecreateSwapchain(_pendingWidth, _pendingHeight);
                return;
            }

            if (acquire != Result.Success && acquire != Result.SuboptimalKhr)
                throw new InvalidOperationException($"vkAcquireNextImageKHR failed: {acquire}");

            bool suboptimal = acquire == Result.SuboptimalKhr;

            if ((uint)imageIndex < (uint)_imagesInFlight.Length && _imagesInFlight[imageIndex].Handle != 0)
            {
                Fence imageFence = _imagesInFlight[imageIndex];
                _vk.WaitForFences(_device, 1, in imageFence, true, ulong.MaxValue);
            }
            if ((uint)imageIndex < (uint)_imagesInFlight.Length)
            {
                _imagesInFlight[imageIndex] = frameFence;
            }

            CommandBuffer commandBuffer = _commandBuffers[imageIndex];
            _vk.ResetCommandBuffer(commandBuffer, 0);
            RecordCommandBuffer(commandBuffer, _framebuffers[imageIndex], _swapchainExtent);

            PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit;
            PipelineStageFlags* waitStages = stackalloc PipelineStageFlags[1];
            waitStages[0] = waitStage;

            Semaphore* waitSemaphores = stackalloc Semaphore[1];
            waitSemaphores[0] = _imageAvailable[_currentFrame];

            Semaphore* signalSemaphores = stackalloc Semaphore[1];
            signalSemaphores[0] = _renderFinished[_currentFrame];

            fixed (CommandBuffer* pCmd = &_commandBuffers[imageIndex])
            {
                SubmitInfo submitInfo = new()
                {
                    SType = StructureType.SubmitInfo,
                    WaitSemaphoreCount = 1,
                    PWaitSemaphores = waitSemaphores,
                    PWaitDstStageMask = waitStages,
                    CommandBufferCount = 1,
                    PCommandBuffers = pCmd,
                    SignalSemaphoreCount = 1,
                    PSignalSemaphores = signalSemaphores
                };

                Result r = _vk.QueueSubmit(_graphicsQueue, 1, &submitInfo, frameFence);
                if (r != Result.Success)
                    throw new InvalidOperationException($"vkQueueSubmit failed: {r}");
            }

            SwapchainKHR* swapchains = stackalloc SwapchainKHR[1];
            swapchains[0] = _swapchain;
            uint* imageIndices = stackalloc uint[1];
            imageIndices[0] = imageIndex;

            PresentInfoKHR presentInfo = new()
            {
                SType = StructureType.PresentInfoKhr,
                WaitSemaphoreCount = 1,
                PWaitSemaphores = signalSemaphores,
                SwapchainCount = 1,
                PSwapchains = swapchains,
                PImageIndices = imageIndices
            };

            var present = _khrSwapchain!.QueuePresent(_presentQueue, in presentInfo);
            if (present == Result.ErrorOutOfDateKhr)
            {
                RecreateSwapchain(_pendingWidth, _pendingHeight);
                return;
            }

            if (present != Result.Success && present != Result.SuboptimalKhr)
                throw new InvalidOperationException($"vkQueuePresentKHR failed: {present}");

            _ = suboptimal;

            _currentFrame = (uint)((_currentFrame + 1) % MaxFramesInFlight);
        }
    }

    private unsafe void RecreateSwapchain(uint width, uint height)
    {
        if (width == 0 || height == 0)
            return;

        fixed (Fence* fencesPtr = _inFlight)
        {
            Result waitAll = _vk.WaitForFences(_device, (uint)MaxFramesInFlight, fencesPtr, true, 1_000_000_000);
            if (waitAll == Result.Timeout)
            {
                _swapchainDirty = true;
                return;
            }
        }

        for (int i = 0; i < _framebuffers.Length; i++)
        {
            if (_framebuffers[i].Handle != 0)
                _vk.DestroyFramebuffer(_device, _framebuffers[i], null);
        }
        _framebuffers = Array.Empty<Framebuffer>();

        if (_renderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _renderPass, null);
            _renderPass = default;
        }

        for (int i = 0; i < _swapchainImageViews.Length; i++)
        {
            if (_swapchainImageViews[i].Handle != 0)
                _vk.DestroyImageView(_device, _swapchainImageViews[i], null);
        }
        _swapchainImageViews = Array.Empty<ImageView>();

        if (_commandPool.Handle != 0)
        {
            _vk.DestroyCommandPool(_device, _commandPool, null);
            _commandPool = default;
        }
        _commandBuffers = Array.Empty<CommandBuffer>();

        SwapchainKHR oldSwapchain = _swapchain;
        CreateSwapchain(width, height, oldSwapchain);

        if (oldSwapchain.Handle != 0)
            _khrSwapchain?.DestroySwapchain(_device, oldSwapchain, null);
        CreateImageViews();
        CreateRenderPass();
        CreateFramebuffers();
        CreateCommandPoolAndBuffers();

        _imagesInFlight = new Fence[_swapchainImages.Length];
    }

    public unsafe void Dispose()
    {
        if (_device.Handle != 0)
        {
            _vk.DeviceWaitIdle(_device);
        }

        if (_device.Handle != 0)
        {
            for (int i = 0; i < MaxFramesInFlight; i++)
            {
                if (_imageAvailable[i].Handle != 0)
                {
                    _vk.DestroySemaphore(_device, _imageAvailable[i], null);
                    _imageAvailable[i] = default;
                }

                if (_renderFinished[i].Handle != 0)
                {
                    _vk.DestroySemaphore(_device, _renderFinished[i], null);
                    _renderFinished[i] = default;
                }

                if (_inFlight[i].Handle != 0)
                {
                    _vk.DestroyFence(_device, _inFlight[i], null);
                    _inFlight[i] = default;
                }
            }

            _imagesInFlight = Array.Empty<Fence>();

            for (int i = 0; i < _framebuffers.Length; i++)
            {
                if (_framebuffers[i].Handle != 0)
                    _vk.DestroyFramebuffer(_device, _framebuffers[i], null);
            }
            _framebuffers = Array.Empty<Framebuffer>();

            if (_renderPass.Handle != 0)
            {
                _vk.DestroyRenderPass(_device, _renderPass, null);
                _renderPass = default;
            }

            for (int i = 0; i < _swapchainImageViews.Length; i++)
            {
                if (_swapchainImageViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, _swapchainImageViews[i], null);
            }
            _swapchainImageViews = Array.Empty<ImageView>();

            if (_commandPool.Handle != 0)
            {
                _vk.DestroyCommandPool(_device, _commandPool, null);
                _commandPool = default;
            }

            if (_swapchain.Handle != 0)
            {
                _khrSwapchain?.DestroySwapchain(_device, _swapchain, null);
                _swapchain = default;
            }
        }

        if (_device.Handle != 0)
        {
            _vk.DestroyDevice(_device, null);
            _device = default;
        }

        if (_surface.Handle != 0)
        {
            _khrSurface?.DestroySurface(_instance, _surface, null);
            _surface = default;
        }

        if (_debugMessenger.Handle != 0 && _debugUtils != null)
        {
            _debugUtils.DestroyDebugUtilsMessenger(_instance, _debugMessenger, null);
            _debugMessenger = default;
        }

        if (_instance.Handle != 0)
        {
            _vk.DestroyInstance(_instance, null);
            _instance = default;
        }
    }

    private unsafe void CreateInstance(string[] requiredExtensions)
    {
        ApplicationInfo appInfo = new()
        {
            SType = StructureType.ApplicationInfo,
            ApiVersion = Vk.Version12,
            PApplicationName = (byte*)SilkMarshal.StringToPtr("Engine"),
            ApplicationVersion = new Version32(1, 0, 0),
            PEngineName = (byte*)SilkMarshal.StringToPtr("Engine"),
            EngineVersion = new Version32(1, 0, 0),
        };

        string[] enabledLayers = _enableValidationLayers ? GetEnabledValidationLayers() : Array.Empty<string>();
        IntPtr layersPtr = enabledLayers.Length > 0 ? SilkMarshal.StringArrayToPtr(enabledLayers) : IntPtr.Zero;

        var extensionList = new List<string>(requiredExtensions ?? Array.Empty<string>());
        if (_enableValidationLayers)
            extensionList.Add(ExtDebugUtils.ExtensionName);
        string[] enabledExtensions = extensionList.Distinct(StringComparer.Ordinal).ToArray();
        IntPtr extensionsPtr = enabledExtensions.Length > 0 ? SilkMarshal.StringArrayToPtr(enabledExtensions) : IntPtr.Zero;

        InstanceCreateInfo createInfo = new()
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledLayerCount = (uint)enabledLayers.Length,
            PpEnabledLayerNames = enabledLayers.Length > 0 ? (byte**)layersPtr : null,
            EnabledExtensionCount = (uint)enabledExtensions.Length,
            PpEnabledExtensionNames = enabledExtensions.Length > 0 ? (byte**)extensionsPtr : null
        };

        Instance instance;
        Result r = _vk.CreateInstance(&createInfo, null, &instance);

        SilkMarshal.Free((nint)appInfo.PApplicationName);
        SilkMarshal.Free((nint)appInfo.PEngineName);
        if (layersPtr != IntPtr.Zero)
            SilkMarshal.Free(layersPtr);
        if (extensionsPtr != IntPtr.Zero)
            SilkMarshal.Free(extensionsPtr);

        if (r != Result.Success)
            throw new InvalidOperationException($"vkCreateInstance failed: {r}");

        _instance = instance;
    }

    private unsafe void SetupDebugMessenger()
    {
        if (!_enableValidationLayers)
            return;

        if (!_vk.TryGetInstanceExtension<ExtDebugUtils>(_instance, out var debugUtils))
            return;

        _debugUtils = debugUtils;

        DebugUtilsMessengerCreateInfoEXT createInfo = new();
        createInfo.SType = StructureType.DebugUtilsMessengerCreateInfoExt;
        createInfo.MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.WarningBitExt | DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt;
        createInfo.MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt | DebugUtilsMessageTypeFlagsEXT.ValidationBitExt | DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt;
        createInfo.PfnUserCallback = (DebugUtilsMessengerCallbackFunctionEXT)DebugCallback;

        if (debugUtils.CreateDebugUtilsMessenger(_instance, in createInfo, null, out _debugMessenger) != Result.Success)
            _debugMessenger = default;
    }

    private static unsafe uint DebugCallback(DebugUtilsMessageSeverityFlagsEXT messageSeverity, DebugUtilsMessageTypeFlagsEXT messageTypes, DebugUtilsMessengerCallbackDataEXT* pCallbackData, void* pUserData)
    {
        try
        {
            string msg = SilkMarshal.PtrToString((nint)pCallbackData->PMessage) ?? string.Empty;
            Console.Error.WriteLine($"[Vulkan][{messageSeverity}][{messageTypes}] {msg}");
        }
        catch { }

        return Vk.False;
    }

    private void LoadSurfaceExtension()
    {
        if (!_vk.TryGetInstanceExtension<KhrSurface>(_instance, out _khrSurface))
            throw new NotSupportedException("VK_KHR_surface extension not available.");
    }

    private unsafe void CreateSurface(object vkSurface)
    {
        _surface = VkSurfaceInterop.CreateSurface(vkSurface, _instance);
    }

    private unsafe string[] GetEnabledValidationLayers()
    {
        const string validationLayer = "VK_LAYER_KHRONOS_validation";

        uint layerCount = 0;
        _vk.EnumerateInstanceLayerProperties(&layerCount, null);
        if (layerCount == 0)
            return Array.Empty<string>();

        LayerProperties* layers = stackalloc LayerProperties[(int)layerCount];
        _vk.EnumerateInstanceLayerProperties(&layerCount, layers);

        for (int i = 0; i < layerCount; i++)
        {
            string name = SilkMarshal.PtrToString((nint)layers[i].LayerName) ?? string.Empty;
            if (string.Equals(name, validationLayer, StringComparison.Ordinal))
                return new[] { validationLayer };
        }

        return Array.Empty<string>();
    }

    private unsafe void PickPhysicalDevice()
    {
        uint deviceCount = 0;
        _vk.EnumeratePhysicalDevices(_instance, &deviceCount, null);
        if (deviceCount == 0)
            throw new InvalidOperationException("No Vulkan physical devices found.");

        PhysicalDevice* devices = stackalloc PhysicalDevice[(int)deviceCount];
        _vk.EnumeratePhysicalDevices(_instance, &deviceCount, devices);

        for (int i = 0; i < deviceCount; i++)
        {
            var pd = devices[i];
            if (TryFindQueueFamilies(pd, out uint graphicsQfi, out uint presentQfi))
            {
                _physicalDevice = pd;
                _graphicsQueueFamilyIndex = graphicsQfi;
                _presentQueueFamilyIndex = presentQfi;
                return;
            }
        }

        throw new InvalidOperationException("No Vulkan physical device with required queue families found.");
    }

    private unsafe bool TryFindQueueFamilies(PhysicalDevice pd, out uint graphicsQueueFamily, out uint presentQueueFamily)
    {
        uint qCount = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(pd, &qCount, null);
        if (qCount == 0)
        {
            graphicsQueueFamily = 0;
            presentQueueFamily = 0;
            return false;
        }

        QueueFamilyProperties* props = stackalloc QueueFamilyProperties[(int)qCount];
        _vk.GetPhysicalDeviceQueueFamilyProperties(pd, &qCount, props);

        bool foundGraphics = false;
        bool foundPresent = false;
        graphicsQueueFamily = 0;
        presentQueueFamily = 0;

        for (uint i = 0; i < qCount; i++)
        {
            if (!foundGraphics && (props[i].QueueFlags & QueueFlags.GraphicsBit) != 0)
            {
                graphicsQueueFamily = i;
                foundGraphics = true;
            }

            if (!foundPresent)
            {
                _khrSurface!.GetPhysicalDeviceSurfaceSupport(pd, i, _surface, out var presentSupport);
                if (presentSupport)
                {
                    presentQueueFamily = i;
                    foundPresent = true;
                }
            }

            if (foundGraphics && foundPresent)
                return true;
        }

        return false;
    }

    private unsafe void CreateDeviceAndQueues()
    {
        uint[] uniqueQueueFamilies = new[] { _graphicsQueueFamilyIndex, _presentQueueFamilyIndex }.Distinct().ToArray();
        float priority = 1.0f;

        using var mem = GlobalMemory.Allocate(uniqueQueueFamilies.Length * sizeof(DeviceQueueCreateInfo));
        var queueCreateInfos = (DeviceQueueCreateInfo*)Unsafe.AsPointer(ref mem.GetPinnableReference());
        for (int i = 0; i < uniqueQueueFamilies.Length; i++)
        {
            queueCreateInfos[i] = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = uniqueQueueFamilies[i],
                QueueCount = 1,
                PQueuePriorities = &priority
            };
        }

        static bool HasDeviceExtension(Vk vk, PhysicalDevice pd, string extName)
        {
            uint count = 0;
            vk.EnumerateDeviceExtensionProperties(pd, (byte*)null, &count, null);
            if (count == 0)
                return false;

            ExtensionProperties* props = stackalloc ExtensionProperties[(int)count];
            vk.EnumerateDeviceExtensionProperties(pd, (byte*)null, &count, props);

            for (uint i = 0; i < count; i++)
            {
                string? name = SilkMarshal.PtrToString((nint)props[i].ExtensionName);
                if (string.Equals(name, extName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        bool hasBufferDeviceAddress = HasDeviceExtension(_vk, _physicalDevice, "VK_KHR_buffer_device_address");
        bool hasDeferredHostOps = HasDeviceExtension(_vk, _physicalDevice, "VK_KHR_deferred_host_operations");
        bool hasAccelerationStructure = HasDeviceExtension(_vk, _physicalDevice, "VK_KHR_acceleration_structure");
        bool hasRayTracingPipeline = HasDeviceExtension(_vk, _physicalDevice, "VK_KHR_ray_tracing_pipeline");
        bool hasDescriptorIndexing = HasDeviceExtension(_vk, _physicalDevice, "VK_EXT_descriptor_indexing");

        bool rayTracingCandidate =
            hasBufferDeviceAddress &&
            hasDeferredHostOps &&
            hasAccelerationStructure &&
            hasRayTracingPipeline &&
            hasDescriptorIndexing;

        // Always include swapchain. Add RT extensions only when fully supported.
        var extList = new List<string>(16)
        {
            KhrSwapchain.ExtensionName
        };

        if (rayTracingCandidate)
        {
            extList.Add("VK_KHR_buffer_device_address");
            extList.Add("VK_KHR_deferred_host_operations");
            extList.Add("VK_KHR_acceleration_structure");
            extList.Add("VK_KHR_ray_tracing_pipeline");
            extList.Add("VK_EXT_descriptor_indexing");
        }

        string[] deviceExtensions = extList.ToArray();
        IntPtr deviceExtPtr = SilkMarshal.StringArrayToPtr(deviceExtensions);

        // Query and enable features (features2 + pNext chain)
        PhysicalDeviceFeatures2 features2 = new()
        {
            SType = StructureType.PhysicalDeviceFeatures2
        };

        PhysicalDeviceBufferDeviceAddressFeatures bdaFeatures = new()
        {
            SType = StructureType.PhysicalDeviceBufferDeviceAddressFeatures
        };

        PhysicalDeviceDescriptorIndexingFeatures descIndexFeatures = new()
        {
            SType = StructureType.PhysicalDeviceDescriptorIndexingFeatures
        };

        PhysicalDeviceAccelerationStructureFeaturesKHR accelFeatures = new()
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr
        };

        PhysicalDeviceRayTracingPipelineFeaturesKHR rtPipelineFeatures = new()
        {
            SType = StructureType.PhysicalDeviceRayTracingPipelineFeaturesKhr
        };

        // Build query chain
        features2.PNext = &bdaFeatures;
        bdaFeatures.PNext = &descIndexFeatures;
        descIndexFeatures.PNext = &accelFeatures;
        accelFeatures.PNext = &rtPipelineFeatures;
        rtPipelineFeatures.PNext = null;

        _vk.GetPhysicalDeviceFeatures2(_physicalDevice, &features2);

        // Enable what we can. If RT isn't fully available, keep everything off.
        if (rayTracingCandidate)
        {
            bdaFeatures.BufferDeviceAddress = new Bool32(bdaFeatures.BufferDeviceAddress.Value != 0);

            // Descriptor indexing is required for bindless-friendly RT resources.
            descIndexFeatures.DescriptorBindingPartiallyBound = new Bool32(descIndexFeatures.DescriptorBindingPartiallyBound.Value != 0);
            descIndexFeatures.RuntimeDescriptorArray = new Bool32(descIndexFeatures.RuntimeDescriptorArray.Value != 0);
            descIndexFeatures.DescriptorBindingVariableDescriptorCount = new Bool32(descIndexFeatures.DescriptorBindingVariableDescriptorCount.Value != 0);

            accelFeatures.AccelerationStructure = new Bool32(accelFeatures.AccelerationStructure.Value != 0);
            rtPipelineFeatures.RayTracingPipeline = new Bool32(rtPipelineFeatures.RayTracingPipeline.Value != 0);

            // If some critical feature bit is missing, disable the chain (avoid vkCreateDevice failure)
            if (bdaFeatures.BufferDeviceAddress.Value == 0 ||
                accelFeatures.AccelerationStructure.Value == 0 ||
                rtPipelineFeatures.RayTracingPipeline.Value == 0)
            {
                rayTracingCandidate = false;
            }
        }

        void* enabledFeaturesPtr = null;
        void* enabledPNext = null;
        if (rayTracingCandidate)
        {
            // Use features2 path
            enabledPNext = &bdaFeatures;
        }
        else
        {
            // Fallback: old features pointer (everything default)
            PhysicalDeviceFeatures features = new();
            enabledFeaturesPtr = &features;
        }

        DeviceCreateInfo deviceCreateInfo = new()
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = (uint)uniqueQueueFamilies.Length,
            PQueueCreateInfos = queueCreateInfos,
            EnabledExtensionCount = (uint)deviceExtensions.Length,
            PpEnabledExtensionNames = (byte**)deviceExtPtr,
            EnabledLayerCount = 0,
            PpEnabledLayerNames = null,
            PEnabledFeatures = (PhysicalDeviceFeatures*)enabledFeaturesPtr,
            PNext = enabledPNext
        };

        Device device;
        Result r = _vk.CreateDevice(_physicalDevice, &deviceCreateInfo, null, &device);
        SilkMarshal.Free(deviceExtPtr);
        if (r != Result.Success)
            throw new InvalidOperationException($"vkCreateDevice failed: {r}");

        _device = device;
        RayTracingAvailable = rayTracingCandidate;
        _vk.GetDeviceQueue(_device, _graphicsQueueFamilyIndex, 0, out _graphicsQueue);
        _vk.GetDeviceQueue(_device, _presentQueueFamilyIndex, 0, out _presentQueue);
    }

    private void LoadSwapchainExtension()
    {
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _khrSwapchain))
            throw new NotSupportedException("VK_KHR_swapchain extension not available.");
    }

    private unsafe void CreateSwapchain(uint width, uint height, SwapchainKHR oldSwapchain = default)
    {
        SwapchainSupportDetails support = QuerySwapchainSupport(_physicalDevice);
        var surfaceFormat = ChooseSurfaceFormat(support.Formats);
        var presentMode = ChoosePresentMode(support.PresentModes, _vSyncEnabled);
        var extent = ChooseExtent(support.Capabilities, width, height);

        uint imageCount = support.Capabilities.MinImageCount + 1;
        if (support.Capabilities.MaxImageCount > 0 && imageCount > support.Capabilities.MaxImageCount)
            imageCount = support.Capabilities.MaxImageCount;

        SwapchainCreateInfoKHR createInfo = new()
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = surfaceFormat.Format,
            ImageColorSpace = surfaceFormat.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            PreTransform = support.Capabilities.CurrentTransform,
            CompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
            PresentMode = presentMode,
            Clipped = true,
            OldSwapchain = oldSwapchain
        };

        uint[] queueFamilyIndices = new[] { _graphicsQueueFamilyIndex, _presentQueueFamilyIndex };
        if (_graphicsQueueFamilyIndex != _presentQueueFamilyIndex)
        {
            fixed (uint* qfi = queueFamilyIndices)
            {
                createInfo.ImageSharingMode = SharingMode.Concurrent;
                createInfo.QueueFamilyIndexCount = 2;
                createInfo.PQueueFamilyIndices = qfi;

                if (_khrSwapchain!.CreateSwapchain(_device, in createInfo, null, out _swapchain) != Result.Success)
                    throw new InvalidOperationException("vkCreateSwapchainKHR failed.");
            }
        }
        else
        {
            createInfo.ImageSharingMode = SharingMode.Exclusive;
            createInfo.QueueFamilyIndexCount = 0;
            createInfo.PQueueFamilyIndices = null;
            if (_khrSwapchain!.CreateSwapchain(_device, in createInfo, null, out _swapchain) != Result.Success)
                throw new InvalidOperationException("vkCreateSwapchainKHR failed.");
        }

        _swapchainFormat = surfaceFormat.Format;
        _swapchainExtent = extent;

        uint actualCount = 0;
        _khrSwapchain.GetSwapchainImages(_device, _swapchain, ref actualCount, null);
        var images = new Image[actualCount];
        fixed (Image* imgPtr = images)
        {
            _khrSwapchain.GetSwapchainImages(_device, _swapchain, ref actualCount, imgPtr);
        }
        _swapchainImages = images;
    }

    private unsafe void CreateImageViews()
    {
        _swapchainImageViews = new ImageView[_swapchainImages.Length];
        for (int i = 0; i < _swapchainImages.Length; i++)
        {
            ImageViewCreateInfo createInfo = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _swapchainImages[i],
                ViewType = ImageViewType.Type2D,
                Format = _swapchainFormat,
                Components = new ComponentMapping(ComponentSwizzle.Identity, ComponentSwizzle.Identity, ComponentSwizzle.Identity, ComponentSwizzle.Identity),
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            if (_vk.CreateImageView(_device, &createInfo, null, out _swapchainImageViews[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateImageView failed.");
        }
    }

    private unsafe void CreateRenderPass()
    {
        AttachmentDescription colorAttachment = new()
        {
            Format = _swapchainFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.PresentSrcKhr
        };

        AttachmentReference colorAttachmentRef = new()
        {
            Attachment = 0,
            Layout = ImageLayout.ColorAttachmentOptimal
        };

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachmentRef
        };

        SubpassDependency dependency = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = 0,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit
        };

        RenderPassCreateInfo renderPassInfo = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &colorAttachment,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dependency
        };

        if (_vk.CreateRenderPass(_device, &renderPassInfo, null, out _renderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass failed.");
    }

    private unsafe void CreateFramebuffers()
    {
        _framebuffers = new Framebuffer[_swapchainImageViews.Length];
        for (int i = 0; i < _swapchainImageViews.Length; i++)
        {
            var view = _swapchainImageViews[i];
            FramebufferCreateInfo framebufferInfo = new()
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _renderPass,
                AttachmentCount = 1,
                PAttachments = &view,
                Width = _swapchainExtent.Width,
                Height = _swapchainExtent.Height,
                Layers = 1
            };

            if (_vk.CreateFramebuffer(_device, &framebufferInfo, null, out _framebuffers[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFramebuffer failed.");
        }
    }

    private unsafe void CreateCommandPoolAndBuffers()
    {
        CommandPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _graphicsQueueFamilyIndex
        };

        if (_vk.CreateCommandPool(_device, &poolInfo, null, out _commandPool) != Result.Success)
            throw new InvalidOperationException("vkCreateCommandPool failed.");

        _commandBuffers = new CommandBuffer[_swapchainImages.Length];
        fixed (CommandBuffer* cmdPtr = _commandBuffers)
        {
            CommandBufferAllocateInfo allocInfo = new()
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = _commandPool,
                Level = CommandBufferLevel.Primary,
                CommandBufferCount = (uint)_commandBuffers.Length
            };

            if (_vk.AllocateCommandBuffers(_device, &allocInfo, cmdPtr) != Result.Success)
                throw new InvalidOperationException("vkAllocateCommandBuffers failed.");
        }
    }

    private unsafe void RecordCommandBuffer(CommandBuffer commandBuffer, Framebuffer framebuffer, Extent2D extent)
    {
        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo
        };

        _vk.BeginCommandBuffer(commandBuffer, &beginInfo);

        _preRenderCallback?.Invoke(new VulkanFrameInfo(commandBuffer, extent, _currentFrame));

        ClearValue clear = new();
        clear.Color = new ClearColorValue(0.05f, 0.05f, 0.08f, 1.0f);

        RenderPassBeginInfo renderPassInfo = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = framebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), extent),
            ClearValueCount = 1,
            PClearValues = &clear
        };

        _vk.CmdBeginRenderPass(commandBuffer, &renderPassInfo, SubpassContents.Inline);

        _renderCallback?.Invoke(new VulkanFrameInfo(commandBuffer, extent, _currentFrame));

        _vk.CmdEndRenderPass(commandBuffer);

        _vk.EndCommandBuffer(commandBuffer);
    }

    private unsafe void CreateSyncObjects()
    {
        SemaphoreCreateInfo semInfo = new() { SType = StructureType.SemaphoreCreateInfo };
        FenceCreateInfo fenceInfo = new() { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };

        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            if (_vk.CreateSemaphore(_device, &semInfo, null, out _imageAvailable[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateSemaphore failed.");
            if (_vk.CreateSemaphore(_device, &semInfo, null, out _renderFinished[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateSemaphore failed.");
            if (_vk.CreateFence(_device, &fenceInfo, null, out _inFlight[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFence failed.");
        }

        _imagesInFlight = new Fence[_swapchainImages.Length];
        _currentFrame = 0;
    }

    private readonly struct SwapchainSupportDetails
    {
        public readonly SurfaceCapabilitiesKHR Capabilities;
        public readonly SurfaceFormatKHR[] Formats;
        public readonly PresentModeKHR[] PresentModes;

        public SwapchainSupportDetails(SurfaceCapabilitiesKHR capabilities, SurfaceFormatKHR[] formats, PresentModeKHR[] presentModes)
        {
            Capabilities = capabilities;
            Formats = formats;
            PresentModes = presentModes;
        }
    }

    private unsafe SwapchainSupportDetails QuerySwapchainSupport(PhysicalDevice device)
    {
        _khrSurface!.GetPhysicalDeviceSurfaceCapabilities(device, _surface, out var capabilities);

        uint formatCount = 0;
        _khrSurface.GetPhysicalDeviceSurfaceFormats(device, _surface, ref formatCount, null);
        var formats = new SurfaceFormatKHR[formatCount];
        fixed (SurfaceFormatKHR* formatsPtr = formats)
        {
            _khrSurface.GetPhysicalDeviceSurfaceFormats(device, _surface, ref formatCount, formatsPtr);
        }

        uint presentModeCount = 0;
        _khrSurface.GetPhysicalDeviceSurfacePresentModes(device, _surface, ref presentModeCount, null);
        var presentModes = new PresentModeKHR[presentModeCount];
        fixed (PresentModeKHR* presentPtr = presentModes)
        {
            _khrSurface.GetPhysicalDeviceSurfacePresentModes(device, _surface, ref presentModeCount, presentPtr);
        }

        return new SwapchainSupportDetails(capabilities, formats, presentModes);
    }

    private static SurfaceFormatKHR ChooseSurfaceFormat(SurfaceFormatKHR[] formats)
    {
        for (int i = 0; i < formats.Length; i++)
        {
            if (formats[i].Format == Format.B8G8R8A8Srgb && formats[i].ColorSpace == ColorSpaceKHR.PaceSrgbNonlinearKhr)
                return formats[i];
        }
        return formats[0];
    }

    private static PresentModeKHR ChoosePresentMode(PresentModeKHR[] presentModes, bool vSyncEnabled)
    {
        if (vSyncEnabled)
            return PresentModeKHR.FifoKhr;

        for (int i = 0; i < presentModes.Length; i++)
        {
            if (presentModes[i] == PresentModeKHR.MailboxKhr)
                return presentModes[i];
        }

        for (int i = 0; i < presentModes.Length; i++)
        {
            if (presentModes[i] == PresentModeKHR.ImmediateKhr)
                return presentModes[i];
        }

        return PresentModeKHR.FifoKhr;
    }

    private static Extent2D ChooseExtent(SurfaceCapabilitiesKHR capabilities, uint width, uint height)
    {
        if (capabilities.CurrentExtent.Width != uint.MaxValue)
            return capabilities.CurrentExtent;

        Extent2D actual = new(width, height);
        actual.Width = global::System.Math.Clamp(actual.Width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
        actual.Height = global::System.Math.Clamp(actual.Height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);
        return actual;
    }
}

internal sealed class D3D12Device : IRhiDevice
{
    public RhiApi Api => RhiApi.D3D12;

    public void Dispose()
    {
    }
}
