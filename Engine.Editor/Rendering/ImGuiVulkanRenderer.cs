using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.RHI.Vulkan;
using ImGuiNET;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Engine.Editor;

public unsafe sealed class ImGuiVulkanRenderer : IDisposable
{
    private static void Trace(string message)
    {
    }

    private readonly Vk _vk;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _graphicsQueue;
    private uint _graphicsQueueFamilyIndex;

    private RenderPass _renderPass;
    private Format _swapchainFormat;

    private DescriptorPool _descriptorPool;
    private DescriptorSetLayout _descriptorSetLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;

    private Image _fontImage;
    private DeviceMemory _fontMemory;
    private ImageView _fontView;
    private Sampler _fontSampler;
    private DescriptorSet _fontDescriptorSet;

    private readonly HashSet<ulong> _allocatedTextureSets = new();

    private Buffer _vertexBuffer;
    private DeviceMemory _vertexMemory;
    private nuint _vertexCapacity;

    private Buffer _indexBuffer;
    private DeviceMemory _indexMemory;
    private nuint _indexCapacity;

    private bool _initialized;

    private IntPtr _imguiContext;

    public ImGuiVulkanRenderer(VulkanDeviceContext context)
    {
        _vk = context.Vk;
        UpdateContext(context);
    }

    public void SetImGuiContext(IntPtr imguiContext)
    {
        _imguiContext = imguiContext;
    }

    public void UpdateContext(VulkanDeviceContext context)
    {
        _physicalDevice = context.PhysicalDevice;
        _device = context.Device;
        _graphicsQueue = context.GraphicsQueue;
        _graphicsQueueFamilyIndex = context.GraphicsQueueFamilyIndex;

        bool renderPassChanged = _renderPass.Handle != context.RenderPass.Handle;
        _renderPass = context.RenderPass;
        _swapchainFormat = context.SwapchainFormat;

        if (_initialized && renderPassChanged)
        {
            DestroyPipeline();
            CreatePipeline();
        }
    }

    public void EnsureInitialized()
    {
        if (_initialized)
            return;

        if (_imguiContext == IntPtr.Zero)
            return;

        ImGui.SetCurrentContext(_imguiContext);

        CreateDescriptorPoolAndLayout();
        CreateFontResources();
        CreatePipeline();

        _initialized = true;
    }

    public unsafe void Render(in VulkanFrameInfo frame, ImDrawDataPtr drawData)
    {
        if (_imguiContext == IntPtr.Zero)
            return;

        Trace($"Renderer(start): expectedCtx=0x{_imguiContext.ToString("X")}, thread={Environment.CurrentManagedThreadId}, cmdLists={drawData.CmdListsCount}, totalVtx={drawData.TotalVtxCount}, totalIdx={drawData.TotalIdxCount}");

        EnsureInitialized();
        if (drawData.CmdListsCount == 0)
            return;

        uint fbWidth = (uint)(drawData.DisplaySize.X * drawData.FramebufferScale.X);
        uint fbHeight = (uint)(drawData.DisplaySize.Y * drawData.FramebufferScale.Y);
        if (fbWidth == 0 || fbHeight == 0)
            return;

        EnsureBuffers(drawData);
        Trace($"Renderer(after EnsureBuffers): vtxCap={_vertexCapacity}, idxCap={_indexCapacity}");
        UploadBuffers(drawData);
        Trace("Renderer(after UploadBuffers)");

        CommandBuffer cmd = frame.CommandBuffer;

        Viewport viewport = new(0f, 0f, fbWidth, fbHeight, 0f, 1f);
        _vk.CmdSetViewport(cmd, 0, 1, &viewport);

        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);

