using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Graphics;
using Engine.Math;
using Engine.RHI;
using Engine.RHI.Vulkan;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Engine.Graphics.Rendering;

public unsafe sealed class VulkanViewportRenderer : IDisposable
{
    private readonly Vk _vk;

    public int ClusterMaxLightsPerCluster
    {
        get => _clusterMaxLightsPerCluster;
        set => _clusterMaxLightsPerCluster = global::System.Math.Clamp(value, 1, 1024);
    }

    private struct GizmoMeshGpu
    {
        public VkBuffer VertexBuffer;
        public DeviceMemory VertexMemory;
        public VkBuffer IndexBuffer;
        public DeviceMemory IndexMemory;
        public uint VertexCount;
        public uint IndexCount;
        public bool HasIndexBuffer;
    }

    public uint LastFrameLightCount { get; private set; }
    public uint LastFrameClusterMaxLightsPerCluster { get; private set; }
    public int LastFrameClusterDroppedLightRefs { get; private set; }

    public void SetGizmo(Transform? transform, int mode, int axis)
    {
        _gizmoTransform = transform;
        _gizmoMode = mode;
        _gizmoAxis = axis;
    }

    private PhysicalDevice _physicalDevice;
    private Device _device;

    private Image _colorImage;
    private DeviceMemory _colorMemory;
    private ImageView _colorView;
    private ImageLayout _colorLayout = ImageLayout.Undefined;

    private Image _depthImage;
    private DeviceMemory _depthMemory;
    private ImageView _depthView;
    private ImageLayout _depthLayout = ImageLayout.Undefined;
    private readonly Format _depthFormat = Format.D32Sfloat;

    private RenderPass _renderPass;
    private Framebuffer _framebuffer;

    private PipelineLayout _pipelineLayout;
    private Pipeline _pipelineStride8;
    private Pipeline _pipelineStride12;

    private DescriptorSetLayout _descriptorSetLayout;
    private DescriptorPool _descriptorPool;
    private DescriptorSet _descriptorSet;

    private VkBuffer _globalsBuffer;
    private DeviceMemory _globalsMemory;

    private VkBuffer _lightsBuffer;
    private DeviceMemory _lightsMemory;
    private ulong _lightsBufferSize;

    private VkBuffer _clustersBuffer;
    private DeviceMemory _clustersMemory;
    private ulong _clustersBufferSize;

    private VkBuffer _lightIndicesBuffer;
    private DeviceMemory _lightIndicesMemory;
    private ulong _lightIndicesBufferSize;

    private VkBuffer _spotShadowMatricesBuffer;
    private DeviceMemory _spotShadowMatricesMemory;
    private ulong _spotShadowMatricesBufferSize;

    private VkBuffer _pointShadowMatricesBuffer;
    private DeviceMemory _pointShadowMatricesMemory;
    private ulong _pointShadowMatricesBufferSize;

    private Image _shadowImage;
    private DeviceMemory _shadowMemory;
    private ImageView _shadowView;
    private readonly ImageView[] _shadowLayerViews = new ImageView[CascadeCount];
    private ImageLayout _shadowLayout = ImageLayout.Undefined;
    private Sampler _shadowSampler;
    private Sampler _shadowSamplerRaw;
    private RenderPass _shadowRenderPass;
    private readonly Framebuffer[] _shadowFramebuffers = new Framebuffer[CascadeCount];
    private PipelineLayout _shadowPipelineLayout;
    private Pipeline _shadowPipelineStride8;
    private Pipeline _shadowPipelineStride12;
    private ShaderModule _shadowVsModule;
    private byte[]? _shadowVsSpirv;

    // VSM: Mip generation for virtual shadow maps
    private Pipeline _shadowMipPipeline;
    private PipelineLayout _shadowMipPipelineLayout;
    private ShaderModule _shadowMipCsModule;
    private bool _useVsm = true;
    private uint _shadowMipLevels;

    private Image _spotShadowImage;
    private DeviceMemory _spotShadowMemory;
    private ImageView _spotShadowView;
    private readonly ImageView[] _spotShadowLayerViews = new ImageView[SpotShadowMaxLights];
    private ImageLayout _spotShadowLayout = ImageLayout.Undefined;
    private RenderPass _spotShadowRenderPass;
    private readonly Framebuffer[] _spotShadowFramebuffers = new Framebuffer[SpotShadowMaxLights];
    private PipelineLayout _spotShadowPipelineLayout;
    private Pipeline _spotShadowPipelineStride8;
    private Pipeline _spotShadowPipelineStride12;
    private ShaderModule _spotShadowVsModule;
    private byte[]? _spotShadowVsSpirv;

    private readonly Light?[] _spotShadowLights = new Light?[SpotShadowMaxLights];
    private int _spotShadowLightCount;

    private Image _pointShadowImage;
    private DeviceMemory _pointShadowMemory;
    private ImageView _pointShadowView;
    private readonly ImageView[] _pointShadowLayerViews = new ImageView[PointShadowMaxLights * 6];
    private ImageLayout _pointShadowLayout = ImageLayout.Undefined;
    private RenderPass _pointShadowRenderPass;
    private readonly Framebuffer[] _pointShadowFramebuffers = new Framebuffer[PointShadowMaxLights * 6];
    private PipelineLayout _pointShadowPipelineLayout;
    private Pipeline _pointShadowPipelineStride8;
    private Pipeline _pointShadowPipelineStride12;
    private ShaderModule _pointShadowVsModule;
    private byte[]? _pointShadowVsSpirv;

    private readonly Light?[] _pointShadowLights = new Light?[PointShadowMaxLights];
    private int _pointShadowLightCount;

    private Transform? _gizmoTransform;
    private int _gizmoMode;
    private int _gizmoAxis = -1;

    private Pipeline _gizmoPipeline;
    private ShaderModule _gizmoVsModule;
    private ShaderModule _gizmoPsModule;
    private byte[]? _gizmoVsSpirv;
    private byte[]? _gizmoPsSpirv;

    private GizmoMeshGpu? _gizmoArrow;
    private GizmoMeshGpu? _gizmoRotationArc;
    private GizmoMeshGpu? _gizmoScaleHandle;
    private GizmoMeshGpu? _gizmoScaleLine;
    private GizmoMeshGpu? _gizmoCenterCube;

    private const int CascadeCount = 4;
    private uint _shadowMapSize = 4096;

    private const int SpotShadowMaxLights = 16;
    private uint _spotShadowMapSize = 1024;

    private const int PointShadowMaxLights = 8;
    private uint _pointShadowMapSize = 512;

    private const int ClusterTileSize = 64;
    private const int ClusterZSlices = 16;
    private int _clusterMaxLightsPerCluster = 128;

    private ClusterGpu[]? _clustersCpu;
    private uint[]? _clusterLightIndicesCpu;
    private int _clusterDroppedLightRefsLastFrame;

    private ShaderModule _vsModule;
    private ShaderModule _psModule;
    private byte[]? _vsSpirv;
    private byte[]? _psSpirv;

    private readonly IShaderCompiler _shaderCompiler = new DxcShaderCompiler();

    private sealed class MeshRefComparer : IEqualityComparer<Mesh>
    {
        public static readonly MeshRefComparer Instance = new();
        public bool Equals(Mesh? x, Mesh? y) => ReferenceEquals(x, y);
        public int GetHashCode(Mesh obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private void EnsurePointShadowPipelines()
    {
        if (_pointShadowPipelineLayout.Handle != 0 && _pointShadowPipelineStride8.Handle != 0 && _pointShadowPipelineStride12.Handle != 0)
            return;

        CompilePointShadowShaderIfNeeded();
        CreatePointShadowPipelineLayoutIfNeeded();

        if (_pointShadowPipelineStride8.Handle == 0)
            _pointShadowPipelineStride8 = CreatePointShadowPipelineForStride(8);
        if (_pointShadowPipelineStride12.Handle == 0)
            _pointShadowPipelineStride12 = CreatePointShadowPipelineForStride(12);
    }

    private void CompilePointShadowShaderIfNeeded()
    {
        if (_pointShadowVsSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    row_major float4x4 gViewProjection;
    row_major float4x4 gView;
    row_major float4x4 gLightViewProjection0;
    row_major float4x4 gLightViewProjection1;
    row_major float4x4 gLightViewProjection2;
    row_major float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
};

struct PointShadowMatrixGpu
{
    row_major float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

struct PushConstants
{
    row_major float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
};
[[vk::push_constant]] PushConstants gPush;

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 TexCoord : TEXCOORD0;
    float4 Tangent : TANGENT;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    o.PositionCS = mul(gPointShadowMatrices[gPush.CascadeIndex].ViewProjection, posWS);
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_PointShadow_VS");
        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer Point Shadow VS compile failed: {vs.Diagnostics}");
        _pointShadowVsSpirv = vs.Binary;
    }

    private void CreatePointShadowPipelineLayoutIfNeeded()
    {
        if (_pointShadowPipelineLayout.Handle != 0)
            return;

        PushConstantRange push = new()
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Offset = 0,
            Size = (uint)sizeof(PushConstants)
        };

        DescriptorSetLayout setLayout = _descriptorSetLayout;
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };

        if (_vk.CreatePipelineLayout(_device, &info, null, out _pointShadowPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout(point shadow) failed.");
    }

    private void CreatePointShadowShaderModulesIfNeeded()
    {
        if (_pointShadowVsModule.Handle != 0)
            return;
        if (_pointShadowVsSpirv == null)
            throw new InvalidOperationException("Point shadow shader not compiled.");
        _pointShadowVsModule = CreateShaderModule(_pointShadowVsSpirv);
    }

    private Pipeline CreatePointShadowPipelineForStride(int strideFloats)
    {
        CreatePointShadowShaderModulesIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        try
        {
            PipelineShaderStageCreateInfo stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _pointShadowVsModule, PName = (byte*)entry };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)(strideFloats * 4),
                InputRate = VertexInputRate.Vertex
            };

            int attrCount = strideFloats == 12 ? 4 : 3;
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[attrCount];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
            if (attrCount == 4)
                attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = (uint)attrCount,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            PipelineViewportStateCreateInfo vp = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };

            PipelineRasterizationStateCreateInfo rs = new()
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                DepthBiasEnable = true,
                DepthBiasConstantFactor = -2.0f,
                DepthBiasSlopeFactor = -3.0f,
                DepthBiasClamp = 0.0f,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.GreaterOrEqual
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 0,
                PAttachments = null
            };

