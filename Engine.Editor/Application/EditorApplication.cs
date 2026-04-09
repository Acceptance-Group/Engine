using System;
using Engine.Core;
using Engine.Graphics;
using Engine.Graphics.Rendering;
using Engine.Math;
using Engine.Physics;
using Engine.RHI;
using Engine.RHI.Vulkan;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Engine.Editor;

public sealed class EditorApplication : IDisposable
{
    private readonly IWindow _window;
    private InputAdapter? _input;
    private IRhiDevice? _device;
    private IVulkanRhiDevice? _vkDevice;
    private bool _initialized;

    private Camera? _editorCamera;
    private Transform? _editorCameraTransform;
    private FreeLookCameraController? _cameraController;
    private float _viewportTimeSeconds;

    public Scene? CurrentScene { get; private set; }
    public GameObject? SelectedObject { get; set; }

    private ImGuiController? _imgui;
    private ImGuiVulkanRenderer? _imguiRenderer;

    private VulkanViewportRenderer? _viewportRenderer;
    private nint _viewportTextureId;

    public System.Numerics.Vector2 ViewportContentSize { get; set; }

    internal Camera GetEditorCamera() => _editorCamera ?? throw new InvalidOperationException("Editor camera is not initialized.");
    internal Engine.Math.Matrix4 GetEditorViewProjection()
    {
        return _editorCamera?.ViewProjectionMatrix ?? Engine.Math.Matrix4.Identity;
    }

    private ViewportWindow? _viewportWindow;
    private MaterialEditorWindow? _materialEditorWindow;
    private SceneHierarchyWindow? _hierarchyWindow;
    private InspectorWindow? _inspectorWindow;
    private ConsoleWindow? _consoleWindow;
    private ProfilerWindow? _profilerWindow;
    private SettingsWindow? _settingsWindow;
    private FileBrowserWindow? _fileBrowserWindow;
    private bool _showDemoWindow;
    private bool _showViewport = true;
    private bool _showMaterial = true;
    private bool _showConsole = true;
    private bool _showHierarchy = true;
    private bool _showInspector = true;
    private bool _showProfiler = true;
    private bool _showSettings = true;
    private bool _firstLayoutFrame = true;

    private int _lastWindowWidth;
    private int _lastWindowHeight;

    public bool VSyncEnabled { get; set; } = false;
    public bool ShowPhysicsDebug { get; set; }
    public bool PhysicsSimulating { get; set; }
    private bool _lastVSyncEnabled = false;

    private enum PlayMode { Stopped, Playing, Paused }
    private PlayMode _playMode = PlayMode.Stopped;
    private readonly Dictionary<GameObject, (Math.Vector3 position, Math.Quaternion rotation)> _originalTransforms = new();

    public int ClusterMaxLightsPerCluster { get; set; } = 128;

    public ShadowSettings ShadowSettings { get; } = new();
    public RayTracingSettings RayTracingSettings { get; } = new();
    public GlobalIlluminationSettings GlobalIlluminationSettings { get; } = new();
    public AntiAliasingSettings AntiAliasingSettings { get; } = new();
    public PostProcessingSettings PostProcessingSettings { get; } = new();

    internal VulkanViewportRenderer? ViewportRenderer => _viewportRenderer;

    public PhysicsWorld? PhysicsWorld => CurrentScene?.PhysicsWorld as PhysicsWorld;

    public EditorApplication()
    {
        var opts = WindowOptions.DefaultVulkan;
        opts.Title = "Engine";
        opts.Size = new Silk.NET.Maths.Vector2D<int>(1920, 1080);
        opts.IsVisible = true;
        opts.WindowState = WindowState.Maximized;
        
        _window = Window.Create(opts);
        _window.Load += OnLoad;
        _window.Update += OnUpdate;
        _window.Closing += OnClosing;
        _window.FocusChanged += OnFocusChanged;

        Input.Initialize();
    }

    public void Run()
    {
        _window.Run();
    }

    private void OnLoad()
    {
    }

