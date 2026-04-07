using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.RHI.Vulkan;
using Engine.Graphics;
using Engine.Math;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Math = Engine.Math.Math;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Engine.Editor;

public unsafe sealed class VulkanViewportRenderTarget : IDisposable
{
    private const bool EnableSsgi = false;
    private const int FramesInFlight = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScenePushConstants
    {
        public Engine.Math.Matrix4 Model;
        public Engine.Math.Vector4 BaseColor;
        public Engine.Math.Vector4 Emission;
        public float Metallic;
        public float Specular;
        public float Roughness;
        public float _pad0;
        public Engine.Math.Vector2 UVScale;
        public Engine.Math.Vector2 UVOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GizmoPushConstants
    {
        public Engine.Math.Matrix4 Model;
        public Engine.Math.Vector4 Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneLightGpu
    {
        public Engine.Math.Vector4 PositionRange;
        public Engine.Math.Vector4 DirectionType;
        public Engine.Math.Vector4 ColorIntensity;
        public Engine.Math.Vector4 SpotParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneGlobals
    {
        public Engine.Math.Matrix4 ViewProjection;
        public Engine.Math.Matrix4 InvViewProjection;
        public Engine.Math.Matrix4 PrevViewProjection;
        public Engine.Math.Matrix4 LightViewProjection;
        public Engine.Math.Vector3 CameraPosition;
        public float CameraTanHalfFovY;
        public Engine.Math.Vector3 CameraForward;
        public float CameraAspect;
        public Engine.Math.Vector3 CameraRight;
        public float HistoryValid;
        public Engine.Math.Vector3 CameraUp;
        public float _pad1;
        public Engine.Math.Vector4 LightCount;
        public Engine.Math.Vector4 ShadowParams;
        public Engine.Math.Vector3 SkyZenithColor;
        public float SkyExposure;
        public Engine.Math.Vector3 SkyHorizonColor;
        public float _pad3;
        public Engine.Math.Vector3 SkyGroundColor;
        public float _pad4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public float Px;
        public float Py;
        public float Pz;
        public float Cr;
        public float Cg;
        public float Cb;
    }

    private readonly IVulkanRhiDevice _vkDevice;
    private readonly Vk _vk;
    private PhysicalDevice _physicalDevice;
    private Device _device;

    private Image _image;
    private DeviceMemory _memory;
    private ImageView _view;
    private Sampler _sampler;

    private Image _shadowImage;
    private DeviceMemory _shadowMemory;
    private ImageView _shadowView;
    private ImageLayout _shadowLayout = ImageLayout.Undefined;
    private Sampler _shadowSampler;
    private readonly uint _shadowResolution = 4096;
    private readonly Format _shadowFormat = Format.R32G32Sfloat;

    private VkBuffer _vsmPageTableBuffer;
    private DeviceMemory _vsmPageTableMemory;
    private readonly uint _vsmVirtualResolution = 16384;
    private readonly uint _vsmPageSize = 128;

    private RenderPass _shadowRenderPass;
    private Framebuffer _shadowFramebuffer;
    private PipelineLayout _shadowPipelineLayout;
    private Pipeline _shadowPipeline;
    private ShaderModule _shadowVsModule;
    private ShaderModule _shadowPsModule;
    private byte[]? _shadowVsSpirv;
    private byte[]? _shadowPsSpirv;
    private bool _shadowPipelineDirty;
    private bool _shadowPipelineFailed;

    private Image _msaaColorImage;
    private DeviceMemory _msaaColorMemory;
    private ImageView _msaaColorView;

    private Image _depthImage;
    private DeviceMemory _depthMemory;
    private ImageView _depthView;
    private readonly Format _depthFormat = Format.D32Sfloat;

    private Image[] _gbuffer0Images = Array.Empty<Image>();
    private DeviceMemory[] _gbuffer0Memories = Array.Empty<DeviceMemory>();
    private ImageView[] _gbuffer0Views = Array.Empty<ImageView>();
    private readonly Format _gbuffer0Format = Format.R8G8B8A8Unorm;

    private Image[] _gbuffer1Images = Array.Empty<Image>();
    private DeviceMemory[] _gbuffer1Memories = Array.Empty<DeviceMemory>();
    private ImageView[] _gbuffer1Views = Array.Empty<ImageView>();
    private readonly Format _gbuffer1Format = Format.R16G16B16A16Sfloat;

    private Image[] _gbufferDepthImages = Array.Empty<Image>();
    private DeviceMemory[] _gbufferDepthMemories = Array.Empty<DeviceMemory>();
    private ImageView[] _gbufferDepthViews = Array.Empty<ImageView>();

    private Image[] _giHistoryImages = Array.Empty<Image>();
    private DeviceMemory[] _giHistoryMemories = Array.Empty<DeviceMemory>();
    private ImageView[] _giHistoryViews = Array.Empty<ImageView>();
    private ImageLayout[] _giHistoryLayouts = Array.Empty<ImageLayout>();
    private readonly Format _giHistoryFormat = Format.R16G16B16A16Sfloat;

    private Image[] _depthHistoryImages = Array.Empty<Image>();
    private DeviceMemory[] _depthHistoryMemories = Array.Empty<DeviceMemory>();
    private ImageView[] _depthHistoryViews = Array.Empty<ImageView>();
    private ImageLayout[] _depthHistoryLayouts = Array.Empty<ImageLayout>();
    private readonly Format _depthHistoryFormat = Format.R32Sfloat;

    private readonly int[] _giHistoryPing = new int[FramesInFlight];
    private readonly Engine.Math.Matrix4[] _prevViewProjections = new Engine.Math.Matrix4[FramesInFlight];
    private readonly bool[] _hasPrevViewProjections = new bool[FramesInFlight];

    private Image _msaaDepthImage;
    private DeviceMemory _msaaDepthMemory;
    private ImageView _msaaDepthView;

    private SampleCountFlags _msaaSamples = SampleCountFlags.Count1Bit;
    private AntiAliasingMode _lastAaMode = AntiAliasingMode.None;

    private VkBuffer _stagingBuffer;
    private DeviceMemory _stagingMemory;
    private nuint _stagingSize;

    private RenderPass _renderPass;
    private Framebuffer _framebuffer;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;

    private RenderPass _gbufferRenderPass;
    private Framebuffer[] _gbufferFramebuffers = Array.Empty<Framebuffer>();
    private PipelineLayout _gbufferPipelineLayout;
    private Pipeline _gbufferPipeline;
    private ShaderModule _gbufferVsModule;
    private ShaderModule _gbufferPsModule;
    private byte[]? _gbufferVsSpirv;
    private byte[]? _gbufferPsSpirv;
    private bool _gbufferPipelineDirty;
    private bool _gbufferPipelineFailed;

    private DescriptorSetLayout _ssgiSetLayout;
    private DescriptorPool _ssgiDescriptorPool;
    private DescriptorSet[] _ssgiDescriptorSets = Array.Empty<DescriptorSet>();
    private PipelineLayout _ssgiPipelineLayout;
    private Pipeline _ssgiPipeline;
    private ShaderModule _ssgiVsModule;
    private ShaderModule _ssgiPsModule;
    private byte[]? _ssgiVsSpirv;
    private byte[]? _ssgiPsSpirv;
    private bool _ssgiPipelineDirty;
    private bool _ssgiPipelineFailed;

    private PipelineLayout _gizmoPipelineLayout;
    private Pipeline _gizmoPipeline;
    private ShaderModule _gizmoVsModule;
    private ShaderModule _gizmoPsModule;
    private byte[]? _gizmoVsSpirv;
    private byte[]? _gizmoPsSpirv;
    private bool _gizmoPipelineDirty;
    private bool _gizmoPipelineFailed;
    private DescriptorSetLayout _sceneSetLayout;
    private DescriptorPool _sceneDescriptorPool;
    private DescriptorSet[] _sceneDescriptorSets = Array.Empty<DescriptorSet>();
    private VkBuffer[] _sceneUniformBuffers = Array.Empty<VkBuffer>();
    private DeviceMemory[] _sceneUniformMemories = Array.Empty<DeviceMemory>();

    private VkBuffer[] _sceneLightBuffers = Array.Empty<VkBuffer>();
    private DeviceMemory[] _sceneLightMemories = Array.Empty<DeviceMemory>();
    private int _sceneLightCapacity;

    private PipelineLayout _skyPipelineLayout;
    private Pipeline _skyPipeline;
    private ShaderModule _skyVsModule;
    private ShaderModule _skyPsModule;
    private byte[]? _skyVsSpirv;
    private byte[]? _skyPsSpirv;
    private bool _skyPipelineDirty;
    private bool _skyPipelineFailed;

    private ShaderModule _vsModule;
    private ShaderModule _psModule;
    private byte[]? _vsSpirv;
    private byte[]? _psSpirv;
    private bool _pipelineDirty;
    private bool _pipelineFailed;

    private sealed class MeshGpu
    {
        public VkBuffer VertexBuffer;
        public DeviceMemory VertexMemory;
        public VkBuffer IndexBuffer;
        public DeviceMemory IndexMemory;
        public uint VertexCount;
        public uint IndexCount;
        public uint VertexStrideFloats;
        public bool HasIndexBuffer;
    }

    private const int SceneVertexStrideFloats = 12;

    private readonly Dictionary<Mesh, MeshGpu> _meshCache = new();

    private MeshGpu? _gizmoArrow;
    private MeshGpu? _gizmoRotationArc;
    private MeshGpu? _gizmoScaleHandle;
    private MeshGpu? _gizmoScaleLine;
    private MeshGpu? _gizmoCenterCube;

    private uint _width;
    private uint _height;
    private readonly Format _format = Format.R8G8B8A8Unorm;
    private ImageLayout _layout = ImageLayout.Undefined;

    private Transform? _pendingGizmoTransform;
    private TransformGizmoMode _pendingGizmoMode;
    private int _pendingGizmoAxis = -1;

    private readonly ImGuiVulkanRenderer _imgui;
    private IntPtr _textureId;

    public VulkanViewportRenderTarget(IVulkanRhiDevice vkDevice, ImGuiVulkanRenderer imgui)
    {
        _vkDevice = vkDevice ?? throw new ArgumentNullException(nameof(vkDevice));
        var context = _vkDevice.GetContext();
        _vk = context.Vk;
        _imgui = imgui;
        UpdateContext(context);
    }

    public void SetShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _vsSpirv = vertexSpirv;
        _psSpirv = fragmentSpirv;
        _pipelineDirty = true;
        _pipelineFailed = false;
    }

    public void SetGBufferShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _gbufferVsSpirv = vertexSpirv;
        _gbufferPsSpirv = fragmentSpirv;
        _gbufferPipelineDirty = true;
        _gbufferPipelineFailed = false;
    }

    public void SetSsgiShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _ssgiVsSpirv = vertexSpirv;
        _ssgiPsSpirv = fragmentSpirv;
        _ssgiPipelineDirty = true;
        _ssgiPipelineFailed = false;
    }