            DynamicState* dyn = stackalloc DynamicState[2];
            dyn[0] = DynamicState.Viewport;
            dyn[1] = DynamicState.Scissor;
            PipelineDynamicStateCreateInfo dynInfo = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dyn
            };

            GraphicsPipelineCreateInfo gp = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 1,
                PStages = &stage,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vp,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _pointShadowPipelineLayout,
                RenderPass = _pointShadowRenderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(point shadow) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
        }
    }

    private static Matrix4 ComputeSpotLightViewProjection(Light light)
    {
        Vector3 pos = light.WorldPosition;
        Vector3 dir = light.WorldDirection.Normalized();
        Vector3 up = new Vector3(0.0f, 1.0f, 0.0f);
        if (global::System.MathF.Abs(Vector3.Dot(dir, up)) > 0.98f)
            up = new Vector3(1.0f, 0.0f, 0.0f);

        Matrix4 view = Matrix4.CreateLookAt(pos, pos + dir, up);

        float fov = global::System.MathF.Max(0.05f, (light.SpotAngleDegrees * 2.0f) * (global::System.MathF.PI / 180.0f));
        float nearPlane = 0.1f;
        float farPlane = global::System.MathF.Max(nearPlane + 0.5f, light.Range);

        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfViewReversedZ(fov, 1.0f, nearPlane, farPlane);
        return proj * view;
    }

    private static Matrix4 ComputePointLightViewProjection(Light light, int face)
    {
        Vector3 pos = light.WorldPosition;
        float nearPlane = 0.1f;
        float farPlane = global::System.MathF.Max(nearPlane + 0.5f, light.Range);

        Vector3 dir;
        Vector3 up;
        switch (face)
        {
            case 0: dir = new Vector3(1, 0, 0); up = new Vector3(0, 1, 0); break;
            case 1: dir = new Vector3(-1, 0, 0); up = new Vector3(0, 1, 0); break;
            case 2: dir = new Vector3(0, 1, 0); up = new Vector3(0, 0, -1); break;
            case 3: dir = new Vector3(0, -1, 0); up = new Vector3(0, 0, 1); break;
            case 4: dir = new Vector3(0, 0, 1); up = new Vector3(0, 1, 0); break;
            default: dir = new Vector3(0, 0, -1); up = new Vector3(0, 1, 0); break;
        }

        Matrix4 view = Matrix4.CreateLookAt(pos, pos + dir, up);
        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfViewReversedZ(global::System.MathF.PI * 0.5f, 1.0f, nearPlane, farPlane);
        return proj * view;
    }

    private readonly Dictionary<Mesh, MeshGpu> _meshGpu = new(MeshRefComparer.Instance);

    private struct MeshGpu
    {
        public VkBuffer VertexBuffer;
        public DeviceMemory VertexMemory;
        public VkBuffer IndexBuffer;
        public DeviceMemory IndexMemory;
        public uint VertexCount;
        public uint IndexCount;
        public int StrideFloats;
        public bool HasIndex;
    }
    private Sampler _sampler;

    private uint _width;
    private uint _height;
    private Format _format = Format.R8G8B8A8Unorm;

    [StructLayout(LayoutKind.Sequential)]
    private struct PushConstants
    {
        public Matrix4 Model;
        public Vector4 BaseColor;
        public uint CascadeIndex;
        private Vector3 _pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public Matrix4 ViewProjection;
        public Matrix4 View;
        public Matrix4 LightViewProjection0;
        public Matrix4 LightViewProjection1;
        public Matrix4 LightViewProjection2;
        public Matrix4 LightViewProjection3;
        public Vector4 CascadeSplits;
        public Vector4 LightDirection;
        public Vector4 ShadowParams;
        public Vector4 ShadowControl;
        public Vector4 ShadowControl2;
        public Vector4 ScreenParams;
        public Vector4 ClusterParams;
        public Vector4 ClusterZParams;
        public uint LightCount;
        private Vector3 _pad1;
        public uint FeatureFlags;
        private Vector3 _pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LightGpu
    {
        public Vector4 PositionType;
        public Vector4 DirectionSpot;
        public Vector4 ColorRange;
        public Vector4 Shadow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpotShadowMatrixGpu
    {
        public Matrix4 ViewProjection;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointShadowMatrixGpu
    {
        public Matrix4 ViewProjection;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClusterGpu
    {
        public uint Offset;
        public uint Count;
    }

    public VulkanViewportRenderer(VulkanDeviceContext context)
    {
        _vk = context.Vk;
        UpdateContext(context);
    }

    public void UpdateContext(VulkanDeviceContext context)
    {
        _physicalDevice = context.PhysicalDevice;
        _device = context.Device;
    }

    public ImageView ColorView => _colorView;
    public Sampler Sampler => _sampler;
    public ImageLayout ShaderReadLayout => ImageLayout.ShaderReadOnlyOptimal;

    public void EnsureSize(uint width, uint height)
    {
        width = (uint)global::System.Math.Max(1, (int)width);
        height = (uint)global::System.Math.Max(1, (int)height);

        if (_colorImage.Handle != 0 && _width == width && _height == height)
            return;

        DestroyResources();

        _width = width;
        _height = height;

        CreateSamplerIfNeeded();
        CreateColorTarget(_width, _height);
        CreateDepthTarget(_width, _height);
        CreateRenderPassIfNeeded();
        CreateFramebuffer();
        EnsurePipelines();
    }

    public void Render(CommandBuffer cmd, Camera camera, MeshRenderer[]? renderers, Light[]? lights, ShadowSettings? shadowSettings)
    {
        if (_colorImage.Handle == 0)
            return;

        if (shadowSettings != null)
            SetShadowMapSize((uint)global::System.Math.Clamp(shadowSettings.ShadowMapResolution, 512, 8192));

        EnsurePipelines();

        bool hasDirectional = false;
        Vector3 lightDir = new Vector3(-0.4f, -1.0f, -0.2f).Normalized();
        if (lights != null)
        {
            for (int i = 0; i < lights.Length; i++)
            {
                Light? l = lights[i];
                if (l == null || !l.Enabled || l.GameObject?.Active != true)
                    continue;
                if (l.Type != LightType.Directional)
                    continue;
                lightDir = l.WorldDirection.Normalized();
                hasDirectional = true;
                break;
            }
        }

        Globals globals = new();
        globals.ViewProjection = camera.ViewProjectionMatrix;
        globals.View = camera.ViewMatrix;

        float desiredShadowDistance = shadowSettings?.ShadowDistance ?? 120.0f;
        float shadowDistance = global::System.MathF.Min(camera.FarPlane, desiredShadowDistance);
        if (shadowDistance <= camera.NearPlane)
            shadowDistance = camera.NearPlane + 1.0f;

        Vector4 splits = CalculateCascadeSplits(camera.NearPlane, shadowDistance);
        globals.CascadeSplits = splits;

        bool shadowEnabledDir = (shadowSettings?.Enabled ?? true) && hasDirectional;
        if (shadowEnabledDir)
        {
            float orthoSize0;
            globals.LightViewProjection0 = ComputeDirectionalLightViewProjection(camera, lightDir, renderers, camera.NearPlane, splits.X, out orthoSize0);
            globals.LightViewProjection1 = ComputeDirectionalLightViewProjection(camera, lightDir, renderers, splits.X, splits.Y, out _);
            globals.LightViewProjection2 = ComputeDirectionalLightViewProjection(camera, lightDir, renderers, splits.Y, splits.Z, out _);
            globals.LightViewProjection3 = ComputeDirectionalLightViewProjection(camera, lightDir, renderers, splits.Z, splits.W, out _);
        }
        else
        {
            globals.LightViewProjection0 = Matrix4.Identity;
            globals.LightViewProjection1 = Matrix4.Identity;
            globals.LightViewProjection2 = Matrix4.Identity;
            globals.LightViewProjection3 = Matrix4.Identity;
        }
        globals.LightDirection = new Vector4(lightDir.X, lightDir.Y, lightDir.Z, 0.0f);

        float texelUv = 1.0f / (float)_shadowMapSize;

        float depthBiasTexels = shadowSettings?.DepthBias ?? 2.0f;
        float lightSizeTexels = shadowSettings?.LightSize ?? 18.0f;

        float depthBiasUv = global::System.MathF.Max(0.0f, depthBiasTexels) * texelUv;
        depthBiasUv = global::System.MathF.Min(depthBiasUv, 0.01f);

        float lightSizeTexelsClamped = global::System.MathF.Min(global::System.MathF.Max(0.0f, lightSizeTexels), 64.0f);
        float shadowOpacity = shadowSettings?.ShadowOpacity ?? 1.0f;
        float shadowContrast = shadowSettings?.ShadowContrast ?? 1.0f;
        float ambientInShadow = shadowSettings?.AmbientInShadow ?? 0.65f;
        float ssaoStrength = shadowSettings?.SsaoStrength ?? 0.0f;
        float cascadeBlendArea = shadowSettings?.CascadeBlendArea ?? 0.05f;

        globals.ShadowParams = new Vector4(shadowEnabledDir ? 1.0f : 0.0f, depthBiasUv, lightSizeTexelsClamped, texelUv);
        globals.ShadowControl = new Vector4(shadowOpacity, shadowContrast, ambientInShadow, cascadeBlendArea);
        globals.ShadowControl2 = new Vector4(camera.NearPlane, shadowDistance, ssaoStrength, 0.0f);

        globals.ScreenParams = new Vector4(_width, _height, 1.0f / global::System.Math.Max(1u, _width), 1.0f / global::System.Math.Max(1u, _height));
        BuildClustersAndUpload(camera, lights, ref globals);

        globals.FeatureFlags = 0;

        EnsureDescriptorResources();

        void* mappedGlobals = null;
        _vk.MapMemory(_device, _globalsMemory, 0, Vk.WholeSize, 0, &mappedGlobals);
        *(Globals*)mappedGlobals = globals;
        _vk.UnmapMemory(_device, _globalsMemory);

        if (shadowEnabledDir)
            RecordShadowPass(cmd, renderers);
        RecordSpotShadowPass(cmd, renderers);

        RecordPointShadowPass(cmd, renderers);

        TransitionColor(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue* clears = stackalloc ClearValue[2];
        clears[0] = new ClearValue();
        clears[0].Color = new ClearColorValue(0.06f, 0.06f, 0.08f, 1.0f);
        clears[1] = new ClearValue();
        clears[1].DepthStencil = new ClearDepthStencilValue(0.0f, 0);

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
        Rect2D sc = new(new Offset2D(0, 0), new Extent2D(_width, _height));
        _vk.CmdSetScissor(cmd, 0, 1, &sc);

        DescriptorSet ds = _descriptorSet;

        if (renderers != null)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null || r.Mesh == null)
                    continue;

                if (!TryGetOrCreateMeshGpu(r.Mesh, out var mg))
                    continue;

                Pipeline p = mg.StrideFloats == 12 ? _pipelineStride12 : _pipelineStride8;
                if (p.Handle == 0)
                    continue;

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);

                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &ds, 0, null);

                VkBuffer vb = mg.VertexBuffer;
                ulong vbOffset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                PushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;
                pc.BaseColor = r.Material?.BaseColor ?? Vector4.One;
                _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &pc);

                if (mg.HasIndex)
                {
                    _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                }
                else
                {
                    _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
                }
            }
        }

        DrawGizmo(cmd, camera);

        _vk.CmdEndRenderPass(cmd);

        // Renderpass finalLayout transitions color to ShaderReadOnlyOptimal.
        _colorLayout = ImageLayout.ShaderReadOnlyOptimal;
    }

    public void Dispose()
    {
        DestroyResources();
        DestroyPipelines();

        DestroyGizmoResources();

        DestroyDescriptorResources();
        DestroyShadowPassResources();
        DestroyShadowPlaceholderResources();

        DestroySpotShadowPassResources();
        DestroySpotShadowPlaceholderResources();

        DestroyPointShadowPassResources();
        DestroyPointShadowPlaceholderResources();

        foreach (var kv in _meshGpu)
            DestroyMeshGpu(kv.Value);
        _meshGpu.Clear();

        if (_sampler.Handle != 0)
        {
            _vk.DestroySampler(_device, _sampler, null);
            _sampler = default;
        }
    }

    private void DestroySpotShadowPassResources()
    {
        if (_spotShadowPipelineStride8.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _spotShadowPipelineStride8, null);
            _spotShadowPipelineStride8 = default;
        }
        if (_spotShadowPipelineStride12.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _spotShadowPipelineStride12, null);
            _spotShadowPipelineStride12 = default;
        }
        if (_spotShadowPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _spotShadowPipelineLayout, null);
            _spotShadowPipelineLayout = default;
        }
        if (_spotShadowVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _spotShadowVsModule, null);
            _spotShadowVsModule = default;
        }

        for (int i = 0; i < _spotShadowFramebuffers.Length; i++)
        {
            if (_spotShadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _spotShadowFramebuffers[i], null);
                _spotShadowFramebuffers[i] = default;
            }
        }
        if (_spotShadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _spotShadowRenderPass, null);
            _spotShadowRenderPass = default;
        }
    }

    private void DestroyPointShadowPassResources()
    {
        if (_pointShadowPipelineStride8.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pointShadowPipelineStride8, null);
            _pointShadowPipelineStride8 = default;
        }
        if (_pointShadowPipelineStride12.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pointShadowPipelineStride12, null);
            _pointShadowPipelineStride12 = default;
        }
        if (_pointShadowPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _pointShadowPipelineLayout, null);
            _pointShadowPipelineLayout = default;
        }
        if (_pointShadowVsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _pointShadowVsModule, null);
            _pointShadowVsModule = default;
        }

        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
        {
            if (_pointShadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _pointShadowFramebuffers[i], null);
                _pointShadowFramebuffers[i] = default;
            }
        }
        if (_pointShadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _pointShadowRenderPass, null);
            _pointShadowRenderPass = default;
        }
    }

    private void EnsureSpotShadowPassResources()
    {
        EnsureSpotShadowPlaceholder();

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _spotShadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _spotShadowFramebuffers[i].Handle != 0;

        if (_spotShadowRenderPass.Handle != 0 && hasAllFramebuffers)
            return;

        for (int i = 0; i < _spotShadowFramebuffers.Length; i++)
        {
            if (_spotShadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _spotShadowFramebuffers[i], null);
                _spotShadowFramebuffers[i] = default;
            }
        }
        if (_spotShadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _spotShadowRenderPass, null);
            _spotShadowRenderPass = default;
        }

        AttachmentDescription depthAtt = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        AttachmentReference depthRef = new(0, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 0,
            PColorAttachments = null,
            PDepthStencilAttachment = &depthRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit
        };

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAtt,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rp, null, out _spotShadowRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass(spot shadow) failed.");

        for (int i = 0; i < SpotShadowMaxLights; i++)
        {
            ImageView* at = stackalloc ImageView[1];
            at[0] = _spotShadowLayerViews[i].Handle != 0 ? _spotShadowLayerViews[i] : _spotShadowView;
            FramebufferCreateInfo fb = new()
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _spotShadowRenderPass,
                AttachmentCount = 1,
                PAttachments = at,
                Width = _spotShadowMapSize,
                Height = _spotShadowMapSize,
                Layers = 1
            };

            if (_vk.CreateFramebuffer(_device, &fb, null, out _spotShadowFramebuffers[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFramebuffer(spot shadow) failed.");
        }
    }

    private void EnsurePointShadowPassResources()
    {
        EnsurePointShadowPlaceholder();

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _pointShadowFramebuffers[i].Handle != 0;

        if (_pointShadowRenderPass.Handle != 0 && hasAllFramebuffers)
            return;

        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
        {
            if (_pointShadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _pointShadowFramebuffers[i], null);
                _pointShadowFramebuffers[i] = default;
            }
        }
        if (_pointShadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _pointShadowRenderPass, null);
            _pointShadowRenderPass = default;
        }

        AttachmentDescription depthAtt = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        AttachmentReference depthRef = new(0, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 0,
            PColorAttachments = null,
            PDepthStencilAttachment = &depthRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit
        };

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAtt,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rp, null, out _pointShadowRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass(point shadow) failed.");

        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
        {
            ImageView* at = stackalloc ImageView[1];
            at[0] = _pointShadowLayerViews[i].Handle != 0 ? _pointShadowLayerViews[i] : _pointShadowView;
            FramebufferCreateInfo fb = new()
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _pointShadowRenderPass,
                AttachmentCount = 1,
                PAttachments = at,
                Width = _pointShadowMapSize,
                Height = _pointShadowMapSize,
                Layers = 1
            };

            if (_vk.CreateFramebuffer(_device, &fb, null, out _pointShadowFramebuffers[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFramebuffer(point shadow) failed.");
        }
    }

    private void DestroyShadowPassResources()
    {
        if (_shadowPipelineStride8.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _shadowPipelineStride8, null);
            _shadowPipelineStride8 = default;
        }
        if (_shadowPipelineStride12.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _shadowPipelineStride12, null);
            _shadowPipelineStride12 = default;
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

        for (int i = 0; i < _shadowFramebuffers.Length; i++)
        {
            if (_shadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _shadowFramebuffers[i], null);
                _shadowFramebuffers[i] = default;
            }
        }
        if (_shadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _shadowRenderPass, null);
            _shadowRenderPass = default;
        }
    }

    private void DestroyDescriptorResources()
    {
        if (_globalsBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _globalsBuffer, null);
            _globalsBuffer = default;
        }
        if (_globalsMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _globalsMemory, null);
            _globalsMemory = default;
        }

        if (_lightsBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _lightsBuffer, null);
            _lightsBuffer = default;
        }
        if (_lightsMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _lightsMemory, null);
            _lightsMemory = default;
        }
        _lightsBufferSize = 0;

        if (_clustersBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _clustersBuffer, null);
            _clustersBuffer = default;
        }
        if (_clustersMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _clustersMemory, null);
            _clustersMemory = default;
        }
        _clustersBufferSize = 0;

        if (_lightIndicesBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _lightIndicesBuffer, null);
            _lightIndicesBuffer = default;
        }
        if (_lightIndicesMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _lightIndicesMemory, null);
            _lightIndicesMemory = default;
        }
        _lightIndicesBufferSize = 0;

        if (_spotShadowMatricesBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _spotShadowMatricesBuffer, null);
            _spotShadowMatricesBuffer = default;
        }
        if (_spotShadowMatricesMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _spotShadowMatricesMemory, null);
            _spotShadowMatricesMemory = default;
        }
        _spotShadowMatricesBufferSize = 0;

        if (_pointShadowMatricesBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _pointShadowMatricesBuffer, null);
            _pointShadowMatricesBuffer = default;
        }
        if (_pointShadowMatricesMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _pointShadowMatricesMemory, null);
            _pointShadowMatricesMemory = default;
        }
        _pointShadowMatricesBufferSize = 0;

        if (_descriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
            _descriptorPool = default;
        }
        if (_descriptorSetLayout.Handle != 0)
        {
            _vk.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null);
            _descriptorSetLayout = default;
        }

        _descriptorSet = default;
    }

    private void DestroyShadowPlaceholderResources()
    {
        for (int i = 0; i < _shadowLayerViews.Length; i++)
        {
            if (_shadowLayerViews[i].Handle != 0)
            {
                _vk.DestroyImageView(_device, _shadowLayerViews[i], null);
                _shadowLayerViews[i] = default;
            }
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
        if (_shadowSampler.Handle != 0)
        {
            _vk.DestroySampler(_device, _shadowSampler, null);
            _shadowSampler = default;
        }
        if (_shadowSamplerRaw.Handle != 0)
        {
            _vk.DestroySampler(_device, _shadowSamplerRaw, null);
            _shadowSamplerRaw = default;
        }

        _shadowLayout = ImageLayout.Undefined;
    }

    private void EnsureSpotShadowPlaceholder()
    {
        bool hasAllLayerViews = true;
        for (int i = 0; i < _spotShadowLayerViews.Length; i++)
            hasAllLayerViews &= _spotShadowLayerViews[i].Handle != 0;

        if (_spotShadowImage.Handle != 0 && _spotShadowView.Handle != 0 && hasAllLayerViews)
            return;

        DestroySpotShadowPlaceholderResources();

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(_spotShadowMapSize, _spotShadowMapSize, 1),
            MipLevels = 1,
            ArrayLayers = SpotShadowMaxLights,
            Format = _depthFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _spotShadowImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(spot shadow) failed.");

        _vk.GetImageMemoryRequirements(_device, _spotShadowImage, out var req);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (_vk.AllocateMemory(_device, &alloc, null, out _spotShadowMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(spot shadow) failed.");
        _vk.BindImageMemory(_device, _spotShadowImage, _spotShadowMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _spotShadowImage,
            ViewType = ImageViewType.Type2DArray,
            Format = _depthFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, SpotShadowMaxLights)
        };
        if (_vk.CreateImageView(_device, &viewInfo, null, out _spotShadowView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(spot shadow) failed.");

        for (uint i = 0; i < SpotShadowMaxLights; i++)
        {
            ImageViewCreateInfo layerView = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _spotShadowImage,
                ViewType = ImageViewType.Type2D,
                Format = _depthFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1)
            };
            if (_vk.CreateImageView(_device, &layerView, null, out _spotShadowLayerViews[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateImageView(spot shadow layer) failed.");
        }

        _spotShadowLayout = ImageLayout.Undefined;
    }

    private void EnsurePointShadowPlaceholder()
    {
        bool hasAllLayerViews = true;
        for (int i = 0; i < _pointShadowLayerViews.Length; i++)
            hasAllLayerViews &= _pointShadowLayerViews[i].Handle != 0;

        if (_pointShadowImage.Handle != 0 && _pointShadowView.Handle != 0 && hasAllLayerViews)
            return;

        DestroyPointShadowPlaceholderResources();

        uint layerCount = (uint)(PointShadowMaxLights * 6);

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(_pointShadowMapSize, _pointShadowMapSize, 1),
            MipLevels = 1,
            ArrayLayers = layerCount,
            Format = _depthFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _pointShadowImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(point shadow) failed.");

        _vk.GetImageMemoryRequirements(_device, _pointShadowImage, out var req);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (_vk.AllocateMemory(_device, &alloc, null, out _pointShadowMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(point shadow) failed.");
        _vk.BindImageMemory(_device, _pointShadowImage, _pointShadowMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _pointShadowImage,
            ViewType = ImageViewType.Type2DArray,
            Format = _depthFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, layerCount)
        };
        if (_vk.CreateImageView(_device, &viewInfo, null, out _pointShadowView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(point shadow) failed.");

        for (uint i = 0; i < layerCount; i++)
        {
            ImageViewCreateInfo layerView = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _pointShadowImage,
                ViewType = ImageViewType.Type2D,
                Format = _depthFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1)
            };
            if (_vk.CreateImageView(_device, &layerView, null, out _pointShadowLayerViews[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateImageView(point shadow layer) failed.");
        }

        _pointShadowLayout = ImageLayout.Undefined;
    }

    private void DestroyPointShadowPlaceholderResources()
    {
        for (int i = 0; i < _pointShadowLayerViews.Length; i++)
        {
            if (_pointShadowLayerViews[i].Handle != 0)
            {
                _vk.DestroyImageView(_device, _pointShadowLayerViews[i], null);
                _pointShadowLayerViews[i] = default;
            }
        }
        if (_pointShadowView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _pointShadowView, null);
            _pointShadowView = default;
        }
        if (_pointShadowImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _pointShadowImage, null);
            _pointShadowImage = default;
        }
        if (_pointShadowMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _pointShadowMemory, null);
            _pointShadowMemory = default;
        }

        _pointShadowLayout = ImageLayout.Undefined;
    }

    private void DestroySpotShadowPlaceholderResources()
    {
        for (int i = 0; i < _spotShadowLayerViews.Length; i++)
        {
            if (_spotShadowLayerViews[i].Handle != 0)
            {
                _vk.DestroyImageView(_device, _spotShadowLayerViews[i], null);
                _spotShadowLayerViews[i] = default;
            }
        }
        if (_spotShadowView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _spotShadowView, null);
            _spotShadowView = default;
        }
        if (_spotShadowImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _spotShadowImage, null);
            _spotShadowImage = default;
        }
        if (_spotShadowMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _spotShadowMemory, null);
            _spotShadowMemory = default;
        }

        _spotShadowLayout = ImageLayout.Undefined;
    }

    private void DestroyResources()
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

            DestroyPipelines();
        }

        if (_colorView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _colorView, null);
            _colorView = default;
        }

        if (_colorImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _colorImage, null);
            _colorImage = default;
        }

        if (_colorMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _colorMemory, null);
            _colorMemory = default;
        }

        if (_depthView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _depthView, null);
            _depthView = default;
        }

        if (_depthImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _depthImage, null);
            _depthImage = default;
        }

        if (_depthMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _depthMemory, null);
            _depthMemory = default;
        }

        _colorLayout = ImageLayout.Undefined;
        _depthLayout = ImageLayout.Undefined;
    }

    private void CreateSamplerIfNeeded()
    {
        if (_sampler.Handle != 0)
            return;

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

        if (_vk.CreateSampler(_device, &samplerInfo, null, out _sampler) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler failed.");
    }

    private void CreateColorTarget(uint width, uint height)
    {
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = _format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _colorImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage failed.");

        _vk.GetImageMemoryRequirements(_device, _colorImage, out var memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _colorMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory failed.");

        _vk.BindImageMemory(_device, _colorImage, _colorMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _colorImage,
            ViewType = ImageViewType.Type2D,
            Format = _format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _colorView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView failed.");

        _colorLayout = ImageLayout.Undefined;
    }

    private void CreateDepthTarget(uint width, uint height)
    {
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = _depthFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _depthImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(depth) failed.");

        _vk.GetImageMemoryRequirements(_device, _depthImage, out var memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _depthMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(depth) failed.");

        _vk.BindImageMemory(_device, _depthImage, _depthMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _depthImage,
            ViewType = ImageViewType.Type2D,
            Format = _depthFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _depthView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(depth) failed.");

        _depthLayout = ImageLayout.Undefined;
    }

    private void CreateRenderPassIfNeeded()
    {
        if (_renderPass.Handle != 0)
            return;

        AttachmentDescription* attachments = stackalloc AttachmentDescription[2];

        attachments[0] = new AttachmentDescription
        {
            Format = _format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ColorAttachmentOptimal,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        attachments[1] = new AttachmentDescription
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
        };

        AttachmentReference colorRef = new(0, ImageLayout.ColorAttachmentOptimal);
        AttachmentReference depthRef = new(1, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
            PDepthStencilAttachment = &depthRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit
        };

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 2,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rp, null, out _renderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass(viewport) failed.");
    }

    private void CreateFramebuffer()
    {
        if (_framebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _framebuffer, null);
            _framebuffer = default;
        }

        ImageView* at = stackalloc ImageView[2];
        at[0] = _colorView;
        at[1] = _depthView;

        FramebufferCreateInfo fb = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 2,
            PAttachments = at,
            Width = _width,
            Height = _height,
            Layers = 1
        };

        if (_vk.CreateFramebuffer(_device, &fb, null, out _framebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer(viewport) failed.");
    }

    private void EnsurePipelines()
    {
        bool hasAllFramebuffers = true;
        for (int i = 0; i < _shadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _shadowFramebuffers[i].Handle != 0;

        bool hasAllSpotFramebuffers = true;
        for (int i = 0; i < _spotShadowFramebuffers.Length; i++)
            hasAllSpotFramebuffers &= _spotShadowFramebuffers[i].Handle != 0;

        bool hasAllPointFramebuffers = true;
        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
            hasAllPointFramebuffers &= _pointShadowFramebuffers[i].Handle != 0;

        if (_pipelineLayout.Handle != 0 && _pipelineStride8.Handle != 0 && _pipelineStride12.Handle != 0 &&
            _shadowPipelineLayout.Handle != 0 && _shadowPipelineStride8.Handle != 0 && _shadowPipelineStride12.Handle != 0 &&
            _shadowRenderPass.Handle != 0 && hasAllFramebuffers &&
            _spotShadowPipelineLayout.Handle != 0 && _spotShadowPipelineStride8.Handle != 0 && _spotShadowPipelineStride12.Handle != 0 &&
            _spotShadowRenderPass.Handle != 0 && hasAllSpotFramebuffers &&
            _pointShadowPipelineLayout.Handle != 0 && _pointShadowPipelineStride8.Handle != 0 && _pointShadowPipelineStride12.Handle != 0 &&
            _pointShadowRenderPass.Handle != 0 && hasAllPointFramebuffers)
            return;

        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        CreatePipelineLayoutIfNeeded();

        EnsureShadowPassResources();
        EnsureShadowPipelines();

        EnsureSpotShadowPassResources();
        EnsureSpotShadowPipelines();

        EnsurePointShadowPassResources();
        EnsurePointShadowPipelines();

        if (_pipelineStride8.Handle == 0)
            _pipelineStride8 = CreatePipelineForStride(8);
        if (_pipelineStride12.Handle == 0)
            _pipelineStride12 = CreatePipelineForStride(12);
    }

    private static Vector4 CalculateCascadeSplits(float nearPlane, float farPlane)
    {
        float lambda = 0.95f;
        float[] splits = new float[CascadeCount + 1];
        splits[0] = nearPlane;
        splits[CascadeCount] = farPlane;

        for (int i = 1; i < CascadeCount; i++)
        {
            float ratio = (float)i / CascadeCount;
            float logSplit = nearPlane * global::System.MathF.Pow(farPlane / nearPlane, ratio);
            float uniformSplit = nearPlane + (farPlane - nearPlane) * ratio;
            splits[i] = lambda * logSplit + (1.0f - lambda) * uniformSplit;
        }

        return new Vector4(splits[1], splits[2], splits[3], splits[4]);
    }

    private Matrix4 ComputeDirectionalLightViewProjection(Camera camera, Vector3 lightDir, MeshRenderer[]? renderers, float nearSplit, float farSplit, out float orthoSize)
    {
        Vector3 dir = lightDir.Normalized();
        Vector3 up = global::System.MathF.Abs(Vector3.Dot(dir, Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;

        float fov = camera.FOV;
        float aspect = camera.AspectRatio;
        float tanHalfFov = MathF.Tan(fov * 0.5f);

        if (farSplit <= nearSplit)
            farSplit = nearSplit + 1.0f;

        Vector3[] frustumCorners = new Vector3[8];

        float nearHeight = tanHalfFov * nearSplit;
        float nearWidth = nearHeight * aspect;
        float farHeight = tanHalfFov * farSplit;
        float farWidth = farHeight * aspect;

        Vector3 nearCenter = camera.Position + camera.Forward * nearSplit;
        Vector3 farCenter = camera.Position + camera.Forward * farSplit;

        frustumCorners[0] = nearCenter + camera.Right * nearWidth + camera.Up * nearHeight;
        frustumCorners[1] = nearCenter + camera.Right * nearWidth - camera.Up * nearHeight;
        frustumCorners[2] = nearCenter - camera.Right * nearWidth + camera.Up * nearHeight;
        frustumCorners[3] = nearCenter - camera.Right * nearWidth - camera.Up * nearHeight;
        frustumCorners[4] = farCenter + camera.Right * farWidth + camera.Up * farHeight;
        frustumCorners[5] = farCenter + camera.Right * farWidth - camera.Up * farHeight;
        frustumCorners[6] = farCenter - camera.Right * farWidth + camera.Up * farHeight;
        frustumCorners[7] = farCenter - camera.Right * farWidth - camera.Up * farHeight;

        Vector3 frustumCenter = Vector3.Zero;
        for (int i = 0; i < 8; i++)
            frustumCenter += frustumCorners[i];
        frustumCenter /= 8.0f;

        Vector3 lightPos = frustumCenter;
        Vector3 target = frustumCenter + dir;

        Matrix4 lightView = Matrix4.CreateLookAt(lightPos, target, up);

        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;

        for (int i = 0; i < 8; i++)
        {
            Vector4 cornerLS = lightView * new Vector4(frustumCorners[i], 1.0f);
            if (cornerLS.X < minX) minX = cornerLS.X;
            if (cornerLS.X > maxX) maxX = cornerLS.X;
            if (cornerLS.Y < minY) minY = cornerLS.Y;
            if (cornerLS.Y > maxY) maxY = cornerLS.Y;
            if (cornerLS.Z < minZ) minZ = cornerLS.Z;
            if (cornerLS.Z > maxZ) maxZ = cornerLS.Z;
        }

        if (renderers != null)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null || r.Mesh == null)
                    continue;

                var (lmin, lmax) = r.Mesh.GetBoundingBox();

                Vector3[] corners = new Vector3[8];
                corners[0] = new Vector3(lmin.X, lmin.Y, lmin.Z);
                corners[1] = new Vector3(lmax.X, lmin.Y, lmin.Z);
                corners[2] = new Vector3(lmin.X, lmax.Y, lmin.Z);
                corners[3] = new Vector3(lmax.X, lmax.Y, lmin.Z);
                corners[4] = new Vector3(lmin.X, lmin.Y, lmax.Z);
                corners[5] = new Vector3(lmax.X, lmin.Y, lmax.Z);
                corners[6] = new Vector3(lmin.X, lmax.Y, lmax.Z);
                corners[7] = new Vector3(lmax.X, lmax.Y, lmax.Z);

                float casterMinDepth = float.MaxValue;
                float casterMaxDepth = float.MinValue;

                for (int k = 0; k < 8; k++)
                {
                    Vector4 ws4 = r.Transform.WorldMatrix * new Vector4(corners[k], 1.0f);
                    Vector4 vs4 = camera.ViewMatrix * ws4;
                    float d = -vs4.Z;
                    if (d < casterMinDepth) casterMinDepth = d;
                    if (d > casterMaxDepth) casterMaxDepth = d;
                }

                const float depthMarginNear = 10.0f;
                const float depthMarginFar = 50.0f;
                if (casterMaxDepth < nearSplit - depthMarginNear || casterMinDepth > farSplit + depthMarginFar)
                    continue;

                for (int k = 0; k < 8; k++)
                {
                    Vector4 ws4 = r.Transform.WorldMatrix * new Vector4(corners[k], 1.0f);
                    Vector4 ls = lightView * ws4;
                    if (ls.X < minX) minX = ls.X;
                    if (ls.X > maxX) maxX = ls.X;
                    if (ls.Y < minY) minY = ls.Y;
                    if (ls.Y > maxY) maxY = ls.Y;
                    if (ls.Z < minZ) minZ = ls.Z;
                    if (ls.Z > maxZ) maxZ = ls.Z;
                }
            }
        }

        float orthoWidth = maxX - minX;
        float orthoHeight = maxY - minY;
        orthoSize = global::System.Math.Max(orthoWidth, orthoHeight);
        if (orthoSize < 0.1f)
            orthoSize = 100.0f;

        float padding = global::System.Math.Max(orthoSize * 0.15f, 10.0f);
        orthoSize += padding * 2.0f;

        float texelSize = orthoSize / _shadowMapSize;

        float centerX = (minX + maxX) * 0.5f;
        float centerY = (minY + maxY) * 0.5f;

        minX = (float)global::System.Math.Floor((centerX - orthoSize * 0.5f) / texelSize) * texelSize;
        minY = (float)global::System.Math.Floor((centerY - orthoSize * 0.5f) / texelSize) * texelSize;
        maxX = (float)global::System.Math.Ceiling((centerX + orthoSize * 0.5f) / texelSize) * texelSize;
        maxY = (float)global::System.Math.Ceiling((centerY + orthoSize * 0.5f) / texelSize) * texelSize;

        orthoWidth = maxX - minX;
        orthoHeight = maxY - minY;
        orthoSize = global::System.Math.Max(orthoWidth, orthoHeight);

        float zRange = maxZ - minZ;
        float zPadding = global::System.Math.Max(zRange * 0.25f, 120.0f);
        float orthoNear = minZ - zPadding;
        float orthoFar = maxZ + zPadding;

        if (orthoNear >= orthoFar)
        {
            float zCenter = (minZ + maxZ) * 0.5f;
            orthoNear = zCenter - 100.0f;
            orthoFar = zCenter + 100.0f;
        }

        Vector4 snappedCenter4 = lightView.Inverse() * new Vector4((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f, 1.0f);
        Vector3 snappedCenter = new Vector3(snappedCenter4.X, snappedCenter4.Y, snappedCenter4.Z);
        lightView = Matrix4.CreateLookAt(snappedCenter, snappedCenter + dir, up);

        Matrix4 proj = Matrix4.CreateOrthographicReversedZ(orthoSize, orthoSize, orthoNear, orthoFar);
        return proj * lightView;
    }

    private void SetShadowMapSize(uint size)
    {
        size = (uint)global::System.Math.Max(1, (int)size);
        if (_shadowMapSize == size)
            return;

        _shadowMapSize = size;
        DestroyShadowPassResources();
        DestroyShadowPlaceholderResources();
    }

    private void EnsureShadowPassResources()
    {
        EnsureShadowPlaceholder();

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _shadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _shadowFramebuffers[i].Handle != 0;

        if (_shadowRenderPass.Handle != 0 && hasAllFramebuffers)
            return;

        for (int i = 0; i < _shadowFramebuffers.Length; i++)
        {
            if (_shadowFramebuffers[i].Handle != 0)
            {
                _vk.DestroyFramebuffer(_device, _shadowFramebuffers[i], null);
                _shadowFramebuffers[i] = default;
            }
        }
        if (_shadowRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _shadowRenderPass, null);
            _shadowRenderPass = default;
        }

        AttachmentDescription depthAtt = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        AttachmentReference depthRef = new(0, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 0,
            PColorAttachments = null,
            PDepthStencilAttachment = &depthRef
        };

        SubpassDependency dep = new()
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit
        };

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAtt,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dep
        };

        if (_vk.CreateRenderPass(_device, &rp, null, out _shadowRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass(shadow) failed.");

        for (int i = 0; i < CascadeCount; i++)
        {
            ImageView* at = stackalloc ImageView[1];
            at[0] = _shadowLayerViews[i].Handle != 0 ? _shadowLayerViews[i] : _shadowView;
            FramebufferCreateInfo fb = new()
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _shadowRenderPass,
                AttachmentCount = 1,
                PAttachments = at,
                Width = _shadowMapSize,
                Height = _shadowMapSize,
                Layers = 1
            };

            if (_vk.CreateFramebuffer(_device, &fb, null, out _shadowFramebuffers[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateFramebuffer(shadow) failed.");
        }
    }

    private void EnsureShadowPipelines()
    {
        if (_shadowPipelineLayout.Handle != 0 && _shadowPipelineStride8.Handle != 0 && _shadowPipelineStride12.Handle != 0)
            return;

        CompileShadowShaderIfNeeded();
        CreateShadowPipelineLayoutIfNeeded();

        if (_shadowPipelineStride8.Handle == 0)
            _shadowPipelineStride8 = CreateShadowPipelineForStride(8);
        if (_shadowPipelineStride12.Handle == 0)
            _shadowPipelineStride12 = CreateShadowPipelineForStride(12);
    }

    private void CompileShadowShaderIfNeeded()
    {
        if (_shadowVsSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    row_major float4x4 gViewProjection;
    row_major float4x4 gView;
    row_major float4x4 gLightViewProjection0;
    row_major float4x4 gLightViewProjection1;
    row_major float4x4 gLightViewProjection2;
    row_major float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
};

struct PushConstants
{
    row_major float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
};
[[vk::push_constant]] PushConstants gPush;

row_major float4x4 GetLightVP(uint c)
{
    if (c == 0) return gLightViewProjection0;
    if (c == 1) return gLightViewProjection1;
    if (c == 2) return gLightViewProjection2;
    return gLightViewProjection3;
}

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 TexCoord : TEXCOORD0;
    float4 Tangent : TANGENT;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    o.PositionCS = mul(GetLightVP(gPush.CascadeIndex), posWS);
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_Shadow_VS");
        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer Shadow VS compile failed: {vs.Diagnostics}");
        _shadowVsSpirv = vs.Binary;
    }

    private void EnsureSpotShadowPipelines()
    {
        if (_spotShadowPipelineLayout.Handle != 0 && _spotShadowPipelineStride8.Handle != 0 && _spotShadowPipelineStride12.Handle != 0)
            return;

        CompileSpotShadowShaderIfNeeded();
        CreateSpotShadowPipelineLayoutIfNeeded();

        if (_spotShadowPipelineStride8.Handle == 0)
            _spotShadowPipelineStride8 = CreateSpotShadowPipelineForStride(8);
        if (_spotShadowPipelineStride12.Handle == 0)
            _spotShadowPipelineStride12 = CreateSpotShadowPipelineForStride(12);
    }

    private void CompileSpotShadowShaderIfNeeded()
    {
        if (_spotShadowVsSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    row_major float4x4 gViewProjection;
    row_major float4x4 gView;
    row_major float4x4 gLightViewProjection0;
    row_major float4x4 gLightViewProjection1;
    row_major float4x4 gLightViewProjection2;
    row_major float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
};

struct SpotShadowMatrixGpu
{
    row_major float4x4 ViewProjection;
};
[[vk::binding(8, 0)]] StructuredBuffer<SpotShadowMatrixGpu> gSpotShadowMatrices;

Texture2DArray<float> gPointShadowMap : register(t9);

struct PointShadowMatrixGpu
{
    row_major float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

struct PushConstants
{
    row_major float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
};
[[vk::push_constant]] PushConstants gPush;

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 TexCoord : TEXCOORD0;
    float4 Tangent : TANGENT;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    o.PositionCS = mul(gSpotShadowMatrices[gPush.CascadeIndex].ViewProjection, posWS);
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_SpotShadow_VS");
        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer Spot Shadow VS compile failed: {vs.Diagnostics}");
        _spotShadowVsSpirv = vs.Binary;
    }

    private void CreateSpotShadowPipelineLayoutIfNeeded()
    {
        if (_spotShadowPipelineLayout.Handle != 0)
            return;

        PushConstantRange push = new()
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Offset = 0,
            Size = (uint)sizeof(PushConstants)
        };

        DescriptorSetLayout setLayout = _descriptorSetLayout;
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };

        if (_vk.CreatePipelineLayout(_device, &info, null, out _spotShadowPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout(spot shadow) failed.");
    }

    private void CreateSpotShadowShaderModulesIfNeeded()
    {
        if (_spotShadowVsModule.Handle != 0)
            return;
        if (_spotShadowVsSpirv == null)
            throw new InvalidOperationException("Spot shadow shader not compiled.");
        _spotShadowVsModule = CreateShaderModule(_spotShadowVsSpirv);
    }

    private Pipeline CreateSpotShadowPipelineForStride(int strideFloats)
    {
        CreateSpotShadowShaderModulesIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        try
        {
            PipelineShaderStageCreateInfo stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _spotShadowVsModule, PName = (byte*)entry };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)(strideFloats * 4),
                InputRate = VertexInputRate.Vertex
            };

            int attrCount = strideFloats == 12 ? 4 : 3;
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[attrCount];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
            if (attrCount == 4)
                attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = (uint)attrCount,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            PipelineViewportStateCreateInfo vp = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };

            PipelineRasterizationStateCreateInfo rs = new()
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                DepthBiasEnable = true,
                DepthBiasConstantFactor = -2.0f,
                DepthBiasSlopeFactor = -3.0f,
                DepthBiasClamp = 0.0f,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.GreaterOrEqual
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 0,
                PAttachments = null
            };

            DynamicState* dyn = stackalloc DynamicState[2];
            dyn[0] = DynamicState.Viewport;
            dyn[1] = DynamicState.Scissor;
            PipelineDynamicStateCreateInfo dynInfo = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dyn
            };

            GraphicsPipelineCreateInfo gp = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 1,
                PStages = &stage,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vp,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _spotShadowPipelineLayout,
                RenderPass = _spotShadowRenderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(spot shadow) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
        }
    }

    private void CreateShadowPipelineLayoutIfNeeded()
    {
        if (_shadowPipelineLayout.Handle != 0)
            return;

        PushConstantRange push = new()
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Offset = 0,
            Size = (uint)sizeof(PushConstants)
        };

        DescriptorSetLayout setLayout = _descriptorSetLayout;
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };

        if (_vk.CreatePipelineLayout(_device, &info, null, out _shadowPipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout(shadow) failed.");
    }

    private void CreateShadowShaderModulesIfNeeded()
    {
        if (_shadowVsModule.Handle != 0)
            return;
        if (_shadowVsSpirv == null)
            throw new InvalidOperationException("Shadow shader not compiled.");
        _shadowVsModule = CreateShaderModule(_shadowVsSpirv);
    }

    private Pipeline CreateShadowPipelineForStride(int strideFloats)
    {
        CreateShadowShaderModulesIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        try
        {
            PipelineShaderStageCreateInfo stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _shadowVsModule, PName = (byte*)entry };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)(strideFloats * 4),
                InputRate = VertexInputRate.Vertex
            };

            int attrCount = strideFloats == 12 ? 4 : 3;
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[attrCount];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
            if (attrCount == 4)
                attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = (uint)attrCount,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            PipelineViewportStateCreateInfo vp = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
            };

            PipelineRasterizationStateCreateInfo rs = new()
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                DepthBiasEnable = true,
                DepthBiasConstantFactor = -2.0f,
                DepthBiasSlopeFactor = -3.0f,
                DepthBiasClamp = 0.0f,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.GreaterOrEqual
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 0,
                PAttachments = null
            };

            DynamicState* dyn = stackalloc DynamicState[2];
            dyn[0] = DynamicState.Viewport;
            dyn[1] = DynamicState.Scissor;
            PipelineDynamicStateCreateInfo dynInfo = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dyn
            };

            GraphicsPipelineCreateInfo gp = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 1,
                PStages = &stage,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vp,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _shadowPipelineLayout,
                RenderPass = _shadowRenderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(shadow) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
        }
    }

    private void RecordShadowPass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        if (_shadowImage.Handle == 0 || _shadowView.Handle == 0 || _shadowRenderPass.Handle == 0)
            return;
        if (_shadowPipelineLayout.Handle == 0 || _shadowPipelineStride8.Handle == 0 || _shadowPipelineStride12.Handle == 0)
            return;

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _shadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _shadowFramebuffers[i].Handle != 0;
        if (!hasAllFramebuffers)
            return;

        TransitionShadow(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        for (uint cascade = 0; cascade < CascadeCount; cascade++)
        {
            ClearValue clear = new();
            clear.DepthStencil = new ClearDepthStencilValue(0.0f, 0);

            RenderPassBeginInfo rp = new()
            {
                SType = StructureType.RenderPassBeginInfo,
                RenderPass = _shadowRenderPass,
                Framebuffer = _shadowFramebuffers[cascade],
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_shadowMapSize, _shadowMapSize)),
                ClearValueCount = 1,
                PClearValues = &clear
            };

            _vk.CmdBeginRenderPass(cmd, &rp, SubpassContents.Inline);

            Viewport vp = new(0f, 0f, _shadowMapSize, _shadowMapSize, 0f, 1f);
            _vk.CmdSetViewport(cmd, 0, 1, &vp);
            Rect2D sc = new(new Offset2D(0, 0), new Extent2D(_shadowMapSize, _shadowMapSize));
            _vk.CmdSetScissor(cmd, 0, 1, &sc);

            DescriptorSet ds = _descriptorSet;

            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null || !r.Enabled || r.GameObject?.Active != true)
                        continue;
                    if (r.Transform == null || r.Mesh == null)
                        continue;

                    if (!TryGetOrCreateMeshGpu(r.Mesh, out var mg))
                        continue;

                    Pipeline p = mg.StrideFloats == 12 ? _shadowPipelineStride12 : _shadowPipelineStride8;
                    if (p.Handle == 0)
                        continue;

                    _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _shadowPipelineLayout, 0, 1, &ds, 0, null);

                    VkBuffer vb = mg.VertexBuffer;
                    ulong vbOffset = 0;
                    _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                    PushConstants pc = new();
                    pc.Model = r.Transform.WorldMatrix;
                    pc.BaseColor = Vector4.One;
                    pc.CascadeIndex = cascade;
                    _vk.CmdPushConstants(cmd, _shadowPipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(PushConstants), &pc);

                    if (mg.HasIndex)
                    {
                        _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                        _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                    }
                    else
                    {
                        _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
                    }
                }
            }

            _vk.CmdEndRenderPass(cmd);
        }

        // Generate mip levels for VSM-style adaptive filtering
        if (_useVsm && _shadowMipLevels > 1)
            GenerateShadowMips(cmd);

        _shadowLayout = ImageLayout.DepthStencilReadOnlyOptimal;
    }

    private void GenerateShadowMips(CommandBuffer cmd)
    {
        // Transition all mip levels to transfer destination
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
            OldLayout = ImageLayout.DepthStencilAttachmentOptimal,
            NewLayout = ImageLayout.TransferSrcOptimal,
            Image = _shadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, CascadeCount)
        };

        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit, 
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &barrier);

        // Generate mip levels using blit (depth format doesn't support linear filtering, use nearest)
        for (uint layer = 0; layer < CascadeCount; layer++)
        {
            for (uint mip = 1; mip < _shadowMipLevels; mip++)
            {
                uint srcWidth = (uint)global::System.Math.Max(1, (int)(_shadowMapSize >> (int)(mip - 1)));
                uint srcHeight = (uint)global::System.Math.Max(1, (int)(_shadowMapSize >> (int)(mip - 1)));
                uint dstWidth = (uint)global::System.Math.Max(1, (int)(_shadowMapSize >> (int)mip));
                uint dstHeight = (uint)global::System.Math.Max(1, (int)(_shadowMapSize >> (int)mip));

                // Transition destination mip to transfer dst
                ImageMemoryBarrier dstBarrier = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = 0,
                    DstAccessMask = AccessFlags.TransferWriteBit,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.TransferDstOptimal,
                    Image = _shadowImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, mip, 1, layer, 1)
                };
                _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &dstBarrier);

                // Blit from previous mip
                Offset3D[] srcOffsets = { new Offset3D(0, 0, 0), new Offset3D((int)srcWidth, (int)srcHeight, 1) };
                Offset3D[] dstOffsets = { new Offset3D(0, 0, 0), new Offset3D((int)dstWidth, (int)dstHeight, 1) };
                
                ImageBlit blit = new()
                {
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, mip - 1, layer, 1),
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, mip, layer, 1)
                };
                blit.SrcOffsets[0] = srcOffsets[0];
                blit.SrcOffsets[1] = srcOffsets[1];
                blit.DstOffsets[0] = dstOffsets[0];
                blit.DstOffsets[1] = dstOffsets[1];

                _vk.CmdBlitImage(cmd, _shadowImage, ImageLayout.TransferSrcOptimal, 
                    _shadowImage, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Nearest);

                // Transition destination to transfer src for next level
                ImageMemoryBarrier srcBarrier = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit,
                    OldLayout = ImageLayout.TransferDstOptimal,
                    NewLayout = ImageLayout.TransferSrcOptimal,
                    Image = _shadowImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, mip, 1, layer, 1)
                };
                _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &srcBarrier);
            }
        }

        // Transition all mip levels to shader read
        ImageMemoryBarrier finalBarrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            OldLayout = ImageLayout.TransferSrcOptimal,
            NewLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            Image = _shadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, _shadowMipLevels, 0, CascadeCount)
        };
        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &finalBarrier);
    }

    private void TransitionShadow(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_shadowLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.EarlyFragmentTestsBit;

        if (_shadowLayout == ImageLayout.DepthStencilReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (_shadowLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            srcAccess = AccessFlags.DepthStencilAttachmentWriteBit;
            srcStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (_shadowLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }

        if (newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            dstAccess = AccessFlags.DepthStencilAttachmentWriteBit;
            dstStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (newLayout == ImageLayout.DepthStencilReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _shadowLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _shadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, CascadeCount)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _shadowLayout = newLayout;
    }

    private void TransitionSpotShadow(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_spotShadowLayout == newLayout)
            return;

        if (_spotShadowImage.Handle == 0)
            return;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = _spotShadowLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _spotShadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, SpotShadowMaxLights)
        };

        PipelineStageFlags srcStage;
        PipelineStageFlags dstStage;

        if (_spotShadowLayout == ImageLayout.DepthStencilReadOnlyOptimal && newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
            dstStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (_spotShadowLayout == ImageLayout.DepthStencilAttachmentOptimal && newLayout == ImageLayout.DepthStencilReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.LateFragmentTestsBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }
        else
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
            dstStage = PipelineStageFlags.BottomOfPipeBit;
        }

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _spotShadowLayout = newLayout;
    }

    private void TransitionPointShadow(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_pointShadowLayout == newLayout)
            return;

        if (_pointShadowImage.Handle == 0)
            return;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = _pointShadowLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _pointShadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, (uint)(PointShadowMaxLights * 6))
        };

        PipelineStageFlags srcStage;
        PipelineStageFlags dstStage;

        if (_pointShadowLayout == ImageLayout.DepthStencilReadOnlyOptimal && newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
            dstStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (_pointShadowLayout == ImageLayout.DepthStencilAttachmentOptimal && newLayout == ImageLayout.DepthStencilReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.LateFragmentTestsBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }
        else
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
            dstStage = PipelineStageFlags.BottomOfPipeBit;
        }

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _pointShadowLayout = newLayout;
    }

    private void RecordSpotShadowPass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        if (_spotShadowLightCount <= 0)
            return;
        if (renderers == null)
            return;

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _spotShadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _spotShadowFramebuffers[i].Handle != 0;
        if (!hasAllFramebuffers)
            return;

        TransitionSpotShadow(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue clear = new();
        clear.DepthStencil = new ClearDepthStencilValue(0.0f, 0);

        for (uint layer = 0; layer < (uint)_spotShadowLightCount; layer++)
        {
            RenderPassBeginInfo rp = new()
            {
                SType = StructureType.RenderPassBeginInfo,
                RenderPass = _spotShadowRenderPass,
                Framebuffer = _spotShadowFramebuffers[layer],
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_spotShadowMapSize, _spotShadowMapSize)),
                ClearValueCount = 1,
                PClearValues = &clear
            };

            _vk.CmdBeginRenderPass(cmd, &rp, SubpassContents.Inline);

            Viewport vp = new(0f, 0f, _spotShadowMapSize, _spotShadowMapSize, 0f, 1f);
            _vk.CmdSetViewport(cmd, 0, 1, &vp);
            Rect2D sc = new(new Offset2D(0, 0), new Extent2D(_spotShadowMapSize, _spotShadowMapSize));
            _vk.CmdSetScissor(cmd, 0, 1, &sc);

            DescriptorSet ds = _descriptorSet;

            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null || r.Mesh == null)
                    continue;

                if (!TryGetOrCreateMeshGpu(r.Mesh, out var mg))
                    continue;

                Pipeline p = mg.StrideFloats == 12 ? _spotShadowPipelineStride12 : _spotShadowPipelineStride8;
                if (p.Handle == 0)
                    continue;

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _spotShadowPipelineLayout, 0, 1, &ds, 0, null);

                VkBuffer vb = mg.VertexBuffer;
                ulong vbOffset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                PushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;
                pc.BaseColor = Vector4.One;
                pc.CascadeIndex = layer;
                _vk.CmdPushConstants(cmd, _spotShadowPipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(PushConstants), &pc);

                if (mg.HasIndex)
                {
                    _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                }
                else
                {
                    _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
                }
            }

            _vk.CmdEndRenderPass(cmd);
        }

        _spotShadowLayout = ImageLayout.DepthStencilReadOnlyOptimal;
    }

    private void RecordPointShadowPass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        if (_pointShadowLightCount <= 0)
            return;
        if (renderers == null)
            return;

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _pointShadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _pointShadowFramebuffers[i].Handle != 0;
        if (!hasAllFramebuffers)
            return;

        TransitionPointShadow(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue clear = new();
        clear.DepthStencil = new ClearDepthStencilValue(0.0f, 0);

        DescriptorSet ds = _descriptorSet;

        for (uint layer = 0; layer < (uint)(_pointShadowLightCount * 6); layer++)
        {
            RenderPassBeginInfo rp = new()
            {
                SType = StructureType.RenderPassBeginInfo,
                RenderPass = _pointShadowRenderPass,
                Framebuffer = _pointShadowFramebuffers[layer],
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_pointShadowMapSize, _pointShadowMapSize)),
                ClearValueCount = 1,
                PClearValues = &clear
            };

            _vk.CmdBeginRenderPass(cmd, &rp, SubpassContents.Inline);

            Viewport vp = new(0f, 0f, _pointShadowMapSize, _pointShadowMapSize, 0f, 1f);
            _vk.CmdSetViewport(cmd, 0, 1, &vp);
            Rect2D sc = new(new Offset2D(0, 0), new Extent2D(_pointShadowMapSize, _pointShadowMapSize));
            _vk.CmdSetScissor(cmd, 0, 1, &sc);

            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.Enabled || r.GameObject?.Active != true)
                    continue;
                if (r.Transform == null || r.Mesh == null)
                    continue;

                if (!TryGetOrCreateMeshGpu(r.Mesh, out var mg))
                    continue;

                Pipeline p = mg.StrideFloats == 12 ? _pointShadowPipelineStride12 : _pointShadowPipelineStride8;
                if (p.Handle == 0)
                    continue;

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pointShadowPipelineLayout, 0, 1, &ds, 0, null);

                VkBuffer vb = mg.VertexBuffer;
                ulong vbOffset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                PushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;
                pc.BaseColor = Vector4.One;
                pc.CascadeIndex = layer;
                _vk.CmdPushConstants(cmd, _pointShadowPipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(PushConstants), &pc);

                if (mg.HasIndex)
                {
                    _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                }
                else
                {
                    _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
                }
            }

            _vk.CmdEndRenderPass(cmd);
        }

        _pointShadowLayout = ImageLayout.DepthStencilReadOnlyOptimal;
    }

    private void CompileShadersIfNeeded()
    {
        if (_vsSpirv != null && _psSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    row_major float4x4 gViewProjection;
    row_major float4x4 gView;
    row_major float4x4 gLightViewProjection0;
    row_major float4x4 gLightViewProjection1;
    row_major float4x4 gLightViewProjection2;
    row_major float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
};

Texture2DArray<float> gShadowMap : register(t1);
SamplerComparisonState gShadowCmpSampler : register(s2);
SamplerState gShadowSampler : register(s3);

Texture2DArray<float> gSpotShadowMap : register(t7);

struct SpotShadowMatrixGpu
{
    row_major float4x4 ViewProjection;
};
[[vk::binding(8, 0)]] StructuredBuffer<SpotShadowMatrixGpu> gSpotShadowMatrices;

Texture2DArray<float> gPointShadowMap : register(t9);

struct PointShadowMatrixGpu
{
    row_major float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

struct LightGpu
{
    float4 PositionType;
    float4 DirectionSpot;
    float4 ColorRange;
    float4 Shadow;
};

struct ClusterGpu
{
    uint Offset;
    uint Count;
};

[[vk::binding(4, 0)]] StructuredBuffer<LightGpu> gLights;
[[vk::binding(5, 0)]] StructuredBuffer<ClusterGpu> gClusters;
[[vk::binding(6, 0)]] StructuredBuffer<uint> gLightIndices;

// Poisson disk samples for improved PCSS quality
static const float2 kPoissonDisk[16] = {
    float2(-0.94201624, -0.39906216), float2(0.94558609, -0.76890725),
    float2(-0.27461355, -0.95271363), float2(0.17962389, -0.98232847),
    float2(-0.94288931, 0.33035251), float2(-0.59826149, -0.80113866),
    float2(0.04917369, 0.94998652), float2(0.80901743, 0.58734847),
    float2(-0.80114732, 0.59821122), float2(0.30900346, 0.95102531),
    float2(0.58732043, -0.80902942), float2(-0.58742043, 0.80903242),
    float2(0.58802421, 0.80897512), float2(-0.30903892, -0.95103847),
    float2(-0.04917369, -0.94998652), float2(0.39906216, 0.94201624)
};

// Interleaved gradient noise for temporal variation
float InterleavedGradientNoise(float2 pixelCoord)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    return frac(magic.z * frac(dot(pixelCoord, magic.xy)));
}

float SampleSpotShadow(float4 posWS, float3 normalWS, float3 lightDirWS, uint shadowIndex, float texel)
{
    row_major float4x4 lightVP = gSpotShadowMatrices[shadowIndex].ViewProjection;

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    float3 ndc = sc.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float depth = ndc.z;
    float texelUv = gShadowParams.w;
    
    // Receiver plane depth bias (reduces peter panning)
    float2 dzduv = float2(ddx(depth), ddy(depth));
    float bias = gShadowParams.y;
    
    // Normal bias - offset along normal in world space
    float3 L = normalize(lightDirWS);
    float ndotl = saturate(dot(normalWS, L));
    
    // Reduce bias for surfaces facing the light
    float slopeBias = (1.0 - ndotl) * bias * 4.0;
    
    // Subtract bias to push shadows towards the light (fixes peter panning)
    float refDepth = depth - bias - slopeBias;

    float lightSizeTexelsLocal = max(1.0, min(gShadowParams.z * (texelUv / max(texel, 1e-6)), 32.0));

    // Blocker search with Poisson disk
    float blockerSearchTexels = min(max(lightSizeTexelsLocal * 0.5, 2.0), 12.0);
    float searchStepUv = texelUv * blockerSearchTexels;
    float blockerSum = 0.0;
    float blockerCount = 0.0;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 offset = kPoissonDisk[i] * searchStepUv;
        float d = gSpotShadowMap.SampleLevel(gShadowSampler, float3(uv + offset, (float)shadowIndex), 0);
        if (d > refDepth)
        {
            blockerSum += d;
            blockerCount += 1.0;
        }
    }

    float filterRadius;
    if (blockerCount < 0.5)
    {
        // No blockers found: fall back to constant-radius PCF (prevents shadows disappearing)
        filterRadius = max(texelUv, lightSizeTexelsLocal * texelUv);
    }
    else
    {
        float avgBlocker = blockerSum / blockerCount;
        float penumbra = saturate((avgBlocker - refDepth) / max(avgBlocker, 1e-4));
        filterRadius = max(texelUv * 1.0, penumbra * (lightSizeTexelsLocal * texelUv));
    }

    // Noise for temporal variation
    float2 pixelCoord = uv * gScreenParams.xy;
    float noise = InterleavedGradientNoise(pixelCoord) * 6.28318530718;
    float2 rotOffset = float2(cos(noise), sin(noise)) * filterRadius;

    // 16-tap PCF with rotated Poisson disk
    float sum = 0.0;
    [unroll]
    for (int j = 0; j < 8; j++)
    {
        float2 rotatedOffset = float2(
            kPoissonDisk[j].x * rotOffset.x - kPoissonDisk[j].y * rotOffset.y,
            kPoissonDisk[j].x * rotOffset.y + kPoissonDisk[j].y * rotOffset.x
        );
        sum += gSpotShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + rotatedOffset, (float)shadowIndex), refDepth);
        float2 offset2 = rotatedOffset * 0.61803398875;
        sum += gSpotShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + offset2, (float)shadowIndex), refDepth);
    }

    return sum / 16.0;
}