    private void OnUpdate(double deltaTime)
    {
        Input.Update();

        _viewportTimeSeconds += (float)deltaTime;

        if (_profilerWindow != null)
            _profilerWindow.EndFrame((float)deltaTime);

        if (_lastVSyncEnabled != VSyncEnabled)
        {
            _lastVSyncEnabled = VSyncEnabled;
            ApplyVSync();
        }

        if (!_initialized)
        {
            if (_window.VkSurface is null)
                throw new InvalidOperationException("Windowing platform doesn't support Vulkan.");

            _input = new InputAdapter(_window);

            // On macOS Retina, window size is in logical points but we need physical pixels
            // SDL on macOS reports logical size (e.g. 1470x828) but framebuffer is 2x larger
            int winWidth = _window.Size.X;
            int winHeight = _window.Size.Y;
            if (OperatingSystem.IsMacOS())
            {
                winWidth *= 2;
                winHeight *= 2;
            }

            _device = new VulkanRhiFactory().CreateVulkanDevice(
                _window.VkSurface,
                (uint)winWidth,
                (uint)winHeight,
                enableValidationLayers: true);
            _vkDevice = (IVulkanRhiDevice)_device;

            _imgui = new ImGuiController(winWidth, winHeight);
            _imguiRenderer = new ImGuiVulkanRenderer(_vkDevice.GetContext());
            _imguiRenderer.SetImGuiContext(_imgui.Context);

            _imgui.MakeCurrent();
            _imguiRenderer.EnsureInitialized();

            _viewportRenderer = new VulkanViewportRenderer(_vkDevice.GetContext());
            RayTracingSettings.HardwareAvailable = _vkDevice.RayTracingAvailable;

            _vkDevice.SetPreRenderCallback(frame =>
            {
                _imgui!.MakeCurrent();
                _imguiRenderer!.UpdateContext(_vkDevice.GetContext());
                _imguiRenderer.SetImGuiContext(_imgui.Context);
                _viewportRenderer!.UpdateContext(_vkDevice.GetContext());

                uint w = frame.SwapchainExtent.Width;
                uint h = frame.SwapchainExtent.Height;
                if (ViewportContentSize.X >= 1 && ViewportContentSize.Y >= 1)
                {
                    w = (uint)global::System.Math.Max(1, (int)ViewportContentSize.X);
                    h = (uint)global::System.Math.Max(1, (int)ViewportContentSize.Y);
                }

                _viewportRenderer.EnsureSize(w, h);
                var renderers = CurrentScene?.FindObjectsOfType<MeshRenderer>();
                var lights = CurrentScene?.FindObjectsOfType<Light>();
                if (_editorCamera != null)
                {
                    _viewportRenderer.ClusterMaxLightsPerCluster = ClusterMaxLightsPerCluster;

                    var gt = _viewportWindow?.GizmoTransform;
                    int gm = _viewportWindow != null ? (int)_viewportWindow.CurrentGizmoMode : 0;
                    int ga = _viewportWindow?.HighlightedGizmoAxis ?? -1;
                    _viewportRenderer.SetGizmo(gt, gm, ga);

                    _viewportRenderer.Render(frame.CommandBuffer, _editorCamera, renderers, lights, ShadowSettings);
                }

                if (_viewportTextureId == 0)
                {
                    _viewportTextureId = (nint)_imguiRenderer.RegisterTexture(_viewportRenderer.ColorView, _viewportRenderer.Sampler, _viewportRenderer.ShaderReadLayout);
                }
                else
                {
                    _imguiRenderer.UpdateTexture((IntPtr)_viewportTextureId, _viewportRenderer.ColorView, _viewportRenderer.Sampler, _viewportRenderer.ShaderReadLayout);
                }
                _viewportWindow?.SetRenderTargetTexture(_viewportTextureId);
            });

            _vkDevice.SetRenderCallback(frame =>
            {
                _imgui!.MakeCurrent();
                _imguiRenderer!.UpdateContext(_vkDevice.GetContext());
                _imguiRenderer.SetImGuiContext(_imgui.Context);
                _imguiRenderer.Render(frame, _imgui.DrawData);
            });

            _initialized = true;

            CreateSampleScene();

            _viewportWindow = new ViewportWindow(this);
            _materialEditorWindow = new MaterialEditorWindow(this) { Visible = true };

            _hierarchyWindow = new SceneHierarchyWindow(this) { Visible = true };
            _inspectorWindow = new InspectorWindow(this) { Visible = true };
            _consoleWindow = new ConsoleWindow { Visible = true };
            _profilerWindow = new ProfilerWindow(this) { Visible = true };
            _settingsWindow = new SettingsWindow(this) { Visible = true };
            _fileBrowserWindow = new FileBrowserWindow("Open File", Array.Empty<string>()) { Visible = false };
            Logger.Info("Editor initialized");

            _lastVSyncEnabled = VSyncEnabled;
            ApplyVSync();

            _lastWindowWidth = _window.Size.X;
            _lastWindowHeight = _window.Size.Y;
        }

        if (CurrentScene != null)
        {
            if (CurrentScene.PhysicsWorld is PhysicsWorld world)
            {
                if (PhysicsSimulating)
                {
                    if (!world.IsSimulating)
                        world.StartSimulation();

                    var rigidbodies = CurrentScene.FindObjectsOfType<Rigidbody>();
                    for (int i = 0; i < rigidbodies.Length; i++)
                    {
                        var rb = rigidbodies[i];
                        if (rb.Enabled && rb.GameObject?.Active == true && rb.IsKinematic)
                            rb.SyncWithTransform();
                    }

                    world.Update((float)deltaTime);
                }
                else
                {
                    if (world.IsSimulating)
                        world.StopSimulation();
                }
            }

            CurrentScene.Update((float)deltaTime);
        }

        if (_window.Size.X != _lastWindowWidth || _window.Size.Y != _lastWindowHeight)
        {
            _lastWindowWidth = _window.Size.X;
            _lastWindowHeight = _window.Size.Y;
            
            int fbWidth = _lastWindowWidth;
            int fbHeight = _lastWindowHeight;
            if (OperatingSystem.IsMacOS())
            {
                fbWidth *= 2;
                fbHeight *= 2;
            }
            
            _imgui?.Resize(fbWidth, fbHeight);
            _vkDevice?.Resize((uint)fbWidth, (uint)fbHeight);
        }
        _imgui?.BeginFrame((float)deltaTime);

        RenderDockspace();
        if (_showDemoWindow)
            ImGui.ShowDemoWindow(ref _showDemoWindow);

        if (_editorCamera != null)
        {
            bool canCapture = _viewportWindow?.IsHovered == true || _viewportWindow?.IsFocused == true;
            _cameraController?.Update((float)deltaTime, canCapture);

            bool capturing = _cameraController?.IsCapturing == true;
            SetCursorCaptured(capturing);
            SetImGuiCursorHidden(capturing);
            _imgui?.SetMouseInputEnabled(!capturing);
            _imgui?.SetKeyboardInputEnabled(!capturing);

            if (ViewportContentSize.X >= 1 && ViewportContentSize.Y >= 1)
            {
                float aspect = ViewportContentSize.X / ViewportContentSize.Y;
                if (!float.IsNaN(aspect) && !float.IsInfinity(aspect) && aspect > 0.0001f)
                    _editorCamera.AspectRatio = aspect;
            }

            if (_editorCameraTransform != null)
            {
                if (!capturing)
                {
                    if (_editorCameraTransform.Position != _editorCamera.Position)
                        _editorCamera.Position = _editorCameraTransform.Position;

                    if (_editorCameraTransform.Rotation != _editorCamera.Rotation)
                    {
                        _editorCamera.Rotation = _editorCameraTransform.Rotation;
                        _cameraController?.SyncFromCamera();
                    }
                }

                _editorCameraTransform.Position = _editorCamera.Position;
                _editorCameraTransform.Rotation = _editorCamera.Rotation;
            }
        }

        _imgui?.EndFrame();

        _vkDevice?.RenderFrame();
    }

    private void SetImGuiCursorHidden(bool hidden)
    {
        try
        {
            var io = ImGui.GetIO();
            io.MouseDrawCursor = false;
            if (hidden)
                ImGui.SetMouseCursor(ImGuiMouseCursor.None);
        }
        catch
        {
        }
    }

    private void SetCursorCaptured(bool captured)
    {
        try
        {
            if (_input?.Mouse?.Cursor is ICursor cursor)
            {
                try
                {
                    var cursorType = cursor.GetType();
                    var visibleProp = cursorType.GetProperty("Visible");
                    if (visibleProp != null && visibleProp.CanWrite && visibleProp.PropertyType == typeof(bool))
                    {
                        visibleProp.SetValue(cursor, !captured);
                    }
                    else
                    {
                        visibleProp = cursorType.GetProperty("IsVisible");
                        if (visibleProp != null && visibleProp.CanWrite && visibleProp.PropertyType == typeof(bool))
                            visibleProp.SetValue(cursor, !captured);
                    }
                }
                catch
                {
                }

                cursor.CursorMode = captured ? CursorMode.Disabled : CursorMode.Normal;
                return;
            }

            var t = _window.GetType();
            var prop = t.GetProperty("CursorState");
            if (prop == null || !prop.CanWrite)
                return;

            var enumType = prop.PropertyType;
            string name = captured ? "Grabbed" : "Normal";
            object value = Enum.Parse(enumType, name);
            prop.SetValue(_window, value);
        }
        catch
        {
        }
    }