    public void SetGizmoShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _gizmoVsSpirv = vertexSpirv;
        _gizmoPsSpirv = fragmentSpirv;
        _gizmoPipelineDirty = true;
        _gizmoPipelineFailed = false;
    }

    public void SetShadowShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _shadowVsSpirv = vertexSpirv;
        _shadowPsSpirv = fragmentSpirv;
        _shadowPipelineDirty = true;
        _shadowPipelineFailed = false;
    }

    public void SetSkyShaders(byte[] vertexSpirv, byte[] fragmentSpirv)
    {
        _skyVsSpirv = vertexSpirv;
        _skyPsSpirv = fragmentSpirv;
        _skyPipelineDirty = true;
        _skyPipelineFailed = false;
    }

    private void CreateBuffer(nuint size, BufferUsageFlags usage, MemoryPropertyFlags properties, out VkBuffer buffer, out DeviceMemory memory)
    {
        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufferInfo, null, out buffer) != Result.Success)
            throw new InvalidOperationException("vkCreateBuffer failed.");

        MemoryRequirements memReq;
        _vk.GetBufferMemoryRequirements(_device, buffer, out memReq);

        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, properties)
        };

        if (_vk.AllocateMemory(_device, &alloc, null, out memory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory failed.");

        _vk.BindBufferMemory(_device, buffer, memory, 0);
    }

    public void UpdateContext(VulkanDeviceContext context)
    {
        bool deviceChanged = _device.Handle != 0 && _device.Handle != context.Device.Handle;
        _physicalDevice = context.PhysicalDevice;
        _device = context.Device;

        if (deviceChanged)
        {
            DestroyGBufferPipelineResources();
            DestroyGBufferPassResources();
            DestroySsgiResources();
            DestroyShadowResources();

            if (_pipeline.Handle != 0 || _pipelineLayout.Handle != 0 || _vsModule.Handle != 0 || _psModule.Handle != 0)
            {
                Device destroyDevice = _device;
                Pipeline destroyPipeline = _pipeline;
                PipelineLayout destroyPipelineLayout = _pipelineLayout;
                ShaderModule destroyVs = _vsModule;
                ShaderModule destroyPs = _psModule;

                _pipeline = default;
                _pipelineLayout = default;
                _vsModule = default;
                _psModule = default;

                _vkDevice.EnqueueAfterFrame(() =>
                {
                    unsafe
                    {
                        if (destroyPipeline.Handle != 0)
                            _vk.DestroyPipeline(destroyDevice, destroyPipeline, null);
                        if (destroyPipelineLayout.Handle != 0)
                            _vk.DestroyPipelineLayout(destroyDevice, destroyPipelineLayout, null);
                        if (destroyVs.Handle != 0)
                            _vk.DestroyShaderModule(destroyDevice, destroyVs, null);
                        if (destroyPs.Handle != 0)
                            _vk.DestroyShaderModule(destroyDevice, destroyPs, null);
                    }
                });
            }
            DestroyOffscreenPassResources();
            DestroySceneResources();
            DestroySkyResources();
            DestroyGizmoResources();
            DestroyMeshCache();
        }
    }

    private void DestroySsgiResources()
    {
        DestroySsgiPipelineResources();

        if (_ssgiDescriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, _ssgiDescriptorPool, null);
            _ssgiDescriptorPool = default;
        }

        if (_ssgiSetLayout.Handle != 0)
        {
            _vk.DestroyDescriptorSetLayout(_device, _ssgiSetLayout, null);
            _ssgiSetLayout = default;
        }

        _ssgiDescriptorSets = Array.Empty<DescriptorSet>();
    }

    private void EnsureSsgiResources()
    {
        if (_gbuffer0Views.Length != FramesInFlight || _gbuffer1Views.Length != FramesInFlight || _gbufferDepthViews.Length != FramesInFlight)
            return;
        if (_giHistoryViews.Length != FramesInFlight * 2)
            return;
        if (_depthHistoryViews.Length != FramesInFlight * 2)
            return;
        for (int i = 0; i < FramesInFlight; i++)
        {
            if (_gbuffer0Views[i].Handle == 0 || _gbuffer1Views[i].Handle == 0 || _gbufferDepthViews[i].Handle == 0)
                return;
        }
        for (int i = 0; i < _giHistoryViews.Length; i++)
        {
            if (_giHistoryViews[i].Handle == 0)
                return;
        }
        for (int i = 0; i < _depthHistoryViews.Length; i++)
        {
            if (_depthHistoryViews[i].Handle == 0)
                return;
        }
        if (_sampler.Handle == 0)
            return;

        if (_ssgiSetLayout.Handle == 0 || _ssgiDescriptorPool.Handle == 0 || _ssgiDescriptorSets.Length != FramesInFlight)
        {
            DestroySsgiResources();

            DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[8];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.Sampler, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, StageFlags = ShaderStageFlags.FragmentBit };
            bindings[7] = new DescriptorSetLayoutBinding { Binding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, StageFlags = ShaderStageFlags.FragmentBit };

            DescriptorSetLayoutCreateInfo layoutInfo = new()
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 8,
                PBindings = bindings
            };

            if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _ssgiSetLayout) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorSetLayout (ssgi) failed.");

            DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[3];
            poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.SampledImage, DescriptorCount = (uint)(FramesInFlight * 5) };
            poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = (uint)(FramesInFlight * 2) };
            poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.Sampler, DescriptorCount = (uint)FramesInFlight };

            DescriptorPoolCreateInfo poolInfo = new()
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = (uint)FramesInFlight,
                PoolSizeCount = 3,
                PPoolSizes = poolSizes
            };

            if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _ssgiDescriptorPool) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorPool (ssgi) failed.");

            _ssgiDescriptorSets = new DescriptorSet[FramesInFlight];
            fixed (DescriptorSet* setsPtr = _ssgiDescriptorSets)
            {
                DescriptorSetAllocateInfo allocInfo = new()
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _ssgiDescriptorPool,
                    DescriptorSetCount = (uint)FramesInFlight,
                    PSetLayouts = null
                };

                DescriptorSetLayout* ssgiLayouts = stackalloc DescriptorSetLayout[FramesInFlight];
                for (int i = 0; i < FramesInFlight; i++)
                    ssgiLayouts[i] = _ssgiSetLayout;
                allocInfo.PSetLayouts = ssgiLayouts;

                if (_vk.AllocateDescriptorSets(_device, &allocInfo, setsPtr) != Result.Success)
                    throw new InvalidOperationException("vkAllocateDescriptorSets (ssgi) failed.");
            }
        }

        for (int i = 0; i < FramesInFlight; i++)
        {
            DescriptorImageInfo g0Info = new() { ImageView = _gbuffer0Views[i], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            DescriptorImageInfo g1Info = new() { ImageView = _gbuffer1Views[i], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            DescriptorImageInfo gdInfo = new() { ImageView = _gbufferDepthViews[i], ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal };
            DescriptorImageInfo sampInfo = new() { Sampler = _sampler };

            // Initial mapping: per-gfi history is handled in RecordDrawScene by updating bindings 4/5 each frame.
            DescriptorImageInfo hInInfo = new() { ImageView = _giHistoryViews[0], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            DescriptorImageInfo hOutInfo = new() { ImageView = _giHistoryViews[0], ImageLayout = ImageLayout.General };

            DescriptorImageInfo dInInfo = new() { ImageView = _depthHistoryViews[0], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            DescriptorImageInfo dOutInfo = new() { ImageView = _depthHistoryViews[0], ImageLayout = ImageLayout.General };

            WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[8];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &g0Info };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &g1Info };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &gdInfo };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.Sampler, PImageInfo = &sampInfo };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &hInInfo };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &hOutInfo };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &dInInfo };
            writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[i], DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dOutInfo };

            _vk.UpdateDescriptorSets(_device, 8, writes, 0, null);
        }
    }

    private void DestroyGizmoResources()
    {
        if (_gizmoPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _gizmoPipeline, null);
            _gizmoPipeline = default;
        }

        if (_gizmoPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _gizmoPipelineLayout, null);
            _gizmoPipelineLayout = default;
        }

        if (_gizmoVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gizmoVsModule, null);
            _gizmoVsModule = default;
        }

        if (_gizmoPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gizmoPsModule, null);
            _gizmoPsModule = default;
        }

        DestroyMeshGpu(_gizmoArrow);
        DestroyMeshGpu(_gizmoRotationArc);
        DestroyMeshGpu(_gizmoScaleHandle);
        DestroyMeshGpu(_gizmoScaleLine);
        DestroyMeshGpu(_gizmoCenterCube);

        _gizmoArrow = null;
        _gizmoRotationArc = null;
        _gizmoScaleHandle = null;
        _gizmoScaleLine = null;
        _gizmoCenterCube = null;
    }

    private void DestroyMeshGpu(MeshGpu? gpu)
    {
        if (gpu == null)
            return;

        if (gpu.VertexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.VertexBuffer, null);
        if (gpu.VertexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.VertexMemory, null);
        if (gpu.IndexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.IndexBuffer, null);
        if (gpu.IndexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.IndexMemory, null);
    }

    private void DestroySceneResources()
    {
        if (_sceneDescriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, _sceneDescriptorPool, null);
            _sceneDescriptorPool = default;
        }

        if (_sceneSetLayout.Handle != 0)
        {
            _vk.DestroyDescriptorSetLayout(_device, _sceneSetLayout, null);
            _sceneSetLayout = default;
        }

        if (_sceneUniformBuffers.Length != 0)
        {
            for (int i = 0; i < _sceneUniformBuffers.Length; i++)
            {
                if (_sceneUniformBuffers[i].Handle != 0)
                    _vk.DestroyBuffer(_device, _sceneUniformBuffers[i], null);
                if (_sceneUniformMemories[i].Handle != 0)
                    _vk.FreeMemory(_device, _sceneUniformMemories[i], null);
            }
        }

        if (_sceneLightBuffers.Length != 0)
        {
            for (int i = 0; i < _sceneLightBuffers.Length; i++)
            {
                if (_sceneLightBuffers[i].Handle != 0)
                    _vk.DestroyBuffer(_device, _sceneLightBuffers[i], null);
                if (_sceneLightMemories.Length > i && _sceneLightMemories[i].Handle != 0)
                    _vk.FreeMemory(_device, _sceneLightMemories[i], null);
            }
        }

        _sceneUniformBuffers = Array.Empty<VkBuffer>();
        _sceneUniformMemories = Array.Empty<DeviceMemory>();
        _sceneLightBuffers = Array.Empty<VkBuffer>();
        _sceneLightMemories = Array.Empty<DeviceMemory>();
        _sceneLightCapacity = 0;
        _sceneDescriptorSets = Array.Empty<DescriptorSet>();
    }

    private void DestroySkyResources()
    {
        if (_skyPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _skyPipeline, null);
            _skyPipeline = default;
        }

        if (_skyPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _skyPipelineLayout, null);
            _skyPipelineLayout = default;
        }

        if (_skyVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _skyVsModule, null);
            _skyVsModule = default;
        }

        if (_skyPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _skyPsModule, null);
            _skyPsModule = default;
        }
    }

    private void EnsureSceneResources()
    {
        EnsureShadowResources();
        if (_sceneSetLayout.Handle != 0 && _sceneDescriptorPool.Handle != 0 && _sceneDescriptorSets.Length != 0)
            return;

        DestroySceneResources();

        const int framesInFlight = 2;
        _sceneUniformBuffers = new VkBuffer[framesInFlight];
        _sceneUniformMemories = new DeviceMemory[framesInFlight];
        _sceneDescriptorSets = new DescriptorSet[framesInFlight];

        _sceneLightBuffers = new VkBuffer[framesInFlight];
        _sceneLightMemories = new DeviceMemory[framesInFlight];
        _sceneLightCapacity = 64;

        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[5];
        bindings[0] = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit
        };
        bindings[1] = new DescriptorSetLayoutBinding
        {
            Binding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit
        };
        bindings[2] = new DescriptorSetLayoutBinding
        {
            Binding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[3] = new DescriptorSetLayoutBinding
        {
            Binding = 3,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.Sampler,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[4] = new DescriptorSetLayoutBinding
        {
            Binding = 4,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            StageFlags = ShaderStageFlags.FragmentBit
        };

        DescriptorSetLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 5,
            PBindings = bindings
        };

        if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _sceneSetLayout) != Result.Success)
            throw new InvalidOperationException("vkCreateDescriptorSetLayout failed.");

        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[4];
        poolSizes[0] = new DescriptorPoolSize
        {
            Type = DescriptorType.UniformBuffer,
            DescriptorCount = (uint)framesInFlight
        };
        poolSizes[1] = new DescriptorPoolSize
        {
            Type = DescriptorType.StorageBuffer,
            DescriptorCount = (uint)(framesInFlight * 2)
        };
        poolSizes[2] = new DescriptorPoolSize
        {
            Type = DescriptorType.SampledImage,
            DescriptorCount = (uint)framesInFlight
        };
        poolSizes[3] = new DescriptorPoolSize
        {
            Type = DescriptorType.Sampler,
            DescriptorCount = (uint)framesInFlight
        };

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = (uint)framesInFlight,
            PoolSizeCount = 4,
            PPoolSizes = poolSizes
        };

        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _sceneDescriptorPool) != Result.Success)
            throw new InvalidOperationException("vkCreateDescriptorPool failed.");

        DescriptorSetLayout* layouts = stackalloc DescriptorSetLayout[framesInFlight];
        for (int i = 0; i < framesInFlight; i++)
            layouts[i] = _sceneSetLayout;

        fixed (DescriptorSet* setsPtr = _sceneDescriptorSets)
        {
            DescriptorSetAllocateInfo allocInfo = new()
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _sceneDescriptorPool,
                DescriptorSetCount = (uint)framesInFlight,
                PSetLayouts = layouts
            };

            if (_vk.AllocateDescriptorSets(_device, &allocInfo, setsPtr) != Result.Success)
                throw new InvalidOperationException("vkAllocateDescriptorSets failed.");
        }

        nuint uboSize = (nuint)sizeof(SceneGlobals);
        nuint lightBufSize = (nuint)(sizeof(SceneLightGpu) * _sceneLightCapacity);
        uint vsmPagesPerAxis = _vsmVirtualResolution / _vsmPageSize;
        nuint vsmPageTableSize = (nuint)(vsmPagesPerAxis * vsmPagesPerAxis * 4u);
        for (int i = 0; i < framesInFlight; i++)
        {
            CreateBuffer(uboSize, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _sceneUniformBuffers[i], out _sceneUniformMemories[i]);

            CreateBuffer(lightBufSize, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _sceneLightBuffers[i], out _sceneLightMemories[i]);

            DescriptorBufferInfo bufInfo = new()
            {
                Buffer = _sceneUniformBuffers[i],
                Offset = 0,
                Range = uboSize
            };

            DescriptorBufferInfo lightInfo = new()
            {
                Buffer = _sceneLightBuffers[i],
                Offset = 0,
                Range = lightBufSize
            };

            DescriptorBufferInfo vsmPageTableInfo = new()
            {
                Buffer = _vsmPageTableBuffer,
                Offset = 0,
                Range = vsmPageTableSize
            };

            DescriptorImageInfo shadowInfo = new()
            {
                ImageView = _shadowView,
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal
            };

            DescriptorImageInfo shadowSampInfo = new()
            {
                Sampler = _shadowSampler
            };

            WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &bufInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &lightInfo
            };

            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.SampledImage,
                PImageInfo = &shadowInfo
            };

            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.Sampler,
                PImageInfo = &shadowSampInfo
            };

            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 4,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &vsmPageTableInfo
            };

            _vk.UpdateDescriptorSets(_device, 5, writes, 0, null);
        }
    }

    private void DestroyShadowResources()
    {
        if (_shadowPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _shadowPipeline, null);
            _shadowPipeline = default;
        }

        if (_shadowPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _shadowPipelineLayout, null);
            _shadowPipelineLayout = default;
        }

        if (_shadowVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _shadowVsModule, null);
            _shadowVsModule = default;
        }

        if (_shadowPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _shadowPsModule, null);
            _shadowPsModule = default;
        }

        if (_shadowFramebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _shadowFramebuffer, null);
            _shadowFramebuffer = default;
        }

        if (_shadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _shadowRenderPass, null);
            _shadowRenderPass = default;
        }

        if (_shadowSampler.Handle != 0)
        {
            _vk.DestroySampler(_device, _shadowSampler, null);
            _shadowSampler = default;
        }

        if (_shadowView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _shadowView, null);
            _shadowView = default;
        }

        if (_shadowImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _shadowImage, null);
            _shadowImage = default;
        }

        if (_shadowMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _shadowMemory, null);
            _shadowMemory = default;
        }

        if (_vsmPageTableBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _vsmPageTableBuffer, null);
            _vsmPageTableBuffer = default;
        }

        if (_vsmPageTableMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _vsmPageTableMemory, null);
            _vsmPageTableMemory = default;
        }

        _shadowLayout = ImageLayout.Undefined;
    }

    private void EnsureShadowResources()
    {
        if (_shadowView.Handle != 0 && _shadowRenderPass.Handle != 0 && _shadowFramebuffer.Handle != 0 && _shadowSampler.Handle != 0)
            return;

        DestroyShadowResources();

        CreateImage(
            _shadowResolution,
            _shadowResolution,
            _shadowFormat,
            ImageTiling.Optimal,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
            MemoryPropertyFlags.DeviceLocalBit,
            out _shadowImage,
            out _shadowMemory);

        CreateImageView(_shadowImage, _shadowFormat, ImageAspectFlags.ColorBit, out _shadowView);
        _shadowLayout = ImageLayout.Undefined;

        SamplerCreateInfo sInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            MipLodBias = 0,
            AnisotropyEnable = false,
            MaxAnisotropy = 1,
            CompareEnable = false,
            CompareOp = CompareOp.LessOrEqual,
            MinLod = 0,
            MaxLod = 0,
            BorderColor = BorderColor.FloatOpaqueWhite
        };

        if (_vk.CreateSampler(_device, &sInfo, null, out _shadowSampler) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler (shadow) failed.");

        AttachmentDescription colorAtt = new()
        {
            Format = _shadowFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentReference colorRef = new(0, ImageLayout.ColorAttachmentOptimal);

        SubpassDescription sub = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = AccessFlags.None,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit
        };

        RenderPassCreateInfo rpInfo = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAtt,
            SubpassCount = 1,
            PSubpasses = &sub,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rpInfo, null, out _shadowRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass (shadow) failed.");

        ImageView* atts = stackalloc ImageView[1];
        atts[0] = _shadowView;
        FramebufferCreateInfo fbInfo = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _shadowRenderPass,
            AttachmentCount = 1,
            PAttachments = atts,
            Width = _shadowResolution,
            Height = _shadowResolution,
            Layers = 1
        };

        if (_vk.CreateFramebuffer(_device, &fbInfo, null, out _shadowFramebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer (shadow) failed.");

        if (_vsmPageTableBuffer.Handle == 0)
        {
            uint pagesPerAxis = _vsmVirtualResolution / _vsmPageSize;
            nuint bytes = (nuint)(pagesPerAxis * pagesPerAxis * 4u);
            CreateBuffer(bytes, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _vsmPageTableBuffer, out _vsmPageTableMemory);
        }

        _shadowPipelineDirty = true;
        _shadowPipelineFailed = false;
    }

    private void EnsureShadowPipeline()
    {
        EnsureShadowResources();
        if (_shadowRenderPass.Handle == 0 || _shadowFramebuffer.Handle == 0)
            return;
        if (_sceneSetLayout.Handle == 0)
            return;
        if (_shadowVsSpirv == null || _shadowPsSpirv == null)
            return;
        if (!_shadowPipelineDirty && _shadowPipelineFailed)
            return;

        if (_shadowPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _shadowPipeline, null);
            _shadowPipeline = default;
        }
        if (_shadowPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _shadowPipelineLayout, null);
            _shadowPipelineLayout = default;
        }
        if (_shadowVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _shadowVsModule, null);
            _shadowVsModule = default;
        }
        if (_shadowPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _shadowPsModule, null);
            _shadowPsModule = default;
        }

        if ((_shadowVsSpirv.Length & 3) != 0 || (_shadowPsSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        uint[] vsWords = new uint[_shadowVsSpirv.Length / 4];
        uint[] psWords = new uint[_shadowPsSpirv.Length / 4];
        System.Buffer.BlockCopy(_shadowVsSpirv, 0, vsWords, 0, _shadowVsSpirv.Length);
        System.Buffer.BlockCopy(_shadowPsSpirv, 0, psWords, 0, _shadowPsSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_shadowVsSpirv.Length, PCode = vsPtr };
            ShaderModuleCreateInfo psInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_shadowPsSpirv.Length, PCode = psPtr };
            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _shadowVsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Shadow VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _shadowPsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Shadow PS) failed.");
        }

        PushConstantRange pushRange = new()
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Offset = 0,
            Size = (uint)sizeof(ScenePushConstants)
        };

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[1];
        setLayouts[0] = _sceneSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _shadowPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout (shadow) failed.");

        byte* entryVs = (byte*)SilkMarshal.StringToPtr("ShadowVS");
        byte* entryPs = (byte*)SilkMarshal.StringToPtr("ShadowPS");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _shadowVsModule, PName = entryVs };
        stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _shadowPsModule, PName = entryPs };

        VertexInputBindingDescription binding = new(0, SceneVertexStrideFloats * sizeof(float), VertexInputRate.Vertex);
        VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[4];
        attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
        attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
        attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

        PipelineVertexInputStateCreateInfo vertexInput = new()
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 1,
            PVertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 4,
            PVertexAttributeDescriptions = attrs
        };

        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
        PipelineViewportStateCreateInfo vp = new() { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.BackBit,
            FrontFace = FrontFace.CounterClockwise,
            DepthBiasEnable = true,
            DepthBiasConstantFactor = 2.5f,
            DepthBiasSlopeFactor = 4.0f,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new() { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
        
        // No depth/stencil test for VSM - we write moments to color
        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = false,
            DepthWriteEnable = false
        };

        // Enable color blending for VSM moments
        PipelineColorBlendAttachmentState colorBlendAtt = new()
        {
            BlendEnable = false,
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
        };

        PipelineColorBlendStateCreateInfo blend = new()
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = 1,
            PAttachments = &colorBlendAtt
        };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;
        PipelineDynamicStateCreateInfo dyn = new() { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynStates };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _shadowPipelineLayout,
            RenderPass = _shadowRenderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _shadowPipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (shadow pipeline). Skipping shadow draw.");
            SilkMarshal.Free((nint)entryVs);
            SilkMarshal.Free((nint)entryPs);
            _shadowPipelineDirty = false;
            _shadowPipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entryVs);
        SilkMarshal.Free((nint)entryPs);

        _shadowPipelineDirty = false;
    }

    private void EnsureSceneLightCapacity(int requiredCapacity)
    {
        if (requiredCapacity <= _sceneLightCapacity)
            return;
        if (_sceneLightBuffers.Length == 0 || _sceneLightMemories.Length == 0)
            return;

        int newCapacity = _sceneLightCapacity;
        while (newCapacity < requiredCapacity)
            newCapacity *= 2;
        _sceneLightCapacity = newCapacity;

        VkBuffer[] oldBuffers = _sceneLightBuffers;
        DeviceMemory[] oldMemories = _sceneLightMemories;

        const int framesInFlight = 2;
        _sceneLightBuffers = new VkBuffer[framesInFlight];
        _sceneLightMemories = new DeviceMemory[framesInFlight];

        nuint lightBufSize = (nuint)(sizeof(SceneLightGpu) * _sceneLightCapacity);
        for (int i = 0; i < framesInFlight; i++)
            CreateBuffer(lightBufSize, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _sceneLightBuffers[i], out _sceneLightMemories[i]);

        for (int i = 0; i < framesInFlight; i++)
        {
            DescriptorBufferInfo lightInfo = new()
            {
                Buffer = _sceneLightBuffers[i],
                Offset = 0,
                Range = lightBufSize
            };

            WriteDescriptorSet write = new()
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _sceneDescriptorSets[i],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &lightInfo
            };

            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        }

        Device destroyDevice = _device;
        _vkDevice.EnqueueAfterFrame(() =>
        {
            for (int i = 0; i < oldBuffers.Length; i++)
            {
                if (oldBuffers[i].Handle != 0)
                    _vk.DestroyBuffer(destroyDevice, oldBuffers[i], null);
                if (oldMemories.Length > i && oldMemories[i].Handle != 0)
                    _vk.FreeMemory(destroyDevice, oldMemories[i], null);
            }
        });
    }

    private void DestroyMeshCache()
    {
        foreach (var kv in _meshCache)
        {
            MeshGpu m = kv.Value;

            if (m.VertexBuffer.Handle != 0)
                _vk.DestroyBuffer(_device, m.VertexBuffer, null);
            if (m.VertexMemory.Handle != 0)
                _vk.FreeMemory(_device, m.VertexMemory, null);
            if (m.IndexBuffer.Handle != 0)
                _vk.DestroyBuffer(_device, m.IndexBuffer, null);
            if (m.IndexMemory.Handle != 0)
                _vk.FreeMemory(_device, m.IndexMemory, null);
        }

        _meshCache.Clear();
    }

    public IntPtr TextureId => _textureId;

    public void EnsureSize(uint width, uint height, AntiAliasingMode aaMode)
    {
        if (width == 0 || height == 0)
            return;

        SampleCountFlags requestedSamples = GetMsaaSampleCount(aaMode);

        if (_image.Handle != 0 && _width == width && _height == height && _msaaSamples == requestedSamples)
            return;

        Image oldImage = _image;
        DeviceMemory oldMemory = _memory;
        ImageView oldView = _view;
        Sampler oldSampler = _sampler;

        Image oldMsaaColorImage = _msaaColorImage;
        DeviceMemory oldMsaaColorMemory = _msaaColorMemory;
        ImageView oldMsaaColorView = _msaaColorView;

        Image oldDepthImage = _depthImage;
        DeviceMemory oldDepthMemory = _depthMemory;
        ImageView oldDepthView = _depthView;

        Image[] oldGBuffer0Images = _gbuffer0Images;
        DeviceMemory[] oldGBuffer0Memories = _gbuffer0Memories;
        ImageView[] oldGBuffer0Views = _gbuffer0Views;

        Image[] oldGBuffer1Images = _gbuffer1Images;
        DeviceMemory[] oldGBuffer1Memories = _gbuffer1Memories;
        ImageView[] oldGBuffer1Views = _gbuffer1Views;

        Image[] oldGBufferDepthImages = _gbufferDepthImages;
        DeviceMemory[] oldGBufferDepthMemories = _gbufferDepthMemories;
        ImageView[] oldGBufferDepthViews = _gbufferDepthViews;

        Image[] oldGiHistoryImages = _giHistoryImages;
        DeviceMemory[] oldGiHistoryMemories = _giHistoryMemories;
        ImageView[] oldGiHistoryViews = _giHistoryViews;

        Image[] oldDepthHistoryImages = _depthHistoryImages;
        DeviceMemory[] oldDepthHistoryMemories = _depthHistoryMemories;
        ImageView[] oldDepthHistoryViews = _depthHistoryViews;

        Image oldMsaaDepthImage = _msaaDepthImage;
        DeviceMemory oldMsaaDepthMemory = _msaaDepthMemory;
        ImageView oldMsaaDepthView = _msaaDepthView;

        Framebuffer oldFramebuffer = _framebuffer;
        RenderPass oldRenderPass = _renderPass;

        Framebuffer[] oldGBufferFramebuffers = _gbufferFramebuffers;
        RenderPass oldGBufferRenderPass = _gbufferRenderPass;

        VkBuffer oldStagingBuffer = _stagingBuffer;
        DeviceMemory oldStagingMemory = _stagingMemory;

        uint oldWidth = _width;
        uint oldHeight = _height;

        Image newImage = default;
        DeviceMemory newMemory = default;
        ImageView newView = default;
        Sampler newSampler = default;

        Image newMsaaColorImage = default;
        DeviceMemory newMsaaColorMemory = default;
        ImageView newMsaaColorView = default;

        Image newDepthImage = default;
        DeviceMemory newDepthMemory = default;
        ImageView newDepthView = default;

        Image[] newGBuffer0Images = new Image[FramesInFlight];
        DeviceMemory[] newGBuffer0Memories = new DeviceMemory[FramesInFlight];
        ImageView[] newGBuffer0Views = new ImageView[FramesInFlight];

        Image[] newGBuffer1Images = new Image[FramesInFlight];
        DeviceMemory[] newGBuffer1Memories = new DeviceMemory[FramesInFlight];
        ImageView[] newGBuffer1Views = new ImageView[FramesInFlight];

        Image[] newGBufferDepthImages = new Image[FramesInFlight];
        DeviceMemory[] newGBufferDepthMemories = new DeviceMemory[FramesInFlight];
        ImageView[] newGBufferDepthViews = new ImageView[FramesInFlight];

        Image[] newGiHistoryImages = EnableSsgi ? new Image[FramesInFlight * 2] : Array.Empty<Image>();
        DeviceMemory[] newGiHistoryMemories = EnableSsgi ? new DeviceMemory[FramesInFlight * 2] : Array.Empty<DeviceMemory>();
        ImageView[] newGiHistoryViews = EnableSsgi ? new ImageView[FramesInFlight * 2] : Array.Empty<ImageView>();
        ImageLayout[] newGiHistoryLayouts = EnableSsgi ? new ImageLayout[FramesInFlight * 2] : Array.Empty<ImageLayout>();

        Image[] newDepthHistoryImages = EnableSsgi ? new Image[FramesInFlight * 2] : Array.Empty<Image>();
        DeviceMemory[] newDepthHistoryMemories = EnableSsgi ? new DeviceMemory[FramesInFlight * 2] : Array.Empty<DeviceMemory>();
        ImageView[] newDepthHistoryViews = EnableSsgi ? new ImageView[FramesInFlight * 2] : Array.Empty<ImageView>();
        ImageLayout[] newDepthHistoryLayouts = EnableSsgi ? new ImageLayout[FramesInFlight * 2] : Array.Empty<ImageLayout>();

        Image newMsaaDepthImage = default;
        DeviceMemory newMsaaDepthMemory = default;
        ImageView newMsaaDepthView = default;

        VkBuffer newStagingBuffer = default;
        DeviceMemory newStagingMemory = default;

        try
        {
            _width = width;
            _height = height;

            _msaaSamples = requestedSamples;
            _lastAaMode = aaMode;

            CreateImage(
                width,
                height,
                _format,
                ImageTiling.Optimal,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit,
                MemoryPropertyFlags.DeviceLocalBit,
                out newImage,
                out newMemory);

            CreateImageView(newImage, _format, out newView);

            if (requestedSamples != SampleCountFlags.Count1Bit)
            {
                CreateImage(
                    width,
                    height,
                    _format,
                    ImageTiling.Optimal,
                    ImageUsageFlags.ColorAttachmentBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    requestedSamples,
                    out newMsaaColorImage,
                    out newMsaaColorMemory);

                CreateImageView(newMsaaColorImage, _format, out newMsaaColorView);
            }

            CreateImage(
                width,
                height,
                _depthFormat,
                ImageTiling.Optimal,
                ImageUsageFlags.DepthStencilAttachmentBit,
                MemoryPropertyFlags.DeviceLocalBit,
                out newDepthImage,
                out newDepthMemory);

            CreateDepthImageView(newDepthImage, _depthFormat, out newDepthView);

            if (requestedSamples != SampleCountFlags.Count1Bit)
            {
                CreateImage(
                    width,
                    height,
                    _depthFormat,
                    ImageTiling.Optimal,
                    ImageUsageFlags.DepthStencilAttachmentBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    requestedSamples,
                    out newMsaaDepthImage,
                    out newMsaaDepthMemory);

                CreateDepthImageView(newMsaaDepthImage, _depthFormat, out newMsaaDepthView);
            }

            for (int i = 0; i < FramesInFlight; i++)
            {
                CreateImage(
                    width,
                    height,
                    _gbuffer0Format,
                    ImageTiling.Optimal,
                    ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    out newGBuffer0Images[i],
                    out newGBuffer0Memories[i]);

                CreateImageView(newGBuffer0Images[i], _gbuffer0Format, out newGBuffer0Views[i]);

                CreateImage(
                    width,
                    height,
                    _gbuffer1Format,
                    ImageTiling.Optimal,
                    ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    out newGBuffer1Images[i],
                    out newGBuffer1Memories[i]);

                CreateImageView(newGBuffer1Images[i], _gbuffer1Format, out newGBuffer1Views[i]);

                CreateImage(
                    width,
                    height,
                    _depthFormat,
                    ImageTiling.Optimal,
                    ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
                    MemoryPropertyFlags.DeviceLocalBit,
                    out newGBufferDepthImages[i],
                    out newGBufferDepthMemories[i]);

                CreateDepthImageView(newGBufferDepthImages[i], _depthFormat, out newGBufferDepthViews[i]);
            }

            if (EnableSsgi)
            {
                for (int g = 0; g < FramesInFlight; g++)
                {
                    for (int p = 0; p < 2; p++)
                    {
                        int idx = g * 2 + p;
                        CreateImage(
                            width,
                            height,
                            _giHistoryFormat,
                            ImageTiling.Optimal,
                            ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit,
                            MemoryPropertyFlags.DeviceLocalBit,
                            out newGiHistoryImages[idx],
                            out newGiHistoryMemories[idx]);
                        CreateImageView(newGiHistoryImages[idx], _giHistoryFormat, out newGiHistoryViews[idx]);
                        newGiHistoryLayouts[idx] = ImageLayout.Undefined;

                        CreateImage(
                            width,
                            height,
                            _depthHistoryFormat,
                            ImageTiling.Optimal,
                            ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit,
                            MemoryPropertyFlags.DeviceLocalBit,
                            out newDepthHistoryImages[idx],
                            out newDepthHistoryMemories[idx]);
                        CreateImageView(newDepthHistoryImages[idx], _depthHistoryFormat, out newDepthHistoryViews[idx]);
                        newDepthHistoryLayouts[idx] = ImageLayout.Undefined;
                    }
                }
            }

            nuint stagingSize = (nuint)(width * height * 4);
            CreateBuffer(
                stagingSize,
                BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out newStagingBuffer,
                out newStagingMemory);

            SamplerCreateInfo samplerInfo = new()
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                MipmapMode = SamplerMipmapMode.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MinLod = 0,
                MaxLod = 0,
                MaxAnisotropy = 1,
                AnisotropyEnable = false,
                BorderColor = BorderColor.IntOpaqueBlack
            };

            if (_vk.CreateSampler(_device, &samplerInfo, null, out newSampler) != Result.Success)
                throw new InvalidOperationException("vkCreateSampler failed.");

            if (_textureId == IntPtr.Zero)
                _textureId = _imgui.RegisterTexture(newView, newSampler, ImageLayout.ShaderReadOnlyOptimal);
            else
                _imgui.UpdateTexture(_textureId, newView, newSampler, ImageLayout.ShaderReadOnlyOptimal);

            if (oldFramebuffer.Handle != 0 || oldRenderPass.Handle != 0)
            {
                Device destroyDevice = _device;
                Framebuffer destroyFramebuffer = oldFramebuffer;
                RenderPass destroyRenderPass = oldRenderPass;

                _framebuffer = default;
                _renderPass = default;

                _vkDevice.EnqueueAfterFrame(() =>
                {
                    unsafe
                    {
                        if (destroyFramebuffer.Handle != 0)
                            _vk.DestroyFramebuffer(destroyDevice, destroyFramebuffer, null);
                        if (destroyRenderPass.Handle != 0)
                            _vk.DestroyRenderPass(destroyDevice, destroyRenderPass, null);
                    }
                });
            }

            if (oldGBufferFramebuffers.Length != 0 || oldGBufferRenderPass.Handle != 0)
            {
                Device destroyDevice = _device;
                Framebuffer[] destroyFramebuffers = oldGBufferFramebuffers;
                RenderPass destroyRenderPass = oldGBufferRenderPass;

                _gbufferFramebuffers = Array.Empty<Framebuffer>();
                _gbufferRenderPass = default;

                _vkDevice.EnqueueAfterFrame(() =>
                {
                    unsafe
                    {
                        for (int i = 0; i < destroyFramebuffers.Length; i++)
                        {
                            if (destroyFramebuffers[i].Handle != 0)
                                _vk.DestroyFramebuffer(destroyDevice, destroyFramebuffers[i], null);
                        }
                        if (destroyRenderPass.Handle != 0)
                            _vk.DestroyRenderPass(destroyDevice, destroyRenderPass, null);
                    }
                });
            }

            CreateOffscreenPass(newView, newDepthView, newMsaaColorView, newMsaaDepthView, width, height, requestedSamples);
            CreateGBufferPass(newGBuffer0Views, newGBuffer1Views, newGBufferDepthViews, width, height);

            _image = newImage;
            _memory = newMemory;
            _view = newView;
            _sampler = newSampler;
            _layout = ImageLayout.Undefined;

            _msaaColorImage = newMsaaColorImage;
            _msaaColorMemory = newMsaaColorMemory;
            _msaaColorView = newMsaaColorView;

            _depthImage = newDepthImage;
            _depthMemory = newDepthMemory;
            _depthView = newDepthView;

            _gbuffer0Images = newGBuffer0Images;
            _gbuffer0Memories = newGBuffer0Memories;
            _gbuffer0Views = newGBuffer0Views;

            _gbuffer1Images = newGBuffer1Images;
            _gbuffer1Memories = newGBuffer1Memories;
            _gbuffer1Views = newGBuffer1Views;

            _gbufferDepthImages = newGBufferDepthImages;
            _gbufferDepthMemories = newGBufferDepthMemories;
            _gbufferDepthViews = newGBufferDepthViews;

            _giHistoryImages = newGiHistoryImages;
            _giHistoryMemories = newGiHistoryMemories;
            _giHistoryViews = newGiHistoryViews;
            _giHistoryLayouts = newGiHistoryLayouts;

            _depthHistoryImages = newDepthHistoryImages;
            _depthHistoryMemories = newDepthHistoryMemories;
            _depthHistoryViews = newDepthHistoryViews;
            _depthHistoryLayouts = newDepthHistoryLayouts;

            for (int i = 0; i < FramesInFlight; i++)
            {
                _giHistoryPing[i] = 0;
                _hasPrevViewProjections[i] = false;
                _prevViewProjections[i] = Engine.Math.Matrix4.Identity;
            }

            _msaaDepthImage = newMsaaDepthImage;
            _msaaDepthMemory = newMsaaDepthMemory;
            _msaaDepthView = newMsaaDepthView;

            _stagingBuffer = newStagingBuffer;
            _stagingMemory = newStagingMemory;
            _stagingSize = stagingSize;

            _pipelineDirty = true;
            _gizmoPipelineDirty = true;
            _gizmoPipelineFailed = false;

            if (oldSampler.Handle != 0 || oldView.Handle != 0 || oldImage.Handle != 0 || oldMemory.Handle != 0)
            {
                Device destroyDevice = _device;
                Image destroyImage = oldImage;
                DeviceMemory destroyMemory = oldMemory;
                ImageView destroyView = oldView;
                Sampler destroySampler = oldSampler;

                Image destroyMsaaColorImage = oldMsaaColorImage;
                DeviceMemory destroyMsaaColorMemory = oldMsaaColorMemory;
                ImageView destroyMsaaColorView = oldMsaaColorView;

                Image destroyDepthImage = oldDepthImage;
                DeviceMemory destroyDepthMemory = oldDepthMemory;
                ImageView destroyDepthView = oldDepthView;

                Image[] destroyGBuffer0Images = oldGBuffer0Images;
                DeviceMemory[] destroyGBuffer0Memories = oldGBuffer0Memories;
                ImageView[] destroyGBuffer0Views = oldGBuffer0Views;

                Image[] destroyGBuffer1Images = oldGBuffer1Images;
                DeviceMemory[] destroyGBuffer1Memories = oldGBuffer1Memories;
                ImageView[] destroyGBuffer1Views = oldGBuffer1Views;

                Image[] destroyGBufferDepthImages = oldGBufferDepthImages;
                DeviceMemory[] destroyGBufferDepthMemories = oldGBufferDepthMemories;
                ImageView[] destroyGBufferDepthViews = oldGBufferDepthViews;

                Image[] destroyGiHistoryImages = oldGiHistoryImages;
                DeviceMemory[] destroyGiHistoryMemories = oldGiHistoryMemories;
                ImageView[] destroyGiHistoryViews = oldGiHistoryViews;

                Image[] destroyDepthHistoryImages = oldDepthHistoryImages;
                DeviceMemory[] destroyDepthHistoryMemories = oldDepthHistoryMemories;
                ImageView[] destroyDepthHistoryViews = oldDepthHistoryViews;

                Image destroyMsaaDepthImage = oldMsaaDepthImage;
                DeviceMemory destroyMsaaDepthMemory = oldMsaaDepthMemory;
                ImageView destroyMsaaDepthView = oldMsaaDepthView;

                VkBuffer destroyStagingBuffer = oldStagingBuffer;
                DeviceMemory destroyStagingMemory = oldStagingMemory;

                _vkDevice.EnqueueAfterFrame(() =>
                {
                    unsafe
                    {
                        if (destroyStagingBuffer.Handle != 0)
                            _vk.DestroyBuffer(destroyDevice, destroyStagingBuffer, null);
                        if (destroyStagingMemory.Handle != 0)
                            _vk.FreeMemory(destroyDevice, destroyStagingMemory, null);

                        if (destroySampler.Handle != 0)
                            _vk.DestroySampler(destroyDevice, destroySampler, null);
                        if (destroyView.Handle != 0)
                            _vk.DestroyImageView(destroyDevice, destroyView, null);
                        if (destroyImage.Handle != 0)
                            _vk.DestroyImage(destroyDevice, destroyImage, null);
                        if (destroyMemory.Handle != 0)
                            _vk.FreeMemory(destroyDevice, destroyMemory, null);

                        if (destroyDepthView.Handle != 0)
                            _vk.DestroyImageView(destroyDevice, destroyDepthView, null);
                        if (destroyDepthImage.Handle != 0)
                            _vk.DestroyImage(destroyDevice, destroyDepthImage, null);
                        if (destroyDepthMemory.Handle != 0)
                            _vk.FreeMemory(destroyDevice, destroyDepthMemory, null);

                        for (int i = 0; i < destroyGBuffer0Views.Length; i++)
                        {
                            if (destroyGBuffer0Views[i].Handle != 0)
                                _vk.DestroyImageView(destroyDevice, destroyGBuffer0Views[i], null);
                            if (destroyGBuffer0Images.Length > i && destroyGBuffer0Images[i].Handle != 0)
                                _vk.DestroyImage(destroyDevice, destroyGBuffer0Images[i], null);
                            if (destroyGBuffer0Memories.Length > i && destroyGBuffer0Memories[i].Handle != 0)
                                _vk.FreeMemory(destroyDevice, destroyGBuffer0Memories[i], null);
                        }

                        for (int i = 0; i < destroyGBuffer1Views.Length; i++)
                        {
                            if (destroyGBuffer1Views[i].Handle != 0)
                                _vk.DestroyImageView(destroyDevice, destroyGBuffer1Views[i], null);
                            if (destroyGBuffer1Images.Length > i && destroyGBuffer1Images[i].Handle != 0)
                                _vk.DestroyImage(destroyDevice, destroyGBuffer1Images[i], null);
                            if (destroyGBuffer1Memories.Length > i && destroyGBuffer1Memories[i].Handle != 0)
                                _vk.FreeMemory(destroyDevice, destroyGBuffer1Memories[i], null);
                        }

                        for (int i = 0; i < destroyGBufferDepthViews.Length; i++)
                        {
                            if (destroyGBufferDepthViews[i].Handle != 0)
                                _vk.DestroyImageView(destroyDevice, destroyGBufferDepthViews[i], null);
                            if (destroyGBufferDepthImages.Length > i && destroyGBufferDepthImages[i].Handle != 0)
                                _vk.DestroyImage(destroyDevice, destroyGBufferDepthImages[i], null);
                            if (destroyGBufferDepthMemories.Length > i && destroyGBufferDepthMemories[i].Handle != 0)
                                _vk.FreeMemory(destroyDevice, destroyGBufferDepthMemories[i], null);
                        }

                        for (int i = 0; i < destroyGiHistoryViews.Length; i++)
                        {
                            if (destroyGiHistoryViews[i].Handle != 0)
                                _vk.DestroyImageView(destroyDevice, destroyGiHistoryViews[i], null);
                            if (destroyGiHistoryImages.Length > i && destroyGiHistoryImages[i].Handle != 0)
                                _vk.DestroyImage(destroyDevice, destroyGiHistoryImages[i], null);
                            if (destroyGiHistoryMemories.Length > i && destroyGiHistoryMemories[i].Handle != 0)
                                _vk.FreeMemory(destroyDevice, destroyGiHistoryMemories[i], null);
                        }

                        for (int i = 0; i < destroyDepthHistoryViews.Length; i++)
                        {
                            if (destroyDepthHistoryViews[i].Handle != 0)
                                _vk.DestroyImageView(destroyDevice, destroyDepthHistoryViews[i], null);
                            if (destroyDepthHistoryImages.Length > i && destroyDepthHistoryImages[i].Handle != 0)
                                _vk.DestroyImage(destroyDevice, destroyDepthHistoryImages[i], null);
                            if (destroyDepthHistoryMemories.Length > i && destroyDepthHistoryMemories[i].Handle != 0)
                                _vk.FreeMemory(destroyDevice, destroyDepthHistoryMemories[i], null);
                        }

                        if (destroyMsaaColorView.Handle != 0)
                            _vk.DestroyImageView(destroyDevice, destroyMsaaColorView, null);
                        if (destroyMsaaColorImage.Handle != 0)
                            _vk.DestroyImage(destroyDevice, destroyMsaaColorImage, null);
                        if (destroyMsaaColorMemory.Handle != 0)
                            _vk.FreeMemory(destroyDevice, destroyMsaaColorMemory, null);

                        if (destroyMsaaDepthView.Handle != 0)
                            _vk.DestroyImageView(destroyDevice, destroyMsaaDepthView, null);
                        if (destroyMsaaDepthImage.Handle != 0)
                            _vk.DestroyImage(destroyDevice, destroyMsaaDepthImage, null);
                        if (destroyMsaaDepthMemory.Handle != 0)
                            _vk.FreeMemory(destroyDevice, destroyMsaaDepthMemory, null);
                    }
                });
            }
        }
        catch
        {
            _width = oldWidth;
            _height = oldHeight;

            if (newSampler.Handle != 0)
                _vk.DestroySampler(_device, newSampler, null);
            if (newView.Handle != 0)
                _vk.DestroyImageView(_device, newView, null);
            if (newImage.Handle != 0)
                _vk.DestroyImage(_device, newImage, null);
            if (newMemory.Handle != 0)
                _vk.FreeMemory(_device, newMemory, null);

            if (newDepthView.Handle != 0)
                _vk.DestroyImageView(_device, newDepthView, null);

            for (int i = 0; i < FramesInFlight; i++)
            {
                if (newGBuffer0Views[i].Handle != 0)
                    _vk.DestroyImageView(_device, newGBuffer0Views[i], null);
                if (newGBuffer1Views[i].Handle != 0)
                    _vk.DestroyImageView(_device, newGBuffer1Views[i], null);
                if (newGBufferDepthViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, newGBufferDepthViews[i], null);
            }
            for (int i = 0; i < newGiHistoryViews.Length; i++)
            {
                if (newGiHistoryViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, newGiHistoryViews[i], null);
            }
            for (int i = 0; i < newDepthHistoryViews.Length; i++)
            {
                if (newDepthHistoryViews[i].Handle != 0)
                    _vk.DestroyImageView(_device, newDepthHistoryViews[i], null);
            }
            if (newDepthImage.Handle != 0)
                _vk.DestroyImage(_device, newDepthImage, null);

            for (int i = 0; i < FramesInFlight; i++)
            {
                if (newGBuffer0Images[i].Handle != 0)
                    _vk.DestroyImage(_device, newGBuffer0Images[i], null);
                if (newGBuffer1Images[i].Handle != 0)
                    _vk.DestroyImage(_device, newGBuffer1Images[i], null);
                if (newGBufferDepthImages[i].Handle != 0)
                    _vk.DestroyImage(_device, newGBufferDepthImages[i], null);
            }
            for (int i = 0; i < newGiHistoryImages.Length; i++)
            {
                if (newGiHistoryImages[i].Handle != 0)
                    _vk.DestroyImage(_device, newGiHistoryImages[i], null);
            }
            for (int i = 0; i < newDepthHistoryImages.Length; i++)
            {
                if (newDepthHistoryImages[i].Handle != 0)
                    _vk.DestroyImage(_device, newDepthHistoryImages[i], null);
            }
            if (newDepthMemory.Handle != 0)
                _vk.FreeMemory(_device, newDepthMemory, null);

            for (int i = 0; i < FramesInFlight; i++)
            {
                if (newGBuffer0Memories[i].Handle != 0)
                    _vk.FreeMemory(_device, newGBuffer0Memories[i], null);
                if (newGBuffer1Memories[i].Handle != 0)
                    _vk.FreeMemory(_device, newGBuffer1Memories[i], null);
                if (newGBufferDepthMemories[i].Handle != 0)
                    _vk.FreeMemory(_device, newGBufferDepthMemories[i], null);
            }
            for (int i = 0; i < newGiHistoryMemories.Length; i++)
            {
                if (newGiHistoryMemories[i].Handle != 0)
                    _vk.FreeMemory(_device, newGiHistoryMemories[i], null);
            }

            for (int i = 0; i < newDepthHistoryMemories.Length; i++)
            {
                if (newDepthHistoryMemories[i].Handle != 0)
                    _vk.FreeMemory(_device, newDepthHistoryMemories[i], null);
            }

            if (newMsaaColorView.Handle != 0)
                _vk.DestroyImageView(_device, newMsaaColorView, null);
            if (newMsaaColorImage.Handle != 0)
                _vk.DestroyImage(_device, newMsaaColorImage, null);
            if (newMsaaColorMemory.Handle != 0)
                _vk.FreeMemory(_device, newMsaaColorMemory, null);

            if (newMsaaDepthView.Handle != 0)
                _vk.DestroyImageView(_device, newMsaaDepthView, null);
            if (newMsaaDepthImage.Handle != 0)
                _vk.DestroyImage(_device, newMsaaDepthImage, null);
            if (newMsaaDepthMemory.Handle != 0)
                _vk.FreeMemory(_device, newMsaaDepthMemory, null);

            if (_framebuffer.Handle != 0 || _renderPass.Handle != 0)
                DestroyOffscreenPassResources();

            if (_gbufferFramebuffers.Length != 0 || _gbufferRenderPass.Handle != 0)
                DestroyGBufferPassResources();

            if (_pipeline.Handle != 0 || _pipelineLayout.Handle != 0 || _vsModule.Handle != 0 || _psModule.Handle != 0)
                DestroyPipelineResources();

            if (newStagingBuffer.Handle != 0)
                _vk.DestroyBuffer(_device, newStagingBuffer, null);
            if (newStagingMemory.Handle != 0)
                _vk.FreeMemory(_device, newStagingMemory, null);

            throw;
        }
    }

    private static SampleCountFlags GetMsaaSampleCount(AntiAliasingMode aaMode)
    {
        return aaMode switch
        {
            AntiAliasingMode.MSAA2x => SampleCountFlags.Count2Bit,
            AntiAliasingMode.MSAA4x => SampleCountFlags.Count4Bit,
            AntiAliasingMode.MSAA8x => SampleCountFlags.Count8Bit,
            _ => SampleCountFlags.Count1Bit
        };
    }

    public void RecordClear(CommandBuffer cmd, float r, float g, float b, float a)
    {
        if (_image.Handle == 0)
            return;

        Transition(cmd, _layout, ImageLayout.TransferDstOptimal);

        ClearColorValue clear = new(r, g, b, a);
        ImageSubresourceRange range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        _vk.CmdClearColorImage(cmd, _image, ImageLayout.TransferDstOptimal, &clear, 1, &range);

        Transition(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    public void RecordDrawScene(CommandBuffer cmd, Engine.Math.Matrix4 viewProj, float timeSeconds, MeshRenderer[]? renderers, uint frameIndex, Camera camera, Light[]? lights, Transform? gizmoTransform, TransformGizmoMode gizmoMode, int highlightedAxis)
    {
        _pendingGizmoTransform = gizmoTransform;
        _pendingGizmoMode = gizmoMode;
        _pendingGizmoAxis = highlightedAxis;
        RecordDrawScene(cmd, viewProj, timeSeconds, renderers, frameIndex, camera, lights);
        _pendingGizmoTransform = null;
        _pendingGizmoAxis = -1;
    }

    public void RecordDrawScene(CommandBuffer cmd, Engine.Math.Matrix4 viewProj, float timeSeconds, MeshRenderer[]? renderers, uint frameIndex, Camera camera, Light[]? lights)
    {
        if (_image.Handle == 0)
            return;

        EnsureShadowResources();
        EnsureSceneResources();
        EnsureShadowPipeline();
        EnsureGBufferPipeline();
        EnsurePipeline();
        if (_pipeline.Handle == 0 || _pipelineLayout.Handle == 0)
            return;

        if (_gbufferPipeline.Handle == 0 || _gbufferPipelineLayout.Handle == 0)
            return;

        uint fi = _sceneDescriptorSets.Length == 0 ? 0u : frameIndex % (uint)_sceneDescriptorSets.Length;
        uint gfi = frameIndex % (uint)FramesInFlight;

        if (_gbufferFramebuffers.Length != FramesInFlight)
            return;

        Engine.Math.Matrix4 depthBias = new Engine.Math.Matrix4(
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 0.5f, 0.5f,
            0, 0, 0, 1);

        Engine.Math.Matrix4 viewProjVk = depthBias * viewProj;
        Engine.Math.Matrix4 prevViewProjVk = _hasPrevViewProjections[(int)gfi] ? _prevViewProjections[(int)gfi] : viewProjVk;

        SceneGlobals globals = new();
        globals.ViewProjection = viewProjVk;
        globals.InvViewProjection = viewProjVk.Inverse();
        globals.PrevViewProjection = prevViewProjVk;
        globals.LightViewProjection = Engine.Math.Matrix4.Identity;
        globals.CameraPosition = camera.Position;
        globals.CameraForward = camera.Forward;
        globals.CameraRight = camera.Right;
        globals.HistoryValid = _hasPrevViewProjections[(int)gfi] ? 1.0f : 0.0f;
        globals.CameraUp = camera.Up;
        globals.CameraTanHalfFovY = (float)global::System.Math.Tan(camera.FOV * 0.5f);
        globals.CameraAspect = camera.AspectRatio;

        int lightCount = 0;
        Light[]? lightsArr = lights;
        if (lightsArr != null)
        {
            for (int i = 0; i < lightsArr.Length; i++)
            {
                Light? l = lightsArr[i];
                if (l == null)
                    continue;
                if (!l.Enabled || l.GameObject?.Active != true)
                    continue;
                lightCount++;
            }
        }

        EnsureSceneLightCapacity(lightCount);

        globals.LightCount = new Engine.Math.Vector4(lightCount, 0.0f, 0.0f, 0.0f);

        globals.ShadowParams = Engine.Math.Vector4.Zero;
        Engine.Math.Matrix4 lightViewProjVk = Engine.Math.Matrix4.Identity;
        bool hasShadowLight = false;
        Engine.Math.Vector3 shadowLightDir = new Engine.Math.Vector3(0, -1, 0);
        if (lightsArr != null)
        {
            float bestI = -1.0f;
            for (int i = 0; i < lightsArr.Length; i++)
            {
                Light? l = lightsArr[i];
                if (l == null)
                    continue;
                if (!l.Enabled || l.GameObject?.Active != true)
                    continue;
                if (!l.CastShadows)
                    continue;
                if (l.Type != LightType.Directional)
                    continue;
                float I = l.Intensity;
                if (I > bestI)
                {
                    bestI = I;
                    shadowLightDir = l.WorldDirection;
                    hasShadowLight = true;
                }
            }
        }

        if (hasShadowLight)
        {
            Engine.Math.Vector3 lightDir = shadowLightDir.Normalized();
            Engine.Math.Vector3 up = global::System.MathF.Abs(Engine.Math.Vector3.Dot(lightDir, Engine.Math.Vector3.Up)) > 0.99f ? Engine.Math.Vector3.Forward : Engine.Math.Vector3.Up;

            float nearSplit = global::System.MathF.Max(0.1f, camera.NearPlane);
            float farSplit = global::System.MathF.Min(camera.FarPlane, 120.0f);
            float tanHalfFov = global::System.MathF.Tan(camera.FOV * 0.5f);
            float aspect = camera.AspectRatio;

            Engine.Math.Vector3[] frustumCorners = new Engine.Math.Vector3[8];

            float nearHeight = tanHalfFov * nearSplit;
            float nearWidth = nearHeight * aspect;
            float farHeight = tanHalfFov * farSplit;
            float farWidth = farHeight * aspect;

            Engine.Math.Vector3 nearCenter = camera.Position + camera.Forward * nearSplit;
            Engine.Math.Vector3 farCenter = camera.Position + camera.Forward * farSplit;

            frustumCorners[0] = nearCenter + camera.Right * nearWidth + camera.Up * nearHeight;
            frustumCorners[1] = nearCenter + camera.Right * nearWidth - camera.Up * nearHeight;
            frustumCorners[2] = nearCenter - camera.Right * nearWidth + camera.Up * nearHeight;
            frustumCorners[3] = nearCenter - camera.Right * nearWidth - camera.Up * nearHeight;
            frustumCorners[4] = farCenter + camera.Right * farWidth + camera.Up * farHeight;
            frustumCorners[5] = farCenter + camera.Right * farWidth - camera.Up * farHeight;
            frustumCorners[6] = farCenter - camera.Right * farWidth + camera.Up * farHeight;
            frustumCorners[7] = farCenter - camera.Right * farWidth - camera.Up * farHeight;

            Engine.Math.Vector3 frustumCenter = Engine.Math.Vector3.Zero;
            for (int i = 0; i < 8; i++)
                frustumCenter += frustumCorners[i];
            frustumCenter /= 8.0f;

            float frustumRadius = 0.0f;
            for (int i = 0; i < 8; i++)
            {
                float d = (frustumCorners[i] - frustumCenter).Length;
                if (d > frustumRadius)
                    frustumRadius = d;
            }

            Engine.Math.Matrix4 lightView = Engine.Math.Matrix4.CreateLookAt(frustumCenter, frustumCenter + lightDir, up);

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;

            for (int i = 0; i < 8; i++)
            {
                Engine.Math.Vector4 cornerLS = lightView * new Engine.Math.Vector4(frustumCorners[i], 1.0f);
                if (cornerLS.X < minX) minX = cornerLS.X;
                if (cornerLS.X > maxX) maxX = cornerLS.X;
                if (cornerLS.Y < minY) minY = cornerLS.Y;
                if (cornerLS.Y > maxY) maxY = cornerLS.Y;
                if (cornerLS.Z < minZ) minZ = cornerLS.Z;
                if (cornerLS.Z > maxZ) maxZ = cornerLS.Z;
            }

            float orthoWidth = maxX - minX;
            float orthoHeight = maxY - minY;
            float orthoSizeBounds = global::System.MathF.Max(orthoWidth, orthoHeight);
            float orthoSizeSphere = global::System.MathF.Max(0.1f, frustumRadius * 2.0f);
            float orthoSize = global::System.MathF.Max(orthoSizeBounds, orthoSizeSphere);

            float padding = global::System.MathF.Max(orthoSize * 0.20f, 10.0f);
            orthoSize += padding * 2.0f;

            float texelSize = orthoSize / _shadowResolution;
            Engine.Math.Vector4 frustumCenterLS = lightView * new Engine.Math.Vector4(frustumCenter, 1.0f);
            float centerX = frustumCenterLS.X;
            float centerY = frustumCenterLS.Y;

            float snappedCenterX = (float)global::System.Math.Round(centerX / texelSize) * texelSize;
            float snappedCenterY = (float)global::System.Math.Round(centerY / texelSize) * texelSize;

            minX = snappedCenterX - orthoSize * 0.5f;
            maxX = snappedCenterX + orthoSize * 0.5f;
            minY = snappedCenterY - orthoSize * 0.5f;
            maxY = snappedCenterY + orthoSize * 0.5f;

            float zRange = maxZ - minZ;
            float zPadding = global::System.MathF.Max(zRange * 0.10f, 50.0f);
            float orthoNear = minZ - zPadding;
            float orthoFar = maxZ + zPadding;
            if (orthoNear >= orthoFar)
            {
                float zCenter = (minZ + maxZ) * 0.5f;
                orthoNear = zCenter - 100.0f;
                orthoFar = zCenter + 100.0f;
            }

            Engine.Math.Vector4 snappedCenter4 = lightView.Inverse() * new Engine.Math.Vector4((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f, 1.0f);
            Engine.Math.Vector3 snappedCenter = new Engine.Math.Vector3(snappedCenter4.X, snappedCenter4.Y, snappedCenter4.Z);
            lightView = Engine.Math.Matrix4.CreateLookAt(snappedCenter, snappedCenter + lightDir, up);

            Engine.Math.Matrix4 lightProj = Engine.Math.Matrix4.CreateOrthographic(orthoSize, orthoSize, orthoNear, orthoFar);
            Engine.Math.Matrix4 lightViewProj = lightProj * lightView;

            Engine.Math.Matrix4 depthBiasVk = new Engine.Math.Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0.5f,
                0, 0, 0, 1);

            lightViewProjVk = depthBiasVk * lightViewProj;
            globals.LightViewProjection = lightViewProjVk;
            globals.ShadowParams = new Engine.Math.Vector4(1.0f, 0.0015f, 0.0025f, 1.0f / _shadowResolution);
        }

        globals.SkyZenithColor = new Engine.Math.Vector3(0.07f, 0.18f, 0.55f);
        globals.SkyHorizonColor = new Engine.Math.Vector3(0.24f, 0.34f, 0.52f);
        globals.SkyGroundColor = new Engine.Math.Vector3(0.02f, 0.02f, 0.02f);
        globals.SkyExposure = 1.25f;

        if (_sceneUniformMemories.Length != 0)
        {
            void* mapped = null;
            nuint uboSize = (nuint)sizeof(SceneGlobals);
            if (_vk.MapMemory(_device, _sceneUniformMemories[fi], 0, uboSize, 0, &mapped) == Result.Success && mapped != null)
            {
                Unsafe.Copy(mapped, ref globals);
                _vk.UnmapMemory(_device, _sceneUniformMemories[fi]);
            }
        }

        if (_sceneLightMemories.Length != 0)
        {
            int outIdx = 0;
            Span<SceneLightGpu> tmp = lightCount <= 256 ? stackalloc SceneLightGpu[lightCount] : default;
            SceneLightGpu[]? managedTmp = tmp.IsEmpty && lightCount != 0 ? new SceneLightGpu[lightCount] : null;

            if (lightsArr != null)
            {
                for (int i = 0; i < lightsArr.Length; i++)
                {
                    Light? l = lightsArr[i];
                    if (l == null)
                        continue;
                    if (!l.Enabled || l.GameObject?.Active != true)
                        continue;

                    Engine.Math.Vector3 pos = l.WorldPosition;
                    Engine.Math.Vector3 dir = l.WorldDirection;

                    float type = (float)l.Type;
                    float range = l.Type == LightType.Directional ? 0.0f : global::System.MathF.Max(0.01f, l.Range);
                    float intensity = l.Intensity;
                    Engine.Math.Vector3 color = l.Color;
                    float spotCos = l.Type == LightType.Spot ? l.SpotCosAngle : -1.0f;

                    SceneLightGpu gpu = new();
                    gpu.PositionRange = new Engine.Math.Vector4(pos.X, pos.Y, pos.Z, range);
                    gpu.DirectionType = new Engine.Math.Vector4(dir.X, dir.Y, dir.Z, type);
                    gpu.ColorIntensity = new Engine.Math.Vector4(color.X, color.Y, color.Z, intensity);
                    gpu.SpotParams = new Engine.Math.Vector4(spotCos, 0.0f, 0.0f, 0.0f);

                    if (!tmp.IsEmpty)
                        tmp[outIdx] = gpu;
                    else if (managedTmp != null)
                        managedTmp[outIdx] = gpu;
                    outIdx++;
                }
            }

            nuint bytes = (nuint)(sizeof(SceneLightGpu) * lightCount);
            void* lightMapped = null;
            if (bytes != 0 && _vk.MapMemory(_device, _sceneLightMemories[fi], 0, bytes, 0, &lightMapped) == Result.Success && lightMapped != null)
            {
                if (!tmp.IsEmpty)
                {
                    fixed (SceneLightGpu* tmpPtr = tmp)
                        Unsafe.CopyBlockUnaligned(lightMapped, tmpPtr, (uint)bytes);
                }
                else if (managedTmp != null)
                {
                    fixed (SceneLightGpu* mptr = managedTmp)
                        Unsafe.CopyBlockUnaligned(lightMapped, mptr, (uint)bytes);
                }
                _vk.UnmapMemory(_device, _sceneLightMemories[fi]);
            }
        }

        if (hasShadowLight && _shadowPipeline.Handle != 0 && _shadowPipelineLayout.Handle != 0 && _shadowFramebuffer.Handle != 0 && _shadowRenderPass.Handle != 0 && _sceneDescriptorSets.Length != 0)
        {
            if (_shadowLayout != ImageLayout.ColorAttachmentOptimal)
            {
                ImageMemoryBarrier b = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = _shadowLayout == ImageLayout.ShaderReadOnlyOptimal ? AccessFlags.ShaderReadBit : 0,
                    DstAccessMask = AccessFlags.ColorAttachmentWriteBit,
                    OldLayout = _shadowLayout,
                    NewLayout = ImageLayout.ColorAttachmentOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image = _shadowImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };

                _vk.CmdPipelineBarrier(
                    cmd,
                    _shadowLayout == ImageLayout.ShaderReadOnlyOptimal ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit,
                    PipelineStageFlags.ColorAttachmentOutputBit,
                    0,
                    0,
                    null,
                    0,
                    null,
                    1,
                    &b);

                _shadowLayout = ImageLayout.ColorAttachmentOptimal;
            }

            ClearValue clearColor = new();
            clearColor.Color = new ClearColorValue(1.0f, 1.0f, 1.0f, 1.0f); // Clear to max depth (fully lit)
            RenderPassBeginInfo srp = new()
            {
                SType = StructureType.RenderPassBeginInfo,
                RenderPass = _shadowRenderPass,
                Framebuffer = _shadowFramebuffer,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_shadowResolution, _shadowResolution)),
                ClearValueCount = 1,
                PClearValues = &clearColor
            };

            _vk.CmdBeginRenderPass(cmd, &srp, SubpassContents.Inline);

            Viewport svp = new(0f, 0f, _shadowResolution, _shadowResolution, 0f, 1f);
            _vk.CmdSetViewport(cmd, 0, 1, &svp);
            Rect2D ssc = new(new Offset2D(0, 0), new Extent2D(_shadowResolution, _shadowResolution));
            _vk.CmdSetScissor(cmd, 0, 1, &ssc);

            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _shadowPipeline);
            fixed (DescriptorSet* setPtr = &_sceneDescriptorSets[(int)fi])
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _shadowPipelineLayout, 0, 1, setPtr, 0, null);

            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null || !r.Enabled || r.GameObject?.Active != true)
                        continue;
                    if (r.Transform == null)
                        continue;
                    if (r.Mesh == null)
                        continue;
                    if (!TryGetOrCreateMeshGpu(r.Mesh, out MeshGpu gpu))
                        continue;

                    VkBuffer vb = gpu.VertexBuffer;
                    ulong offset = 0;
                    _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);

                    ScenePushConstants pc = new();
                    pc.Model = r.Transform.WorldMatrix;
                    _vk.CmdPushConstants(cmd, _shadowPipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(ScenePushConstants), &pc);

                    if (gpu.HasIndexBuffer)
                    {
                        _vk.CmdBindIndexBuffer(cmd, gpu.IndexBuffer, 0, IndexType.Uint32);
                        _vk.CmdDrawIndexed(cmd, gpu.IndexCount, 1, 0, 0, 0);
                    }
                    else
                    {
                        _vk.CmdDraw(cmd, gpu.VertexCount, 1, 0, 0);
                    }
                }
            }

            _vk.CmdEndRenderPass(cmd);

            ImageMemoryBarrier b2 = new()
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ColorAttachmentOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _shadowImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            _vk.CmdPipelineBarrier(
                cmd,
                PipelineStageFlags.ColorAttachmentOutputBit,
                PipelineStageFlags.FragmentShaderBit,
                0,
                0,
                null,
                0,
                null,
                1,
                &b2);

            _shadowLayout = ImageLayout.DepthStencilReadOnlyOptimal;
        }

        ClearValue* gClears = stackalloc ClearValue[3];
        gClears[0] = new ClearValue();
        gClears[0].Color = new ClearColorValue(0, 0, 0, 0);
        gClears[1] = new ClearValue();
        gClears[1].Color = new ClearColorValue(0, 0, 0, 0);
        gClears[2] = new ClearValue();
        gClears[2].DepthStencil = new ClearDepthStencilValue(1.0f, 0);

        RenderPassBeginInfo gRp = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _gbufferRenderPass,
            Framebuffer = _gbufferFramebuffers[(int)gfi],
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_width, _height)),
            ClearValueCount = 3,
            PClearValues = gClears
        };

        _vk.CmdBeginRenderPass(cmd, &gRp, SubpassContents.Inline);

        Viewport gVp = new(0f, 0f, _width, _height, 0f, 1f);
        _vk.CmdSetViewport(cmd, 0, 1, &gVp);

        Rect2D gScissor = new(new Offset2D(0, 0), new Extent2D(_width, _height));
        _vk.CmdSetScissor(cmd, 0, 1, &gScissor);

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _gbufferPipeline);
        if (_sceneDescriptorSets.Length != 0)
        {
            fixed (DescriptorSet* setPtr = &_sceneDescriptorSets[fi])
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _gbufferPipelineLayout, 0, 1, setPtr, 0, null);
        }

        if (renderers != null)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null)
                    continue;
                if (r.Mesh == null)
                    continue;

                if (!TryGetOrCreateMeshGpu(r.Mesh, out MeshGpu gpu))
                    continue;

                VkBuffer vb = gpu.VertexBuffer;
                ulong offset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);

                ScenePushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;

                Material? mat = r.Material;
                if (mat != null)
                {
                    pc.BaseColor = mat.Color;
                    pc.Metallic = mat.Metallic;
                    pc.Specular = mat.Specular;
                    pc.Roughness = mat.Roughness;
                    pc.Emission = mat.Emission;
                    pc.UVScale = mat.UVScale;
                    pc.UVOffset = mat.UVOffset;
                }
                else
                {
                    pc.BaseColor = Engine.Math.Vector4.One;
                    pc.Metallic = 0.0f;
                    pc.Specular = 0.5f;
                    pc.Roughness = 0.6f;
                    pc.Emission = Engine.Math.Vector4.Zero;
                    pc.UVScale = Engine.Math.Vector2.One;
                    pc.UVOffset = Engine.Math.Vector2.Zero;
                }

                _vk.CmdPushConstants(cmd, _gbufferPipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ScenePushConstants), &pc);

                if (gpu.HasIndexBuffer)
                {
                    _vk.CmdBindIndexBuffer(cmd, gpu.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, gpu.IndexCount, 1, 0, 0, 0);
                }
                else
                {
                    _vk.CmdDraw(cmd, gpu.VertexCount, 1, 0, 0);
                }
            }
        }

        _vk.CmdEndRenderPass(cmd);

        {
            ImageMemoryBarrier* barriers = stackalloc ImageMemoryBarrier[3];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _gbuffer0Images[(int)gfi],
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _gbuffer1Images[(int)gfi],
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            barriers[2] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                NewLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _gbufferDepthImages[(int)gfi],
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };

            _vk.CmdPipelineBarrier(
                cmd,
                PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.LateFragmentTestsBit,
                PipelineStageFlags.FragmentShaderBit,
                0,
                0,
                null,
                0,
                null,
                3,
                barriers);
        }

        Transition(cmd, _layout, ImageLayout.ColorAttachmentOptimal);

        ClearValue* clears = stackalloc ClearValue[2];
        clears[0] = new ClearValue();
        clears[0].Color = new ClearColorValue(0.06f, 0.06f, 0.08f, 1.0f);
        clears[1] = new ClearValue();
        clears[1].DepthStencil = new ClearDepthStencilValue(1.0f, 0);

        RenderPassBeginInfo rp = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = _framebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_width, _height)),
            ClearValueCount = 2,
            PClearValues = clears
        };

        _vk.CmdBeginRenderPass(cmd, &rp, SubpassContents.Inline);

        Viewport vp = new(0f, 0f, _width, _height, 0f, 1f);
        _vk.CmdSetViewport(cmd, 0, 1, &vp);

        Rect2D scissor = new(new Offset2D(0, 0), new Extent2D(_width, _height));
        _vk.CmdSetScissor(cmd, 0, 1, &scissor);

        EnsureSkyPipeline();

        if (_sceneDescriptorSets.Length != 0)
        {
            fixed (DescriptorSet* setPtr = &_sceneDescriptorSets[fi])
            {
                if (_skyPipeline.Handle != 0 && _skyPipelineLayout.Handle != 0)
                {
                    _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _skyPipeline);
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _skyPipelineLayout, 0, 1, setPtr, 0, null);
                    _vk.CmdDraw(cmd, 3, 1, 0, 0);
                }
            }
        }

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);

        if (_sceneDescriptorSets.Length != 0)
        {
            fixed (DescriptorSet* setPtr = &_sceneDescriptorSets[fi])
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, setPtr, 0, null);
        }

        if (renderers != null)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null)
                    continue;
                if (r.Mesh == null)
                    continue;

                if (!TryGetOrCreateMeshGpu(r.Mesh, out MeshGpu gpu))
                    continue;

                VkBuffer vb = gpu.VertexBuffer;
                ulong offset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);

                ScenePushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;

                Material? mat = r.Material;
                if (mat != null)
                {
                    pc.BaseColor = mat.Color;
                    pc.Metallic = mat.Metallic;
                    pc.Specular = mat.Specular;
                    pc.Roughness = mat.Roughness;
                    pc.Emission = mat.Emission;
                    pc.UVScale = mat.UVScale;
                    pc.UVOffset = mat.UVOffset;
                }
                else
                {
                    pc.BaseColor = Engine.Math.Vector4.One;
                    pc.Metallic = 0.0f;
                    pc.Specular = 0.5f;
                    pc.Roughness = 0.6f;
                    pc.Emission = Engine.Math.Vector4.Zero;
                    pc.UVScale = Engine.Math.Vector2.One;
                    pc.UVOffset = Engine.Math.Vector2.Zero;
                }
                _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ScenePushConstants), &pc);

                if (gpu.HasIndexBuffer)
                {
                    _vk.CmdBindIndexBuffer(cmd, gpu.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, gpu.IndexCount, 1, 0, 0, 0);
                }
                else
                {
                    _vk.CmdDraw(cmd, gpu.VertexCount, 1, 0, 0);
                }
            }
        }

        if (EnableSsgi && _ssgiPipeline.Handle != 0 && _ssgiPipelineLayout.Handle != 0 && _ssgiDescriptorSets.Length == FramesInFlight && _ssgiDescriptorSets[(int)gfi].Handle != 0 && _sceneDescriptorSets.Length != 0 && _sceneDescriptorSets[fi].Handle != 0)
        {
            // Update temporal bindings (history in/out) for this gfi. We keep it per-gfi (safe with FramesInFlight=2).
            int ping = _giHistoryPing[(int)gfi] & 1;
            int historyIn = (int)gfi * 2 + ping;
            int historyOut = (int)gfi * 2 + (1 - ping);

            int depthIn = historyIn;
            int depthOut = historyOut;

            if (_giHistoryImages.Length == _giHistoryLayouts.Length && _giHistoryImages.Length != 0 && _depthHistoryImages.Length == _depthHistoryLayouts.Length && _depthHistoryImages.Length != 0)
            {
                ImageMemoryBarrier* barriers = stackalloc ImageMemoryBarrier[4];
                int barrierCount = 0;

                bool anySrcAccess = false;

                if ((uint)historyIn < (uint)_giHistoryImages.Length && _giHistoryImages[historyIn].Handle != 0)
                {
                    AccessFlags srcAccess = _giHistoryLayouts[historyIn] == ImageLayout.Undefined ? 0 : (AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    if (srcAccess != 0)
                        anySrcAccess = true;

                    barriers[barrierCount++] = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        SrcAccessMask = srcAccess,
                        DstAccessMask = AccessFlags.ShaderReadBit,
                        OldLayout = _giHistoryLayouts[historyIn],
                        NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        Image = _giHistoryImages[historyIn],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                    };

                    _giHistoryLayouts[historyIn] = ImageLayout.ShaderReadOnlyOptimal;
                }

                if ((uint)historyOut < (uint)_giHistoryImages.Length && _giHistoryImages[historyOut].Handle != 0)
                {
                    AccessFlags srcAccess = _giHistoryLayouts[historyOut] == ImageLayout.Undefined ? 0 : (AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    if (srcAccess != 0)
                        anySrcAccess = true;

                    barriers[barrierCount++] = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        SrcAccessMask = srcAccess,
                        DstAccessMask = AccessFlags.ShaderWriteBit,
                        OldLayout = _giHistoryLayouts[historyOut],
                        NewLayout = ImageLayout.General,
                        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        Image = _giHistoryImages[historyOut],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                    };

                    _giHistoryLayouts[historyOut] = ImageLayout.General;
                }

                if ((uint)depthIn < (uint)_depthHistoryImages.Length && _depthHistoryImages[depthIn].Handle != 0)
                {
                    AccessFlags srcAccess = _depthHistoryLayouts[depthIn] == ImageLayout.Undefined ? 0 : (AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    if (srcAccess != 0)
                        anySrcAccess = true;

                    barriers[barrierCount++] = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        SrcAccessMask = srcAccess,
                        DstAccessMask = AccessFlags.ShaderReadBit,
                        OldLayout = _depthHistoryLayouts[depthIn],
                        NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        Image = _depthHistoryImages[depthIn],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                    };

                    _depthHistoryLayouts[depthIn] = ImageLayout.ShaderReadOnlyOptimal;
                }

                if ((uint)depthOut < (uint)_depthHistoryImages.Length && _depthHistoryImages[depthOut].Handle != 0)
                {
                    AccessFlags srcAccess = _depthHistoryLayouts[depthOut] == ImageLayout.Undefined ? 0 : (AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                    if (srcAccess != 0)
                        anySrcAccess = true;

                    barriers[barrierCount++] = new ImageMemoryBarrier
                    {
                        SType = StructureType.ImageMemoryBarrier,
                        SrcAccessMask = srcAccess,
                        DstAccessMask = AccessFlags.ShaderWriteBit,
                        OldLayout = _depthHistoryLayouts[depthOut],
                        NewLayout = ImageLayout.General,
                        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        Image = _depthHistoryImages[depthOut],
                        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                    };

                    _depthHistoryLayouts[depthOut] = ImageLayout.General;
                }

                if (barrierCount != 0)
                {
                    _vk.CmdPipelineBarrier(
                        cmd,
                        anySrcAccess ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit,
                        PipelineStageFlags.FragmentShaderBit,
                        0,
                        0,
                        null,
                        0,
                        null,
                        (uint)barrierCount,
                        barriers);
                }
            }

            if (_giHistoryViews.Length > historyIn && _giHistoryViews.Length > historyOut)
            {
                DescriptorImageInfo hInInfo = new() { ImageView = _giHistoryViews[historyIn], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo hOutInfo = new() { ImageView = _giHistoryViews[historyOut], ImageLayout = ImageLayout.General };

                DescriptorImageInfo dInInfo = new() { ImageView = _depthHistoryViews[depthIn], ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
                DescriptorImageInfo dOutInfo = new() { ImageView = _depthHistoryViews[depthOut], ImageLayout = ImageLayout.General };

                WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[4];
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[(int)gfi], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &hInInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[(int)gfi], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &hOutInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[(int)gfi], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage, PImageInfo = &dInInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _ssgiDescriptorSets[(int)gfi], DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &dOutInfo };
                _vk.UpdateDescriptorSets(_device, 4, writes, 0, null);
            }

            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _ssgiPipeline);
            DescriptorSet* sets = stackalloc DescriptorSet[2];
            sets[0] = _sceneDescriptorSets[fi];
            sets[1] = _ssgiDescriptorSets[(int)gfi];
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _ssgiPipelineLayout, 0, 2, sets, 0, null);
            _vk.CmdDraw(cmd, 3, 1, 0, 0);

            if ((uint)historyOut < (uint)_giHistoryImages.Length && _giHistoryImages[historyOut].Handle != 0 && _giHistoryLayouts.Length == _giHistoryImages.Length && _giHistoryLayouts[historyOut] != ImageLayout.ShaderReadOnlyOptimal)
            {
                ImageMemoryBarrier b = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit,
                    OldLayout = _giHistoryLayouts[historyOut],
                    NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image = _giHistoryImages[historyOut],
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };

                _vk.CmdPipelineBarrier(
                    cmd,
                    PipelineStageFlags.FragmentShaderBit,
                    PipelineStageFlags.FragmentShaderBit,
                    0,
                    0,
                    null,
                    0,
                    null,
                    1,
                    &b);

                _giHistoryLayouts[historyOut] = ImageLayout.ShaderReadOnlyOptimal;
            }

            if ((uint)depthOut < (uint)_depthHistoryImages.Length && _depthHistoryImages[depthOut].Handle != 0 && _depthHistoryLayouts.Length == _depthHistoryImages.Length && _depthHistoryLayouts[depthOut] != ImageLayout.ShaderReadOnlyOptimal)
            {
                ImageMemoryBarrier b = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit,
                    OldLayout = _depthHistoryLayouts[depthOut],
                    NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image = _depthHistoryImages[depthOut],
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
                };

                _vk.CmdPipelineBarrier(
                    cmd,
                    PipelineStageFlags.FragmentShaderBit,
                    PipelineStageFlags.FragmentShaderBit,
                    0,
                    0,
                    null,
                    0,
                    null,
                    1,
                    &b);

                _depthHistoryLayouts[depthOut] = ImageLayout.ShaderReadOnlyOptimal;
            }
        }

        // Update per-gfi temporal state AFTER the pass.
        _prevViewProjections[(int)gfi] = viewProjVk;
        _hasPrevViewProjections[(int)gfi] = true;
        _giHistoryPing[(int)gfi] = 1 - (_giHistoryPing[(int)gfi] & 1);

        DrawGizmo(cmd, frameIndex, camera);

        _vk.CmdEndRenderPass(cmd);

        Transition(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void DrawGizmo(CommandBuffer cmd, uint frameIndex, Camera camera)
    {
        if (_pendingGizmoTransform == null)
            return;
        if (_gizmoVsSpirv == null || _gizmoPsSpirv == null)
            return;

        EnsureGizmoMeshes();
        EnsureGizmoPipeline();
        if (_gizmoPipeline.Handle == 0 || _gizmoPipelineLayout.Handle == 0)
            return;

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _gizmoPipeline);

        uint fi = _sceneDescriptorSets.Length == 0 ? 0u : frameIndex % (uint)_sceneDescriptorSets.Length;
        if (_sceneDescriptorSets.Length != 0)
        {
            fixed (DescriptorSet* setPtr = &_sceneDescriptorSets[fi])
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _gizmoPipelineLayout, 0, 1, setPtr, 0, null);
        }

        Vector3 position = _pendingGizmoTransform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);
        Engine.Math.Matrix4 scaleMatrix = Engine.Math.Matrix4.CreateScale(scale);
        Engine.Math.Matrix4 translation = Engine.Math.Matrix4.CreateTranslation(position);

        int axis = _pendingGizmoAxis;
        switch (_pendingGizmoMode)
        {
            case TransformGizmoMode.Position:
                DrawPositionGizmo(cmd, translation, scaleMatrix, axis);
                break;
            case TransformGizmoMode.Rotation:
                DrawRotationGizmo(cmd, translation, scaleMatrix, axis);
                break;
            case TransformGizmoMode.Scale:
                DrawScaleGizmo(cmd, translation, scaleMatrix, axis);
                break;
        }
    }

    private static float CalculateGizmoScale(Vector3 position, Camera camera)
    {
        float distance = Vector3.Distance(camera.Position, position);
        float tanHalfFov = MathF.Tan(camera.FOV * 0.5f);
        float scale = distance * tanHalfFov * 0.45f;
        return MathF.Max(0.01f, scale);
    }

    private void DrawPositionGizmo(CommandBuffer cmd, Engine.Math.Matrix4 translation, Engine.Math.Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoArrow == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoArrow, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationZ(-MathF.PI * 0.5f), new Engine.Math.Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoArrow, translation * scaleMatrix, new Engine.Math.Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoArrow, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationX(MathF.PI * 0.5f), new Engine.Math.Vector4(0, 0, 1, 1), selectedAxis == 2);
        DrawGizmoAxis(cmd, _gizmoCenterCube, translation * scaleMatrix, new Engine.Math.Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawRotationGizmo(CommandBuffer cmd, Engine.Math.Matrix4 translation, Engine.Math.Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoRotationArc == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoRotationArc, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationY(MathF.PI * 0.5f), new Engine.Math.Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoRotationArc, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationX(MathF.PI * 0.5f), new Engine.Math.Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoRotationArc, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationZ(MathF.PI), new Engine.Math.Vector4(0, 0, 1, 1), selectedAxis == 2);
        DrawGizmoAxis(cmd, _gizmoCenterCube, translation * scaleMatrix, new Engine.Math.Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawScaleGizmo(CommandBuffer cmd, Engine.Math.Matrix4 translation, Engine.Math.Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoScaleLine == null || _gizmoScaleHandle == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoScaleLine, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationZ(-MathF.PI * 0.5f), new Engine.Math.Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoScaleLine, translation * scaleMatrix, new Engine.Math.Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoScaleLine, translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationX(MathF.PI * 0.5f), new Engine.Math.Vector4(0, 0, 1, 1), selectedAxis == 2);

        Engine.Math.Matrix4 xHandle = translation * scaleMatrix * Engine.Math.Matrix4.CreateTranslation(new Vector3(0.8f, 0, 0));
        Engine.Math.Matrix4 yHandle = translation * scaleMatrix * Engine.Math.Matrix4.CreateTranslation(new Vector3(0, 0.8f, 0));
        Engine.Math.Matrix4 zHandle = translation * scaleMatrix * Engine.Math.Matrix4.CreateRotationX(MathF.PI * 0.5f) * Engine.Math.Matrix4.CreateTranslation(new Vector3(0, 0.8f, 0));

        DrawGizmoAxis(cmd, _gizmoScaleHandle, xHandle, new Engine.Math.Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoScaleHandle, yHandle, new Engine.Math.Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoScaleHandle, zHandle, new Engine.Math.Vector4(0, 0, 1, 1), selectedAxis == 2);

        DrawGizmoAxis(cmd, _gizmoCenterCube, translation * scaleMatrix, new Engine.Math.Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawGizmoAxis(CommandBuffer cmd, MeshGpu gpu, Engine.Math.Matrix4 model, Engine.Math.Vector4 color, bool selected)
    {
        VkBuffer vb = gpu.VertexBuffer;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);

        float brightness = selected ? 0.4f : 1.0f;
        float alpha = selected ? 0.5f : 1.0f;

        GizmoPushConstants pc = new();
        pc.Model = model;
        pc.Color = new Engine.Math.Vector4(color.X * brightness, color.Y * brightness, color.Z * brightness, alpha);
        _vk.CmdPushConstants(cmd, _gizmoPipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GizmoPushConstants), &pc);

        if (gpu.HasIndexBuffer)
        {
            _vk.CmdBindIndexBuffer(cmd, gpu.IndexBuffer, 0, IndexType.Uint32);
            _vk.CmdDrawIndexed(cmd, gpu.IndexCount, 1, 0, 0, 0);
        }
        else
        {
            _vk.CmdDraw(cmd, gpu.VertexCount, 1, 0, 0);
        }
    }

    private void EnsureGizmoMeshes()
    {
        if (_gizmoArrow != null && _gizmoRotationArc != null && _gizmoScaleHandle != null && _gizmoScaleLine != null && _gizmoCenterCube != null)
            return;

        _gizmoArrow = CreateGizmoArrowMesh();
        _gizmoRotationArc = CreateGizmoRotationArcMesh();
        _gizmoScaleHandle = CreateGizmoScaleHandleMesh();
        _gizmoScaleLine = CreateGizmoScaleLineMesh();
        _gizmoCenterCube = CreateGizmoCenterCubeMesh();
    }

    private MeshGpu CreateGizmoArrowMesh()
    {
        const float arrowLength = 0.8f;
        const float arrowHeadSize = 0.15f;

        var vertices = new List<float>();
        var indices = new List<uint>();

        float shaftLength = arrowLength - arrowHeadSize;
        float shaftRadius = 0.02f;
        int segments = 8;

        for (int i = 0; i < segments; i++)
        {
            float a1 = (float)i / segments * 2.0f * MathF.PI;
            float a2 = (float)(i + 1) / segments * 2.0f * MathF.PI;

            float x1 = MathF.Cos(a1) * shaftRadius;
            float z1 = MathF.Sin(a1) * shaftRadius;
            float x2 = MathF.Cos(a2) * shaftRadius;
            float z2 = MathF.Sin(a2) * shaftRadius;

            uint baseIndex = (uint)(vertices.Count / 8);

            vertices.AddRange(new float[] { x1, 0, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, 0, z2, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x1, shaftLength, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, shaftLength, z2, 0, 1, 0, 0, 0 });

            indices.AddRange(new uint[] { baseIndex, baseIndex + 2, baseIndex + 1, baseIndex + 1, baseIndex + 2, baseIndex + 3 });
        }

        float headBaseY = shaftLength;
        float headTopY = arrowLength;
        float headBaseRadius = 0.05f;
        for (int i = 0; i < segments; i++)
        {
            float a1 = (float)i / segments * 2.0f * MathF.PI;
            float a2 = (float)(i + 1) / segments * 2.0f * MathF.PI;

            float x1 = MathF.Cos(a1) * headBaseRadius;
            float z1 = MathF.Sin(a1) * headBaseRadius;
            float x2 = MathF.Cos(a2) * headBaseRadius;
            float z2 = MathF.Sin(a2) * headBaseRadius;

            uint baseIndex = (uint)(vertices.Count / 8);
            vertices.AddRange(new float[] { x1, headBaseY, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, headBaseY, z2, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { 0, headTopY, 0, 0, 1, 0, 0, 0 });

            indices.AddRange(new uint[] { baseIndex, baseIndex + 1, baseIndex + 2 });
        }

        return CreateMeshGpu(vertices.ToArray(), indices.ToArray(), strideFloats: 8);
    }

    private MeshGpu CreateGizmoRotationArcMesh()
    {
        const float radius = 0.7f;
        const float thickness = 0.18f;
        const int segments = 64;

        var vertices = new List<float>();
        var indices = new List<uint>();

        for (int i = 0; i <= segments; i++)
        {
            float a = (float)i / segments * MathF.PI * 2.0f;
            float na = (float)(i + 1) / segments * MathF.PI * 2.0f;

            float x1 = MathF.Cos(a) * radius;
            float y1 = MathF.Sin(a) * radius;
            float x2 = MathF.Cos(na) * radius;
            float y2 = MathF.Sin(na) * radius;

            Vector3 dir1 = new Vector3(x1, y1, 0).Normalized();
            Vector3 dir2 = new Vector3(x2, y2, 0).Normalized();
            Vector3 perp1 = new Vector3(-dir1.Y, dir1.X, 0) * thickness;
            Vector3 perp2 = new Vector3(-dir2.Y, dir2.X, 0) * thickness;

            uint baseIndex = (uint)(vertices.Count / 8);
            vertices.AddRange(new float[] { x1 + perp1.X, y1 + perp1.Y, 0, 0, 0, 1, 0, 0 });
            vertices.AddRange(new float[] { x1 - perp1.X, y1 - perp1.Y, 0, 0, 0, 1, 0, 0 });
            vertices.AddRange(new float[] { x2 + perp2.X, y2 + perp2.Y, 0, 0, 0, 1, 0, 0 });
            vertices.AddRange(new float[] { x2 - perp2.X, y2 - perp2.Y, 0, 0, 0, 1, 0, 0 });

            if (i < segments)
                indices.AddRange(new uint[] { baseIndex, baseIndex + 2, baseIndex + 1, baseIndex + 1, baseIndex + 2, baseIndex + 3 });
        }

        return CreateMeshGpu(vertices.ToArray(), indices.ToArray(), strideFloats: 8);
    }

    private MeshGpu CreateGizmoScaleHandleMesh()
    {
        float size = 0.1f;
        float[] v = new float[]
        {
            -size, -size, -size, 0, 0, -1, 0, 0,
            size, -size, -size, 0, 0, -1, 0, 0,
            size, size, -size, 0, 0, -1, 0, 0,
            -size, size, -size, 0, 0, -1, 0, 0,
            -size, -size, size, 0, 0, 1, 0, 0,
            size, -size, size, 0, 0, 1, 0, 0,
            size, size, size, 0, 0, 1, 0, 0,
            -size, size, size, 0, 0, 1, 0, 0
        };

        uint[] idx = new uint[]
        {
            0, 1, 2, 2, 3, 0,
            4, 5, 6, 6, 7, 4,
            0, 1, 5, 5, 4, 0,
            2, 3, 7, 7, 6, 2,
            0, 3, 7, 7, 4, 0,
            1, 2, 6, 6, 5, 1
        };

        return CreateMeshGpu(v, idx, strideFloats: 8);
    }

    private MeshGpu CreateGizmoScaleLineMesh()
    {
        const float arrowLength = 0.8f;

        var vertices = new List<float>();
        var indices = new List<uint>();

        float thickness = 0.015f;
        int segments = 8;

        for (int i = 0; i < segments; i++)
        {
            float a1 = (float)i / segments * 2.0f * MathF.PI;
            float a2 = (float)(i + 1) / segments * 2.0f * MathF.PI;

            float x1 = MathF.Cos(a1) * thickness;
            float z1 = MathF.Sin(a1) * thickness;
            float x2 = MathF.Cos(a2) * thickness;
            float z2 = MathF.Sin(a2) * thickness;

            uint baseIndex = (uint)(vertices.Count / 8);
            vertices.AddRange(new float[] { x1, 0, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, 0, z2, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x1, arrowLength, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, arrowLength, z2, 0, 1, 0, 0, 0 });

            indices.AddRange(new uint[] { baseIndex, baseIndex + 2, baseIndex + 1, baseIndex + 1, baseIndex + 2, baseIndex + 3 });
        }

        return CreateMeshGpu(vertices.ToArray(), indices.ToArray(), strideFloats: 8);
    }

    private MeshGpu CreateGizmoCenterCubeMesh()
    {
        float size = 0.08f;
        float[] v = new float[]
        {
            -size, -size, -size, 0, 0, -1, 0, 0,
            size, -size, -size, 0, 0, -1, 0, 0,
            size, size, -size, 0, 0, -1, 0, 0,
            -size, size, -size, 0, 0, -1, 0, 0,
            -size, -size, size, 0, 0, 1, 0, 0,
            size, -size, size, 0, 0, 1, 0, 0,
            size, size, size, 0, 0, 1, 0, 0,
            -size, size, size, 0, 0, 1, 0, 0
        };

        uint[] idx = new uint[]
        {
            0, 1, 2, 2, 3, 0,
            4, 5, 6, 6, 7, 4,
            0, 1, 5, 5, 4, 0,
            2, 3, 7, 7, 6, 2,
            0, 3, 7, 7, 4, 0,
            1, 2, 6, 6, 5, 1
        };

        return CreateMeshGpu(v, idx, strideFloats: 8);
    }

    private MeshGpu CreateMeshGpu(float[] v, uint[] idx, int strideFloats)
    {
        uint vertexCount = (uint)(v.Length / strideFloats);
        nuint vbSize = (nuint)(v.Length * sizeof(float));
        VkBuffer vb;
        DeviceMemory vbMem;
        CreateBuffer(vbSize, BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out vb, out vbMem);

        void* mapped = null;
        if (_vk.MapMemory(_device, vbMem, 0, vbSize, 0, &mapped) != Result.Success || mapped == null)
            throw new InvalidOperationException("Failed to map gizmo vertex buffer.");
        fixed (float* src = v)
            System.Buffer.MemoryCopy(src, mapped, (long)vbSize, (long)vbSize);
        _vk.UnmapMemory(_device, vbMem);

        VkBuffer ib = default;
        DeviceMemory ibMem = default;
        uint indexCount = (uint)idx.Length;
        bool hasIndex = idx.Length > 0;
        if (hasIndex)
        {
            nuint ibSize = (nuint)(idx.Length * sizeof(uint));
            CreateBuffer(ibSize, BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out ib, out ibMem);
            mapped = null;
            if (_vk.MapMemory(_device, ibMem, 0, ibSize, 0, &mapped) != Result.Success || mapped == null)
                throw new InvalidOperationException("Failed to map gizmo index buffer.");
            fixed (uint* src = idx)
                System.Buffer.MemoryCopy(src, mapped, (long)ibSize, (long)ibSize);
            _vk.UnmapMemory(_device, ibMem);
        }

        return new MeshGpu
        {
            VertexBuffer = vb,
            VertexMemory = vbMem,
            IndexBuffer = ib,
            IndexMemory = ibMem,
            VertexCount = vertexCount,
            IndexCount = indexCount,
            VertexStrideFloats = (uint)strideFloats,
            HasIndexBuffer = hasIndex
        };
    }

    private void EnsureGizmoPipeline()
    {
        if (_renderPass.Handle == 0 || _framebuffer.Handle == 0)
            return;
        if (_sceneSetLayout.Handle == 0)
            return;
        if (_gizmoVsSpirv == null || _gizmoPsSpirv == null)
            return;
        if (!_gizmoPipelineDirty && _gizmoPipelineFailed)
            return;
        if ((_gizmoVsSpirv.Length & 3) != 0 || (_gizmoPsSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        DestroyGizmoPipelineResourcesOnly();

        uint[] vsWords = new uint[_gizmoVsSpirv.Length / 4];
        uint[] psWords = new uint[_gizmoPsSpirv.Length / 4];
        System.Buffer.BlockCopy(_gizmoVsSpirv, 0, vsWords, 0, _gizmoVsSpirv.Length);
        System.Buffer.BlockCopy(_gizmoPsSpirv, 0, psWords, 0, _gizmoPsSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_gizmoVsSpirv.Length, PCode = vsPtr };
            ShaderModuleCreateInfo psInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_gizmoPsSpirv.Length, PCode = psPtr };
            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _gizmoVsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Gizmo VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _gizmoPsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Gizmo PS) failed.");
        }

        PushConstantRange pushRange = new()
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(GizmoPushConstants)
        };

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[1];
        setLayouts[0] = _sceneSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _gizmoPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout(gizmo) failed.");

        byte* entry = (byte*)SilkMarshal.StringToPtr("GizmoVS");
        byte* entry2 = (byte*)SilkMarshal.StringToPtr("GizmoPS");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _gizmoVsModule, PName = entry };
        stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _gizmoPsModule, PName = entry2 };

        VertexInputBindingDescription binding = new(0, 8 * sizeof(float), VertexInputRate.Vertex);
        VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[2];
        attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);

        PipelineVertexInputStateCreateInfo vertexInput = new()
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 1,
            PVertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 2,
            PVertexAttributeDescriptions = attrs
        };

        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
        PipelineViewportStateCreateInfo vp = new() { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };

        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new() { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = _msaaSamples };

        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = false,
            DepthWriteEnable = false,
            DepthCompareOp = CompareOp.Always
        };

        PipelineColorBlendAttachmentState blendAtt = new()
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = true,
            SrcColorBlendFactor = BlendFactor.SrcAlpha,
            DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
            ColorBlendOp = BlendOp.Add,
            SrcAlphaBlendFactor = BlendFactor.One,
            DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha,
            AlphaBlendOp = BlendOp.Add
        };

        PipelineColorBlendStateCreateInfo blend = new() { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &blendAtt };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;
        PipelineDynamicStateCreateInfo dyn = new() { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynStates };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _gizmoPipelineLayout,
            RenderPass = _renderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _gizmoPipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (gizmo pipeline). Skipping gizmo draw.");
            DestroyGizmoPipelineResourcesOnly();
            SilkMarshal.Free((nint)entry);
            SilkMarshal.Free((nint)entry2);
            _gizmoPipelineDirty = false;
            _gizmoPipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entry);
        SilkMarshal.Free((nint)entry2);
        _gizmoPipelineDirty = false;
    }

    private void DestroyGizmoPipelineResourcesOnly()
    {
        if (_gizmoPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _gizmoPipeline, null);
            _gizmoPipeline = default;
        }

        if (_gizmoPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _gizmoPipelineLayout, null);
            _gizmoPipelineLayout = default;
        }

        if (_gizmoVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gizmoVsModule, null);
            _gizmoVsModule = default;
        }

        if (_gizmoPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gizmoPsModule, null);
            _gizmoPsModule = default;
        }
    }

    private bool TryGetOrCreateMeshGpu(Mesh mesh, out MeshGpu gpu)
    {
        if (_meshCache.TryGetValue(mesh, out gpu!))
            return true;

        float[] v = mesh.GetVertexData();
        uint[]? idx = mesh.GetIndexData();
        int strideFloats = mesh.GetVertexStride();

        if (strideFloats < 6)
        {
            gpu = null!;
            return false;
        }

        if (strideFloats != SceneVertexStrideFloats)
        {
            int srcVertexCount = v.Length / strideFloats;
            float[] expanded = new float[srcVertexCount * SceneVertexStrideFloats];

            for (int vi = 0; vi < srcVertexCount; vi++)
            {
                int src = vi * strideFloats;
                int dst = vi * SceneVertexStrideFloats;

                expanded[dst + 0] = v[src + 0];
                expanded[dst + 1] = v[src + 1];
                expanded[dst + 2] = v[src + 2];

                expanded[dst + 3] = (src + 3) < v.Length ? v[src + 3] : 0.0f;
                expanded[dst + 4] = (src + 4) < v.Length ? v[src + 4] : 1.0f;
                expanded[dst + 5] = (src + 5) < v.Length ? v[src + 5] : 0.0f;

                if (strideFloats >= 8)
                {
                    expanded[dst + 6] = v[src + 6];
                    expanded[dst + 7] = v[src + 7];
                }
                else
                {
                    expanded[dst + 6] = 0.0f;
                    expanded[dst + 7] = 0.0f;
                }

                expanded[dst + 8] = 1.0f;
                expanded[dst + 9] = 0.0f;
                expanded[dst + 10] = 0.0f;
                expanded[dst + 11] = 1.0f;
            }

            v = expanded;
            strideFloats = SceneVertexStrideFloats;
        }

        uint vertexCount = (uint)(v.Length / strideFloats);
        nuint vbSize = (nuint)(v.Length * sizeof(float));

        VkBuffer vb;
        DeviceMemory vbMem;
        CreateBuffer(vbSize, BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out vb, out vbMem);

        void* mapped = null;
        if (_vk.MapMemory(_device, vbMem, 0, vbSize, 0, &mapped) != Result.Success || mapped == null)
        {
            _vk.DestroyBuffer(_device, vb, null);
            _vk.FreeMemory(_device, vbMem, null);
            gpu = null!;
            return false;
        }

        fixed (float* src = v)
            System.Buffer.MemoryCopy(src, mapped, (long)vbSize, (long)vbSize);
        _vk.UnmapMemory(_device, vbMem);

        VkBuffer ib = default;
        DeviceMemory ibMem = default;
        uint indexCount = 0;
        bool hasIndex = idx != null && idx.Length > 0;

        if (hasIndex)
        {
            indexCount = (uint)idx!.Length;
            nuint ibSize = (nuint)(idx.Length * sizeof(uint));
            CreateBuffer(ibSize, BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out ib, out ibMem);

            mapped = null;
            if (_vk.MapMemory(_device, ibMem, 0, ibSize, 0, &mapped) != Result.Success || mapped == null)
            {
                _vk.DestroyBuffer(_device, vb, null);
                _vk.FreeMemory(_device, vbMem, null);
                _vk.DestroyBuffer(_device, ib, null);
                _vk.FreeMemory(_device, ibMem, null);
                gpu = null!;
                return false;
            }

            fixed (uint* src = idx)
                System.Buffer.MemoryCopy(src, mapped, (long)ibSize, (long)ibSize);
            _vk.UnmapMemory(_device, ibMem);
        }

        gpu = new MeshGpu
        {
            VertexBuffer = vb,
            VertexMemory = vbMem,
            IndexBuffer = ib,
            IndexMemory = ibMem,
            VertexCount = vertexCount,
            IndexCount = indexCount,
            VertexStrideFloats = (uint)strideFloats,
            HasIndexBuffer = hasIndex
        };

        _meshCache.Add(mesh, gpu);
        return true;
    }

    public void RecordTestPattern(CommandBuffer cmd, float timeSeconds)
    {
        if (_image.Handle == 0 || _stagingBuffer.Handle == 0 || _stagingMemory.Handle == 0)
            return;

        uint w = _width;
        uint h = _height;
        if (w == 0 || h == 0)
            return;

        int pixelCount = checked((int)(w * h));
        int byteCount = checked(pixelCount * 4);

        byte[] pixels = new byte[byteCount];

        float t = (MathF.Sin(timeSeconds * 1.2f) * 0.5f + 0.5f);
        byte tb = (byte)(t * 255.0f);

        for (uint y = 0; y < h; y++)
        {
            for (uint x = 0; x < w; x++)
            {
                int idx = checked((int)((y * w + x) * 4));
                byte r = (byte)((x * 255) / Engine.Math.Math.Max(1u, (w - 1)));
                byte g = (byte)((y * 255) / Engine.Math.Math.Max(1u, (h - 1)));
                byte b = (byte)(tb);
                pixels[idx + 0] = r;
                pixels[idx + 1] = g;
                pixels[idx + 2] = b;
                pixels[idx + 3] = 255;
            }
        }

        void* mapped = null;
        Result mapRes = _vk.MapMemory(_device, _stagingMemory, 0, _stagingSize, 0, &mapped);
        if (mapRes != Result.Success || mapped == null)
            return;

        Marshal.Copy(pixels, 0, (nint)mapped, byteCount);
        _vk.UnmapMemory(_device, _stagingMemory);

        Transition(cmd, _layout, ImageLayout.TransferDstOptimal);

        BufferImageCopy region = new()
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            ImageExtent = new Extent3D(w, h, 1)
        };

        _vk.CmdCopyBufferToImage(cmd, _stagingBuffer, _image, ImageLayout.TransferDstOptimal, 1, &region);

        Transition(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void Transition(CommandBuffer cmd, ImageLayout oldLayout, ImageLayout newLayout)
    {
        if (oldLayout == newLayout)
            return;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        PipelineStageFlags srcStage;
        PipelineStageFlags dstStage;

        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.TopOfPipeBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.TopOfPipeBit;
            dstStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.TransferDstOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
            dstStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.TransferBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.ColorAttachmentOutputBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }
        else
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = 0;
            srcStage = PipelineStageFlags.AllCommandsBit;
            dstStage = PipelineStageFlags.AllCommandsBit;
        }

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _layout = newLayout;
    }

    private void CreateOffscreenPass(ImageView colorView, ImageView depthView, ImageView msaaColorView, ImageView msaaDepthView, uint width, uint height, SampleCountFlags samples)
    {
        DestroyOffscreenPassResources();

        bool msaaEnabled = samples != SampleCountFlags.Count1Bit;
        int attachmentCount = msaaEnabled ? 3 : 2;

        AttachmentDescription* attachments = stackalloc AttachmentDescription[3];

        if (msaaEnabled)
        {
            attachments[0] = new AttachmentDescription
            {
                Format = _format,
                Samples = samples,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.DontCare,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.ColorAttachmentOptimal
            };

            attachments[1] = new AttachmentDescription
            {
                Format = _format,
                Samples = SampleCountFlags.Count1Bit,
                LoadOp = AttachmentLoadOp.DontCare,
                StoreOp = AttachmentStoreOp.Store,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.ColorAttachmentOptimal
            };

            attachments[2] = new AttachmentDescription
            {
                Format = _depthFormat,
                Samples = samples,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.DontCare,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
            };
        }
        else
        {
            attachments[0] = new AttachmentDescription
            {
                Format = _format,
                Samples = SampleCountFlags.Count1Bit,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.ColorAttachmentOptimal
            };

            attachments[1] = new AttachmentDescription
            {
                Format = _depthFormat,
                Samples = SampleCountFlags.Count1Bit,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.DontCare,
                StencilLoadOp = AttachmentLoadOp.DontCare,
                StencilStoreOp = AttachmentStoreOp.DontCare,
                InitialLayout = ImageLayout.Undefined,
                FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
            };
        }

        AttachmentReference colorRef;
        AttachmentReference depthRef;
        AttachmentReference resolveRef = default;

        if (msaaEnabled)
        {
            colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
            resolveRef = new AttachmentReference(1, ImageLayout.ColorAttachmentOptimal);
            depthRef = new AttachmentReference(2, ImageLayout.DepthStencilAttachmentOptimal);
        }
        else
        {
            colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
            depthRef = new AttachmentReference(1, ImageLayout.DepthStencilAttachmentOptimal);
        }

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef
        };

        if (msaaEnabled)
            subpass.PResolveAttachments = &resolveRef;

        subpass.PDepthStencilAttachment = &depthRef;

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = 0,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit
        };

        RenderPassCreateInfo rpInfo = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = (uint)attachmentCount,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rpInfo, null, out _renderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass failed.");

        FramebufferCreateInfo fbInfo = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = (uint)attachmentCount,
            Width = width,
            Height = height,
            Layers = 1
        };

        ImageView* views = stackalloc ImageView[3];
        if (msaaEnabled)
        {
            views[0] = msaaColorView;
            views[1] = colorView;
            views[2] = msaaDepthView;
        }
        else
        {
            views[0] = colorView;
            views[1] = depthView;
        }
        fbInfo.PAttachments = views;

        if (_vk.CreateFramebuffer(_device, &fbInfo, null, out _framebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer failed.");

        _pipelineDirty = true;
        _skyPipelineDirty = true;
        _gizmoPipelineDirty = true;
    }

    private void CreateGBufferPass(ImageView[] g0Views, ImageView[] g1Views, ImageView[] depthViews, uint width, uint height)
    {
        DestroyGBufferPassResources();

        AttachmentDescription* attachments = stackalloc AttachmentDescription[3];
        attachments[0] = new AttachmentDescription
        {
            Format = _gbuffer0Format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        attachments[1] = new AttachmentDescription
        {
            Format = _gbuffer1Format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        attachments[2] = new AttachmentDescription
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        AttachmentReference* colorRefs = stackalloc AttachmentReference[2];
        colorRefs[0] = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        colorRefs[1] = new AttachmentReference(1, ImageLayout.ColorAttachmentOptimal);
        AttachmentReference depthRef = new AttachmentReference(2, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 2,
            PColorAttachments = colorRefs,
            PDepthStencilAttachment = &depthRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = 0,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit
        };

        RenderPassCreateInfo rpInfo = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 3,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rpInfo, null, out _gbufferRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass (gbuffer) failed.");

        _gbufferFramebuffers = new Framebuffer[FramesInFlight];
        for (int i = 0; i < FramesInFlight; i++)
        {
            ImageView* views = stackalloc ImageView[3];
            views[0] = g0Views[i];
            views[1] = g1Views[i];
            views[2] = depthViews[i];

            FramebufferCreateInfo fbInfo = new()
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _gbufferRenderPass,
                AttachmentCount = 3,
                PAttachments = views,
                Width = width,
                Height = height,
                Layers = 1
            };

            if (_vk.CreateFramebuffer(_device, &fbInfo, null, out _gbufferFramebuffers[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFramebuffer (gbuffer) failed.");
        }

        _gbufferPipelineDirty = true;
    }

    private void DestroyGBufferPassResources()
    {
        if (_gbufferFramebuffers.Length != 0)
        {
            for (int i = 0; i < _gbufferFramebuffers.Length; i++)
            {
                if (_gbufferFramebuffers[i].Handle != 0)
                    _vk.DestroyFramebuffer(_device, _gbufferFramebuffers[i], null);
            }
            _gbufferFramebuffers = Array.Empty<Framebuffer>();
        }

        if (_gbufferRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _gbufferRenderPass, null);
            _gbufferRenderPass = default;
        }
    }

    private void DestroyGBufferPipelineResources()
    {
        if (_gbufferPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _gbufferPipeline, null);
            _gbufferPipeline = default;
        }

        if (_gbufferPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _gbufferPipelineLayout, null);
            _gbufferPipelineLayout = default;
        }

        if (_gbufferVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gbufferVsModule, null);
            _gbufferVsModule = default;
        }

        if (_gbufferPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _gbufferPsModule, null);
            _gbufferPsModule = default;
        }
    }

    private void EnsureGBufferPipeline()
    {
        if (_gbufferRenderPass.Handle == 0 || _gbufferFramebuffers.Length == 0)
            return;

        if (_sceneSetLayout.Handle == 0)
            return;

        if (_gbufferVsSpirv == null || _gbufferPsSpirv == null)
            return;

        if (!_gbufferPipelineDirty && _gbufferPipelineFailed)
            return;

        DestroyGBufferPipelineResources();

        if ((_gbufferVsSpirv.Length & 3) != 0 || (_gbufferPsSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        uint[] vsWords = new uint[_gbufferVsSpirv.Length / 4];
        uint[] psWords = new uint[_gbufferPsSpirv.Length / 4];
        System.Buffer.BlockCopy(_gbufferVsSpirv, 0, vsWords, 0, _gbufferVsSpirv.Length);
        System.Buffer.BlockCopy(_gbufferPsSpirv, 0, psWords, 0, _gbufferPsSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_gbufferVsSpirv.Length, PCode = vsPtr };
            ShaderModuleCreateInfo psInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_gbufferPsSpirv.Length, PCode = psPtr };
            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _gbufferVsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(GBuffer VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _gbufferPsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(GBuffer PS) failed.");
        }

        PushConstantRange pushRange = new()
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(ScenePushConstants)
        };

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[1];
        setLayouts[0] = _sceneSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _gbufferPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout (gbuffer) failed.");

        byte* entryVs = (byte*)SilkMarshal.StringToPtr("VSMain");
        byte* entryPs = (byte*)SilkMarshal.StringToPtr("GBufferPS");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _gbufferVsModule, PName = entryVs };
        stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _gbufferPsModule, PName = entryPs };

        VertexInputBindingDescription binding = new(0, SceneVertexStrideFloats * sizeof(float), VertexInputRate.Vertex);
        VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[4];
        attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
        attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
        attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

        PipelineVertexInputStateCreateInfo vertexInput = new()
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 1,
            PVertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 4,
            PVertexAttributeDescriptions = attrs
        };

        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
        PipelineViewportStateCreateInfo vp = new() { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new() { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = SampleCountFlags.Count1Bit };
        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = true,
            DepthWriteEnable = true,
            DepthCompareOp = CompareOp.LessOrEqual
        };

        PipelineColorBlendAttachmentState* blendAtt = stackalloc PipelineColorBlendAttachmentState[2];
        blendAtt[0] = new PipelineColorBlendAttachmentState
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = false
        };
        blendAtt[1] = blendAtt[0];

        PipelineColorBlendStateCreateInfo blend = new()
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = 2,
            PAttachments = blendAtt
        };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;
        PipelineDynamicStateCreateInfo dyn = new() { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynStates };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _gbufferPipelineLayout,
            RenderPass = _gbufferRenderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _gbufferPipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (gbuffer pipeline). Skipping gbuffer draw.");
            DestroyGBufferPipelineResources();
            SilkMarshal.Free((nint)entryVs);
            SilkMarshal.Free((nint)entryPs);
            _gbufferPipelineDirty = false;
            _gbufferPipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entryVs);
        SilkMarshal.Free((nint)entryPs);

        _gbufferPipelineDirty = false;
    }

    private void DestroySsgiPipelineResources()
    {
        if (_ssgiPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _ssgiPipeline, null);
            _ssgiPipeline = default;
        }

        if (_ssgiPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _ssgiPipelineLayout, null);
            _ssgiPipelineLayout = default;
        }

        if (_ssgiVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _ssgiVsModule, null);
            _ssgiVsModule = default;
        }

        if (_ssgiPsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _ssgiPsModule, null);
            _ssgiPsModule = default;
        }
    }

    private void EnsureSsgiPipeline()
    {
        if (_renderPass.Handle == 0 || _framebuffer.Handle == 0)
            return;
        if (_sceneSetLayout.Handle == 0)
            return;
        if (_ssgiSetLayout.Handle == 0)
            return;
        if (_ssgiVsSpirv == null || _ssgiPsSpirv == null)
            return;
        if (!_ssgiPipelineDirty && _ssgiPipelineFailed)
            return;

        DestroySsgiPipelineResources();

        if ((_ssgiVsSpirv.Length & 3) != 0 || (_ssgiPsSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        uint[] vsWords = new uint[_ssgiVsSpirv.Length / 4];
        uint[] psWords = new uint[_ssgiPsSpirv.Length / 4];
        System.Buffer.BlockCopy(_ssgiVsSpirv, 0, vsWords, 0, _ssgiVsSpirv.Length);
        System.Buffer.BlockCopy(_ssgiPsSpirv, 0, psWords, 0, _ssgiPsSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_ssgiVsSpirv.Length, PCode = vsPtr };
            ShaderModuleCreateInfo psInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_ssgiPsSpirv.Length, PCode = psPtr };
            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _ssgiVsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(SSGI VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _ssgiPsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(SSGI PS) failed.");
        }

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[2];
        setLayouts[0] = _sceneSetLayout;
        setLayouts[1] = _ssgiSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 2,
            PSetLayouts = setLayouts
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _ssgiPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout (ssgi) failed.");

        byte* entryVs = (byte*)SilkMarshal.StringToPtr("SSGIVS");
        byte* entryPs = (byte*)SilkMarshal.StringToPtr("SSGIPS");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _ssgiVsModule, PName = entryVs };
        stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _ssgiPsModule, PName = entryPs };

        PipelineVertexInputStateCreateInfo vertexInput = new() { SType = StructureType.PipelineVertexInputStateCreateInfo };
        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
        PipelineViewportStateCreateInfo vp = new() { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };

        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new() { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = _msaaSamples };

        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = false,
            DepthWriteEnable = false,
            DepthCompareOp = CompareOp.Always
        };

        PipelineColorBlendAttachmentState blendAtt = new()
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = true,
            SrcColorBlendFactor = BlendFactor.One,
            DstColorBlendFactor = BlendFactor.One,
            ColorBlendOp = BlendOp.Add,
            SrcAlphaBlendFactor = BlendFactor.One,
            DstAlphaBlendFactor = BlendFactor.One,
            AlphaBlendOp = BlendOp.Add
        };

        PipelineColorBlendStateCreateInfo blend = new() { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &blendAtt };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;
        PipelineDynamicStateCreateInfo dyn = new() { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynStates };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _ssgiPipelineLayout,
            RenderPass = _renderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _ssgiPipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (ssgi pipeline). Skipping ssgi draw.");
            DestroySsgiPipelineResources();
            SilkMarshal.Free((nint)entryVs);
            SilkMarshal.Free((nint)entryPs);
            _ssgiPipelineDirty = false;
            _ssgiPipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entryVs);
        SilkMarshal.Free((nint)entryPs);

        _ssgiPipelineDirty = false;
    }

    private void EnsureSkyPipeline()
    {
        if (_renderPass.Handle == 0 || _framebuffer.Handle == 0)
            return;
        if (_sceneSetLayout.Handle == 0)
            return;
        if (_skyVsSpirv == null || _skyPsSpirv == null)
            return;
        if (!_skyPipelineDirty && _skyPipelineFailed)
            return;

        DestroySkyResources();

        if ((_skyVsSpirv.Length & 3) != 0 || (_skyPsSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        uint[] vsWords = new uint[_skyVsSpirv.Length / 4];
        uint[] psWords = new uint[_skyPsSpirv.Length / 4];
        System.Buffer.BlockCopy(_skyVsSpirv, 0, vsWords, 0, _skyVsSpirv.Length);
        System.Buffer.BlockCopy(_skyPsSpirv, 0, psWords, 0, _skyPsSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_skyVsSpirv.Length, PCode = vsPtr };
            ShaderModuleCreateInfo psInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)_skyPsSpirv.Length, PCode = psPtr };
            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _skyVsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Sky VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _skyPsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(Sky PS) failed.");
        }

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[1];
        setLayouts[0] = _sceneSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 0,
            PPushConstantRanges = null
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _skyPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout(sky) failed.");

        byte* entry = (byte*)SilkMarshal.StringToPtr("SkyVS");
        byte* entry2 = (byte*)SilkMarshal.StringToPtr("SkyPS");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _skyVsModule, PName = entry };
        stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _skyPsModule, PName = entry2 };

        PipelineVertexInputStateCreateInfo vertexInput = new()
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 0,
            VertexAttributeDescriptionCount = 0,
            PVertexBindingDescriptions = null,
            PVertexAttributeDescriptions = null
        };

        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
        PipelineViewportStateCreateInfo vp = new() { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };

        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new() { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = _msaaSamples };

        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = false,
            DepthWriteEnable = false,
            DepthCompareOp = CompareOp.Always
        };

        PipelineColorBlendAttachmentState blendAtt = new()
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = false
        };

        PipelineColorBlendStateCreateInfo blend = new()
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = 1,
            PAttachments = &blendAtt
        };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;

        PipelineDynamicStateCreateInfo dyn = new()
        {
            SType = StructureType.PipelineDynamicStateCreateInfo,
            DynamicStateCount = 2,
            PDynamicStates = dynStates
        };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _skyPipelineLayout,
            RenderPass = _renderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _skyPipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (sky pipeline). Skipping sky draw.");
            DestroySkyResources();
            SilkMarshal.Free((nint)entry);
            SilkMarshal.Free((nint)entry2);
            _skyPipelineDirty = false;
            _skyPipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entry);
        SilkMarshal.Free((nint)entry2);

        _skyPipelineDirty = false;
    }

    private void EnsurePipeline()
    {
        if (_renderPass.Handle == 0 || _framebuffer.Handle == 0)
            return;

        if (_sceneSetLayout.Handle == 0)
            return;

        if (_vsSpirv == null || _psSpirv == null)
            return;

        if (!_pipelineDirty && _pipelineFailed)
            return;

        DestroyPipelineResources();

        if (_vsSpirv == null || _psSpirv == null)
            return;

        if (_renderPass.Handle == 0)
            return;

        if ((_vsSpirv.Length & 3) != 0 || (_psSpirv.Length & 3) != 0)
            throw new InvalidOperationException("SPIR-V blob size is not a multiple of 4 bytes.");

        uint[] vsWords = new uint[_vsSpirv.Length / 4];
        uint[] psWords = new uint[_psSpirv.Length / 4];
        System.Buffer.BlockCopy(_vsSpirv, 0, vsWords, 0, _vsSpirv.Length);
        System.Buffer.BlockCopy(_psSpirv, 0, psWords, 0, _psSpirv.Length);

        fixed (uint* vsPtr = vsWords)
        fixed (uint* psPtr = psWords)
        {
            ShaderModuleCreateInfo vsInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)_vsSpirv.Length,
                PCode = vsPtr
            };

            ShaderModuleCreateInfo psInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)_psSpirv.Length,
                PCode = psPtr
            };

            if (_vk.CreateShaderModule(_device, &vsInfo, null, out _vsModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(VS) failed.");
            if (_vk.CreateShaderModule(_device, &psInfo, null, out _psModule) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule(PS) failed.");
        }

        PushConstantRange pushRange = new()
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(ScenePushConstants)
        };

        DescriptorSetLayout* setLayouts = stackalloc DescriptorSetLayout[1];
        setLayouts[0] = _sceneSetLayout;

        PipelineLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };

        if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _pipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout failed.");

        byte* entry = (byte*)SilkMarshal.StringToPtr("VSMain");
        PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.VertexBit,
            Module = _vsModule,
            PName = entry
        };

        byte* entry2 = (byte*)SilkMarshal.StringToPtr("PSMain");
        stages[1] = new PipelineShaderStageCreateInfo
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.FragmentBit,
            Module = _psModule,
            PName = entry2
        };

        VertexInputBindingDescription binding = new(0, SceneVertexStrideFloats * sizeof(float), VertexInputRate.Vertex);
        VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[4];
        attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
        attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
        attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

        PipelineVertexInputStateCreateInfo vertexInput = new()
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = 1,
            PVertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 4,
            PVertexAttributeDescriptions = attrs
        };
        PipelineInputAssemblyStateCreateInfo ia = new() { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };

        PipelineViewportStateCreateInfo vp = new()
        {
            SType = StructureType.PipelineViewportStateCreateInfo,
            ViewportCount = 1,
            ScissorCount = 1,
        };

        PipelineRasterizationStateCreateInfo rs = new()
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            LineWidth = 1.0f
        };

        PipelineMultisampleStateCreateInfo ms = new()
        {
            SType = StructureType.PipelineMultisampleStateCreateInfo,
            RasterizationSamples = _msaaSamples
        };

        PipelineDepthStencilStateCreateInfo ds = new()
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = true,
            DepthWriteEnable = true,
            DepthCompareOp = CompareOp.LessOrEqual
        };

        PipelineColorBlendAttachmentState blendAtt = new()
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = false
        };

        PipelineColorBlendStateCreateInfo blend = new()
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = 1,
            PAttachments = &blendAtt
        };

        DynamicState* dynStates = stackalloc DynamicState[2];
        dynStates[0] = DynamicState.Viewport;
        dynStates[1] = DynamicState.Scissor;

        PipelineDynamicStateCreateInfo dyn = new()
        {
            SType = StructureType.PipelineDynamicStateCreateInfo,
            DynamicStateCount = 2,
            PDynamicStates = dynStates
        };

        GraphicsPipelineCreateInfo gp = new()
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &ia,
            PViewportState = &vp,
            PRasterizationState = &rs,
            PMultisampleState = &ms,
            PDepthStencilState = &ds,
            PColorBlendState = &blend,
            PDynamicState = &dyn,
            Layout = _pipelineLayout,
            RenderPass = _renderPass,
            Subpass = 0
        };

        if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _pipeline) != Result.Success)
        {
            Console.Error.WriteLine("[VulkanViewportRenderTarget] vkCreateGraphicsPipelines failed (triangle pipeline). Skipping viewport draw.");
            DestroyPipelineResources();
            SilkMarshal.Free((nint)entry);
            SilkMarshal.Free((nint)entry2);
            _pipelineDirty = false;
            _pipelineFailed = true;
            return;
        }

        SilkMarshal.Free((nint)entry);
        SilkMarshal.Free((nint)entry2);

        _pipelineDirty = false;
    }

    private void DestroyOffscreenPassResources()
    {
        if (_framebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _framebuffer, null);
            _framebuffer = default;
        }

        if (_renderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _renderPass, null);
            _renderPass = default;
        }
    }

    private void DestroyAllResources()
    {
        DestroyGBufferPipelineResources();
        DestroyGBufferPassResources();
        DestroySsgiResources();
        DestroyShadowResources();
        DestroyOffscreenPassResources();
        DestroyPipelineResources();
        DestroyGizmoPipelineResourcesOnly();
        DestroySceneResources();
        DestroySkyResources();

        DestroyMeshCache();

        if (_textureId != IntPtr.Zero)
        {
            _imgui.UnregisterTexture(_textureId);
            _textureId = IntPtr.Zero;
        }

        if (_sampler.Handle != 0)
        {
            _vk.DestroySampler(_device, _sampler, null);
            _sampler = default;
        }

        if (_stagingBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _stagingBuffer, null);
            _stagingBuffer = default;
        }

        if (_stagingMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _stagingMemory, null);
            _stagingMemory = default;
        }

        _stagingSize = 0;

        if (_view.Handle != 0)
        {
            _vk.DestroyImageView(_device, _view, null);
            _view = default;
        }

        if (_depthView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _depthView, null);
            _depthView = default;
        }

        for (int i = 0; i < _gbuffer0Views.Length; i++)
        {
            if (_gbuffer0Views[i].Handle != 0)
                _vk.DestroyImageView(_device, _gbuffer0Views[i], null);
        }
        _gbuffer0Views = Array.Empty<ImageView>();

        for (int i = 0; i < _gbuffer1Views.Length; i++)
        {
            if (_gbuffer1Views[i].Handle != 0)
                _vk.DestroyImageView(_device, _gbuffer1Views[i], null);
        }
        _gbuffer1Views = Array.Empty<ImageView>();

        for (int i = 0; i < _gbufferDepthViews.Length; i++)
        {
            if (_gbufferDepthViews[i].Handle != 0)
                _vk.DestroyImageView(_device, _gbufferDepthViews[i], null);
        }
        _gbufferDepthViews = Array.Empty<ImageView>();

        for (int i = 0; i < _giHistoryViews.Length; i++)
        {
            if (_giHistoryViews[i].Handle != 0)
                _vk.DestroyImageView(_device, _giHistoryViews[i], null);
        }
        _giHistoryViews = Array.Empty<ImageView>();
        _giHistoryLayouts = Array.Empty<ImageLayout>();

        for (int i = 0; i < _depthHistoryViews.Length; i++)
        {
            if (_depthHistoryViews[i].Handle != 0)
                _vk.DestroyImageView(_device, _depthHistoryViews[i], null);
        }
        _depthHistoryViews = Array.Empty<ImageView>();
        _depthHistoryLayouts = Array.Empty<ImageLayout>();

        if (_msaaColorView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _msaaColorView, null);
            _msaaColorView = default;
        }

        if (_msaaDepthView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _msaaDepthView, null);
            _msaaDepthView = default;
        }

        if (_image.Handle != 0)
        {
            _vk.DestroyImage(_device, _image, null);
            _image = default;
        }

        if (_depthImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _depthImage, null);
            _depthImage = default;
        }

        for (int i = 0; i < _gbuffer0Images.Length; i++)
        {
            if (_gbuffer0Images[i].Handle != 0)
                _vk.DestroyImage(_device, _gbuffer0Images[i], null);
        }
        _gbuffer0Images = Array.Empty<Image>();

        for (int i = 0; i < _gbuffer1Images.Length; i++)
        {
            if (_gbuffer1Images[i].Handle != 0)
                _vk.DestroyImage(_device, _gbuffer1Images[i], null);
        }
        _gbuffer1Images = Array.Empty<Image>();

        for (int i = 0; i < _gbufferDepthImages.Length; i++)
        {
            if (_gbufferDepthImages[i].Handle != 0)
                _vk.DestroyImage(_device, _gbufferDepthImages[i], null);
        }
        _gbufferDepthImages = Array.Empty<Image>();

        for (int i = 0; i < _giHistoryImages.Length; i++)
        {
            if (_giHistoryImages[i].Handle != 0)
                _vk.DestroyImage(_device, _giHistoryImages[i], null);
        }
        _giHistoryImages = Array.Empty<Image>();

        for (int i = 0; i < _depthHistoryImages.Length; i++)
        {
            if (_depthHistoryImages[i].Handle != 0)
                _vk.DestroyImage(_device, _depthHistoryImages[i], null);
        }
        _depthHistoryImages = Array.Empty<Image>();

        if (_msaaColorImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _msaaColorImage, null);
            _msaaColorImage = default;
        }

        if (_msaaDepthImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _msaaDepthImage, null);
            _msaaDepthImage = default;
        }

        if (_memory.Handle != 0)
        {
            _vk.FreeMemory(_device, _memory, null);
            _memory = default;
        }

        if (_depthMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _depthMemory, null);
            _depthMemory = default;
        }

        for (int i = 0; i < _gbuffer0Memories.Length; i++)
        {
            if (_gbuffer0Memories[i].Handle != 0)
                _vk.FreeMemory(_device, _gbuffer0Memories[i], null);
        }
        _gbuffer0Memories = Array.Empty<DeviceMemory>();

        for (int i = 0; i < _gbuffer1Memories.Length; i++)
        {
            if (_gbuffer1Memories[i].Handle != 0)
                _vk.FreeMemory(_device, _gbuffer1Memories[i], null);
        }
        _gbuffer1Memories = Array.Empty<DeviceMemory>();

        for (int i = 0; i < _gbufferDepthMemories.Length; i++)
        {
            if (_gbufferDepthMemories[i].Handle != 0)
                _vk.FreeMemory(_device, _gbufferDepthMemories[i], null);
        }
        _gbufferDepthMemories = Array.Empty<DeviceMemory>();

        for (int i = 0; i < _giHistoryMemories.Length; i++)
        {
            if (_giHistoryMemories[i].Handle != 0)
                _vk.FreeMemory(_device, _giHistoryMemories[i], null);
        }
        _giHistoryMemories = Array.Empty<DeviceMemory>();

        for (int i = 0; i < _depthHistoryMemories.Length; i++)
        {
            if (_depthHistoryMemories[i].Handle != 0)
                _vk.FreeMemory(_device, _depthHistoryMemories[i], null);
        }
        _depthHistoryMemories = Array.Empty<DeviceMemory>();

        if (_msaaColorMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _msaaColorMemory, null);
            _msaaColorMemory = default;
        }

        if (_msaaDepthMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _msaaDepthMemory, null);
            _msaaDepthMemory = default;
        }

        _layout = ImageLayout.Undefined;
        _width = 0;
        _height = 0;
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memProperties);

        for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if (((typeFilter & (1u << (int)i)) != 0) && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        }

        throw new InvalidOperationException("Failed to find suitable memory type.");
    }

    private void CreateImage(uint width, uint height, Format format, ImageTiling tiling, ImageUsageFlags usage, MemoryPropertyFlags properties, out Image image, out DeviceMemory memory)
    {
        CreateImage(width, height, format, tiling, usage, properties, SampleCountFlags.Count1Bit, out image, out memory);
    }

    private void CreateImage(uint width, uint height, Format format, ImageTiling tiling, ImageUsageFlags usage, MemoryPropertyFlags properties, SampleCountFlags samples, out Image image, out DeviceMemory memory)
    {
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = format,
            Tiling = tiling,
            InitialLayout = ImageLayout.Undefined,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
            Samples = samples
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out image) != Result.Success)
            throw new InvalidOperationException("vkCreateImage failed.");

        _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements memReq);

        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, properties)
        };

        if (_vk.AllocateMemory(_device, &alloc, null, out memory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory failed.");

        _vk.BindImageMemory(_device, image, memory, 0);
    }

    private void CreateImageView(Image image, Format format, out ImageView view)
    {
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out view) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView failed.");
    }

    private void DestroyPipelineResources()
    {
        if (_pipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pipeline, null);
            _pipeline = default;
        }

        if (_pipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _pipelineLayout, null);
            _pipelineLayout = default;
        }

        if (_vsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _vsModule, null);
            _vsModule = default;
        }

        if (_psModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _psModule, null);
            _psModule = default;
        }
    }

    private void DestroyResources()
    {
        DestroyAllResources();
    }

    private void CreateDepthImageView(Image image, Format format, out ImageView view)
    {
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out view) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView failed.");
    }

    public void Dispose()
    {
        if (_device.Handle != 0)
            _vk.DeviceWaitIdle(_device);
        DestroyResources();
    }
}