uint PointShadowFace(float3 dir)
{
    float3 a = abs(dir);
    if (a.x >= a.y && a.x >= a.z) return dir.x >= 0.0 ? 0u : 1u;
    if (a.y >= a.x && a.y >= a.z) return dir.y >= 0.0 ? 2u : 3u;
    return dir.z >= 0.0 ? 4u : 5u;
}

float SamplePointShadow(float4 posWS, float3 normalWS, float3 lightPosWS, float3 lightDirFromPointWS, float dist, uint shadowIndex, float texel)
{
    float3 dir = normalize(posWS.xyz - lightPosWS);
    uint face = PointShadowFace(dir);
    uint layer = shadowIndex * 6u + face;

    row_major float4x4 lightVP = gPointShadowMatrices[layer].ViewProjection;

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    float3 ndc = sc.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float depth = ndc.z;
    float texelUv = gShadowParams.w;
    
    // Receiver plane depth bias (reduces peter panning)
    float bias = gShadowParams.y;
    float ndotl = saturate(dot(normalWS, lightDirFromPointWS));
    
    // Reduce bias for surfaces facing the light
    float slopeBias = (1.0 - ndotl) * bias * 4.0;
    
    // Subtract bias to push shadows towards the light (fixes peter panning)
    float refDepth = depth - bias - slopeBias;

    float lightSizeTexelsLocal = max(1.0, min(gShadowParams.z * (texelUv / max(texel, 1e-6)), 32.0));

    // Blocker search with Poisson disk
    float blockerSearchTexels = min(max(lightSizeTexelsLocal * 0.5, 2.0), 12.0);
    float searchStepUv = texelUv * blockerSearchTexels;
    float blockerSum = 0.0;
    float blockerCount = 0.0;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 offset = kPoissonDisk[i] * searchStepUv;
        float d = gPointShadowMap.SampleLevel(gShadowSampler, float3(uv + offset, (float)layer), 0);
        if (d > refDepth)
        {
            blockerSum += d;
            blockerCount += 1.0;
        }
    }

    float filterRadius;
    if (blockerCount < 0.5)
    {
        // No blockers found: fall back to constant-radius PCF
        filterRadius = max(texelUv, lightSizeTexelsLocal * texelUv);
    }
    else
    {
        float avgBlocker = blockerSum / blockerCount;
        float penumbra = saturate((avgBlocker - refDepth) / max(avgBlocker, 1e-4));
        filterRadius = max(texelUv * 1.0, penumbra * (lightSizeTexelsLocal * texelUv));
    }

    // Noise for temporal variation
    float2 pixelCoord = uv * gScreenParams.xy;
    float noise = InterleavedGradientNoise(pixelCoord) * 6.28318530718;
    float2 rotOffset = float2(cos(noise), sin(noise)) * filterRadius;

    // 16-tap PCF with rotated Poisson disk
    float sum = 0.0;
    [unroll]
    for (int j = 0; j < 8; j++)
    {
        float2 rotatedOffset = float2(
            kPoissonDisk[j].x * rotOffset.x - kPoissonDisk[j].y * rotOffset.y,
            kPoissonDisk[j].x * rotOffset.y + kPoissonDisk[j].y * rotOffset.x
        );
        sum += gPointShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + rotatedOffset, (float)layer), refDepth);
        float2 offset2 = rotatedOffset * 0.61803398875;
        sum += gPointShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + offset2, (float)layer), refDepth);
    }

    return sum / 16.0;
}