    private void CreateSampleScene()
    {
        CurrentScene = new Scene("Sample Scene");
        CurrentScene.PhysicsWorld = new PhysicsWorld();

        var sun = CurrentScene.CreateGameObject("Sun");
        sun.Transform.Rotation = Quaternion.FromAxisAngle(Vector3.Right, 0.65f);
        var sunLight = sun.AddComponent<Light>();
        sunLight.Type = LightType.Directional;
        sunLight.Color = new Vector3(1.0f, 0.98f, 0.95f);
        sunLight.Intensity = 2.0f;
        sunLight.CastShadows = true;

        var ground = CurrentScene.CreateGameObject("Ground");
        ground.Transform.Position = new Vector3(0.0f, -0.05f, 0.0f);
        ground.Transform.Scale = new Vector3(20.0f, 0.1f, 20.0f);

        var groundRenderer = ground.AddComponent<MeshRenderer>();
        groundRenderer.Mesh = Primitives.CreateCube();
        groundRenderer.Material = new Material { BaseColor = new Vector4(0.45f, 0.45f, 0.48f, 1.0f), Roughness = 0.9f, Metallic = 0.0f };

        var groundRb = ground.AddComponent<Rigidbody>();
        groundRb.IsKinematic = true;
        groundRb.Mass = 0.0f;

        var groundCollider = ground.AddComponent<BoxCollider>();
        groundCollider.Size = new Vector3(20.0f, 0.1f, 20.0f);

        var camera = CurrentScene.CreateGameObject("Camera");
        camera.Transform.Position = new Vector3(0.0f, 3.0f, 10.0f);
        camera.Transform.LookAt(Vector3.Zero, Vector3.Up);

        _editorCameraTransform = camera.Transform;
        _editorCamera = new Camera
        {
            Position = camera.Transform.Position,
            Rotation = camera.Transform.Rotation
        };
        _cameraController = new FreeLookCameraController(_editorCamera);

        GameObject? firstDynamic = null;

        for (int i = 0; i < 4; i++)
        {
            var cube = CurrentScene.CreateGameObject($"Cube {i + 1}");
            cube.Transform.Position = new Vector3(-3 + i * 2, 0.5f + i * 1.1f, 0);

            var cubeRenderer = cube.AddComponent<MeshRenderer>();
            cubeRenderer.Mesh = Primitives.CreateCube();

            var cubePhysics = cube.AddComponent<Rigidbody>();
            cubePhysics.Mass = 1.0f;
            cubePhysics.IsKinematic = false;

            var cubeCollider = cube.AddComponent<BoxCollider>();
            cubeCollider.Size = new Vector3(1.0f, 1.0f, 1.0f);

            firstDynamic ??= cube;
        }

        for (int i = 0; i < 6; i++)
        {
            var sphere = CurrentScene.CreateGameObject($"Sphere {i + 1}");
            sphere.Transform.Position = new Vector3(-4 + i * 1.5f, 5 + i * 0.5f, -2 + i * 0.3f);

            var sphereRenderer = sphere.AddComponent<MeshRenderer>();
            sphereRenderer.Mesh = Primitives.CreateSphere();

            var spherePhysics = sphere.AddComponent<Rigidbody>();
            spherePhysics.Mass = 0.5f + i * 0.2f;
            spherePhysics.IsKinematic = false;

            var sphereCollider = sphere.AddComponent<SphereCollider>();
            sphereCollider.Radius = 0.5f;
        }

        for (int i = 0; i < 3; i++)
        {
            var heavyCube = CurrentScene.CreateGameObject($"Heavy Cube {i + 1}");
            heavyCube.Transform.Position = new Vector3(4, 2 + i * 1.2f, -1);
            heavyCube.Transform.Scale = new Vector3(1.2f, 1.2f, 1.2f);

            var heavyRenderer = heavyCube.AddComponent<MeshRenderer>();
            heavyRenderer.Mesh = Primitives.CreateCube();

            var heavyPhysics = heavyCube.AddComponent<Rigidbody>();
            heavyPhysics.Mass = 5.0f;
            heavyPhysics.IsKinematic = false;

            var heavyCollider = heavyCube.AddComponent<BoxCollider>();
            heavyCollider.Size = new Vector3(1.2f, 1.2f, 1.2f);
        }

        SelectedObject = firstDynamic;
        CurrentScene.Start();
    }

#if false
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

float3 FresnelSchlick(float cosTheta, float3 F0)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

float3 ACESFilm(float3 x)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

float3 FresnelSchlick(float cosTheta, float3 F0)
{
    return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0);
}

float DistributionGGX(float NdotH, float roughness)
{
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = (NdotH * NdotH) * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-6);
}

float GeometrySchlickGGX(float NdotV, float roughness)
{
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float GeometrySmith(float NdotV, float NdotL, float roughness)
{
    float ggxV = GeometrySchlickGGX(NdotV, roughness);
    float ggxL = GeometrySchlickGGX(NdotL, roughness);
    return ggxV * ggxL;
}

float SampleShadowPCF(float4 shadowClip, float3 N, float3 L)
{
    if (gGlobals.ShadowParams.x < 0.5)
        return 1.0;

    float w = max(shadowClip.w, 1e-6);
    float3 ndc = shadowClip.xyz / w;
    float2 uv = ndc.xy * 0.5 + 0.5;

    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;

    float bias = gGlobals.ShadowParams.y;
    float normalBias = gGlobals.ShadowParams.z;
    float texel = gGlobals.ShadowParams.w;

    float ndotl = saturate(dot(N, L));
    float b = bias + (1.0 - ndotl) * normalBias;

    float depth = ndc.z - b;

    float sum = 0.0;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 o = float2((float)x, (float)y) * texel;
            float d = gShadowMap.Sample(gShadowSampler, uv + o);
            sum += (depth <= d) ? 1.0 : 0.0;
        }
    }
    return sum / 9.0;
}

float4 PSMain(VSOut input) : SV_Target
{
    float3 N = normalize(input.NormalWS);
    float3 V = normalize(gGlobals.CameraPosition - input.PositionWS);
    float NdotV = saturate(dot(N, V));

    float3 direct = 0.0;
    float sunHeight = 0.0;
    float sunVisibility = 0.0;

    float3 albedo = gPush.BaseColor.rgb;
    float metallic = saturate(gPush.Metallic);
    float roughness = saturate(max(gPush.Roughness, 0.04));
    float specularStrength = saturate(gPush.Specular);

    float3 dielectricF0 = float3(0.08 * specularStrength, 0.08 * specularStrength, 0.08 * specularStrength);
    float3 F0 = lerp(dielectricF0, albedo, metallic);
    int lightCount = (int)gGlobals.LightCount.x;
    for (int li = 0; li < lightCount; li++)
    {
        SceneLightGpu l = gLights[li];
        float type = l.DirectionType.w;

        float3 L = 0.0;
        float attenuation = 1.0;

        if (type < 0.5)
        {
            L = normalize(-l.DirectionType.xyz);
            attenuation = 1.0;
        }
        else
        {
            float3 toLight = l.PositionRange.xyz - input.PositionWS;
            float dist = length(toLight);
            L = dist > 1e-4 ? (toLight / dist) : float3(0.0, 1.0, 0.0);
            float range = max(l.PositionRange.w, 0.01);
            float falloff = saturate(1.0 - dist / range);
            attenuation = (falloff * falloff) / max(dist * dist, 1.0);

            if (type > 1.5)
            {
                float3 spotDir = normalize(l.DirectionType.xyz);
                float3 fromLight = normalize(input.PositionWS - l.PositionRange.xyz);
                float cosTheta = dot(spotDir, fromLight);
                float spotCos = l.SpotParams.x;
                float spot = smoothstep(spotCos, saturate(spotCos + 0.05), cosTheta);
                attenuation *= spot;
            }
        }

        float NdotL = saturate(dot(N, L));
        if (NdotL <= 0.0)
            continue;

        float vis = 1.0;
        if (type < 0.5)
        {
            float4 shClip = mul(gGlobals.LightViewProjection, float4(input.PositionWS, 1.0));
            vis = SampleShadowPCF(shClip, N, L);
        }

        float3 H = normalize(V + L);
        float NdotH = saturate(dot(N, H));
        float VdotH = saturate(dot(V, H));

        float3 F = FresnelSchlick(VdotH, F0);
        float D = DistributionGGX(NdotH, roughness);
        float G = GeometrySmith(NdotV, NdotL, roughness);

        float3 numerator = D * G * F;
        float denom = max(4.0 * NdotV * NdotL, 1e-6);
        float3 specular = numerator / denom;

        float3 kS = F;
        float3 kD = (1.0 - kS) * (1.0 - metallic);
        float LdotH = saturate(dot(L, H));
        float Fd90 = 0.5 + 2.0 * roughness * LdotH * LdotH;
        float lightScatter = 1.0 + (Fd90 - 1.0) * pow(1.0 - NdotL, 5.0);
        float viewScatter = 1.0 + (Fd90 - 1.0) * pow(1.0 - NdotV, 5.0);
        float3 diffuse = kD * albedo / PI * lightScatter * viewScatter;

        if (type < 0.5)
        {
            float sh = L.y;
            float sv = smoothstep(0.02, 0.08, sh);
            if (li == 0)
            {
                sunHeight = sh;
                sunVisibility = sv;
            }
        }

        float3 radiance = l.ColorIntensity.xyz * (l.ColorIntensity.w * attenuation * vis);
        direct += (diffuse + specular) * radiance * NdotL;
    }

    float3 color = direct;

    color += gPush.Emission.rgb;

    float dayAmbient = smoothstep(0.00, 0.10, sunHeight);
    float ny = N.y;
    float upN = saturate(ny);
    float downN = saturate(-ny);
    float wPosN = pow(smoothstep(0.0, 1.0, upN), 0.75);
    float wNegN = pow(smoothstep(0.0, 1.0, downN), 0.75);
    float3 skyIrradiance = gGlobals.SkyHorizonColor;
    skyIrradiance += (gGlobals.SkyZenithColor - gGlobals.SkyHorizonColor) * wPosN;
    skyIrradiance += (gGlobals.SkyGroundColor - gGlobals.SkyHorizonColor) * wNegN;
    float skyLuma = dot(skyIrradiance, float3(0.2126, 0.7152, 0.0722));
    float3 skyNeutral = float3(skyLuma, skyLuma, skyLuma);
    float3 skyIndirect = lerp(skyNeutral, skyIrradiance, 0.25);
    float skyIntensity = lerp(0.008, 0.05, dayAmbient);
    color += skyIndirect * albedo * (1.0 - metallic) * skyIntensity;

    color *= max(gGlobals.SkyExposure, 0.0001);
    color = ACESFilm(color);
    return float4(color, gPush.BaseColor.a);
}

