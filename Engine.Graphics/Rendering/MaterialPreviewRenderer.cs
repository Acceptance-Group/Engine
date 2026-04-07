using System;
using System.Runtime.InteropServices;
using Engine.Math;
using Engine.RHI;
using Engine.RHI.Vulkan;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Engine.Graphics.Rendering;

public unsafe sealed class MaterialPreviewRenderer : IDisposable
{
    private readonly Vk _vk;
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
    private Pipeline _pipeline;

    private DescriptorSetLayout _descriptorSetLayout;
    private DescriptorPool _descriptorPool;
    private DescriptorSet _descriptorSet;

    private VkBuffer _uniformBuffer;
    private DeviceMemory _uniformMemory;

    private VkBuffer _vertexBuffer;
    private DeviceMemory _vertexMemory;
    private uint _vertexCount;

    private VkBuffer _indexBuffer;
    private DeviceMemory _indexMemory;
    private uint _indexCount;

    private Sampler _sampler;

    private ShaderModule _vsModule;
    private ShaderModule _psModule;

    private uint _width = 256;
    private uint _height = 256;

    private readonly IShaderCompiler _shaderCompiler = 
        OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : OperatingSystem.IsMacOS() ? new SlangInProcessShaderCompiler() : new DxcShaderCompiler();

    public ImageView ColorView => _colorView;
    public Sampler Sampler => _sampler;
    public ImageLayout ShaderReadLayout => ImageLayout.ShaderReadOnlyOptimal;

    public MaterialPreviewRenderer(VulkanDeviceContext context)
    {
        _vk = context.Vk;
        _physicalDevice = context.PhysicalDevice;
        _device = context.Device;

        CreateResources();
    }

    private void CreateResources()
    {
        CreateSampler();
        CreateColorTarget();
        CreateDepthTarget();
        CreateRenderPass();
        CreateFramebuffer();
        CreateUniformBuffer();
        CreateSphereGeometry();
        CompileShaders();
        CreateDescriptorSetLayout();
        CreateDescriptorPool();
        CreateDescriptorSet();
        CreatePipelineLayout();
        CreatePipeline();
    }

    private void CreateSampler()
    {
        if (_sampler.Handle != 0) return;

        SamplerCreateInfo info = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MaxLod = float.MaxValue
        };