struct PushConstants
{
    row_major float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
};
[[vk::push_constant]] PushConstants gPush;

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 TexCoord : TEXCOORD0;
    float4 Tangent : TANGENT;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
    float3 NormalWS : TEXCOORD0;
    float4 PositionWS : TEXCOORD1;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    o.PositionCS = mul(gViewProjection, posWS);
    o.NormalWS = normalize(mul((float3x3)gPush.Model, input.Normal));
    o.PositionWS = posWS;
    return o;
}

row_major float4x4 GetLightVP(uint cascade)
{
    if (cascade == 0) return gLightViewProjection0;
    if (cascade == 1) return gLightViewProjection1;
    if (cascade == 2) return gLightViewProjection2;
    return gLightViewProjection3;
}

float SampleShadowCascade(float4 posWS, float3 normalWS, uint cascade)
{
    row_major float4x4 lightVP = GetLightVP(cascade);

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    float3 ndc = sc.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float depth = ndc.z;
    float texelUv = gShadowParams.w;
    float bias = gShadowParams.y;
    float lightSizeTexels = gShadowParams.z;

    float3 L = normalize(gLightDirection.xyz);
    float ndotl = saturate(dot(normalWS, -L));
    
    // Reduce bias for surfaces facing the light (fixes peter panning)
    float slopeBias = (1.0 - ndotl) * bias * 4.0;
    
    // Subtract bias to push shadows towards the light
    float refDepth = depth - bias - slopeBias;

    // Blocker search with 16 Poisson samples
    float blockerSearchTexels = min(max(lightSizeTexels * 0.5, 2.0), 16.0);
    float searchStepUv = texelUv * blockerSearchTexels;
    float blockerSum = 0.0;
    float blockerCount = 0.0;

    [unroll]
    for (int i = 0; i < 16; i++)
    {
        float2 offset = kPoissonDisk[i] * searchStepUv;
        float d = gShadowMap.SampleLevel(gShadowSampler, float3(uv + offset, (float)cascade), 0);
        if (d > refDepth)
        {
            blockerSum += d;
            blockerCount += 1.0;
        }
    }

    float filterRadius;
    if (blockerCount < 0.5)
    {
        // No blockers found: fall back to constant-radius PCF
        filterRadius = max(texelUv, lightSizeTexels * texelUv);
    }
    else
    {
        // Calculate penumbra width
        float avgBlocker = blockerSum / blockerCount;
        float penumbra = saturate((avgBlocker - refDepth) / max(avgBlocker, 1e-4));
        
        // Adaptive filter radius based on penumbra
        filterRadius = max(texelUv * 1.0, penumbra * (lightSizeTexels * texelUv));
    }
    
    // Use noise for temporal variation (reduces banding)
    float2 pixelCoord = uv * gScreenParams.xy;
    float noise = InterleavedGradientNoise(pixelCoord) * 6.28318530718;
    float2 rotOffset = float2(cos(noise), sin(noise)) * filterRadius;

    // 32-tap PCF with rotated Poisson disk
    float sum = 0.0;
    [unroll]
    for (int j = 0; j < 16; j++)
    {
        float2 rotatedOffset = float2(
            kPoissonDisk[j].x * rotOffset.x - kPoissonDisk[j].y * rotOffset.y,
            kPoissonDisk[j].x * rotOffset.y + kPoissonDisk[j].y * rotOffset.x
        );
        sum += gShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + rotatedOffset, (float)cascade), refDepth);
        // Second set with slight offset for 32 samples
        float2 offset2 = rotatedOffset * 0.61803398875; // Golden ratio for better distribution
        sum += gShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + offset2, (float)cascade), refDepth);
    }
    
    float visibility = sum / 32.0;
    
    // Apply contrast control
    return pow(saturate(visibility), gShadowControl.y);
}