struct GBufferOut
{
    float4 GBuffer0 : SV_Target0;
    float4 GBuffer1 : SV_Target1;
};

GBufferOut GBufferPS(VSOut input)
{
    float3 N = normalize(input.NormalWS);

    float3 baseColor = gPush.BaseColor.rgb;
    float metallic = saturate(gPush.Metallic);
    float roughness = saturate(max(gPush.Roughness, 0.04));
    float3 emissive = gPush.Emission.rgb;

    GBufferOut o;
    o.GBuffer0 = float4(baseColor, metallic);
    o.GBuffer1 = float4(N * 0.5 + 0.5, roughness);
    return o;
}

struct ShadowVSOut
{
    float4 PositionCS : SV_Position;
    float Depth : SV_Depth;
};

ShadowVSOut ShadowVS(VSIn input)
{
    ShadowVSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    float4 posLS = mul(gGlobals.LightViewProjection, posWS);
    o.PositionCS = posLS;
    // Store depth in [0,1] range
    o.Depth = posLS.z / posLS.w * 0.5 + 0.5;
    return o;
}

struct ShadowPSOut
{
    float2 Moments : SV_Target0;
};

ShadowPSOut ShadowPS(ShadowVSOut input)
{
    // EVSM: store exponential moments
    // Bias depth to avoid precision issues
    float depth = saturate(input.Depth);
    float biasedDepth = depth * 0.98 + 0.01; // Remap to [0.01, 0.99]
    
    // Exponential moments for numerical stability
    float expFactor = 10.0;
    float m1 = exp(biasedDepth * expFactor);     // First moment: E[x]
    float m2 = exp(biasedDepth * biasedDepth * expFactor); // Second moment: E[x²]
    
    ShadowPSOut o;
    o.Moments = float2(m1, m2);
    return o;
}
""";

            var vsReq = new ShaderCompileRequest(
                new HlslShaderSource(source, "VSMain", ShaderStage.Vertex),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_VS");

            var psReq = new ShaderCompileRequest(
                new HlslShaderSource(source, "PSMain", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_PS");

            var gbufferPsReq = new ShaderCompileRequest(
                new HlslShaderSource(source, "GBufferPS", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_GBuffer_PS");

            var shadowVsReq = new ShaderCompileRequest(
                new HlslShaderSource(source, "ShadowVS", ShaderStage.Vertex),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Shadow_VS");

            var shadowPsReq = new ShaderCompileRequest(
                new HlslShaderSource(source, "ShadowPS", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Shadow_PS");

            const string ssgiSource = """
struct SceneGlobals
{
    float4x4 ViewProjection;
    float4x4 InvViewProjection;
    float4x4 PrevViewProjection;
    float4x4 LightViewProjection;
    float3 CameraPosition;
    float CameraTanHalfFovY;
    float3 CameraForward;
    float CameraAspect;
    float3 CameraRight;
    float HistoryValid;
    float3 CameraUp;
    float _pad1;
    float4 LightCount;
    float4 ShadowParams;
    float3 SkyZenithColor;
    float SkyExposure;
    float3 SkyHorizonColor;
    float _pad3;
    float3 SkyGroundColor;
    float _pad4;
};

[[vk::binding(0, 0)]] ConstantBuffer<SceneGlobals> gGlobals;

[[vk::binding(0, 1)]] Texture2D<float4> gGBuffer0;
[[vk::binding(1, 1)]] Texture2D<float4> gGBuffer1;
[[vk::binding(2, 1)]] Texture2D<float> gDepth;
[[vk::binding(3, 1)]] SamplerState gSampler;

[[vk::binding(4, 1)]] Texture2D<float4> gHistoryIn;
[[vk::binding(5, 1)]] RWTexture2D<float4> gHistoryOut;

[[vk::binding(6, 1)]] Texture2D<float> gDepthHistoryIn;
[[vk::binding(7, 1)]] RWTexture2D<float> gDepthHistoryOut;

struct VSOut
{
    float4 PositionCS : SV_Position;
    float2 Uv : TEXCOORD0;
};

static float Hash12(float2 p)
{
    float h = sin(dot(p, float2(12.9898, 78.233))) * 43758.5453;
    return frac(h);
}

static float2 UvToNdc(float2 uv)
{
    return float2(uv.x * 2.0 - 1.0, (1.0 - uv.y) * 2.0 - 1.0);
}

