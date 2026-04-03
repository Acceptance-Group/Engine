using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Editor.Graphs;
using Engine.Editor.Graphs.Nodes;
using Engine.Graphics;
using ImGuiNET;

namespace Engine.Editor;

public unsafe sealed class MaterialEditorWindow
{
    private const float InspectorWidth = 280f;
    private const float SidebarWidth = 260f;

    private readonly List<GraphNode> _nodes = new();
    private readonly List<NodeConnection> _connections = new();
    private readonly Dictionary<string, string[]> _nodePalette = new()
    {
        { "Inputs", new[] { "Texture Sample", "Vector 3", "Vector 4", "Scalar Parameter", "TexCoord" } },
        { "Math", new[] { "Multiply", "Add", "Subtract", "Divide", "Lerp", "Power", "Max", "Min" } },
        { "Math Functions", new[] { "Abs", "Floor", "Ceil", "Frac", "Sin", "Cos" } },
        { "Utility", new[] { "Mask", "Clamp", "Time", "Delta Time", "Panner", "Hue Shift", "Rotator" } },
        { "Conversion", new[] { "To Vector 3", "To Vector 4", "From Vector 3", "From Vector 4", "To Scalar", "To Vector 2" } },
        { "Material", new[] { "Material Output" } }
    };

    private int? _selectedNodeId;
    private int _nextNodeId = 1;

    private int? _selectedConnectionIndex;
    private int? _hoveredConnectionIndex;

    private readonly EditorApplication _editor;

    private Vector2 _canvasPan = Vector2.Zero;
    private float _canvasZoom = 1.0f;
    private bool _isPanning;
    private Vector2 _panStartMouse;
    private Vector2 _panStartPan;

    private (int nodeId, int outputIndex)? _pendingLink;
    private readonly Dictionary<(int nodeId, bool isOutput, int index), Vector2> _pinScreenPositions = new();

    public bool Visible { get; set; }

    public MaterialEditorWindow(EditorApplication editor)
    {
        _editor = editor;
        InitializeDemoGraph();
    }

    public void Render()
    {
        if (!Visible)
            return;

        bool v = Visible;
        ImGui.SetNextWindowSize(new Vector2(1100f, 640f), ImGuiCond.FirstUseEver);
        ImGui.Begin("Material Editor", ref v, ImGuiWindowFlags.NoCollapse);
        Visible = v;

        DrawToolbar();

        DrawBody();

        HandleKeyboardInput();

        ImGui.End();
    }

    private void DrawToolbar()
    {
        if (ImGui.Button("New Graph"))
        {
            InitializeDemoGraph();
        }

        ImGui.SameLine();

        ImGui.BeginDisabled();
        ImGui.Button("Import Material");
        ImGui.SameLine();
        ImGui.Button("Export Material");
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("Copy Hash"))
        {
            try
            {
                MaterialData? materialData = EvaluateMaterial();
                if (materialData != null)
                {
                    string hash = MaterialRegistry.Register(materialData);
                    ImGui.SetClipboardText(hash);
                }
            }
            catch
            {
            }
        }