float SampleShadowWithBlend(float4 posWS, float3 normalWS)
{
    float4 viewPos = mul(gView, posWS);
    float viewDepth = -viewPos.z;

    float nearPlane = gShadowControl2.x;
    float blendArea = saturate(gShadowControl.w);

    uint cascade = 0;
    cascade = (viewDepth > gCascadeSplits.x) ? 1u : cascade;
    cascade = (viewDepth > gCascadeSplits.y) ? 2u : cascade;
    cascade = (viewDepth > gCascadeSplits.z) ? 3u : cascade;

    uint cascade0 = cascade;
    float shadow0 = SampleShadowCascade(posWS, normalWS, cascade0);

    float alpha = 0.0;
    if (cascade < 3)
    {
        float prev = (cascade == 0) ? nearPlane : (cascade == 1) ? gCascadeSplits.x : (cascade == 2) ? gCascadeSplits.y : gCascadeSplits.z;
        float split = (cascade == 0) ? gCascadeSplits.x : (cascade == 1) ? gCascadeSplits.y : (cascade == 2) ? gCascadeSplits.z : gCascadeSplits.w;
        float range = max(split - prev, 1e-3);
        float start = split - range * blendArea;
        alpha = saturate((viewDepth - start) / max(split - start, 1e-3));
    }

    if (alpha > 0.001 && cascade < 3)
    {
        uint cascade1 = cascade0 + 1;
        float shadow1 = SampleShadowCascade(posWS, normalWS, cascade1);
        shadow0 = lerp(shadow0, shadow1, alpha);
    }

    return shadow0;
}