static float2 NdcToUv(float2 ndc)
{
    return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

static float3 ReconstructWorldPos(float2 uv, float depth01)
{
    float2 ndc = UvToNdc(uv);
    float4 clip = float4(ndc, depth01, 1.0);
    float4 ws = mul(gGlobals.InvViewProjection, clip);
    return ws.xyz / max(ws.w, 1e-6);
}

static float4 ProjectPrev(float3 ws)
{
    return mul(gGlobals.PrevViewProjection, float4(ws, 1.0));
}

static float3 CosineHemisphere(float2 u)
{
    float r = sqrt(saturate(u.x));
    float phi = 6.28318530718 * u.y;
    float x = r * cos(phi);
    float y = r * sin(phi);
    float z = sqrt(max(0.0, 1.0 - u.x));
    return float3(x, y, z);
}

static void BuildOrthonormalBasis(float3 n, out float3 t, out float3 b)
{
    float3 up = abs(n.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    t = normalize(cross(up, n));
    b = cross(n, t);
}

VSOut SSGIVS(uint vertexId : SV_VertexID)
{
    VSOut o;
    float2 uv2 = float2((vertexId << 1) & 2, vertexId & 2);
    float2 ndc = uv2 * float2(2.0, -2.0) + float2(-1.0, 1.0);
    o.PositionCS = float4(ndc, 0.0, 1.0);
    o.Uv = uv2 * 0.5;
    return o;
}

float4 SSGIPS(VSOut input) : SV_Target
{
    float2 uv = input.Uv;

    float depth01 = gDepth.SampleLevel(gSampler, uv, 0);
    float4 g0 = gGBuffer0.SampleLevel(gSampler, uv, 0);
    float4 g1 = gGBuffer1.SampleLevel(gSampler, uv, 0);

    float3 baseColor = g0.rgb;
    float metallic = saturate(g0.a);
    float3 N = normalize(g1.rgb * 2.0 - 1.0);
    float roughness = saturate(g1.a);

    float3 ws = ReconstructWorldPos(uv, depth01);

    float3 t, b;
    BuildOrthonormalBasis(N, t, b);

    float skyLumaH = dot(gGlobals.SkyHorizonColor, float3(0.2126, 0.7152, 0.0722));
    float3 skyH = lerp(float3(skyLumaH, skyLumaH, skyLumaH), gGlobals.SkyHorizonColor, 0.25);
    float skyLumaZ = dot(gGlobals.SkyZenithColor, float3(0.2126, 0.7152, 0.0722));
    float3 skyZ = lerp(float3(skyLumaZ, skyLumaZ, skyLumaZ), gGlobals.SkyZenithColor, 0.25);
    float skyLumaG = dot(gGlobals.SkyGroundColor, float3(0.2126, 0.7152, 0.0722));
    float3 skyG = lerp(float3(skyLumaG, skyLumaG, skyLumaG), gGlobals.SkyGroundColor, 0.25);

    float upW = saturate(N.y);
    float downW = saturate(-N.y);
    float horW = saturate(1.0 - abs(N.y));
    float3 skyIrr = skyH * horW + skyZ * upW + skyG * downW;

    float3 indirect = skyIrr * baseColor * (1.0 - metallic) * 0.08;

    float2 pix = uv;
    float r0 = Hash12(pix * 8192.0 + 13.1);
    float r1 = Hash12(pix * 8192.0 + 91.7);
    float r2 = Hash12(pix * 8192.0 + 71.3);

    float rayBias = 0.02;
    float thickness = 0.02;
    float maxDist = lerp(2.0, 12.0, 1.0 - roughness);
    int rayCount = 6;
    int steps = 20;

    float3 V = normalize(gGlobals.CameraPosition - ws);
    float NdotV = saturate(dot(N, V));
    float grazing = pow(1.0 - NdotV, 2.0);
    float intensity = lerp(1.0, 0.65, grazing);

    float3 bounceSum = 0.0;
    float wSum = 0.0;

    for (int ri = 0; ri < rayCount; ri++)
    {
        float2 uu = float2(frac(r0 + (ri + 1) * 0.37), frac(r1 + (ri + 1) * 0.73));
        float3 localDir = CosineHemisphere(uu);
        float3 dir = normalize(t * localDir.x + b * localDir.y + N * localDir.z);

        float distStep = maxDist / (float)steps;
        float3 p = ws + N * rayBias;

        float hit = 0.0;
        float2 hitUv = 0.0;

        for (int si = 0; si < steps; si++)
        {
            p += dir * distStep;

            float4 clip = mul(gGlobals.ViewProjection, float4(p, 1.0));
            float invW = 1.0 / max(clip.w, 1e-6);
            float2 ndc = clip.xy * invW;
            float z = clip.z * invW;
            float2 suv = NdcToUv(ndc);

            if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0)
                break;

            float sceneZ = gDepth.SampleLevel(gSampler, suv, 0);
            if (sceneZ + thickness < z)
                continue;

            hit = 1.0;
            hitUv = suv;
            break;
        }

        if (hit > 0.5)
        {
            float4 hg0 = gGBuffer0.SampleLevel(gSampler, hitUv, 0);
            float3 hitBase = hg0.rgb;
            float hitMetal = saturate(hg0.a);

            float3 secondBounce = gHistoryIn.SampleLevel(gSampler, hitUv, 0).rgb;
            secondBounce = min(secondBounce, 8.0);

            float3 c = hitBase * (1.0 - hitMetal);
            float w = 1.0 / (1.0 + maxDist * 0.25);
            bounceSum += (c * (0.35 + 0.65 * secondBounce)) * w;
            wSum += w;
        }
    }

    if (wSum > 1e-5)
        indirect += (bounceSum / wSum) * baseColor * (1.0 - metallic) * intensity * 0.25;

    float3 temporal = indirect;
    float historyOk = 0.0;

    if (gGlobals.HistoryValid > 0.5)
    {
        float4 prevClip = ProjectPrev(ws);
        float invW = 1.0 / max(prevClip.w, 1e-6);
        float2 prevNdc = prevClip.xy * invW;
        float2 prevUv = NdcToUv(prevNdc);

        if (prevUv.x >= 0.0 && prevUv.x <= 1.0 && prevUv.y >= 0.0 && prevUv.y <= 1.0)
        {
            float prevDepth = gDepthHistoryIn.SampleLevel(gSampler, prevUv, 0);
            float dz = abs(prevDepth - depth01);
            float dzOk = dz < 0.002 ? 1.0 : 0.0;
            historyOk = dzOk;

            float3 hist = gHistoryIn.SampleLevel(gSampler, prevUv, 0).rgb;
            float maxHist = max(max(hist.r, hist.g), hist.b);
            float clipMax = max(1.0, maxHist);
            hist = clamp(hist, 0.0, clipMax);

            float a = dzOk > 0.5 ? 0.92 : 0.0;
            temporal = lerp(indirect, hist, a);
        }
    }

    gHistoryOut[uint2(input.PositionCS.xy)] = float4(temporal, 1.0);
    gDepthHistoryOut[uint2(input.PositionCS.xy)] = depth01;

    return float4(temporal, 1.0);
}
""";

            var ssgiVsReq = new ShaderCompileRequest(
                new HlslShaderSource(ssgiSource, "SSGIVS", ShaderStage.Vertex),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_SSGI_VS");

            var ssgiPsReq = new ShaderCompileRequest(
                new HlslShaderSource(ssgiSource, "SSGIPS", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_SSGI_PS");

            ShaderCompileResult vs = _shaderCompiler.Compile(vsReq);
            ShaderCompileResult ps = _shaderCompiler.Compile(psReq);
            ShaderCompileResult gbufferPs = _shaderCompiler.Compile(gbufferPsReq);
            ShaderCompileResult shadowVs = _shaderCompiler.Compile(shadowVsReq);
            ShaderCompileResult shadowPs = _shaderCompiler.Compile(shadowPsReq);
            ShaderCompileResult ssgiVs = _shaderCompiler.Compile(ssgiVsReq);
            ShaderCompileResult ssgiPs = _shaderCompiler.Compile(ssgiPsReq);

            if (vs.Binary.Length == 0)
            {
                Logger.Error($"[Shader] VS compile failed:\n{vs.Diagnostics}");
                Console.WriteLine($"[Shader] VS compile failed:\n{vs.Diagnostics}");
            }
            else
            {
                Logger.Info($"[Shader] VS compiled: {vs.Binary.Length} bytes\n{vs.Diagnostics}");
                Console.WriteLine($"[Shader] VS compiled: {vs.Binary.Length} bytes\n{vs.Diagnostics}");
            }

            if (ps.Binary.Length == 0)
            {
                Logger.Error($"[Shader] PS compile failed:\n{ps.Diagnostics}");
                Console.WriteLine($"[Shader] PS compile failed:\n{ps.Diagnostics}");
            }
            else
            {
                Logger.Info($"[Shader] PS compiled: {ps.Binary.Length} bytes\n{ps.Diagnostics}");
                Console.WriteLine($"[Shader] PS compiled: {ps.Binary.Length} bytes\n{ps.Diagnostics}");
            }

            if (gbufferPs.Binary.Length == 0)
            {
                Logger.Error($"[Shader] GBuffer PS compile failed:\n{gbufferPs.Diagnostics}");
                Console.WriteLine($"[Shader] GBuffer PS compile failed:\n{gbufferPs.Diagnostics}");
            }
            else
            {
                Logger.Info($"[Shader] GBuffer PS compiled: {gbufferPs.Binary.Length} bytes\n{gbufferPs.Diagnostics}");
                Console.WriteLine($"[Shader] GBuffer PS compiled: {gbufferPs.Binary.Length} bytes\n{gbufferPs.Diagnostics}");
            }

            if (vs.Binary.Length != 0 && ps.Binary.Length != 0)
                _viewportRenderTarget?.SetShaders(vs.Binary, ps.Binary);

            if (vs.Binary.Length != 0 && gbufferPs.Binary.Length != 0)
                _viewportRenderTarget?.SetGBufferShaders(vs.Binary, gbufferPs.Binary);

            if (shadowVs.Binary.Length != 0 && shadowPs.Binary.Length != 0)
                _viewportRenderTarget?.SetShadowShaders(shadowVs.Binary, shadowPs.Binary);

            if (ssgiVs.Binary.Length != 0 && ssgiPs.Binary.Length != 0)
                _viewportRenderTarget?.SetSsgiShaders(ssgiVs.Binary, ssgiPs.Binary);

            const string skySource = """
struct SceneGlobals
{
    float4x4 ViewProjection;
    float4x4 InvViewProjection;
    float4x4 PrevViewProjection;
    float4x4 LightViewProjection;
    float3 CameraPosition;
    float CameraTanHalfFovY;
    float3 CameraForward;
    float CameraAspect;
    float3 CameraRight;
    float HistoryValid;
    float3 CameraUp;
    float _pad1;
    float4 LightCount;
    float4 ShadowParams;
    float3 SkyZenithColor;
    float SkyExposure;
    float3 SkyHorizonColor;
    float _pad3;
    float3 SkyGroundColor;
    float _pad4;
};

[[vk::binding(0, 0)]] ConstantBuffer<SceneGlobals> gGlobals;

struct SceneLightGpu
{
    float4 PositionRange;
    float4 DirectionType;
    float4 ColorIntensity;
    float4 SpotParams;
};

[[vk::binding(1, 0)]] StructuredBuffer<SceneLightGpu> gLights;

struct VSOut
{
    float4 PositionCS : SV_Position;
    float2 Ndc : TEXCOORD0;
};

VSOut SkyVS(uint vertexId : SV_VertexID)
{
    VSOut o;
    float2 uv2 = float2((vertexId << 1) & 2, vertexId & 2);
    float2 ndc = uv2 * float2(2.0, -2.0) + float2(-1.0, 1.0);
    o.Ndc = ndc;
    o.PositionCS = float4(ndc, 0.9999, 1.0);
    return o;
}

float3 ACESFilm(float3 x)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

float4 SkyPS(VSOut input) : SV_Target
{
    float2 ndc = input.Ndc;

    float3 f = normalize(gGlobals.CameraForward);
    float3 r = normalize(gGlobals.CameraRight);
    float3 u = normalize(gGlobals.CameraUp);
    float3 dir = normalize(f + ndc.x * r * gGlobals.CameraAspect * gGlobals.CameraTanHalfFovY + ndc.y * u * gGlobals.CameraTanHalfFovY);

    float y = dir.y;
    float up = saturate(y);
    float down = saturate(-y);
    float wPos = pow(smoothstep(0.0, 1.0, up), 0.75);
    float wNeg = pow(smoothstep(0.0, 1.0, down), 0.75);

    float3 sky = gGlobals.SkyHorizonColor;
    sky += (gGlobals.SkyZenithColor - gGlobals.SkyHorizonColor) * wPos;
    sky += (gGlobals.SkyGroundColor - gGlobals.SkyHorizonColor) * wNeg;

    int lightCount = (int)gGlobals.LightCount.x;
    float bestI = -1.0;
    float3 sunDirFromWorld = normalize(float3(0.3, -0.8, -0.2));
    float3 sunColor = float3(1.0, 1.0, 1.0);
    for (int li = 0; li < lightCount; li++)
    {
        SceneLightGpu l = gLights[li];
        if (l.DirectionType.w < 0.5)
        {
            float I = l.ColorIntensity.w;
            if (I > bestI)
            {
                bestI = I;
                sunDirFromWorld = normalize(-l.DirectionType.xyz);
                sunColor = l.ColorIntensity.xyz * I;
            }
        }
    }

    float sunHeight = sunDirFromWorld.y;
    float day = smoothstep(-0.20, 0.35, sunHeight);

    float skyExposure = gGlobals.SkyExposure * lerp(0.04, 1.0, day);
    float sunVisibility = smoothstep(0.02, 0.08, sunHeight);
    float sunAmount = saturate(dot(dir, sunDirFromWorld));
    float sunDisk = pow(sunAmount, 800.0) * sunVisibility;
    float sunGlow = pow(sunAmount, 32.0) * sunVisibility;
    sky += sunColor * (sunDisk * 20.0 + sunGlow * 0.25);

    sky *= skyExposure;
    sky = ACESFilm(sky);
    return float4(sky, 1.0);
}
""";

            var skyVsReq = new ShaderCompileRequest(
                new HlslShaderSource(skySource, "SkyVS", ShaderStage.Vertex),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Sky_VS");

            var skyPsReq = new ShaderCompileRequest(
                new HlslShaderSource(skySource, "SkyPS", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Sky_PS");

            ShaderCompileResult skyVs = _shaderCompiler.Compile(skyVsReq);
            ShaderCompileResult skyPs = _shaderCompiler.Compile(skyPsReq);

            if (skyVs.Binary.Length != 0 && skyPs.Binary.Length != 0)
                _viewportRenderTarget?.SetSkyShaders(skyVs.Binary, skyPs.Binary);

            const string gizmoSource = """
struct PushConstants
{
    float4x4 Model;
    float4 Color;
};

[[vk::push_constant]] PushConstants gPush;

struct SceneGlobals
{
    float4x4 ViewProjection;
    float4x4 InvViewProjection;
    float4x4 PrevViewProjection;
    float4x4 LightViewProjection;
    float3 CameraPosition;
    float CameraTanHalfFovY;
    float3 CameraForward;
    float CameraAspect;
    float3 CameraRight;
    float HistoryValid;
    float3 CameraUp;
    float _pad1;
    float4 LightCount;
    float4 ShadowParams;
    float3 SkyZenithColor;
    float SkyExposure;
    float3 SkyHorizonColor;
    float _pad3;
    float3 SkyGroundColor;
    float _pad4;
};

[[vk::binding(0, 0)]] ConstantBuffer<SceneGlobals> gGlobals;

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
};