        ImGui.Separator();
    }

    private void DrawBody()
    {
        ImGui.BeginChild("MaterialSidebar", new Vector2(SidebarWidth, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawSidebar();
        ImGui.EndChild();

        ImGui.SameLine();

        ImGui.BeginChild("MaterialGraphArea", new Vector2(-InspectorWidth, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawGraphArea();
        ImGui.EndChild();

        ImGui.SameLine();

        ImGui.BeginChild("MaterialInspector", new Vector2(InspectorWidth, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawInspectorColumn();
        ImGui.EndChild();
    }

    private void DrawSidebar()
    {
        Vector2 availableSize = ImGui.GetContentRegionAvail();
        float previewHeaderHeight = ImGui.GetTextLineHeight() + ImGui.GetStyle().ItemSpacing.Y * 2f + ImGui.GetStyle().FramePadding.Y * 2f;
        float previewContentHeight = 200f;
        float previewHeight = previewHeaderHeight + previewContentHeight + ImGui.GetStyle().ItemSpacing.Y;

        ImGui.BeginChild("SidebarContent", new Vector2(0f, availableSize.Y - previewHeight), ImGuiChildFlags.None, ImGuiWindowFlags.None);

        ImGui.Text("Node Palette");
        ImGui.Separator();

        foreach (var entry in _nodePalette)
        {
            if (!ImGui.TreeNode(entry.Key))
                continue;

            foreach (var label in entry.Value)
            {
                if (ImGui.Selectable(label))
                {
                    Vector2 graphPos = ScreenToCanvas(ImGui.GetMousePos(), _lastCanvasMin);
                    CreateNodeFromType(label, graphPos);
                }

                if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
                {
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(label);
                    fixed (byte* ptr = bytes)
                    {
                        ImGui.SetDragDropPayload("NODE_TYPE", (nint)ptr, (uint)bytes.Length, ImGuiCond.Once);
                    }
                    ImGui.Text(label);
                    ImGui.EndDragDropSource();
                }
            }

            ImGui.TreePop();
        }

        ImGui.EndChild();

        ImGui.Text("Material Preview");
        ImGui.Separator();
        ImGui.BeginChild("MaterialPreviewContainer", new Vector2(0f, previewContentHeight), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawPreviewArea();
        ImGui.EndChild();
    }

    private Vector2 _lastCanvasMin;
    private int? _dragNodeId;
    private Vector2 _dragStartMouse;
    private Vector2 _dragStartNodePos;

    private GraphDrawCache? _cache;

    private void DrawGraphArea()
    {
        var canvasSize = ImGui.GetContentRegionAvail();
        if (canvasSize.X < 50) canvasSize.X = 50;
        if (canvasSize.Y < 50) canvasSize.Y = 50;

        if (!ImGui.BeginChild("##MaterialGraphCanvas", canvasSize, ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.EndChild();
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var canvasMin = ImGui.GetCursorScreenPos();
        _lastCanvasMin = canvasMin;

        ImGui.InvisibleButton("##canvas", canvasSize, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool canvasHovered = ImGui.IsItemHovered();
        bool canvasActive = ImGui.IsItemActive();

        HandleCanvasPanZoom(canvasHovered, canvasActive);

        if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup("##CanvasContext");

        if (ImGui.BeginPopup("##CanvasContext"))
        {
            Vector2 mouseCanvas = ScreenToCanvas(ImGui.GetMousePos(), canvasMin);
            AddNodeMenu(mouseCanvas, useMouseAsPosition: false);
            ImGui.EndPopup();
        }

        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload("NODE_TYPE");
            if (payload.NativePtr != null && payload.Data != IntPtr.Zero && payload.DataSize > 0)
            {
                byte[] bytes = new byte[payload.DataSize];
                System.Runtime.InteropServices.Marshal.Copy(payload.Data, bytes, 0, bytes.Length);
                string label = System.Text.Encoding.UTF8.GetString(bytes);
                Vector2 mouseCanvas = ScreenToCanvas(ImGui.GetMousePos(), canvasMin);
                CreateNodeFromType(label, mouseCanvas);
            }
            ImGui.EndDragDropTarget();
        }

        DrawGrid(drawList, canvasMin, canvasSize);

        _cache = BuildGraphDrawCache(canvasMin);
        UpdateHoveredPin();
        HandleNodeDragging(_cache, canvasMin);

        DrawConnections(drawList);
        DrawNodes(drawList, canvasMin);
        DrawPendingLink(drawList);

        ImGui.EndChild();
    }

    private void UpdateHoveredPin()
    {
        if (_cache == null) return;
        
        _hoveredPinInfo = null;
        Vector2 mousePos = ImGui.GetMousePos();
        float pinRadius = 6.0f * _canvasZoom;
        float hitRadius = pinRadius + 4f;

        foreach (var state in _cache.NodeStates)
        {
            for (int i = 0; i < state.Node.InputPins.Count; i++)
            {
                if (_cache.PinCenters.TryGetValue((state.Node.Id, false, i), out var center))
                {
                    if (Vector2.Distance(mousePos, center) < hitRadius)
                    {
                        _hoveredPinInfo = (state.Node.Id, false, i);
                        return;
                    }
                }
            }

            for (int i = 0; i < state.Node.OutputPins.Count; i++)
            {
                if (_cache.PinCenters.TryGetValue((state.Node.Id, true, i), out var center))
                {
                    if (Vector2.Distance(mousePos, center) < hitRadius)
                    {
                        _hoveredPinInfo = (state.Node.Id, true, i);
                        return;
                    }
                }
            }
        }
    }

    private GraphDrawCache BuildGraphDrawCache(Vector2 canvasMin)
    {
        var cache = new GraphDrawCache();
        foreach (var node in _nodes)
        {
            Vector2 nodePos = CanvasToScreen(node.Position, canvasMin);
            Vector2 nodeSize = node.Size * _canvasZoom;
            float minNodeWidth = 220f * _canvasZoom;
            if (nodeSize.X < minNodeWidth)
                nodeSize.X = minNodeWidth;

            float dynamicColumnRatio = nodeSize.X < 360f * _canvasZoom ? 0.53f : 0.58f;

            Vector2 nodeMin = nodePos;
            Vector2 nodeMax = nodePos + nodeSize;

            Vector2 titleSize = ImGui.CalcTextSize(node.Title ?? string.Empty);
            Vector2 subtitleSize = node.Subtitle != null ? ImGui.CalcTextSize(node.Subtitle) : Vector2.Zero;
            float headerNeeded = 6f * _canvasZoom + titleSize.Y + (subtitleSize.Y > 0 ? 4f * _canvasZoom + subtitleSize.Y : 0f);
            float headerHeight = System.MathF.Max(30f * _canvasZoom, headerNeeded);
            float bodyTop = nodeMin.Y + headerHeight + 2f * _canvasZoom;
            float bodyBottom = nodeMax.Y - 4.5f * _canvasZoom;
            float bodyHeight = System.MathF.Max(bodyBottom - bodyTop, 12f * _canvasZoom);

            float pinOffset = 8f * _canvasZoom;
            float pinRowHeight = 24f * _canvasZoom;
            float pinRowSpacing = 4f * _canvasZoom;
            float pinTopPadding = 2f * _canvasZoom;
            float pinBottomPadding = 8f * _canvasZoom;
            int maxPins = System.Math.Max(node.InputPins.Count, node.OutputPins.Count);
            float requiredBody = maxPins > 0
                ? pinTopPadding + maxPins * pinRowHeight + (maxPins - 1) * pinRowSpacing + pinBottomPadding
                : pinTopPadding + pinBottomPadding;

            bodyHeight = System.MathF.Max(requiredBody, 0f);
            bodyBottom = bodyTop + bodyHeight;
            nodeSize.Y = bodyBottom - nodeMin.Y + 4.5f * _canvasZoom;
            nodeMax = nodeMin + nodeSize;

            bool hasInputs = node.InputPins.Count > 0;
            bool hasOutputs = node.OutputPins.Count > 0;
            float columnSplit;
            float tightMargin = 6f * _canvasZoom;
            if (hasInputs && hasOutputs)
                columnSplit = nodeMin.X + nodeSize.X * dynamicColumnRatio;
            else if (hasInputs)
                columnSplit = nodeMax.X - tightMargin;
            else
                columnSplit = nodeMin.X + tightMargin;

            node.Size = nodeSize / _canvasZoom;

            float startY = bodyTop + pinTopPadding + pinRowHeight * 0.5f;

            for (int i = 0; i < node.InputPins.Count; i++)
            {
                float pinY = startY + i * (pinRowHeight + pinRowSpacing);
                Vector2 pinCenter = new Vector2(nodeMin.X - pinOffset * 0.5f, pinY);
                cache.PinCenters[(node.Id, false, i)] = pinCenter;
            }

            for (int i = 0; i < node.OutputPins.Count; i++)
            {
                float pinY = startY + i * (pinRowHeight + pinRowSpacing);
                Vector2 pinCenter = new Vector2(nodeMax.X + pinOffset * 0.5f, pinY);
                cache.PinCenters[(node.Id, true, i)] = pinCenter;
            }

            cache.NodeStates.Add(new NodeDrawState(node, nodeMin, nodeMax, headerHeight));
        }
        return cache;
    }

    private void HandleNodeDragging(GraphDrawCache cache, Vector2 canvasMin)
    {
        var io = ImGui.GetIO();

        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && _pendingLink == null && _hoveredPinInfo == null)
        {
            for (int i = cache.NodeStates.Count - 1; i >= 0; --i)
            {
                var state = cache.NodeStates[i];
                if (ContainsPoint(state.Min, state.Max, io.MousePos))
                {
                    _dragNodeId = state.Node.Id;
                    _dragStartMouse = io.MousePos;
                    _dragStartNodePos = state.Node.Position;
                    _selectedNodeId = state.Node.Id;
                    MoveNodeToTop(state.Node.Id);
                    break;
                }
            }
        }

        if (_dragNodeId.HasValue && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var node = _nodes.Find(n => n.Id == _dragNodeId.Value);
            if (node != null)
            {
                Vector2 delta = (io.MousePos - _dragStartMouse) / _canvasZoom;
                node.Position = _dragStartNodePos + delta;
            }
        }

        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            _dragNodeId = null;
        }
    }

    private static bool ContainsPoint(Vector2 min, Vector2 max, Vector2 point)
    {
        return point.X >= min.X && point.X <= max.X && point.Y >= min.Y && point.Y <= max.Y;
    }

    private void MoveNodeToTop(int nodeId)
    {
        int index = _nodes.FindIndex(n => n.Id == nodeId);
        if (index >= 0 && index != _nodes.Count - 1)
        {
            var node = _nodes[index];
            _nodes.RemoveAt(index);
            _nodes.Add(node);
        }
    }

    private class GraphDrawCache
    {
        public List<NodeDrawState> NodeStates = new();
        public Dictionary<(int nodeId, bool isOutput, int index), Vector2> PinCenters = new();
    }

    private class NodeDrawState
    {
        public GraphNode Node;
        public Vector2 Min;
        public Vector2 Max;
        public float HeaderHeight;

        public NodeDrawState(GraphNode node, Vector2 min, Vector2 max, float headerHeight)
        {
            Node = node;
            Min = min;
            Max = max;
            HeaderHeight = headerHeight;
        }
    }

    private void DrawInspectorColumn()
    {
        ImGui.TextDisabled("Inspector");
        ImGui.Separator();
        var selectedNode = _selectedNodeId.HasValue ? _nodes.Find(n => n.Id == _selectedNodeId.Value) : null;
        if (selectedNode == null)
        {
            ImGui.TextDisabled("Select a node to edit its inputs");
            return;
        }

        ImGui.Text(selectedNode.Title);
        if (!string.IsNullOrWhiteSpace(selectedNode.Subtitle))
            ImGui.TextDisabled(selectedNode.Subtitle);
        ImGui.Separator();
        selectedNode.DrawInspector(_connections);
    }

    private void AddNodeMenu(Vector2 position, bool useMouseAsPosition)
    {
        Vector2 pos = position;
        if (useMouseAsPosition)
            pos = Vector2.Zero;

        if (ImGui.MenuItem("TexCoord")) AddNode(new TexCoordNode(NextId(), pos));
        if (ImGui.MenuItem("Texture Sample")) AddNode(new TextureSampleNode(NextId(), pos));
        if (ImGui.MenuItem("Vector 3")) AddNode(new Vector3Node(NextId(), pos));
        if (ImGui.MenuItem("Vector 4")) AddNode(new Vector4Node(NextId(), pos));
        if (ImGui.MenuItem("Scalar Parameter")) AddNode(new ScalarParameterNode(NextId(), pos));
        if (ImGui.MenuItem("Multiply")) AddNode(new MultiplyNode(NextId(), pos));
        if (ImGui.MenuItem("Add")) AddNode(new AddNode(NextId(), pos));
        if (ImGui.MenuItem("Subtract")) AddNode(new SubtractNode(NextId(), pos));
        if (ImGui.MenuItem("Divide")) AddNode(new DivideNode(NextId(), pos));
        if (ImGui.MenuItem("Lerp")) AddNode(new LerpNode(NextId(), pos));
        if (ImGui.MenuItem("Power")) AddNode(new PowerNode(NextId(), pos));
        if (ImGui.MenuItem("Max")) AddNode(new MaxNode(NextId(), pos));
        if (ImGui.MenuItem("Min")) AddNode(new MinNode(NextId(), pos));
        if (ImGui.MenuItem("Abs")) AddNode(new AbsNode(NextId(), pos));
        if (ImGui.MenuItem("Floor")) AddNode(new FloorNode(NextId(), pos));
        if (ImGui.MenuItem("Ceil")) AddNode(new CeilNode(NextId(), pos));
        if (ImGui.MenuItem("Frac")) AddNode(new FracNode(NextId(), pos));
        if (ImGui.MenuItem("Sin")) AddNode(new SinNode(NextId(), pos));
        if (ImGui.MenuItem("Cos")) AddNode(new CosNode(NextId(), pos));
        if (ImGui.MenuItem("Mask")) AddNode(new MaskNode(NextId(), pos));
        if (ImGui.MenuItem("Clamp")) AddNode(new ClampNode(NextId(), pos));
        if (ImGui.MenuItem("Time")) AddNode(new TimeNode(NextId(), pos));
        if (ImGui.MenuItem("Delta Time")) AddNode(new DeltaTimeNode(NextId(), pos));
        if (ImGui.MenuItem("Panner")) AddNode(new PannerNode(NextId(), pos));
        if (ImGui.MenuItem("Hue Shift")) AddNode(new HueShiftNode(NextId(), pos));
        if (ImGui.MenuItem("Rotator")) AddNode(new RotatorNode(NextId(), pos));
        if (ImGui.MenuItem("To Vector 3")) AddNode(new ToVector3Node(NextId(), pos));
        if (ImGui.MenuItem("To Vector 4")) AddNode(new ToVector4Node(NextId(), pos));
        if (ImGui.MenuItem("From Vector 3")) AddNode(new FromVector3Node(NextId(), pos));
        if (ImGui.MenuItem("From Vector 4")) AddNode(new FromVector4Node(NextId(), pos));
        if (ImGui.MenuItem("To Scalar")) AddNode(new ToScalarNode(NextId(), pos));
        if (ImGui.MenuItem("To Vector 2")) AddNode(new ToVector2Node(NextId(), pos));
        if (ImGui.MenuItem("Material Output")) AddNode(new MaterialOutputNode(NextId(), pos));
    }

    private void CreateNodeFromType(string label, Vector2 position)
    {
        label = label.Trim();
        if (label.EndsWith("\0", StringComparison.Ordinal))
            label = label.TrimEnd('\0');

        switch (label)
        {
            case "Texture Sample": AddNode(new TextureSampleNode(NextId(), position)); break;
            case "Vector 3": AddNode(new Vector3Node(NextId(), position)); break;
            case "Vector 4": AddNode(new Vector4Node(NextId(), position)); break;
            case "Scalar Parameter": AddNode(new ScalarParameterNode(NextId(), position)); break;
            case "TexCoord": AddNode(new TexCoordNode(NextId(), position)); break;
            case "Multiply": AddNode(new MultiplyNode(NextId(), position)); break;
            case "Add": AddNode(new AddNode(NextId(), position)); break;
            case "Subtract": AddNode(new SubtractNode(NextId(), position)); break;
            case "Divide": AddNode(new DivideNode(NextId(), position)); break;
            case "Lerp": AddNode(new LerpNode(NextId(), position)); break;
            case "Power": AddNode(new PowerNode(NextId(), position)); break;
            case "Max": AddNode(new MaxNode(NextId(), position)); break;
            case "Min": AddNode(new MinNode(NextId(), position)); break;
            case "Abs": AddNode(new AbsNode(NextId(), position)); break;
            case "Floor": AddNode(new FloorNode(NextId(), position)); break;
            case "Ceil": AddNode(new CeilNode(NextId(), position)); break;
            case "Frac": AddNode(new FracNode(NextId(), position)); break;
            case "Sin": AddNode(new SinNode(NextId(), position)); break;
            case "Cos": AddNode(new CosNode(NextId(), position)); break;
            case "Mask": AddNode(new MaskNode(NextId(), position)); break;
            case "Clamp": AddNode(new ClampNode(NextId(), position)); break;
            case "Time": AddNode(new TimeNode(NextId(), position)); break;
            case "Delta Time": AddNode(new DeltaTimeNode(NextId(), position)); break;
            case "Panner": AddNode(new PannerNode(NextId(), position)); break;
            case "Hue Shift": AddNode(new HueShiftNode(NextId(), position)); break;
            case "Rotator": AddNode(new RotatorNode(NextId(), position)); break;
            case "To Vector 3": AddNode(new ToVector3Node(NextId(), position)); break;
            case "To Vector 4": AddNode(new ToVector4Node(NextId(), position)); break;
            case "From Vector 3": AddNode(new FromVector3Node(NextId(), position)); break;
            case "From Vector 4": AddNode(new FromVector4Node(NextId(), position)); break;
            case "To Scalar": AddNode(new ToScalarNode(NextId(), position)); break;
            case "To Vector 2": AddNode(new ToVector2Node(NextId(), position)); break;
            case "Material Output": AddNode(new MaterialOutputNode(NextId(), position)); break;
        }
    }

    private void InitializeDemoGraph()
    {
        _nodes.Clear();
        _connections.Clear();
        _selectedNodeId = null;
        _selectedConnectionIndex = null;
        _hoveredConnectionIndex = null;
        _pendingLink = null;

        var materialOutput = new MaterialOutputNode(NextId(), new Vector2(680, 220));
        AddNode(materialOutput);

        var texCoord = new TexCoordNode(NextId(), new Vector2(120, 140));
        AddNode(texCoord);

        var textureSample = new TextureSampleNode(NextId(), new Vector2(320, 180));
        AddNode(textureSample);

        var tint = new Vector4Node(NextId(), new Vector2(120, 360));
        AddNode(tint);

        TryAddConnection(texCoord.Id, 0, textureSample.Id, 0);

        TryAddConnection(tint.Id, 0, textureSample.Id, 1);

        TryAddConnection(textureSample.Id, 0, materialOutput.Id, 0);
    }

    public MaterialData? EvaluateMaterial()
    {
        var output = _nodes.OfType<MaterialOutputNode>().FirstOrDefault();
        if (output == null)
            return null;

        var ctx = new NodeEvaluationContext();
        ctx.Cache.Clear();
        ctx.GetInputValueFunc = (nodeId, inputIndex, expectedType) =>
        {
            var conn = _connections.FirstOrDefault(c => c.InputNodeId == nodeId && c.InputIndex == inputIndex);
            if (conn == null)
                return null;

            var srcNode = _nodes.FirstOrDefault(n => n.Id == conn.OutputNodeId);
            if (srcNode == null)
                return null;

            var dstNode = _nodes.FirstOrDefault(n => n.Id == nodeId);
            if (dstNode == null)
                return null;

            if (conn.OutputIndex < 0 || conn.OutputIndex >= srcNode.OutputPins.Count)
                return null;
            if (conn.InputIndex < 0 || conn.InputIndex >= dstNode.InputPins.Count)
                return null;

            var key = (srcNode.Id, conn.OutputIndex);
            if (ctx.Cache.TryGetValue(key, out var cached))
                return NodeValueTypeSystem.ConvertValue(cached, srcNode.OutputPins[conn.OutputIndex].Kind, dstNode.InputPins[conn.InputIndex].Kind);

            object? val = srcNode.EvaluateOutput(conn.OutputIndex, ctx);
            if (val != null)
                ctx.Cache[key] = val;

            return NodeValueTypeSystem.ConvertValue(val, srcNode.OutputPins[conn.OutputIndex].Kind, dstNode.InputPins[conn.InputIndex].Kind);
        };

        static bool TryGetValue<T>(NodeEvaluationContext ctx, int nodeId, int inputIndex, out T value)
        {
            object? obj = ctx.GetInputValueFunc(nodeId, inputIndex, typeof(T));
            if (obj is T t)
            {
                value = t;
                return true;
            }

            value = default!;
            return false;
        }

        var data = new MaterialData();

        if (output.InputPins.Count > 0)
        {
            var baseColorConn = _connections.FirstOrDefault(c => c.InputNodeId == output.Id && c.InputIndex == 0);
            if (baseColorConn != null)
            {
                var src = _nodes.FirstOrDefault(n => n.Id == baseColorConn.OutputNodeId);
                if (src is TextureSampleNode tex)
                {
                    if (!string.IsNullOrEmpty(tex.TexturePath))
                        data.DiffuseMapPath = tex.TexturePath;

                    if (TryGetValue<Engine.Math.Vector4>(ctx, tex.Id, 1, out var mul))
                        data.DiffuseColor = mul;
                }
            }

            if (TryGetValue<Engine.Math.Vector4>(ctx, output.Id, 0, out var baseColor))
                data.DiffuseColor = baseColor;
        }

        if (output.InputPins.Count > 1)
        {
            if (TryGetValue<float>(ctx, output.Id, 1, out var metallic))
                data.Metallic = global::System.Math.Clamp(metallic, 0f, 1f);
        }

        if (output.InputPins.Count > 2)
        {
            if (TryGetValue<float>(ctx, output.Id, 2, out var spec))
                data.Specular = global::System.Math.Clamp(spec, 0f, 1f);
        }

        if (output.InputPins.Count > 3)
        {
            if (TryGetValue<float>(ctx, output.Id, 3, out var rough))
                data.Roughness = global::System.Math.Clamp(rough, 0f, 1f);
        }

        if (output.InputPins.Count > 6)
        {
            if (TryGetValue<Engine.Math.Vector4>(ctx, output.Id, 6, out var emission))
                data.EmissionColor = emission;
        }

        return data;
    }

    private void HandleCanvasPanZoom(bool hovered, bool active)
    {
        if (hovered)
        {
            float wheel = ImGui.GetIO().MouseWheel;
            if (System.Math.Abs(wheel) > 0.0001f)
            {
                float zoom = _canvasZoom;
                zoom *= (float)System.Math.Pow(1.1, wheel);
                _canvasZoom = System.Math.Clamp(zoom, 0.25f, 2.5f);
            }
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            _isPanning = true;
            _panStartMouse = ImGui.GetMousePos();
            _panStartPan = _canvasPan;
        }

        if (_isPanning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                Vector2 delta = ImGui.GetMousePos() - _panStartMouse;
                _canvasPan = _panStartPan + delta;
            }
            else
            {
                _isPanning = false;
            }
        }
    }

    private void DrawGrid(ImDrawListPtr drawList, Vector2 canvasMin, Vector2 canvasSize)
    {
        uint colMinor = ImGui.GetColorU32(new Vector4(0.2f, 0.2f, 0.2f, 0.35f));
        uint colMajor = ImGui.GetColorU32(new Vector4(0.25f, 0.25f, 0.25f, 0.55f));

        float minor = 32.0f * _canvasZoom;
        float major = minor * 4.0f;

        if (minor < 8f) minor = 8f;

        Vector2 origin = canvasMin + _canvasPan;

        for (float x = Mod(origin.X, minor); x < canvasSize.X; x += minor)
            drawList.AddLine(new Vector2(canvasMin.X + x, canvasMin.Y), new Vector2(canvasMin.X + x, canvasMin.Y + canvasSize.Y), colMinor);
        for (float y = Mod(origin.Y, minor); y < canvasSize.Y; y += minor)
            drawList.AddLine(new Vector2(canvasMin.X, canvasMin.Y + y), new Vector2(canvasMin.X + canvasSize.X, canvasMin.Y + y), colMinor);

        for (float x = Mod(origin.X, major); x < canvasSize.X; x += major)
            drawList.AddLine(new Vector2(canvasMin.X + x, canvasMin.Y), new Vector2(canvasMin.X + x, canvasMin.Y + canvasSize.Y), colMajor);
        for (float y = Mod(origin.Y, major); y < canvasSize.Y; y += major)
            drawList.AddLine(new Vector2(canvasMin.X, canvasMin.Y + y), new Vector2(canvasMin.X + canvasSize.X, canvasMin.Y + y), colMajor);
    }

    private static float Mod(float a, float b)
    {
        float r = a % b;
        if (r < 0f) r += b;
        return r;
    }

    private Vector2 CanvasToScreen(Vector2 canvasPos, Vector2 canvasMin)
    {
        return canvasMin + _canvasPan + canvasPos * _canvasZoom;
    }

    private Vector2 ScreenToCanvas(Vector2 screenPos, Vector2 canvasMin)
    {
        return (screenPos - canvasMin - _canvasPan) / _canvasZoom;
    }

    private void CachePinPositions(Vector2 canvasMin)
    {
        for (int n = 0; n < _nodes.Count; n++)
        {
            var node = _nodes[n];
            Vector2 nodePos = CanvasToScreen(node.Position, canvasMin);
            Vector2 nodeSize = node.Size * _canvasZoom;
            float pinRadius = 6.0f;

            int inputCount = node.InputPins.Count;
            int outputCount = node.OutputPins.Count;
            float headerHeight = 26.0f * _canvasZoom;
            float contentStartY = nodePos.Y + headerHeight + 8.0f * _canvasZoom;
            float contentHeight = System.Math.Max(nodeSize.Y - headerHeight - 16.0f * _canvasZoom, 1.0f);

            for (int i = 0; i < inputCount; i++)
            {
                float t = inputCount == 1 ? 0.5f : (float)i / (inputCount - 1);
                float y = contentStartY + t * contentHeight;
                _pinScreenPositions[(node.Id, false, i)] = new Vector2(nodePos.X + pinRadius + 2.0f, y);
            }

            for (int i = 0; i < outputCount; i++)
            {
                float t = outputCount == 1 ? 0.5f : (float)i / (outputCount - 1);
                float y = contentStartY + t * contentHeight;
                _pinScreenPositions[(node.Id, true, i)] = new Vector2(nodePos.X + nodeSize.X - pinRadius - 2.0f, y);
            }
        }
    }

    private void DrawConnections(ImDrawListPtr drawList)
    {
        if (_cache == null) return;
        
        _hoveredConnectionIndex = null;
        Vector2 mouse = ImGui.GetMousePos();
        for (int i = 0; i < _connections.Count; i++)
        {
            var c = _connections[i];
            if (!_cache.PinCenters.TryGetValue((c.OutputNodeId, true, c.OutputIndex), out var p1))
                continue;
            if (!_cache.PinCenters.TryGetValue((c.InputNodeId, false, c.InputIndex), out var p2))
                continue;

            uint col = ImGui.GetColorU32(c.Color);
            float thickness = 3.0f;
            if (IsPointNearBezier(mouse, p1, p2, 8.0f))
                _hoveredConnectionIndex = i;

            if (_selectedConnectionIndex == i)
                thickness = 5.0f;
            else if (_hoveredConnectionIndex == i)
                thickness = 4.0f;

            DrawBezier(drawList, p1, p2, col, thickness);
        }

        if (_hoveredConnectionIndex.HasValue && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _selectedConnectionIndex = _hoveredConnectionIndex;
    }

    private static bool IsPointNearBezier(Vector2 p, Vector2 a, Vector2 b, float threshold)
    {
        float dx = global::System.Math.Abs(b.X - a.X);
        Vector2 cp1 = new Vector2(a.X + dx * 0.5f, a.Y);
        Vector2 cp2 = new Vector2(b.X - dx * 0.5f, b.Y);

        float thr2 = threshold * threshold;
        Vector2 prev = a;
        for (int i = 1; i <= 20; i++)
        {
            float t = i / 20f;
            Vector2 pt = BezierPoint(a, cp1, cp2, b, t);
            if (DistancePointToSegmentSquared(p, prev, pt) <= thr2)
                return true;
            prev = pt;
        }
        return false;
    }

    private static Vector2 BezierPoint(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1f - t;
        float tt = t * t;
        float uu = u * u;
        float uuu = uu * u;
        float ttt = tt * t;
        return uuu * p0 + 3f * uu * t * p1 + 3f * u * tt * p2 + ttt * p3;
    }

    private static float DistancePointToSegmentSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float abLen2 = ab.LengthSquared();
        if (abLen2 < 0.000001f)
            return (p - a).LengthSquared();
        float t = Vector2.Dot(p - a, ab) / abLen2;
        t = global::System.Math.Clamp(t, 0f, 1f);
        Vector2 proj = a + ab * t;
        return (p - proj).LengthSquared();
    }

    private void HandleKeyboardInput()
    {
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive())
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Delete))
            {
                if (_selectedConnectionIndex.HasValue)
                {
                    int idx = _selectedConnectionIndex.Value;
                    if (idx >= 0 && idx < _connections.Count)
                        _connections.RemoveAt(idx);
                    _selectedConnectionIndex = null;
                }
                else if (_selectedNodeId.HasValue)
                {
                    DeleteSelectedNode();
                }
            }
        }
    }

    private void DeleteSelectedNode()
    {
        if (!_selectedNodeId.HasValue)
            return;

        int nodeId = _selectedNodeId.Value;
        for (int i = _connections.Count - 1; i >= 0; i--)
        {
            var c = _connections[i];
            if (c.OutputNodeId == nodeId || c.InputNodeId == nodeId)
                _connections.RemoveAt(i);
        }
        _nodes.RemoveAll(n => n.Id == nodeId);
        _selectedNodeId = null;
        _dragNodeId = null;
    }

    private void DrawPendingLink(ImDrawListPtr drawList)
    {
        if (_pendingLink == null || _cache == null)
            return;

        var (nodeId, outputIndex) = _pendingLink.Value;
        if (!_cache.PinCenters.TryGetValue((nodeId, true, outputIndex), out var p1))
            return;

        Vector2 p2 = ImGui.GetMousePos();
        
        var outNode = _nodes.Find(n => n.Id == nodeId);
        Vector4 lineColor = outNode != null && outputIndex < outNode.OutputPins.Count 
            ? ValueKindColor(outNode.OutputPins[outputIndex].Kind) 
            : new Vector4(1f, 1f, 1f, 0.7f);
        
        uint col = ImGui.GetColorU32(lineColor);
        uint glowCol = ImGui.GetColorU32(new Vector4(lineColor.X, lineColor.Y, lineColor.Z, lineColor.W * 0.35f));
        
        DrawBezier(drawList, p1, p2, glowCol, 5f);
        DrawBezier(drawList, p1, p2, col, 2.5f);
    }

    private static void DrawBezier(ImDrawListPtr drawList, Vector2 p1, Vector2 p2, uint color, float thickness)
    {
        float dx = System.Math.Abs(p2.X - p1.X);
        Vector2 cp1 = new Vector2(p1.X + dx * 0.5f, p1.Y);
        Vector2 cp2 = new Vector2(p2.X - dx * 0.5f, p2.Y);
        drawList.AddBezierCubic(p1, cp1, cp2, p2, color, thickness);
    }

    private (int nodeId, bool isOutput, int pinIndex)? _hoveredPinInfo;

    private void DrawNodes(ImDrawListPtr drawList, Vector2 canvasMin)
    {
        if (_cache == null) return;

        _hoveredPinInfo = null;
        var io = ImGui.GetIO();
        Vector2 mousePos = io.MousePos;
        float pinRadius = 6.0f * _canvasZoom;

        foreach (var state in _cache.NodeStates)
        {
            Vector2 min = state.Min;
            Vector2 max = state.Max;
            float rounding = 10f * _canvasZoom;
            Vector2 shadowOffset = new Vector2(8f, 10f) * _canvasZoom * 0.25f;

            uint shadowColor = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f));
            drawList.AddRectFilled(min + shadowOffset, max + shadowOffset, shadowColor, rounding + 4f);

            Vector4 bodyColor = new Vector4(0.11f, 0.11f, 0.11f, 0.95f);
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(bodyColor), rounding);
            drawList.AddRectFilled(min, new Vector2(max.X, min.Y + state.HeaderHeight), ImGui.GetColorU32(state.Node.HeaderColor), rounding, ImDrawFlags.RoundCornersTop);

            bool isSelected = _selectedNodeId == state.Node.Id;
            bool hovered = ContainsPoint(min, max, mousePos);
            uint borderColor = ImGui.GetColorU32(isSelected ? new Vector4(0.95f, 0.8f, 0.3f, 1f) : hovered ? new Vector4(0.5f, 0.5f, 0.5f, 1f) : new Vector4(0.28f, 0.28f, 0.28f, 1f));
            float borderThickness = isSelected ? 2.4f * _canvasZoom : 1.2f * _canvasZoom;
            drawList.AddRect(min, max, borderColor, rounding, ImDrawFlags.None, borderThickness);

            float fontScale = System.MathF.Round(_canvasZoom * 20f) / 20f;
            ImGui.SetWindowFontScale(fontScale);
            drawList.AddText(min + new Vector2(14f * _canvasZoom, 8f * _canvasZoom), ImGui.GetColorU32(new Vector4(1, 1, 1, 1)), state.Node.Title);

            if (!string.IsNullOrEmpty(state.Node.Subtitle))
            {
                drawList.AddText(min + new Vector2(14f * _canvasZoom, state.HeaderHeight - 16f * _canvasZoom), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.6f)), state.Node.Subtitle);
            }
            ImGui.SetWindowFontScale(1.0f);

            DrawNodePins(drawList, state, pinRadius, mousePos);
        }

        if (_hoveredPinInfo.HasValue)
        {
            var (nodeId, isOutput, pinIndex) = _hoveredPinInfo.Value;
            
            if (isOutput && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _pendingLink = (nodeId, pinIndex);
            }
            
            if (_pendingLink.HasValue && !isOutput && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                if (_pendingLink.Value.nodeId != nodeId)
                {
                    TryAddConnection(_pendingLink.Value.nodeId, _pendingLink.Value.outputIndex, nodeId, pinIndex);
                }
                _pendingLink = null;
            }
        }

        if (_pendingLink.HasValue && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !_hoveredPinInfo.HasValue)
        {
            _pendingLink = null;
        }
    }

    private void DrawNodePins(ImDrawListPtr drawList, NodeDrawState state, float pinRadius, Vector2 mousePos)
    {
        float rowHalf = 12f * _canvasZoom;
        float leftPadding = 12f * _canvasZoom;
        float rightPadding = 12f * _canvasZoom;
        float stubThickness = 2f * _canvasZoom;

        for (int i = 0; i < state.Node.InputPins.Count; i++)
        {
            if (!_cache.PinCenters.TryGetValue((state.Node.Id, false, i), out var center))
                continue;

            Vector4 pinColor = ValueKindColor(state.Node.InputPins[i].Kind);
            bool hovered = Vector2.Distance(mousePos, center) < pinRadius + 4f;
            float radius = hovered ? pinRadius * 1.25f : pinRadius;
            uint color = ImGui.GetColorU32(pinColor);

            Vector2 rowMin = new Vector2(state.Min.X + leftPadding, center.Y - rowHalf);
            Vector2 rowMax = new Vector2(state.Min.X + state.Node.Size.X * 0.53f - rightPadding, center.Y + rowHalf);
            if (rowMax.X <= rowMin.X) rowMax.X = rowMin.X + 12f * _canvasZoom;
            
            drawList.AddRectFilled(rowMin, rowMax, ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.08f, 0.6f)), 5f * _canvasZoom);
            drawList.AddRect(rowMin, rowMax, ImGui.GetColorU32(new Vector4(0.2f, 0.2f, 0.2f, 0.5f)), 5f * _canvasZoom, ImDrawFlags.None, 1f * _canvasZoom);

            Vector2 stubMin = new Vector2(center.X, center.Y - stubThickness);
            Vector2 stubMax = new Vector2(rowMin.X, center.Y + stubThickness);
            drawList.AddRectFilled(stubMin, stubMax, color);

            drawList.AddCircleFilled(center, radius, color);
            if (hovered)
                drawList.AddCircle(center, radius + 2f, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.8f)), 16, 1.3f);

            if (hovered)
                _hoveredPinInfo = (state.Node.Id, false, i);

            ImGui.SetCursorScreenPos(center - new Vector2(radius + 2f, radius + 2f));
            ImGui.InvisibleButton($"##in_{state.Node.Id}_{i}", new Vector2((radius + 2f) * 2, (radius + 2f) * 2));

            float fontScale = System.MathF.Round(_canvasZoom * 10f) / 10f;
            ImGui.SetWindowFontScale(fontScale);
            Vector2 textSize = ImGui.CalcTextSize(state.Node.InputPins[i].Label);
            Vector2 textPos = new Vector2(rowMin.X + 8f * _canvasZoom, center.Y - textSize.Y * 0.5f);
            drawList.AddText(textPos, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.8f)), state.Node.InputPins[i].Label);
            ImGui.SetWindowFontScale(1.0f);
        }

        for (int i = 0; i < state.Node.OutputPins.Count; i++)
        {
            if (!_cache.PinCenters.TryGetValue((state.Node.Id, true, i), out var center))
                continue;

            Vector4 pinColor = ValueKindColor(state.Node.OutputPins[i].Kind);
            bool hovered = Vector2.Distance(mousePos, center) < pinRadius + 4f;
            float radius = hovered ? pinRadius * 1.25f : pinRadius;
            uint color = ImGui.GetColorU32(pinColor);

            float columnSplit = state.Min.X + state.Node.Size.X * 0.53f - rightPadding;
            Vector2 rowMin = new Vector2(columnSplit + rightPadding, center.Y - rowHalf);
            Vector2 rowMax = new Vector2(state.Max.X - leftPadding, center.Y + rowHalf);
            if (rowMax.X <= rowMin.X) rowMax.X = rowMin.X + 12f * _canvasZoom;

            drawList.AddRectFilled(rowMin, rowMax, ImGui.GetColorU32(new Vector4(0.08f, 0.08f, 0.08f, 0.6f)), 5f * _canvasZoom);
            drawList.AddRect(rowMin, rowMax, ImGui.GetColorU32(new Vector4(0.2f, 0.2f, 0.2f, 0.5f)), 5f * _canvasZoom, ImDrawFlags.None, 1f * _canvasZoom);

            Vector2 stubMin = new Vector2(rowMax.X, center.Y - stubThickness);
            Vector2 stubMax = new Vector2(center.X, center.Y + stubThickness);
            drawList.AddRectFilled(stubMin, stubMax, color);

            drawList.AddCircleFilled(center, radius, color);
            if (hovered)
                drawList.AddCircle(center, radius + 2f, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.8f)), 16, 1.3f);

            if (hovered)
                _hoveredPinInfo = (state.Node.Id, true, i);

            ImGui.SetCursorScreenPos(center - new Vector2(radius + 2f, radius + 2f));
            ImGui.InvisibleButton($"##out_{state.Node.Id}_{i}", new Vector2((radius + 2f) * 2, (radius + 2f) * 2));

            float fontScale = System.MathF.Round(_canvasZoom * 10f) / 10f;
            ImGui.SetWindowFontScale(fontScale);
            Vector2 labelSize = ImGui.CalcTextSize(state.Node.OutputPins[i].Label);
            Vector2 textPos = new Vector2(rowMax.X - labelSize.X - 8f * _canvasZoom, center.Y - labelSize.Y * 0.5f);
            drawList.AddText(textPos, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.8f)), state.Node.OutputPins[i].Label);
            ImGui.SetWindowFontScale(1.0f);
        }
    }

    private bool TryAddConnection(int outNodeId, int outIndex, int inNodeId, int inIndex)
    {
        var outNode = _nodes.Find(n => n.Id == outNodeId);
        var inNode = _nodes.Find(n => n.Id == inNodeId);
        if (outNode == null || inNode == null)
            return false;

        if (outIndex < 0 || outIndex >= outNode.OutputPins.Count)
            return false;
        if (inIndex < 0 || inIndex >= inNode.InputPins.Count)
            return false;

        var outKind = outNode.OutputPins[outIndex].Kind;
        var inKind = inNode.InputPins[inIndex].Kind;
        if (!NodeValueTypeSystem.AreTypesCompatible(outKind, inKind))
            return false;

        RemoveConnectionsToInput(inNodeId, inIndex);

        Vector4 col = ValueKindColor(outKind);
        _connections.Add(new NodeConnection(outNodeId, outIndex, inNodeId, inIndex, col));
        return true;
    }

    private void RemoveConnectionsToInput(int inNodeId, int inIndex)
    {
        for (int i = _connections.Count - 1; i >= 0; i--)
        {
            var c = _connections[i];
            if (c.InputNodeId == inNodeId && c.InputIndex == inIndex)
                _connections.RemoveAt(i);
        }
    }

    private static Vector4 ValueKindColor(NodeValueKind kind)
    {
        return kind switch
        {
            NodeValueKind.Scalar => new Vector4(0.85f, 0.85f, 0.85f, 0.85f),
            NodeValueKind.UV => new Vector4(0.45f, 0.75f, 1.0f, 0.85f),
            NodeValueKind.Normal => new Vector4(0.4f, 0.8f, 0.55f, 0.85f),
            NodeValueKind.Vector => new Vector4(0.95f, 0.65f, 0.3f, 0.85f),
            NodeValueKind.Emission => new Vector4(1.0f, 0.55f, 0.2f, 0.85f),
            NodeValueKind.Color => new Vector4(0.95f, 0.35f, 0.35f, 0.85f),
            _ => new Vector4(0.8f, 0.8f, 0.8f, 0.85f)
        };
    }

    private void AddNode(GraphNode node)
    {
        if (node.Position == Vector2.Zero)
        {
            node.Position = new Vector2(50, 50);
        }

        _nodes.Add(node);
        _selectedNodeId ??= node.Id;
    }

    private int NextId() => _nextNodeId++;

    private void DrawPreviewArea()
    {
        ImGui.Text("Material Preview");
        ImGui.Separator();

        float previewWidth = SidebarWidth - 20;
        float previewHeight = 180;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        drawList.AddRectFilled(pos, pos + new Vector2(previewWidth, previewHeight), ImGui.GetColorU32(new Vector4(0.1f, 0.1f, 0.12f, 1f)), 4f);

        float checkerSize = 12f;
        for (int y = 0; y < (int)(previewHeight / checkerSize); y++)
        {
            for (int x = 0; x < (int)(previewWidth / checkerSize); x++)
            {
                bool isLight = (x + y) % 2 == 0;
                var checkPos = pos + new Vector2(x * checkerSize, y * checkerSize);
                drawList.AddRectFilled(checkPos, checkPos + new Vector2(checkerSize, checkerSize),
                    ImGui.GetColorU32(isLight ? new Vector4(0.18f, 0.18f, 0.2f, 1f) : new Vector4(0.12f, 0.12f, 0.14f, 1f)));
            }
        }

        MaterialData? materialData = EvaluateMaterial();
        if (materialData != null)
        {
            Vector4 baseColor = new Vector4(
                System.Math.Clamp(materialData.BaseColor.X, 0f, 1f),
                System.Math.Clamp(materialData.BaseColor.Y, 0f, 1f),
                System.Math.Clamp(materialData.BaseColor.Z, 0f, 1f),
                1f);

            float sphereRadius = System.Math.Min(previewWidth, previewHeight) * 0.28f;
            Vector2 sphereCenter = pos + new Vector2(previewWidth * 0.5f, previewHeight * 0.42f);

            for (int y = 0; y < (int)previewHeight; y++)
            {
                for (int x = 0; x < (int)previewWidth; x++)
                {
                    Vector2 pixelPos = pos + new Vector2(x, y);
                    Vector2 dir = pixelPos - sphereCenter;
                    float dist = dir.Length();

                    if (dist < sphereRadius)
                    {
                        float z = System.MathF.Sqrt(System.MathF.Max(0f, sphereRadius * sphereRadius - dist * dist));
                        Engine.Math.Vector3 normal = new Engine.Math.Vector3(dir.X / sphereRadius, dir.Y / sphereRadius, z / sphereRadius);

                        Engine.Math.Vector3 lightDir = new Engine.Math.Vector3(0.5f, -0.7f, 1f).Normalized();
                        float ndotl = System.MathF.Max(0f, Engine.Math.Vector3.Dot(normal, lightDir));

                        float ambient = 0.15f;
                        float metallic = System.Math.Clamp(materialData.Metallic, 0f, 1f);
                        float roughness = System.Math.Clamp(materialData.Roughness, 0f, 1f);
                        float specular = System.Math.Clamp(materialData.Specular, 0f, 1f);

                        Engine.Math.Vector3 baseColorVec = new Engine.Math.Vector3(baseColor.X, baseColor.Y, baseColor.Z);
                        Engine.Math.Vector3 albedo = baseColorVec * (1f - metallic);
                        float specIntensity = ndotl * specular * System.MathF.Pow(System.MathF.Max(0f, ndotl), (1f - roughness) * 128f);

                        Engine.Math.Vector3 finalColor = albedo * (ambient + ndotl * 0.85f) + new Engine.Math.Vector3(specIntensity);

                        Vector4 color = new Vector4(
                            System.Math.Clamp(finalColor.X, 0f, 1f),
                            System.Math.Clamp(finalColor.Y, 0f, 1f),
                            System.Math.Clamp(finalColor.Z, 0f, 1f),
                            1f);

                        drawList.AddRectFilled(pixelPos, pixelPos + new Vector2(1, 1), ImGui.GetColorU32(color));
                    }
                }
            }

            float propsY = pos.Y + previewHeight - 50;
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 8, propsY));
            ImGui.BeginGroup();
            ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(new Vector4(0.7f, 0.7f, 0.7f, 1f)));
            ImGui.Text($"Metallic: {materialData.Metallic:F2}");
            ImGui.Text($"Roughness: {materialData.Roughness:F2}");
            ImGui.Text($"Specular: {materialData.Specular:F2}");
            ImGui.PopStyleColor();
            ImGui.EndGroup();
        }

        ImGui.Dummy(new Vector2(previewWidth, previewHeight));
    }
}