        Buffer* vbs = stackalloc Buffer[1];
        vbs[0] = _vertexBuffer;
        ulong* vbOffsets = stackalloc ulong[1];
        vbOffsets[0] = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, vbs, vbOffsets);
        _vk.CmdBindIndexBuffer(cmd, _indexBuffer, 0, IndexType.Uint16);

        Vector2 clipOff = drawData.DisplayPos;
        Vector2 clipScale = drawData.FramebufferScale;

        Vector2 scale = new(2.0f / drawData.DisplaySize.X, 2.0f / drawData.DisplaySize.Y);
        Vector2 translate = new(
            -1.0f - clipOff.X * scale.X,
            -1.0f - clipOff.Y * scale.Y);

        PushConstants pc = new() { Scale = scale, Translate = translate };
        _vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(PushConstants), &pc);

        int vtxOffset = 0;
        int idxOffset = 0;

        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            ImDrawListPtr cmdList = drawData.CmdLists[n];

            for (int cmdI = 0; cmdI < cmdList.CmdBuffer.Size; cmdI++)
            {
                ImDrawCmdPtr pcmd = cmdList.CmdBuffer[cmdI];

                if (pcmd.UserCallback != IntPtr.Zero)
                    continue;

                Vector4 clipRect = pcmd.ClipRect;
                float clipMinX = (clipRect.X - clipOff.X) * clipScale.X;
                float clipMinY = (clipRect.Y - clipOff.Y) * clipScale.Y;
                float clipMaxX = (clipRect.Z - clipOff.X) * clipScale.X;
                float clipMaxY = (clipRect.W - clipOff.Y) * clipScale.Y;

                if (clipMaxX <= clipMinX || clipMaxY <= clipMinY)
                    continue;

                int scissorX = (int)global::System.Math.Clamp(clipMinX, 0, (float)fbWidth);
                int scissorY = (int)global::System.Math.Clamp(clipMinY, 0, (float)fbHeight);
                uint scissorW = (uint)global::System.Math.Clamp(clipMaxX - clipMinX, 0, (float)fbWidth - scissorX);
                uint scissorH = (uint)global::System.Math.Clamp(clipMaxY - clipMinY, 0, (float)fbHeight - scissorY);

                Rect2D scissor = new(new Offset2D(scissorX, scissorY), new Extent2D(scissorW, scissorH));
                _vk.CmdSetScissor(cmd, 0, 1, &scissor);

                DescriptorSet texSet = pcmd.TextureId != IntPtr.Zero
                    ? new DescriptorSet { Handle = unchecked((ulong)(nuint)pcmd.TextureId) }
                    : _fontDescriptorSet;
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, &texSet, 0, null);

                _vk.CmdDrawIndexed(
                    cmd,
                    pcmd.ElemCount,
                    1,
                    (uint)(idxOffset + (int)pcmd.IdxOffset),
                    vtxOffset + (int)pcmd.VtxOffset,
                    0);
            }

            vtxOffset += cmdList.VtxBuffer.Size;
            idxOffset += cmdList.IdxBuffer.Size;
        }
    }

    public void Dispose()
    {
        DestroyBuffers();
        DestroyFont();
        DestroyPipeline();

        if (_descriptorSetLayout.Handle != 0)
        {
            _vk.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null);
            _descriptorSetLayout = default;
        }

        if (_descriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
            _descriptorPool = default;
        }
    }

    public IntPtr RegisterTexture(ImageView imageView, Sampler sampler, ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal)
    {
        if (_imguiContext == IntPtr.Zero)
            throw new InvalidOperationException("ImGui context is not set on ImGuiVulkanRenderer.");

        ImGui.SetCurrentContext(_imguiContext);
        EnsureInitialized();

        DescriptorSetLayout* layouts = stackalloc DescriptorSetLayout[1];
        layouts[0] = _descriptorSetLayout;

        DescriptorSetAllocateInfo alloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = layouts
        };

        if (_vk.AllocateDescriptorSets(_device, &alloc, out var set) != Result.Success)
            throw new InvalidOperationException("vkAllocateDescriptorSets failed.");

        DescriptorImageInfo imgInfo = new()
        {
            Sampler = sampler,
            ImageView = imageView,
            ImageLayout = layout
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imgInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);

        _allocatedTextureSets.Add(set.Handle);
        return unchecked((IntPtr)(nint)set.Handle);
    }

    public void UpdateTexture(IntPtr textureId, ImageView imageView, Sampler sampler, ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal)
    {
        if (textureId == IntPtr.Zero)
            throw new ArgumentException("TextureId must be non-zero.", nameof(textureId));
        if (_descriptorPool.Handle == 0)
            throw new InvalidOperationException("Descriptor pool is not initialized.");

        ulong handle = unchecked((ulong)(nuint)textureId);
        if (!_allocatedTextureSets.Contains(handle))
            throw new InvalidOperationException("Unknown textureId (descriptor set not tracked by ImGuiVulkanRenderer). ");

        DescriptorSet set = new() { Handle = handle };

        DescriptorImageInfo imgInfo = new()
        {
            Sampler = sampler,
            ImageView = imageView,
            ImageLayout = layout
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imgInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    public void UnregisterTexture(IntPtr textureId)
    {
        if (textureId == IntPtr.Zero)
            return;

        ulong handle = unchecked((ulong)(nuint)textureId);
        if (_fontDescriptorSet.Handle != 0 && handle == _fontDescriptorSet.Handle)
            return;
        if (!_allocatedTextureSets.Remove(handle))
            return;

        if (_descriptorPool.Handle == 0)
            return;

        DescriptorSet set = new() { Handle = handle };
        DescriptorSet* sets = stackalloc DescriptorSet[1];
        sets[0] = set;
        _vk.FreeDescriptorSets(_device, _descriptorPool, 1, sets);
    }

    private unsafe void CreateDescriptorPoolAndLayout()
    {
        const uint maxTextures = 1024;
        DescriptorPoolSize poolSize = new(DescriptorType.CombinedImageSampler, maxTextures);
        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize,
            MaxSets = maxTextures,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit
        };

        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _descriptorPool) != Result.Success)
            throw new InvalidOperationException("vkCreateDescriptorPool failed.");

        DescriptorSetLayoutBinding binding = new()
        {
            Binding = 0,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };

        DescriptorSetLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding
        };

        if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _descriptorSetLayout) != Result.Success)
            throw new InvalidOperationException("vkCreateDescriptorSetLayout failed.");

        DescriptorSetLayout* layouts = stackalloc DescriptorSetLayout[1];
        layouts[0] = _descriptorSetLayout;

        DescriptorSetAllocateInfo alloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = layouts
        };

        if (_vk.AllocateDescriptorSets(_device, &alloc, out _fontDescriptorSet) != Result.Success)
            throw new InvalidOperationException("vkAllocateDescriptorSets failed.");

        _allocatedTextureSets.Add(_fontDescriptorSet.Handle);
    }

    private unsafe void CreateFontResources()
    {
        if (_imguiContext != IntPtr.Zero)
            ImGui.SetCurrentContext(_imguiContext);

        ImGuiIOPtr io = ImGui.GetIO();

        io.Fonts.GetTexDataAsRGBA32(out IntPtr pixels, out int width, out int height, out _);
        if (pixels == IntPtr.Zero)
            throw new InvalidOperationException("ImGui font atlas returned null pixels.");

        ulong uploadSize = (ulong)(width * height * 4);

        CreateImage(
            (uint)width,
            (uint)height,
            Format.R8G8B8A8Unorm,
            ImageTiling.Optimal,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            MemoryPropertyFlags.DeviceLocalBit,
            out _fontImage,
            out _fontMemory);

        Buffer stagingBuffer;
        DeviceMemory stagingMemory;
        CreateBuffer(
            uploadSize,
            BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out stagingBuffer,
            out stagingMemory);

        void* mapped;
        _vk.MapMemory(_device, stagingMemory, 0, uploadSize, 0, &mapped);
        Unsafe.CopyBlockUnaligned(mapped, (void*)pixels, (uint)uploadSize);
        _vk.UnmapMemory(_device, stagingMemory);

        CommandPool pool = default;
        CommandBuffer cmd = default;
        BeginSingleTimeCommands(out pool, out cmd);

        TransitionImageLayout(cmd, _fontImage, Format.R8G8B8A8Unorm, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);

        BufferImageCopy region = new()
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            ImageExtent = new Extent3D((uint)width, (uint)height, 1)
        };

        _vk.CmdCopyBufferToImage(cmd, stagingBuffer, _fontImage, ImageLayout.TransferDstOptimal, 1, &region);

        TransitionImageLayout(cmd, _fontImage, Format.R8G8B8A8Unorm, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);

        EndSingleTimeCommands(pool, cmd);

        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        CreateImageView(_fontImage, Format.R8G8B8A8Unorm, out _fontView);

        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MinLod = 0,
            MaxLod = 0,
            MaxAnisotropy = 1,
            AnisotropyEnable = false,
            BorderColor = BorderColor.IntOpaqueWhite
        };

        if (_vk.CreateSampler(_device, &samplerInfo, null, out _fontSampler) != Result.Success)
            throw new InvalidOperationException("vkCreateSampler failed.");

        DescriptorImageInfo imgInfo = new()
        {
            Sampler = _fontSampler,
            ImageView = _fontView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _fontDescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imgInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);

        io.Fonts.SetTexID(unchecked((IntPtr)(nint)_fontDescriptorSet.Handle));
        io.Fonts.ClearTexData();
    }

    private unsafe void CreatePipeline()
    {
        PushConstantRange push = new()
        {
            StageFlags = ShaderStageFlags.VertexBit,
            Offset = 0,
            Size = (uint)sizeof(PushConstants)
        };

        fixed (DescriptorSetLayout* dsl = &_descriptorSetLayout)
        {
            PipelineLayoutCreateInfo layoutInfo = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = dsl,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &push
            };

            if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _pipelineLayout) != Result.Success)
                throw new InvalidOperationException("vkCreatePipelineLayout failed.");
        }

        ShaderModule vert = CreateShaderModule(ImGuiShaders.VertexSpv);
        ShaderModule frag = CreateShaderModule(ImGuiShaders.FragmentSpv);

        var entry = SilkMarshal.StringToPtr("main");
        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vert,
                PName = (byte*)entry
            };
            stages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = frag,
                PName = (byte*)entry
            };

            VertexInputBindingDescription binding = new()
            {
                Binding = 0,
                Stride = (uint)Unsafe.SizeOf<ImDrawVert>(),
                InputRate = VertexInputRate.Vertex
            };

            VertexInputAttributeDescription* attrs = stackalloc VertexInputAttributeDescription[3];
            attrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32Sfloat, 0);
            attrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32Sfloat, 8);
            attrs[2] = new VertexInputAttributeDescription(2, 0, Format.R8G8B8A8Unorm, 16);

            PipelineVertexInputStateCreateInfo vertexInput = new()
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 3,
                PVertexAttributeDescriptions = attrs
            };

            PipelineInputAssemblyStateCreateInfo assembly = new()
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList
            };

            Viewport dummyViewport = new(0f, 0f, 1f, 1f, 0f, 1f);
            Rect2D dummyScissor = new(new Offset2D(0, 0), new Extent2D(1, 1));
            PipelineViewportStateCreateInfo viewportState = new()
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                PViewports = &dummyViewport,
                ScissorCount = 1,
                PScissors = &dummyScissor
            };

            PipelineRasterizationStateCreateInfo raster = new()
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                LineWidth = 1.0f
            };

            PipelineMultisampleStateCreateInfo msaa = new()
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };

            PipelineDepthStencilStateCreateInfo depthStencil = new()
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = false,
                DepthWriteEnable = false,
                DepthCompareOp = CompareOp.Always,
                StencilTestEnable = false
            };

            PipelineColorBlendAttachmentState blendAttach = new()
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

            PipelineColorBlendStateCreateInfo blend = new()
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 1,
                PAttachments = &blendAttach
            };

            DynamicState* dynamics = stackalloc DynamicState[2];
            dynamics[0] = DynamicState.Viewport;
            dynamics[1] = DynamicState.Scissor;

            PipelineDynamicStateCreateInfo dynamic = new()
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamics
            };

            GraphicsPipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &assembly,
                PViewportState = &viewportState,
                PRasterizationState = &raster,
                PMultisampleState = &msaa,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &blend,
                PDynamicState = &dynamic,
                Layout = _pipelineLayout,
                RenderPass = _renderPass,
                Subpass = 0
            };

            Result r = _vk.CreateGraphicsPipelines(_device, default, 1, &pipelineInfo, null, out _pipeline);
            if (r != Result.Success)
                throw new InvalidOperationException($"vkCreateGraphicsPipelines failed: {r}");
        }
        finally
        {
            SilkMarshal.Free((nint)entry);
            _vk.DestroyShaderModule(_device, vert, null);
            _vk.DestroyShaderModule(_device, frag, null);
        }
    }

    private unsafe ShaderModule CreateShaderModule(ReadOnlySpan<uint> spv)
    {
        fixed (uint* codePtr = spv)
        {
            ShaderModuleCreateInfo info = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)(spv.Length * sizeof(uint)),
                PCode = codePtr
            };

            if (_vk.CreateShaderModule(_device, &info, null, out var mod) != Result.Success)
                throw new InvalidOperationException("vkCreateShaderModule failed.");

            return mod;
        }
    }

    private unsafe void EnsureBuffers(ImDrawDataPtr drawData)
    {
        nuint vtxSize = (nuint)checked((long)drawData.TotalVtxCount * Unsafe.SizeOf<ImDrawVert>());
        nuint idxSize = (nuint)checked((long)drawData.TotalIdxCount * sizeof(ushort));

        if (_vertexBuffer.Handle == 0 || _vertexCapacity < vtxSize)
        {
            if (_vertexBuffer.Handle != 0)
            {
                _vk.DestroyBuffer(_device, _vertexBuffer, null);
                _vk.FreeMemory(_device, _vertexMemory, null);
            }

            _vertexCapacity = (nuint)global::System.Math.Max((long)vtxSize, 1024);
            CreateBuffer(
                _vertexCapacity,
                BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out _vertexBuffer,
                out _vertexMemory);
        }

        if (_indexBuffer.Handle == 0 || _indexCapacity < idxSize)
        {
            if (_indexBuffer.Handle != 0)
            {
                _vk.DestroyBuffer(_device, _indexBuffer, null);
                _vk.FreeMemory(_device, _indexMemory, null);
            }

            _indexCapacity = (nuint)global::System.Math.Max((long)idxSize, 1024);
            CreateBuffer(
                _indexCapacity,
                BufferUsageFlags.IndexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out _indexBuffer,
                out _indexMemory);
        }
    }

    private unsafe void UploadBuffers(ImDrawDataPtr drawData)
    {
        void* vtxDst;
        void* idxDst;

        if (_vk.MapMemory(_device, _vertexMemory, 0, _vertexCapacity, 0, &vtxDst) != Result.Success)
            throw new InvalidOperationException("vkMapMemory failed (vertex)");
        if (_vk.MapMemory(_device, _indexMemory, 0, _indexCapacity, 0, &idxDst) != Result.Success)
        {
            _vk.UnmapMemory(_device, _vertexMemory);
            throw new InvalidOperationException("vkMapMemory failed (index)");
        }

        byte* vtx = (byte*)vtxDst;
        byte* idx = (byte*)idxDst;

        nuint vtxWritten = 0;
        nuint idxWritten = 0;

        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            ImDrawListPtr cmdList = drawData.CmdLists[n];

            nuint vtxBytes = (nuint)checked((long)cmdList.VtxBuffer.Size * Unsafe.SizeOf<ImDrawVert>());
            nuint idxBytes = (nuint)checked((long)cmdList.IdxBuffer.Size * sizeof(ushort));

            if (vtxBytes > 0 && cmdList.VtxBuffer.Data == IntPtr.Zero)
                throw new InvalidOperationException("ImDrawList.VtxBuffer.Data is null.");
            if (idxBytes > 0 && cmdList.IdxBuffer.Data == IntPtr.Zero)
                throw new InvalidOperationException("ImDrawList.IdxBuffer.Data is null.");

            if (vtxWritten + vtxBytes > _vertexCapacity)
                throw new InvalidOperationException($"ImGui vertex upload overflow: {vtxWritten}+{vtxBytes} > {_vertexCapacity}");
            if (idxWritten + idxBytes > _indexCapacity)
                throw new InvalidOperationException($"ImGui index upload overflow: {idxWritten}+{idxBytes} > {_indexCapacity}");

            if (vtxBytes > uint.MaxValue || idxBytes > uint.MaxValue)
                throw new InvalidOperationException("ImGui upload size exceeds CopyBlockUnaligned limit.");

            Unsafe.CopyBlockUnaligned(vtx, (void*)cmdList.VtxBuffer.Data, (uint)vtxBytes);
            Unsafe.CopyBlockUnaligned(idx, (void*)cmdList.IdxBuffer.Data, (uint)idxBytes);

            vtx += vtxBytes;
            idx += idxBytes;

            vtxWritten += vtxBytes;
            idxWritten += idxBytes;
        }

        nuint expectedVtx = (nuint)checked((long)drawData.TotalVtxCount * Unsafe.SizeOf<ImDrawVert>());
        nuint expectedIdx = (nuint)checked((long)drawData.TotalIdxCount * sizeof(ushort));
        if (vtxWritten != expectedVtx || idxWritten != expectedIdx)
            Trace($"Renderer(upload mismatch): vtxWritten={vtxWritten} expected={expectedVtx}; idxWritten={idxWritten} expected={expectedIdx}");

        _vk.UnmapMemory(_device, _indexMemory);
        _vk.UnmapMemory(_device, _vertexMemory);
    }

    private unsafe void CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags properties, out Buffer buffer, out DeviceMemory memory)
    {
        CreateBuffer((nuint)size, usage, properties, out buffer, out memory);
    }

    private unsafe void CreateBuffer(nuint size, BufferUsageFlags usage, MemoryPropertyFlags properties, out Buffer buffer, out DeviceMemory memory)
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

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, properties)
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out memory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory failed.");

        _vk.BindBufferMemory(_device, buffer, memory, 0);
    }

    private unsafe void CreateImage(uint width, uint height, Format format, ImageTiling tiling, ImageUsageFlags usage, MemoryPropertyFlags properties, out Image image, out DeviceMemory memory)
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
            Samples = SampleCountFlags.Count1Bit
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out image) != Result.Success)
            throw new InvalidOperationException("vkCreateImage failed.");

        MemoryRequirements memReq;
        _vk.GetImageMemoryRequirements(_device, image, out memReq);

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

    private unsafe void CreateImageView(Image image, Format format, out ImageView view)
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

    private unsafe uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        PhysicalDeviceMemoryProperties memProperties;
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out memProperties);

        for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if (((typeFilter & (1 << (int)i)) != 0) && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        }

        throw new InvalidOperationException("Failed to find suitable memory type.");
    }

    private unsafe void BeginSingleTimeCommands(out CommandPool pool, out CommandBuffer commandBuffer)
    {
        CommandPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.TransientBit,
            QueueFamilyIndex = _graphicsQueueFamilyIndex
        };

        if (_vk.CreateCommandPool(_device, &poolInfo, null, out pool) != Result.Success)
            throw new InvalidOperationException("vkCreateCommandPool failed.");

        CommandBufferAllocateInfo allocInfo = new()
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = pool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };

        if (_vk.AllocateCommandBuffers(_device, &allocInfo, out commandBuffer) != Result.Success)
            throw new InvalidOperationException("vkAllocateCommandBuffers failed.");

        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };

        _vk.BeginCommandBuffer(commandBuffer, &beginInfo);
    }

    private unsafe void EndSingleTimeCommands(CommandPool pool, CommandBuffer commandBuffer)
    {
        _vk.EndCommandBuffer(commandBuffer);

        SubmitInfo submitInfo = new()
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer
        };

        _vk.QueueSubmit(_graphicsQueue, 1, &submitInfo, default);
        _vk.QueueWaitIdle(_graphicsQueue);

        _vk.FreeCommandBuffers(_device, pool, 1, in commandBuffer);
        _vk.DestroyCommandPool(_device, pool, null);
    }

    private unsafe void TransitionImageLayout(CommandBuffer cmd, Image image, Format format, ImageLayout oldLayout, ImageLayout newLayout)
    {
        _ = format;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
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
        else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.TransferBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }
        else
        {
            throw new InvalidOperationException("Unsupported layout transition.");
        }

        _vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private void DestroyPipeline()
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
    }

    private void DestroyFont()
    {
        if (_fontSampler.Handle != 0)
        {
            _vk.DestroySampler(_device, _fontSampler, null);
            _fontSampler = default;
        }

        if (_fontView.Handle != 0)
        {
            _vk.DestroyImageView(_device, _fontView, null);
            _fontView = default;
        }

        if (_fontImage.Handle != 0)
        {
            _vk.DestroyImage(_device, _fontImage, null);
            _fontImage = default;
        }

        if (_fontMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _fontMemory, null);
            _fontMemory = default;
        }
    }

    private void DestroyBuffers()
    {
        if (_vertexBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _vertexBuffer, null);
            _vertexBuffer = default;
        }

        if (_vertexMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _vertexMemory, null);
            _vertexMemory = default;
        }

        if (_indexBuffer.Handle != 0)
        {
            _vk.DestroyBuffer(_device, _indexBuffer, null);
            _indexBuffer = default;
        }

        if (_indexMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, _indexMemory, null);
            _indexMemory = default;
        }

        _vertexCapacity = 0;
        _indexCapacity = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PushConstants
    {
        public Vector2 Scale;
        public Vector2 Translate;
    }

    private static class ImGuiShaders
    {
        public static ReadOnlySpan<uint> VertexSpv => new uint[]
        {
            0x07230203,0x00010000,0x00080001,0x0000002e,0x00000000,0x00020011,0x00000001,0x0006000b,
            0x00000001,0x4c534c47,0x6474732e,0x3035342e,0x00000000,0x0003000e,0x00000000,0x00000001,
            0x000a000f,0x00000000,0x00000004,0x6e69616d,0x00000000,0x0000000b,0x0000000f,0x00000015,
            0x0000001b,0x0000001c,0x00030003,0x00000002,0x000001c2,0x00040005,0x00000004,0x6e69616d,
            0x00000000,0x00030005,0x00000009,0x00000000,0x00050006,0x00000009,0x00000000,0x6f6c6f43,
            0x00000072,0x00040006,0x00000009,0x00000001,0x00005655,0x00030005,0x0000000b,0x0074754f,
            0x00040005,0x0000000f,0x6c6f4361,0x0000726f,0x00030005,0x00000015,0x00565561,0x00060005,
            0x00000019,0x505f6c67,0x65567265,0x78657472,0x00000000,0x00060006,0x00000019,0x00000000,
            0x505f6c67,0x7469736f,0x006e6f69,0x00030005,0x0000001b,0x00000000,0x00040005,0x0000001c,
            0x736f5061,0x00000000,0x00060005,0x0000001e,0x73755075,0x6e6f4368,0x6e617473,0x00000074,
            0x00050006,0x0000001e,0x00000000,0x61635375,0x0000656c,0x00060006,0x0000001e,0x00000001,
            0x61725475,0x616c736e,0x00006574,0x00030005,0x00000020,0x00006370,0x00040047,0x0000000b,
            0x0000001e,0x00000000,0x00040047,0x0000000f,0x0000001e,0x00000002,0x00040047,0x00000015,
            0x0000001e,0x00000001,0x00050048,0x00000019,0x00000000,0x0000000b,0x00000000,0x00030047,
            0x00000019,0x00000002,0x00040047,0x0000001c,0x0000001e,0x00000000,0x00050048,0x0000001e,
            0x00000000,0x00000023,0x00000000,0x00050048,0x0000001e,0x00000001,0x00000023,0x00000008,
            0x00030047,0x0000001e,0x00000002,0x00020013,0x00000002,0x00030021,0x00000003,0x00000002,
            0x00030016,0x00000006,0x00000020,0x00040017,0x00000007,0x00000006,0x00000004,0x00040017,
            0x00000008,0x00000006,0x00000002,0x0004001e,0x00000009,0x00000007,0x00000008,0x00040020,
            0x0000000a,0x00000003,0x00000009,0x0004003b,0x0000000a,0x0000000b,0x00000003,0x00040015,
            0x0000000c,0x00000020,0x00000001,0x0004002b,0x0000000c,0x0000000d,0x00000000,0x00040020,
            0x0000000e,0x00000001,0x00000007,0x0004003b,0x0000000e,0x0000000f,0x00000001,0x00040020,
            0x00000011,0x00000003,0x00000007,0x0004002b,0x0000000c,0x00000013,0x00000001,0x00040020,
            0x00000014,0x00000001,0x00000008,0x0004003b,0x00000014,0x00000015,0x00000001,0x00040020,
            0x00000017,0x00000003,0x00000008,0x0003001e,0x00000019,0x00000007,0x00040020,0x0000001a,
            0x00000003,0x00000019,0x0004003b,0x0000001a,0x0000001b,0x00000003,0x0004003b,0x00000014,
            0x0000001c,0x00000001,0x0004001e,0x0000001e,0x00000008,0x00000008,0x00040020,0x0000001f,
            0x00000009,0x0000001e,0x0004003b,0x0000001f,0x00000020,0x00000009,0x00040020,0x00000021,
            0x00000009,0x00000008,0x0004002b,0x00000006,0x00000028,0x00000000,0x0004002b,0x00000006,
            0x00000029,0x3f800000,0x00050036,0x00000002,0x00000004,0x00000000,0x00000003,0x000200f8,
            0x00000005,0x0004003d,0x00000007,0x00000010,0x0000000f,0x00050041,0x00000011,0x00000012,
            0x0000000b,0x0000000d,0x0003003e,0x00000012,0x00000010,0x0004003d,0x00000008,0x00000016,
            0x00000015,0x00050041,0x00000017,0x00000018,0x0000000b,0x00000013,0x0003003e,0x00000018,
            0x00000016,0x0004003d,0x00000008,0x0000001d,0x0000001c,0x00050041,0x00000021,0x00000022,
            0x00000020,0x0000000d,0x0004003d,0x00000008,0x00000023,0x00000022,0x00050085,0x00000008,
            0x00000024,0x0000001d,0x00000023,0x00050041,0x00000021,0x00000025,0x00000020,0x00000013,
            0x0004003d,0x00000008,0x00000026,0x00000025,0x00050081,0x00000008,0x00000027,0x00000024,
            0x00000026,0x00050051,0x00000006,0x0000002a,0x00000027,0x00000000,0x00050051,0x00000006,
            0x0000002b,0x00000027,0x00000001,0x00070050,0x00000007,0x0000002c,0x0000002a,0x0000002b,
            0x00000028,0x00000029,0x00050041,0x00000011,0x0000002d,0x0000001b,0x0000000d,0x0003003e,
            0x0000002d,0x0000002c,0x000100fd,0x00010038
        };

        public static ReadOnlySpan<uint> FragmentSpv => new uint[]
        {
            0x07230203,0x00010000,0x00080001,0x0000001e,0x00000000,0x00020011,0x00000001,0x0006000b,
            0x00000001,0x4c534c47,0x6474732e,0x3035342e,0x00000000,0x0003000e,0x00000000,0x00000001,
            0x0007000f,0x00000004,0x00000004,0x6e69616d,0x00000000,0x00000009,0x0000000d,0x00030010,
            0x00000004,0x00000007,0x00030003,0x00000002,0x000001c2,0x00040005,0x00000004,0x6e69616d,
            0x00000000,0x00040005,0x00000009,0x6c6f4366,0x0000726f,0x00030005,0x0000000b,0x00000000,
            0x00050006,0x0000000b,0x00000000,0x6f6c6f43,0x00000072,0x00040006,0x0000000b,0x00000001,
            0x00005655,0x00030005,0x0000000d,0x00006e49,0x00050005,0x00000016,0x78655473,0x65727574,
            0x00000000,0x00040047,0x00000009,0x0000001e,0x00000000,0x00040047,0x0000000d,0x0000001e,
            0x00000000,0x00040047,0x00000016,0x00000022,0x00000000,0x00040047,0x00000016,0x00000021,
            0x00000000,0x00020013,0x00000002,0x00030021,0x00000003,0x00000002,0x00030016,0x00000006,
            0x00000020,0x00040017,0x00000007,0x00000006,0x00000004,0x00040020,0x00000008,0x00000003,
            0x00000007,0x0004003b,0x00000008,0x00000009,0x00000003,0x00040017,0x0000000a,0x00000006,
            0x00000002,0x0004001e,0x0000000b,0x00000007,0x0000000a,0x00040020,0x0000000c,0x00000001,
            0x0000000b,0x0004003b,0x0000000c,0x0000000d,0x00000001,0x00040015,0x0000000e,0x00000020,
            0x00000001,0x0004002b,0x0000000e,0x0000000f,0x00000000,0x00040020,0x00000010,0x00000001,
            0x00000007,0x00090019,0x00000013,0x00000006,0x00000001,0x00000000,0x00000000,0x00000000,
            0x00000001,0x00000000,0x0003001b,0x00000014,0x00000013,0x00040020,0x00000015,0x00000000,
            0x00000014,0x0004003b,0x00000015,0x00000016,0x00000000,0x0004002b,0x0000000e,0x00000018,
            0x00000001,0x00040020,0x00000019,0x00000001,0x0000000a,0x00050036,0x00000002,0x00000004,
            0x00000000,0x00000003,0x000200f8,0x00000005,0x00050041,0x00000010,0x00000011,0x0000000d,
            0x0000000f,0x0004003d,0x00000007,0x00000012,0x00000011,0x0004003d,0x00000014,0x00000017,
            0x00000016,0x00050041,0x00000019,0x0000001a,0x0000000d,0x00000018,0x0004003d,0x0000000a,
            0x0000001b,0x0000001a,0x00050057,0x00000007,0x0000001c,0x00000017,0x0000001b,0x00050085,
            0x00000007,0x0000001d,0x00000012,0x0000001c,0x0003003e,0x00000009,0x0000001d,0x000100fd,
            0x00010038
        };
    }
}
