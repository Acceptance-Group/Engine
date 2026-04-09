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
    private Image _taaHistoryImage;
    private DeviceMemory _taaHistoryMemory;
    private ImageView _taaHistoryView;
    private ImageLayout _taaHistoryLayout = ImageLayout.Undefined;
    private bool _taaHistoryValid;
    private uint _taaFrameIndex;
    private Matrix4 _prevViewProjection = Matrix4.Identity;
    private bool _hasPrevViewProjection;
    private Vector3 _prevCameraPosition;
    private bool _hasPrevCameraPosition;

    private Image _depthImage;
    private DeviceMemory _depthMemory;
    private ImageView _depthView;
    private ImageLayout _depthLayout = ImageLayout.Undefined;
    private readonly Format _depthFormat = Format.D32Sfloat;

    // G-Buffer for deferred rendering
    private Image _gbufferNormalImage;
    private DeviceMemory _gbufferNormalMemory;
    private ImageView _gbufferNormalView;
    private ImageLayout _gbufferNormalLayout = ImageLayout.Undefined;

    private Image _gbufferAlbedoImage;
    private DeviceMemory _gbufferAlbedoMemory;
    private ImageView _gbufferAlbedoView;
    private ImageLayout _gbufferAlbedoLayout = ImageLayout.Undefined;

    private Image _gbufferPbrImage;
    private DeviceMemory _gbufferPbrMemory;
    private ImageView _gbufferPbrView;
    private ImageLayout _gbufferPbrLayout = ImageLayout.Undefined;

    // Motion Vectors buffer for Motion Blur
    private Image _gbufferMotionVectorsImage;
    private DeviceMemory _gbufferMotionVectorsMemory;
    private ImageView _gbufferMotionVectorsView;
    private ImageLayout _gbufferMotionVectorsLayout = ImageLayout.Undefined;
    private PipelineLayout _motionVectorsPipelineLayout;
    private Pipeline _motionVectorsPipeline;
    private ShaderModule _motionVectorsCsModule;
    private byte[]? _motionVectorsCsSpirv;

    private RenderPass _gbufferRenderPass;
    private Framebuffer _gbufferFramebuffer;

    // SSGI (Screen Space Global Illumination)
    private Image _ssgiImage;
    private DeviceMemory _ssgiMemory;
    private ImageView _ssgiView;
    private ImageLayout _ssgiLayout = ImageLayout.Undefined;
    private DescriptorSetLayout _ssgiDescriptorSetLayout;
    private DescriptorSet _ssgiDescriptorSet;
    private PipelineLayout _ssgiPipelineLayout;
    private Pipeline _ssgiPipeline;
    private ShaderModule _ssgiCsModule;
    private byte[]? _ssgiCsSpirv;


    // Bloom
    private Image _bloomImage;
    private DeviceMemory _bloomImageMemory;
    private ImageView _bloomImageView;
    private ImageLayout _bloomImageLayout = ImageLayout.Undefined;
    private Image _bloomTempImage;
    private DeviceMemory _bloomTempMemory;
    private ImageView _bloomTempView;
    private ImageLayout _bloomTempLayout = ImageLayout.Undefined;
    private DescriptorSetLayout _bloomDescriptorSetLayout;
    private DescriptorSet _bloomDownDescriptorSet;
    private DescriptorSet _bloomUpDescriptorSet;
    private PipelineLayout _bloomDownPipelineLayout;
    private Pipeline _bloomDownPipeline;
    private ShaderModule _bloomDownCsModule;
    private byte[]? _bloomDownCsSpirv;
    private PipelineLayout _bloomUpPipelineLayout;
    private Pipeline _bloomUpPipeline;
    private ShaderModule _bloomUpCsModule;
    private byte[]? _bloomUpCsSpirv;
    private PipelineLayout _bloomCompositePipelineLayout;
    private Pipeline _bloomCompositePipeline;
    private ShaderModule _bloomCompositeCsModule;
    private byte[]? _bloomCompositeCsSpirv;
    public bool EnableBloom { get; set; } = false;
    public float BloomThreshold { get; set; } = 1.0f;
    public float BloomIntensity { get; set; } = 0.04f;

    // Vignette
    public bool EnableVignette { get; set; } = false;
    public float VignetteIntensity { get; set; } = 0.5f;
    public float VignetteRadius { get; set; } = 0.75f;
    public float VignetteSmoothness { get; set; } = 0.5f;
    private PipelineLayout _vignettePipelineLayout;
    private Pipeline _vignettePipeline;
    private ShaderModule _vignetteCsModule;
    private byte[]? _vignetteCsSpirv;

    // SSR (Screen-Space Reflections)
    private Image _ssrImage;
    private DeviceMemory _ssrMemory;
    private ImageView _ssrView;
    private ImageLayout _ssrLayout = ImageLayout.Undefined;
    private DescriptorSetLayout _ssrDescriptorSetLayout;
    private DescriptorSet _ssrDescriptorSet;
    private PipelineLayout _ssrPipelineLayout;
    private Pipeline _ssrPipeline;
    private ShaderModule _ssrCsModule;
    private byte[]? _ssrCsSpirv;
    public bool EnableSsr { get; set; } = false;

    // Deferred Lighting Pipeline
    private PipelineLayout _deferredLightingPipelineLayout;
    private Pipeline _deferredLightingPipeline;
    private ShaderModule _deferredLightingCsModule;
    private byte[]? _deferredLightingCsSpirv;
    private DescriptorSetLayout _deferredDescriptorSetLayout;
    private DescriptorPool _deferredDescriptorPool;
    private DescriptorSet _deferredDescriptorSet;

    // Directional cascade shadow format (depth compare)
    private readonly Format _shadowFormat = Format.D32Sfloat;
    // Spot/point moment shadow format (legacy VSM path kept for compatibility)
    private readonly Format _shadowMomentsFormat = Format.R32G32Sfloat;

    private RenderPass _renderPass;
    private Framebuffer _framebuffer;
    private RenderPass _depthPrepassRenderPass;
    private Framebuffer _depthPrepassFramebuffer;

    // SSAO/AO (foundation for GTAO)
    private Image _aoImage;
    private DeviceMemory _aoMemory;
    private ImageView _aoView;
    private ImageLayout _aoLayout = ImageLayout.Undefined;
    private Image _aoBlurImage;
    private DeviceMemory _aoBlurMemory;
    private ImageView _aoBlurView;
    private ImageLayout _aoBlurLayout = ImageLayout.Undefined;
    private Sampler _aoSampler;
    private PipelineLayout _aoPipelineLayout;
    private Pipeline _aoPipeline;
    private ShaderModule _aoCsModule;
    private byte[]? _aoCsSpirv;

    private Pipeline _aoBlurHorzPipeline;
    private Pipeline _aoBlurVertPipeline;
    private ShaderModule _aoBlurHorzCsModule;
    private ShaderModule _aoBlurVertCsModule;
    private byte[]? _aoBlurHorzSpirv;
    private byte[]? _aoBlurVertSpirv;

    // Forward+ clustered light assignment (GPU driven)
    private Pipeline _clusterCullPipeline;
    private ShaderModule _clusterCullCsModule;
    private byte[]? _clusterCullCsSpirv;

    private PipelineLayout _pipelineLayout;
    private Pipeline _pipelineStride8;
    private Pipeline _pipelineStride12;
    private Pipeline _depthPrepassPipelineStride8;
    private Pipeline _depthPrepassPipelineStride12;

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
    private VkBuffer _clusterStatsBuffer;
    private DeviceMemory _clusterStatsMemory;
    private ulong _clusterStatsBufferSize;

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
    private byte[]? _shadowPsSpirv;
    private ShaderModule _shadowPsModule;

    // Legacy VSM toggle (kept for compatibility; depth shadows always disable this)
    private Pipeline _shadowMipPipeline;
    private PipelineLayout _shadowMipPipelineLayout;
    private ShaderModule _shadowMipCsModule;
    private bool _useVsm = false;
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

    private ShaderModule _vsModule;
    private ShaderModule _psModule;
    private byte[]? _vsSpirv;
    private byte[]? _psSpirv;

    // Use Slang on macOS, DXC on Windows.
    private readonly IShaderCompiler _shaderCompiler =
        OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : new DxcShaderCompiler();

    private readonly Dictionary<MeshRenderer, Vector3> _prevRendererWorldPos = new();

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
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

struct PointShadowMatrixGpu
{
    float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

struct PushConstants
{
    float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
    float4 PbrParams;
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
    float Depth : TEXCOORD0;
};

VSOut main(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    float4 posLS = mul(gPointShadowMatrices[gPush.CascadeIndex].ViewProjection, posWS);
    o.PositionCS = posLS;
    o.Depth = posLS.z / posLS.w * 0.5 + 0.5;
    return o;
}

struct PSOut
{
    float2 Moments : SV_Target0;
};

PSOut PSMain(VSOut input)
{
    // EVSM: store exponential moments
    float depth = saturate(input.Depth);

    float expFactor = 10.0;
    float m1 = exp(depth * expFactor);
    float m2 = exp(depth * depth * expFactor);

    PSOut o;
    o.Moments = float2(m1, m2);
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "main", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_PointShadow_VS");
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

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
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
                DepthBiasEnable = false,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            // No depth/stencil test for VSM
            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = false,
                DepthWriteEnable = false
            };