        if (_vk.CreateSampler(_device, &info, null, out _sampler) != Result.Success)
            throw new InvalidOperationException("Failed to create sampler.");
    }

    private void CreateColorTarget()
    {
        Format format = Format.R8G8B8A8Unorm;

        ImageCreateInfo imgInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D(_width, _height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };

        if (_vk.CreateImage(_device, &imgInfo, null, out _colorImage) != Result.Success)
            throw new InvalidOperationException("Failed to create color image.");

        MemoryRequirements memReq;
        _vk.GetImageMemoryRequirements(_device, _colorImage, &memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _colorMemory) != Result.Success)
            throw new InvalidOperationException("Failed to allocate color memory.");

        _vk.BindImageMemory(_device, _colorImage, _colorMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _colorImage,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _colorView) != Result.Success)
            throw new InvalidOperationException("Failed to create color image view.");

        _colorLayout = ImageLayout.Undefined;
    }

    private void CreateDepthTarget()
    {
        ImageCreateInfo imgInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = _depthFormat,
            Extent = new Extent3D(_width, _height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };

        if (_vk.CreateImage(_device, &imgInfo, null, out _depthImage) != Result.Success)
            throw new InvalidOperationException("Failed to create depth image.");

        MemoryRequirements memReq;
        _vk.GetImageMemoryRequirements(_device, _depthImage, &memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _depthMemory) != Result.Success)
            throw new InvalidOperationException("Failed to allocate depth memory.");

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
            throw new InvalidOperationException("Failed to create depth image view.");

        _depthLayout = ImageLayout.Undefined;
    }

    private void CreateRenderPass()
    {
        AttachmentDescription* attachments = stackalloc AttachmentDescription[2];
        attachments[0] = new AttachmentDescription
        {
            Format = Format.R8G8B8A8Unorm,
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
            Format = _depthFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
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

        RenderPassCreateInfo info = new()
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 2,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass
        };

        if (_vk.CreateRenderPass(_device, &info, null, out _renderPass) != Result.Success)
            throw new InvalidOperationException("Failed to create render pass.");
    }

    private void CreateFramebuffer()
    {
        ImageView* attachments = stackalloc ImageView[2];
        attachments[0] = _colorView;
        attachments[1] = _depthView;

        FramebufferCreateInfo info = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 2,
            PAttachments = attachments,
            Width = _width,
            Height = _height,
            Layers = 1
        };

        if (_vk.CreateFramebuffer(_device, &info, null, out _framebuffer) != Result.Success)
            throw new InvalidOperationException("Failed to create framebuffer.");
    }

    private void CreateUniformBuffer()
    {
        ulong size = (ulong)sizeof(UniformData);

        BufferCreateInfo bufInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.UniformBufferBit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufInfo, null, out _uniformBuffer) != Result.Success)
            throw new InvalidOperationException("Failed to create uniform buffer.");

        MemoryRequirements memReq;
        _vk.GetBufferMemoryRequirements(_device, _uniformBuffer, &memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _uniformMemory) != Result.Success)
            throw new InvalidOperationException("Failed to allocate uniform memory.");

        _vk.BindBufferMemory(_device, _uniformBuffer, _uniformMemory, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UniformData
    {
        public Matrix4 ViewProjection;
        public Vector4 BaseColor;
        public Vector4 LightDirection;
        public Vector4 CameraPosition;
    }

    private void CreateSphereGeometry()
    {
        int segments = 32;
        int rings = 16;
        float radius = 1.0f;

        var vertices = new System.Collections.Generic.List<float>();
        var indices = new System.Collections.Generic.List<uint>();

        for (int ring = 0; ring <= rings; ring++)
        {
            float theta = (float)(ring * global::System.Math.PI / rings);
            float sinTheta = (float)global::System.Math.Sin(theta);
            float cosTheta = (float)global::System.Math.Cos(theta);

            for (int seg = 0; seg <= segments; seg++)
            {
                float phi = (float)(seg * 2.0 * global::System.Math.PI / segments);
                float sinPhi = (float)global::System.Math.Sin(phi);
                float cosPhi = (float)global::System.Math.Cos(phi);

                float x = cosPhi * sinTheta;
                float y = cosTheta;
                float z = sinPhi * sinTheta;

                vertices.Add(x * radius);
                vertices.Add(y * radius);
                vertices.Add(z * radius);
                vertices.Add(x);
                vertices.Add(y);
                vertices.Add(z);
            }
        }

        for (int ring = 0; ring < rings; ring++)
        {
            for (int seg = 0; seg < segments; seg++)
            {
                uint first = (uint)(ring * (segments + 1) + seg);
                uint second = (uint)(first + segments + 1);

                indices.Add(first);
                indices.Add(second);
                indices.Add(first + 1);

                indices.Add(first + 1);
                indices.Add(second);
                indices.Add(second + 1);
            }
        }

        _vertexCount = (uint)(vertices.Count / 6);
        _indexCount = (uint)indices.Count;

        CreateVertexBuffer(vertices.ToArray());
        CreateIndexBuffer(indices.ToArray());
    }

    private void CreateVertexBuffer(float[] vertices)
    {
        ulong size = (ulong)(vertices.Length * sizeof(float));

        BufferCreateInfo bufInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.VertexBufferBit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufInfo, null, out _vertexBuffer) != Result.Success)
            throw new InvalidOperationException("Failed to create vertex buffer.");

        MemoryRequirements memReq;
        _vk.GetBufferMemoryRequirements(_device, _vertexBuffer, &memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _vertexMemory) != Result.Success)
            throw new InvalidOperationException("Failed to allocate vertex memory.");

        _vk.BindBufferMemory(_device, _vertexBuffer, _vertexMemory, 0);

        void* mapped;
        _vk.MapMemory(_device, _vertexMemory, 0, size, 0, &mapped);
        fixed (void* src = vertices)
        {
            global::System.Buffer.MemoryCopy(src, mapped, (long)size, (long)size);
        }
        _vk.UnmapMemory(_device, _vertexMemory);
    }

    private void CreateIndexBuffer(uint[] indices)
    {
        ulong size = (ulong)(indices.Length * sizeof(uint));

        BufferCreateInfo bufInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.IndexBufferBit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufInfo, null, out _indexBuffer) != Result.Success)
            throw new InvalidOperationException("Failed to create index buffer.");

        MemoryRequirements memReq;
        _vk.GetBufferMemoryRequirements(_device, _indexBuffer, &memReq);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _indexMemory) != Result.Success)
            throw new InvalidOperationException("Failed to allocate index memory.");

        _vk.BindBufferMemory(_device, _indexBuffer, _indexMemory, 0);

        void* mapped;
        _vk.MapMemory(_device, _indexMemory, 0, size, 0, &mapped);
        fixed (void* src = indices)
        {
            global::System.Buffer.MemoryCopy(src, mapped, (long)size, (long)size);
        }
        _vk.UnmapMemory(_device, _indexMemory);
    }

    private void CompileShaders()
    {
        string hlsl = """
cbuffer Uniforms : register(b0)
{
    float4x4 uViewProjection;
    float4 uBaseColor;
    float4 uLightDirection;
    float4 uCameraPosition;
};

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
    float3 NormalWS : TEXCOORD0;
    float3 PositionWS : TEXCOORD1;
};

VSOut VSMain(VSIn input)
{
    VSOut o;
    o.PositionCS = mul(uViewProjection, float4(input.Position, 1.0));
    o.NormalWS = input.Normal;
    o.PositionWS = input.Position;
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    float3 N = normalize(input.NormalWS);
    float3 L = normalize(uLightDirection.xyz);
    float3 V = normalize(uCameraPosition.xyz - input.PositionWS);
    float3 H = normalize(L + V);

    float ndotl = saturate(dot(N, L));
    float ndoth = saturate(dot(N, H));
    float specular = pow(ndoth, 32.0) * 0.5;

    float3 color = uBaseColor.rgb * (0.1 + ndotl * 0.9) + float3(1, 1, 1) * specular;
    return float4(color, 1.0);
}
""";

        var vsReq = new RHI.ShaderCompileRequest(new RHI.HlslShaderSource(hlsl, "VSMain", RHI.ShaderStage.Vertex), RHI.ShaderBinaryFormat.SpirV, "MaterialPreview_VS");
        var psReq = new RHI.ShaderCompileRequest(new RHI.HlslShaderSource(hlsl, "PSMain", RHI.ShaderStage.Pixel), RHI.ShaderBinaryFormat.SpirV, "MaterialPreview_PS");

        var vs = _shaderCompiler.Compile(vsReq);
        var ps = _shaderCompiler.Compile(psReq);

        if (vs.Binary.Length == 0 || ps.Binary.Length == 0)
            throw new InvalidOperationException($"Shader compile failed: VS={vs.Diagnostics}, PS={ps.Diagnostics}");

        _vsModule = CreateShaderModule(vs.Binary);
        _psModule = CreateShaderModule(ps.Binary);
    }

    private ShaderModule CreateShaderModule(byte[] code)
    {
        ShaderModuleCreateInfo info = new()
        {
            SType = StructureType.ShaderModuleCreateInfo,
            CodeSize = (uint)code.Length,
            PCode = (uint*)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(code, 0)
        };

        ShaderModule module;
        if (_vk.CreateShaderModule(_device, &info, null, out module) != Result.Success)
            throw new InvalidOperationException("Failed to create shader module.");

        return module;
    }

    private void CreateDescriptorSetLayout()
    {
        DescriptorSetLayoutBinding binding = new(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);

        DescriptorSetLayoutCreateInfo info = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding
        };

        if (_vk.CreateDescriptorSetLayout(_device, &info, null, out _descriptorSetLayout) != Result.Success)
            throw new InvalidOperationException("Failed to create descriptor set layout.");
    }

    private void CreateDescriptorPool()
    {
        DescriptorPoolSize size = new(DescriptorType.UniformBuffer, 1);

        DescriptorPoolCreateInfo info = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            PoolSizeCount = 1,
            PPoolSizes = &size,
            MaxSets = 1
        };

        if (_vk.CreateDescriptorPool(_device, &info, null, out _descriptorPool) != Result.Success)
            throw new InvalidOperationException("Failed to create descriptor pool.");
    }

    private void CreateDescriptorSet()
    {
        DescriptorSetLayout layout = _descriptorSetLayout;
        DescriptorSetAllocateInfo info = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        if (_vk.AllocateDescriptorSets(_device, &info, out _descriptorSet) != Result.Success)
            throw new InvalidOperationException("Failed to allocate descriptor set.");

        DescriptorBufferInfo bufInfo = new()
        {
            Buffer = _uniformBuffer,
            Offset = 0,
            Range = (ulong)sizeof(UniformData)
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _descriptorSet,
            DstBinding = 0,
            DstArrayElement = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &bufInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    private void CreatePipelineLayout()
    {
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1
        };
        
        DescriptorSetLayout layout = _descriptorSetLayout;
        info.PSetLayouts = &layout;

        if (_vk.CreatePipelineLayout(_device, &info, null, out _pipelineLayout) != Result.Success)
            throw new InvalidOperationException("Failed to create pipeline layout.");
    }

    private void CreatePipeline()
    {
        var vsEntry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");
        var psEntry = Silk.NET.Core.Native.SilkMarshal.StringToPtr("main");

        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = _vsModule,
                PName = (byte*)vsEntry
            };
            stages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = _psModule,
                PName = (byte*)psEntry
            };

            VertexInputBindingDescription binding = new(0, 24, VertexInputRate.Vertex);
            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[2];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);

            PipelineVertexInputStateCreateInfo vi = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 2,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo ia = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            Viewport vp = new(0, 0, _width, _height, 0, 1);
            Rect2D sc = new(new Offset2D(0, 0), new Extent2D(_width, _height));
            PipelineViewportStateCreateInfo vpState = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                PViewports = &vp,
                ScissorCount = 1,
                PScissors = &sc
            };

            PipelineRasterizationStateCreateInfo rs = new()
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.BackBit,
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
                DepthCompareOp = CompareOp.Less
            };

            PipelineColorBlendAttachmentState colorAtt = new()
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
            };
            PipelineColorBlendStateCreateInfo cb = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &colorAtt
            };

            GraphicsPipelineCreateInfo info = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vi,
                PInputAssemblyState = &ia,
                PViewportState = &vpState,
                PRasterizationState = &rs,
                PMultisampleState = &ms,
                PDepthStencilState = &ds,
                PColorBlendState = &cb,
                Layout = _pipelineLayout,
                RenderPass = _renderPass,
                Subpass = 0
            };

            if (_vk.CreateGraphicsPipelines(_device, default, 1, &info, null, out _pipeline) != Result.Success)
                throw new InvalidOperationException("Failed to create pipeline.");
        }
        finally
        {
            Silk.NET.Core.Native.SilkMarshal.Free((nint)vsEntry);
            Silk.NET.Core.Native.SilkMarshal.Free((nint)psEntry);
        }
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        PhysicalDeviceMemoryProperties memProps;
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, &memProps);

        for (uint i = 0; i < memProps.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1 << (int)i)) != 0 && (memProps.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        }

        throw new InvalidOperationException("Failed to find suitable memory type.");
    }

    public void Render(CommandBuffer cmd, Vector4 baseColor)
    {
        TransitionColor(cmd, ImageLayout.ColorAttachmentOptimal);
        TransitionDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal);

        ClearValue* clears = stackalloc ClearValue[2];
        clears[0].Color = new ClearColorValue(0.1f, 0.1f, 0.12f, 1.0f);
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

        UpdateUniformBuffer(baseColor);

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
        
        DescriptorSet ds = _descriptorSet;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &ds, 0, null);

        VkBuffer vb = _vertexBuffer;
        ulong vbOffset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &vbOffset);
        _vk.CmdBindIndexBuffer(cmd, _indexBuffer, 0, IndexType.Uint32);
        _vk.CmdDrawIndexed(cmd, _indexCount, 1, 0, 0, 0);

        _vk.CmdEndRenderPass(cmd);

        _colorLayout = ImageLayout.ShaderReadOnlyOptimal;
    }

    private void UpdateUniformBuffer(Vector4 baseColor)
    {
        Vector3 camPos = new(0, 0, 3);
        Vector3 target = Vector3.Zero;
        Vector3 up = Vector3.Up;

        Matrix4 view = Matrix4.CreateLookAt(camPos, target, up);
        Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView((float)(global::System.Math.PI / 4.0), _width / (float)_height, 0.1f, 100.0f);
        proj[1, 1] *= -1;

        UniformData data = new()
        {
            ViewProjection = proj * view,
            BaseColor = baseColor,
            LightDirection = new Vector4(0.5f, 0.7f, 0.5f, 0),
            CameraPosition = new Vector4(camPos.X, camPos.Y, camPos.Z, 1)
        };

        void* mapped;
        _vk.MapMemory(_device, _uniformMemory, 0, (ulong)sizeof(UniformData), 0, &mapped);
        *(UniformData*)mapped = data;
        _vk.UnmapMemory(_device, _uniformMemory);
    }

    private void TransitionColor(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_colorLayout == newLayout) return;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.None,
            DstAccessMask = newLayout == ImageLayout.ColorAttachmentOptimal ? AccessFlags.ColorAttachmentWriteBit : AccessFlags.ShaderReadBit,
            OldLayout = _colorLayout,
            NewLayout = newLayout,
            Image = _colorImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        PipelineStageFlags srcStage = _colorLayout == ImageLayout.Undefined ? PipelineStageFlags.TopOfPipeBit : PipelineStageFlags.ColorAttachmentOutputBit;
        PipelineStageFlags dstStage = newLayout == ImageLayout.ColorAttachmentOptimal ? PipelineStageFlags.ColorAttachmentOutputBit : PipelineStageFlags.FragmentShaderBit;

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
        _colorLayout = newLayout;
    }

    private void TransitionDepth(CommandBuffer cmd, ImageLayout newLayout)
    {
        if (_depthLayout == newLayout) return;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.None,
            DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            OldLayout = _depthLayout,
            NewLayout = newLayout,
            Image = _depthImage,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
        };

        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.EarlyFragmentTestsBit, 0, 0, null, 0, null, 1, &barrier);
        _depthLayout = newLayout;
    }

    public void Dispose()
    {
        if (_pipeline.Handle != 0) _vk.DestroyPipeline(_device, _pipeline, null);
        if (_pipelineLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _pipelineLayout, null);
        if (_vsModule.Handle != 0) _vk.DestroyShaderModule(_device, _vsModule, null);
        if (_psModule.Handle != 0) _vk.DestroyShaderModule(_device, _psModule, null);
        if (_descriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
        if (_descriptorSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null);
        if (_uniformBuffer.Handle != 0) _vk.DestroyBuffer(_device, _uniformBuffer, null);
        if (_uniformMemory.Handle != 0) _vk.FreeMemory(_device, _uniformMemory, null);
        if (_vertexBuffer.Handle != 0) _vk.DestroyBuffer(_device, _vertexBuffer, null);
        if (_vertexMemory.Handle != 0) _vk.FreeMemory(_device, _vertexMemory, null);
        if (_indexBuffer.Handle != 0) _vk.DestroyBuffer(_device, _indexBuffer, null);
        if (_indexMemory.Handle != 0) _vk.FreeMemory(_device, _indexMemory, null);
        if (_framebuffer.Handle != 0) _vk.DestroyFramebuffer(_device, _framebuffer, null);
        if (_renderPass.Handle != 0) _vk.DestroyRenderPass(_device, _renderPass, null);
        if (_colorView.Handle != 0) _vk.DestroyImageView(_device, _colorView, null);
        if (_colorImage.Handle != 0) _vk.DestroyImage(_device, _colorImage, null);
        if (_colorMemory.Handle != 0) _vk.FreeMemory(_device, _colorMemory, null);
        if (_depthView.Handle != 0) _vk.DestroyImageView(_device, _depthView, null);
        if (_depthImage.Handle != 0) _vk.DestroyImage(_device, _depthImage, null);
        if (_depthMemory.Handle != 0) _vk.FreeMemory(_device, _depthMemory, null);
        if (_sampler.Handle != 0) _vk.DestroySampler(_device, _sampler, null);
    }
}