float4 PSMain(VSOut input) : SV_Target
{
    float3 N = normalize(input.NormalWS);
    float3 base = gPush.BaseColor.rgb;

    float shadowVisDir = 1.0;
    if (gShadowParams.x > 0.5)
        shadowVisDir = SampleShadowWithBlend(input.PositionWS, N);

    float opacity = saturate(gShadowControl.x);
    float directShadow = lerp(1.0, shadowVisDir, opacity);

    float minShadowVis = directShadow;
    float ambientShadowVis = directShadow;

    float3 ambient = base * 0.06;

    uint px = (uint)clamp(input.PositionCS.x, 0.0, max(gScreenParams.x - 1.0, 0.0));
    uint py = (uint)clamp(input.PositionCS.y, 0.0, max(gScreenParams.y - 1.0, 0.0));

    uint clusterX = (uint)gClusterParams.x;
    uint clusterY = (uint)gClusterParams.y;
    uint clusterZ = (uint)gClusterParams.z;
    uint tileSize = (uint)gClusterParams.w;
    uint tileX = min(px / max(tileSize, 1u), max(clusterX, 1u) - 1u);
    uint tileY = min(py / max(tileSize, 1u), max(clusterY, 1u) - 1u);

    float4 viewPos = mul(gView, input.PositionWS);
    float viewDepth = max(-viewPos.z, 0.001);
    float zN = (log2(viewDepth) - gClusterZParams.x) * gClusterZParams.y;
    uint zSlice = (uint)(min(max(zN, 0.0), 0.999) * clusterZ);

    uint clusterIndex = tileX + tileY * clusterX + zSlice * clusterX * clusterY;
    ClusterGpu c = gClusters[clusterIndex];

    float3 color = 0.0;

    [loop]
    for (uint i = 0; i < c.Count; i++)
    {
        uint li = gLightIndices[c.Offset + i];
        if (li >= gLightCount) continue;
        LightGpu l = gLights[li];

        float type = l.PositionType.w;
        float3 lc = l.ColorRange.rgb;

        if (type < 0.5)
        {
            float3 Ld = normalize(l.DirectionSpot.xyz);
            float ndotl = saturate(dot(N, -Ld));
            float sh = (li == 0u) ? directShadow : 1.0;
            color += base * ndotl * sh * lc;
        }
        else
        {
            float3 lp = l.PositionType.xyz;
            float3 toL = lp - input.PositionWS.xyz;
            float dist = length(toL);
            float range = max(l.ColorRange.w, 0.001);
            float3 Ld = toL / max(dist, 1e-4);
            float ndotl = saturate(dot(N, Ld));
            float att = saturate(1.0 - dist / range);
            att *= att;

            float spot = 1.0;
            if (type > 1.5)
            {
                float3 dir = normalize(l.DirectionSpot.xyz);
                float cosA = l.DirectionSpot.w;
                float3 toP = -Ld;
                float cd = dot(toP, dir);
                spot = saturate((cd - cosA) / max(1.0 - cosA, 1e-3));
                spot *= spot;
            }

            float shadowLocal = 1.0;
            if (l.Shadow.y > 0.5)
            {
                if (type > 1.5)
                    shadowLocal = SampleSpotShadow(input.PositionWS, N, Ld, (uint)l.Shadow.x, l.Shadow.w);
                else
                    shadowLocal = SamplePointShadow(input.PositionWS, N, lp, Ld, dist, (uint)l.Shadow.x, l.Shadow.w);
            }

            shadowLocal = pow(saturate(shadowLocal), gShadowControl.y);
            shadowLocal = lerp(1.0, shadowLocal, opacity);
            minShadowVis = min(minShadowVis, shadowLocal);
            ambientShadowVis *= lerp(1.0, shadowLocal, 0.7);

            color += base * ndotl * att * spot * lc * shadowLocal;
        }
    }

    float ambientMul = lerp(1.0, gShadowControl.z, 1.0 - saturate(ambientShadowVis));
    float ssao = saturate(gShadowControl2.z);

    // SSAO (temporary): stable edge-based ambient occlusion.
    // Use fwidth for stability and apply to ambient only (avoids artifacts in direct lighting).
    float dd = fwidth(viewDepth);
    float edge = saturate((dd / max(viewDepth, 1e-3)) * 6.0);
    edge = smoothstep(0.10, 0.55, edge);
    float ao = lerp(1.0, 1.0 - edge, ssao);

    color += (ambient * ambientMul) * ao;

    return float4(color, 1.0);
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_VS");
        var psReq = new ShaderCompileRequest(new HlslShaderSource(src, "PSMain", ShaderStage.Pixel), ShaderBinaryFormat.SpirV, "ViewportRenderer_PS");

        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        ShaderCompileResult ps = _shaderCompiler.Compile(psReq);

        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer VS compile failed: {vs.Diagnostics}");
        if (ps.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer PS compile failed: {ps.Diagnostics}");

        _vsSpirv = vs.Binary;
        _psSpirv = ps.Binary;
    }

    private void CreatePipelineLayoutIfNeeded()
    {
        if (_pipelineLayout.Handle != 0)
            return;

        PushConstantRange push = new()
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(PushConstants)
        };

        DescriptorSetLayout setLayout = _descriptorSetLayout;

        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };

        if (_vk.CreatePipelineLayout(_device, &info, null, out _pipelineLayout) != Result.Success)
            throw new InvalidOperationException("vkCreatePipelineLayout failed.");
    }

    private void EnsureDescriptorResources()
    {
        if (_descriptorSetLayout.Handle == 0)
        {
            DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[11];
            bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[1] = new DescriptorSetLayoutBinding(1, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[2] = new DescriptorSetLayoutBinding(2, DescriptorType.Sampler, 1, ShaderStageFlags.FragmentBit);
            bindings[3] = new DescriptorSetLayoutBinding(3, DescriptorType.Sampler, 1, ShaderStageFlags.FragmentBit);
            bindings[4] = new DescriptorSetLayoutBinding(4, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
            bindings[5] = new DescriptorSetLayoutBinding(5, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
            bindings[6] = new DescriptorSetLayoutBinding(6, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
            bindings[7] = new DescriptorSetLayoutBinding(7, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[8] = new DescriptorSetLayoutBinding(8, DescriptorType.StorageBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[9] = new DescriptorSetLayoutBinding(9, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[10] = new DescriptorSetLayoutBinding(10, DescriptorType.StorageBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);

            DescriptorSetLayoutCreateInfo info = new()
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 11,
                PBindings = bindings
            };

            if (_vk.CreateDescriptorSetLayout(_device, &info, null, out _descriptorSetLayout) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorSetLayout failed.");
        }

        if (_descriptorPool.Handle == 0)
        {
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[4];
            sizes[0] = new DescriptorPoolSize(DescriptorType.UniformBuffer, 1);
            sizes[1] = new DescriptorPoolSize(DescriptorType.SampledImage, 3);
            sizes[2] = new DescriptorPoolSize(DescriptorType.Sampler, 2);
            sizes[3] = new DescriptorPoolSize(DescriptorType.StorageBuffer, 5);

            DescriptorPoolCreateInfo info = new()
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 4,
                PPoolSizes = sizes,
                MaxSets = 1
            };

            if (_vk.CreateDescriptorPool(_device, &info, null, out _descriptorPool) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorPool failed.");
        }

        if (_descriptorSet.Handle == 0)
        {
            DescriptorSetLayout sl = _descriptorSetLayout;
            DescriptorSetAllocateInfo info = new()
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &sl
            };
            if (_vk.AllocateDescriptorSets(_device, &info, out _descriptorSet) != Result.Success)
                throw new InvalidOperationException("vkAllocateDescriptorSets failed.");
        }

        if (_globalsBuffer.Handle == 0)
            CreateBuffer((ulong)sizeof(Globals), BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _globalsBuffer, out _globalsMemory);

        EnsureStorageBuffer((ulong)sizeof(LightGpu), BufferUsageFlags.StorageBufferBit, ref _lightsBuffer, ref _lightsMemory, ref _lightsBufferSize);
        EnsureStorageBuffer((ulong)sizeof(ClusterGpu), BufferUsageFlags.StorageBufferBit, ref _clustersBuffer, ref _clustersMemory, ref _clustersBufferSize);
        EnsureStorageBuffer(sizeof(uint), BufferUsageFlags.StorageBufferBit, ref _lightIndicesBuffer, ref _lightIndicesMemory, ref _lightIndicesBufferSize);

        EnsureStorageBuffer((ulong)sizeof(SpotShadowMatrixGpu) * SpotShadowMaxLights, BufferUsageFlags.StorageBufferBit, ref _spotShadowMatricesBuffer, ref _spotShadowMatricesMemory, ref _spotShadowMatricesBufferSize);

        EnsureStorageBuffer((ulong)sizeof(PointShadowMatrixGpu) * (PointShadowMaxLights * 6), BufferUsageFlags.StorageBufferBit, ref _pointShadowMatricesBuffer, ref _pointShadowMatricesMemory, ref _pointShadowMatricesBufferSize);

        EnsureShadowPlaceholder();

        DescriptorBufferInfo bufInfo = new()
        {
            Buffer = _globalsBuffer,
            Offset = 0,
            Range = (ulong)sizeof(Globals)
        };

        DescriptorImageInfo imgInfo = new()
        {
            ImageView = _shadowView,
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        EnsureSpotShadowPlaceholder();

        DescriptorImageInfo spotImgInfo = new()
        {
            ImageView = _spotShadowView,
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        EnsurePointShadowPlaceholder();

        DescriptorImageInfo pointImgInfo = new()
        {
            ImageView = _pointShadowView,
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };

        DescriptorImageInfo sampInfo = new()
        {
            Sampler = _shadowSampler
        };

        DescriptorImageInfo sampRawInfo = new()
        {
            Sampler = _shadowSamplerRaw
        };

        DescriptorBufferInfo lightsInfo = new()
        {
            Buffer = _lightsBuffer,
            Offset = 0,
            Range = _lightsBufferSize
        };

        DescriptorBufferInfo clustersInfo = new()
        {
            Buffer = _clustersBuffer,
            Offset = 0,
            Range = _clustersBufferSize
        };

        DescriptorBufferInfo indicesInfo = new()
        {
            Buffer = _lightIndicesBuffer,
            Offset = 0,
            Range = _lightIndicesBufferSize
        };

        DescriptorBufferInfo spotMatricesInfo = new()
        {
            Buffer = _spotShadowMatricesBuffer,
            Offset = 0,
            Range = _spotShadowMatricesBufferSize
        };

        DescriptorBufferInfo pointMatricesInfo = new()
        {
            Buffer = _pointShadowMatricesBuffer,
            Offset = 0,
            Range = _pointShadowMatricesBufferSize
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[11];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &bufInfo
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &imgInfo
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.Sampler,
            PImageInfo = &sampInfo
        };
        writes[3] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 3,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.Sampler,
            PImageInfo = &sampRawInfo
        };

        writes[4] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 4,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &lightsInfo
        };
        writes[5] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 5,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &clustersInfo
        };
        writes[6] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 6,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &indicesInfo
        };

        writes[7] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 7,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &spotImgInfo
        };
        writes[8] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 8,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &spotMatricesInfo
        };

        writes[9] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 9,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &pointImgInfo
        };
        writes[10] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 10,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &pointMatricesInfo
        };

        _vk.UpdateDescriptorSets(_device, 11, writes, 0, null);
    }

    private void EnsureStorageBuffer(ulong requiredSize, BufferUsageFlags usage, ref VkBuffer buffer, ref DeviceMemory memory, ref ulong currentSize)
    {
        requiredSize = global::System.Math.Max(256ul, requiredSize);
        if (buffer.Handle != 0 && currentSize >= requiredSize)
            return;

        if (buffer.Handle != 0)
            _vk.DestroyBuffer(_device, buffer, null);
        if (memory.Handle != 0)
            _vk.FreeMemory(_device, memory, null);

        buffer = default;
        memory = default;

        CreateBuffer(requiredSize, usage, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out buffer, out memory);
        currentSize = requiredSize;
    }

    private void BuildClustersAndUpload(Camera camera, Light[]? lights, ref Globals globals)
    {
        EnsureStorageBuffer((ulong)sizeof(SpotShadowMatrixGpu) * SpotShadowMaxLights, BufferUsageFlags.StorageBufferBit, ref _spotShadowMatricesBuffer, ref _spotShadowMatricesMemory, ref _spotShadowMatricesBufferSize);

        EnsureStorageBuffer((ulong)sizeof(PointShadowMatrixGpu) * (PointShadowMaxLights * 6), BufferUsageFlags.StorageBufferBit, ref _pointShadowMatricesBuffer, ref _pointShadowMatricesMemory, ref _pointShadowMatricesBufferSize);

        int clusterX = (int)((_width + (uint)(ClusterTileSize - 1)) / (uint)ClusterTileSize);
        int clusterY = (int)((_height + (uint)(ClusterTileSize - 1)) / (uint)ClusterTileSize);
        int clusterZ = ClusterZSlices;
        int clusterCount = global::System.Math.Max(1, clusterX * clusterY * clusterZ);

        globals.ClusterParams = new Vector4(clusterX, clusterY, clusterZ, ClusterTileSize);

        float nearPlane = global::System.MathF.Max(0.001f, camera.NearPlane);
        float farPlane = global::System.MathF.Max(nearPlane + 1.0f, camera.FarPlane);
        float logNear = global::System.MathF.Log2(nearPlane);
        float logFar = global::System.MathF.Log2(farPlane);
        float invLogRange = 1.0f / global::System.MathF.Max(1e-6f, (logFar - logNear));
        globals.ClusterZParams = new Vector4(logNear, invLogRange, farPlane, 0.0f);

        _spotShadowLightCount = 0;
        for (int i = 0; i < _spotShadowLights.Length; i++)
            _spotShadowLights[i] = null;

        _pointShadowLightCount = 0;
        for (int i = 0; i < _pointShadowLights.Length; i++)
            _pointShadowLights[i] = null;

        var lightGpuList = new List<LightGpu>(lights?.Length ?? 0);
        int directionalCount = 0;

        var spotCandidates = new List<(Light Light, int GpuIndex, float Dist)>();
        var pointCandidates = new List<(Light Light, int GpuIndex, float Dist)>();

        if (lights != null)
        {
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null || !l.Enabled || l.GameObject?.Active != true)
                    continue;
                if (l.Type != LightType.Directional)
                    continue;

                var dir = l.WorldDirection.Normalized();
                var col = l.LightColor;

                LightGpu g = new();
                g.PositionType = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
                g.DirectionSpot = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
                g.ColorRange = new Vector4(col.X, col.Y, col.Z, 0.0f);
                g.Shadow = new Vector4(-1.0f, 0.0f, 0.0f, 0.0f);
                lightGpuList.Add(g);
                directionalCount++;
            }

            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null || !l.Enabled || l.GameObject?.Active != true)
                    continue;
                if (l.Type == LightType.Directional)
                    continue;

                var pos = l.WorldPosition;
                var dir = l.WorldDirection.Normalized();
                var col = l.LightColor;
                float range = global::System.MathF.Max(0.001f, l.Range);

                float type = l.Type == LightType.Point ? 1.0f : 2.0f;

                LightGpu g = new();
                g.PositionType = new Vector4(pos.X, pos.Y, pos.Z, type);
                g.DirectionSpot = new Vector4(dir.X, dir.Y, dir.Z, l.Type == LightType.Spot ? l.SpotCosAngle : 0.0f);
                g.ColorRange = new Vector4(col.X, col.Y, col.Z, range);
                g.Shadow = new Vector4(-1.0f, 0.0f, 0.0f, 0.0f);
                lightGpuList.Add(g);

                if (l.Type == LightType.Spot && l.CastShadows)
                {
                    float dist = (l.WorldPosition - camera.Position).Length;
                    spotCandidates.Add((l, lightGpuList.Count - 1, dist));
                }
                if (l.Type == LightType.Point && l.CastShadows)
                {
                    float dist = (l.WorldPosition - camera.Position).Length;
                    pointCandidates.Add((l, lightGpuList.Count - 1, dist));
                }
            }
        }

        {
            spotCandidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));

            SpotShadowMatrixGpu* matrices = stackalloc SpotShadowMatrixGpu[SpotShadowMaxLights];
            for (int i = 0; i < SpotShadowMaxLights; i++)
                matrices[i].ViewProjection = Matrix4.Identity;

            int used = spotCandidates.Count > 0 ? global::System.Math.Min(SpotShadowMaxLights, spotCandidates.Count) : 0;
            float spotTexel = 1.0f / (float)global::System.Math.Max(1u, _spotShadowMapSize);

            for (int i = 0; i < used; i++)
            {
                var c = spotCandidates[i];
                matrices[i].ViewProjection = ComputeSpotLightViewProjection(c.Light);

                var lg = lightGpuList[c.GpuIndex];
                lg.Shadow = new Vector4(i, 1.0f, 0.0f, spotTexel);
                lightGpuList[c.GpuIndex] = lg;

                _spotShadowLights[i] = c.Light;
            }

            _spotShadowLightCount = used;

            void* mapped = null;
            _vk.MapMemory(_device, _spotShadowMatricesMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < SpotShadowMaxLights; i++)
                ((SpotShadowMatrixGpu*)mapped)[i] = matrices[i];
            _vk.UnmapMemory(_device, _spotShadowMatricesMemory);
        }

        {
            pointCandidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));

            PointShadowMatrixGpu* matrices = stackalloc PointShadowMatrixGpu[PointShadowMaxLights * 6];
            for (int i = 0; i < PointShadowMaxLights * 6; i++)
                matrices[i].ViewProjection = Matrix4.Identity;

            int used = pointCandidates.Count > 0 ? global::System.Math.Min(PointShadowMaxLights, pointCandidates.Count) : 0;
            float texel = 1.0f / (float)global::System.Math.Max(1u, _pointShadowMapSize);

            for (int i = 0; i < used; i++)
            {
                var c = pointCandidates[i];
                for (int face = 0; face < 6; face++)
                {
                    int layer = i * 6 + face;
                    matrices[layer].ViewProjection = ComputePointLightViewProjection(c.Light, face);
                }

                var lg = lightGpuList[c.GpuIndex];
                lg.Shadow = new Vector4(i, 1.0f, 0.0f, texel);
                lightGpuList[c.GpuIndex] = lg;

                _pointShadowLights[i] = c.Light;
            }

            _pointShadowLightCount = used;

            void* mapped = null;
            _vk.MapMemory(_device, _pointShadowMatricesMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < PointShadowMaxLights * 6; i++)
                ((PointShadowMatrixGpu*)mapped)[i] = matrices[i];
            _vk.UnmapMemory(_device, _pointShadowMatricesMemory);
        }

        uint lightCount = (uint)lightGpuList.Count;
        LastFrameLightCount = lightCount;
        globals.LightCount = lightCount;

        if (lightCount == 0)
        {
            LastFrameClusterMaxLightsPerCluster = 0;
            LastFrameClusterDroppedLightRefs = 0;
            EnsureStorageBuffer((ulong)sizeof(LightGpu), BufferUsageFlags.StorageBufferBit, ref _lightsBuffer, ref _lightsMemory, ref _lightsBufferSize);
            EnsureStorageBuffer((ulong)sizeof(ClusterGpu), BufferUsageFlags.StorageBufferBit, ref _clustersBuffer, ref _clustersMemory, ref _clustersBufferSize);
            EnsureStorageBuffer(sizeof(uint), BufferUsageFlags.StorageBufferBit, ref _lightIndicesBuffer, ref _lightIndicesMemory, ref _lightIndicesBufferSize);
            return;
        }

        ulong lightsBytes = (ulong)lightCount * (ulong)sizeof(LightGpu);
        EnsureStorageBuffer(lightsBytes, BufferUsageFlags.StorageBufferBit, ref _lightsBuffer, ref _lightsMemory, ref _lightsBufferSize);

        ulong clustersBytes = (ulong)clusterCount * (ulong)sizeof(ClusterGpu);
        EnsureStorageBuffer(clustersBytes, BufferUsageFlags.StorageBufferBit, ref _clustersBuffer, ref _clustersMemory, ref _clustersBufferSize);

        ulong maxPerCluster = (ulong)global::System.Math.Max(1, global::System.Math.Min((int)lightCount, _clusterMaxLightsPerCluster));
        LastFrameClusterMaxLightsPerCluster = (uint)maxPerCluster;
        ulong indicesBytes = (ulong)clusterCount * maxPerCluster * sizeof(uint);
        EnsureStorageBuffer(indicesBytes, BufferUsageFlags.StorageBufferBit, ref _lightIndicesBuffer, ref _lightIndicesMemory, ref _lightIndicesBufferSize);

        int indicesCount = checked((int)((ulong)clusterCount * maxPerCluster));
        if (_clustersCpu == null || _clustersCpu.Length < clusterCount)
            _clustersCpu = new ClusterGpu[clusterCount];
        if (_clusterLightIndicesCpu == null || _clusterLightIndicesCpu.Length < indicesCount)
            _clusterLightIndicesCpu = new uint[indicesCount];

        var clusters = _clustersCpu;
        var indices = _clusterLightIndicesCpu;

        int injectedDirectional = global::System.Math.Min(directionalCount, (int)maxPerCluster);

        int dropped = 0;

        for (int c = 0; c < clusterCount; c++)
        {
            clusters[c].Offset = (uint)((ulong)c * maxPerCluster);
            clusters[c].Count = 0;

            for (int d = 0; d < injectedDirectional; d++)
            {
                indices[clusters[c].Offset + clusters[c].Count] = (uint)d;
                clusters[c].Count++;
            }
        }

        Matrix4 vp = camera.ViewProjectionMatrix;

        for (int li = directionalCount; li < (int)lightCount; li++)
        {
            LightGpu lg = lightGpuList[li];
            Vector3 posWS = new Vector3(lg.PositionType.X, lg.PositionType.Y, lg.PositionType.Z);
            float range = lg.ColorRange.W;

            Vector4 centerCS = vp * new Vector4(posWS, 1.0f);
            if (global::System.MathF.Abs(centerCS.W) < 1e-6f)
                continue;

            float invW = 1.0f / centerCS.W;
            float ndcX = centerCS.X * invW;
            float ndcY = centerCS.Y * invW;

            Vector3 pRightWS = posWS + camera.Right * range;
            Vector3 pUpWS = posWS + camera.Up * range;

            Vector4 rCS = vp * new Vector4(pRightWS, 1.0f);
            Vector4 uCS = vp * new Vector4(pUpWS, 1.0f);
            if (global::System.MathF.Abs(rCS.W) < 1e-6f || global::System.MathF.Abs(uCS.W) < 1e-6f)
                continue;

            float rNdcX = rCS.X / rCS.W;
            float uNdcY = uCS.Y / uCS.W;
            float radX = global::System.MathF.Abs(rNdcX - ndcX);
            float radY = global::System.MathF.Abs(uNdcY - ndcY);
            radX = global::System.MathF.Max(radX, 0.02f);
            radY = global::System.MathF.Max(radY, 0.02f);

            float minX = ndcX - radX;
            float maxX = ndcX + radX;
            float minY = ndcY - radY;
            float maxY = ndcY + radY;

            int pxMin = (int)((minX * 0.5f + 0.5f) * _width);
            int pxMax = (int)((maxX * 0.5f + 0.5f) * _width);
            int pyMin = (int)((-maxY * 0.5f + 0.5f) * _height);
            int pyMax = (int)((-minY * 0.5f + 0.5f) * _height);

            pxMin = global::System.Math.Clamp(pxMin, 0, (int)_width - 1);
            pxMax = global::System.Math.Clamp(pxMax, 0, (int)_width - 1);
            pyMin = global::System.Math.Clamp(pyMin, 0, (int)_height - 1);
            pyMax = global::System.Math.Clamp(pyMax, 0, (int)_height - 1);

            int tileMinX = global::System.Math.Clamp(pxMin / ClusterTileSize, 0, clusterX - 1);
            int tileMaxX = global::System.Math.Clamp(pxMax / ClusterTileSize, 0, clusterX - 1);
            int tileMinY = global::System.Math.Clamp(pyMin / ClusterTileSize, 0, clusterY - 1);
            int tileMaxY = global::System.Math.Clamp(pyMax / ClusterTileSize, 0, clusterY - 1);

            Vector4 centerVS4 = camera.ViewMatrix * new Vector4(posWS, 1.0f);
            float viewDepth = -centerVS4.Z;
            float zMin = global::System.MathF.Max(nearPlane, viewDepth - range);
            float zMax = global::System.MathF.Min(farPlane, viewDepth + range);
            if (zMax <= nearPlane)
                continue;

            float zMinN = (global::System.MathF.Log2(zMin) - logNear) * invLogRange;
            float zMaxN = (global::System.MathF.Log2(zMax) - logNear) * invLogRange;
            int zSliceMin = global::System.Math.Clamp((int)(zMinN * clusterZ), 0, clusterZ - 1);
            int zSliceMax = global::System.Math.Clamp((int)(zMaxN * clusterZ), 0, clusterZ - 1);

            for (int z = zSliceMin; z <= zSliceMax; z++)
            {
                int zBase = z * clusterX * clusterY;
                for (int ty = tileMinY; ty <= tileMaxY; ty++)
                {
                    int yBase = zBase + ty * clusterX;
                    for (int tx = tileMinX; tx <= tileMaxX; tx++)
                    {
                        int ci = yBase + tx;
                        uint offset = clusters[ci].Offset;
                        uint count = clusters[ci].Count;
                        if (count < (uint)maxPerCluster)
                        {
                            indices[offset + count] = (uint)li;
                            clusters[ci].Count = count + 1;
                        }
                        else
                        {
                            dropped++;
                        }
                    }
                }
            }
        }

        _clusterDroppedLightRefsLastFrame = dropped;
        LastFrameClusterDroppedLightRefs = dropped;

        {
            void* mapped = null;
            _vk.MapMemory(_device, _lightsMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < lightGpuList.Count; i++)
                ((LightGpu*)mapped)[i] = lightGpuList[i];
            _vk.UnmapMemory(_device, _lightsMemory);
        }

        {
            void* mapped = null;
            _vk.MapMemory(_device, _clustersMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < clusterCount; i++)
                ((ClusterGpu*)mapped)[i] = clusters[i];
            _vk.UnmapMemory(_device, _clustersMemory);
        }

        {
            void* mapped = null;
            _vk.MapMemory(_device, _lightIndicesMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < indicesCount; i++)
                ((uint*)mapped)[i] = indices[i];
            _vk.UnmapMemory(_device, _lightIndicesMemory);
        }
    }

    private void EnsureShadowPlaceholder()
    {
        bool hasAllLayerViews = true;
        for (int i = 0; i < _shadowLayerViews.Length; i++)
            hasAllLayerViews &= _shadowLayerViews[i].Handle != 0;

        if (_shadowImage.Handle != 0 && _shadowView.Handle != 0 && _shadowSampler.Handle != 0 && _shadowSamplerRaw.Handle != 0 && hasAllLayerViews)
            return;

        DestroyShadowPlaceholderResources();

        // Calculate mip levels for VSM-style adaptive filtering
        _shadowMipLevels = _useVsm ? (uint)global::System.Math.Floor(global::System.Math.Log2(_shadowMapSize)) + 1 : 1;

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(_shadowMapSize, _shadowMapSize, 1),
            MipLevels = _shadowMipLevels,
            ArrayLayers = CascadeCount,
            Format = _depthFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.TransferSrcBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _shadowImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(shadow) failed.");

        _vk.GetImageMemoryRequirements(_device, _shadowImage, out var req);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (_vk.AllocateMemory(_device, &alloc, null, out _shadowMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(shadow) failed.");
        _vk.BindImageMemory(_device, _shadowImage, _shadowMemory, 0);

        // Full image view with all mip levels
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _shadowImage,
            ViewType = ImageViewType.Type2DArray,
            Format = _depthFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, _shadowMipLevels, 0, CascadeCount)
        };
        if (_vk.CreateImageView(_device, &viewInfo, null, out _shadowView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(shadow) failed.");

        // Layer views for rendering (only mip 0)
        for (uint i = 0; i < CascadeCount; i++)
        {
            ImageViewCreateInfo layerView = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _shadowImage,
                ViewType = ImageViewType.Type2D,
                Format = _depthFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1)
            };
            if (_vk.CreateImageView(_device, &layerView, null, out _shadowLayerViews[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateImageView(shadow layer) failed.");
        }

        // Comparison sampler for PCF (mip 0 only)
        SamplerCreateInfo samp = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            BorderColor = BorderColor.FloatOpaqueWhite,
            MipmapMode = SamplerMipmapMode.Nearest,
            MinLod = 0,
            MaxLod = 0, // Only use mip 0 for comparison
            CompareEnable = true,
            CompareOp = CompareOp.GreaterOrEqual
        };
        if (_vk.CreateSampler(_device, &samp, null, out _shadowSampler) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler(shadow) failed.");

        SamplerCreateInfo sampRaw = samp;
        sampRaw.CompareEnable = false;
        sampRaw.MagFilter = Filter.Nearest;
        sampRaw.MinFilter = Filter.Nearest;
        if (_vk.CreateSampler(_device, &sampRaw, null, out _shadowSamplerRaw) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler(shadow raw) failed.");

        _shadowLayout = ImageLayout.Undefined;
    }

    private Pipeline CreatePipelineForStride(int strideFloats)
    {
        CreateShaderModulesIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        var entry2 = Silk.NET.Core.Native.SilkMarshal.StringToPtr("PSMain");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _vsModule, PName = (byte*)entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _psModule, PName = (byte*)entry2 };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)(strideFloats * 4),
                InputRate = VertexInputRate.Vertex
            };

            int attrCount = strideFloats == 12 ? 4 : 3;
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[attrCount];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
            if (attrCount == 4)
                attrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = (uint)attrCount,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            PipelineViewportStateCreateInfo vp = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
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
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.GreaterOrEqual
            };

            PipelineColorBlendAttachmentState cbA = new()
            {
                BlendEnable = false,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &cbA
            };

            DynamicState* dyn = stackalloc DynamicState[2];
            dyn[0] = DynamicState.Viewport;
            dyn[1] = DynamicState.Scissor;
            PipelineDynamicStateCreateInfo dynInfo = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dyn
            };

            GraphicsPipelineCreateInfo gp = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vp,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _pipelineLayout,
                RenderPass = _renderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(viewport) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry2);
        }
    }

    private void CreateShaderModulesIfNeeded()
    {
        if (_vsModule.Handle != 0 && _psModule.Handle != 0)
            return;
        if (_vsSpirv == null || _psSpirv == null)
            throw new InvalidOperationException("Shaders not compiled.");

        _vsModule = CreateShaderModule(_vsSpirv);
        _psModule = CreateShaderModule(_psSpirv);
    }

    private ShaderModule CreateShaderModule(byte[] spirv)
    {
        fixed (byte* ptr = spirv)
        {
            ShaderModuleCreateInfo info = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)ptr
            };
            if (_vk.CreateShaderModule(_device, &info, null, out var module) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule failed.");
            return module;
        }
    }

    private void DestroyPipelines()
    {
        if (_pipelineStride8.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pipelineStride8, null);
            _pipelineStride8 = default;
        }
        if (_pipelineStride12.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _pipelineStride12, null);
            _pipelineStride12 = default;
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

        if (_gizmoPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _gizmoPipeline, null);
            _gizmoPipeline = default;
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

    private void CompileGizmoShadersIfNeeded()
    {
        if (_gizmoVsSpirv != null && _gizmoPsSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    row_major float4x4 gViewProjection;
};

struct PushConstants
{
    row_major float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
};
[[vk::push_constant]] PushConstants gPush;

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float2 TexCoord : TEXCOORD0;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
    float4 Color : COLOR0;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    o.PositionCS = mul(gViewProjection, posWS);
    o.Color = gPush.BaseColor;
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    return input.Color;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportGizmo_VS");
        var psReq = new ShaderCompileRequest(new HlslShaderSource(src, "PSMain", ShaderStage.Pixel), ShaderBinaryFormat.SpirV, "ViewportGizmo_PS");

        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        ShaderCompileResult ps = _shaderCompiler.Compile(psReq);

        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportGizmo VS compile failed: {vs.Diagnostics}");
        if (ps.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportGizmo PS compile failed: {ps.Diagnostics}");

        _gizmoVsSpirv = vs.Binary;
        _gizmoPsSpirv = ps.Binary;
    }

    private void CreateGizmoShaderModulesIfNeeded()
    {
        if (_gizmoVsModule.Handle != 0 && _gizmoPsModule.Handle != 0)
            return;

        CompileGizmoShadersIfNeeded();
        if (_gizmoVsSpirv == null || _gizmoPsSpirv == null)
            throw new InvalidOperationException("Gizmo shaders not compiled.");

        _gizmoVsModule = CreateShaderModule(_gizmoVsSpirv);
        _gizmoPsModule = CreateShaderModule(_gizmoPsSpirv);
    }

    private void EnsureGizmoPipeline()
    {
        if (_gizmoPipeline.Handle != 0)
            return;

        CreateGizmoShaderModulesIfNeeded();
        CreatePipelineLayoutIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        var entry2 = Silk.NET.Core.Native.SilkMarshal.StringToPtr("PSMain");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _gizmoVsModule, PName = (byte*)entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _gizmoPsModule, PName = (byte*)entry2 };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)(8 * 4),
                InputRate = VertexInputRate.Vertex
            };
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[3];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 3,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            PipelineViewportStateCreateInfo vp = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1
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
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = false,
                DepthWriteEnable = false,
                DepthCompareOp = CompareOp.Always
            };

            PipelineColorBlendAttachmentState cbA = new()
            {
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha,
                AlphaBlendOp = BlendOp.Add,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &cbA
            };

            DynamicState* dyn = stackalloc DynamicState[2];
            dyn[0] = DynamicState.Viewport;
            dyn[1] = DynamicState.Scissor;
            PipelineDynamicStateCreateInfo dynInfo = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dyn
            };

            GraphicsPipelineCreateInfo gp = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vp,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _pipelineLayout,
                RenderPass = _renderPass,
                Subpass = 0
            };

            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out _gizmoPipeline) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(gizmo) failed.");
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry2);
        }
    }

    private static float CalculateGizmoScale(Vector3 position, Camera camera)
    {
        float distance = Vector3.Distance(camera.Position, position);
        float tanHalfFov = MathF.Tan(camera.FOV * 0.5f);
        float scale = distance * tanHalfFov * 0.45f;
        return MathF.Max(0.01f, scale);
    }

    private void DrawGizmo(CommandBuffer cmd, Camera camera)
    {
        if (_gizmoTransform == null)
            return;

        EnsureGizmoMeshes();
        EnsureGizmoPipeline();
        if (_gizmoPipeline.Handle == 0)
            return;

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _gizmoPipeline);

        DescriptorSet ds = _descriptorSet;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &ds, 0, null);

        Vector3 position = _gizmoTransform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);
        Matrix4 scaleMatrix = Matrix4.CreateScale(scale);
        Matrix4 translation = Matrix4.CreateTranslation(position);

        int axis = _gizmoAxis;
        switch (_gizmoMode)
        {
            case 0:
                DrawPositionGizmo(cmd, translation, scaleMatrix, axis);
                break;
            case 1:
                DrawRotationGizmo(cmd, translation, scaleMatrix, axis);
                break;
            case 2:
                DrawScaleGizmo(cmd, translation, scaleMatrix, axis);
                break;
        }
    }

    private void DrawPositionGizmo(CommandBuffer cmd, Matrix4 translation, Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoArrow == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoArrow.Value, translation * scaleMatrix * Matrix4.CreateRotationZ(-MathF.PI * 0.5f), new Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoArrow.Value, translation * scaleMatrix, new Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoArrow.Value, translation * scaleMatrix * Matrix4.CreateRotationX(MathF.PI * 0.5f), new Vector4(0, 0, 1, 1), selectedAxis == 2);
        DrawGizmoAxis(cmd, _gizmoCenterCube.Value, translation * scaleMatrix, new Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawRotationGizmo(CommandBuffer cmd, Matrix4 translation, Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoRotationArc == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoRotationArc.Value, translation * scaleMatrix * Matrix4.CreateRotationY(MathF.PI * 0.5f), new Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoRotationArc.Value, translation * scaleMatrix * Matrix4.CreateRotationX(MathF.PI * 0.5f), new Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoRotationArc.Value, translation * scaleMatrix * Matrix4.CreateRotationZ(MathF.PI), new Vector4(0, 0, 1, 1), selectedAxis == 2);
        DrawGizmoAxis(cmd, _gizmoCenterCube.Value, translation * scaleMatrix, new Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawScaleGizmo(CommandBuffer cmd, Matrix4 translation, Matrix4 scaleMatrix, int selectedAxis)
    {
        if (_gizmoScaleLine == null || _gizmoScaleHandle == null || _gizmoCenterCube == null)
            return;

        DrawGizmoAxis(cmd, _gizmoScaleLine.Value, translation * scaleMatrix * Matrix4.CreateRotationZ(-MathF.PI * 0.5f), new Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoScaleLine.Value, translation * scaleMatrix, new Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoScaleLine.Value, translation * scaleMatrix * Matrix4.CreateRotationX(MathF.PI * 0.5f), new Vector4(0, 0, 1, 1), selectedAxis == 2);

        Matrix4 xHandle = translation * scaleMatrix * Matrix4.CreateTranslation(new Vector3(0.8f, 0, 0));
        Matrix4 yHandle = translation * scaleMatrix * Matrix4.CreateTranslation(new Vector3(0, 0.8f, 0));
        Matrix4 zHandle = translation * scaleMatrix * Matrix4.CreateRotationX(MathF.PI * 0.5f) * Matrix4.CreateTranslation(new Vector3(0, 0.8f, 0));

        DrawGizmoAxis(cmd, _gizmoScaleHandle.Value, xHandle, new Vector4(1, 0, 0, 1), selectedAxis == 0);
        DrawGizmoAxis(cmd, _gizmoScaleHandle.Value, yHandle, new Vector4(0, 1, 0, 1), selectedAxis == 1);
        DrawGizmoAxis(cmd, _gizmoScaleHandle.Value, zHandle, new Vector4(0, 0, 1, 1), selectedAxis == 2);

        DrawGizmoAxis(cmd, _gizmoCenterCube.Value, translation * scaleMatrix, new Vector4(0.8f, 0.8f, 0.8f, 1.0f), false);
    }

    private void DrawGizmoAxis(CommandBuffer cmd, GizmoMeshGpu gpu, Matrix4 model, Vector4 color, bool selected)
    {
        VkBuffer vb = gpu.VertexBuffer;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);

        float brightness = selected ? 0.4f : 1.0f;
        float alpha = selected ? 0.5f : 1.0f;

        PushConstants pc = new();
        pc.Model = model;
        pc.BaseColor = new Vector4(color.X * brightness, color.Y * brightness, color.Z * brightness, alpha);
        pc.CascadeIndex = 0;
        _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &pc);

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

    private GizmoMeshGpu CreateGizmoArrowMesh()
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

        return CreateGizmoMeshGpu(vertices.ToArray(), indices.ToArray());
    }

    private GizmoMeshGpu CreateGizmoRotationArcMesh()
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

        return CreateGizmoMeshGpu(vertices.ToArray(), indices.ToArray());
    }

    private GizmoMeshGpu CreateGizmoScaleHandleMesh()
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

        return CreateGizmoMeshGpu(v, idx);
    }

    private GizmoMeshGpu CreateGizmoScaleLineMesh()
    {
        const float length = 0.8f;
        float thickness = 0.015f;
        int segments = 8;

        var vertices = new List<float>();
        var indices = new List<uint>();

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
            vertices.AddRange(new float[] { x1, length, z1, 0, 1, 0, 0, 0 });
            vertices.AddRange(new float[] { x2, length, z2, 0, 1, 0, 0, 0 });

            indices.AddRange(new uint[] { baseIndex, baseIndex + 2, baseIndex + 1, baseIndex + 1, baseIndex + 2, baseIndex + 3 });
        }

        return CreateGizmoMeshGpu(vertices.ToArray(), indices.ToArray());
    }

    private GizmoMeshGpu CreateGizmoCenterCubeMesh()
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

        return CreateGizmoMeshGpu(v, idx);
    }

    private GizmoMeshGpu CreateGizmoMeshGpu(float[] vertices, uint[] indices)
    {
        GizmoMeshGpu gpu = new();
        gpu.VertexCount = (uint)(vertices.Length / 8);
        gpu.HasIndexBuffer = indices.Length > 0;
        gpu.IndexCount = (uint)indices.Length;

        CreateBuffer((ulong)(vertices.Length * sizeof(float)), BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out gpu.VertexBuffer, out gpu.VertexMemory);
        void* mapped = null;
        _vk.MapMemory(_device, gpu.VertexMemory, 0, Vk.WholeSize, 0, &mapped);
        fixed (float* src = vertices)
            System.Buffer.MemoryCopy(src, mapped, vertices.Length * sizeof(float), vertices.Length * sizeof(float));
        _vk.UnmapMemory(_device, gpu.VertexMemory);

        if (gpu.HasIndexBuffer)
        {
            CreateBuffer((ulong)(indices.Length * sizeof(uint)), BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out gpu.IndexBuffer, out gpu.IndexMemory);
            void* mappedI = null;
            _vk.MapMemory(_device, gpu.IndexMemory, 0, Vk.WholeSize, 0, &mappedI);
            fixed (uint* srcI = indices)
                System.Buffer.MemoryCopy(srcI, mappedI, indices.Length * sizeof(uint), indices.Length * sizeof(uint));
            _vk.UnmapMemory(_device, gpu.IndexMemory);
        }

        return gpu;
    }

    private void DestroyGizmoResources()
    {
        DestroyGizmoMesh(ref _gizmoArrow);
        DestroyGizmoMesh(ref _gizmoRotationArc);
        DestroyGizmoMesh(ref _gizmoScaleHandle);
        DestroyGizmoMesh(ref _gizmoScaleLine);
        DestroyGizmoMesh(ref _gizmoCenterCube);
    }

    private void DestroyGizmoMesh(ref GizmoMeshGpu? gpu)
    {
        if (gpu == null)
            return;

        if (gpu.Value.VertexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.Value.VertexBuffer, null);
        if (gpu.Value.VertexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.Value.VertexMemory, null);

        if (gpu.Value.IndexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.Value.IndexBuffer, null);
        if (gpu.Value.IndexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.Value.IndexMemory, null);

        gpu = null;
    }

    private bool TryGetOrCreateMeshGpu(Mesh mesh, out MeshGpu gpu)
    {
        if (_meshGpu.TryGetValue(mesh, out gpu))
        {
            if (gpu.StrideFloats == mesh.GetVertexStride())
                return true;

            DestroyMeshGpu(gpu);
            _meshGpu.Remove(mesh);
        }

        int stride = mesh.GetVertexStride();
        if (stride != 8 && stride != 12)
            return false;

        float[] v = mesh.GetVertexData();
        uint[]? idx = mesh.GetIndexData();

        gpu = new MeshGpu();
        gpu.StrideFloats = stride;
        gpu.VertexCount = (uint)mesh.VertexCount;
        gpu.HasIndex = idx != null && idx.Length > 0;
        gpu.IndexCount = gpu.HasIndex ? (uint)idx!.Length : 0;

        CreateBuffer((ulong)(v.Length * sizeof(float)), BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out gpu.VertexBuffer, out gpu.VertexMemory);
        void* mapped = null;
        _vk.MapMemory(_device, gpu.VertexMemory, 0, Vk.WholeSize, 0, &mapped);
        fixed (float* src = v)
            System.Buffer.MemoryCopy(src, mapped, v.Length * sizeof(float), v.Length * sizeof(float));
        _vk.UnmapMemory(_device, gpu.VertexMemory);

        if (gpu.HasIndex)
        {
            CreateBuffer((ulong)(idx!.Length * sizeof(uint)), BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out gpu.IndexBuffer, out gpu.IndexMemory);
            void* mappedI = null;
            _vk.MapMemory(_device, gpu.IndexMemory, 0, Vk.WholeSize, 0, &mappedI);
            fixed (uint* srcI = idx)
                System.Buffer.MemoryCopy(srcI, mappedI, idx.Length * sizeof(uint), idx.Length * sizeof(uint));
            _vk.UnmapMemory(_device, gpu.IndexMemory);
        }

        _meshGpu[mesh] = gpu;
        return true;
    }

    private void DestroyMeshGpu(MeshGpu gpu)
    {
        if (gpu.VertexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.VertexBuffer, null);
        if (gpu.VertexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.VertexMemory, null);

        if (gpu.IndexBuffer.Handle != 0)
            _vk.DestroyBuffer(_device, gpu.IndexBuffer, null);
        if (gpu.IndexMemory.Handle != 0)
            _vk.FreeMemory(_device, gpu.IndexMemory, null);
    }

    private void CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags props, out VkBuffer buffer, out DeviceMemory memory)
    {
        BufferCreateInfo info = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &info, null, out buffer) != Result.Success)
            throw new InvalidOperationException("vkCreateBuffer failed.");

        _vk.GetBufferMemoryRequirements(_device, buffer, out var req);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, props)
        };
        if (_vk.AllocateMemory(_device, &alloc, null, out memory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(buffer) failed.");

        _vk.BindBufferMemory(_device, buffer, memory, 0);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out var memProperties);

        for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        }

        throw new InvalidOperationException("Failed to find suitable Vulkan memory type.");
    }

    private void TransitionColor(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_colorLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.TopOfPipeBit;

        if (_colorLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (_colorLayout == ImageLayout.ColorAttachmentOptimal)
        {
            srcAccess = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (_colorLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }

        if (newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            dstAccess = AccessFlags.ColorAttachmentWriteBit;
            dstStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _colorLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _colorImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);

        _colorLayout = newLayout;
    }

    private void TransitionDepth(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_depthLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.EarlyFragmentTestsBit;

        if (_depthLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            srcAccess = AccessFlags.DepthStencilAttachmentWriteBit;
            srcStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (_depthLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }

        if (newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            dstAccess = AccessFlags.DepthStencilAttachmentWriteBit;
            dstStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _depthLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _depthImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);

        _depthLayout = newLayout;
    }
}