            // Color blend for VSM moments
            PipelineColorBlendAttachmentState colorBlendAtt = new()
            {
                BlendEnable = false,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &colorBlendAtt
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

        // Forward-Z for shadow maps (LessOrEqual, clear=1.0) — Vulkan clip Z in [0,1]
        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView(fov, 1.0f, nearPlane, farPlane);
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
        // Forward-Z for shadow maps (LessOrEqual, clear=1.0)
        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView(global::System.MathF.PI * 0.5f, 1.0f, nearPlane, farPlane);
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
        public uint _pad0; // padding to match HLSL alignment
        public uint _pad1;
        public uint _pad2;
        public uint _pad3; // extra padding for HLSL float3 alignment
        public Vector4 PbrParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public Matrix4 ViewProjection;
        public Matrix4 PrevViewProjection;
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
        public Vector3 _pad1;
        public uint FeatureFlags;
        public Vector3 _pad0;
        public Vector4 CameraPosition;
        public Vector4 CameraVelocity; // xyz = velocity, w = speed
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

    public bool IsDeferredRendering { get; private set; } = true;
    public ImageView GBufferNormalView => _gbufferNormalView;
    public ImageView GBufferAlbedoView => _gbufferAlbedoView;
    public ImageView GBufferPbrView => _gbufferPbrView;
    public ImageView SsgiView => _ssgiView;

    public bool EnableSsgi { get; set; } = false;
    public bool EnableDeferredLighting
    {
        get => !_useForwardShader;
        set
        {
            bool newValue = value;
            _useForwardShader = !newValue;
            
            // When switching to Forward+, disable Deferred-only effects
            if (!newValue)
            {
                EnableSsgi = false;
                EnableSsr = false;
                EnableBloom = false;
                EnableVignette = false;
                
            }
            
            // Destroy forward pipelines to recreate with correct mode
            if (_forwardPipelineStride8.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _forwardPipelineStride8, null);
                _forwardPipelineStride8 = default;
            }
            if (_forwardPipelineStride12.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _forwardPipelineStride12, null);
                _forwardPipelineStride12 = default;
            }
            // Destroy G-buffer pipelines to recreate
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
            // Destroy G-buffer render pass to recreate with correct attachment layout
            if (_gbufferRenderPass.Handle != 0)
            {
                _vk.DestroyRenderPass(_device, _gbufferRenderPass, null);
                _gbufferRenderPass = default;
            }
        }
    }

    private bool _shadowResourcesNeedRecreation = false;

    /// <summary>
    /// Forces recreation of shadow resources when shadow settings change (resolution, quality, etc.)
    /// </summary>
    public void InvalidateShadowResources()
    {
        System.Console.WriteLine($"[VulkanViewportRenderer] InvalidateShadowResources() called. Current shadow map size: {_shadowMapSize}");
        // Mark resources as needing recreation - actual recreation happens at the start of next Render()
        _shadowResourcesNeedRecreation = true;
        
    }

    private uint _currentShadowImageWidth = 0;
    private uint _currentShadowImageHeight = 0;

    private bool _useForwardShader = true;
    private byte[]? _forwardVsSpirv;
    private byte[]? _forwardPsSpirv;
    private ShaderModule _forwardVsModule;
    private ShaderModule _forwardPsModule;
    private Pipeline _forwardPipelineStride8;
    private Pipeline _forwardPipelineStride12;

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
        CreateTaaHistoryTarget(_width, _height);
        CreateDepthTarget(_width, _height);
        CreateAoTarget(_width, _height);
        CreateAoBlurTarget(_width, _height);
        CreateGBufferTargets(_width, _height);
        CreateRenderPassIfNeeded();
        CreateGBufferRenderPassIfNeeded();
        CreateDepthPrepassRenderPassIfNeeded();
        CreateFramebuffer();
        EnsurePipelines();
    }

    public void Render(CommandBuffer cmd, Camera camera, MeshRenderer[]? renderers, Light[]? lights, ShadowSettings? shadowSettings)
    {
        if (_colorImage.Handle == 0)
            return;

        // Check if shadow resources need recreation (requested from UI thread)
        if (_shadowResourcesNeedRecreation)
        {
            
            DestroyShadowPassResources();
            DestroyShadowPlaceholderResources();
            _shadowResourcesNeedRecreation = false;
        }

        if (shadowSettings != null)
            SetShadowMapSize((uint)global::System.Math.Clamp(shadowSettings.ShadowMapResolution, 512, 8192));

        // Ensure shadow resources are created (even if shadows disabled, we need placeholder)
        EnsureShadowPassResources();

        EnsurePipelines();

        bool hasDirectional = true;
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
        globals.PrevViewProjection = _hasPrevViewProjection ? _prevViewProjection : camera.ViewProjectionMatrix;
        globals.View = camera.ViewMatrix;
        globals.CameraPosition = new Vector4(camera.Position.X, camera.Position.Y, camera.Position.Z, 1.0f);
        // Used by cluster culling compute shader to project light bounds in screen space.
        globals._pad1 = camera.Right;
        globals._pad0 = camera.Up;

        float desiredShadowDistance = shadowSettings?.ShadowDistance ?? 120.0f;
        float shadowDistance = global::System.MathF.Min(camera.FarPlane, desiredShadowDistance);
        if (shadowDistance <= camera.NearPlane)
            shadowDistance = camera.NearPlane + 1.0f;

        Vector4 splits = CalculateCascadeSplits(camera.NearPlane, shadowDistance);
        globals.CascadeSplits = splits;

        bool shadowSettingsEnabled = shadowSettings?.Enabled ?? true;
        bool shadowEnabledDir = shadowSettingsEnabled && hasDirectional;
        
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

        float shadowStrength = shadowSettings?.ShadowStrength ?? 0.8f;
        float shadowSoftness = shadowSettings?.ShadowSoftness ?? 5.0f;
        float vsmMinVariance = shadowSettings?.VsmMinVariance ?? 0.00001f;
        float vsmLightBleedReduction = shadowSettings?.VsmLightBleedReduction ?? 0.5f;

        globals.ShadowParams = new Vector4(shadowEnabledDir ? 1.0f : 0.0f, shadowStrength, shadowSoftness, texelUv);
        globals.ShadowControl = new Vector4(vsmMinVariance, vsmLightBleedReduction, 0.0f, 0.0f);
        float taaBlend = _taaHistoryValid ? ((_taaFrameIndex > 8) ? 0.08f : 0.04f) : 0.0f;
        float taaFramePhase = (float)(_taaFrameIndex & 1023u);
        globals.ShadowControl2 = new Vector4(camera.NearPlane, shadowDistance, taaFramePhase, taaBlend);

        globals.ScreenParams = new Vector4(_width, _height, 1.0f / global::System.Math.Max(1u, _width), 1.0f / global::System.Math.Max(1u, _height));
        BuildClustersAndUpload(camera, lights, ref globals);

        EnsureDescriptorResources();

        void* mappedGlobals = null;
        _vk.MapMemory(_device, _globalsMemory, 0, Vk.WholeSize, 0, &mappedGlobals);
        *(Globals*)mappedGlobals = globals;
        _vk.UnmapMemory(_device, _globalsMemory);

        // Forward+ cluster assignment is now GPU-driven.
        uint clusterX = (uint)((_width + (uint)(ClusterTileSize - 1)) / (uint)ClusterTileSize);
        uint clusterY = (uint)((_height + (uint)(ClusterTileSize - 1)) / (uint)ClusterTileSize);
        uint clusterZ = (uint)ClusterZSlices;
        RecordClusterCullCompute(cmd, clusterX, clusterY, clusterZ);

        if (shadowEnabledDir)
        {
            EnsureShadowPipelines(); // Make sure shadow pipelines are created before recording
            RecordShadowPass(cmd, renderers);
        }
        RecordSpotShadowPass(cmd, renderers);
        RecordPointShadowPass(cmd, renderers);

        RecordDepthPrepass(cmd, renderers);

        RecordAoCompute(cmd);
        RecordAoBlurCompute(cmd);

        if (EnableDeferredLighting)
        {
            RecordGBufferPass(cmd, renderers);
            RecordDeferredLightingCompute(cmd);
        }
        else
        {
            RecordForwardPass(cmd, renderers, camera);
        }

        // Post-process compute passes (run after primary lighting)
        if (EnableSsgi)
            RecordSsgiCompute(cmd);

        if (EnableSsr)
            RecordSsrCompute(cmd);

        if (EnableBloom)
            RecordBloomCompute(cmd);

        // Calculate camera velocity for motion blur
        Vector3 cameraVelocity = Vector3.Zero;
        if (_hasPrevCameraPosition)
        {
            cameraVelocity = camera.Position - _prevCameraPosition;
        }
        // Update globals with post-process parameters
        globals.ShadowControl2 = new Vector4(VignetteIntensity, VignetteRadius, VignetteSmoothness, 0.0f);
        void* mappedGlobals2 = null;
        _vk.MapMemory(_device, _globalsMemory, 0, Vk.WholeSize, 0, &mappedGlobals2);
        *(Globals*)mappedGlobals2 = globals;
        _vk.UnmapMemory(_device, _globalsMemory);

        if (EnableVignette)
            RecordVignetteCompute(cmd);



        UpdateTaaHistory(cmd);

        _prevViewProjection = camera.ViewProjectionMatrix;
        _hasPrevViewProjection = true;
        _prevCameraPosition = camera.Position;
        _hasPrevCameraPosition = true;
    }

    private void RecordForwardPass(CommandBuffer cmd, MeshRenderer[]? renderers, Camera camera)
    {
        if (_renderPass.Handle == 0 || _framebuffer.Handle == 0)
            return;

        TransitionColor(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue* clears = stackalloc ClearValue[2];
        clears[0] = new ClearValue(); clears[0].Color = new ClearColorValue(0.06f, 0.06f, 0.08f, 1.0f);
        clears[1] = new ClearValue(); clears[1].DepthStencil = new ClearDepthStencilValue(0.0f, 0);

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

                Pipeline p = mg.StrideFloats == 12 ? _forwardPipelineStride12 : _forwardPipelineStride8;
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
                float metallic = r.Material?.Metallic ?? 0.0f;
                float roughness = r.Material?.Roughness ?? 0.62f;
                float reflectance = r.Material?.Reflectance ?? 0.5f;
                float occlusion = r.Material?.Occlusion ?? 1.0f;
                pc.PbrParams = new Vector4(metallic, roughness, reflectance, occlusion);
                _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &pc);

                if (mg.HasIndex)
                {
                    _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                }
                else
                    _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
            }
        }

        _vk.CmdEndRenderPass(cmd);
        // Forward render pass FinalLayout = ShaderReadOnlyOptimal for color, DepthStencilAttachmentOptimal for depth
        _colorLayout = ImageLayout.ShaderReadOnlyOptimal;
        _depthLayout = ImageLayout.DepthStencilAttachmentOptimal;
    }

    private void RecordGBufferPass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        if (_gbufferRenderPass.Handle == 0 || _gbufferFramebuffer.Handle == 0)
            return;

        // Transition G-buffer images to color attachment layout
        TransitionGBufferNormal(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionGBufferAlbedo(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionGBufferPbr(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue* clears = stackalloc ClearValue[4];
        clears[0] = new ClearValue(); clears[0].Color = new ClearColorValue(0, 0, 0, 1);
        clears[1] = new ClearValue(); clears[1].Color = new ClearColorValue(0, 0, 0, 1);
        clears[2] = new ClearValue(); clears[2].Color = new ClearColorValue(0, 0, 0, 1);
        clears[3] = new ClearValue(); clears[3].DepthStencil = new ClearDepthStencilValue(0.0f, 0);

        RenderPassBeginInfo rp = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _gbufferRenderPass,
            Framebuffer = _gbufferFramebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_width, _height)),
            ClearValueCount = 4,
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
                if (r == null || !r.Enabled || r.GameObject?.Active != true) continue;
                if (r.Transform == null || r.Mesh == null) continue;
                if (!TryGetOrCreateMeshGpu(r.Mesh, out var mg)) continue;

                Pipeline p = mg.StrideFloats == 12 ? _pipelineStride12 : _pipelineStride8;
                if (p.Handle == 0) continue;

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &ds, 0, null);

                VkBuffer vb = mg.VertexBuffer;
                ulong vbOffset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                PushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;
                pc.BaseColor = r.Material?.BaseColor ?? Vector4.One;
                float metallic = r.Material?.Metallic ?? 0.0f;
                float roughness = r.Material?.Roughness ?? 0.62f;
                float reflectance = r.Material?.Reflectance ?? 0.5f;
                float occlusion = r.Material?.Occlusion ?? 1.0f;
                pc.PbrParams = new Vector4(metallic, roughness, reflectance, occlusion);
                _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &pc);

                if (mg.HasIndex)
                {
                    _vk.CmdBindIndexBuffer(cmd, mg.IndexBuffer, 0, IndexType.Uint32);
                    _vk.CmdDrawIndexed(cmd, mg.IndexCount, 1, 0, 0, 0);
                }
                else
                    _vk.CmdDraw(cmd, mg.VertexCount, 1, 0, 0);
            }
        }

        _vk.CmdEndRenderPass(cmd);
        // GBuffer render pass: FinalLayout = ShaderReadOnlyOptimal for all 3 G-buffers, depth stays AttachmentOptimal
        _gbufferNormalLayout = ImageLayout.ShaderReadOnlyOptimal;
        _gbufferAlbedoLayout = ImageLayout.ShaderReadOnlyOptimal;
        _gbufferPbrLayout    = ImageLayout.ShaderReadOnlyOptimal;
        _depthLayout = ImageLayout.DepthStencilAttachmentOptimal;
    }

    private void RecordDeferredLightingCompute(CommandBuffer cmd)
    {
        if (_deferredLightingPipeline.Handle == 0)
            return;

        // Transition G-buffer textures to shader read-only for sampling
        TransitionGBufferNormal(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionGBufferAlbedo(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionGBufferPbr(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilReadOnlyOptimal);

        // Transition color output to general for compute shader write
        TransitionColor(cmd, ImageLayout.General);

        UpdateDeferredLightingDescriptors();

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _deferredLightingPipeline);
        DescriptorSet ds = _deferredDescriptorSet;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _deferredLightingPipelineLayout, 0, 1, &ds, 0, null);

        uint gx = (_width + 7) / 8;
        uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);

        // Transition to shader read for potential TAA/history copy
        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordSsgiCompute(CommandBuffer cmd)
    {
        if (_ssgiCsSpirv == null) return;
        EnsureSsgiPipeline();
        if (_ssgiPipeline.Handle == 0) return;

        // Needs G-buffer normals and depth in shader-read
        TransitionGBufferNormal(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionGBufferAlbedo(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilReadOnlyOptimal);
        // SSGI writes directly into the color output additively
        TransitionColor(cmd, ImageLayout.General);

        DescriptorSet ds = _deferredDescriptorSet;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _ssgiPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _ssgiPipelineLayout, 0, 1, &ds, 0, null);
        uint gx = (_width + 7) / 8; uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);
        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordSsrCompute(CommandBuffer cmd)
    {
        if (_ssrCsSpirv == null) return;
        EnsureSsrPipeline();
        if (_ssrPipeline.Handle == 0) return;

        TransitionGBufferNormal(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionGBufferPbr(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilReadOnlyOptimal);
        TransitionColor(cmd, ImageLayout.General);

        DescriptorSet ds = _deferredDescriptorSet;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _ssrPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _ssrPipelineLayout, 0, 1, &ds, 0, null);
        uint gx = (_width + 7) / 8; uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);
        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordBloomCompute(CommandBuffer cmd)
    {
        if (_bloomDownCsSpirv == null) return;
        EnsureBloomPipelines();
        if (_bloomDownPipeline.Handle == 0) return;

        // Bloom: read from color (as texture), add bloom, write back to color
        // Need General layout for RWTexture2D write
        TransitionColor(cmd, ImageLayout.General);

        DescriptorSet ds = _deferredDescriptorSet;

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _bloomDownPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _bloomDownPipelineLayout, 0, 1, &ds, 0, null);
        uint gx = (_width + 7) / 8; uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);

        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordVignetteCompute(CommandBuffer cmd)
    {
        if (_vignetteCsSpirv == null) return;
        EnsureVignettePipeline();
        if (_vignettePipeline.Handle == 0) return;

        TransitionColor(cmd, ImageLayout.General);

        DescriptorSet ds = _deferredDescriptorSet;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _vignettePipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _vignettePipelineLayout, 0, 1, &ds, 0, null);
        uint gx = (_width + 7) / 8; uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);

        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void EnsureVignettePipeline()
    {
        if (_vignettePipeline.Handle != 0) return;
        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        if (_vignetteCsSpirv == null) return;
        if (_vignetteCsModule.Handle == 0) _vignetteCsModule = CreateShaderModule(_vignetteCsSpirv);
        if (_vignettePipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _deferredDescriptorSetLayout;
            PipelineLayoutCreateInfo pli = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
            _vk.CreatePipelineLayout(_device, &pli, null, out _vignettePipelineLayout);
        }
        byte* entry = stackalloc byte[7] { (byte)'C', (byte)'S', (byte)'M', (byte)'a', (byte)'i', (byte)'n', 0 };
        PipelineShaderStageCreateInfo stage = new() { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = _vignetteCsModule, PName = entry };
        ComputePipelineCreateInfo ci = new() { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = _vignettePipelineLayout };
        _vk.CreateComputePipelines(_device, default, 1, &ci, null, out _vignettePipeline);
    }

    private void EnsureSsgiPipeline()
    {
        if (_ssgiPipeline.Handle != 0) return;
        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        if (_ssgiCsSpirv == null) return;
        if (_ssgiCsModule.Handle == 0) _ssgiCsModule = CreateShaderModule(_ssgiCsSpirv);
        if (_ssgiPipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _deferredDescriptorSetLayout;
            PipelineLayoutCreateInfo pli = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
            _vk.CreatePipelineLayout(_device, &pli, null, out _ssgiPipelineLayout);
        }
        byte* entry = stackalloc byte[7] { (byte)'C', (byte)'S', (byte)'M', (byte)'a', (byte)'i', (byte)'n', 0 };
        PipelineShaderStageCreateInfo stage = new() { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = _ssgiCsModule, PName = entry };
        ComputePipelineCreateInfo ci = new() { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = _ssgiPipelineLayout };
        _vk.CreateComputePipelines(_device, default, 1, &ci, null, out _ssgiPipeline);
    }

    private void EnsureSsrPipeline()
    {
        if (_ssrPipeline.Handle != 0) return;
        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        if (_ssrCsSpirv == null) return;
        if (_ssrCsModule.Handle == 0) _ssrCsModule = CreateShaderModule(_ssrCsSpirv);
        if (_ssrPipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _deferredDescriptorSetLayout;
            PipelineLayoutCreateInfo pli = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
            _vk.CreatePipelineLayout(_device, &pli, null, out _ssrPipelineLayout);
        }
        byte* entry = stackalloc byte[7] { (byte)'C', (byte)'S', (byte)'M', (byte)'a', (byte)'i', (byte)'n', 0 };
        PipelineShaderStageCreateInfo stage = new() { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = _ssrCsModule, PName = entry };
        ComputePipelineCreateInfo ci = new() { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = _ssrPipelineLayout };
        _vk.CreateComputePipelines(_device, default, 1, &ci, null, out _ssrPipeline);
    }

    private void EnsureBloomPipelines()
    {
        if (_bloomDownPipeline.Handle != 0) return;
        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        if (_bloomDownCsSpirv == null) return;
        
        if (_bloomDownCsModule.Handle == 0) _bloomDownCsModule = CreateShaderModule(_bloomDownCsSpirv);
        if (_bloomDownPipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _deferredDescriptorSetLayout;
            PipelineLayoutCreateInfo pli = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout };
            _vk.CreatePipelineLayout(_device, &pli, null, out _bloomDownPipelineLayout);
        }
        byte* entry = stackalloc byte[7] { (byte)'C', (byte)'S', (byte)'M', (byte)'a', (byte)'i', (byte)'n', 0 };
        PipelineShaderStageCreateInfo stage = new() { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = _bloomDownCsModule, PName = entry };
        ComputePipelineCreateInfo ci = new() { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = _bloomDownPipelineLayout };
        _vk.CreateComputePipelines(_device, default, 1, &ci, null, out _bloomDownPipeline);
    }

    private void RecordAoCompute(CommandBuffer cmd)
    {
        if (_aoImage.Handle == 0 || _depthImage.Handle == 0)
            return;

        EnsureAoPipeline();

        // Depth prepass wrote depth; switch to read-only for sampling.
        TransitionDepth(cmd, ImageLayout.DepthStencilReadOnlyOptimal);

        // Write AO in compute, then sample it in main pass.
        TransitionAo(cmd, ImageLayout.General);

        DescriptorSet ds = _descriptorSet;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _aoPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _aoPipelineLayout, 0, 1, &ds, 0, null);

        uint gx = (_width + 7) / 8;
        uint gy = (_height + 7) / 8;
        _vk.CmdDispatch(cmd, gx, gy, 1);

        TransitionAo(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordAoBlurCompute(CommandBuffer cmd)
    {
        if (_aoImage.Handle == 0 || _aoBlurImage.Handle == 0)
            return;

        EnsureAoBlurPipelines();

        uint gx = (_width + 7) / 8;
        uint gy = (_height + 7) / 8;
        DescriptorSet ds = _descriptorSet;

        // Horizontal pass: raw AO (t11) -> blur AO (u13)
        TransitionAoBlur(cmd, ImageLayout.General);
        UpdateAoDescriptors(sampledView: _aoView, sampledLayout: ImageLayout.ShaderReadOnlyOptimal, storageView: _aoBlurView, storageLayout: ImageLayout.General);

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _aoBlurHorzPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _aoPipelineLayout, 0, 1, &ds, 0, null);
        _vk.CmdDispatch(cmd, gx, gy, 1);
        TransitionAoBlur(cmd, ImageLayout.ShaderReadOnlyOptimal);

        // Vertical pass: blur AO (t11) -> raw AO (u13)
        TransitionAo(cmd, ImageLayout.General);
        UpdateAoDescriptors(sampledView: _aoBlurView, sampledLayout: ImageLayout.ShaderReadOnlyOptimal, storageView: _aoView, storageLayout: ImageLayout.General);

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _aoBlurVertPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _aoPipelineLayout, 0, 1, &ds, 0, null);
        _vk.CmdDispatch(cmd, gx, gy, 1);
        TransitionAo(cmd, ImageLayout.ShaderReadOnlyOptimal);

        // Ensure main pass samples final AO from raw image.
        UpdateAoDescriptors(sampledView: _aoView, sampledLayout: ImageLayout.ShaderReadOnlyOptimal, storageView: _aoView, storageLayout: ImageLayout.General);
    }

    private void RecordClusterCullCompute(CommandBuffer cmd, uint clusterX, uint clusterY, uint clusterZ)
    {
        if (clusterX == 0 || clusterY == 0 || clusterZ == 0)
            return;

        EnsureClusterCullPipeline();

        // Read previous frame overflow stat (if available), then reset counter for this dispatch.
        if (_clusterStatsMemory.Handle != 0)
        {
            void* mapped = null;
            _vk.MapMemory(_device, _clusterStatsMemory, 0, (ulong)sizeof(uint), 0, &mapped);
            LastFrameClusterDroppedLightRefs = (int)(*(uint*)mapped);
            *(uint*)mapped = 0;
            _vk.UnmapMemory(_device, _clusterStatsMemory);
        }

        DescriptorSet ds = _descriptorSet;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _clusterCullPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _aoPipelineLayout, 0, 1, &ds, 0, null);
        _vk.CmdDispatch(cmd, clusterX, clusterY, clusterZ);

        BufferMemoryBarrier* barriers = stackalloc BufferMemoryBarrier[2];
        barriers[0] = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = _clustersBuffer,
            Offset = 0,
            Size = Vk.WholeSize
        };
        barriers[1] = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = _lightIndicesBuffer,
            Offset = 0,
            Size = Vk.WholeSize
        };
        BufferMemoryBarrier statsBarrier = new()
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.HostReadBit | AccessFlags.HostWriteBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = _clusterStatsBuffer,
            Offset = 0,
            Size = Vk.WholeSize
        };

        _vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.FragmentShaderBit,
            0,
            0, null,
            2, barriers,
            0, null);

        _vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.HostBit,
            0,
            0, null,
            1, &statsBarrier,
            0, null);
    }

    private void UpdateAoDescriptors(ImageView sampledView, ImageLayout sampledLayout, ImageView storageView, ImageLayout storageLayout)
    {
        DescriptorImageInfo sampledInfo = new()
        {
            ImageView = sampledView,
            ImageLayout = sampledLayout
        };

        DescriptorImageInfo storageInfo = new()
        {
            ImageView = storageView,
            ImageLayout = storageLayout
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[2];

        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 11,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &sampledInfo
        };

        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 13,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &storageInfo
        };

        _vk.UpdateDescriptorSets(_device, 2, writes, 0, null);
    }

    private void UpdateDeferredLightingDescriptors()
    {
        if (_deferredDescriptorSet.Handle == 0)
            return;

        DescriptorBufferInfo globalsInfo      = new() { Buffer = _globalsBuffer,       Offset = 0, Range = (ulong)sizeof(Globals) };
        DescriptorBufferInfo lightsInfo       = new() { Buffer = _lightsBuffer,         Offset = 0, Range = _lightsBufferSize };
        DescriptorBufferInfo clustersInfo     = new() { Buffer = _clustersBuffer,       Offset = 0, Range = _clustersBufferSize };
        DescriptorBufferInfo lightIdxInfo     = new() { Buffer = _lightIndicesBuffer,   Offset = 0, Range = _lightIndicesBufferSize };
        DescriptorBufferInfo spotMatInfo      = new() { Buffer = _spotShadowMatricesBuffer,  Offset = 0, Range = _spotShadowMatricesBufferSize };
        DescriptorBufferInfo pointMatInfo     = new() { Buffer = _pointShadowMatricesBuffer, Offset = 0, Range = _pointShadowMatricesBufferSize };

        DescriptorImageInfo gNormalInfo   = new() { ImageView = _gbufferNormalView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo gAlbedoInfo   = new() { ImageView = _gbufferAlbedoView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo gPbrInfo      = new() { ImageView = _gbufferPbrView,    ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo shadowInfo    = new() { ImageView = _shadowView,        ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo spotInfo      = new() { ImageView = _spotShadowView,    ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo pointInfo     = new() { ImageView = _pointShadowView,   ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo aoInfo        = new() { ImageView = _aoBlurView,        ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo depthInfo     = new() { ImageView = _depthView,         ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal };
        DescriptorImageInfo colorOutInfo  = new() { ImageView = _colorView,         ImageLayout = ImageLayout.General };

        DescriptorImageInfo rawSampInfo = new() { Sampler = _shadowSamplerRaw };
        DescriptorImageInfo linSampInfo = new() { Sampler = _aoSampler };
        DescriptorImageInfo cmpSampInfo = new() { Sampler = _shadowSampler };

        WriteDescriptorSet* w = stackalloc WriteDescriptorSet[18];
        w[0]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 0,  DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer,  PBufferInfo = &globalsInfo };
        w[1]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 1,  DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &gNormalInfo };
        w[2]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 2,  DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &gAlbedoInfo };
        w[3]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 3,  DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &gPbrInfo };
        w[4]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 4,  DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,  PBufferInfo = &lightsInfo };
        w[5]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 5,  DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,  PBufferInfo = &clustersInfo };
        w[6]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 6,  DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,  PBufferInfo = &lightIdxInfo };
        w[7]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 7,  DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &shadowInfo };
        w[8]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 8,  DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &spotInfo };
        w[9]  = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 9,  DescriptorCount = 1, DescriptorType = DescriptorType.Sampler,        PImageInfo  = &rawSampInfo };
        w[10] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &pointInfo };
        w[11] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 11, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &aoInfo };
        w[12] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 12, DescriptorCount = 1, DescriptorType = DescriptorType.Sampler,        PImageInfo  = &linSampInfo };
        w[13] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 13, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage,   PImageInfo  = &colorOutInfo };
        w[14] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 14, DescriptorCount = 1, DescriptorType = DescriptorType.SampledImage,   PImageInfo  = &depthInfo };
        w[15] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 15, DescriptorCount = 1, DescriptorType = DescriptorType.Sampler,        PImageInfo  = &cmpSampInfo };
        w[16] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 16, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,  PBufferInfo = &spotMatInfo };
        w[17] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _deferredDescriptorSet, DstBinding = 17, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,  PBufferInfo = &pointMatInfo };
        _vk.UpdateDescriptorSets(_device, 18, w, 0, null);
    }

    private void UpdateTaaHistory(CommandBuffer cmd)
    {
        if (_colorImage.Handle == 0 || _taaHistoryImage.Handle == 0)
            return;

        // Source must be transfer-src for copy.
        TransitionColor(cmd, ImageLayout.TransferSrcOptimal);
        TransitionTaaHistory(cmd, ImageLayout.TransferDstOptimal);

        ImageCopy copy = new()
        {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            SrcOffset = new Offset3D(0, 0, 0),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstOffset = new Offset3D(0, 0, 0),
            Extent = new Extent3D(_width, _height, 1)
        };
        _vk.CmdCopyImage(cmd, _colorImage, ImageLayout.TransferSrcOptimal, _taaHistoryImage, ImageLayout.TransferDstOptimal, 1, &copy);

        // Restore expected runtime layouts.
        TransitionColor(cmd, ImageLayout.ShaderReadOnlyOptimal);
        TransitionTaaHistory(cmd, ImageLayout.ShaderReadOnlyOptimal);

        _taaHistoryValid = true;
        _taaFrameIndex++;
    }

    private void ClearAo(CommandBuffer cmd)
    {
        if (_aoImage.Handle == 0)
            return;

        TransitionAo(cmd, ImageLayout.TransferDstOptimal);

        ClearColorValue c = new(1.0f, 0, 0, 0);
        ImageSubresourceRange range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        _vk.CmdClearColorImage(cmd, _aoImage, ImageLayout.TransferDstOptimal, &c, 1, &range);

        TransitionAo(cmd, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RecordDepthPrepass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        if (_depthPrepassRenderPass.Handle == 0 || _depthPrepassFramebuffer.Handle == 0)
            return;

        TransitionDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue clear = new();
        clear.DepthStencil = new ClearDepthStencilValue(0.0f, 0);

        RenderPassBeginInfo rp = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _depthPrepassRenderPass,
            Framebuffer = _depthPrepassFramebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(_width, _height)),
            ClearValueCount = 1,
            PClearValues = &clear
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

                Pipeline p = mg.StrideFloats == 12 ? _depthPrepassPipelineStride12 : _depthPrepassPipelineStride8;
                if (p.Handle == 0)
                    continue;

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, p);
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &ds, 0, null);

                VkBuffer vb = mg.VertexBuffer;
                ulong vbOffset = 0;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);

                PushConstants pc = new();
                pc.Model = r.Transform.WorldMatrix;
                pc.BaseColor = Vector4.One;
                _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(PushConstants), &pc);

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
        // Depth prepass FinalLayout = DepthStencilAttachmentOptimal
        _depthLayout = ImageLayout.DepthStencilAttachmentOptimal;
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

        AttachmentDescription colorAtt = new()
        {
            Format = _shadowMomentsFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentReference colorRef = new(0, ImageLayout.ColorAttachmentOptimal);

        SubpassDescription subpass = new()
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

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &colorAtt,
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

        AttachmentDescription colorAtt = new()
        {
            Format = _shadowMomentsFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentReference colorRef = new(0, ImageLayout.ColorAttachmentOptimal);

        SubpassDescription subpass = new()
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

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &colorAtt,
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

        if (_clusterStatsBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _clusterStatsBuffer, null);
            _clusterStatsBuffer = default;
        }
        if (_clusterStatsMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _clusterStatsMemory, null);
            _clusterStatsMemory = default;
        }
        _clusterStatsBufferSize = 0;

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
        
        // Reset size tracking so resources will be recreated with correct size
        _currentShadowImageWidth = 0;
        _currentShadowImageHeight = 0;
        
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
            Format = _shadowMomentsFormat, // VSM moments (RG32F)
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.ColorAttachmentBit,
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
            Format = _shadowMomentsFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, SpotShadowMaxLights)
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
                Format = _shadowMomentsFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, i, 1)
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
            Format = _shadowMomentsFormat, // VSM moments (RG32F)
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.ColorAttachmentBit,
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
            Format = _shadowMomentsFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, layerCount)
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
                Format = _shadowMomentsFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, i, 1)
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
        if (_depthPrepassFramebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _depthPrepassFramebuffer, null);
            _depthPrepassFramebuffer = default;
        }

        if (_renderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _renderPass, null);
            _renderPass = default;

            DestroyPipelines();
        }
        if (_depthPrepassRenderPass.Handle != 0)
        {
            _vk.DestroyRenderPass(_device, _depthPrepassRenderPass, null);
            _depthPrepassRenderPass = default;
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
        if (_taaHistoryView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _taaHistoryView, null);
            _taaHistoryView = default;
        }
        if (_taaHistoryImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _taaHistoryImage, null);
            _taaHistoryImage = default;
        }
        if (_taaHistoryMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _taaHistoryMemory, null);
            _taaHistoryMemory = default;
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

        DestroyAoResources();

        // G-Buffer resources
        if (_gbufferNormalView.Handle != 0) { _vk.DestroyImageView(_device, _gbufferNormalView, null); _gbufferNormalView = default; }
        if (_gbufferNormalImage.Handle != 0) { _vk.DestroyImage(_device, _gbufferNormalImage, null); _gbufferNormalImage = default; }
        if (_gbufferNormalMemory.Handle != 0) { _vk.FreeMemory(_device, _gbufferNormalMemory, null); _gbufferNormalMemory = default; }

        if (_gbufferAlbedoView.Handle != 0) { _vk.DestroyImageView(_device, _gbufferAlbedoView, null); _gbufferAlbedoView = default; }
        if (_gbufferAlbedoImage.Handle != 0) { _vk.DestroyImage(_device, _gbufferAlbedoImage, null); _gbufferAlbedoImage = default; }
        if (_gbufferAlbedoMemory.Handle != 0) { _vk.FreeMemory(_device, _gbufferAlbedoMemory, null); _gbufferAlbedoMemory = default; }

        if (_gbufferPbrView.Handle != 0) { _vk.DestroyImageView(_device, _gbufferPbrView, null); _gbufferPbrView = default; }
        if (_gbufferPbrImage.Handle != 0) { _vk.DestroyImage(_device, _gbufferPbrImage, null); _gbufferPbrImage = default; }
        if (_gbufferPbrMemory.Handle != 0) { _vk.FreeMemory(_device, _gbufferPbrMemory, null); _gbufferPbrMemory = default; }

        if (_ssgiView.Handle != 0) { _vk.DestroyImageView(_device, _ssgiView, null); _ssgiView = default; }
        if (_ssgiImage.Handle != 0) { _vk.DestroyImage(_device, _ssgiImage, null); _ssgiImage = default; }
        if (_ssgiMemory.Handle != 0) { _vk.FreeMemory(_device, _ssgiMemory, null); _ssgiMemory = default; }

        if (_gbufferRenderPass.Handle != 0) { _vk.DestroyRenderPass(_device, _gbufferRenderPass, null); _gbufferRenderPass = default; }
        if (_gbufferFramebuffer.Handle != 0) { _vk.DestroyFramebuffer(_device, _gbufferFramebuffer, null); _gbufferFramebuffer = default; }

        _colorLayout = ImageLayout.Undefined;
        _taaHistoryLayout = ImageLayout.Undefined;
        _taaHistoryValid = false;
        _taaFrameIndex = 0;
        _hasPrevViewProjection = false;
        _hasPrevCameraPosition = false;
        _depthLayout = ImageLayout.Undefined;
    }

    private void DestroyAoResources()
    {
        if (_aoView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _aoView, null);
            _aoView = default;
        }
        if (_aoImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _aoImage, null);
            _aoImage = default;
        }

        if (_aoBlurView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _aoBlurView, null);
            _aoBlurView = default;
        }
        if (_aoBlurImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _aoBlurImage, null);
            _aoBlurImage = default;
        }

        if (_aoMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _aoMemory, null);
            _aoMemory = default;
        }

        if (_aoBlurMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _aoBlurMemory, null);
            _aoBlurMemory = default;
        }
        _aoLayout = ImageLayout.Undefined;
        _aoBlurLayout = ImageLayout.Undefined;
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
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.StorageBit,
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

    private void CreateTaaHistoryTarget(uint width, uint height)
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
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _taaHistoryImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(taa history) failed.");

        _vk.GetImageMemoryRequirements(_device, _taaHistoryImage, out var memReq);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _taaHistoryMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(taa history) failed.");

        _vk.BindImageMemory(_device, _taaHistoryImage, _taaHistoryMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _taaHistoryImage,
            ViewType = ImageViewType.Type2D,
            Format = _format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _taaHistoryView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(taa history) failed.");

        _taaHistoryLayout = ImageLayout.Undefined;
        _taaHistoryValid = false;
        _taaFrameIndex = 0;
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
            Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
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

    private void CreateAoTarget(uint width, uint height)
    {
        DestroyAoResources();

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = Format.R16Sfloat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _aoImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(ao) failed.");

        _vk.GetImageMemoryRequirements(_device, _aoImage, out var memReq);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (_vk.AllocateMemory(_device, &allocInfo, null, out _aoMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(ao) failed.");
        _vk.BindImageMemory(_device, _aoImage, _aoMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _aoImage,
            ViewType = ImageViewType.Type2D,
            Format = Format.R16Sfloat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        if (_vk.CreateImageView(_device, &viewInfo, null, out _aoView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(ao) failed.");

        if (_aoSampler.Handle == 0)
        {
            SamplerCreateInfo samp = new()
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Nearest,
                MinLod = 0,
                MaxLod = 0
            };
            if (_vk.CreateSampler(_device, &samp, null, out _aoSampler) != Result.Success)
                throw new InvalidOperationException("vkCreateSampler(ao) failed.");
        }

        _aoLayout = ImageLayout.Undefined;
    }

    private void CreateAoBlurTarget(uint width, uint height)
    {
        // Keep raw AO intact; only rebuild the blur ping-pong target.
        if (_aoBlurView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _aoBlurView, null);
            _aoBlurView = default;
        }
        if (_aoBlurImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _aoBlurImage, null);
            _aoBlurImage = default;
        }
        if (_aoBlurMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _aoBlurMemory, null);
            _aoBlurMemory = default;
        }

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = Format.R16Sfloat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _aoBlurImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage(ao blur) failed.");

        _vk.GetImageMemoryRequirements(_device, _aoBlurImage, out var memReq);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _aoBlurMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory(ao blur) failed.");

        _vk.BindImageMemory(_device, _aoBlurImage, _aoBlurMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _aoBlurImage,
            ViewType = ImageViewType.Type2D,
            Format = Format.R16Sfloat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _aoBlurView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(ao blur) failed.");

        _aoBlurLayout = ImageLayout.Undefined;
    }

    private void CreateGBufferTargets(uint width, uint height)
    {
        // G-Buffer Normal (R16G16B16A16Sfloat for precision)
        CreateGBufferImage(width, height, Format.R16G16B16A16Sfloat, ref _gbufferNormalImage, ref _gbufferNormalMemory, ref _gbufferNormalView, ref _gbufferNormalLayout, "gbufferNormal");
        
        // G-Buffer Albedo (R8G8B8A8Unorm)
        CreateGBufferImage(width, height, Format.R8G8B8A8Unorm, ref _gbufferAlbedoImage, ref _gbufferAlbedoMemory, ref _gbufferAlbedoView, ref _gbufferAlbedoLayout, "gbufferAlbedo");
        
        // G-Buffer PBR: R=Metallic, G=Roughness, B=Occlusion, A=unused
        CreateGBufferImage(width, height, Format.R8G8B8A8Unorm, ref _gbufferPbrImage, ref _gbufferPbrMemory, ref _gbufferPbrView, ref _gbufferPbrLayout, "gbufferPbr");

        // SSGI Radiance (R16G16B16A16Sfloat)
        CreateGBufferImage(width, height, Format.R16G16B16A16Sfloat, ref _ssgiImage, ref _ssgiMemory, ref _ssgiView, ref _ssgiLayout, "ssgi");
    }

    private void CreateGBufferImage(uint width, uint height, Format format, ref Image image, ref DeviceMemory memory, ref ImageView view, ref ImageLayout layout, string name)
    {
        if (view.Handle != 0)
        {
            _vk.DestroyImageView(_device, view, null);
            view = default;
        }
        if (image.Handle != 0)
        {
            _vk.DestroyImage(_device, image, null);
            image = default;
        }
        if (memory.Handle != 0)
        {
            _vk.FreeMemory(_device, memory, null);
            memory = default;
        }

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            Samples = SampleCountFlags.Count1Bit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out image) != Result.Success)
            throw new InvalidOperationException($"vkCreateImage({name}) failed.");

        _vk.GetImageMemoryRequirements(_device, image, out var memReq);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out memory) != Result.Success)
            throw new InvalidOperationException($"vkAllocateMemory({name}) failed.");

        _vk.BindImageMemory(_device, image, memory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out view) != Result.Success)
            throw new InvalidOperationException($"vkCreateImageView({name}) failed.");

        layout = ImageLayout.Undefined;
    }

    private void CreateRenderPassIfNeeded()
    {
        if (_renderPass.Handle != 0)
            return;

        AttachmentDescription attachColor = new()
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

        AttachmentDescription attachDepth = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
        };

        AttachmentDescription[] allAttachments = new AttachmentDescription[] { attachColor, attachDepth };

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

        fixed (AttachmentDescription* attachmentsPtr = allAttachments)
        {
            RenderPassCreateInfo rp = new()
            {
                SType = StructureType.RenderPassCreateInfo,
                AttachmentCount = 2,
                PAttachments = attachmentsPtr,
                SubpassCount = 1,
                PSubpasses = &subpass,
                DependencyCount = 1,
                PDependencies = &dep
            };

            if (_vk.CreateRenderPass(_device, &rp, null, out _renderPass) != Result.Success)
                throw new InvalidOperationException("vkCreateRenderPass(viewport) failed.");
        }
    }

    private void CreateDepthPrepassRenderPassIfNeeded()
    {
        if (_depthPrepassRenderPass.Handle != 0)
            return;

        AttachmentDescription depthAtt = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
        };

        AttachmentReference depthRef = new(0, ImageLayout.DepthStencilAttachmentOptimal);
        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 0,
            PColorAttachments = null,
            PDepthStencilAttachment = &depthRef
        };

        RenderPassCreateInfo rp = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAtt,
            SubpassCount = 1,
            PSubpasses = &subpass
        };

        if (_vk.CreateRenderPass(_device, &rp, null, out _depthPrepassRenderPass) != Result.Success)
            throw new InvalidOperationException("vkCreateRenderPass(depth prepass) failed.");
    }

    private void CreateGBufferRenderPassIfNeeded()
    {
        if (_gbufferRenderPass.Handle != 0)
            return;

        // G-Buffer: 4 color attachments (Normal, Albedo, PBR, MotionVectors) + Depth
        AttachmentDescription attach0 = new()
        {
            Format = Format.R16G16B16A16Sfloat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ColorAttachmentOptimal,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentDescription attach1 = new()
        {
            Format = Format.R8G8B8A8Unorm,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ColorAttachmentOptimal,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentDescription attach2 = new()
        {
            Format = Format.R8G8B8A8Unorm,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ColorAttachmentOptimal,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        AttachmentDescription attachDepth = new()
        {
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.DepthStencilAttachmentOptimal,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
        };

        AttachmentDescription[] allAttachments = new AttachmentDescription[] { attach0, attach1, attach2, attachDepth };

        AttachmentReference* gBufferRefs = stackalloc AttachmentReference[3];
        gBufferRefs[0] = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        gBufferRefs[1] = new AttachmentReference(1, ImageLayout.ColorAttachmentOptimal);
        gBufferRefs[2] = new AttachmentReference(2, ImageLayout.ColorAttachmentOptimal);
        AttachmentReference depthRef = new(3, ImageLayout.DepthStencilAttachmentOptimal);

        SubpassDescription subpass = new()
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 3,
            PColorAttachments = gBufferRefs,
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

        fixed (AttachmentDescription* attachmentsPtr = allAttachments)
        {
            RenderPassCreateInfo rp = new()
            {
                SType = StructureType.RenderPassCreateInfo,
                AttachmentCount = 4,
                PAttachments = attachmentsPtr,
                SubpassCount = 1,
                PSubpasses = &subpass,
                DependencyCount = 1,
                PDependencies = &dep
            };

            if (_vk.CreateRenderPass(_device, &rp, null, out _gbufferRenderPass) != Result.Success)
                throw new InvalidOperationException("vkCreateRenderPass(gbuffer) failed.");
        }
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

        if (_depthPrepassFramebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _depthPrepassFramebuffer, null);
            _depthPrepassFramebuffer = default;
        }

        ImageView* depthAtt = stackalloc ImageView[1];
        depthAtt[0] = _depthView;
        FramebufferCreateInfo depthFb = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _depthPrepassRenderPass,
            AttachmentCount = 1,
            PAttachments = depthAtt,
            Width = _width,
            Height = _height,
            Layers = 1
        };
        if (_vk.CreateFramebuffer(_device, &depthFb, null, out _depthPrepassFramebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer(depth prepass) failed.");

        // G-Buffer Framebuffer
        if (_gbufferFramebuffer.Handle != 0)
        {
            _vk.DestroyFramebuffer(_device, _gbufferFramebuffer, null);
            _gbufferFramebuffer = default;
        }

        ImageView* gbufferAt = stackalloc ImageView[4];
        gbufferAt[0] = _gbufferNormalView;
        gbufferAt[1] = _gbufferAlbedoView;
        gbufferAt[2] = _gbufferPbrView;
        gbufferAt[3] = _depthView;

        FramebufferCreateInfo gbufferFb = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _gbufferRenderPass,
            AttachmentCount = 4,
            PAttachments = gbufferAt,
            Width = _width,
            Height = _height,
            Layers = 1
        };
        if (_vk.CreateFramebuffer(_device, &gbufferFb, null, out _gbufferFramebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer(gbuffer) failed.");
    }

    private void CreateGBufferFramebufferIfNeeded()
    {
        if (_gbufferFramebuffer.Handle != 0)
            return;
        if (_gbufferRenderPass.Handle == 0)
            return;
        if (_gbufferNormalView.Handle == 0 || _gbufferAlbedoView.Handle == 0 || _gbufferPbrView.Handle == 0 || _depthView.Handle == 0)
            return;

        ImageView* gbufferAt = stackalloc ImageView[4];
        gbufferAt[0] = _gbufferNormalView;
        gbufferAt[1] = _gbufferAlbedoView;
        gbufferAt[2] = _gbufferPbrView;
        gbufferAt[3] = _depthView;

        FramebufferCreateInfo gbufferFb = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _gbufferRenderPass,
            AttachmentCount = 4,
            PAttachments = gbufferAt,
            Width = _width,
            Height = _height,
            Layers = 1
        };
        if (_vk.CreateFramebuffer(_device, &gbufferFb, null, out _gbufferFramebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer(gbuffer) failed.");
    }

    private void EnsurePipelines()
    {
        bool depthReady = _depthPrepassPipelineStride8.Handle != 0 && _depthPrepassPipelineStride12.Handle != 0;
        bool forwardReady = _forwardPipelineStride8.Handle != 0 && _forwardPipelineStride12.Handle != 0;
        bool gbufferReady = _pipelineStride8.Handle != 0 && _pipelineStride12.Handle != 0;
        bool deferredReady = _deferredLightingPipeline.Handle != 0;

        bool allReady = _pipelineLayout.Handle != 0 && depthReady;
        allReady &= _useForwardShader ? forwardReady : (gbufferReady && deferredReady);
        if (allReady)
            return;

        CompileShadersIfNeeded();
        EnsureDescriptorResources();
        CreatePipelineLayoutIfNeeded();

        EnsureShadowPassResources();
        EnsureShadowPipelines();

        EnsureSpotShadowPassResources();
        EnsurePointShadowPassResources();

        if (_useForwardShader)
        {
            if (_forwardPipelineStride8.Handle == 0)
                _forwardPipelineStride8 = CreateForwardPipelineForStride(8);
            if (_forwardPipelineStride12.Handle == 0)
                _forwardPipelineStride12 = CreateForwardPipelineForStride(12);
        }
        else
        {
            // Ensure G-buffer render pass and framebuffer are created for deferred mode
            CreateGBufferRenderPassIfNeeded();
            CreateGBufferFramebufferIfNeeded();
            if (_pipelineStride8.Handle == 0)
                _pipelineStride8 = CreateGBufferPipelineForStride(8);
            if (_pipelineStride12.Handle == 0)
                _pipelineStride12 = CreateGBufferPipelineForStride(12);
        }

        if (_depthPrepassPipelineStride8.Handle == 0)
            _depthPrepassPipelineStride8 = CreateDepthPrepassPipelineForStride(8);
        if (_depthPrepassPipelineStride12.Handle == 0)
            _depthPrepassPipelineStride12 = CreateDepthPrepassPipelineForStride(12);

        EnsureAoPipeline();

        if (!_useForwardShader)
            EnsureDeferredLightingPipeline();
    }

    private Pipeline CreateGBufferPipelineForStride(int strideFloats)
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
                FrontFace = FrontFace.Clockwise,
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

            // G-Buffer has 3 color attachments (Normal, Albedo, PBR)
            PipelineColorBlendAttachmentState* cbAtts = stackalloc PipelineColorBlendAttachmentState[3];
            for (int i = 0; i < 3; i++)
            {
                cbAtts[i] = new PipelineColorBlendAttachmentState
                {
                    BlendEnable = false,
                    ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
                };
            }

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 3,
                PAttachments = cbAtts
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
                RenderPass = _gbufferRenderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(gbuffer) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry2);
        }
    }

    private Pipeline CreateForwardPipelineForStride(int strideFloats)
    {
        if (_forwardVsSpirv == null || _forwardPsSpirv == null)
            throw new InvalidOperationException("Forward shader not compiled.");

        if (_forwardVsModule.Handle == 0)
            _forwardVsModule = CreateShaderModule(_forwardVsSpirv);
        if (_forwardPsModule.Handle == 0)
            _forwardPsModule = CreateShaderModule(_forwardPsSpirv);

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        var entry2 = Silk.NET.Core.Native.SilkMarshal.StringToPtr("PSMain");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _forwardVsModule, PName = (byte*)entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _forwardPsModule, PName = (byte*)entry2 };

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
                FrontFace = FrontFace.Clockwise,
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

            PipelineColorBlendAttachmentState cbAtt = new()
            {
                BlendEnable = false,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &cbAtt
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
                throw new InvalidOperationException("vkCreateGraphicsPipelines(forward) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry2);
        }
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

        // Snap the light-space center to shadow texel grid to prevent shadow shimmer.
        // Keep the VIEW fixed (same lightView), only adjust the ortho offset.
        float texelSize = orthoSize / _shadowMapSize;
        float centerX = (float)global::System.Math.Floor(((minX + maxX) * 0.5f) / texelSize) * texelSize;
        float centerY = (float)global::System.Math.Floor(((minY + maxY) * 0.5f) / texelSize) * texelSize;

        float halfSize = orthoSize * 0.5f;

        // Build a translation-adjusted view that snaps the ortho center
        // without moving the light camera in world space (prevents shadows following camera)
        Matrix4 snapOffset = Matrix4.CreateTranslation(new Vector3(-centerX, -centerY, 0.0f));
        Matrix4 adjustedView = snapOffset * lightView;

        // Vulkan-correct ortho: Z in [0,1] to match shadow sampler LessOrEqual + clear=1.0
        Matrix4 proj = Matrix4.CreateOrthographicVulkan(orthoSize, orthoSize, orthoNear, orthoFar);
        return proj * adjustedView;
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

        bool hasPipelines = _shadowPipelineStride8.Handle != 0 && _shadowPipelineStride12.Handle != 0 && _shadowPipelineLayout.Handle != 0;

        

        if (_shadowRenderPass.Handle != 0 && hasAllFramebuffers && hasPipelines)
        {
            
            return;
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

        AttachmentDescription depthAtt = new()
        {
            Format = _shadowFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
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
            SrcStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            SrcAccessMask = AccessFlags.None,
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
        {
            
            return;
        }

        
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
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

struct PushConstants
{
    float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
    float4 PbrParams;
};
[[vk::push_constant]] PushConstants gPush;

float4x4 GetLightVP(uint c)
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

VSOut main(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    float4 posLS = mul(GetLightVP(gPush.CascadeIndex), posWS);
    o.PositionCS = posLS;
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "main", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_Shadow_VS");
        ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
        
        // Log diagnostics for debugging
        if (!string.IsNullOrEmpty(vs.Diagnostics))
            
        
        if (vs.Binary.Length == 0)
            throw new InvalidOperationException($"ViewportRenderer Shadow VS compile failed: {vs.Diagnostics}");
        _shadowVsSpirv = vs.Binary;
        _shadowPsSpirv = Array.Empty<byte>();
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
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

struct SpotShadowMatrixGpu
{
    float4x4 ViewProjection;
};
[[vk::binding(8, 0)]] StructuredBuffer<SpotShadowMatrixGpu> gSpotShadowMatrices;

Texture2DArray<float> gPointShadowMap : register(t9);

struct PointShadowMatrixGpu
{
    float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

struct PushConstants
{
    float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
    float4 PbrParams;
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
    float Depth : TEXCOORD0;
};

VSOut main(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    float4 posLS = mul(gSpotShadowMatrices[gPush.CascadeIndex].ViewProjection, posWS);
    o.PositionCS = posLS;
    o.Depth = posLS.z / posLS.w * 0.5 + 0.5;
    return o;
}

struct PSOut
{
    float2 Moments : SV_Target0;
};

PSOut PSMain(VSOut input)
{
    // EVSM: store exponential moments
    float depth = saturate(input.Depth);

    float expFactor = 10.0;
    float m1 = exp(depth * expFactor);
    float m2 = exp(depth * depth * expFactor);

    PSOut o;
    o.Moments = float2(m1, m2);
    return o;
}
""";

        var vsReq = new ShaderCompileRequest(new HlslShaderSource(src, "main", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportRenderer_SpotShadow_VS");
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

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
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
                DepthBiasEnable = false,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            // No depth/stencil test for VSM
            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = false,
                DepthWriteEnable = false
            };

            // Color blend for VSM moments
            PipelineColorBlendAttachmentState colorBlendAtt = new()
            {
                BlendEnable = false,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };

            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &colorBlendAtt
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

        var vsEntry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[1];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _shadowVsModule, PName = (byte*)vsEntry };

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
                DepthBiasConstantFactor = 2.0f,
                DepthBiasSlopeFactor = 3.0f,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo ms = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            // Depth-only shadow map
            PipelineDepthStencilStateCreateInfo ds = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = true,
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.LessOrEqual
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
                PStages = stages,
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
            Silk.NET.Core.Native.SilkMarshal.Free((nint)vsEntry);
        }
    }

    private void RecordShadowPass(CommandBuffer cmd, MeshRenderer[]? renderers)
    {
        
        if (_shadowImage.Handle == 0 || _shadowView.Handle == 0 || _shadowRenderPass.Handle == 0)
        {
            
            return;
        }
        if (_shadowPipelineLayout.Handle == 0 || _shadowPipelineStride8.Handle == 0 || _shadowPipelineStride12.Handle == 0)
        {
            
            return;
        }

        bool hasAllFramebuffers = true;
        for (int i = 0; i < _shadowFramebuffers.Length; i++)
            hasAllFramebuffers &= _shadowFramebuffers[i].Handle != 0;
        if (!hasAllFramebuffers)
        {
            
            return;
        }

        

        TransitionShadow(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        for (uint cascade = 0; cascade < CascadeCount; cascade++)
        {
            ClearValue clear = new();
            clear.DepthStencil = new ClearDepthStencilValue(1.0f, 0);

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
        // Depth shadow map: no mip generation

        _shadowLayout = ImageLayout.DepthStencilReadOnlyOptimal;
    }

    private void GenerateShadowMips(CommandBuffer cmd)
    {
        // Transition all mip levels to transfer destination
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
            OldLayout = ImageLayout.ColorAttachmentOptimal,
            NewLayout = ImageLayout.TransferSrcOptimal,
            Image = _shadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, CascadeCount)
        };

        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &barrier);

        // Generate mip levels using blit (RG32F supports linear filtering)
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
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, mip, 1, layer, 1)
                };
                _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &dstBarrier);

                // Blit from previous mip with linear filtering for VSM
                Offset3D[] srcOffsets = { new Offset3D(0, 0, 0), new Offset3D((int)srcWidth, (int)srcHeight, 1) };
                Offset3D[] dstOffsets = { new Offset3D(0, 0, 0), new Offset3D((int)dstWidth, (int)dstHeight, 1) };

                ImageBlit blit = new()
                {
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip - 1, layer, 1),
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, layer, 1)
                };
                blit.SrcOffsets[0] = srcOffsets[0];
                blit.SrcOffsets[1] = srcOffsets[1];
                blit.DstOffsets[0] = dstOffsets[0];
                blit.DstOffsets[1] = dstOffsets[1];

                _vk.CmdBlitImage(cmd, _shadowImage, ImageLayout.TransferSrcOptimal,
                    _shadowImage, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

                // Transition destination to transfer src for next level
                ImageMemoryBarrier srcBarrier = new()
                {
                    SType = StructureType.ImageMemoryBarrier,
                    SrcAccessMask = AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit,
                    OldLayout = ImageLayout.TransferDstOptimal,
                    NewLayout = ImageLayout.TransferSrcOptimal,
                    Image = _shadowImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, mip, 1, layer, 1)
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
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            Image = _shadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _shadowMipLevels, 0, CascadeCount)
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

        if (_shadowLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (_shadowLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            srcAccess = AccessFlags.DepthStencilAttachmentWriteBit;
            srcStage = PipelineStageFlags.EarlyFragmentTestsBit;
        }
        else if (_shadowLayout == ImageLayout.TransferSrcOptimal)
        {
            srcAccess = AccessFlags.TransferReadBit;
            srcStage = PipelineStageFlags.TransferBit;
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
        else if (newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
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

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.ColorAttachmentOutputBit;

        if (_spotShadowLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (_spotShadowLayout == ImageLayout.ColorAttachmentOptimal)
        {
            srcAccess = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (_spotShadowLayout == ImageLayout.Undefined)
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
            OldLayout = _spotShadowLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _spotShadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, SpotShadowMaxLights)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _spotShadowLayout = newLayout;
    }

    private void TransitionPointShadow(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_pointShadowLayout == newLayout)
            return;

        if (_pointShadowImage.Handle == 0)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.ColorAttachmentOutputBit;

        if (_pointShadowLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (_pointShadowLayout == ImageLayout.ColorAttachmentOptimal)
        {
            srcAccess = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (_pointShadowLayout == ImageLayout.Undefined)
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
            OldLayout = _pointShadowLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _pointShadowImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, (uint)(PointShadowMaxLights * 6))
        };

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

        TransitionSpotShadow(cmd, ImageLayout.ColorAttachmentOptimal);

        ClearValue clear = new();
        clear.Color = new ClearColorValue(1.0f, 1.0f, 1.0f, 1.0f); // Clear to max depth (fully lit)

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

        _spotShadowLayout = ImageLayout.ShaderReadOnlyOptimal;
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

        TransitionPointShadow(cmd, ImageLayout.ColorAttachmentOptimal);

        ClearValue clear = new();
        clear.Color = new ClearColorValue(1.0f, 1.0f, 1.0f, 1.0f); // Clear to max depth (fully lit)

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

        _pointShadowLayout = ImageLayout.ShaderReadOnlyOptimal;
    }

    private void CompileShadersIfNeeded()
    {
        if (_vsSpirv != null && _psSpirv != null)
            return;

        string src = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

Texture2DArray<float> gShadowMap : register(t1);
SamplerComparisonState gShadowCmpSampler : register(s2);
SamplerState gShadowSampler : register(s3);

Texture2DArray<float> gSpotShadowMap : register(t7);

struct SpotShadowMatrixGpu
{
    float4x4 ViewProjection;
};
[[vk::binding(8, 0)]] StructuredBuffer<SpotShadowMatrixGpu> gSpotShadowMatrices;

Texture2DArray<float> gPointShadowMap : register(t9);

struct PointShadowMatrixGpu
{
    float4x4 ViewProjection;
};
[[vk::binding(10, 0)]] StructuredBuffer<PointShadowMatrixGpu> gPointShadowMatrices;

Texture2D gAO : register(t11);
SamplerState gAOSampler : register(s12);
Texture2D gTaaHistory : register(t16);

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
    float4x4 lightVP = gSpotShadowMatrices[shadowIndex].ViewProjection;

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    float3 ndc = sc.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float depth = ndc.z;

    // VSM: Sample moments and compute Chebyshev bound
    float2 moments = gSpotShadowMap.SampleLevel(gShadowSampler, float3(uv, (float)shadowIndex), 0);
    float m1 = moments.r;
    float m2 = moments.g;

    // Unwrap exponential moments
    float expFactor = 10.0;
    float storedDepth = log(max(m1, 1e-6)) / expFactor;
    float storedDepthSq = log(max(m2, 1e-6)) / expFactor;

    // Variance
    float minVariance = gShadowControl.x;
    float variance = max(storedDepthSq - storedDepth * storedDepth, minVariance);
    float mean = storedDepth;

    // Chebyshev's inequality
    float depthDiff = depth - mean;
    float shadow = 1.0;

    if (depthDiff > 0.0)
    {
        shadow = variance / (variance + depthDiff * depthDiff);
        // Light bleed reduction
        float lightBleedReduction = gShadowControl.y;
        shadow = max(shadow, lightBleedReduction);
        shadow = saturate(shadow);
    }

    return shadow;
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

    float4x4 lightVP = gPointShadowMatrices[layer].ViewProjection;

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    float3 ndc = sc.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float depth = ndc.z;

    // VSM: Sample moments and compute Chebyshev bound
    float2 moments = gPointShadowMap.SampleLevel(gShadowSampler, float3(uv, (float)layer), 0);
    float m1 = moments.r;
    float m2 = moments.g;

    // Unwrap exponential moments
    float expFactor = 10.0;
    float storedDepth = log(max(m1, 1e-6)) / expFactor;
    float storedDepthSq = log(max(m2, 1e-6)) / expFactor;

    // Variance
    float minVariance = gShadowControl.x;
    float variance = max(storedDepthSq - storedDepth * storedDepth, minVariance);
    float mean = storedDepth;

    // Chebyshev's inequality
    float depthDiff = depth - mean;
    float shadow = 1.0;

    if (depthDiff > 0.0)
    {
        shadow = variance / (variance + depthDiff * depthDiff);
        // Light bleed reduction
        float lightBleedReduction = gShadowControl.y;
        shadow = max(shadow, lightBleedReduction);
        shadow = saturate(shadow);
    }

    return shadow;
}

struct PushConstants
{
    float4x4 Model;
    float4 BaseColor;
    uint CascadeIndex;
    float3 _pad0;
    float4 PbrParams;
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
    // TAA jitter disabled (no accumulation pass implemented yet)
    // Keep VS normal transform simple; robust correction happens in PS via geometric fallback.
    o.NormalWS = normalize(mul((float3x3)gPush.Model, input.Normal));
    o.PositionWS = posWS;
    return o;
}

float4x4 GetLightVP(uint cascade)
{
    if (cascade == 0) return gLightViewProjection0;
    if (cascade == 1) return gLightViewProjection1;
    if (cascade == 2) return gLightViewProjection2;
    return gLightViewProjection3;
}

float SampleShadowCascade(float4 posWS, float3 normalWS, uint cascade)
{
    float4x4 lightVP = GetLightVP(cascade);

    float4 sc = mul(lightVP, posWS);
    float w = max(sc.w, 1e-6);
    
    // Vulkan NDC: xy in [-1,1], z in [0,1]
    float2 uv = sc.xy / w * 0.5 + 0.5;
    float depth = sc.z / w;  // Already [0,1] in Vulkan
    
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float3 L = normalize(-gLightDirection.xyz);
    float ndotl = saturate(dot(normalWS, L));
    float bias = max(0.001, 0.005 * (1.0 - ndotl));
    depth = saturate(depth - bias);

    float texel = gShadowParams.w;

    // 5x5 hardware PCF
    float sum = 0.0;
    [unroll] for (int y = -2; y <= 2; y++)
    {
        [unroll] for (int x = -2; x <= 2; x++)
        {
            float2 o = float2((float)x, (float)y) * texel;
            sum += gShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + o, (float)cascade), depth);
        }
    }

    return sum / 25.0;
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

float3 FresnelSchlick(float cosTheta, float3 F0)
{
    return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0);
}

float DistributionGGX(float NdotH, float a)
{
    float a2 = a * a;
    float d = (NdotH * NdotH) * (a2 - 1.0) + 1.0;
    return a2 / max(3.14159265 * d * d, 1e-6);
}

float GeometrySchlickGGX(float NdotV, float k)
{
    return NdotV / max(NdotV * (1.0 - k) + k, 1e-6);
}

float GeometrySmith(float NdotV, float NdotL, float k)
{
    return GeometrySchlickGGX(NdotV, k) * GeometrySchlickGGX(NdotL, k);
}

float3 TonemapACES(float3 x)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

float3 EnvRadiance(float3 dir)
{
    // Simple procedural sky env: ground + horizon + zenith
    float t = saturate(dir.y * 0.5 + 0.5);
    float3 zenith = float3(0.06, 0.08, 0.12);
    float3 horizon = float3(0.18, 0.20, 0.24);
    float3 ground = float3(0.05, 0.045, 0.04);
    float3 sky = lerp(horizon, zenith, smoothstep(0.35, 1.0, t));
    return lerp(ground, sky, smoothstep(0.0, 1.0, t));
}

float3 IBLDiffuse(float3 N, float3 albedo, float metallic)
{
    float3 irradiance = EnvRadiance(N);
    float3 kd = (1.0 - metallic) * albedo;
    return kd * irradiance;
}

float3 IBLSpecular(float3 N, float3 V, float roughness, float3 F0)
{
    float3 R = reflect(-V, N);
    float3 prefiltered = EnvRadiance(R);
    // Cheap split-sum approx without LUT
    float NdotV = saturate(dot(N, V));
    float2 brdf = float2(0.0, 0.0);
    // UE4 approximation coefficients
    float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    float4 c1 = float4( 1.0,  0.0425,  1.04, -0.04);
    float4 r = roughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    brdf.x = -1.04 * a004 + r.z;
    brdf.y =  1.04 * a004 + r.w;
    return prefiltered * (F0 * brdf.x + brdf.y);
}

uint ComputeClusterIndex(float4 posWS, float4 positionCS)
{
    uint clusterX = (uint)max(1.0, gClusterParams.x);
    uint clusterY = (uint)max(1.0, gClusterParams.y);
    uint clusterZ = (uint)max(1.0, gClusterParams.z);
    float tileSize = max(1.0, gClusterParams.w);

    uint tileX = (uint)clamp(floor(positionCS.x / tileSize), 0.0, (float)(clusterX - 1));
    uint tileY = (uint)clamp(floor(positionCS.y / tileSize), 0.0, (float)(clusterY - 1));

    float4 viewPos = mul(gView, posWS);
    float viewDepth = max(-viewPos.z, 0.001);
    float zNorm = (log2(viewDepth) - gClusterZParams.x) * gClusterZParams.y;
    uint slice = (uint)clamp(floor(zNorm * (float)clusterZ), 0.0, (float)(clusterZ - 1));

    return (slice * clusterY + tileY) * clusterX + tileX;
}

struct PSOut
{
    float4 Normal : SV_Target0;
    float4 Albedo : SV_Target1;
    float4 Pbr : SV_Target2;
};

PSOut PSMain(VSOut input)
{
    PSOut o;

    float3 baseColor = saturate(gPush.BaseColor.rgb);
    float metallic = saturate(gPush.PbrParams.x);
    float roughness = saturate(gPush.PbrParams.y);
    roughness = (roughness <= 0.001) ? 0.62 : roughness;
    float reflectance = saturate(gPush.PbrParams.z);
    reflectance = (reflectance <= 0.001) ? 0.5 : reflectance;
    float occlusion = saturate(gPush.PbrParams.w);
    occlusion = (occlusion <= 0.001) ? 1.0 : occlusion;

    float3 camWS = gCameraPosition.xyz;
    float3 V = normalize(camWS - input.PositionWS.xyz);

    float3 Nmesh = normalize(input.NormalWS);
    float3 dpdx = ddx(input.PositionWS.xyz);
    float3 dpdy = ddy(input.PositionWS.xyz);
    float3 Ngeom = normalize(cross(dpdx, dpdy));
    if (dot(Nmesh, Ngeom) < 0.0)
        Nmesh = -Nmesh;
    float useGeom = (dot(Nmesh, Nmesh) < 0.25) ? 1.0 : 0.0;
    float3 N = normalize(lerp(Nmesh, Ngeom, useGeom));

    o.Normal = float4(N * 0.5 + 0.5, 1.0);
    o.Albedo = float4(baseColor, 1.0);
    o.Pbr = float4(metallic, roughness, occlusion, 1.0);

    // Debug: uncomment to verify G-buffer output
    // o.Albedo = float4(1.0, 0.0, 0.0, 1.0);  // Force red
    // o.Pbr = float4(0.0, 0.5, 1.0, 1.0);     // Non-metal, medium rough

    return o;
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

        if (_useForwardShader && _forwardPsSpirv == null)
        {
            string forwardSrc = """
struct VSOut
{
    float4 PositionCS : SV_Position;
    float4 PositionWS : TEXCOORD0;
    float3 NormalWS   : TEXCOORD1;
    float2 UV         : TEXCOORD2;
};

// Push constants — must be a struct variable, not a cbuffer
struct PushConstantsData
{
    float4x4 Model;
    float4   BaseColor;
    uint     CascadeIndex;
    float3   _pushPad;
    float4   PbrParams;
};
[[vk::push_constant]] PushConstantsData gPush;

// binding 0 = UniformBuffer — must EXACTLY match C# Globals struct layout
[[vk::binding(0, 0)]] cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;      // 0
    float4x4 gPrevViewProjection;  // 64
    float4x4 gView;                // 128
    float4x4 gLightViewProjection0;// 192
    float4x4 gLightViewProjection1;// 256
    float4x4 gLightViewProjection2;// 320
    float4x4 gLightViewProjection3;// 384
    float4 gCascadeSplits;         // 448
    float4 gLightDirection;        // 464
    float4 gShadowParams;          // 480
    float4 gShadowControl;         // 496
    float4 gShadowControl2;        // 512
    float4 gScreenParams;          // 528
    float4 gClusterParams;         // 544
    float4 gClusterZParams;        // 560
    uint   gLightCount;            // 576
    float3 _pad1;                  // 580
    uint   gFeatureFlags;          // 592
    float3 _pad0;                  // 596
    float4 gCameraPosition;        // 608
};

// Bindings match _descriptorSetLayout
struct LightGpu   { float4 PositionType; float4 DirectionSpot; float4 ColorRange; float4 Shadow; };
struct ClusterGpu { uint Offset; uint Count; };
struct ShadowMatGpu { float4x4 VP; };

[[vk::binding(1, 0)]]  Texture2DArray<float>           gShadowMap;
[[vk::binding(2, 0)]]  SamplerComparisonState           gShadowCmpSampler;
[[vk::binding(3, 0)]]  SamplerState                     gShadowRawSampler;
[[vk::binding(4, 0)]]  StructuredBuffer<LightGpu>       gLights;
[[vk::binding(5, 0)]]  StructuredBuffer<ClusterGpu>     gClusters;
[[vk::binding(6, 0)]]  StructuredBuffer<uint>            gLightIndices;
[[vk::binding(7, 0)]]  Texture2DArray<float>             gSpotShadowMap;
[[vk::binding(8, 0)]]  StructuredBuffer<ShadowMatGpu>   gSpotShadowMatrices;
[[vk::binding(9, 0)]]  Texture2DArray<float>             gPointShadowMap;
[[vk::binding(10, 0)]] StructuredBuffer<ShadowMatGpu>   gPointShadowMatrices;
[[vk::binding(11, 0)]] Texture2D<float>                  gAO;
[[vk::binding(12, 0)]] SamplerState                      gLinearSampler;

// ---- Vertex Shader ----
VSOut VSMain(float3 Position : POSITION, float3 Normal : NORMAL, float2 UV : TEXCOORD)
{
    VSOut o;
    float4 posWS    = mul(gPush.Model, float4(Position, 1.0));
    o.PositionWS    = posWS;
    o.PositionCS    = mul(gViewProjection, posWS);
    // TAA jitter disabled (no accumulation pass implemented yet)
    o.NormalWS      = normalize(mul((float3x3)gPush.Model, Normal));
    o.UV            = UV;
    return o;
}

// ---- PBR helpers ----
static const float PI = 3.14159265;

float3 FresnelSchlick(float cosT, float3 F0)
{
    float t = 1.0 - cosT;
    float t5 = t * t * t * t * t;
    return F0 + (1.0 - F0) * t5;
}

float3 FresnelSchlickRoughness(float cosT, float3 F0, float roughness)
{
    float t = 1.0 - cosT;
    float t5 = t * t * t * t * t;
    float3 Fmax = max(float3(1.0 - roughness, 1.0 - roughness, 1.0 - roughness), F0);
    return F0 + (Fmax - F0) * t5;
}

float DistGGX(float NdotH, float a)
{
    float a2 = a * a;
    float d  = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / max(PI * d * d, 1e-6);
}

float GeoSmith(float NdotV, float NdotL, float k)
{
    float gv = NdotV / max(NdotV * (1.0 - k) + k, 1e-6);
    float gl = NdotL / max(NdotL * (1.0 - k) + k, 1e-6);
    return gv * gl;
}

// ACES filmic tonemapper (Hill 2018)
float3 TonemapACES(float3 x)
{
    float3 a = x * (2.51 * x + 0.03);
    float3 b = x * (2.43 * x + 0.59) + 0.14;
    return saturate(a / b);
}

// Procedural sky environment
float3 EnvSky(float3 dir)
{
    float t   = saturate(dir.y * 0.5 + 0.5);
    float3 zenith  = float3(0.05, 0.07, 0.13);
    float3 horizon = float3(0.20, 0.22, 0.26);
    float3 ground  = float3(0.06, 0.055, 0.05);
    float3 sky     = lerp(horizon, zenith, smoothstep(0.30, 1.0, t));
    return lerp(ground, sky, smoothstep(0.0, 0.05, t));
}

float3 IBLDiffuse(float3 N, float3 albedo, float metallic)
{
    return (1.0 - metallic) * albedo * EnvSky(N);
}

float3 IBLSpecular(float3 N, float3 V, float roughness, float3 F0)
{
    float3 R      = reflect(-V, N);
    float3 pre    = EnvSky(R) * (1.0 - roughness * 0.6); // fake mip roughness
    float NdotV   = saturate(dot(N, V));
    float4 c0     = float4(-1.0, -0.0275, -0.572,  0.022);
    float4 c1     = float4( 1.0,  0.0425,  1.04,  -0.04 );
    float4 r      = roughness * c0 + c1;
    float  a004   = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    float2 brdf   = float2(-1.04 * a004 + r.z, 1.04 * a004 + r.w);
    float3 F      = FresnelSchlickRoughness(NdotV, F0, roughness);
    return pre * (F * brdf.x + brdf.y);
}

// ---- Shadow sampling ----
float SampleCascade(float4 posWS, float3 N, uint cascade)
{
    float4x4 lvp = (cascade == 0u) ? gLightViewProjection0
                 : (cascade == 1u) ? gLightViewProjection1
                 : (cascade == 2u) ? gLightViewProjection2
                 : gLightViewProjection3;
    float4 sc = mul(lvp, posWS);
    float  w  = max(sc.w, 1e-6);
    float2 uv = sc.xy / w * 0.5 + 0.5;
    float  d  = sc.z / w;
    if (any(uv < 0.0) || any(uv > 1.0)) return 1.0;
    float3 L    = normalize(-gLightDirection.xyz);
    float  NdotL = saturate(dot(N, L));
    float  bias = max(0.001, 0.005 * (1.0 - NdotL));
    d = saturate(d - bias);
    float texel = gShadowParams.w;
    float sum = 0.0;
    [unroll] for (int y = -2; y <= 2; y++)
    [unroll] for (int x = -2; x <= 2; x++)
        sum += gShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv + float2(x, y) * texel, (float)cascade), d);
    return sum / 25.0;
}

float SampleShadow(float4 posWS, float3 N)
{
    float4 vp = mul(gView, posWS);
    float  vd = -vp.z;
    uint  cas = 0u;
    cas = (vd > gCascadeSplits.x) ? 1u : cas;
    cas = (vd > gCascadeSplits.y) ? 2u : cas;
    cas = (vd > gCascadeSplits.z) ? 3u : cas;
    float s0 = SampleCascade(posWS, N, cas);
    if (cas < 3u) {
        float split = (cas == 0u) ? gCascadeSplits.x : (cas == 1u) ? gCascadeSplits.y : gCascadeSplits.z;
        float prev  = (cas == 0u) ? gShadowControl2.x : (cas == 1u) ? gCascadeSplits.x : gCascadeSplits.y;
        float rng   = max(split - prev, 1e-3);
        float alpha = saturate((vd - (split - rng * 0.15)) / (rng * 0.15));
        if (alpha > 0.001) s0 = lerp(s0, SampleCascade(posWS, N, cas + 1u), alpha);
    }
    return s0;
}

// ---- Cluster index ----
uint ClusterIdx(float4 posWS, float4 posCS)
{
    uint cx  = (uint)max(1.0, gClusterParams.x);
    uint cy  = (uint)max(1.0, gClusterParams.y);
    uint cz  = (uint)max(1.0, gClusterParams.z);
    float ts = max(1.0, gClusterParams.w);
    uint tx  = (uint)clamp(floor(posCS.x / ts), 0.0, (float)(cx - 1));
    uint ty  = (uint)clamp(floor(posCS.y / ts), 0.0, (float)(cy - 1));
    float4 vp = mul(gView, posWS);
    float vd  = max(-vp.z, 0.001);
    float zn  = (log2(vd) - gClusterZParams.x) * gClusterZParams.y;
    uint sl   = (uint)clamp(floor(zn * (float)cz), 0.0, (float)(cz - 1));
    return (sl * cy + ty) * cx + tx;
}

// ---- Pixel Shader ----
float4 PSMain(VSOut i) : SV_Target
{
    // Material parameters from push constants
    float3 albedo     = saturate(gPush.BaseColor.rgb);
    float  metallic   = saturate(gPush.PbrParams.x);
    float  roughness  = max(0.04, saturate(gPush.PbrParams.y));
    float  reflectance= (gPush.PbrParams.z <= 0.001) ? 0.5 : saturate(gPush.PbrParams.z);
    float  occlusion  = (gPush.PbrParams.w <= 0.001) ? 1.0 : saturate(gPush.PbrParams.w);

    // Normal (mesh + geometric fallback for reliability)
    float3 Nm   = normalize(i.NormalWS);
    float3 dpx  = ddx(i.PositionWS.xyz);
    float3 dpy  = ddy(i.PositionWS.xyz);
    float3 Ng   = normalize(cross(dpx, dpy));
    if (dot(Nm, Ng) < 0.0) Nm = -Nm;
    float3 N    = (dot(Nm, Nm) < 0.1) ? Ng : normalize(Nm);

    float3 V    = normalize(gCameraPosition.xyz - i.PositionWS.xyz);
    float  NdotV= saturate(dot(N, V));

    // F0: dielectric uses reflectance, metal uses albedo
    float3 F0   = lerp(0.16 * reflectance * reflectance * float3(1,1,1), albedo, metallic);
    float  a    = roughness * roughness;
    float  k    = (roughness + 1.0) * (roughness + 1.0) / 8.0;

    float3 Lo   = 0.0;

    // ---- Directional sun light ----
    {
        float3 L   = normalize(-gLightDirection.xyz);
        float NdotL= saturate(dot(N, L));
        if (NdotL > 0.0)
        {
            float shadow = (gShadowParams.x > 0.5) ? SampleShadow(i.PositionWS, N) : 1.0;
            shadow = lerp(1.0, shadow, gShadowParams.y);

            float3 H    = normalize(V + L);
            float3 F    = FresnelSchlick(saturate(dot(V, H)), F0);
            float  D    = DistGGX(saturate(dot(N, H)), a);
            float  G    = GeoSmith(NdotV, NdotL, k);
            float3 spec = D * G * F / max(4.0 * NdotV * NdotL, 1e-5);
            float3 kd   = (1.0 - F) * (1.0 - metallic);

            float3 sun  = float3(10.0, 9.8, 9.2); // warm sun color, slightly brighter
            Lo += (kd * albedo / PI + spec) * sun * NdotL * shadow;
        }
    }

    // ---- Clustered point / spot lights ----
    {
        uint ci   = ClusterIdx(i.PositionWS, i.PositionCS);
        ClusterGpu cl = gClusters[ci];
        [loop] for (uint li = 0; li < cl.Count; li++)
        {
            uint idx = gLightIndices[cl.Offset + li];
            if (idx >= gLightCount) continue;
            LightGpu lt = gLights[idx];
            if (lt.PositionType.w < 0.5) continue;

            float3 toL   = lt.PositionType.xyz - i.PositionWS.xyz;
            float  dist  = length(toL);
            if (dist < 1e-4) continue;
            float3 L     = toL / dist;
            float  range = max(0.001, lt.ColorRange.w);
            // Physically based inverse-square falloff with smooth cutoff
            float  atten = 1.0 / max(dist * dist, 0.01);
            atten *= saturate(1.0 - (dist / range) * (dist / range));
            atten *= atten;

            if (lt.PositionType.w > 1.5) // spot
            {
                float3 sd  = normalize(lt.DirectionSpot.xyz);
                float  ca  = dot(sd, -L);
                float  sc  = lt.DirectionSpot.w;
                atten *= smoothstep(sc - 0.05, sc + 0.05, ca);
            }

            float NdotL = saturate(dot(N, L));
            if (NdotL < 1e-5 || atten < 1e-5) continue;

            float3 H    = normalize(V + L);
            float3 F    = FresnelSchlick(saturate(dot(V, H)), F0);
            float  D    = DistGGX(saturate(dot(N, H)), a);
            float  G    = GeoSmith(NdotV, NdotL, k);
            float3 spec = D * G * F / max(4.0 * NdotV * NdotL, 1e-5);
            float3 kd   = (1.0 - F) * (1.0 - metallic);
            Lo += (kd * albedo / PI + spec) * lt.ColorRange.rgb * NdotL * atten;
        }
    }

    // ---- IBL ambient (Environment + SSAO) ----
    float2 screenUV = (i.PositionCS.xy / i.PositionCS.w) * 0.5 + 0.5;
    // float  ao       = gAO.SampleLevel(gLinearSampler, screenUV, 0).r * occlusion;
    float  ao       = 1.0 * occlusion; // AO temporarily disabled due to pipeline issues
    float3 ibl      = (IBLDiffuse(N, albedo, metallic) + IBLSpecular(N, V, roughness, F0)) * ao;

    float3 color    = Lo + ibl;

    // ---- Exposure + ACES tonemap + gamma ----
    color *= 1.0; // unit exposure
    color  = TonemapACES(color);
    color  = pow(max(color, 0.0), 1.0 / 2.2);

    return float4(color, 1.0);
}

""";

            var fwdVsReq = new ShaderCompileRequest(new HlslShaderSource(forwardSrc, "VSMain", ShaderStage.Vertex), ShaderBinaryFormat.SpirV, "ViewportForward_VS");
            var fwdPsReq = new ShaderCompileRequest(new HlslShaderSource(forwardSrc, "PSMain", ShaderStage.Pixel), ShaderBinaryFormat.SpirV, "ViewportForward_PS");

            ShaderCompileResult fwdVs = _shaderCompiler.Compile(fwdVsReq);
            ShaderCompileResult fwdPs = _shaderCompiler.Compile(fwdPsReq);

            if (fwdVs.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportForward VS compile failed: {fwdVs.Diagnostics}");
            if (fwdPs.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportForward PS compile failed: {fwdPs.Diagnostics}");

            _forwardVsSpirv = fwdVs.Binary;
            _forwardPsSpirv = fwdPs.Binary;
        }

        if (_aoCsSpirv == null)
        {
            string aoSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;   // xy = size, zw = 1/size
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
    float4 gCameraPosition;
};

// Depth buffer as sampled image (bound from C# at binding 9 for compute).
[[vk::binding(14, 0)]] Texture2D<float> gDepth;
[[vk::binding(13, 0)]] RWTexture2D<float> gAoOut;

float Hash12(float2 p)
{
    p = frac(p * float2(0.1031, 0.11369));
    p += dot(p, p.yx + 33.33);
    return frac((p.x + p.y) * p.x);
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float centerD = gDepth.Load(int3(dtid.xy, 0));
    // reverse-Z (near=1, far=0): 0 usually means far/cleared.
    if (centerD <= 1e-6 || centerD > 1.0)
    {
        gAoOut[dtid.xy] = 1.0;
        return;
    }

    float rnd = Hash12(dtid.xy);
    float angle = rnd * 6.2831853;
    float2 rot = float2(cos(angle), sin(angle));

    float depth01 = 1.0 - saturate(centerD);
    float radiusPx = lerp(8.0, 14.0, depth01);
    float occ = 0.0;
    const int kSamples = 16;
    for (int i = 0; i < kSamples; i++)
    {
        float t = (i + 0.5) / kSamples;
        float a = t * 6.2831853;
        float2 dir = float2(cos(a), sin(a));
        dir = float2(dir.x * rot.x - dir.y * rot.y, dir.x * rot.y + dir.y * rot.x);
        float2 o = dir * (radiusPx * t);

        int2 p = int2(dtid.xy) + int2(o);
        p = clamp(p, int2(0, 0), int2((int)w - 1, (int)h - 1));
        float sd = gDepth.Load(int3(p, 0));

        float diff = sd - centerD;
        // reverse-Z: occluder is "closer" => larger depth.
        occ += saturate((diff) * 80.0) * (1.0 - t);
    }
    occ /= kSamples;

    float ao = saturate(1.0 - occ);
    ao = pow(ao, 1.4);
    gAoOut[dtid.xy] = ao;
}
""";

            var aoReq = new ShaderCompileRequest(new HlslShaderSource(aoSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_AO_CS");
            ShaderCompileResult ao = _shaderCompiler.Compile(aoReq);
            if (ao.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportRenderer AO CS compile failed: {ao.Diagnostics}");
            _aoCsSpirv = ao.Binary;
        }

        if (_aoBlurHorzSpirv == null)
        {
            string blurHorzSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;   // xy = size, zw = 1/size
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
    float4 gCameraPosition;
};

Texture2D<float> gAOIn : register(t11);
SamplerState gAOSampler : register(s12); // unused (Load path)

[[vk::binding(14, 0)]] Texture2D<float> gDepth;
[[vk::binding(13, 0)]] RWTexture2D<float> gAoOut;

static const float kSigmaSpatial = 2.0;
static const float kSigmaDepth = 80.0;

float Gaussian1D(int r, float sigma)
{
    return exp(-(float)(r * r) / (2.0 * sigma * sigma));
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float centerD = gDepth.Load(int3(dtid.xy, 0));
    if (centerD <= 1e-6 || centerD > 1.0)
    {
        gAoOut[dtid.xy] = 1.0;
        return;
    }

    const int radius = 4;
    float sum = 0.0;
    float wsum = 0.0;

    for (int i = -radius; i <= radius; i++)
    {
        int2 p = int2(dtid.xy) + int2(i, 0);
        p = clamp(p, int2(0, 0), int2((int)w - 1, (int)h - 1));

        float ao = gAOIn.Load(int3(p, 0));
        float d = gDepth.Load(int3(p, 0));

        float depthDiff = abs(d - centerD);
        float wDepth = exp(-depthDiff * kSigmaDepth);
        float wSpatial = Gaussian1D(i, kSigmaSpatial);

        float ww = wSpatial * wDepth;
        sum += ao * ww;
        wsum += ww;
    }

    gAoOut[dtid.xy] = sum / max(wsum, 1e-5);
}
""";

            var req = new ShaderCompileRequest(new HlslShaderSource(blurHorzSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_AO_BlurH");
            ShaderCompileResult r = _shaderCompiler.Compile(req);
            if (r.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportRenderer AO BlurH CS compile failed: {r.Diagnostics}");
            _aoBlurHorzSpirv = r.Binary;
        }

        if (_aoBlurVertSpirv == null)
        {
string blurVertSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
    float4 gCascadeSplits;
    float4 gLightDirection;
    float4 gShadowParams;
    float4 gShadowControl;
    float4 gShadowControl2;
    float4 gScreenParams;   // xy = size, zw = 1/size
    float4 gClusterParams;
    float4 gClusterZParams;
    uint gLightCount;
    float3 _pad1;
    uint gFeatureFlags;
    float3 _pad0;
    float4 gCameraPosition;
};

Texture2D<float> gAOIn : register(t11);
SamplerState gAOSampler : register(s12); // unused (Load path)

[[vk::binding(14, 0)]] Texture2D<float> gDepth;
[[vk::binding(13, 0)]] RWTexture2D<float> gAoOut;

static const float kSigmaSpatial = 2.0;
static const float kSigmaDepth = 80.0;

float Gaussian1D(int r, float sigma)
{
    return exp(-(float)(r * r) / (2.0 * sigma * sigma));
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float centerD = gDepth.Load(int3(dtid.xy, 0));
    if (centerD <= 1e-6 || centerD > 1.0)
    {
        gAoOut[dtid.xy] = 1.0;
        return;
    }

    const int radius = 4;
    float sum = 0.0;
    float wsum = 0.0;

    for (int i = -radius; i <= radius; i++)
    {
        int2 p = int2(dtid.xy) + int2(0, i);
        p = clamp(p, int2(0, 0), int2((int)w - 1, (int)h - 1));

        float ao = gAOIn.Load(int3(p, 0));
        float d = gDepth.Load(int3(p, 0));

        float depthDiff = abs(d - centerD);
        float wDepth = exp(-depthDiff * kSigmaDepth);
        float wSpatial = Gaussian1D(i, kSigmaSpatial);

        float ww = wSpatial * wDepth;
        sum += ao * ww;
        wsum += ww;
    }

    gAoOut[dtid.xy] = sum / max(wsum, 1e-5);
}
""";

            var req = new ShaderCompileRequest(new HlslShaderSource(blurVertSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_AO_BlurV");
            ShaderCompileResult r = _shaderCompiler.Compile(req);
            if (r.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportRenderer AO BlurV CS compile failed: {r.Diagnostics}");
            _aoBlurVertSpirv = r.Binary;
        }

        if (_clusterCullCsSpirv == null)
        {
            string clusterCullSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

struct LightGpu
{
    float4 PositionType;  // w: 0=dir, 1=point, 2=spot
    float4 DirectionSpot;
    float4 ColorRange;     // w: range
    float4 Shadow;
};

struct ClusterGpu
{
    uint Offset;
    uint Count;
};

[[vk::binding(4, 0)]] StructuredBuffer<LightGpu> gLights;
[[vk::binding(5, 0)]] RWStructuredBuffer<ClusterGpu> gClusters;
[[vk::binding(6, 0)]] RWStructuredBuffer<uint> gLightIndices;
[[vk::binding(15, 0)]] RWStructuredBuffer<uint> gClusterStats;

[numthreads(1, 1, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint clusterX = (uint)gClusterParams.x;
    uint clusterY = (uint)gClusterParams.y;
    uint clusterZ = (uint)gClusterParams.z;
    if (dtid.x >= clusterX || dtid.y >= clusterY || dtid.z >= clusterZ) return;

    uint clusterIndex = dtid.x + dtid.y * clusterX + dtid.z * clusterX * clusterY;

    uint maxPerCluster = (uint)gClusterZParams.w;
    uint offset = clusterIndex * maxPerCluster;

    if (maxPerCluster == 0)
    {
        gClusters[clusterIndex].Offset = offset;
        gClusters[clusterIndex].Count = 0;
        return;
    }

    uint directionalCount = gFeatureFlags;
    uint injectedDirectional = min(directionalCount, maxPerCluster);

    uint count = injectedDirectional;
    for (uint d = 0; d < injectedDirectional; d++)
        gLightIndices[offset + d] = d;

    float tileSize = gClusterParams.w; // 64px

    uint cx = dtid.x;
    uint cy = dtid.y;
    uint cz = dtid.z;

    float3 cameraRight = _pad1;
    float3 cameraUp = _pad0;

    float4x4 vp = gViewProjection;
    float4x4 v = gView;

    float logNear = gClusterZParams.x;
    float invLogRange = gClusterZParams.y;
    float farPlane = gClusterZParams.z;
    float nearPlane = exp2(logNear);

    float screenW = gScreenParams.x;
    float screenH = gScreenParams.y;

    // Cull only non-directional lights; directionals are already injected.
    for (uint li = directionalCount; li < gLightCount; li++)
    {
        LightGpu lg = gLights[li];
        float type = lg.PositionType.w;
        float3 posWS = lg.PositionType.xyz;
        float range = lg.ColorRange.w;
        if (range <= 0.0) continue;

        // Spot lights use cone-limited effective range to reduce false-positive cluster hits.
        if (type > 1.5)
        {
            float spotCos = saturate(lg.DirectionSpot.w);
            float coneFactor = saturate((1.0 - spotCos) * 2.0);
            range *= lerp(0.35, 1.0, coneFactor);
        }

        float4 centerCS = mul(vp, float4(posWS, 1.0));
        float w = abs(centerCS.w);
        if (w < 1e-6) continue;
        float invW = 1.0 / centerCS.w;
        float ndcX = centerCS.x * invW;
        float ndcY = centerCS.y * invW;

        float3 pRightWS = posWS + cameraRight * range;
        float3 pUpWS = posWS + cameraUp * range;

        float4 rCS = mul(vp, float4(pRightWS, 1.0));
        float4 uCS = mul(vp, float4(pUpWS, 1.0));
        float rw = abs(rCS.w);
        float uw = abs(uCS.w);
        if (rw < 1e-6 || uw < 1e-6) continue;

        float rNdcX = rCS.x / rCS.w;
        float uNdcY = uCS.y / uCS.w;

        float radX = abs(rNdcX - ndcX);
        float radY = abs(uNdcY - ndcY);
        radX = max(radX, 0.02);
        radY = max(radY, 0.02);

        float minX = ndcX - radX;
        float maxX = ndcX + radX;
        float minY = ndcY - radY;
        float maxY = ndcY + radY;

        int pxMin = (int)((minX * 0.5 + 0.5) * screenW);
        int pxMax = (int)((maxX * 0.5 + 0.5) * screenW);
        int pyMin = (int)((-maxY * 0.5 + 0.5) * screenH);
        int pyMax = (int)((-minY * 0.5 + 0.5) * screenH);

        pxMin = clamp(pxMin, 0, (int)screenW - 1);
        pxMax = clamp(pxMax, 0, (int)screenW - 1);
        pyMin = clamp(pyMin, 0, (int)screenH - 1);
        pyMax = clamp(pyMax, 0, (int)screenH - 1);

        int tileMinX = clamp((int)(pxMin / tileSize), 0, (int)clusterX - 1);
        int tileMaxX = clamp((int)(pxMax / tileSize), 0, (int)clusterX - 1);
        int tileMinY = clamp((int)(pyMin / tileSize), 0, (int)clusterY - 1);
        int tileMaxY = clamp((int)(pyMax / tileSize), 0, (int)clusterY - 1);

        // Depth slicing in view space (reverse-Z compatible).
        float4 centerVS4 = mul(v, float4(posWS, 1.0));
        float viewDepth = -centerVS4.z;
        float zMin = max(nearPlane, viewDepth - range);
        float zMax = min(farPlane, viewDepth + range);
        if (zMax <= nearPlane) continue;

        float zMinN = (log2(zMin) - logNear) * invLogRange;
        float zMaxN = (log2(zMax) - logNear) * invLogRange;
        int zSliceMin = clamp((int)(zMinN * (float)clusterZ), 0, (int)clusterZ - 1);
        int zSliceMax = clamp((int)(zMaxN * (float)clusterZ), 0, (int)clusterZ - 1);

        if ((int)cx < tileMinX || (int)cx > tileMaxX) continue;
        if ((int)cy < tileMinY || (int)cy > tileMaxY) continue;
        if ((int)cz < zSliceMin || (int)cz > zSliceMax) continue;

        if (count < maxPerCluster)
        {
            gLightIndices[offset + count] = li;
            count++;
        }
        else
        {
            uint _;
            InterlockedAdd(gClusterStats[0], 1, _);
        }
    }

    gClusters[clusterIndex].Offset = offset;
    gClusters[clusterIndex].Count = count;
}
""";

            var req = new ShaderCompileRequest(new HlslShaderSource(clusterCullSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_ClusterCull_CS");
            ShaderCompileResult r = _shaderCompiler.Compile(req);
            if (r.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportRenderer ClusterCull CS compile failed: {r.Diagnostics}");
            _clusterCullCsSpirv = r.Binary;
        }

        if (_deferredLightingCsSpirv == null)
        {
            string deferredSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

// Bindings match _deferredDescriptorSetLayout:
//  0=Globals  1=GBufNormal  2=GBufAlbedo  3=GBufPBR
//  4=Lights   5=Clusters    6=LightIdx
//  7=ShadowMap 8=SpotShadow 9=RawSampler 10=PointShadow
//  11=AO  12=LinearSampler  13=ColorOut(RW)  14=Depth
//  15=CmpSampler  16=SpotMatrices  17=PointMatrices

struct LightGpu   { float4 PositionType; float4 DirectionSpot; float4 ColorRange; float4 Shadow; };
struct ClusterGpu { uint Offset; uint Count; };
struct ShadowMatGpu { float4x4 ViewProjection; };

[[vk::binding(1,  0)]] Texture2D<float4>              gGBufferNormal;
[[vk::binding(2,  0)]] Texture2D<float4>              gGBufferAlbedo;
[[vk::binding(3,  0)]] Texture2D<float4>              gGBufferPbr;
[[vk::binding(4,  0)]] StructuredBuffer<LightGpu>     gLights;
[[vk::binding(5,  0)]] StructuredBuffer<ClusterGpu>   gClusters;
[[vk::binding(6,  0)]] StructuredBuffer<uint>          gLightIndices;
[[vk::binding(7,  0)]] Texture2DArray<float>           gShadowMap;
[[vk::binding(8,  0)]] Texture2DArray<float>           gSpotShadowMap;
[[vk::binding(9,  0)]] SamplerState                   gShadowRawSampler;
[[vk::binding(10, 0)]] Texture2DArray<float>           gPointShadowMap;
[[vk::binding(11, 0)]] Texture2D<float>               gAO;
[[vk::binding(12, 0)]] SamplerState                   gLinearSampler;
[[vk::binding(13, 0)]] RWTexture2D<float4>            gColorOut;
[[vk::binding(14, 0)]] Texture2D<float>               gDepth;
[[vk::binding(15, 0)]] SamplerComparisonState         gShadowCmpSampler;
[[vk::binding(16, 0)]] StructuredBuffer<ShadowMatGpu> gSpotShadowMatrices;
[[vk::binding(17, 0)]] StructuredBuffer<ShadowMatGpu> gPointShadowMatrices;

// ---- PBR helpers ----
static const float PI = 3.14159265;

float3 F_Schlick(float cosT, float3 F0)
{
    float t = 1.0 - cosT; float t5 = t*t*t*t*t;
    return F0 + (1.0 - F0) * t5;
}
float3 F_SchlickR(float cosT, float3 F0, float r)
{
    float t = 1.0 - cosT; float t5 = t*t*t*t*t;
    float3 mx = max(float3(1.0-r,1.0-r,1.0-r), F0);
    return F0 + (mx - F0) * t5;
}
float D_GGX(float NdotH, float a)
{
    float a2 = a*a; float d = NdotH*NdotH*(a2-1.0)+1.0;
    return a2 / max(PI*d*d, 1e-6);
}
float G_Smith(float NdotV, float NdotL, float k)
{
    float gv = NdotV / max(NdotV*(1.0-k)+k, 1e-6);
    float gl = NdotL / max(NdotL*(1.0-k)+k, 1e-6);
    return gv * gl;
}
float3 TonemapACES(float3 x)
{
    float3 a = x*(2.51*x+0.03); float3 b = x*(2.43*x+0.59)+0.14;
    return saturate(a/b);
}
float3 EnvSky(float3 dir)
{
    float t = saturate(dir.y*0.5+0.5);
    float3 zen = float3(0.05,0.07,0.13);
    float3 hor = float3(0.20,0.22,0.26);
    float3 gnd = float3(0.06,0.055,0.05);
    float3 sky = lerp(hor, zen, smoothstep(0.30,1.0,t));
    return lerp(gnd, sky, smoothstep(0.0,0.05,t));
}
float3 IBLDiff(float3 N, float3 alb, float m)
{ return (1.0-m)*alb*EnvSky(N); }
float3 IBLSpec(float3 N, float3 V, float r, float3 F0)
{
    float3 R = reflect(-V,N);
    float3 pre = EnvSky(R)*(1.0-r*0.6);
    float NdotV = saturate(dot(N,V));
    float4 c0 = float4(-1.0,-0.0275,-0.572, 0.022);
    float4 c1 = float4( 1.0, 0.0425, 1.04, -0.04);
    float4 rr = r*c0+c1;
    float a004 = min(rr.x*rr.x, exp2(-9.28*NdotV))*rr.x+rr.y;
    float2 brdf = float2(-1.04*a004+rr.z, 1.04*a004+rr.w);
    float3 F = F_SchlickR(NdotV, F0, r);
    return pre*(F*brdf.x + brdf.y);
}

// ---- Reconstruct world position from depth buffer ----
// Computes the inverse of ViewProjection on-the-fly using adjugate method.
// We store gView (4x4) and gViewProjection (4x4). InvVP = InvP * InvV.
// Simpler: use the clip->world formula directly via a 4x4 inverse.
float3 ReconstructWorldPos(uint2 pixel, float depth, uint w, uint h)
{
    float2 uv  = (float2(pixel) + 0.5) / float2(w, h);
    float2 ndc = uv * 2.0 - 1.0;
    // Vulkan NDC: y is flipped compared to OpenGL
    // ndc.y = -ndc.y;  // Uncomment if geometry appears upside-down

    // Build clip-space position (reverse-Z: near=1, far=0)
    float4 clipPos = float4(ndc.x, ndc.y, depth, 1.0);

    // Unproject using InvViewProjection.
    // We compute it column-by-column using the cofactor expansion (Cramer's rule).
    // For simplicity, we store the inverse columns as dot products of the matrix rows.
    // This is the standard clip->world unproject used in Unreal/Unity deferred passes.
    float4x4 VP = gViewProjection;

    // Compute inverse of VP via the adjugate method (works for any invertible 4x4)
    // Build cofactor matrix
    float4x4 adj;
    // Row 0
    adj[0][0] =  (VP[1][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[1][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][1] = -(VP[0][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[0][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][2] =  (VP[0][1]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) + VP[0][3]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]));
    adj[0][3] = -(VP[0][1]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) + VP[0][3]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]));
    // Row 1
    adj[1][0] = -(VP[1][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][1] =  (VP[0][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][2] = -(VP[0][0]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]));
    adj[1][3] =  (VP[0][0]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]));
    // Row 2
    adj[2][0] =  (VP[1][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][1] = -(VP[0][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][2] =  (VP[0][0]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[2][3] = -(VP[0][0]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));
    // Row 3
    adj[3][0] = -(VP[1][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[1][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][1] =  (VP[0][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[0][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][2] = -(VP[0][0]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]) + VP[0][2]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[3][3] =  (VP[0][0]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]) + VP[0][2]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));

    float det = VP[0][0]*adj[0][0] + VP[0][1]*adj[1][0] + VP[0][2]*adj[2][0] + VP[0][3]*adj[3][0];
    float4x4 invVP = (1.0/det) * adj;

    float4 worldH = mul(invVP, clipPos);
    return worldH.xyz / worldH.w;
}

// ---- Shadow ----
float ShadowCascade(float4 posWS, float3 N, uint cas)
{
    float4x4 lvp = (cas==0u)?gLightViewProjection0:(cas==1u)?gLightViewProjection1:(cas==2u)?gLightViewProjection2:gLightViewProjection3;
    float4 sc = mul(lvp, posWS);
    float  w  = max(sc.w, 1e-6);
    float2 uv = sc.xy/w*0.5+0.5;
    float  d  = sc.z/w;
    if (any(uv<0.0)||any(uv>1.0)) return 1.0;
    float3 L = normalize(-gLightDirection.xyz);
    float bias = max(0.001, 0.005*(1.0-saturate(dot(N,L))));
    d = saturate(d-bias);
    float texel = gShadowParams.w;
    float sum = 0.0;
    [unroll] for(int y=-2;y<=2;y++) [unroll] for(int x=-2;x<=2;x++)
        sum += gShadowMap.SampleCmpLevelZero(gShadowCmpSampler, float3(uv+float2(x,y)*texel,(float)cas), d);
    return sum/25.0;
}
float SampleShadow(float4 posWS, float3 N)
{
    float4 vp = mul(gView, posWS);
    float  vd = -vp.z;
    uint cas = 0u;
    cas = (vd > gCascadeSplits.x) ? 1u : cas;
    cas = (vd > gCascadeSplits.y) ? 2u : cas;
    cas = (vd > gCascadeSplits.z) ? 3u : cas;
    float s = ShadowCascade(posWS, N, cas);
    if (cas < 3u) {
        float sp  = (cas==0u)?gCascadeSplits.x:(cas==1u)?gCascadeSplits.y:gCascadeSplits.z;
        float pr  = (cas==0u)?gShadowControl2.x:(cas==1u)?gCascadeSplits.x:gCascadeSplits.y;
        float rng = max(sp-pr, 1e-3);
        float alpha = saturate((vd - (sp - rng*0.1)) / (rng*0.1));
        if (alpha > 0.001) s = lerp(s, ShadowCascade(posWS,N,cas+1u), alpha);
    }
    return s;
}

// ---- Cluster index ----
uint ClusterIdx(float4 posWS, float2 pixelCS, uint w, uint h)
{
    uint cx = (uint)max(1.0, gClusterParams.x);
    uint cy = (uint)max(1.0, gClusterParams.y);
    uint cz = (uint)max(1.0, gClusterParams.z);
    float ts = max(1.0, gClusterParams.w);
    uint tx = (uint)clamp(floor(pixelCS.x/ts), 0.0, (float)(cx-1));
    uint ty = (uint)clamp(floor(pixelCS.y/ts), 0.0, (float)(cy-1));
    float4 vp = mul(gView, posWS);
    float vd = max(-vp.z, 0.001);
    float zn = (log2(vd)-gClusterZParams.x)*gClusterZParams.y;
    uint sl = (uint)clamp(floor(zn*(float)cz), 0.0, (float)(cz-1));
    return (sl*cy+ty)*cx+tx;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float4 gbN = gGBufferNormal.Load(int3(dtid.xy, 0));
    float4 gbA = gGBufferAlbedo.Load(int3(dtid.xy, 0));
    float4 gbP = gGBufferPbr.Load(int3(dtid.xy, 0));
    float  depth = gDepth.Load(int3(dtid.xy, 0));

    // Debug: visualize G-buffer data
    // To debug what's in the G-buffer, uncomment ONE of these:
    // gColorOut[dtid.xy] = float4(gbA.rgb, 1.0); return;  // Raw albedo
    // gColorOut[dtid.xy] = float4(gbN.rgb, 1.0); return;  // Raw normal (encoded)
    // gColorOut[dtid.xy] = float4(gbP.r, gbP.g, gbP.b, 1.0); return;  // Metal/Rough/Occ
    // gColorOut[dtid.xy] = float4(depth, depth, depth, 1.0); return;  // Depth

    // Sky background (depth = 0 in reverse-Z means far)
    if (depth <= 1e-6)
    {
        float2 uv2  = (float2(dtid.xy)+0.5)/float2(w,h);
        float2 ndc2 = uv2*2.0-1.0;
        // approximate sky direction from NDC (ignore projection for sky)
        float3 skyDir = normalize(float3(ndc2.x, -ndc2.y, -1.0));
        float3 skyCol = EnvSky(skyDir);
        gColorOut[dtid.xy] = float4(skyCol, 1.0);
        return;
    }

    // Reconstruct world position from depth
    float3 posWS3 = ReconstructWorldPos(dtid.xy, depth, w, h);
    float4 posWS  = float4(posWS3, 1.0);

    float3 N      = normalize(gbN.rgb * 2.0 - 1.0);
    float3 albedo = gbA.rgb;
    float  metal  = gbP.r;
    float  rough  = max(0.04, gbP.g);
    float  occ    = gbP.b;

    float3 camWS  = gCameraPosition.xyz;
    float3 V      = normalize(camWS - posWS3);
    float  NdotV  = saturate(dot(N, V));

    float3 F0 = lerp(0.16*0.5*0.5 * float3(1,1,1), albedo, metal);
    float  a  = rough * rough;
    float  k  = (rough+1.0)*(rough+1.0)/8.0;

    float3 Lo = 0.0;

    // ---- Directional sun ----
    {
        float3 L    = normalize(-gLightDirection.xyz);
        float NdotL = saturate(dot(N, L));
        if (NdotL > 0.0)
        {
            float shadow = (gShadowParams.x > 0.5) ? SampleShadow(posWS, N) : 1.0;
            shadow = lerp(1.0, shadow, gShadowParams.y);
            float3 H = normalize(V+L);
            float3 F = F_Schlick(saturate(dot(V,H)), F0);
            float  D = D_GGX(saturate(dot(N,H)), a);
            float  G = G_Smith(NdotV, NdotL, k);
            float3 spec = D*G*F / max(4.0*NdotV*NdotL, 1e-5);
            float3 kd = (1.0-F)*(1.0-metal);
            float3 sun = float3(10.0, 9.8, 9.2);
            Lo += (kd*albedo/PI + spec)*sun*NdotL*shadow;
        }
    }

    // ---- Clustered lights ----
    {
        float2 pixCS = float2(dtid.xy);
        uint ci = ClusterIdx(posWS, pixCS, w, h);
        ClusterGpu cl = gClusters[ci];
        [loop] for (uint li = 0; li < min(cl.Count, 64u); li++)
        {
            uint idx = gLightIndices[cl.Offset+li];
            if (idx >= gLightCount) continue;
            LightGpu lt = gLights[idx];
            if (lt.PositionType.w < 0.5) continue;
            float3 toL  = lt.PositionType.xyz - posWS3;
            float  dist = length(toL);
            if (dist < 1e-4) continue;
            float3 L    = toL/dist;
            float  range= max(0.001, lt.ColorRange.w);
            float  att  = 1.0/max(dist*dist, 0.01);
            att *= saturate(1.0-(dist/range)*(dist/range));
            att *= att;
            if (lt.PositionType.w > 1.5) {
                float3 sd = normalize(lt.DirectionSpot.xyz);
                float ca = dot(sd, -L);
                float sc = lt.DirectionSpot.w;
                att *= smoothstep(sc-0.05, sc+0.05, ca);
            }
            float NdotL = saturate(dot(N,L));
            if (NdotL < 1e-5 || att < 1e-5) continue;
            float3 H = normalize(V+L);
            float3 F = F_Schlick(saturate(dot(V,H)), F0);
            float  D = D_GGX(saturate(dot(N,H)), a);
            float  G = G_Smith(NdotV, NdotL, k);
            float3 spec = D*G*F / max(4.0*NdotV*NdotL, 1e-5);
            float3 kd = (1.0-F)*(1.0-metal);
            Lo += (kd*albedo/PI + spec)*lt.ColorRange.rgb*NdotL*att;
        }
    }

    // ---- IBL ambient ----
    float2 screenUV = (float2(dtid.xy)+0.5)/float2(w,h);
    // float  ao = gAO.SampleLevel(gLinearSampler, screenUV, 0).r * occ;
    float  ao = 1.0 * occ; // AO temporarily disabled due to pipeline issues
    float3 ibl = (IBLDiff(N,albedo,metal) + IBLSpec(N,V,rough,F0)) * ao;

    float3 color = Lo + ibl;
    color = TonemapACES(color);
    color = pow(max(color, 0.0), 1.0/2.2);
    gColorOut[dtid.xy] = float4(color, 1.0);
}
""";

            var req = new ShaderCompileRequest(new HlslShaderSource(deferredSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_DeferredLighting_CS");
            ShaderCompileResult r = _shaderCompiler.Compile(req);
            if (r.Binary.Length == 0)
                throw new InvalidOperationException($"ViewportRenderer DeferredLighting CS compile failed: {r.Diagnostics}");
            _deferredLightingCsSpirv = r.Binary;
        }

        // ---- SSGI ----
        if (_ssgiCsSpirv == null)
        {
            string ssgiSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

[[vk::binding(1, 0)]] Texture2D<float4> gGBufferNormal;
[[vk::binding(2, 0)]] Texture2D<float4> gGBufferAlbedo;
[[vk::binding(14, 0)]] Texture2D<float>  gDepth;
[[vk::binding(13, 0)]] RWTexture2D<float4> gColorOut;
[[vk::binding(12, 0)]] SamplerState gLinearSampler;

float3 ReconstructWS(float2 uv, float depth)
{
    float2 ndc = uv * 2.0 - 1.0;
    float4 clip = float4(ndc.x, ndc.y, depth, 1.0);
    float4x4 VP = gViewProjection;
    float4x4 adj;
    adj[0][0] =  (VP[1][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[1][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][1] = -(VP[0][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[0][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][2] =  (VP[0][1]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) + VP[0][3]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]));
    adj[0][3] = -(VP[0][1]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) + VP[0][3]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]));
    adj[1][0] = -(VP[1][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][1] =  (VP[0][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][2] = -(VP[0][0]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]));
    adj[1][3] =  (VP[0][0]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]));
    adj[2][0] =  (VP[1][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][1] = -(VP[0][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][2] =  (VP[0][0]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[2][3] = -(VP[0][0]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));
    adj[3][0] = -(VP[1][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[1][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][1] =  (VP[0][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[0][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][2] = -(VP[0][0]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]) + VP[0][2]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[3][3] =  (VP[0][0]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]) + VP[0][2]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));
    float det = VP[0][0]*adj[0][0]+VP[0][1]*adj[1][0]+VP[0][2]*adj[2][0]+VP[0][3]*adj[3][0];
    float4x4 invVP = (1.0/det)*adj;
    float4 wh = mul(invVP, clip);
    return wh.xyz/wh.w;
}

float Hash(float2 p) { p = frac(p*float2(0.1031,0.1030)); p += dot(p, p.yx+33.33); return frac((p.x+p.y)*p.x); }

float2 ProjectToUV(float3 posWS)
{
    float4 clip = mul(gViewProjection, float4(posWS, 1.0));
    float2 ndc  = clip.xy / max(clip.w, 1e-5);
    return ndc * 0.5 + 0.5;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float2 uv    = (float2(dtid.xy)+0.5)/float2(w,h);
    float  depth = gDepth.Load(int3(dtid.xy,0));
    if (depth <= 1e-6) return;  // Skip skybox - don't touch the color

    float4 gbN = gGBufferNormal.Load(int3(dtid.xy,0));
    float3 N   = normalize(gbN.rgb*2.0-1.0);
    float3 P   = ReconstructWS(uv, depth);
    float3 V   = normalize(gCameraPosition.xyz - P);

    float3 gi = 0.0;
    const int kRays = 8;
    float noise = Hash(float2(dtid.xy) + gShadowControl2.z * 0.618);

    [loop] for (int i = 0; i < kRays; i++)
    {
        float fi = (float(i) + noise) / float(kRays);
        float az = fi * 6.2831853 * 2.39996323;
        float el = asin(sqrt(frac(fi * 7.531)));
        float3 tanX = normalize(abs(N.x) > 0.5 ? cross(N, float3(0,1,0)) : cross(N, float3(1,0,0)));
        float3 tanY = cross(N, tanX);
        float3 dir  = cos(el)*(cos(az)*tanX + sin(az)*tanY) + sin(el)*N;

        float stepLen = 0.5 + fi * 2.0;
        float3 sampleP = P + dir * stepLen;
        float2 sampleUV = ProjectToUV(sampleP);

        if (any(sampleUV < 0.0) || any(sampleUV > 1.0)) continue;

        int2 samplePx = int2(sampleUV * float2(w, h));
        float sDepth = gDepth.Load(int3(samplePx, 0));
        if (sDepth <= 1e-6) continue;

        float3 sPos = ReconstructWS(sampleUV, sDepth);
        float3 sAlbedo = gGBufferAlbedo.Load(int3(samplePx, 0)).rgb;

        float dist = length(sPos - P);
        float falloff = saturate(1.0 - dist / 4.0);
        float NdotDir = saturate(dot(N, normalize(sPos - P)));
        gi += sAlbedo * NdotDir * falloff;
    }

    gi /= float(kRays);
    // Add GI to existing color (blend additively)
    float3 currentColor = gColorOut[dtid.xy].rgb;
    gColorOut[dtid.xy] = float4(currentColor + gi * 0.5, 1.0);
}
""";
            var ssgiReq = new ShaderCompileRequest(new HlslShaderSource(ssgiSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_SSGI_CS");
            ShaderCompileResult ssgiR = _shaderCompiler.Compile(ssgiReq);
            if (ssgiR.Binary.Length == 0)
                throw new InvalidOperationException($"SSGI CS compile failed: {ssgiR.Diagnostics}");
            _ssgiCsSpirv = ssgiR.Binary;
        }

        // ---- Bloom (dual-kawase downsample) ----
        if (_bloomDownCsSpirv == null)
        {
            string bloomDownSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

[[vk::binding(13, 0)]] RWTexture2D<float4> gColorOut;

float3 TonemapACES(float3 x)
{
    float3 a = x*(2.51*x+0.03); float3 b = x*(2.43*x+0.59)+0.14;
    return saturate(a/b);
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    // Read current color directly from output texture
    float3 currentColor = gColorOut[dtid.xy].rgb;
    
    // Simple box blur on bright pixels
    float3 blurred = currentColor;
    float weight = 1.0;
    
    // Sample neighbors
    int2 offsets[8] = {
        int2(-1, -1), int2(0, -1), int2(1, -1),
        int2(-1,  0),              int2(1,  0),
        int2(-1,  1), int2(0,  1), int2(1,  1)
    };
    
    for (int i = 0; i < 8; i++)
    {
        int2 samplePos = int2(dtid.xy) + offsets[i];
        if (samplePos.x >= 0 && samplePos.x < w && samplePos.y >= 0 && samplePos.y < h)
        {
            float3 neighbor = gColorOut[samplePos].rgb;
            float lum = dot(neighbor, float3(0.2126, 0.7152, 0.0722));
            if (lum > 0.5) // Only blur bright neighbors
            {
                blurred += neighbor * 0.5;
                weight += 0.5;
            }
        }
    }
    blurred /= weight;
    
    // Add bloom to bright areas
    float lum = dot(currentColor, float3(0.2126, 0.7152, 0.0722));
    if (lum > 0.3)
    {
        float3 bloom = blurred * 0.2; // Bloom intensity
        gColorOut[dtid.xy] = float4(currentColor + bloom, 1.0);
    }
}
""";
            var bloomDnReq = new ShaderCompileRequest(new HlslShaderSource(bloomDownSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_BloomDown_CS");
            ShaderCompileResult bdn = _shaderCompiler.Compile(bloomDnReq);
            if (bdn.Binary.Length == 0) throw new InvalidOperationException($"Bloom down CS failed: {bdn.Diagnostics}");
            _bloomDownCsSpirv = bdn.Binary;
        }

        // ---- SSR (Screen-Space Reflections) ----
        if (_ssrCsSpirv == null)
        {
            string ssrSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

[[vk::binding(1, 0)]] Texture2D<float4> gGBufferNormal;
[[vk::binding(3, 0)]] Texture2D<float4> gGBufferPbr;
[[vk::binding(14, 0)]] Texture2D<float>  gDepth;
[[vk::binding(2, 0)]] Texture2D<float4> gGBufferAlbedo;
[[vk::binding(13, 0)]] RWTexture2D<float4> gColorOut;
[[vk::binding(12, 0)]] SamplerState gLinearSampler;

float3 ReconstructWS(float2 uv, float depth)
{
    float2 ndc = uv*2.0-1.0;
    float4 clip = float4(ndc.x, ndc.y, depth, 1.0);
    float4x4 VP = gViewProjection;
    float4x4 adj;
    adj[0][0] =  (VP[1][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[1][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][1] = -(VP[0][1]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) + VP[0][3]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]));
    adj[0][2] =  (VP[0][1]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) + VP[0][3]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]));
    adj[0][3] = -(VP[0][1]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) + VP[0][3]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]));
    adj[1][0] = -(VP[1][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[1][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][1] =  (VP[0][0]*(VP[2][2]*VP[3][3]-VP[2][3]*VP[3][2]) - VP[0][2]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]));
    adj[1][2] = -(VP[0][0]*(VP[1][2]*VP[3][3]-VP[1][3]*VP[3][2]) - VP[0][2]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]));
    adj[1][3] =  (VP[0][0]*(VP[1][2]*VP[2][3]-VP[1][3]*VP[2][2]) - VP[0][2]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]));
    adj[2][0] =  (VP[1][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[1][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][1] = -(VP[0][0]*(VP[2][1]*VP[3][3]-VP[2][3]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][3]-VP[2][3]*VP[3][0]) + VP[0][3]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[2][2] =  (VP[0][0]*(VP[1][1]*VP[3][3]-VP[1][3]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][3]-VP[1][3]*VP[3][0]) + VP[0][3]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[2][3] = -(VP[0][0]*(VP[1][1]*VP[2][3]-VP[1][3]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][3]-VP[1][3]*VP[2][0]) + VP[0][3]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));
    adj[3][0] = -(VP[1][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[1][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[1][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][1] =  (VP[0][0]*(VP[2][1]*VP[3][2]-VP[2][2]*VP[3][1]) - VP[0][1]*(VP[2][0]*VP[3][2]-VP[2][2]*VP[3][0]) + VP[0][2]*(VP[2][0]*VP[3][1]-VP[2][1]*VP[3][0]));
    adj[3][2] = -(VP[0][0]*(VP[1][1]*VP[3][2]-VP[1][2]*VP[3][1]) - VP[0][1]*(VP[1][0]*VP[3][2]-VP[1][2]*VP[3][0]) + VP[0][2]*(VP[1][0]*VP[3][1]-VP[1][1]*VP[3][0]));
    adj[3][3] =  (VP[0][0]*(VP[1][1]*VP[2][2]-VP[1][2]*VP[2][1]) - VP[0][1]*(VP[1][0]*VP[2][2]-VP[1][2]*VP[2][0]) + VP[0][2]*(VP[1][0]*VP[2][1]-VP[1][1]*VP[2][0]));
    float det = VP[0][0]*adj[0][0]+VP[0][1]*adj[1][0]+VP[0][2]*adj[2][0]+VP[0][3]*adj[3][0];
    float4x4 invVP = (1.0/det)*adj;
    float4 wh = mul(invVP, clip);
    return wh.xyz/wh.w;
}

float2 ProjectToUV(float3 posWS)
{
    float4 clip = mul(gViewProjection, float4(posWS, 1.0));
    return clip.xy/max(clip.w,1e-5)*0.5+0.5;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;

    float2 uv  = (float2(dtid.xy)+0.5)/float2(w,h);
    float  dep = gDepth.Load(int3(dtid.xy,0));
    if (dep <= 1e-6) return;  // Skip skybox - don't touch the color

    float4 pbr = gGBufferPbr.Load(int3(dtid.xy,0));
    float rough = pbr.g;
    // Skip very rough surfaces (no visible reflections)
    if (rough > 0.6) return;  // Don't touch the color

    float3 N   = normalize(gGBufferNormal.Load(int3(dtid.xy,0)).rgb*2.0-1.0);
    float3 P   = ReconstructWS(uv, dep);
    float3 V   = normalize(gCameraPosition.xyz - P);
    float3 R   = reflect(-V, N);

    // Binary DDA ray march in screen space
    const int kSteps = 32;
    float stepSize = 0.3;
    float3 hit = float4(0,0,0,0).rgb;
    float  hitW = 0.0;

    [loop] for (int s = 1; s <= kSteps; s++)
    {
        float3 sampleP = P + R * (stepSize * float(s));
        float2 sUV = ProjectToUV(sampleP);
        if (any(sUV < 0.0) || any(sUV > 1.0)) break;

        float2 sPx  = sUV * float2(w, h);
        float sDep = gDepth.Load(int3((int2)sPx, 0));
        if (sDep <= 1e-6) continue;

        float3 sPos = ReconstructWS(sUV, sDep);
        float3 diff = sampleP - sPos;

        // Intersection test: if ray is behind surface
        if (dot(diff, diff) < (stepSize * stepSize * 4.0))
        {
            hit  = gGBufferAlbedo.SampleLevel(gLinearSampler, sUV, 0).rgb;
            // Fade at screen edges
            float2 fade = 1.0 - saturate(abs(sUV*2.0-1.0) * 3.0 - 2.0);
            hitW = fade.x * fade.y;
            // Fade with roughness
            hitW *= (1.0 - rough / 0.6);
            break;
        }
    }

    // Add reflections to existing color (blend additively)
    float3 currentColor = gColorOut[dtid.xy].rgb;
    gColorOut[dtid.xy] = float4(currentColor + hit * hitW, 1.0);
}
""";
            var ssrReq = new ShaderCompileRequest(new HlslShaderSource(ssrSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_SSR_CS");
            ShaderCompileResult ssrR = _shaderCompiler.Compile(ssrReq);
            if (ssrR.Binary.Length == 0) throw new InvalidOperationException($"SSR CS failed: {ssrR.Diagnostics}");
            _ssrCsSpirv = ssrR.Binary;
        }

        // ---- Vignette ----
        if (_vignetteCsSpirv == null)
        {
            string vignetteSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
    float4 gCameraVelocity;
};

[[vk::binding(13, 0)]] RWTexture2D<float4> gColorOut;

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;
    
    float2 uv = (float2(dtid.xy) + 0.5) / float2(w, h);
    float3 color = gColorOut[dtid.xy].rgb;
    
    // Vignette parameters (packed in gShadowControl2)
    float intensity = gShadowControl2.x;      // Default: 0.5
    float radius = gShadowControl2.y;         // Default: 0.75
    float smoothness = gShadowControl2.z;     // Default: 0.5
    
    // Calculate distance from center (0,0 to 1,1)
    float2 center = float2(0.5, 0.5);
    float dist = length((uv - center) * 2.0); // -1 to 1 range
    
    // Vignette mask
    float vignette = 1.0 - smoothstep(radius - smoothness * 0.5, radius + smoothness * 0.5, dist);
    vignette = lerp(1.0, vignette, intensity);
    
    gColorOut[dtid.xy] = float4(color * vignette, 1.0);
}
""";
            var vigReq = new ShaderCompileRequest(new HlslShaderSource(vignetteSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_Vignette_CS");
            ShaderCompileResult vigR = _shaderCompiler.Compile(vigReq);
            if (vigR.Binary.Length == 0) throw new InvalidOperationException($"Vignette CS failed: {vigR.Diagnostics}");
            _vignetteCsSpirv = vigR.Binary;
        }

        // ---- Motion Vectors generation ----
        if (_motionVectorsCsSpirv == null)
        {
            string motionVectorsSrc = """
cbuffer Globals : register(b0)
{
    float4x4 gViewProjection;
    float4x4 gPrevViewProjection;
    float4x4 gView;
    float4x4 gLightViewProjection0;
    float4x4 gLightViewProjection1;
    float4x4 gLightViewProjection2;
    float4x4 gLightViewProjection3;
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
    float4 gCameraPosition;
};

[[vk::binding(14, 0)]] Texture2D<float> gDepth;
[[vk::binding(15, 0)]] RWTexture2D<float2> gMotionVectors;

float3 ReconstructWorldPos(float2 uv, float depth)
{
    float2 ndc = uv * 2.0 - 1.0;
    float4 clipPos = float4(ndc.x, ndc.y, depth, 1.0);
    
    // Inverse view projection
    float4x4 invVP = gViewProjection;
    // Simplified inversion - assumes orthographic or specific projection
    float4 worldPos = mul(invVP, clipPos);
    return worldPos.xyz / worldPos.w;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID)
{
    uint w = (uint)gScreenParams.x;
    uint h = (uint)gScreenParams.y;
    if (dtid.x >= w || dtid.y >= h) return;
    
    float2 uv = (float2(dtid.xy) + 0.5) / float2(w, h);
    float depth = gDepth.Load(int3(dtid.xy, 0));
    
    // Skip skybox
    if (depth <= 1e-6)
    {
        gMotionVectors[dtid.xy] = float2(0, 0);
        return;
    }
    
    // Reconstruct world position
    float2 ndc = uv * 2.0 - 1.0;
    float4 clipPos = float4(ndc.x, ndc.y, depth, 1.0);
    
    // Compute previous screen position
    float4 prevClipPos = mul(gPrevViewProjection, mul(gViewProjection, clipPos));
    float2 prevUV = (prevClipPos.xy / prevClipPos.w) * 0.5 + 0.5;
    
    // Motion vector is the difference in UV space
    float2 motion = uv - prevUV;
    
    gMotionVectors[dtid.xy] = motion;
}
""";
            var mvReq = new ShaderCompileRequest(new HlslShaderSource(motionVectorsSrc, "CSMain", ShaderStage.Compute), ShaderBinaryFormat.SpirV, "ViewportRenderer_MotionVectors_CS");
            ShaderCompileResult mvR = _shaderCompiler.Compile(mvReq);
            if (mvR.Binary.Length == 0) throw new InvalidOperationException($"Motion Vectors CS failed: {mvR.Diagnostics}");
            _motionVectorsCsSpirv = mvR.Binary;
        }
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

    private void EnsureAoPipeline()
    {
        if (_aoPipeline.Handle != 0)
            return;

        CompileShadersIfNeeded();
        EnsureDescriptorResources();

        if (_aoCsSpirv == null)
            throw new InvalidOperationException("AO compute shader not compiled.");

        if (_aoCsModule.Handle == 0)
            _aoCsModule = CreateShaderModule(_aoCsSpirv);

        if (_aoPipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _descriptorSetLayout;
            PipelineLayoutCreateInfo pli = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 0,
                PPushConstantRanges = null
            };
            if (_vk.CreatePipelineLayout(_device, &pli, null, out _aoPipelineLayout) != Result.Success)
                throw new InvalidOperationException("vkCreatePipelineLayout(AO) failed.");
        }

        PipelineShaderStageCreateInfo stage = new()
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = _aoCsModule,
            PName = null
        };

        byte* entry = stackalloc byte[7];
        entry[0] = (byte)'C';
        entry[1] = (byte)'S';
        entry[2] = (byte)'M';
        entry[3] = (byte)'a';
        entry[4] = (byte)'i';
        entry[5] = (byte)'n';
        entry[6] = 0;
        stage.PName = entry;

        ComputePipelineCreateInfo ci = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = stage,
            Layout = _aoPipelineLayout
        };

        if (_vk.CreateComputePipelines(_device, default, 1, &ci, null, out _aoPipeline) != Result.Success)
            throw new InvalidOperationException("vkCreateComputePipelines(AO) failed.");
    }

    private void EnsureDeferredLightingPipeline()
    {
        if (_deferredLightingPipeline.Handle != 0)
            return;

        CompileShadersIfNeeded();
        EnsureDescriptorResources();

        if (_deferredLightingCsSpirv == null)
            throw new InvalidOperationException("Deferred lighting compute shader not compiled.");

        if (_deferredLightingCsModule.Handle == 0)
            _deferredLightingCsModule = CreateShaderModule(_deferredLightingCsSpirv);

        if (_deferredDescriptorSetLayout.Handle == 0)
        {
            // Deferred descriptor set layout (set 0):
            //  0 = UniformBuffer  (Globals)
            //  1 = SampledImage   (GBuffer Normal)
            //  2 = SampledImage   (GBuffer Albedo)
            //  3 = SampledImage   (GBuffer PBR)
            //  4 = StorageBuffer  (Lights)
            //  5 = StorageBuffer  (Clusters)
            //  6 = StorageBuffer  (LightIndices)
            //  7 = SampledImage   (Shadow map array)
            //  8 = SampledImage   (Spot shadow map)
            //  9 = Sampler        (Shadow raw sampler)
            // 10 = SampledImage   (Point shadow map)
            // 11 = SampledImage   (AO blur)
            // 12 = Sampler        (Linear sampler)
            // 13 = StorageImage   (Color output)
            // 14 = SampledImage   (Depth)
            // 15 = SamplerComparison (Shadow comparison sampler)
            // 16 = StorageBuffer  (SpotShadow matrices)
            // 17 = StorageBuffer  (PointShadow matrices)
            DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[18];
            bindings[0]  = new DescriptorSetLayoutBinding(0,  DescriptorType.UniformBuffer,        1, ShaderStageFlags.ComputeBit);
            bindings[1]  = new DescriptorSetLayoutBinding(1,  DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[2]  = new DescriptorSetLayoutBinding(2,  DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[3]  = new DescriptorSetLayoutBinding(3,  DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[4]  = new DescriptorSetLayoutBinding(4,  DescriptorType.StorageBuffer,        1, ShaderStageFlags.ComputeBit);
            bindings[5]  = new DescriptorSetLayoutBinding(5,  DescriptorType.StorageBuffer,        1, ShaderStageFlags.ComputeBit);
            bindings[6]  = new DescriptorSetLayoutBinding(6,  DescriptorType.StorageBuffer,        1, ShaderStageFlags.ComputeBit);
            bindings[7]  = new DescriptorSetLayoutBinding(7,  DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[8]  = new DescriptorSetLayoutBinding(8,  DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[9]  = new DescriptorSetLayoutBinding(9,  DescriptorType.Sampler,              1, ShaderStageFlags.ComputeBit);
            bindings[10] = new DescriptorSetLayoutBinding(10, DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[11] = new DescriptorSetLayoutBinding(11, DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[12] = new DescriptorSetLayoutBinding(12, DescriptorType.Sampler,              1, ShaderStageFlags.ComputeBit);
            bindings[13] = new DescriptorSetLayoutBinding(13, DescriptorType.StorageImage,         1, ShaderStageFlags.ComputeBit);
            bindings[14] = new DescriptorSetLayoutBinding(14, DescriptorType.SampledImage,         1, ShaderStageFlags.ComputeBit);
            bindings[15] = new DescriptorSetLayoutBinding(15, DescriptorType.Sampler,              1, ShaderStageFlags.ComputeBit);
            bindings[16] = new DescriptorSetLayoutBinding(16, DescriptorType.StorageBuffer,        1, ShaderStageFlags.ComputeBit);
            bindings[17] = new DescriptorSetLayoutBinding(17, DescriptorType.StorageBuffer,        1, ShaderStageFlags.ComputeBit);

            DescriptorSetLayoutCreateInfo info = new()
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 18,
                PBindings = bindings
            };

            if (_vk.CreateDescriptorSetLayout(_device, &info, null, out _deferredDescriptorSetLayout) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorSetLayout(deferred) failed.");
        }

        if (_deferredDescriptorPool.Handle == 0)
        {
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[5];
            sizes[0] = new DescriptorPoolSize(DescriptorType.UniformBuffer, 1);
            sizes[1] = new DescriptorPoolSize(DescriptorType.SampledImage, 10);
            sizes[2] = new DescriptorPoolSize(DescriptorType.Sampler, 3);
            sizes[3] = new DescriptorPoolSize(DescriptorType.StorageBuffer, 5);
            sizes[4] = new DescriptorPoolSize(DescriptorType.StorageImage, 1);

            DescriptorPoolCreateInfo info = new()
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 5,
                PPoolSizes = sizes,
                MaxSets = 1
            };

            if (_vk.CreateDescriptorPool(_device, &info, null, out _deferredDescriptorPool) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorPool(deferred) failed.");
        }

        if (_deferredDescriptorSet.Handle == 0)
        {
            DescriptorSetLayout sl = _deferredDescriptorSetLayout;
            DescriptorSetAllocateInfo info = new()
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _deferredDescriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &sl
            };
            if (_vk.AllocateDescriptorSets(_device, &info, out _deferredDescriptorSet) != Result.Success)
                throw new InvalidOperationException("vkAllocateDescriptorSets(deferred) failed.");
        }

        if (_deferredLightingPipelineLayout.Handle == 0)
        {
            DescriptorSetLayout setLayout = _deferredDescriptorSetLayout;
            PipelineLayoutCreateInfo pli = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 0,
                PPushConstantRanges = null
            };
            if (_vk.CreatePipelineLayout(_device, &pli, null, out _deferredLightingPipelineLayout) != Result.Success)
                throw new InvalidOperationException("vkCreatePipelineLayout(deferred) failed.");
        }

        PipelineShaderStageCreateInfo stage = new()
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = _deferredLightingCsModule,
            PName = null
        };

        byte* entry = stackalloc byte[7];
        entry[0] = (byte)'C';
        entry[1] = (byte)'S';
        entry[2] = (byte)'M';
        entry[3] = (byte)'a';
        entry[4] = (byte)'i';
        entry[5] = (byte)'n';
        entry[6] = 0;
        stage.PName = entry;

        ComputePipelineCreateInfo ci = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = stage,
            Layout = _deferredLightingPipelineLayout
        };

        if (_vk.CreateComputePipelines(_device, default, 1, &ci, null, out _deferredLightingPipeline) != Result.Success)
            throw new InvalidOperationException("vkCreateComputePipelines(deferred lighting) failed.");
    }

    private void EnsureAoBlurPipelines()
    {
        // Ensure the shared descriptor set + pipeline layout are ready.
        EnsureAoPipeline();

        if (_aoBlurHorzPipeline.Handle != 0 && _aoBlurVertPipeline.Handle != 0)
            return;

        CompileShadersIfNeeded();
        EnsureDescriptorResources();

        if (_aoBlurHorzSpirv == null || _aoBlurVertSpirv == null)
            throw new InvalidOperationException("AO blur shaders not compiled.");

        if (_aoBlurHorzCsModule.Handle == 0)
            _aoBlurHorzCsModule = CreateShaderModule(_aoBlurHorzSpirv);
        if (_aoBlurVertCsModule.Handle == 0)
            _aoBlurVertCsModule = CreateShaderModule(_aoBlurVertSpirv);

        PipelineShaderStageCreateInfo stageH = new()
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = _aoBlurHorzCsModule,
            PName = null
        };
        byte* entry = stackalloc byte[7];
        entry[0] = (byte)'C';
        entry[1] = (byte)'S';
        entry[2] = (byte)'M';
        entry[3] = (byte)'a';
        entry[4] = (byte)'i';
        entry[5] = (byte)'n';
        entry[6] = 0;
        stageH.PName = entry;

        ComputePipelineCreateInfo ciH = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = stageH,
            Layout = _aoPipelineLayout
        };

        if (_vk.CreateComputePipelines(_device, default, 1, &ciH, null, out _aoBlurHorzPipeline) != Result.Success)
            throw new InvalidOperationException("vkCreateComputePipelines(AO blur H) failed.");

        PipelineShaderStageCreateInfo stageV = new()
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = _aoBlurVertCsModule,
            PName = null
        };
        stageV.PName = entry;

        ComputePipelineCreateInfo ciV = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = stageV,
            Layout = _aoPipelineLayout
        };

        if (_vk.CreateComputePipelines(_device, default, 1, &ciV, null, out _aoBlurVertPipeline) != Result.Success)
                throw new InvalidOperationException("vkCreateComputePipelines(AO blur V) failed.");
    }

    private void EnsureClusterCullPipeline()
    {
        if (_clusterCullPipeline.Handle != 0)
            return;

        EnsureAoPipeline();

        CompileShadersIfNeeded();
        EnsureDescriptorResources();

        if (_clusterCullCsSpirv == null)
            throw new InvalidOperationException("ClusterCull compute shader not compiled.");

        if (_clusterCullCsModule.Handle == 0)
            _clusterCullCsModule = CreateShaderModule(_clusterCullCsSpirv);

        PipelineShaderStageCreateInfo stage = new()
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.ComputeBit,
            Module = _clusterCullCsModule,
            PName = null
        };

        byte* entry = stackalloc byte[7];
        entry[0] = (byte)'C';
        entry[1] = (byte)'S';
        entry[2] = (byte)'M';
        entry[3] = (byte)'a';
        entry[4] = (byte)'i';
        entry[5] = (byte)'n';
        entry[6] = 0;
        stage.PName = entry;

        ComputePipelineCreateInfo ci = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = stage,
            Layout = _aoPipelineLayout
        };

        if (_vk.CreateComputePipelines(_device, default, 1, &ci, null, out _clusterCullPipeline) != Result.Success)
            throw new InvalidOperationException("vkCreateComputePipelines(ClusterCull) failed.");
    }

    private void EnsureDescriptorResources()
    {
        if (_descriptorSetLayout.Handle == 0)
        {
            DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[17];
            bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[1] = new DescriptorSetLayoutBinding(1, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[2] = new DescriptorSetLayoutBinding(2, DescriptorType.Sampler, 1, ShaderStageFlags.FragmentBit);
            bindings[3] = new DescriptorSetLayoutBinding(3, DescriptorType.Sampler, 1, ShaderStageFlags.FragmentBit);
            bindings[4] = new DescriptorSetLayoutBinding(4, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit);
            bindings[5] = new DescriptorSetLayoutBinding(5, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit);
            bindings[6] = new DescriptorSetLayoutBinding(6, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit);
            bindings[7] = new DescriptorSetLayoutBinding(7, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[8] = new DescriptorSetLayoutBinding(8, DescriptorType.StorageBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[9] = new DescriptorSetLayoutBinding(9, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);
            bindings[10] = new DescriptorSetLayoutBinding(10, DescriptorType.StorageBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[11] = new DescriptorSetLayoutBinding(11, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit);
            bindings[12] = new DescriptorSetLayoutBinding(12, DescriptorType.Sampler, 1, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit);
            bindings[13] = new DescriptorSetLayoutBinding(13, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit);
            bindings[14] = new DescriptorSetLayoutBinding(14, DescriptorType.SampledImage, 1, ShaderStageFlags.ComputeBit);
            bindings[15] = new DescriptorSetLayoutBinding(15, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
            bindings[16] = new DescriptorSetLayoutBinding(16, DescriptorType.SampledImage, 1, ShaderStageFlags.FragmentBit);

            DescriptorSetLayoutCreateInfo info = new()
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 17,
                PBindings = bindings
            };

            if (_vk.CreateDescriptorSetLayout(_device, &info, null, out _descriptorSetLayout) != Result.Success)
                throw new InvalidOperationException("vkCreateDescriptorSetLayout failed.");
        }

        if (_descriptorPool.Handle == 0)
        {
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[5];
            sizes[0] = new DescriptorPoolSize(DescriptorType.UniformBuffer, 1);
            sizes[1] = new DescriptorPoolSize(DescriptorType.SampledImage, 6);
            sizes[2] = new DescriptorPoolSize(DescriptorType.Sampler, 3);
            sizes[3] = new DescriptorPoolSize(DescriptorType.StorageBuffer, 6);
            sizes[4] = new DescriptorPoolSize(DescriptorType.StorageImage, 1);

            DescriptorPoolCreateInfo info = new()
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 5,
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
        EnsureStorageBuffer(sizeof(uint), BufferUsageFlags.StorageBufferBit, ref _clusterStatsBuffer, ref _clusterStatsMemory, ref _clusterStatsBufferSize);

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
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        EnsureSpotShadowPlaceholder();

        DescriptorImageInfo spotImgInfo = new()
        {
            ImageView = _spotShadowView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        EnsurePointShadowPlaceholder();

        DescriptorImageInfo pointImgInfo = new()
        {
            ImageView = _pointShadowView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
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
        DescriptorBufferInfo clusterStatsInfo = new()
        {
            Buffer = _clusterStatsBuffer,
            Offset = 0,
            Range = _clusterStatsBufferSize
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

        DescriptorImageInfo aoImgInfo = new()
        {
            ImageView = _aoView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        DescriptorImageInfo aoSampInfo = new()
        {
            Sampler = _aoSampler
        };

        DescriptorImageInfo aoStorageInfo = new()
        {
            ImageView = _aoView,
            ImageLayout = ImageLayout.General
        };

        DescriptorImageInfo depthForAoInfo = new()
        {
            ImageView = _depthView,
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal
        };
        DescriptorImageInfo taaHistoryInfo = new()
        {
            ImageView = _taaHistoryView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[17];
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

        writes[11] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 11,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &aoImgInfo
        };
        writes[12] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 12,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.Sampler,
            PImageInfo = &aoSampInfo
        };

        writes[13] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 13,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &aoStorageInfo
        };

        writes[14] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 14,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &depthForAoInfo
        };
        writes[15] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 15,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &clusterStatsInfo
        };
        writes[16] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 16,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = &taaHistoryInfo
        };

        _vk.UpdateDescriptorSets(_device, 17, writes, 0, null);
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
        EnsureStorageBuffer(sizeof(uint), BufferUsageFlags.StorageBufferBit, ref _clusterStatsBuffer, ref _clusterStatsMemory, ref _clusterStatsBufferSize);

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

            if (directionalCount == 0)
            {
                // Keep viewport lit and shadowed even if scene has no explicit directional light.
                Vector3 dir = new Vector3(globals.LightDirection.X, globals.LightDirection.Y, globals.LightDirection.Z).Normalized();
                LightGpu g = new();
                g.PositionType = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
                g.DirectionSpot = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
                g.ColorRange = new Vector4(1.0f, 1.0f, 1.0f, 0.0f);
                g.Shadow = new Vector4(-1.0f, 0.0f, 0.0f, 0.0f);
                lightGpuList.Add(g);
                directionalCount = 1;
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

        if (directionalCount == 0)
        {
            Vector3 dir = new Vector3(globals.LightDirection.X, globals.LightDirection.Y, globals.LightDirection.Z).Normalized();
            LightGpu g = new();
            g.PositionType = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
            g.DirectionSpot = new Vector4(dir.X, dir.Y, dir.Z, 0.0f);
            g.ColorRange = new Vector4(1.0f, 1.0f, 1.0f, 0.0f);
            g.Shadow = new Vector4(-1.0f, 0.0f, 0.0f, 0.0f);
            lightGpuList.Add(g);
            directionalCount = 1;
        }

            // Pass directional light count to the GPU cluster culling shader.
            globals.FeatureFlags = (uint)directionalCount;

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
        globals.ClusterZParams = new Vector4(globals.ClusterZParams.X, globals.ClusterZParams.Y, globals.ClusterZParams.Z, (float)maxPerCluster);
        ulong indicesBytes = (ulong)clusterCount * maxPerCluster * sizeof(uint);
        EnsureStorageBuffer(indicesBytes, BufferUsageFlags.StorageBufferBit, ref _lightIndicesBuffer, ref _lightIndicesMemory, ref _lightIndicesBufferSize);

        // Cluster/light-index population now runs on GPU (RecordClusterCullCompute).

        {
            void* mapped = null;
            _vk.MapMemory(_device, _lightsMemory, 0, Vk.WholeSize, 0, &mapped);
            for (int i = 0; i < lightGpuList.Count; i++)
                ((LightGpu*)mapped)[i] = lightGpuList[i];
            _vk.UnmapMemory(_device, _lightsMemory);
        }

        // _clustersBuffer/_lightIndicesBuffer are written by compute each frame.
    }

    private void EnsureShadowPlaceholder()
    {
        bool hasAllLayerViews = true;
        for (int i = 0; i < _shadowLayerViews.Length; i++)
            hasAllLayerViews &= _shadowLayerViews[i].Handle != 0;

        // Check if size changed - if so, force recreation
        bool sizeChanged = (_currentShadowImageWidth != _shadowMapSize) || (_currentShadowImageHeight != _shadowMapSize);
        
        if (!sizeChanged && _shadowImage.Handle != 0 && _shadowView.Handle != 0 && _shadowSampler.Handle != 0 && _shadowSamplerRaw.Handle != 0 && hasAllLayerViews)
            return;

        if (sizeChanged)
            

        DestroyShadowPlaceholderResources();

        _shadowMipLevels = 1;

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(_shadowMapSize, _shadowMapSize, 1),
            MipLevels = _shadowMipLevels,
            ArrayLayers = CascadeCount,
            Format = _shadowFormat,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit,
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

        // Track current shadow image size
        _currentShadowImageWidth = _shadowMapSize;
        _currentShadowImageHeight = _shadowMapSize;
        

        // Full image view (array, all layers)
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _shadowImage,
            ViewType = ImageViewType.Type2DArray,
            Format = _shadowFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, CascadeCount)
        };
        if (_vk.CreateImageView(_device, &viewInfo, null, out _shadowView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView(shadow) failed.");

        // Layer views for rendering
        for (uint i = 0; i < CascadeCount; i++)
        {
            ImageViewCreateInfo layerView = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _shadowImage,
                ViewType = ImageViewType.Type2D,
                Format = _shadowFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, i, 1)
            };
            if (_vk.CreateImageView(_device, &layerView, null, out _shadowLayerViews[i]) != Result.Success)
                throw new InvalidOperationException("vkCreateImageView(shadow layer) failed.");
        }

        // Comparison sampler for PCF
        SamplerCreateInfo samp = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            BorderColor = BorderColor.FloatOpaqueWhite,
            MipmapMode = SamplerMipmapMode.Nearest,
            MinLod = 0,
            MaxLod = 0,
            CompareEnable = true,
            CompareOp = CompareOp.LessOrEqual
        };
        if (_vk.CreateSampler(_device, &samp, null, out _shadowSampler) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler(shadow) failed.");

        // Raw sampler (non-compare) for any debug sampling
        SamplerCreateInfo sampRaw = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            BorderColor = BorderColor.FloatOpaqueWhite,
            MipmapMode = SamplerMipmapMode.Nearest,
            MinLod = 0,
            MaxLod = 0,
            CompareEnable = false
        };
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
                FrontFace = FrontFace.Clockwise,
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

    private Pipeline CreateDepthPrepassPipelineForStride(int strideFloats)
    {
        CreateShaderModulesIfNeeded();

        var entry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("VSMain");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[1];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _vsModule, PName = (byte*)entry };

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

            PipelineViewportStateCreateInfo vpState = new()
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
                FrontFace = FrontFace.Clockwise,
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
                PStages = stages,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vpState,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                PDynamicState = &dynInfo,
                Layout = _pipelineLayout,
                RenderPass = _depthPrepassRenderPass,
                Subpass = 0
            };

            Pipeline p;
            if (_vk.CreateGraphicsPipelines(_device, default, 1, &gp, null, out p) != Result.Success)
                throw new InvalidOperationException("vkCreateGraphicsPipelines(depth prepass) failed.");
            return p;
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)entry);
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
        if (_aoPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _aoPipeline, null);
            _aoPipeline = default;
        }

        if (_aoBlurHorzPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _aoBlurHorzPipeline, null);
            _aoBlurHorzPipeline = default;
        }
        if (_aoBlurVertPipeline.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _aoBlurVertPipeline, null);
            _aoBlurVertPipeline = default;
        }

        if (_aoBlurHorzCsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _aoBlurHorzCsModule, null);
            _aoBlurHorzCsModule = default;
        }
        if (_aoBlurVertCsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _aoBlurVertCsModule, null);
            _aoBlurVertCsModule = default;
        }

        if (_aoPipelineLayout.Handle != 0)
        {
            _vk.DestroyPipelineLayout(_device, _aoPipelineLayout, null);
            _aoPipelineLayout = default;
        }
        if (_aoCsModule.Handle != 0)
        {
            _vk.DestroyShaderModule(_device, _aoCsModule, null);
            _aoCsModule = default;
        }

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
        if (_depthPrepassPipelineStride8.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _depthPrepassPipelineStride8, null);
            _depthPrepassPipelineStride8 = default;
        }
        if (_depthPrepassPipelineStride12.Handle != 0)
        {
            _vk.DestroyPipeline(_device, _depthPrepassPipelineStride12, null);
            _depthPrepassPipelineStride12 = default;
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
    float4x4 gViewProjection;
};