VSOut GizmoVS(VSIn input)
{
    VSOut o;
    float4 posWS = mul(gPush.Model, float4(input.Position, 1.0));
    float4 clip = mul(gGlobals.ViewProjection, posWS);
    o.PositionCS = clip;
    return o;
}

float4 GizmoPS(VSOut input) : SV_Target
{
    return gPush.Color;
}
""";

            var gizmoVsReq = new ShaderCompileRequest(
                new HlslShaderSource(gizmoSource, "GizmoVS", ShaderStage.Vertex),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Gizmo_VS");

            var gizmoPsReq = new ShaderCompileRequest(
                new HlslShaderSource(gizmoSource, "GizmoPS", ShaderStage.Pixel),
                ShaderBinaryFormat.SpirV,
                DebugName: "Viewport_Gizmo_PS");

            ShaderCompileResult gvs = _shaderCompiler.Compile(gizmoVsReq);
            ShaderCompileResult gps = _shaderCompiler.Compile(gizmoPsReq);

            if (gvs.Binary.Length == 0)
            {
                Logger.Error($"[Shader] Gizmo VS compile failed:\n{gvs.Diagnostics}");
                Console.WriteLine($"[Shader] Gizmo VS compile failed:\n{gvs.Diagnostics}");
            }
            else
            {
                Logger.Info($"[Shader] Gizmo VS compiled: {gvs.Binary.Length} bytes\n{gvs.Diagnostics}");
                Console.WriteLine($"[Shader] Gizmo VS compiled: {gvs.Binary.Length} bytes\n{gvs.Diagnostics}");
            }

            if (gps.Binary.Length == 0)
            {
                Logger.Error($"[Shader] Gizmo PS compile failed:\n{gps.Diagnostics}");
                Console.WriteLine($"[Shader] Gizmo PS compile failed:\n{gps.Diagnostics}");
            }
            else
            {
                Logger.Info($"[Shader] Gizmo PS compiled: {gps.Binary.Length} bytes\n{gps.Diagnostics}");
                Console.WriteLine($"[Shader] Gizmo PS compiled: {gps.Binary.Length} bytes\n{gps.Diagnostics}");
            }

            if (gvs.Binary.Length != 0 && gps.Binary.Length != 0)
                _viewportRenderTarget?.SetGizmoShaders(gvs.Binary, gps.Binary);
        }
        catch (Exception ex)
        {
            Logger.Error($"[Slang] Exception: {ex}");
        }
    }

    private static void CreateDefaultLight(Scene scene)
    {
        var go = scene.CreateGameObject("Directional Light");
        go.Transform.Position = new Vector3(6.0f, 10.0f, 6.0f);
        go.Transform.LookAt(Vector3.Zero, Vector3.Up);

        var light = go.AddComponent<Light>();
        light.Type = LightType.Directional;
        light.Color = Vector3.One;
        light.Intensity = 1.0f;
        light.CastShadows = true;
    }

    private static void CreateGround(Scene scene)
    {
        var ground = scene.CreateGameObject("Ground");
        ground.Transform.Position = new Vector3(0, -0.5f, 0);
        ground.Transform.Scale = new Vector3(20, 1, 20);

        var groundRenderer = ground.AddComponent<MeshRenderer>();
        groundRenderer.Mesh = Primitives.CreateCube();

        var groundPhysics = ground.AddComponent<Rigidbody>();
        groundPhysics.IsKinematic = true;
        groundPhysics.Mass = 0;

        var groundCollider = ground.AddComponent<BoxCollider>();
        groundCollider.Size = new Vector3(20, 1, 20);
    }

    private static void CreateTestRoom(Scene scene)
    {
        float roomW = 6.0f;
        float roomD = 6.0f;
        float roomH = 4.0f;
        float t = 0.2f;
        Vector3 center = new Vector3(9.0f, 0.0f, 0.0f);
        float y0 = center.Y;

        var floor = scene.CreateGameObject("Room Floor");
        floor.Transform.Position = new Vector3(center.X, y0 + t * 0.5f, center.Z);
        floor.Transform.Scale = new Vector3(roomW, t, roomD);
        var floorRenderer = floor.AddComponent<MeshRenderer>();
        floorRenderer.Mesh = Primitives.CreateCube();
        var floorPhysics = floor.AddComponent<Rigidbody>();
        floorPhysics.IsKinematic = true;
        floorPhysics.Mass = 0;
        var floorCollider = floor.AddComponent<BoxCollider>();
        floorCollider.Size = floor.Transform.Scale;

        var wallN = scene.CreateGameObject("Room Wall North");
        wallN.Transform.Position = new Vector3(center.X, y0 + roomH * 0.5f, center.Z + roomD * 0.5f);
        wallN.Transform.Scale = new Vector3(roomW, roomH, t);
        var wallNRenderer = wallN.AddComponent<MeshRenderer>();
        wallNRenderer.Mesh = Primitives.CreateCube();
        var wallNPhysics = wallN.AddComponent<Rigidbody>();
        wallNPhysics.IsKinematic = true;
        wallNPhysics.Mass = 0;
        var wallNCollider = wallN.AddComponent<BoxCollider>();
        wallNCollider.Size = wallN.Transform.Scale;

        var wallS = scene.CreateGameObject("Room Wall South");
        wallS.Transform.Position = new Vector3(center.X, y0 + roomH * 0.5f, center.Z - roomD * 0.5f);
        wallS.Transform.Scale = new Vector3(roomW, roomH, t);
        var wallSRenderer = wallS.AddComponent<MeshRenderer>();
        wallSRenderer.Mesh = Primitives.CreateCube();
        var wallSPhysics = wallS.AddComponent<Rigidbody>();
        wallSPhysics.IsKinematic = true;
        wallSPhysics.Mass = 0;
        var wallSCollider = wallS.AddComponent<BoxCollider>();
        wallSCollider.Size = wallS.Transform.Scale;

        var wallE = scene.CreateGameObject("Room Wall East");
        wallE.Transform.Position = new Vector3(center.X + roomW * 0.5f, y0 + roomH * 0.5f, center.Z);
        wallE.Transform.Scale = new Vector3(t, roomH, roomD);
        var wallERenderer = wallE.AddComponent<MeshRenderer>();
        wallERenderer.Mesh = Primitives.CreateCube();
        var wallEPhysics = wallE.AddComponent<Rigidbody>();
        wallEPhysics.IsKinematic = true;
        wallEPhysics.Mass = 0;
        var wallECollider = wallE.AddComponent<BoxCollider>();
        wallECollider.Size = wallE.Transform.Scale;

        var wallWObj = scene.CreateGameObject("Room Wall West");
        wallWObj.Transform.Position = new Vector3(center.X - roomW * 0.5f, y0 + roomH * 0.5f, center.Z);
        wallWObj.Transform.Scale = new Vector3(t, roomH, roomD);
        var wallWRenderer = wallWObj.AddComponent<MeshRenderer>();
        wallWRenderer.Mesh = Primitives.CreateCube();
        var wallWPhysics = wallWObj.AddComponent<Rigidbody>();
        wallWPhysics.IsKinematic = true;
        wallWPhysics.Mass = 0;
        var wallWCollider = wallWObj.AddComponent<BoxCollider>();
        wallWCollider.Size = wallWObj.Transform.Scale;

        float slitW = 0.35f;
        float slabHalfW = (roomW - slitW) * 0.5f;
        float slabCenterOffset = (slabHalfW * 0.5f) + (slitW * 0.5f);

        var ceilL = scene.CreateGameObject("Room Ceiling Left");
        ceilL.Transform.Position = new Vector3(center.X - slabCenterOffset, y0 + roomH, center.Z);
        ceilL.Transform.Scale = new Vector3(slabHalfW, t, roomD);
        var ceilLRenderer = ceilL.AddComponent<MeshRenderer>();
        ceilLRenderer.Mesh = Primitives.CreateCube();
        var ceilLPhysics = ceilL.AddComponent<Rigidbody>();
        ceilLPhysics.IsKinematic = true;
        ceilLPhysics.Mass = 0;
        var ceilLCollider = ceilL.AddComponent<BoxCollider>();
        ceilLCollider.Size = ceilL.Transform.Scale;

        var ceilR = scene.CreateGameObject("Room Ceiling Right");
        ceilR.Transform.Position = new Vector3(center.X + slabCenterOffset, y0 + roomH, center.Z);
        ceilR.Transform.Scale = new Vector3(slabHalfW, t, roomD);
        var ceilRRenderer = ceilR.AddComponent<MeshRenderer>();
        ceilRRenderer.Mesh = Primitives.CreateCube();
        var ceilRPhysics = ceilR.AddComponent<Rigidbody>();
        ceilRPhysics.IsKinematic = true;
        ceilRPhysics.Mass = 0;
        var ceilRCollider = ceilR.AddComponent<BoxCollider>();
        ceilRCollider.Size = ceilR.Transform.Scale;
    }

#endif

    private void RenderDockspace()
    {
        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.Pos);
        ImGui.SetNextWindowSize(vp.Size);
        ImGui.SetNextWindowViewport(vp.ID);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, System.Numerics.Vector2.Zero);

        ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoBringToFrontOnFocus |
            ImGuiWindowFlags.NoNavFocus |
            ImGuiWindowFlags.MenuBar;

        ImGui.Begin("##MainDockspace", flags);
        ImGui.PopStyleVar(3);

        uint dockId = ImGui.GetID("MainDockspaceID");
        ImGui.DockSpace(dockId, System.Numerics.Vector2.Zero, ImGuiDockNodeFlags.PassthruCentralNode);

        if (ImGui.BeginMenuBar())
        {
            if (ImGui.BeginMenu("File"))
            {
                if (ImGui.MenuItem("Open..."))
                {
                    if (_fileBrowserWindow != null)
                    {
                        _fileBrowserWindow.Reset();
                        _fileBrowserWindow.Visible = true;
                    }
                }
                ImGui.EndMenu();
            }

            if (ImGui.BeginMenu("Window"))
            {
                if (ImGui.MenuItem("Viewport", null, _showViewport))
                    _showViewport = !_showViewport;
                if (ImGui.MenuItem("Material Editor", null, _showMaterial))
                    _showMaterial = !_showMaterial;
                if (ImGui.MenuItem("Hierarchy", null, _showHierarchy))
                    _showHierarchy = !_showHierarchy;
                if (ImGui.MenuItem("Inspector", null, _showInspector))
                    _showInspector = !_showInspector;
                if (ImGui.MenuItem("Console", null, _showConsole))
                    _showConsole = !_showConsole;
                if (ImGui.MenuItem("Profiler", null, _showProfiler))
                    _showProfiler = !_showProfiler;
                if (ImGui.MenuItem("Settings", null, _showSettings))
                    _showSettings = !_showSettings;
                if (ImGui.MenuItem("ImGui Demo", null, _showDemoWindow))
                    _showDemoWindow = !_showDemoWindow;
                ImGui.EndMenu();
            }

            ImGui.Separator();

            bool isPlaying = _playMode == PlayMode.Playing;
            bool isPaused = _playMode == PlayMode.Paused;

            if (isPlaying)
                ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.2f, 0.7f, 0.2f, 1.0f));
            if (ImGui.Button("▶ Play", new System.Numerics.Vector2(80, 0)))
                OnPlay();
            if (isPlaying)
                ImGui.PopStyleColor();

            ImGui.SameLine();

            if (isPaused)
                ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.7f, 0.7f, 0.2f, 1.0f));
            if (ImGui.Button("⏸ Pause", new System.Numerics.Vector2(80, 0)))
                OnPause();
            if (isPaused)
                ImGui.PopStyleColor();

            ImGui.SameLine();

            if (ImGui.Button("⏹ Stop", new System.Numerics.Vector2(80, 0)))
                OnStop();

            ImGui.EndMenuBar();
        }

        if (_fileBrowserWindow != null && _fileBrowserWindow.Visible)
        {
            if (_fileBrowserWindow.Show() && _fileBrowserWindow.SelectedFilePath != null)
                Logger.Info($"Selected file: {_fileBrowserWindow.SelectedFilePath}");
        }

        if (_firstLayoutFrame)
        {
            if (_showViewport)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _viewportWindow?.SetRenderTargetTexture(_viewportTextureId);
            _viewportWindow?.Render();

            if (_showMaterial)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _materialEditorWindow?.Render();

            if (_showHierarchy)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _hierarchyWindow?.Render();

            if (_showInspector)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _inspectorWindow?.Render();

            if (_showConsole)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _consoleWindow?.Render();

            if (_showProfiler)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _profilerWindow?.Render();

            if (_showSettings)
                ImGui.SetNextWindowDockID(dockId, ImGuiCond.FirstUseEver);
            _settingsWindow?.Render();

            _firstLayoutFrame = false;
        }
        else
        {
            if (_showViewport)
            {
                _viewportWindow?.SetRenderTargetTexture(_viewportTextureId);
                _viewportWindow?.Render();
            }
            if (_showMaterial)
                _materialEditorWindow?.Render();

            if (_showHierarchy)
                _hierarchyWindow?.Render();
            if (_showInspector)
                _inspectorWindow?.Render();
            if (_showConsole)
                _consoleWindow?.Render();
            if (_showProfiler)
                _profilerWindow?.Render();
            if (_showSettings)
                _settingsWindow?.Render();
        }

        ImGui.End();
    }

    private void ApplyVSync()
    {
        if (_vkDevice != null)
        {
            _vkDevice.SetVSync(VSyncEnabled);
            return;
        }

        var t = _window.GetType();
        var prop = t.GetProperty("VSync");
        if (prop != null && prop.PropertyType == typeof(bool) && prop.CanWrite)
        {
            prop.SetValue(_window, VSyncEnabled);
        }
    }

    private void OnClosing()
    {
        try
        {
            _input?.Dispose();
        }
        catch
        {
        }

        _input = null;
    }

    private void OnFocusChanged(bool focused)
    {
        Input.SubmitFocusChanged(focused);
    }

    private void OnPlay()
    {
        if (_playMode == PlayMode.Playing)
            return;

        if (_playMode == PlayMode.Stopped)
        {
            StoreOriginalTransforms();
            SyncPhysicsTransforms();
        }

        _playMode = PlayMode.Playing;
        PhysicsSimulating = true;

        if (CurrentScene?.PhysicsWorld is PhysicsWorld world)
            world.StartSimulation();

        CurrentScene?.Start();
    }

    private void OnPause()
    {
        if (_playMode != PlayMode.Playing)
            return;

        _playMode = PlayMode.Paused;
        PhysicsSimulating = false;

        if (CurrentScene?.PhysicsWorld is PhysicsWorld world)
            world.StopSimulation();
    }

    private void OnStop()
    {
        if (_playMode == PlayMode.Stopped)
            return;

        _playMode = PlayMode.Stopped;
        PhysicsSimulating = false;

        if (CurrentScene?.PhysicsWorld is PhysicsWorld world)
            world.StopSimulation();

        RestoreOriginalTransforms();
    }

    private void StoreOriginalTransforms()
    {
        _originalTransforms.Clear();
        if (CurrentScene == null) return;

        var objects = CurrentScene.FindObjectsOfType<Transform>();
        foreach (var t in objects)
        {
            if (t.GameObject != null)
                _originalTransforms[t.GameObject] = (t.Position, t.Rotation);
        }
    }

    private void RestoreOriginalTransforms()
    {
        foreach (var kvp in _originalTransforms)
        {
            var go = kvp.Key;
            if (go != null && go.Transform != null)
            {
                go.Transform.Position = kvp.Value.position;
                go.Transform.Rotation = kvp.Value.rotation;
            }
        }
        _originalTransforms.Clear();
    }

    private void SyncPhysicsTransforms()
    {
        if (CurrentScene == null) return;

        var rigidbodies = CurrentScene.FindObjectsOfType<Rigidbody>();
        foreach (var rb in rigidbodies)
        {
            if (rb.Enabled && rb.GameObject?.Active == true && rb.IsKinematic)
                rb.SyncWithTransform();
        }
    }

    public void Dispose()
    {
        if (_viewportTextureId != 0)
        {
            _imguiRenderer?.UnregisterTexture((IntPtr)_viewportTextureId);
            _viewportTextureId = 0;
        }

        _viewportRenderer?.Dispose();
        _imguiRenderer?.Dispose();
        _imgui?.Dispose();
        _device?.Dispose();
        _window.Dispose();
    }
}