struct PushConstants
{
    float4x4 Model;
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
                FrontFace = FrontFace.Clockwise,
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
        PipelineStageFlags dstStage = PipelineStageFlags.BottomOfPipeBit;

        switch (_colorLayout)
        {
            case ImageLayout.ShaderReadOnlyOptimal:
                srcAccess = AccessFlags.ShaderReadBit;
                srcStage  = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
                break;
            case ImageLayout.ColorAttachmentOptimal:
                srcAccess = AccessFlags.ColorAttachmentWriteBit;
                srcStage  = PipelineStageFlags.ColorAttachmentOutputBit;
                break;
            case ImageLayout.General:
                srcAccess = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit;
                srcStage  = PipelineStageFlags.ComputeShaderBit;
                break;
            case ImageLayout.TransferSrcOptimal:
                srcAccess = AccessFlags.TransferReadBit;
                srcStage  = PipelineStageFlags.TransferBit;
                break;
            case ImageLayout.TransferDstOptimal:
                srcAccess = AccessFlags.TransferWriteBit;
                srcStage  = PipelineStageFlags.TransferBit;
                break;
        }

        switch (newLayout)
        {
            case ImageLayout.ColorAttachmentOptimal:
                dstAccess = AccessFlags.ColorAttachmentWriteBit;
                dstStage  = PipelineStageFlags.ColorAttachmentOutputBit;
                break;
            case ImageLayout.ShaderReadOnlyOptimal:
                dstAccess = AccessFlags.ShaderReadBit;
                dstStage  = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
                break;
            case ImageLayout.General:
                dstAccess = AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit;
                dstStage  = PipelineStageFlags.ComputeShaderBit;
                break;
            case ImageLayout.TransferSrcOptimal:
                dstAccess = AccessFlags.TransferReadBit;
                dstStage  = PipelineStageFlags.TransferBit;
                break;
            case ImageLayout.TransferDstOptimal:
                dstAccess = AccessFlags.TransferWriteBit;
                dstStage  = PipelineStageFlags.TransferBit;
                break;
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
        else if (_depthLayout == ImageLayout.DepthStencilReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit;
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

    private void TransitionAo(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_aoLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.TopOfPipeBit;

        if (_aoLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }
        else if (_aoLayout == ImageLayout.TransferDstOptimal)
        {
            srcAccess = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.TransferBit;
        }
        else if (_aoLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
        }
        else if (_aoLayout == ImageLayout.General)
        {
            srcAccess = AccessFlags.ShaderWriteBit;
            srcStage = PipelineStageFlags.ComputeShaderBit;
        }

        if (newLayout == ImageLayout.TransferDstOptimal)
        {
            dstAccess = AccessFlags.TransferWriteBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (newLayout == ImageLayout.General)
        {
            dstAccess = AccessFlags.ShaderWriteBit;
            dstStage = PipelineStageFlags.ComputeShaderBit;
        }
        else if (newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _aoLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _aoImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _aoLayout = newLayout;
    }

    private void TransitionAoBlur(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_aoBlurLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.TopOfPipeBit;

        if (_aoBlurLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }
        else if (_aoBlurLayout == ImageLayout.TransferDstOptimal)
        {
            srcAccess = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.TransferBit;
        }
        else if (_aoBlurLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
        }
        else if (_aoBlurLayout == ImageLayout.General)
        {
            srcAccess = AccessFlags.ShaderWriteBit;
            srcStage = PipelineStageFlags.ComputeShaderBit;
        }

        if (newLayout == ImageLayout.TransferDstOptimal)
        {
            dstAccess = AccessFlags.TransferWriteBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (newLayout == ImageLayout.General)
        {
            dstAccess = AccessFlags.ShaderWriteBit;
            dstStage = PipelineStageFlags.ComputeShaderBit;
        }
        else if (newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _aoBlurLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _aoBlurImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _aoBlurLayout = newLayout;
    }

    private void TransitionTaaHistory(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_taaHistoryLayout == newLayout)
            return;

        AccessFlags srcAccess = 0;
        AccessFlags dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit;
        PipelineStageFlags dstStage = PipelineStageFlags.TopOfPipeBit;

        if (_taaHistoryLayout == ImageLayout.Undefined)
        {
            srcAccess = 0;
            srcStage = PipelineStageFlags.TopOfPipeBit;
        }
        else if (_taaHistoryLayout == ImageLayout.TransferDstOptimal)
        {
            srcAccess = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.TransferBit;
        }
        else if (_taaHistoryLayout == ImageLayout.TransferSrcOptimal)
        {
            srcAccess = AccessFlags.TransferReadBit;
            srcStage = PipelineStageFlags.TransferBit;
        }
        else if (_taaHistoryLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }

        if (newLayout == ImageLayout.TransferDstOptimal)
        {
            dstAccess = AccessFlags.TransferWriteBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (newLayout == ImageLayout.TransferSrcOptimal)
        {
            dstAccess = AccessFlags.TransferReadBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else if (newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            dstAccess = AccessFlags.ShaderReadBit;
            dstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = _taaHistoryLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _taaHistoryImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _taaHistoryLayout = newLayout;
    }

    private void TransitionGBufferNormal(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_gbufferNormalLayout == newLayout) return;
        TransitionGBufferImage(cmd, ref _gbufferNormalLayout, _gbufferNormalImage, newLayout);
    }

    private void TransitionGBufferAlbedo(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_gbufferAlbedoLayout == newLayout) return;
        TransitionGBufferImage(cmd, ref _gbufferAlbedoLayout, _gbufferAlbedoImage, newLayout);
    }

    private void TransitionGBufferPbr(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_gbufferPbrLayout == newLayout) return;
        TransitionGBufferImage(cmd, ref _gbufferPbrLayout, _gbufferPbrImage, newLayout);
    }

    private void TransitionGBufferImage(CommandBuffer cmd, ref ImageLayout currentLayout, Image image, ImageLayout newLayout)
    {
        AccessFlags srcAccess = 0, dstAccess = 0;
        PipelineStageFlags srcStage = PipelineStageFlags.TopOfPipeBit, dstStage = PipelineStageFlags.TopOfPipeBit;

        if (currentLayout == ImageLayout.ColorAttachmentOptimal)
        {
            srcAccess = AccessFlags.ColorAttachmentWriteBit;
            srcStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (currentLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            srcAccess = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        else if (currentLayout == ImageLayout.Undefined)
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
            dstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        else if (newLayout == ImageLayout.General)
        {
            dstAccess = AccessFlags.ShaderWriteBit;
            dstStage = PipelineStageFlags.ComputeShaderBit;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = currentLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        currentLayout = newLayout;
    }
}
